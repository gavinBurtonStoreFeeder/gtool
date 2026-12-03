using System.Text;
using System.Text.RegularExpressions;
using Gavin.Sdk;
using Microsoft.Extensions.FileSystemGlobbing;

namespace Gavin.Plugins.RunHurl;

public sealed class RunHurlPlugin : IGavinPlugin
{
    private readonly IProcessRunner _runner;
    private readonly HttpMessageHandler _healthHandler;

    public RunHurlPlugin() : this(new ProcessRunner(), new HttpClientHandler
    {
        ServerCertificateCustomValidationCallback = (_, _, _, _) => true,
    })
    {
    }

    public RunHurlPlugin(IProcessRunner runner, HttpMessageHandler healthHandler)
    {
        _runner = runner;
        _healthHandler = healthHandler;
    }

    public string Command => "run-hurl";
    public string Description => "Run .hurl files against a running API, acquiring the bearer token itself";

    public string HelpText => """
        Usage:
          gavin run-hurl baseurl=<url> user=<name> glob=<pattern> [grant=<key>] [options]
          gavin run-hurl help

        baseurl=   Base URL of the running API, e.g. https://localhost:44660
                   Give the host, not the /api/v1 suffix: it is added to the baseUrl
                   variable only if the .hurl files expect it. See --api-path.
        user=      Test persona, as named by 'get-token sfclassic-service-token list'.
        grant=     Grant key from an earlier 1hr or 24hr approval. run-hurl prints
                   the "Grant:" line get-token gives after such an approval. It is
                   passed straight through as grant=, so a batch of runs reuses one
                   approval until the grant expires. Without it the consent window
                   and Windows Hello open for each run.
        glob=      Which files to run, e.g. "TestRuns/AB123_thing/**/*.hurl" or
                   "api-examples/products/*.hurl". Matched relative to the current
                   directory, recursively for **, and run in sorted order so AC01
                   goes before AC02. Quote it, or the shell may expand it first.

        Options:
          --output DIR   Where to write logs. Default: a fresh folder under the temp
                         directory. The folder is reported either way.
          --api-path P   Path appended to baseurl for the baseUrl variable, e.g.
                         /api/v1. Default: none.
          --var K=V      Extra hurl variable. Repeatable. Overrides a generated one.
          --continue     Keep going after a file fails, instead of stopping.
          --no-test      Run without hurl's --test flag.
          --keep-env     Leave the generated variables file in place. It holds a live
                         bearer token, so it is deleted by default.
          --list         Show which files the glob matches and exit without running.

        Provided variables, unless you override them with --var:
          baseUrl      from baseurl= plus --api-path
          accessToken  acquired for user=
          runId        a fresh random number, which stateful suites use to keep the
                       rows they seed distinct from a previous run's

        The token is acquired by running
          get-token sfclassic-service-token user=<user> [grant=<key>] agent=run-hurl
            reason="Run <n> hurl files as <user>, matched by '<glob>': <files>"
            --out <log dir>/token.txt
        so the password stays in get-token's vault and this plugin never reads a
        secret store. The reason names at most SfClassicTokenAcquirer.MaxFilesNamedInReason
        files. The token file is deleted as soon as it is read, and get-token's
        own output is kept in <log dir>/token-acquire.txt.

        If get-token exits non-zero, run-hurl prints the exit code, its meaning and
        get-token's output, runs no hurl file and exits 2. The meanings are
        GetTokenExitCodes: 1 endpoint refused or unreachable, 2 bad usage,
        3 denied, 4 answered with a message, 5 Windows Hello not verified or timed
        out, 6 persona not stored. 'get-token help' is the authority.

        Exit codes: 0 every file passed, 1 at least one failed, 2 could not run,
        including no token.
        """;

    private const string JWT_PATTERN = @"eyJ[A-Za-z0-9_.-]{20,}";

    public async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0 || args[0].Equals("help", StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine(HelpText);
            return args.Length == 0 ? 2 : 0;
        }

        var options = ParseArgs(args, out var parseError);
        if (parseError is not null)
            return Abort(parseError);

