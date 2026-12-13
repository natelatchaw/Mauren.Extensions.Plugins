using System;
using System.IO;
using System.Reflection;
using Microsoft.Extensions.FileProviders;

namespace Mauren.Extensions.Plugins.Internal;

/// <summary>
/// A collectible <see cref="PluginLoadContextBase"/> that loads managed assemblies (and optional PDB symbols)
/// through streams so managed files on disk are never locked.
/// </summary>
internal sealed class InMemoryPluginLoadContext : PluginLoadContextBase
{
    /// <summary>
    /// Indicates whether sibling <c>.pdb</c> symbol files should be loaded alongside managed assemblies.
    /// </summary>
    private readonly Boolean _loadSymbols;

    /// <summary>
    /// Initializes a new instance of the <see cref="InMemoryPluginLoadContext"/> class.
    /// </summary>
    ///
    /// <param name="assemblyPath">
    /// The optional physical path to the entry-point assembly used for dependency resolution.
    /// </param>
    ///
    /// <param name="name">
    /// An optional friendly name for the load context.
    /// </param>
    ///
    /// <param name="loadSymbols">
    /// <see langword="true"/> to load sibling <c>.pdb</c> symbol files when present;
    /// otherwise, <see langword="false"/>.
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
    public InMemoryPluginLoadContext(String? assemblyPath, String? name, Boolean loadSymbols,
        Boolean isCollectible = true, PluginAssemblySharingOptions? sharingOptions = null) : base(assemblyPath, name,
        isCollectible, sharingOptions)
    {
        _loadSymbols = loadSymbols;
    }

    /// <summary>
    /// Loads the entry-point plugin assembly from <paramref name="fileInfo"/> into memory.
    /// </summary>
    ///
    /// <param name="fileInfo">
    /// The <see cref="IFileInfo"/> representing the entry-point plugin assembly.
    /// </param>
    ///
    /// <returns>
    /// The loaded entry-point <see cref="Assembly"/>.
    /// </returns>
    public Assembly LoadEntryAssembly(IFileInfo fileInfo)
    {
        if (!String.IsNullOrEmpty(fileInfo.PhysicalPath))
        {
            return LoadFromResolvedPath(fileInfo.PhysicalPath);
        }

        // Virtual / non-physical IFileInfo fallback (e.g. EmbeddedFileProvider)
        using Stream stream = fileInfo.CreateReadStream();
        return LoadFromStream(stream);
    }

    /// <inheritdoc />
    protected override Assembly LoadFromResolvedPath(String assemblyPath)
    {
        using FileStream assemblyStream = new(assemblyPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        if (_loadSymbols)
        {
            String pdbPath = Path.ChangeExtension(assemblyPath, ".pdb");
            if (File.Exists(pdbPath))
            {
                using FileStream symbolStream = new(pdbPath, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);

                return LoadFromStream(assemblyStream, symbolStream);
            }
        }

        return LoadFromStream(assemblyStream);
    }
}
