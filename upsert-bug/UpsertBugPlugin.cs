using System.Diagnostics;
using Gavin.Lib;
using Gavin.Sdk;

namespace Gavin.Plugins.UpsertBug;

public sealed class UpsertBugPlugin : IGavinPlugin
{
    public string Command => "upsert-bug";
    public string Description => "Create or update a StoreFeeder Classic Azure DevOps Bug";

    public string HelpText => """
        Usage:
          gavin upsert-bug update <work-item-id> [content-dir]
          gavin upsert-bug create <content-dir>

        Update: content-dir defaults to C:\tmp\ado-<id>.
        Create: content-dir must contain title.txt. Optional: parent.txt.

        Field files (one per field, .md, .html or .txt):
          title               -> Title (plain text, use title.txt)
          assigned-to         -> Assigned To (plain text, use assigned-to.txt)
          description         -> Description
          proposed-solution   -> Proposed Solution
          acceptance-criteria -> Acceptance Criteria
          testing-criteria    -> Testing Criteria

        On update, title.txt retitles the bug. On create it names the new bug.

        assigned-to.txt holds one person's email address, and is applied on
        create as well as update.

        .md files are converted to HTML via Markdig before upload.
        .html files are sent as-is, .txt files are sent trimmed and unconverted.
        Priority when several exist: .md, then .html, then .txt.
        Em dashes are rejected. Only include the fields you want to set.
        """;

    private const string Org = "https://dev.azure.com/storefeeder";
    private const string Project = "StoreFeeder Classic";

    private static IReadOnlyList<AdoField> Fields => AdoFields.Bug.All;

    private const string EmDash = "\u2014";

