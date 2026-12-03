namespace Gavin.Plugins.RunHurl;

public sealed record TokenRequest(string User, string Grant, string Glob, IReadOnlyList<string> HurlFiles);

public sealed record TokenAcquisition(bool IsAcquired, string Token, string Failure, IReadOnlyList<string> GrantLines, string Output)
{
    public static TokenAcquisition Acquired(string token, IReadOnlyList<string> grantLines, string output) =>
        new(true, token, "", grantLines, output);

    public static TokenAcquisition Refused(string failure, string output) =>
        new(false, "", failure, [], output);
}

public static class GetTokenExitCodes
{
    public const int Issued = 0;
    public const int EndpointFailed = 1;
    public const int BadUsage = 2;
    public const int Denied = 3;
    public const int AnsweredWithMessage = 4;
    public const int VerificationFailed = 5;
    public const int PersonaNotStored = 6;

    public static string Describe(int exitCode) => exitCode switch
    {
        Issued => "token issued",
        EndpointFailed => "the token endpoint refused the request or could not be reached, or --out could not be written",
        BadUsage => "bad usage: get-token did not accept the arguments run-hurl sent",
        Denied => "denied: the approval was refused, closed, or had no answer before the consent window timed out",
        AnsweredWithMessage => "answered with a message instead of an approval; the message is in the output below",
        VerificationFailed => "Windows Hello was not verified, or had no answer within its time limit",
        PersonaNotStored => "the persona is not stored, and the window offering to store it was cancelled",
        ProcessRun.NotStartedExitCode => "get-token could not be started; check it is on PATH",
        _ => "an exit code get-token does not document",
    };
}

public sealed class SfClassicTokenAcquirer(IProcessRunner runner)
{
    public const string Executable = "get-token";
    public const string Service = "sfclassic-service-token";
    public const string AgentName = "run-hurl";
    public const int MaxFilesNamedInReason = 10;
    public const string GrantLinePrefix = "Grant:";

    public static string ListCommand => $"{Executable} {Service} list";

    public static List<string> CommandArguments(TokenRequest request, string tokenFile)
    {
        var arguments = new List<string> { Service, $"user={request.User}" };

        if (request.Grant.Length > 0)
            arguments.Add($"grant={request.Grant}");

        arguments.Add($"agent={AgentName}");
        arguments.Add($"reason={Reason(request)}");
        arguments.Add("--out");
        arguments.Add(tokenFile);
        return arguments;
    }

    public static string Reason(TokenRequest request)
    {
        var count = request.HurlFiles.Count;
        var named = request.HurlFiles.Take(MaxFilesNamedInReason);
        var list = string.Join(", ", named);
        if (count > MaxFilesNamedInReason)
            list += $", and {count - MaxFilesNamedInReason} more";

        var noun = count == 1 ? "file" : "files";
        return $"Run {count} hurl {noun} as {request.User}, matched by '{request.Glob}': {list}";
    }

    public async Task<TokenAcquisition> AcquireAsync(TokenRequest request, string workingDirectory, string tokenFile)
    {
        var run = await runner.RunAsync(Executable, CommandArguments(request, tokenFile), workingDirectory);

        if (run.ExitCode != GetTokenExitCodes.Issued)
        {
            TempFile.Delete(tokenFile);
            return TokenAcquisition.Refused(
                $"{Executable} {Service} exited {run.ExitCode}: {GetTokenExitCodes.Describe(run.ExitCode)}",
                run.Output);
        }

        if (!File.Exists(tokenFile))
            return TokenAcquisition.Refused($"{Executable} {Service} exited 0 but wrote no token file at {tokenFile}", run.Output);

        var token = (await File.ReadAllTextAsync(tokenFile)).Trim();
        TempFile.Delete(tokenFile);

        if (token.Length == 0)
            return TokenAcquisition.Refused($"{Executable} {Service} exited 0 but the token file at {tokenFile} was empty", run.Output);

        var grantLines = run.Output
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.StartsWith(GrantLinePrefix, StringComparison.Ordinal))
            .ToList();

        return TokenAcquisition.Acquired(token, grantLines, run.Output);
    }
}

public static class TempFile
{
    public static void Delete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"WARNING: could not delete {path}: {ex.Message}");
        }
    }
}
