using System.Reflection;
using System.Runtime.Loader;

namespace BoldMigrate.Engine.Conversion;

/// <summary>
/// Isolated <see cref="AssemblyLoadContext"/> for an Office converter plugin assembly
/// (<c>BoldMigrate.Workers.Word.dll</c> or <c>BoldMigrate.Workers.Ppt.dll</c>). Resolves managed
/// dependencies and native runtime binaries from the plugin's own directory and <c>.deps.json</c>
/// so mutually incompatible Syncfusion (16.x vs 28.2.3) and BoldReports (5.x vs 15.x) versions never
/// collide inside the host process, while sharing <c>BoldMigrate.Workers.Protocol</c> types across
/// the boundary via the default load context.
/// </summary>
internal sealed class OfficePluginLoadContext : AssemblyLoadContext
{
    private const string SharedProtocolAssemblyName = "BoldMigrate.Workers.Protocol";

    private readonly AssemblyDependencyResolver _resolver;
    private readonly string _pluginDirectory;

    public OfficePluginLoadContext(string pluginAssemblyPath)
        : base(name: Path.GetFileNameWithoutExtension(pluginAssemblyPath), isCollectible: false)
    {
        var fullPath = Path.GetFullPath(pluginAssemblyPath);
        _resolver = new AssemblyDependencyResolver(fullPath);
        _pluginDirectory = Path.GetDirectoryName(fullPath) ?? AppContext.BaseDirectory;
    }

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        if (string.Equals(assemblyName.Name, SharedProtocolAssemblyName, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var assemblyPath = _resolver.ResolveAssemblyToPath(assemblyName);
        if (!string.IsNullOrEmpty(assemblyPath) && File.Exists(assemblyPath))
        {
            return LoadFromAssemblyPath(assemblyPath);
        }

        if (!string.IsNullOrEmpty(assemblyName.Name))
        {
            var localCandidate = Path.Combine(_pluginDirectory, assemblyName.Name + ".dll");
            if (File.Exists(localCandidate))
            {
                return LoadFromAssemblyPath(localCandidate);
            }
        }

        return null;
    }

    protected override nint LoadUnmanagedDll(string unmanagedDllName)
    {
        var libraryPath = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
        if (!string.IsNullOrEmpty(libraryPath) && File.Exists(libraryPath))
        {
            return LoadUnmanagedDllFromPath(libraryPath);
        }

        return nint.Zero;
    }
}
