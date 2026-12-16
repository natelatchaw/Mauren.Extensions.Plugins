using System.Runtime.Loader;
using Microsoft.Extensions.FileProviders;

namespace Mauren.Extensions.Plugins;

/// <summary>
/// Defines a factory for creating and initializing isolated
/// <see cref="AssemblyLoadContext"/> instances for plugin assemblies.
/// </summary>
public interface IPluginLoadContextFactory
{
    /// <summary>
    /// Creates an isolated <see cref="AssemblyLoadContext"/> and loads
    /// the assembly represented by the specified <paramref name="fileInfo"/> instance.
    /// </summary>
    ///
    /// <param name="fileInfo">
    /// The <see cref="IFileInfo"/> representing the target assembly file to load.
    /// </param>
    ///
    /// <returns>
    /// A <see cref="PluginLoadResult"/> containing the isolated <see cref="AssemblyLoadContext"/>
    /// and the exact entry-point <see cref="System.Reflection.Assembly"/> that was loaded.
    /// </returns>
    PluginLoadResult Load(IFileInfo fileInfo);
}