        if (options.BaseUrl.Length == 0)
            return Abort("baseurl= is required, e.g. baseurl=https://localhost:44660");
        if (options.Glob.Length == 0)
            return Abort("glob= is required, e.g. glob=\"TestRuns/**/*.hurl\"");
        if (options.User.Length == 0)
            return Abort($"user= is required. Run '{SfClassicTokenAcquirer.ListCommand}' to see the personas.");

        var hurlVersion = await _runner.RunAsync("hurl", ["--version"], Environment.CurrentDirectory);
        var hurlVersionLine = hurlVersion.Output.Split('\n', 2)[0].Trim();
        if (!hurlVersion.Started || hurlVersion.ExitCode != 0 || hurlVersionLine.Length == 0)
            return Abort($"hurl is not usable: 'hurl --version' exited {hurlVersion.ExitCode}: {hurlVersion.Output.Trim()}");

        var files = MatchFiles(options.Glob, out var globRoot);
        if (files.Count == 0)
            return Abort($"glob '{options.Glob}' matched no files under {globRoot}");

        if (options.ListOnly)
        {
            Console.WriteLine($"{files.Count} file(s) matched by '{options.Glob}' under {globRoot}:");
            foreach (var file in files)
                Console.WriteLine($"  {Path.GetRelativePath(globRoot, file)}");
            return 0;
        }

        var logDir = options.OutputDir ?? Path.Combine(Path.GetTempPath(), "run-hurl", DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Environment.ProcessId);
        Directory.CreateDirectory(logDir);

        Console.WriteLine("run-hurl");
        Console.WriteLine($"  hurl:   {hurlVersionLine}");
        Console.WriteLine($"  base:   {options.BaseUrl}");
        Console.WriteLine($"  files:  {files.Count} matched by '{options.Glob}'");
        Console.WriteLine($"  logs:   {logDir}");

        // The API being down produces a wall of assert failures that read as the suite's fault.
        // Fail fast and name the real cause instead.
        var health = await CheckHealth(options.BaseUrl);
        if (health != "200")
        {
            Console.WriteLine();
            Console.WriteLine("RESULT ABORTED");
            Console.WriteLine($"  reason: nothing healthy on {options.BaseUrl} (/healthz returned '{health}')");
            Console.WriteLine("  fix:    start the branch on this port first");
            return 2;
        }
        Console.WriteLine("  health: 200");

        var envFile = Path.Combine(logDir, "vars.env");
        var tokenAcquired = await WriteVariablesFile(options, files, globRoot, envFile, logDir);
        if (!tokenAcquired)
        {
            Console.WriteLine();
            Console.WriteLine("RESULT ABORTED");
            Console.WriteLine("  reason: no bearer token, so no hurl file was run");
            return 2;
        }
        Console.WriteLine($"  ident:  {options.User}");

