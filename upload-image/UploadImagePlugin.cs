using System.Text.Json;
using Gavin.Sdk;

namespace Gavin.Plugins.UploadImage;

public enum UploadOutcomeKind
{
    Uploaded,
    WouldUpload,
    Failed,
}

public sealed record UploadOutcome(string FileName, UploadOutcomeKind Kind, string Url = "", string Markdown = "", long Size = 0, string Message = "");

public sealed record RepositoryLookup(bool Ok, string RepositoryId, string Error);

public sealed record TokenLookup(bool Ok, string Token, string Error);

public sealed class UploadImagePlugin : IGavinPlugin
{
    public string Command => "upload-image";
    public string Description => "Upload local images to GitHub and print markdown that renders in a pull request body or comment";

    public string HelpText => """
        Usage:
          gavin upload-image --repo=<owner/repo> <path> [<path>...] [--caption=<text>] [--dry-run]

        Options:
          --repo=<owner/repo>  The repository the images belong to. Required.
          --caption=<text>     Alt text for the image. Only valid with a single file.
          --dry-run            Report what would be uploaded and send nothing.

        Output is TSV on stdout, one row per file, with a header row:
          file  url  markdown
        Everything else, including the access warning and any failure, goes to stderr,
        so the rows stay parseable.

        Paste the markdown column into the body file you pass to upsert-pull-request or
        upsert-pr-comment. This command does not touch a pull request itself: posting
        belongs to those plugins, which carry the guards and the sign-off.

        Who can see an uploaded image:
          Anyone who can see the repository, and nobody else. An asset url returns 404
          to an unauthenticated request, verified against a freshly uploaded asset.

        The caption defaults to the file name without its extension. --caption is refused
        with more than one file, because one piece of alt text cannot describe several
        images and silently reusing it would mislabel all but the first.

        The mechanism:
          The bytes are posted to GitHub's user-attachments uploads endpoint, which is
          what the browser's drag-and-drop uses and is the only route that produces a url
          renderable inline in a private repo. GitHub does not document it, so it can
          change without notice. Every upload is therefore read back and checked to be an
          image before its url is printed, and a file that fails that check is reported as
          a failure rather than handed over as a url that renders as a broken image in a
          pull request nobody re-reads.

          The installed gh has no --attach flag. A later gh reportedly carries one; when
          this machine has it, the upload can move behind that flag without the command
          surface changing.

        The repository is resolved to its numeric id with gh, and the token comes from
        gh auth token, so whatever gh is authenticated as is what uploads. Neither is
        printed.

        The content type is taken from the extension, covering .png, .jpg, .jpeg, .gif,
        .webp, .svg, .bmp, .avif, .tif and .tiff. Any other extension is uploaded as
        application/octet-stream rather than refused, so a format this list has not
        caught up with still goes up; whether GitHub renders it inline is GitHub's
        answer to give, and the read-back check reports it either way.

        Examples:
          gavin upload-image --repo=StoreFeeder/sfclassic-website-v3-gateway shot.png
          gavin upload-image --repo=StoreFeeder/sfclassic a.png b.png
          gavin upload-image --repo=StoreFeeder/sfclassic shot.png --caption="Blocked page" --dry-run
        """;

    private const string UnknownContentType = "application/octet-stream";

