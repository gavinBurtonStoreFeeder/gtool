using System.Reflection;
using System.Runtime.Loader;
using Gavin.Sdk;

namespace Gavin;

public sealed class PluginLoadContext : AssemblyLoadContext
{
    private readonly AssemblyDependencyResolver _resolver;

    public PluginLoadContext(string pluginPath) : base(isCollectible: false)
    {
        _resolver = new AssemblyDependencyResolver(pluginPath);
    }

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        if (assemblyName.Name is "gavin.sdk" or "gavin.lib")
            return null;

        var path = _resolver.ResolveAssemblyToPath(assemblyName);
        return path is not null ? LoadFromAssemblyPath(path) : null;
    }
}

public static class PluginLoader
{
    public static List<IGavinPlugin> LoadPluginsFromDirectory(string pluginsRoot)
    {
        var plugins = new List<IGavinPlugin>();
        if (!Directory.Exists(pluginsRoot))
            return plugins;

        foreach (var dir in Directory.GetDirectories(pluginsRoot))
        {
            plugins.AddRange(LoadPluginsFromFolder(dir));
        }

        return plugins;
    }

    public static List<IGavinPlugin> LoadPluginsFromFolder(string folder)
    {
        var plugins = new List<IGavinPlugin>();
        foreach (var dll in Directory.GetFiles(folder, "*.dll"))
        {
            try
            {
                var context = new PluginLoadContext(dll);
                var assembly = context.LoadFromAssemblyPath(Path.GetFullPath(dll));

                foreach (var type in assembly.GetTypes())
                {
                    if (typeof(IGavinPlugin).IsAssignableFrom(type) && !type.IsInterface && !type.IsAbstract)
                    {
                        if (Activator.CreateInstance(type) is IGavinPlugin plugin)
                            plugins.Add(plugin);
                    }
                }
            }
            catch
            {
            }
        }

        return plugins;
    }
}
