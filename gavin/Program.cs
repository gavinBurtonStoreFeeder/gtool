using System.Text.Json;
using Gavin;

var exeDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
var pluginsRoot = Path.Combine(exeDir, "plugins");
var plugins = PluginLoader.LoadPluginsFromDirectory(pluginsRoot);
var aliases = LoadAliases(Path.Combine(exeDir, "appsettings.json"));

if (args.Length == 0 || args[0] is "--help" or "-h" or "help")
{
    Console.WriteLine("gavin - CLI toolkit");
    Console.WriteLine();
    Console.WriteLine("Usage: gavin <command> [args...]");
    Console.WriteLine();

    if (plugins.Count == 0)
    {
        Console.WriteLine("No plugins loaded. Drop plugin folders into plugins/.");
        return 0;
    }

    Console.WriteLine("Commands:");
    foreach (var p in plugins.OrderBy(p => p.Command))
        Console.WriteLine($"  {p.Command,-20} {p.Description}");

    if (aliases.Count > 0)
    {
        Console.WriteLine();
        Console.WriteLine("Aliases:");
        foreach (var (alias, target) in aliases.OrderBy(a => a.Key))
            Console.WriteLine($"  {alias,-20} -> {target}");
    }

    return 0;
}

var command = args[0];
var pluginArgs = args.Skip(1).ToArray();

// Resolve alias: value may be "command" or "command --flag arg" -- first token is the command,
// any remaining tokens are prepended to the user's args.
if (aliases.TryGetValue(command, out var aliasTarget))
{
    var parts = aliasTarget.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    command = parts[0];
    pluginArgs = [.. parts.Skip(1), .. pluginArgs];
}

var plugin = plugins.FirstOrDefault(p => string.Equals(p.Command, command, StringComparison.OrdinalIgnoreCase));

if (plugin is null)
{
    Console.Error.WriteLine($"Unknown command: {command}");
    Console.Error.WriteLine("Run 'gavin help' to see available commands.");
    return 1;
}

if (pluginArgs is ["help" or "--help" or "-h"])
{
    Console.WriteLine(plugin.HelpText);
    return 0;
}

return await plugin.RunAsync(pluginArgs);

static Dictionary<string, string> LoadAliases(string path)
{
    if (!File.Exists(path))
        return [];

    try
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        if (!doc.RootElement.TryGetProperty("Aliases", out var aliasesEl) || aliasesEl.ValueKind != JsonValueKind.Object)
            return [];

        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var prop in aliasesEl.EnumerateObject())
        {
            if (prop.Value.ValueKind == JsonValueKind.String && prop.Value.GetString() is { } target)
                result[prop.Name] = target;
        }
        return result;
    }
    catch
    {
        Console.Error.WriteLine($"Warning: could not parse {path} -- aliases not loaded.");
        return [];
    }
}
