using System;
using System.Reflection;
using System.Runtime.Loader;
using Mauren.Extensions.Plugins.Internal;
using Microsoft.Extensions.FileProviders;

namespace Mauren.Extensions.Plugins;

/// <summary>
/// Default <see cref="IPluginLoadContextFactory"/> that loads plugin assemblies directly from disk
/// using <see cref="AssemblyLoadContext.LoadFromAssemblyPath"/>.
/// </summary>
public sealed class PluginLoadContextFactory : IPluginLoadContextFactory
{
    /// <summary>
    /// Optional assembly sharing options forwarded to created load contexts.
    /// </summary>
    private readonly PluginAssemblySharingOptions? _sharingOptions;

    /// <summary>
    /// Initializes a new instance of the <see cref="PluginLoadContextFactory"/> class.
    /// </summary>
    ///
    /// <param name="sharingOptions">
    /// Optional <see cref="PluginAssemblySharingOptions"/> controlling how plugin load contexts
    /// share assemblies with the host's default load context.
    /// </param>
    public PluginLoadContextFactory(PluginAssemblySharingOptions? sharingOptions = null)
    {
        _sharingOptions = sharingOptions;
    }

    /// <inheritdoc/>
    public PluginLoadResult Load(IFileInfo fileInfo)
    {
        ArgumentNullException.ThrowIfNull(fileInfo);

        // If the file provider does not support physical paths
        if (String.IsNullOrEmpty(fileInfo.PhysicalPath))
            throw new ArgumentException("The provided file does not provide physical path information.",
                nameof(fileInfo));

        // Construct a new load context for the provided assembly file
        AssemblyLoadContext pluginLoadContext =
            new PluginLoadContext(fileInfo.PhysicalPath, fileInfo.Name, sharingOptions: _sharingOptions);

        try
        {
            // Load the contents of the assembly file
            Assembly entryAssembly = pluginLoadContext.LoadFromAssemblyPath(fileInfo.PhysicalPath);

            // Return the context and exact entry assembly
            return new PluginLoadResult(pluginLoadContext, entryAssembly);
        }
        catch (Exception)
        {
            // Unload the context
            pluginLoadContext.Unload();

            // Throw exception
            throw;
        }
    }
}
