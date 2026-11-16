using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Web;
using Gavin.Sdk;

namespace Gavin.Plugins.LocatePrs;

public sealed class LocatePrsPlugin : IGavinPlugin
{
    public string Command => "locate-prs";
    public string Description => "Find PRs awaiting review and manage kanban cards";

    public string HelpText => """
        Usage:
          gavin locate-prs locate [reviewer]    Search GitHub for open PRs awaiting review
          gavin locate-prs plan [board id|name]  Dedupe located PRs against the kanban board
          gavin locate-prs create               Create cards for untracked PRs (from plan)

        Default reviewer: gavinBurtonStoreFeeder
        Default board: the id in DefaultBoardId. A board id or a board name is accepted.

        Intermediate data is written to C:\tmp (located_prs.json, create_plan.json).
        Run the three subcommands in order. The model confirms between plan and create.
        """;

    private const string DefaultReviewer = "gavinBurtonStoreFeeder";
    private const string DefaultBoardId = "73c1a3f8-1806-4538-8505-38c90259d98d";
    private const string GhOrg = "StoreFeeder";
    private const string SfKanApi = "http://localhost:5250";
    private static readonly string TmpDir = Environment.GetEnvironmentVariable("TEMP") ?? @"C:\tmp";

    public async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("Usage: gavin locate-prs <locate|plan|create> [options]");
            return 1;
        }

        return args[0].ToLowerInvariant() switch
        {
            "locate" => await Locate(args.Skip(1).FirstOrDefault() ?? DefaultReviewer),
            "plan" => await Plan(args.Skip(1).FirstOrDefault() ?? DefaultBoardId),
            "create" => await Create(),
            _ => Error($"Unknown subcommand '{args[0]}'. Use: locate, plan, create"),
        };
    }

    private async Task<int> Locate(string reviewer)
    {
        var (exitCode, stdout, stderr) = await RunProcess("gh",
            "search", "prs",
            $"--review-requested={reviewer}",
            "--state=open", "--limit=100",
            "--json", "number,title,repository,author");

        if (exitCode != 0)
        {
            Console.Error.WriteLine("gh search failed:");
            Console.Error.WriteLine(stderr);
            return 1;
        }

        var prs = JsonSerializer.Deserialize<List<GhPr>>(stdout) ?? [];
        var located = new List<LocatedPr>();

        foreach (var p in prs)
        {
            if (p.Author?.IsBot == true) continue;

            var repo = p.Repository?.Name ?? "unknown";
            var abMatch = Regex.Match(p.Title ?? "", @"ab#?\s*(\d{4,6})", RegexOptions.IgnoreCase);
            var ab = abMatch.Success ? $"AB#{abMatch.Groups[1].Value}" : "-";

            var desc = p.Title ?? "";
            desc = Regex.Replace(desc, @"ab#?\s*\d{4,6}", "", RegexOptions.IgnoreCase);
            desc = Regex.Replace(desc, @"^origin/[\w.\/-]*\s*", "", RegexOptions.IgnoreCase);
            desc = Regex.Replace(desc, @"[_-]+", " ");
            desc = Regex.Replace(desc, @"\s+", " ").Trim();
            if (string.IsNullOrEmpty(desc)) desc = (p.Title ?? "").Trim();

            var key = $"{repo}_{p.Number}" + (abMatch.Success ? $"_ab{abMatch.Groups[1].Value}" : "");
            var url = $"https://github.com/{GhOrg}/{repo}/pull/{p.Number}";

            located.Add(new LocatedPr(repo, p.Number, ab, desc, key, url));
        }

        located.Sort((a, b) =>
        {
            var cmp = string.Compare(a.Repo, b.Repo, StringComparison.Ordinal);
            return cmp != 0 ? cmp : a.Num.CompareTo(b.Num);
        });

        var outPath = Path.Combine(TmpDir, "located_prs.json");
        await File.WriteAllTextAsync(outPath, JsonSerializer.Serialize(located));

        foreach (var o in located)
            Console.WriteLine($"{o.Repo} | {o.Num} | {o.Ab} | {o.Desc}");

        Console.WriteLine($"\ncount: {located.Count}  (written to {outPath})");
        return 0;
    }

    private async Task<int> Plan(string boardName)
    {
        var locatedPath = Path.Combine(TmpDir, "located_prs.json");
        if (!File.Exists(locatedPath))
            return Error($"Run 'locate' first -- {locatedPath} not found.");

        var located = JsonSerializer.Deserialize<List<LocatedPr>>(await File.ReadAllTextAsync(locatedPath)) ?? [];

        using var http = new HttpClient { BaseAddress = new Uri(SfKanApi) };

        List<Board> boards;
        try
        {
            boards = await http.GetFromJsonAsync<List<Board>>("/boards") ?? [];
        }
        catch (Exception ex)
        {
            return Error($"Failed to reach SfKan at {SfKanApi}: {ex.Message}");
        }

        var board = boards.FirstOrDefault(b => string.Equals(b.BoardId.ToString(), boardName, StringComparison.OrdinalIgnoreCase)
            || string.Equals(b.Name, boardName, StringComparison.OrdinalIgnoreCase));
        if (board is null)
            return Error($"Board \"{boardName}\" not found.");

        var cols = await http.GetFromJsonAsync<List<Column>>($"/columns?boardId={board.BoardId}") ?? [];
        var todo = cols.FirstOrDefault(c => string.Equals(c.Name, "TODO", StringComparison.OrdinalIgnoreCase));
        if (todo is null)
            return Error("TODO column not found.");

        var toCreate = new List<LocatedPr>();

        foreach (var p in located)
        {
            var encodedKey = HttpUtility.UrlEncode(p.Key);
            var hits = await http.GetFromJsonAsync<List<JsonElement>>(
                $"/tasks?boardId={board.BoardId}&foreignId={encodedKey}") ?? [];

            var exists = hits.Count > 0;
            Console.WriteLine($"{p.Repo} #{p.Num} | {p.Ab,-10} | {(exists ? "has card -> skip" : "NEW      -> create in TODO")}");
            if (!exists) toCreate.Add(p);
        }

        var plan = new CreatePlan(board.BoardId, todo.ColumnId, toCreate);
        var planPath = Path.Combine(TmpDir, "create_plan.json");
        await File.WriteAllTextAsync(planPath, JsonSerializer.Serialize(plan));

        Console.WriteLine($"\nNEW: {toCreate.Count}   already carded (skipped): {located.Count - toCreate.Count}");

        if (toCreate.Count > 0)
        {
            Console.WriteLine("\n### Fresh PRs (no card yet)\n");
            Console.WriteLine("| PR | Repo | AB# | Description |");
            Console.WriteLine("|----|------|-----|-------------|");
            foreach (var p in toCreate)
                Console.WriteLine($"| [#{p.Num}]({p.Url}) | {p.Repo} | {p.Ab} | {p.Desc} |");
        }
        else
        {
            Console.WriteLine("\nNo fresh PRs -- board is up to date.");
        }

        Console.WriteLine($"\nplan -> {planPath}");
        return 0;
    }

    private async Task<int> Create()
    {
        var planPath = Path.Combine(TmpDir, "create_plan.json");
        if (!File.Exists(planPath))
            return Error($"Run 'plan' first -- {planPath} not found.");

        var plan = JsonSerializer.Deserialize<CreatePlan>(await File.ReadAllTextAsync(planPath));
        if (plan is null || string.IsNullOrEmpty(plan.ColumnId))
            return Error("No TODO columnId in plan.");

        using var http = new HttpClient { BaseAddress = new Uri(SfKanApi) };
        var ok = 0;
        var fail = 0;
        var failures = new List<string>();

        foreach (var p in plan.Cards)
        {
            try
            {
                var createResp = await http.PostAsJsonAsync("/tasks", new
                {
                    boardId = plan.BoardId,
                    columnId = plan.ColumnId,
                    title = $"PR #{p.Num} - {p.Desc}",
                    description = $"{p.Repo} | {p.Ab} | {p.Url}",
                    priority = 10,
                });
                var taskJson = await createResp.Content.ReadFromJsonAsync<JsonElement>();

                if (!taskJson.TryGetProperty("id", out var idProp))
                {
                    fail++;
                    failures.Add($"{p.Repo}#{p.Num} create failed");
                    continue;
                }

                var taskId = idProp.GetString();

                await http.PatchAsJsonAsync($"/tasks/{taskId}", new { foreignId = p.Key });
                await http.PostAsJsonAsync($"/tasks/{taskId}/links", new { url = p.Url, title = $"PR #{p.Num}" });

                ok++;
                Console.WriteLine($"created {p.Repo} #{p.Num}  (key {p.Key})");
            }
            catch (Exception ex)
            {
                fail++;
                failures.Add($"{p.Repo}#{p.Num} {ex.Message[..Math.Min(60, ex.Message.Length)]}");
            }
        }

        Console.WriteLine($"\ncreated: {ok}   failed: {fail}");
        if (failures.Count > 0)
            Console.WriteLine(string.Join("\n", failures));

        return fail > 0 ? 1 : 0;
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunProcess(string exe, params string[] processArgs)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in processArgs)
            psi.ArgumentList.Add(arg);

        using var proc = Process.Start(psi)!;
        var stdout = await proc.StandardOutput.ReadToEndAsync();
        var stderr = await proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        return (proc.ExitCode, stdout, stderr);
    }

    private static int Error(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }
}