    private static readonly Dictionary<string, string> ContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
        [".svg"] = "image/svg+xml",
        [".bmp"] = "image/bmp",
        [".avif"] = "image/avif",
        [".tif"] = "image/tiff",
        [".tiff"] = "image/tiff",
    };

    public static string ContentTypeFor(string path) =>
        ContentTypes.TryGetValue(Path.GetExtension(path), out var contentType) ? contentType : UnknownContentType;

    private readonly IGitHubRunner _gh;
    private readonly IGitHubUploads _uploads;

    public UploadImagePlugin() : this(new GhCliRunner(), new GitHubUploadsClient())
    {
    }

    public UploadImagePlugin(IGitHubRunner gh, IGitHubUploads uploads)
    {
        _gh = gh;
        _uploads = uploads;
    }

    public async Task<int> RunAsync(string[] args)
    {
        string? repo = null;
        string? caption = null;
        var paths = new List<string>();
        var dryRun = false;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            var (name, inlineValue) = SplitFlag(arg);

            switch (name.ToLowerInvariant())
            {
                case "--repo":
                    repo = inlineValue ?? Next(args, ref i);
                    if (string.IsNullOrWhiteSpace(repo))
                        return Error("--repo needs an owner/repo.");
                    break;

                case "--caption":
                    caption = inlineValue ?? Next(args, ref i);
                    if (caption is null)
                        return Error("--caption needs some text.");
                    break;

                case "--dry-run":
                    dryRun = true;
                    break;

                case "help":
                case "--help":
                case "-h":
                    Console.WriteLine(HelpText);
                    return 0;

                default:
                    if (arg.StartsWith('-'))
                        return Error($"Unknown option: '{arg}'");

                    if (!paths.Contains(arg))
                        paths.Add(arg);

                    break;
            }
        }

        if (repo is null)
            return Error("Usage: gavin upload-image --repo=<owner/repo> <path> [<path>...]");

        if (!IsRepoSlug(repo))
            return Error($"Not an owner/repo: '{repo}'");

        if (paths.Count == 0)
            return Error("No file given. Pass at least one path.");

        if (caption is not null && paths.Count > 1)
            return Error("--caption describes one image, so it cannot be used with more than one file.");

        var missing = paths.Where(path => !File.Exists(path)).ToList();
        if (missing.Count > 0)
            return Error($"File not found: {string.Join(", ", missing)}");

        var outcomes = await ApplyAsync(repo, paths, caption, dryRun);

        Console.WriteLine("file\turl\tmarkdown");
        foreach (var outcome in outcomes)
            Write(outcome);

        return outcomes.Any(outcome => outcome.Kind == UploadOutcomeKind.Failed) ? 1 : 0;
    }

    public async Task<List<UploadOutcome>> ApplyAsync(string repo, IEnumerable<string> paths, string? caption, bool dryRun)
    {
        var outcomes = new List<UploadOutcome>();
        var pathList = paths.ToList();

        if (dryRun)
        {
            foreach (var path in pathList)
            {
                var info = new FileInfo(path);
                outcomes.Add(new UploadOutcome(Path.GetFileName(path), UploadOutcomeKind.WouldUpload, Size: info.Length));
            }

            return outcomes;
        }

        var repository = await ResolveRepositoryIdAsync(repo);
        if (!repository.Ok)
        {
            foreach (var path in pathList)
                outcomes.Add(new UploadOutcome(Path.GetFileName(path), UploadOutcomeKind.Failed, Message: repository.Error));
            return outcomes;
        }

        var token = await ResolveTokenAsync();
        if (!token.Ok)
        {
            foreach (var path in pathList)
                outcomes.Add(new UploadOutcome(Path.GetFileName(path), UploadOutcomeKind.Failed, Message: token.Error));
            return outcomes;
        }

        foreach (var path in pathList)
        {
            var fileName = Path.GetFileName(path);

            byte[] content;
            try
            {
                content = await File.ReadAllBytesAsync(path);
            }
            catch (IOException ex)
            {
                outcomes.Add(new UploadOutcome(fileName, UploadOutcomeKind.Failed, Message: $"could not read the file: {ex.Message}"));
                continue;
            }

            var contentType = ContentTypeFor(path);

            var upload = await _uploads.UploadAssetAsync(repository.RepositoryId, fileName, contentType, content, token.Token);
            if (!upload.Ok)
            {
                outcomes.Add(new UploadOutcome(fileName, UploadOutcomeKind.Failed, Size: content.Length, Message: upload.Error));
                continue;
            }

            var fetch = await _uploads.FetchAssetAsync(upload.AssetUrl, token.Token);
            if (!fetch.Ok)
            {
                outcomes.Add(new UploadOutcome(fileName, UploadOutcomeKind.Failed, upload.AssetUrl, Size: content.Length,
                    Message: $"the upload reported success but the asset did not read back as an image, so it would render broken: {fetch.Error}"));
                continue;
            }

            var alt = caption ?? Path.GetFileNameWithoutExtension(path);
            outcomes.Add(new UploadOutcome(fileName, UploadOutcomeKind.Uploaded, upload.AssetUrl, Markdown(alt, upload.AssetUrl), content.Length));
        }

        return outcomes;
    }

    private async Task<RepositoryLookup> ResolveRepositoryIdAsync(string repo)
    {
        var result = await _gh.RunAsync("api", $"repos/{repo}", "--jq", ".id");

        if (result.ExitCode != 0)
            return new RepositoryLookup(false, "", $"could not read {repo} with gh: {FirstLine(result.Stderr)}");

        var id = result.Stdout.Trim();
        return id.Length == 0 || !id.All(char.IsDigit)
            ? new RepositoryLookup(false, "", $"gh returned no numeric id for {repo}")
            : new RepositoryLookup(true, id, "");
    }

    private async Task<TokenLookup> ResolveTokenAsync()
    {
        var result = await _gh.RunAsync("auth", "token");

        if (result.ExitCode != 0)
            return new TokenLookup(false, "", $"could not get a token from gh: {FirstLine(result.Stderr)}");

        var token = result.Stdout.Trim();
        return token.Length == 0
            ? new TokenLookup(false, "", "gh returned an empty token")
            : new TokenLookup(true, token, "");
    }

    public static string Markdown(string alt, string url) => $"![{alt}]({url})";

    public static bool IsRepoSlug(string text)
    {
        var parts = text.Split('/');
        return parts.Length == 2 && parts.All(part => part.Length > 0 && !part.Contains(' '));
    }

    public static string? ParseAssetUrl(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);

            foreach (var property in new[] { "href", "url", "asset_url" })
            {
                if (doc.RootElement.TryGetProperty(property, out var element) && element.ValueKind == JsonValueKind.String)
                {
                    var value = element.GetString();
                    if (!string.IsNullOrWhiteSpace(value))
                        return value;
                }
            }

            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static (string Name, string? InlineValue) SplitFlag(string arg)
    {
        if (!arg.StartsWith("--"))
            return (arg, null);

        var equals = arg.IndexOf('=');
        return equals < 0 ? (arg, null) : (arg[..equals], arg[(equals + 1)..]);
    }

    public static string Render(UploadOutcome outcome) => outcome.Kind switch
    {
        UploadOutcomeKind.Uploaded => $"{outcome.FileName}\t{outcome.Url}\t{outcome.Markdown}",
        UploadOutcomeKind.WouldUpload => $"{outcome.FileName}\twould upload ({Describe(outcome.Size)})\t",
        _ => $"FAIL     {outcome.FileName}: {outcome.Message}",
    };

    public static string Describe(long bytes) =>
        bytes < 1024 ? $"{bytes} B" : $"{bytes / 1024.0:0.#} KB";

    public static string FirstLine(string text)
    {
        var trimmed = text.Trim();
        var newline = trimmed.IndexOf('\n');
        return newline < 0 ? trimmed : trimmed[..newline].Trim();
    }

    private static void Write(UploadOutcome outcome)
    {
        var line = Render(outcome);
        if (outcome.Kind == UploadOutcomeKind.Failed)
            Console.Error.WriteLine(line);
        else
            Console.WriteLine(line);
    }

    private static string? Next(string[] args, ref int index) =>
        index + 1 < args.Length ? args[++index] : null;

    private static int Error(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }
}
