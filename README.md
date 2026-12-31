# gavin CLI

A plugin-based CLI toolkit. The `gavin` exe discovers plugins from a `plugins/` folder alongside itself and loads them dynamically via the `IGavinPlugin` interface.

## Publishing

Each project has `PublishDir` baked into its csproj. One command publishes everything:

```bash
dotnet publish gtool.slnx -c Release
```

Output lands in `Publish/` with plugins in `Publish/plugins/<name>/`.

## Building (dev)

```bash
dotnet build gtool.slnx
```

## Project layout

- `gavin.sdk/` -- Defines `IGavinPlugin` (Command, Description, HelpText, RunAsync). Referenced by the host and every plugin.
- `gavin.lib/` -- Shared utility library available to all plugins. Contains `MarkdownConverter` (Markdig wrapper). Shared across the plugin boundary by the host's `PluginLoadContext`.
- `gavin/` -- Host exe. Discovers and loads plugins from `plugins/*/`. Dispatches `gavin <command> [args...]` to the matching plugin.
- `upsert-pbi/` -- Create/update ADO PBIs from HTML field files.
- `create-branch/` -- Create a local branch off main/master with same-named remote tracking.
- `docker-build/` -- Build a Dockerfile locally with the GitHub NuGet feed credential from the credential store, after Windows Hello approval. Build only: never pushes or runs the image.
- `locate-prs/` -- Find PRs awaiting review, dedupe against kanban board, create cards.
- `post-pr/` -- Post a review to a GitHub PR. Takes repo, pr number, body file path, and state.

## Adding a new plugin

1. Create a class library project referencing `gavin.sdk` (and `gavin.lib` if you need shared utilities).
2. Implement `IGavinPlugin`:

```csharp
using Gavin.Sdk;

public sealed class MyPlugin : IGavinPlugin
{
    public string Command => "my-command";
    public string Description => "Does something useful";
    public string HelpText => "Usage: gavin my-command [args]";

    public Task<int> RunAsync(string[] args)
    {
        // your logic here
        return Task.FromResult(0);
    }
}
```

3. Add `<PublishDir>$(MSBuildThisFileDirectory)..\Publish\plugins\<name>\</PublishDir>` to the csproj.
4. Add the project to `gtool.slnx`.

## CLI usage

```
gavin help                      -- list all plugins
gavin <command> [args...]       -- run a plugin
gavin <command> help            -- show plugin help text
```

## Hot-loading

The host watches `plugins/` with a `FileSystemWatcher`. If a new plugin folder appears at runtime, it is loaded immediately and an OS toast notification fires to confirm.