// --- DTOs ---

internal sealed record LocatedPr(
    [property: JsonPropertyName("repo")] string Repo,
    [property: JsonPropertyName("num")] int Num,
    [property: JsonPropertyName("ab")] string Ab,
    [property: JsonPropertyName("desc")] string Desc,
    [property: JsonPropertyName("key")] string Key,
    [property: JsonPropertyName("url")] string Url);

internal sealed record CreatePlan(
    [property: JsonPropertyName("boardId")] string BoardId,
    [property: JsonPropertyName("columnId")] string ColumnId,
    [property: JsonPropertyName("cards")] List<LocatedPr> Cards);

internal sealed record Board(
    [property: JsonPropertyName("id")] string BoardId,
    [property: JsonPropertyName("name")] string Name);

internal sealed record Column(
    [property: JsonPropertyName("id")] string ColumnId,
    [property: JsonPropertyName("name")] string Name);

internal sealed record GhPr(
    [property: JsonPropertyName("number")] int Number,
    [property: JsonPropertyName("title")] string? Title,
    [property: JsonPropertyName("repository")] GhRepo? Repository,
    [property: JsonPropertyName("author")] GhAuthor? Author);

internal sealed record GhRepo(
    [property: JsonPropertyName("name")] string Name);

internal sealed record GhAuthor(
    [property: JsonPropertyName("is_bot")] bool IsBot);