    public async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("Usage: gavin upsert-bug update <id> [dir]  |  gavin upsert-bug create <dir>");
            return 1;
        }

        var mode = args[0].ToLowerInvariant();

        return mode switch
        {
            "update" => await RunUpdate(args),
            "create" => await RunCreate(args),
            _ when int.TryParse(mode, out _) => await RunUpdate(["update", mode, .. args.Skip(1)]),
            _ => Error($"Unknown mode '{mode}'. Use: update <id> [dir] | create <dir>"),
        };
    }

    private async Task<int> RunUpdate(string[] args)
    {
        if (args.Length < 2 || !int.TryParse(args[1], out _))
            return Error("Usage: gavin upsert-bug update <work-item-id> [content-dir]");

        var id = args[1];
        var dir = args.Length >= 3 ? args[2] : $@"C:\tmp\ado-{id}";

        if (!Directory.Exists(dir))
            return Error($"Content dir not found: {dir}");

        if (!await AssignedToIsValid(dir))
            return 1;

        return await SetFields(id, dir, "update");
    }

    private async Task<int> RunCreate(string[] args)
    {
        if (args.Length < 2)
            return Error("Usage: gavin upsert-bug create <content-dir> (must contain title.txt)");

        var dir = args[1];

        if (!Directory.Exists(dir))
            return Error($"Content dir not found: {dir}");

        var titlePath = Path.Combine(dir, "title.txt");
        if (!File.Exists(titlePath))
            return Error($"Create needs {titlePath}");

        var title = (await File.ReadAllTextAsync(titlePath)).Trim();
        if (string.IsNullOrEmpty(title))
            return Error("title.txt is empty");

        if (title.Contains(EmDash))
            return Error("title.txt contains an em dash -- replace it.");

        if (!await AssignedToIsValid(dir))
            return 1;

        // Repro Steps (Microsoft.VSTS.TCM.ReproSteps) is required by ADO at creation time.
        // Read description.md now so we can pass it in the create call; SetFields will write it again.
        var descFile = FindFieldFile(dir, AdoFields.Bug.Description.Key);
        if (descFile is null)
            return Error("Create needs description.md -- Repro Steps is required by ADO for Bug work items.");

        var descRaw = await File.ReadAllTextAsync(descFile);
        if (descRaw.Contains(EmDash))
            return Error($"{descFile} contains an em dash -- replace it.");

        var descContent = Path.GetExtension(descFile).Equals(".md", StringComparison.OrdinalIgnoreCase)
            ? MarkdownConverter.ToHtml(descRaw)
            : descRaw;

        var (exitCode, stdout, stderr) = await RunAz(
            "boards", "work-item", "create",
            "--org", Org, "--project", Project,
            "--title", title, "--type", "Bug",
            "--fields", $"{AdoFields.Bug.Description.RefName}={descContent}",
            "--query", "id", "--output", "tsv");

        if (exitCode != 0)
        {
            Console.Error.WriteLine("FAIL creating bug:");
            Console.Error.WriteLine(stderr);
            return 1;
        }

        var id = stdout.Trim().TrimEnd('\r');
        if (!int.TryParse(id, out _))
        {
            Console.Error.WriteLine($"FAIL create: could not read a numeric new id (got '{id}')");
            return 1;
        }

        Console.WriteLine($"created AB#{id}  \"{title}\"  (Bug)");

        var parentPath = Path.Combine(dir, "parent.txt");
        if (File.Exists(parentPath))
        {
            var parent = (await File.ReadAllTextAsync(parentPath)).Trim();
            if (!string.IsNullOrEmpty(parent))
            {
                var (linkExit, _, linkErr) = await RunAz(
                    "boards", "work-item", "relation", "add",
                    "--id", id, "--org", Org,
                    "--relation-type", "parent", "--target-id", parent);

                if (linkExit == 0)
                    Console.WriteLine($"linked parent AB#{parent}");
                else
                {
                    Console.Error.WriteLine($"WARN could not link parent AB#{parent}:");
                    Console.Error.WriteLine(linkErr);
                }
            }
        }

        return await SetFields(id, dir, "create");
    }

    private async Task<int> SetFields(string id, string dir, string mode)
    {
        var setCount = 0;
        var failCount = 0;

        foreach (var (key, refName, _, _, expectedFormat) in Fields)
        {
            if (mode == "create" && key == AdoFields.Bug.Title.Key)
                continue;

            var file = FindFieldFile(dir, key);
            if (file is null)
            {
                Console.WriteLine($"skip  {key} (no file)");
                continue;
            }

            var raw = await File.ReadAllTextAsync(file);

            if (raw.Contains(EmDash))
                return Error($"{file} contains an em dash -- replace it and re-run.");

            var content = FieldContent.ConvertFile(raw, file, expectedFormat);

            if (string.IsNullOrWhiteSpace(content))
                return Error($"{file} is empty.");

            var (exitCode, _, stderr) = await RunAz(
                "boards", "work-item", "update",
                "--id", id, "--org", Org,
                "--fields", $"{refName}={content}");

            if (exitCode == 0)
            {
                Console.WriteLine($"set   {key} -> {refName}   (from {Path.GetFileName(file)})");
                setCount++;
            }
            else
            {
                Console.Error.WriteLine($"FAIL  {key} -> {refName}");
                Console.Error.WriteLine(stderr);
                failCount++;
            }
        }

        if (mode == "update" && setCount + failCount == 0)
            return Error($"No field files found in {dir} -- nothing set.");

        Console.WriteLine();
        Console.WriteLine($"Done: AB#{id}, {setCount} field(s) set, {failCount} failed.");
        return failCount > 0 ? 1 : 0;
    }

    private static async Task<bool> AssignedToIsValid(string dir)
    {
        var file = FindFieldFile(dir, AdoFields.Bug.AssignedTo.Key);
        if (file is null)
            return true;

        var wanted = (await File.ReadAllTextAsync(file)).Trim();
        if (string.IsNullOrEmpty(wanted))
        {
            Console.Error.WriteLine($"{file} is empty.");
            return false;
        }

        IReadOnlyList<AdoIdentity> identities;
        try
        {
            identities = await AdoIdentities.ListAsync(Org, RunAz);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return false;
        }

        if (AdoIdentities.Match(wanted, identities) is not null)
            return true;

        Console.Error.WriteLine(AdoIdentities.NotFoundMessage(wanted, identities));
        return false;
    }

    private static string? FindFieldFile(string dir, string key)
    {
        var md = Path.Combine(dir, $"{key}.md");
        if (File.Exists(md)) return md;

        var html = Path.Combine(dir, $"{key}.html");
        if (File.Exists(html)) return html;

        var txt = Path.Combine(dir, $"{key}.txt");
        if (File.Exists(txt)) return txt;

        return null;
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunAz(params string[] azArgs)
    {
        var psi = new ProcessStartInfo(@"C:\Program Files\Microsoft SDKs\Azure\CLI2\python.exe")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-IBm");
        psi.ArgumentList.Add("azure.cli");
        foreach (var arg in azArgs)
            psi.ArgumentList.Add(arg);
        psi.Environment["AZ_INSTALLER"] = "MSI";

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
