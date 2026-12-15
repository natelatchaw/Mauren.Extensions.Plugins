using Microsoft.Extensions.FileProviders;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;

namespace Mauren.Extensions.Plugins;

/// <summary>
/// Defines a non-generic contract for scanning, loading, and managing plugin assemblies
/// from a file system directory.
/// </summary>
///
/// <remarks>
/// This non-generic abstraction allows consumers (such as web hosts or background workers)
/// to initiate plugin discovery without requiring direct compile-time knowledge of
/// the underlying contract type.
/// </remarks>
public interface IPluginLoader
{
    /// <summary>
    /// Asynchronously scans the root of the specified file provider for subdirectories,
    /// discovering and initializing plugins from each directory in isolated contexts.
    /// </summary>
    ///
    /// <param name="fileProvider">
    /// The <see cref="IFileProvider"/> used to access and read the root plugin directory.
    /// </param>
    ///
    /// <param name="cancellationToken">
    /// A token to monitor for cancellation requests.
    /// </param>
    ///
    /// <returns>
    /// A <see cref="Task"/> that represents the asynchronous scan and load operation across all discovered subdirectories.
    /// </returns>
    Task ScanAsync(IFileProvider fileProvider, CancellationToken cancellationToken = default);

    /// <summary>
    /// Asynchronously scans the specified path within the file provider for assemblies containing
    /// valid plugin types and initializes them in isolated contexts.
    /// </summary>
    ///
    /// <param name="fileProvider">
    /// The <see cref="IFileProvider"/> used to access and read the plugin files.
    /// </param>
    ///
    /// <param name="subpath">
    /// The relative directory path within the file provider to scan for assemblies.
    /// </param>
    ///
    /// <param name="cancellationToken">
    /// A token to monitor for cancellation requests.
    /// </param>
    ///
    /// <returns>
    /// A <see cref="Task"/> that represents the asynchronous scan and load operation.
    /// </returns>
    Task ScanAsync(IFileProvider fileProvider, String subpath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Asynchronously scans the specified file for an assembly containing valid plugin
    /// types and initializes it in an isolated context.
    /// </summary>
    ///
    /// <param name="fileInfo">
    /// The file to scan for an assembly.
    /// </param>
    ///
    /// <param name="cancellationToken">
    /// A token to monitor for cancellation requests.
    /// </param>
    ///
    /// <returns>
    /// A <see cref="Task"/> that represents the asynchronous scan and load operation,
    /// containing the <see cref="String"/> identifier of the loaded context.
    /// </returns>
    ///
    /// <exception cref="Exception">
    /// Thrown if the load operation failed for the provided <paramref name="fileInfo"/>.
    /// </exception>
    Task<String> LoadAsync(IFileInfo fileInfo, CancellationToken cancellationToken = default);

    /// <summary>
    /// Asynchronously unloads the isolated plugin context specified by its identifier.
    /// </summary>
    ///
    /// <param name="id">
    /// The identifier of the loaded plugin context.
    /// </param>
    ///
    /// <param name="cancellationToken">
    /// A token to monitor for cancellation requests.
    /// </param>
    ///
    /// <returns>
    /// A <see cref="Task"/> that represents the asynchronous unload operation.
    /// </returns>
    ///
    /// <exception cref="Exception">
    /// Thrown if the unload operation failed for the provided <paramref name="id"/>.
    /// </exception>
    Task UnloadAsync(String id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Asynchronously unloads all currently loaded plugin contexts.
    /// </summary>
    ///
    /// <param name="cancellationToken">
    /// A token to monitor for cancellation requests.
    /// </param>
    ///
    /// <returns>
    /// A <see cref="Task"/> that represents the asynchronous unload operation across all loaded plugins.
    /// </returns>
    Task UnloadAllAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Defines a contract for discovering, loading, and managing the lifecycle
/// of plugin implementations of <typeparamref name="TContract"/>.
/// </summary>
///
/// <typeparam name="TContract">
/// The plugin <see langword="interface"/> or base <see langword="class"/>
/// <see langword="type"/> to discover and load.
/// </typeparam>
public interface IPluginLoader<TContract> : IPluginLoader
{
    /// <summary>
    /// Gets a snapshot of the plugins that are currently loaded.
    /// </summary>
    ///
    /// <remarks>
    /// Handlers that subscribe (see <see cref="Subscribe"/>) after plugins have already
    /// been loaded can use this to catch up. Subscribe first, then enumerate
    /// this collection, so that no plugin is missed; a plugin may then be observed through
    /// both, so handling must be idempotent.
    /// </remarks>
    IReadOnlyCollection<IPluginContext<TContract>> Plugins { get; }

    /// <summary>
    /// Subscribes a handler to be notified as plugins are loaded and unloaded.
    /// </summary>
    ///
    /// <remarks>
    /// Plugins that are already loaded are not replayed to the handler. To catch up, subscribe first
    /// and then enumerate <see cref="Plugins"/>, so that no plugin is missed; a plugin may then be
    /// observed through both, so handling must be idempotent. If a plugin with the same identifier is
    /// already loaded when another is loaded from the same file (a reload), the old plugin is unloaded
    /// (<see cref="IPluginLifecycleHandler{TContract}.OnUnloadingAsync"/>) before the replacement is
    /// announced (<see cref="IPluginLifecycleHandler{TContract}.OnLoadedAsync"/>).
    /// </remarks>
    ///
    /// <param name="handler">
    /// The handler to notify.
    /// </param>
    ///
    /// <returns>
    /// An <see cref="IDisposable"/> that unsubscribes the handler when disposed.
    /// </returns>
    IDisposable Subscribe(IPluginLifecycleHandler<TContract> handler);

    /// <summary>
    /// Attempts to retrieve the currently loaded plugin context with the specified identifier.
    /// </summary>
    ///
    /// <param name="id">
    /// The unique identifier of the plugin context to retrieve.
    /// </param>
    ///
    /// <param name="plugin">
    /// When this method returns <see langword="true"/>, contains the loaded
    /// <see cref="IPluginContext{TContract}"/>; otherwise, <see langword="null"/>.
    /// </param>
    ///
    /// <returns>
    /// <see langword="true"/> if a plugin with the specified <paramref name="id"/> is currently loaded;
    /// otherwise, <see langword="false"/>.
    /// </returns>
    Boolean TryGetPlugin(String id, [NotNullWhen(true)] out IPluginContext<TContract>? plugin);
}
