# gtool -- gavin CLI toolkit

A plugin-based CLI. The host exe is `gavin`. Plugins live in subfolders under `plugins/` next to the published exe and are discovered at startup via the `IGavinPlugin` interface in `gavin.sdk`.

## Project layout

- `gavin.sdk/` -- Defines `IGavinPlugin` (Command, Description, HelpText, RunAsync). Referenced by the host and every plugin.
- `gavin.lib/` -- Shared utility library available to all plugins. Contains `MarkdownConverter` (Markdig wrapper), `AdoFields` and other shared helpers. Shared across the plugin boundary by `PluginLoadContext`.
- `gavin.lib/AdoFields.cs` -- **The** work item field map: friendly key, ADO reference name, true label, and a warning where the reference name lies. Read (`show-pbi`) and write (`upsert-pbi`) both bind to it, so a field can never mean one thing on the way in and another on the way out. Address fields by key, never by reference name.
- `gavin/` -- Host exe. Discovers and loads plugins from `plugins/*/`. Dispatches `gavin <command> [args...]` to the matching plugin.
- `upsert-pbi/` -- Create/update ADO PBIs from content files (HTML or markdown). Invokes `az` via Python directly (not az.cmd) to avoid cmd.exe multi-line argument truncation.
- `show-pbi/` -- Read ADO work items. Compact summary by default so many ids can be read at once without flooding an LLM's context; `--field <key>` for one raw field (same keys `upsert-pbi` writes), `--list-fields`, `--json`.
- `create-branch/` -- Create a local branch off main/master with same-named remote tracking.
- `locate-prs/` -- Find PRs awaiting review, dedupe against kanban board, create cards. Subcommands: `locate`, `plan`, `create`.
- `post-pr/` -- Post a review (approve, request-changes, comment) to a GitHub PR. Reads body from a file, calls `gh pr review` internally. The project name and the command differ: it publishes to `plugins/post-code-review/` and registers as `gavin post-code-review` (alias `pcr`).
- `run-hurl/` -- Run `.hurl` files against a running API. Takes `baseurl=`, `user=` and a `glob=`, and does the rest: acquires the token by shelling out to the host's own `get-sfclassic-service-token` (so the grant and the secrets live in one plugin), checks `/healthz` first, expands the glob in sorted order, runs each file exactly once with `--jobs 1 --very-verbose`, and redacts every JWT from the logs because `--very-verbose` echoes the `Authorization` header.
- `list-prs/` -- List PRs across repos (default: every non-archived, non-fork repo in the org) with a review status computed from each PR's real review history via `gh pr list`, not `gh search prs` (whose `review:` qualifier has been observed to miss reviews that are current and match the head commit). TSV output: `changes-requested-current` / `approved-current` / `stale-review` / `commented-only` / `unreviewed`.
- `github-reply/` -- Reply to a GitHub entity, given the browser url of the thing you are answering and a markdown file. The url fragment is the discriminator, so a factory reads the entity out of it and returns a target that knows both where to POST and whether GitHub even supports threading there: only `#discussion_r` (inline review comment) and `#commitcomment-` have a real reply endpoint, while an issue comment, a submitted review and a bare PR url can only be answered with a new top level comment. `--quote=enable` prefixes the original plus an `@mention` for those non-threaded cases, off by default, and it copes with a `COMMENTED` review whose body is empty because it carried only inline comments. Takes no `repo=` or `pr=`, since the url already carries them and asking twice invites a mismatch. The body is sent as markdown, deliberately not through `MarkdownConverter`, because GitHub renders it itself. The plugin appends the `- Gavin, via Claude Code` signature rather than trusting the caller to remember, and decides whether one is already there by looking at the last non-empty line only, so a signature quoted back from an earlier reply does not suppress the new one. `--dry-run` prints the exact signed body. `gh` is injected as `IGitHubRunner`, and the JSON body reaches `gh api --input` through a temp file rather than an argument so a long reply cannot hit the command line length limit. `github-reply.tests` pins the exact api path for every url shape and asserts that a `--dry-run` records zero calls; its fixtures are real captured GitHub payloads, which is how the empty review body case was found. Named for its domain rather than just `reply`, since a gavin command that reads as a generic verb would collide with the next thing that needs replying to.
- `set-state/` -- Move work items to a state. No state list is hard coded: the allowed states are fetched per work item type on first use, because the types genuinely differ (a Bug and a PBI have the same sixteen in different orders, a Feature has only six with no Code Review, Test Planning, Testing or Ready For Live). Matching is case-insensitive and trimmed, since the process itself is inconsistent about "Ready for Development" versus "Ready For Live". An item already in the target state is left alone rather than gaining a revision. `az` is injected as `IAzRunner`, so `set-state.tests` exercises every path against a fake that records what was called and, more importantly, what was not.

