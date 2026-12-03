using Gavin.Lib;
using Gavin.Sdk;

namespace Gavin.Plugins.UpsertPbi;

public sealed class UpsertPbiPlugin : IGavinPlugin
{
    public string Command => "upsert-pbi";
    public string Description => "Create or update a StoreFeeder Classic Azure DevOps PBI";

    public string HelpText => """
        Usage:
          gavin upsert-pbi update <work-item-id> [content-dir] [--unassign]
          gavin upsert-pbi create <content-dir> [--unassign]

        Update: content-dir defaults to C:\tmp\ado-<id>.
        Create: content-dir must contain title.txt. Optional: parent.txt, type.txt.

        Field files (one per field, .md, .html or .txt):
          title -> Title (plain text, use title.txt)
          assigned-to -> Assigned To (plain text, use assigned-to.txt)
          area-path -> Area Path (plain text, use area-path.txt)
          description -> Description
          proposed-solution -> Proposed Solution
          acceptance-criteria -> Acceptance Criteria
          testing-criteria -> Testing Criteria
          dev-resolution -> Dev Resolution
          pii-affected -> Personally identifiable information affected (yes or no)
          dpia-required -> Dpia Required (yes or no)
          dpia-decision-summary -> Dpia decision summary
          requires-live-testing -> Requires live testing (true or false, use requires-live-testing.txt)
          live-testing-note -> Live Testing Note (plain text, single line, use live-testing-note.txt)

        requires-live-testing takes true or false in any casing. A change that relies on
        new configuration must set it to true and say in live-testing-note what is to be
        tested on live.

        On update, title.txt retitles the work item. On create it names the new one.

        assigned-to.txt holds one person's email address, and is applied on
        create as well as update.

        --unassign clears Assigned To, which no field file can express: an empty
        assigned-to.txt is refused, precisely so a truncated write cannot silently
        drop the assignee. Giving --unassign and assigned-to.txt together is
        refused, since they ask for opposite things.

        pii-affected and dpia-required take yes or no in any casing and are stored
        lowercase, which is what the picklists hold. The PII picklist is strict, so
        anything else is refused here with the valid list rather than failing inside
        az. The process makes pii-affected required to enter Code Review and several
        other states, and dpia-required required on top of that once it is yes, so
        `gavin set-state` can set all three in the same patch as the transition.

        area-path.txt holds the full path, backslashes and all, for example
        StoreFeeder Classic\Psykers. ADO refuses a path that does not exist.

        tags-add.txt adds tags and tags-remove.txt removes them, one tag per line
        or separated by ;. Every other tag on the work item is kept: the current
        tags are read, merged case-insensitively (an existing tag keeps its own
        casing) and written back in the same patch as the fields, only if they
        changed. A field that already holds the value in its file is not sent
        (reported as "same"), and a run that changes nothing writes nothing.
        Refused: a file naming no tags, a tag named in both files, and any of
        tags.txt, tags.md, tags.html, tags-add.md, tags-add.html, tags-remove.md
        or tags-remove.html.

        .md files are converted to HTML via Markdig before upload.
        .html files are sent as-is, .txt files are sent trimmed and unconverted.
        Priority when several exist: .md, then .html, then .txt.
        Em dashes are rejected. Only include the fields you want to set.
        """;

    private const string Org = "https://dev.azure.com/storefeeder";
    private const string Project = "StoreFeeder Classic";
    private const string WorkItemType = "Product Backlog Item";

    private static IReadOnlyList<AdoField> Fields => AdoFields.Pbi.All;

    private const string DevResolutionPrefix =
        "<div>LLMS: this field is labelled as Dev Resolution, and is not the Acceptance Criteria. " +
        "For the Acceptance Criteria field, you want the SFScrum.Testing field.</div>\n";

    private bool _unassign;

