using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Loader;
using System;
using Microsoft.Extensions.FileProviders;

namespace Mauren.Extensions.Plugins;

/// <summary>
/// Default implementation of <see cref="IPluginContext{TContract}"/> holding the metadata,
/// isolated load context, and child service provider for a loaded plugin.
/// </summary>
///
/// <typeparam name="TContract">
/// The plugin contract interface or base class type associated with this context.
/// </typeparam>
///
/// <param name="id">
/// The unique identifier for the loaded plugin context.
/// </param>
internal sealed class PluginContext<TContract>(String id) : IPluginContext<TContract>
{
    /// <inheritdoc/>
    public String Id { get; } = id;

    /// <inheritdoc/>
    public required IEnumerable<Type> Types { get; init; }

    /// <inheritdoc/>
    public required AssemblyLoadContext Context { get; init; }

    /// <inheritdoc/>
    public required IServiceProvider Provider { get; init; }

    /// <inheritdoc/>
    public required Assembly EntryAssembly { get; init; }

    /// <inheritdoc/>
    public required IFileInfo SourceFile { get; init; }

    /// <inheritdoc/>
    public required DateTimeOffset LoadedAt { get; init; }
}
