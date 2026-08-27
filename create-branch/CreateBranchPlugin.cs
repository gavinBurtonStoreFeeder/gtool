using System.Diagnostics;
using Gavin.Sdk;

namespace Gavin.Plugins.CreateBranch;

public sealed class CreateBranchPlugin : IGavinPlugin
{
    public string Command => "create-branch";
    public string Description => "Create a local branch off main/master with same-named remote tracking";

    public string HelpText => """
        Usage: gavin create-branch <repo-dir> <branch-name> [--stash]

        Creates a new local branch off origin/main (or origin/master), sets up
        push.autoSetupRemote so a later bare `git push` creates and tracks the
        same-named remote branch, and switches to it.

        Pass --stash to stash a dirty working tree before switching. Without it,
        a dirty tree is an error (changes are NEVER discarded).

        Does NOT push. The printed push command is for the human to run.
        """;

    public async Task<int> RunAsync(string[] args)
    {
        if (args.Length < 2)
            return Error("Usage: gavin create-branch <repo-dir> <branch-name> [--stash]");

        var repo = args[0];
        var branch = args[1];
        var stash = args.Length >= 3 && args[2] == "--stash";

        if (!Directory.Exists(Path.Combine(repo, ".git")) && !File.Exists(Path.Combine(repo, ".git")))
        {
            var (rc, _, _) = await Git(repo, "rev-parse", "--git-dir");
            if (rc != 0)
                return Error($"'{repo}' is not a git repository");
        }

        // Refuse if local branch already exists
        var (refCheck, _, _) = await Git(repo, "show-ref", "--verify", "--quiet", $"refs/heads/{branch}");
        if (refCheck == 0)
            return Error($"Local branch '{branch}' already exists -- choose another name");

        // Fetch origin first (most likely to fail; do it before changing any state)
        Console.WriteLine("Fetching origin...");
        var (fetchRc, _, fetchErr) = await Git(repo, "fetch", "origin");
        if (fetchRc != 0)
        {
            Console.Error.WriteLine("Failed to fetch origin:");
            Console.Error.WriteLine(fetchErr);
            return 1;
        }

        // Pick base: prefer origin/main, else origin/master
        string baseBranch;
        var (mainRc, _, _) = await Git(repo, "show-ref", "--verify", "--quiet", "refs/remotes/origin/main");
        if (mainRc == 0)
            baseBranch = "main";
        else
        {
            var (masterRc, _, _) = await Git(repo, "show-ref", "--verify", "--quiet", "refs/remotes/origin/master");
            if (masterRc == 0)
                baseBranch = "master";
            else
                return Error($"Neither origin/main nor origin/master exists in '{repo}'");
        }

        // Handle dirty tree
        var stashed = false;
        var (_, statusOut, _) = await Git(repo, "status", "--porcelain");
        if (!string.IsNullOrWhiteSpace(statusOut))
        {
            if (stash)
            {
                var (stashRc, _, stashErr) = await Git(repo, "stash", "push", "--include-untracked",
                    "--message", $"create-branch: autostash before {branch}");
                if (stashRc != 0)
                {
                    Console.Error.WriteLine("Failed to stash:");
                    Console.Error.WriteLine(stashErr);
                    return 1;
                }
                stashed = true;
            }
            else
            {
                Console.Error.WriteLine("Working tree has local changes.");
                Console.Error.WriteLine("Re-run with --stash to park them, or handle them yourself first.");
                Console.Error.WriteLine("This tool will NEVER reset or discard your changes.");
                return 1;
            }
        }

        // Set push.autoSetupRemote so a later bare git push tracks the same-named remote
        await Git(repo, "config", "push.autoSetupRemote", "true");

        // Create and switch
        var (switchRc, _, switchErr) = await Git(repo, "switch", "--no-track", "-c", branch, $"origin/{baseBranch}");
        if (switchRc != 0)
        {
            Console.Error.WriteLine("Failed to create branch:");
            Console.Error.WriteLine(switchErr);
            return 1;
        }

        Console.WriteLine();
        Console.WriteLine($"Created and switched to '{branch}' (based on origin/{baseBranch}) in {repo}.");
        if (stashed)
        {
            Console.WriteLine("Your prior changes are stashed. To bring them onto this branch:");
            Console.WriteLine($"    git -C \"{repo}\" stash pop");
        }
        Console.WriteLine();
        Console.WriteLine("No remote branch was created (no push performed). To publish it and set up tracking, run:");
        Console.WriteLine($"    git -C \"{repo}\" push -u origin \"{branch}\"");

        return 0;
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> Git(string repo, params string[] gitArgs)
    {
        var psi = new ProcessStartInfo("git")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-C");
        psi.ArgumentList.Add(repo);
        foreach (var arg in gitArgs)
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
