using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Loader;
using Microsoft.Extensions.FileProviders;

namespace Mauren.Extensions.Plugins;

/// <summary>
/// Represents an isolated execution context and metadata for a loaded plugin <see cref="Assembly"/>
/// containing <typeparamref name="TContract"/> implementations.
/// </summary>
///
/// <typeparam name="TContract">
/// The plugin <see langword="interface"/> or base <see langword="class"/>
/// <see langword="type"/> associated with the context.
/// </typeparam>
public interface IPluginContext<TContract>
{
    /// <summary>
    /// Gets the unique identifier for the plugin context. This is the full physical path of the
    /// plugin assembly file, so loading the same file again replaces the existing context.
    /// </summary>
    String Id { get; }

    /// <summary>
    /// Gets the collection of discovered <see cref="Type"/>s associated with
    /// <typeparamref name="TContract"/> within the loaded assembly.
    /// </summary>
    IEnumerable<Type> Types { get; }

    /// <summary>
    /// Gets the isolated <see cref="AssemblyLoadContext"/> hosting the plugin
    /// <see cref="Assembly"/> and its dependencies.
    /// </summary>
    AssemblyLoadContext Context { get; }

    /// <summary>
    /// Gets the <see cref="IServiceProvider"/> containing services and dependencies
    /// scoped to this plugin context.
    /// </summary>
    IServiceProvider Provider { get; }

    /// <summary>
    /// Gets the plugin's entry <see cref="Assembly"/>.
    /// </summary>
    Assembly EntryAssembly { get; }

    /// <summary>
    /// Gets the source <see cref="IFileInfo"/> from which this plugin was loaded.
    /// </summary>
    IFileInfo SourceFile { get; }

    /// <summary>
    /// Gets the UTC timestamp at which this plugin context was loaded.
    /// </summary>
    DateTimeOffset LoadedAt { get; }
}