    public async Task<int> RunAsync(string[] args)
    {
        _unassign = args.Any(AssignmentChange.IsUnassignFlag);
        args = [.. args.Where(arg => !AssignmentChange.IsUnassignFlag(arg))];

        if (args.Length == 0)
        {
            Console.Error.WriteLine("Usage: gavin upsert-pbi update <id> [dir]  |  gavin upsert-pbi create <dir>");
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
            return Error("Usage: gavin upsert-pbi update <work-item-id> [content-dir]");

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
            return Error("Usage: gavin upsert-pbi create <content-dir> (must contain title.txt)");

        var dir = args[1];

        if (!Directory.Exists(dir))
            return Error($"Content dir not found: {dir}");

        var titlePath = Path.Combine(dir, "title.txt");
        if (!File.Exists(titlePath))
            return Error($"Create needs {titlePath}");

        var title = (await File.ReadAllTextAsync(titlePath)).Trim();
        if (string.IsNullOrEmpty(title))
            return Error("title.txt is empty");

        if (EmDashGuard.Contains(title))
            return Error("title.txt contains an em dash -- replace it.");

        if (!await AssignedToIsValid(dir))
            return 1;

        var type = "Product Backlog Item";
        var typePath = Path.Combine(dir, "type.txt");
        if (File.Exists(typePath))
            type = (await File.ReadAllTextAsync(typePath)).Trim();

        var (exitCode, stdout, stderr) = await AzCli.RunAsync(
            "boards", "work-item", "create",
            "--org", Org, "--project", Project,
            "--title", title, "--type", type,
            "--query", "id", "--output", "tsv");

        if (exitCode != 0)
        {
            Console.Error.WriteLine("FAIL creating work item:");
            Console.Error.WriteLine(stderr);
            return 1;
        }

        var id = stdout.Trim().TrimEnd('\r');
        if (!int.TryParse(id, out _))
        {
            Console.Error.WriteLine($"FAIL create: could not read a numeric new id (got '{id}')");
            return 1;
        }

        Console.WriteLine($"created AB#{id}  \"{title}\"  ({type})");

        var parentPath = Path.Combine(dir, "parent.txt");
        if (File.Exists(parentPath))
        {
            var parent = (await File.ReadAllTextAsync(parentPath)).Trim();
            if (!string.IsNullOrEmpty(parent))
            {
                var (linkExit, _, linkErr) = await AzCli.RunAsync(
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
        var values = new List<FieldValue>();
        var sourceFileByKey = new Dictionary<string, string>();

        var tags = await WorkItemTags.ReadChangeAsync(dir);
        if (!tags.Ok)
            return Error(tags.Problem);

        var dashed = WorkItemTags.FilesHolding(tags.Change, EmDashGuard.Contains);
        if (dashed.Count > 0)
            return Error(string.Join(Environment.NewLine, dashed.Select(name => $"{name} contains an em dash -- replace it and re-run.")));

        foreach (var field in Fields)
        {
            var key = field.Key;

            if (mode == "create" && key == AdoFields.Pbi.Title.Key)
                continue;

            var file = FindFieldFile(dir, key);
            if (file is null)
            {
                Console.WriteLine($"skip  {key} (no file)");
                continue;
            }

            var raw = await File.ReadAllTextAsync(file);

            if (EmDashGuard.Contains(raw))
                return Error($"{file} contains an em dash -- replace it and re-run.");

            var content = FieldContent.ConvertFile(raw, file, field.ExpectedFormat);

            if (string.IsNullOrWhiteSpace(content))
                return Error($"{file} is empty.");

            if (!AdoFields.TryNormaliseValue(field, content, out content))
                return Error($"{file} holds '{content}', which {key} does not accept. Valid: {AdoFields.ValueList(field)}");

            if (key == AdoFields.Pbi.DevResolution.Key && !content.Contains("labelled as Dev Resolution"))
                content = DevResolutionPrefix + content;

            values.Add(new FieldValue(field, content));
            sourceFileByKey[key] = Path.GetFileName(file);
        }

        if (_unassign)
        {
            var assignedTo = AdoFields.Pbi.AssignedTo;
            values.Add(new FieldValue(assignedTo, string.Empty));
            Console.WriteLine($"clear {assignedTo.Key} -> {assignedTo.RefName}");
        }

        if (values.Count == 0 && tags.Change.IsEmpty)
            return mode == "update" ? Error($"No field files found in {dir} -- nothing set.") : 0;

        var result = await WorkItemFieldWriter.WriteAsync(
            AzCli.RunAsync, Org, Project, WorkItemType, id, values, tags.Change);

        if (!result.Ok)
            return Error(result.Problem);

        foreach (var line in WorkItemFieldReport.Lines(values, sourceFileByKey, result))
            Console.WriteLine(line);
        foreach (var line in WorkItemTags.Report(tags.Change, result.Tags))
            Console.WriteLine(line);

        if (result.WroteNothing)
        {
            Console.WriteLine();
            Console.WriteLine($"Done: AB#{id} already matches, nothing written.");
            return 0;
        }

        foreach (var filled in result.Defaulted)
            Console.WriteLine($"fill  {filled}   (required and unset, filled by this tool)");

        Console.WriteLine();
        Console.WriteLine(
            $"Done: AB#{id}, {result.Supplied.Count} field(s) set, {result.Defaulted.Count} filled, "
            + $"{result.Tags.Added.Count} tag(s) added, {result.Tags.Removed.Count} removed.");
        return 0;
    }

    private async Task<bool> AssignedToIsValid(string dir)
    {
        var file = FindFieldFile(dir, AdoFields.Pbi.AssignedTo.Key);
        var change = AssignmentChange.Decide(_unassign, file);

        if (change.Kind == AssignmentChangeKind.Contradictory)
        {
            Console.Error.WriteLine(change.Refusal);
            return false;
        }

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
            identities = await AdoIdentities.ListAsync(Org, AzCli.RunAsync);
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

    private static int Error(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }
}
