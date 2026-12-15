using System;
using System.Reflection;

namespace Mauren.Extensions.Plugins.Internal;

/// <summary>
/// A collectible <see cref="PluginLoadContextBase"/> that loads plugin assemblies and
/// unmanaged DLLs directly from disk.
/// </summary>
internal sealed class PluginLoadContext : PluginLoadContextBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="PluginLoadContext"/> class.
    /// </summary>
    ///
    /// <param name="assemblyPath">
    /// The physical path to the entry-point plugin assembly.
    /// </param>
    ///
    /// <param name="name">
    /// An optional friendly name for the load context.
    /// </param>
    ///
    /// <param name="isCollectible">
    /// <see langword="true"/> to enable unloading; otherwise, <see langword="false"/>.
    /// Defaults to <see langword="true"/>.
    /// </param>
    ///
    /// <param name="sharingOptions">
    /// Optional <see cref="PluginAssemblySharingOptions"/> controlling host assembly sharing.
    /// </param>
    public PluginLoadContext(String assemblyPath, String? name, Boolean isCollectible = true,
        PluginAssemblySharingOptions? sharingOptions = null)
        : base(assemblyPath, name, isCollectible, sharingOptions)
    {
        ArgumentException.ThrowIfNullOrEmpty(assemblyPath);
    }

    /// <inheritdoc />
    protected override Assembly LoadFromResolvedPath(String assemblyPath) => LoadFromAssemblyPath(assemblyPath);
}
