using System.Diagnostics;
using Gavin.Sdk;

namespace Gavin.Plugins.CheckPort;

public sealed class CheckPortPlugin : IGavinPlugin
{
    public string Command => "check-port";
    public string Description => "Check whether a TCP port is listening, and by which process";

    public string HelpText => """
        Usage: gavin check-port <port>

        Reports whether the given TCP port has a LISTENING socket, and if so,
        the owning process id and name. Does not kill anything -- just reports.

        Exit code: 0 if free, 1 if in use, 2 on a usage/runtime error. That
        makes it usable as a shell condition too.
        """;

    public async Task<int> RunAsync(string[] args)
    {
        if (args.Length != 1 || !int.TryParse(args[0], out var port) || port is <= 0 or > 65535)
            return Error("Usage: gavin check-port <port>");

        var (exitCode, stdout, stderr) = await RunNetstat();
        if (exitCode != 0)
        {
            Console.Error.WriteLine("Failed to run netstat:");
            Console.Error.WriteLine(stderr);
            return 2;
        }

        var owners = new List<int>();

        foreach (var line in stdout.Split('\n'))
        {
            var trimmed = line.Trim();
            if (!trimmed.StartsWith("TCP", StringComparison.OrdinalIgnoreCase))
                continue;

            var columns = trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (columns.Length < 5)
                continue;

            if (!string.Equals(columns[3], "LISTENING", StringComparison.OrdinalIgnoreCase))
                continue;

            var localAddress = columns[1];
            var lastColon = localAddress.LastIndexOf(':');
            if (lastColon < 0 || !int.TryParse(localAddress[(lastColon + 1)..], out var localPort))
                continue;

            if (localPort != port)
                continue;

            if (int.TryParse(columns[4], out var pid))
                owners.Add(pid);
        }

        var distinctOwners = owners.Distinct().ToList();

        if (distinctOwners.Count == 0)
        {
            Console.WriteLine($"port {port}: free");
            return 0;
        }

        foreach (var pid in distinctOwners)
        {
            var name = "(unknown, already exited?)";
            try
            {
                name = Process.GetProcessById(pid).ProcessName;
            }
            catch
            {
            }

            Console.WriteLine($"port {port}: in use by PID {pid} ({name})");
        }

        return 1;
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunNetstat()
    {
        var psi = new ProcessStartInfo("netstat")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-ano");
        psi.ArgumentList.Add("-p");
        psi.ArgumentList.Add("TCP");

        using var proc = Process.Start(psi)!;
        var stdout = await proc.StandardOutput.ReadToEndAsync();
        var stderr = await proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        return (proc.ExitCode, stdout, stderr);
    }

    private static int Error(string message)
    {
        Console.Error.WriteLine(message);
        return 2;
    }
}
