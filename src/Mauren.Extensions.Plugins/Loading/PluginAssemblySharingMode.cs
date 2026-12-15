namespace Mauren.Extensions.Plugins;

/// <summary>
/// Controls how a plugin's <see cref="System.Runtime.Loader.AssemblyLoadContext"/> resolves
/// assemblies that may exist in both the host and the plugin directory.
/// </summary>
public enum PluginAssemblySharingMode
{
    /// <summary>
    /// Reuses any assembly already loaded in <see cref="System.Runtime.Loader.AssemblyLoadContext.Default"/>
    /// before probing the plugin directory. Preserves legacy behavior but prevents plugins from
    /// isolating different versions of host-loaded third-party libraries.
    /// </summary>
    HostFirst,
    
    /// <summary>
    /// Delegates only assemblies listed in <see cref="PluginAssemblySharingOptions.SharedAssemblyNames"/>
    /// to <see cref="System.Runtime.Loader.AssemblyLoadContext.Default"/>. All other dependencies
    /// shipped by the plugin load isolated inside the plugin's load context.
    /// </summary>
    Isolated,
}