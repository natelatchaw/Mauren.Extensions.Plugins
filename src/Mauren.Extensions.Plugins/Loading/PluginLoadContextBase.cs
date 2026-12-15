using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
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
    /// The sharing mode controlling whether host-loaded assemblies are reused before probing plugin dependencies.
    /// </summary>
    private readonly PluginAssemblySharingMode _sharingMode;

    /// <summary>
    /// Simple assembly names always delegated to <see cref="AssemblyLoadContext.Default"/>.
    /// </summary>
    private readonly HashSet<String> _sharedAssemblyNames;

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
    ///
    /// <param name="sharingOptions">
    /// Optional <see cref="PluginAssemblySharingOptions"/> controlling host assembly sharing.
    /// When <see langword="null"/>, defaults to <see cref="PluginAssemblySharingMode.Isolated"/>.
    /// </param>
    protected PluginLoadContextBase(String? assemblyPath, String? name, Boolean isCollectible = true,
        PluginAssemblySharingOptions? sharingOptions = null)
        : base(name, isCollectible)
    {
        _sharingMode = sharingOptions?.Mode ?? PluginAssemblySharingMode.Isolated;
        _sharedAssemblyNames = sharingOptions is not null
            ? new HashSet<String>(sharingOptions.SharedAssemblyNames, StringComparer.OrdinalIgnoreCase)
            : new HashSet<String>(StringComparer.OrdinalIgnoreCase);
        
        if (!String.IsNullOrEmpty(assemblyPath))
        {
            _resolver = new AssemblyDependencyResolver(assemblyPath);
            _baseDirectory = Path.GetDirectoryName(assemblyPath);
        }
    }

    /// <inheritdoc />
    protected override Assembly? Load(AssemblyName assemblyName)
    {
        // Explicitly shared assemblies return null so the runtime always delegates to
        // AssemblyLoadContext.Default (even if the host has not lazily loaded them yet)
        if (!String.IsNullOrEmpty(assemblyName.Name) && _sharedAssemblyNames.Contains(assemblyName.Name))
        {
            return null;
        }
        
        // In HostFirst mode, reuse host-loaded assemblies to preserve legacy sharing behavior
        if (_sharingMode == PluginAssemblySharingMode.HostFirst)
        {
            Assembly? loadedAssembly = AssemblyLoadContext.Default.Assemblies
                .FirstOrDefault(assembly =>
                    String.Equals(assembly.GetName().Name, assemblyName.Name, StringComparison.OrdinalIgnoreCase));

            if (loadedAssembly is not null)
                return loadedAssembly;
        }
        
        String? assemblyPath = _resolver?.ResolveAssemblyToPath(assemblyName);

        // Fallback for plugins without a .deps.json file that ship sibling or satellite dependency DLLs
        if (assemblyPath is null && _baseDirectory is not null && !String.IsNullOrEmpty(assemblyName.Name))
        {
            String candidatePath = !String.IsNullOrEmpty(assemblyName.CultureName)
                ? Path.Combine(_baseDirectory, assemblyName.CultureName, $"{assemblyName.Name}.dll")
                : Path.Combine(_baseDirectory, $"{assemblyName.Name}.dll");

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
        if (libraryPath is not null)
        {
            return LoadUnmanagedDllFromPath(libraryPath);
        }

        if (_baseDirectory is not null && !String.IsNullOrEmpty(unmanagedDllName))
        {
            String[] candidates = GetNativeLibraryCandidates(unmanagedDllName);
            foreach (String candidate in candidates)
            {
                String candidatePath = Path.Combine(_baseDirectory, candidate);
                if (File.Exists(candidatePath))
                {
                    return LoadUnmanagedDllFromPath(candidatePath);
                }
            }
        }
        
        return IntPtr.Zero;
    }

    /// <summary>
    /// Returns platform-specific candidate filenames for a sibling unmanaged library.
    /// </summary>
    ///
    /// <param name="unmanagedDllName">
    /// The unmanaged library name requested by the runtime.
    /// </param>
    ///
    /// <returns>
    /// An ordered array of candidate filenames to probe in <see cref="_baseDirectory"/>.
    /// </returns>
    private static String[] GetNativeLibraryCandidates(String unmanagedDllName)
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            return unmanagedDllName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                ? [unmanagedDllName]
                : [$"{unmanagedDllName}.dll", unmanagedDllName];
        }

        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            return [unmanagedDllName, $"lib{unmanagedDllName}.dylib", $"{unmanagedDllName}.dylib"];
        }
        
        return [unmanagedDllName, $"lib{unmanagedDllName}.so", $"{unmanagedDllName}.so"];
    }
}
