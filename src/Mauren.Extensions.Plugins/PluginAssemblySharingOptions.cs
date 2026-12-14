using System;
using System.Collections.Generic;
using System.Reflection;

namespace Mauren.Extensions.Plugins;

/// <summary>
/// Configures how plugin load contexts share assemblies with the host's default load context.
/// </summary>
public sealed class PluginAssemblySharingOptions
{
    /// <summary>
    /// Gets or sets the assembly resolution mode for plugin load contexts.
    /// Defaults to <see cref="PluginAssemblySharingMode.Isolated"/>.
    /// </summary>
    public PluginAssemblySharingMode Mode { get; set; } = PluginAssemblySharingMode.Isolated;
    
    /// <summary>
    /// Gets the simple assembly names that are always delegated to
    /// <see cref="System.Runtime.Loader.AssemblyLoadContext.Default"/> (even if the host has not
    /// yet JIT-loaded them), preserving type identity for shared contracts and DTOs.
    /// </summary>
    public HashSet<String> SharedAssemblyNames { get; } = new(StringComparer.OrdinalIgnoreCase);

    internal PluginAssemblySharingOptions Clone()
    {
        PluginAssemblySharingOptions copy = new()
        {
            Mode = this.Mode,
        };
        
        foreach (String assemblyName in SharedAssemblyNames)
        {
            copy.SharedAssemblyNames.Add(assemblyName);
        }

        return copy;
    }

    /// <summary>
    /// Marks the specified assembly name as shared with the host's default load context.
    /// </summary>
    ///
    /// <param name="assemblyName">
    /// The simple assembly name (for example, <c>"MyApp.Contracts"</c>).
    /// </param>
    ///
    /// <returns>
    /// This <see cref="PluginAssemblySharingOptions"/> instance for chaining.
    /// </returns>
    public PluginAssemblySharingOptions ShareAssembly(String assemblyName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assemblyName);

        SharedAssemblyNames.Add(assemblyName);
        return this;
    }

    /// <summary>
    /// Marks the assembly containing <typeparamref name="T"/> as shared with the host's default load context.
    /// </summary>
    ///
    /// <typeparam name="T">
    /// Any type defined in the shared assembly.
    /// </typeparam>
    ///
    /// <returns>
    /// This <see cref="PluginAssemblySharingOptions"/> instance for chaining.
    /// </returns>
    public PluginAssemblySharingOptions ShareAssembly<T>() => ShareAssembly(typeof(T).Assembly);

    /// <summary>
    /// Marks <paramref name="assembly"/> as shared with the host's default load context.
    /// </summary>
    ///
    /// <param name="assembly">
    /// The assembly to share with plugins.
    /// </param>
    ///
    /// <returns>
    /// This <see cref="PluginAssemblySharingOptions"/> instance for chaining.
    /// </returns>
    public PluginAssemblySharingOptions ShareAssembly(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);

        String? name = assembly.GetName().Name;
        if (!String.IsNullOrWhiteSpace(name))
        {
            SharedAssemblyNames.Add(name);
        }

        return this;
    }

    /// <summary>
    /// Adds commonly shared <c>Microsoft.Extensions.*</c> abstraction assemblies and
    /// <c>Mauren.Extensions.Plugins.Abstractions</c> so host-forwarded services and plugin
    /// code share the same contract types.
    /// </summary>
    ///
    /// <returns>
    /// This <see cref="PluginAssemblySharingOptions"/> instance for chaining.
    /// </returns>
    public PluginAssemblySharingOptions ShareCommonAbstractions()
    {
        SharedAssemblyNames.Add("Mauren.Extensions.Plugins.Abstractions");
        SharedAssemblyNames.Add("Microsoft.Extensions.Configuration.Abstractions");
        SharedAssemblyNames.Add("Microsoft.Extensions.DependencyInjection.Abstractions");
        SharedAssemblyNames.Add("Microsoft.Extensions.FileProviders.Abstractions");
        SharedAssemblyNames.Add("Microsoft.Extensions.Hosting.Abstractions");
        SharedAssemblyNames.Add("Microsoft.Extensions.Logging.Abstractions");
        SharedAssemblyNames.Add("Microsoft.Extensions.Options");
        SharedAssemblyNames.Add("Microsoft.Extensions.Primitives");
        return this;
    }
}