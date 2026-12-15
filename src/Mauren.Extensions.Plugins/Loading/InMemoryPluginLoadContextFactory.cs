using System;
using System.Reflection;
using System.Runtime.Loader;
using Mauren.Extensions.Plugins.Internal;
using Microsoft.Extensions.FileProviders;

namespace Mauren.Extensions.Plugins;

/// <summary>
/// An <see cref="IPluginLoadContextFactory"/> that loads managed plugin assemblies and optional
/// symbol files via streams so original managed files on disk are never locked.
/// </summary>
public sealed class InMemoryPluginLoadContextFactory : IPluginLoadContextFactory
{
    /// <summary>
    /// Indicates whether sibling <c>.pdb</c> symbol files should be loaded alongside managed assemblies.
    /// </summary>
    private readonly Boolean _loadSymbols;

    /// <summary>
    /// Optional assembly sharing options forwarded to created load contexts.
    /// </summary>
    private readonly PluginAssemblySharingOptions? _sharingOptions;

    /// <summary>
    /// Initializes a new instance of the <see cref="InMemoryPluginLoadContextFactory"/> class.
    /// </summary>
    ///
    /// <param name="loadSymbols">
    /// <see langword="true"/> to load sibling <c>.pdb</c> symbol files when present;
    /// otherwise, <see langword="false"/>. Defaults to <see langword="true"/>.
    /// </param>
    ///
    /// <param name="sharingOptions">
    /// Optional <see cref="PluginAssemblySharingOptions"/> controlling how plugin load contexts
    /// share assemblies with the host's default load context.
    /// </param>
    public InMemoryPluginLoadContextFactory(Boolean loadSymbols = true,
        PluginAssemblySharingOptions? sharingOptions = null)
    {
        _loadSymbols = loadSymbols;
        _sharingOptions = sharingOptions;
    }

    /// <inheritdoc />
    public PluginLoadResult Load(IFileInfo fileInfo)
    {
        ArgumentNullException.ThrowIfNull(fileInfo);

        InMemoryPluginLoadContext loadContext = new(fileInfo.PhysicalPath, fileInfo.Name, _loadSymbols,
            sharingOptions: _sharingOptions);

        try
        {
            Assembly entryAssembly = loadContext.LoadEntryAssembly(fileInfo);
            return new PluginLoadResult(loadContext, entryAssembly);
        }
        catch
        {
            loadContext.Unload();
            throw;
        }
    }
}