        try
        {
            return await RunFiles(files, globRoot, envFile, logDir, options);
        }
        finally
        {
            if (!options.KeepEnv)
                TempFile.Delete(envFile);
        }
    }

    private async Task<int> RunFiles(List<string> files, string globRoot, string envFile, string logDir, Options options)
    {
        var failed = new List<string>();
        var passed = 0;

        foreach (var file in files)
        {
            var slug = MakeSlug(globRoot, file);
            var verboseLog = Path.Combine(logDir, slug + ".verbose.txt");

            Console.WriteLine();
            Console.WriteLine($"--- {Path.GetRelativePath(globRoot, file)} ---");

            // ONE pass per file. These suites seed data, so a second pass for the sake of
            // nicer output would create a second set of rows and then fail on its own
            // duplicates. --very-verbose captures the bodies on that single pass, so a
            // failed assert can be read rather than re-run.
            // --jobs 1 because hurl 8 runs --test in parallel by default, which would
            // interleave two seeding suites against the same account.
            var hurlArgs = new List<string>
            {
                "--variables-file", envFile,
                "--insecure",
                "--jobs", "1",
                "--very-verbose",
            };
            if (!options.NoTest)
                hurlArgs.Add("--test");
            hurlArgs.Add(file);

            var hurlRun = await _runner.RunAsync("hurl", hurlArgs, globRoot);
            await File.WriteAllTextAsync(verboseLog, hurlRun.Output);
            var exitCode = hurlRun.ExitCode;

            // --very-verbose echoes the Authorization header and the whole variables list, so
            // the log is written with a live bearer token in it. Redact before anyone reads
            // or pastes it.
            RedactJwts(verboseLog);

            var requestCount = CountRequests(verboseLog);

            if (exitCode == 0)
            {
                passed++;
                Console.WriteLine($"SUMMARY {slug}: PASS  (requests: {requestCount})");
                Console.WriteLine($"  log: {verboseLog}");
            }
            else
            {
                failed.Add(slug);
                Console.WriteLine($"SUMMARY {slug}: FAIL  (hurl exit {exitCode}, requests: {requestCount})");
                Console.WriteLine("  failing asserts:");
                foreach (var line in ExtractErrors(verboseLog))
                    Console.WriteLine($"    {line}");
                Console.WriteLine($"  log: {verboseLog}   <- request and response bodies are in here");
                if (!options.ContinueOnFailure)
                    break;
            }
        }

        Console.WriteLine();
        Console.WriteLine("==============================================");
        Console.WriteLine($"passed: {passed}   failed: {failed.Count}");
        if (failed.Count > 0)
        {
            Console.WriteLine("RESULT FAIL");
            Console.WriteLine($"  failed: {string.Join(" ", failed)}");
            Console.WriteLine($"  logs:   {logDir}");
            return 1;
        }
        Console.WriteLine("RESULT PASS");
        Console.WriteLine($"  logs:   {logDir}");
        return 0;
    }

    private async Task<bool> WriteVariablesFile(Options options, List<string> files, string globRoot, string envFile, string logDir)
    {
        var tokenFile = Path.Combine(logDir, "token.txt");
        var acquireLog = Path.Combine(logDir, "token-acquire.txt");

        var request = new TokenRequest(
            options.User,
            options.Grant,
            options.Glob,
            files.Select(file => Path.GetRelativePath(globRoot, file)).ToList());

        var acquisition = await new SfClassicTokenAcquirer(_runner).AcquireAsync(request, Environment.CurrentDirectory, tokenFile);
        await File.WriteAllTextAsync(acquireLog, acquisition.Output);

        if (!acquisition.IsAcquired)
        {
            Console.Error.WriteLine($"ERROR: could not acquire a token for '{options.User}': {acquisition.Failure}");
            Console.Error.WriteLine($"  get-token output, also in {acquireLog}:");
            Console.Error.WriteLine(acquisition.Output);
            return false;
        }

        foreach (var grantLine in acquisition.GrantLines)
            Console.WriteLine($"  {grantLine}");

        var variables = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["baseUrl"] = options.BaseUrl + options.ApiPath,
            ["accessToken"] = acquisition.Token,
            ["runId"] = Random.Shared.Next(100000, 999999).ToString(),
        };

        foreach (var (key, value) in options.ExtraVars)
            variables[key] = value;

        var builder = new StringBuilder();
        foreach (var (key, value) in variables)
            builder.Append(key).Append('=').Append(value).Append('\n');

        // Under the log directory, never in the repo: it holds a live bearer token.
        await File.WriteAllTextAsync(envFile, builder.ToString());
        return true;
    }

    private static List<string> MatchFiles(string pattern, out string root)
    {
        var normalised = pattern.Replace('\\', '/');
        root = Environment.CurrentDirectory;

        // An absolute pattern is split into its literal directory prefix and the rest, because
        // the matcher only walks a relative pattern beneath a root it is given.
        if (Path.IsPathRooted(normalised))
        {
            var firstWildcard = normalised.IndexOfAny(['*', '?']);
            var literalEnd = firstWildcard < 0 ? normalised.Length : normalised.LastIndexOf('/', firstWildcard);
            if (literalEnd > 0)
            {
                root = normalised[..literalEnd];
                normalised = normalised[(literalEnd + 1)..];
            }
        }

        var matcher = new Matcher(StringComparison.OrdinalIgnoreCase);
        matcher.AddInclude(normalised);

        if (!Directory.Exists(root))
            return [];

        var result = matcher.GetResultsInFullPath(root).ToList();
        result.Sort(StringComparer.OrdinalIgnoreCase);
        return result;
    }

    private static string MakeSlug(string root, string file)
    {
        // Two files called 1-create.hurl in different test-case folders must not share a log,
        // so the slug carries enough of the path to stay unique.
        var relative = Path.GetRelativePath(root, file);
        var withoutExtension = relative.EndsWith(".hurl", StringComparison.OrdinalIgnoreCase)
            ? relative[..^5]
            : relative;

        var slug = withoutExtension.Replace('\\', '-').Replace('/', '-');
        foreach (var invalid in Path.GetInvalidFileNameChars())
            slug = slug.Replace(invalid, '-');

        return slug;
    }

    private async Task<string> CheckHealth(string baseUrl)
    {
        try
        {
            using var http = new HttpClient(_healthHandler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(15) };
            var response = await http.GetAsync(baseUrl.TrimEnd('/') + "/healthz");
            return ((int)response.StatusCode).ToString();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return ex is TaskCanceledException ? "timeout" : $"unreachable: {ex.Message}";
        }
    }

    private static void RedactJwts(string file)
    {
        if (!File.Exists(file))
            return;

        var content = File.ReadAllText(file);
        var redacted = Regex.Replace(content, JWT_PATTERN, "<redacted-jwt>");
        if (!ReferenceEquals(content, redacted) && content != redacted)
            File.WriteAllText(file, redacted);
    }

    private static string CountRequests(string file)
    {
        if (!File.Exists(file))
            return "?";

        var count = File.ReadLines(file).Count(line => line.TrimEnd() == "* Request:");
        return count.ToString();
    }

    private static List<string> ExtractErrors(string file)
    {
        var output = new List<string>();
        if (!File.Exists(file))
            return output;

        var lines = File.ReadAllLines(file);
        for (var i = 0; i < lines.Length && output.Count < 50; i++)
        {
            if (!lines[i].StartsWith("error:", StringComparison.Ordinal))
                continue;

            for (var j = i; j < Math.Min(i + 6, lines.Length) && output.Count < 50; j++)
                output.Add(lines[j]);
            output.Add("");
        }

        return output;
    }

    private static Options ParseArgs(string[] args, out string? error)
    {
        error = null;
        var options = new Options();

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];

            if (arg.StartsWith("baseurl=", StringComparison.OrdinalIgnoreCase))
                options.BaseUrl = arg[8..].TrimEnd('/');
            else if (arg.StartsWith("user=", StringComparison.OrdinalIgnoreCase))
                options.User = arg[5..];
            else if (arg.StartsWith("grant=", StringComparison.OrdinalIgnoreCase))
                options.Grant = arg[6..];
            else if (arg.StartsWith("glob=", StringComparison.OrdinalIgnoreCase))
                options.Glob = arg[5..];
            else if (arg == "--output" && i + 1 < args.Length)
                options.OutputDir = args[++i];
            else if (arg == "--api-path" && i + 1 < args.Length)
                options.ApiPath = "/" + args[++i].Trim('/');
            else if (arg == "--var" && i + 1 < args.Length)
            {
                var pair = args[++i];
                var split = pair.IndexOf('=');
                if (split <= 0)
                {
                    error = $"--var expects K=V, got '{pair}'";
                    return options;
                }
                options.ExtraVars[pair[..split]] = pair[(split + 1)..];
            }
            else if (arg == "--continue")
                options.ContinueOnFailure = true;
            else if (arg == "--no-test")
                options.NoTest = true;
            else if (arg == "--keep-env")
                options.KeepEnv = true;
            else if (arg == "--list")
                options.ListOnly = true;
            else
            {
                error = $"unrecognised argument '{arg}'. Run 'gavin run-hurl help'.";
                return options;
            }
        }

        return options;
    }

    private static int Abort(string message)
    {
        Console.Error.WriteLine($"ERROR: {message}");
        return 2;
    }

    private sealed class Options
    {
        public string BaseUrl = "";
        public string User = "";
        public string Grant = "";
        public string Glob = "";
        public string ApiPath = "";
        public string? OutputDir;
        public Dictionary<string, string> ExtraVars = new(StringComparer.Ordinal);
        public bool ContinueOnFailure;
        public bool NoTest;
        public bool KeepEnv;
        public bool ListOnly;
    }
}
