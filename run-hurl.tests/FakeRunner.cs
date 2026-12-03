using System.Net;
using Gavin.Plugins.RunHurl;

namespace RunHurl.Tests;

public sealed record RunnerCall(string FileName, IReadOnlyList<string> Arguments);

public sealed class FakeRunner : IProcessRunner
{
    public int GetTokenExitCode { get; init; }
    public string? TokenToWrite { get; init; }
    public string GetTokenOutput { get; init; } = "";
    public List<RunnerCall> Calls { get; } = [];

    public IEnumerable<RunnerCall> HurlFileRuns =>
        Calls.Where(call => call.FileName == "hurl" && !call.Arguments.Contains("--version"));

    public RunnerCall GetTokenCall => Calls.Single(call => call.FileName == SfClassicTokenAcquirer.Executable);

    public Task<ProcessRun> RunAsync(string fileName, IReadOnlyList<string> arguments, string workingDirectory)
    {
        Calls.Add(new RunnerCall(fileName, arguments.ToList()));

        if (fileName == "hurl")
            return Task.FromResult(arguments.Contains("--version")
                ? new ProcessRun(true, 0, "hurl 6.1.1 (fake)\n")
                : new ProcessRun(true, 0, ""));

        if (fileName != SfClassicTokenAcquirer.Executable)
            throw new InvalidOperationException($"unexpected process {fileName}");

        if (GetTokenExitCode == ProcessRun.NotStartedExitCode)
            return Task.FromResult(ProcessRun.NotStarted(fileName, "The system cannot find the file specified."));

        if (TokenToWrite is not null)
        {
            var outIndex = arguments.ToList().IndexOf("--out");
            File.WriteAllText(arguments[outIndex + 1], TokenToWrite);
        }

        return Task.FromResult(new ProcessRun(true, GetTokenExitCode, GetTokenOutput));
    }
}

public sealed class HealthyHandler : HttpMessageHandler
{
    public int Requests { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests++;
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
    }
}