## Building

```bash
dotnet build gtool.slnx
```

## Publishing

Each project has `PublishDir` baked into its csproj. One command publishes everything:

```bash
dotnet publish gtool.slnx -c Release
```

Output lands in `Publish/` with plugins in `Publish/plugins/<name>/`. Gavin runs `dotnet publish` himself (Claude is not allowed to publish).

**A test project needs `IsPublishable=false`, not `IsPackable=false`.** `IsPackable` only governs `dotnet pack`, so a test project carrying just that still publishes on a solution-level `dotnet publish`: it lands its own `bin/Release/net10.0/publish/` holding 141 files, including the plugin under test and `gavin.sdk.dll` sitting next to `testhost.exe` and xunit. Nothing loads plugins from there, so it never misbehaved, but it is a plugin dll in a folder nothing intends one, and the three test projects were costing 15 of a 20 second publish. `gavin.sdk` and `gavin.lib` already had the property; the test projects now match them. Every project in the solution should have exactly one of `PublishDir` (a plugin, or the host) or `IsPublishable=false` (sdk, lib, tests).

**`dotnet publish` only ever adds folders to `Publish/plugins/`, so a renamed plugin leaves its old self behind and the host loads both.** `PluginLoader` scans every subfolder, so the orphan keeps its old command registered against whatever code it was built from, and `gavin help` lists it indistinguishably from a maintained one. Renaming `reply` to `github-reply` left a `plugins/reply/` holding the pre-rename dll. Worse and older: `plugins/post-pr/` holds a Jul 27 `post-pr.dll` while `plugins/post-code-review/` holds the Aug 6 build of that same assembly, so `gavin post-pr` runs three-week-stale code, and `plugins/create-pbi/` registers a `create-pbi` command whose project does not exist in the solution or on disk at all. **After renaming or removing a plugin, delete its old folder under `Publish/plugins/` by hand.** When auditing, compare the folder list against the projects that declare a `PublishDir`: a folder with no project behind it is rot, not a feature.

## Adding a new plugin

1. Create a class library project referencing `gavin.sdk` (and `gavin.lib` if you need shared utilities).
2. Implement `IGavinPlugin`.
3. Add `<PublishDir>$(MSBuildThisFileDirectory)..\Publish\plugins\<name>\</PublishDir>` to the csproj.
4. Add the project to `gtool.slnx`.

## How plugin loading works

- `PluginLoader` scans each subfolder of `plugins/` for DLLs containing types that implement `IGavinPlugin`.
- `PluginLoadContext` isolates each plugin's dependencies but shares `gavin.sdk` and `gavin.lib` with the host so type identity matches and shared utilities are loaded once.
- `gavin help` lists all discovered plugins. `gavin <command> help` prints that plugin's `HelpText`.

## CLI usage

```
gavin help                      -- list all plugins
gavin <command> [args...]       -- run a plugin
gavin <command> help            -- show plugin help text
```

## Windows gotchas

- `az` is a `.cmd` batch file wrapping `python.exe -IBm azure.cli`. Plugins invoke `C:\Program Files\Microsoft SDKs\Azure\CLI2\python.exe` directly to bypass cmd.exe, which truncates multi-line arguments.
- `gh` is a real `.exe` at `C:\Program Files\GitHub CLI\gh.exe` so it can be invoked directly.
- `AppContext.BaseDirectory` has a trailing separator on Windows; the host trims it before building the plugins path.

## Current state

Skills updated to use gavin plugins instead of bash/node scripts:
- `upsert-pbi` skill -> `gavin upsert-pbi`
- `create-branch` skill -> `gavin create-branch`
- `locate-pull-requests` skill -> `gavin locate-prs`
- `sfclassic-service-code-review` skill -> `gavin run-hurl`, replacing `scripts/run-hurl.sh`

**A class library does not copy its NuGet dependencies into `bin/`, but `dotnet publish` does copy them into `PublishDir`.** So a plugin's `bin/Debug` looking bare is not a packaging bug: `run-hurl/bin/Debug` has no `Microsoft.Extensions.FileSystemGlobbing.dll` while `Publish/plugins/run-hurl/` does. Check the published folder before adding `CopyLocalLockFileAssemblies`.
