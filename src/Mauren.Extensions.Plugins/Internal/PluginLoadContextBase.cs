using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;

namespace Mauren.Extensions.Plugins.Internal;

/// <summary>
/// Base <see cref="AssemblyLoadContext"/> providing shared host-assembly forwarding,
/// dependency resolution, and unmanaged library loading for isolated plugins.
/// </summary>
internal abstract class PluginLoadContextBase : AssemblyLoadContext
{
    /// <summary>
    /// Optional <see cref="AssemblyDependencyResolver"/> initialized from the entry-point assembly path.
    /// </summary>
    private readonly AssemblyDependencyResolver? _resolver;

    /// <summary>
    /// Optional directory containing the entry-point assembly, used as a fallback when no <c>.deps.json</c> is present.
    /// </summary>
    private readonly String? _baseDirectory;

    /// <summary>
    /// Initializes a new instance of the <see cref="PluginLoadContextBase"/> class.
    /// </summary>
    ///
    /// <param name="assemblyPath">
    /// The optional physical path to the plugin's entry-point assembly used to initialize
    /// dependency resolution.
    /// </param>
    ///
    /// <param name="name">
    /// An optional friendly name for the load context.
    /// </param>
    ///
    /// <param name="isCollectible">
    /// <see langword="true"/> to enable <see cref="AssemblyLoadContext.Unload"/>;
    /// otherwise, <see langword="false"/>. Defaults to <see langword="true"/>.
    /// </param>
    protected PluginLoadContextBase(String? assemblyPath, String? name, Boolean isCollectible = true)
        : base(name, isCollectible)
    {
        if (!String.IsNullOrEmpty(assemblyPath))
        {
            _resolver = new AssemblyDependencyResolver(assemblyPath);
            _baseDirectory = Path.GetDirectoryName(assemblyPath);
        }
    }

    /// <inheritdoc />
    protected override Assembly? Load(AssemblyName assemblyName)
    {
        // Reuse host-loaded assemblies (such as shared contract interfaces) to preserve type identity
        Assembly? loadedAssembly = AssemblyLoadContext.Default.Assemblies
            .FirstOrDefault(assembly => String.Equals(assembly.GetName().Name, assemblyName.Name, StringComparison.OrdinalIgnoreCase));

        if (loadedAssembly is not null)
        {
            return loadedAssembly;
        }

        String? assemblyPath = _resolver?.ResolveAssemblyToPath(assemblyName);

        // Fallback for plugins without a .deps.json file that ship sibling dependency DLLs
        if (assemblyPath is null && _baseDirectory is not null && !String.IsNullOrEmpty(assemblyName.Name))
        {
            String candidatePath = Path.Combine(_baseDirectory, $"{assemblyName.Name}.dll");
            if (File.Exists(candidatePath))
            {
                assemblyPath = candidatePath;
            }
        }

        return assemblyPath is not null
            ? LoadFromResolvedPath(assemblyPath)
            : null;
    }

    /// <summary>
    /// Loads a resolved dependency assembly from <paramref name="assemblyPath"/> using this context's loading strategy.
    /// </summary>
    ///
    /// <param name="assemblyPath">
    /// The full file-system path to the resolved assembly.
    /// </param>
    ///
    /// <returns>
    /// The loaded <see cref="Assembly"/>.
    /// </returns>
    protected abstract Assembly LoadFromResolvedPath(String assemblyPath);

    /// <inheritdoc />
    protected override IntPtr LoadUnmanagedDll(String unmanagedDllName)
    {
        String? libraryPath = _resolver?.ResolveUnmanagedDllToPath(unmanagedDllName);
        return libraryPath is not null
            ? LoadUnmanagedDllFromPath(libraryPath)
            : IntPtr.Zero;
    }
}
