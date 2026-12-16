using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading.Tasks;
using System.Threading;
using Mauren.Extensions.Plugins.Internal;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;

namespace Mauren.Extensions.Plugins;

/// <summary>
/// Default implementation of <see cref="IPluginLoader{TContract}"/> that discovers, loads,
/// reloads, and unloads plugins in isolated <see cref="AssemblyLoadContext"/> instances.
/// </summary>
///
/// <typeparam name="TContract">
/// The plugin contract interface or base class type.
/// </typeparam>
internal sealed class PluginLoader<TContract> : IPluginLoader<TContract>, IAsyncDisposable, IDisposable
{
    /// <summary>
    /// The <see cref="ILogger{TCategoryName}"/> used to record operation logs.
    /// </summary>
    private readonly ILogger<PluginLoader<TContract>> _logger;

    /// <summary>
    /// The factory responsible for creating isolated <see cref="AssemblyLoadContext"/>
    /// instances.
    /// </summary>
    private readonly IPluginLoadContextFactory _pluginLoadContextFactory;

    /// <summary>
    /// Indicates whether <see cref="_pluginLoadContextFactory"/> is owned by this loader
    /// and should be disposed during <see cref="IAsyncDisposable.DisposeAsync"/>.
    /// </summary>
    private readonly Boolean _ownsLoadContextFactory;

    /// <summary>
    /// The service responsible for discovering <see langword="type"/>s matching
    /// <typeparamref name="TContract"/> within loaded assemblies.
    /// </summary>
    private readonly IPluginTypeDiscoverer<TContract> _pluginTypeDiscoverer;

    /// <summary>
    /// The factory responsible for constructing isolated child <see cref="IServiceProvider"/>
    /// instances for loaded plugins.
    /// </summary>
    private readonly IPluginContainerFactory _pluginContainerFactory;

    /// <summary>
    /// The strategy used to discover and apply custom service registrations from plugin assemblies.
    /// </summary>
    private readonly IServiceRegistrationStrategy _serviceRegistrationStrategy;

    /// <summary>
    /// The host application's <see cref="IServiceProvider"/>, containing
    /// services registered via the host dependency injection container.
    /// </summary>
    private readonly IServiceProvider _serviceProvider;

    /// <summary>
    /// A collection of the host application's <see cref="ServiceDescriptor"/>s.
    /// </summary>
    private readonly IEnumerable<ServiceDescriptor> _serviceDescriptors;

    /// <summary>
    /// The active registry storing loaded plugin contexts mapped by their unique identifiers.
    /// </summary>
    private readonly ConcurrentDictionary<String, IPluginContext<TContract>> _registry = new();

    /// <inheritdoc/>
    IReadOnlyCollection<IPluginContext<TContract>> IPluginLoader<TContract>.Plugins => [.. _registry.Values];

    /// <summary>
    /// Serializes load and unload operations (and their handler notifications), so that
    /// handlers never observe overlapping notifications.
    /// </summary>
    private readonly SemaphoreSlim _gate = new(1, 1);
    
    /// <summary>
    /// Per-plugin-ID gates serializing concurrent loads targeting the same plugin identifier
    /// without blocking loads or unloads for unrelated plugins.
    /// </summary>
    ///
    /// <remarks>
    /// Lock order must always be per-ID gate before <see cref="_gate"/>.
    /// Entries are never disposed because <see cref="SemaphoreSlim"/> holds no OS handle unless
    /// <see cref="SemaphoreSlim.AvailableWaitHandle"/> is accessed.
    /// </remarks>
    private readonly ConcurrentDictionary<String, SemaphoreSlim> _loadGates = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Guards modifications of <see cref="_handlers"/>.
    /// </summary>
    private readonly Lock _handlersLock = new();

    /// <summary>
    /// Tracks whether this loader has already been disposed (<c>1</c> if disposed, <c>0</c> otherwise).
    /// </summary>
    private Int32 _disposed;

    /// <summary>
    /// The subscribed lifecycle handlers, in subscription order. The array is replaced, never
    /// modified, so it can be enumerated without locking.
    /// </summary>
    private volatile IPluginLifecycleHandler<TContract>[] _handlers = [];

    /// <inheritdoc/>
    IDisposable IPluginLoader<TContract>.Subscribe(IPluginLifecycleHandler<TContract> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);

        lock (_handlersLock)
        {
            _handlers = [.. _handlers, handler];
        }

        return new Subscription(this, handler);
    }

    /// <inheritdoc/>
    Boolean IPluginLoader<TContract>.TryGetPlugin(String id, [NotNullWhen(true)] out IPluginContext<TContract>? plugin)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return _registry.TryGetValue(id, out plugin);
    }

    /// <summary>
    /// Removes the specified lifecycle <paramref name="handler"/> from the active subscribers.
    /// </summary>
    ///
    /// <param name="handler">
    /// The handler to remove.
    /// </param>
    private void Unsubscribe(IPluginLifecycleHandler<TContract> handler)
    {
        lock (_handlersLock)
        {
            Int32 index = Array.IndexOf(_handlers, handler);
            if (index < 0) return;

            _handlers = [.. _handlers[..index], .. _handlers[(index + 1)..]];
        }
    }

    /// <summary>
    /// Represents a disposable subscription that unregisters a lifecycle handler when disposed.
    /// </summary>
    ///
    /// <param name="loader">
    /// The owning <see cref="PluginLoader{TContract}"/> instance.
    /// </param>
    ///
    /// <param name="handler">
    /// The subscribed <see cref="IPluginLifecycleHandler{TContract}"/> to remove on disposal.
    /// </param>
    private sealed class Subscription(PluginLoader<TContract> loader, IPluginLifecycleHandler<TContract> handler) : IDisposable
    {
        /// <summary>
        /// Tracks whether this subscription has already been disposed (<c>1</c> if disposed, <c>0</c> otherwise).
        /// </summary>
        private Int32 _disposed;

        /// <inheritdoc/>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                loader.Unsubscribe(handler);
        }
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="PluginLoader{TContract}"/> class.
    /// </summary>
    ///
    /// <param name="logger">
    /// The logger used to record plugin loader operations.
    /// </param>
    ///
    /// <param name="pluginLoadContextFactory">
    /// The factory used to create isolated assembly load contexts.
    /// </param>
    ///
    /// <param name="pluginTypeDiscoverer">
    /// The service used to discover matching plugin <see langword="type"/>s in loaded assemblies.
    /// </param>
    ///
    /// <param name="pluginContainerFactory">
    /// The factory used to build child service providers for loaded plugins.
    /// </param>
    ///
    /// <param name="serviceRegistrationStrategy">
    /// The strategy used to register custom plugin services.
    /// </param>
    ///
    /// <param name="serviceProvider">
    /// The host application's primary service provider.
    /// </param>
    ///
    /// <param name="serviceDescriptors">
    /// The collection of host service descriptors to propagate.
    /// </param>
    ///
    /// <param name="ownsLoadContextFactory">
    /// <see langword="true"/> if this loader owns <paramref name="pluginLoadContextFactory"/>
    /// and should dispose it on shutdown; otherwise, <see langword="false"/>.
    /// </param>
    public PluginLoader(
        ILogger<PluginLoader<TContract>> logger,
        IPluginLoadContextFactory pluginLoadContextFactory,
        IPluginTypeDiscoverer<TContract> pluginTypeDiscoverer,
        IPluginContainerFactory pluginContainerFactory,
        IServiceRegistrationStrategy serviceRegistrationStrategy,
        IServiceProvider serviceProvider,
        IEnumerable<ServiceDescriptor> serviceDescriptors,
        Boolean ownsLoadContextFactory = false)
    {
        _logger = logger;
        _pluginLoadContextFactory = pluginLoadContextFactory;
        _ownsLoadContextFactory = ownsLoadContextFactory;
        _pluginTypeDiscoverer = pluginTypeDiscoverer;
        _pluginContainerFactory = pluginContainerFactory;
        _serviceRegistrationStrategy = serviceRegistrationStrategy;
        _serviceProvider = serviceProvider;
        _serviceDescriptors = serviceDescriptors;
    }

    /// <inheritdoc/>
    Task<String> IPluginLoader.LoadAsync(IFileInfo file, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        
        // Delegate call to LoadCoreAsync
        return LoadCoreAsync(file, logicalId: null, cancellationToken);
    }

    /// <inheritdoc/>
    async Task IPluginLoader.UnloadAsync(String id, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        try
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

                // Try to remove the plugin context referenced by the provided id from the registry
                if (_registry.TryRemove(id, out IPluginContext<TContract>? pluginContext) is false)
                    throw new InvalidOperationException($"Could not find registered plugin context '{id}'");

                // Tear down the plugin context
                await TearDownAsync(pluginContext, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                ReleaseGateSafe();
            }
        }
        catch (Exception exception)
        {
            Log.UnloadFailed(_logger, exception, id);

            throw;
        }
    }

    /// <inheritdoc/>
    async Task IPluginLoader.ScanAsync(IFileProvider fileProvider, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(fileProvider);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        // Get the directory contents from the file provider's root directory
        IDirectoryContents directoryContents = fileProvider.GetDirectoryContents(String.Empty);

        // If the file provider's root directory does not exist
        if (!directoryContents.Exists)
            throw new InvalidOperationException($"The provided {nameof(IFileProvider)} root directory does not exist.");

        // Enumerate all subdirectories in the root directory
        IEnumerable<IFileInfo> directories = directoryContents
            // Filter to directory items
            .Where(fileInfo => fileInfo.IsDirectory);

        // Get the implementation as the interface
        IPluginLoader pluginLoader = this;

        // Iterate over enumerated directories
        foreach (IFileInfo directory in directories)
        {
            // Throw an exception if cancellation was requested
            cancellationToken.ThrowIfCancellationRequested();

            // Get a task representing the directory scan operation
            await pluginLoader.ScanAsync(fileProvider, directory.Name, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc/>
    async Task IPluginLoader.ScanAsync(IFileProvider fileProvider, String subpath, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(fileProvider);
        ArgumentNullException.ThrowIfNull(subpath);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        // Get the directory contents from the file provider at the provided subdirectory
        IDirectoryContents directoryContents = fileProvider.GetDirectoryContents(subpath);

        // If the file provider's subpath directory does not exist
        if (!directoryContents.Exists)
            throw new InvalidOperationException($"The provided {nameof(IFileProvider)} does not contain a directory named '{subpath}'");

        using Activity? scanActivity = PluginDiagnostics.StartScanActivity(typeof(TContract).Name, subpath);
        Log.ScanningDirectory(_logger, subpath, typeof(TContract).Name);

        // Materialize non-directory files in the target directory
        List<IFileInfo> directoryFiles = directoryContents
            .Where(fileInfo => !fileInfo.IsDirectory)
            .ToList();

        // If the directory contains *.deps.json files (standard dotnet build/publish output),
        // prefer only the matching entry-point *.dll files so dependency DLLs are not probed as plugins
        HashSet<String> entryPointDlls = directoryFiles
            .Where(fileInfo => fileInfo.Name.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase))
            .Select(fileInfo => $"{fileInfo.Name[..^".deps.json".Length]}.dll")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        IEnumerable<IFileInfo> files = entryPointDlls.Count > 0
            ? directoryFiles.Where(fileInfo => entryPointDlls.Contains(fileInfo.Name))
            : directoryFiles.Where(fileInfo => fileInfo.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));

        Int32 loadedCount = 0;

        // Iterate over enumerated files
        foreach (IFileInfo file in files)
        {
            // Throw an exception if cancellation was requested
            cancellationToken.ThrowIfCancellationRequested();

            // Generate a logical ID for the file
            String logicalId = String.IsNullOrEmpty(subpath)
                ? file.Name
                : $"{subpath.TrimEnd('/', '\\')}/{file.Name}";

            try
            {
                // Delegate call to LoadCoreAsync
                await LoadCoreAsync(file, logicalId, cancellationToken).ConfigureAwait(false);
                loadedCount++;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                Log.CandidateLoadFailedWarning(_logger, exception, file.Name);
            }
        }

        Log.ScanCompleted(_logger, subpath, loadedCount);
    }

    /// <inheritdoc/>
    async Task IPluginLoader.UnloadAllAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            await TearDownAllLockedAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc/>
    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await TearDownAllLockedAsync(CancellationToken.None).ConfigureAwait(false);

            if (_ownsLoadContextFactory)
            {
                switch (_pluginLoadContextFactory)
                {
                    case IAsyncDisposable asyncDisposable:
                        await asyncDisposable.DisposeAsync().ConfigureAwait(false);
                        break;
                    case IDisposable disposable:
                        disposable.Dispose();
                        break;
                }
            }

            lock (_handlersLock)
            {
                _handlers = [];
            }
        }
        finally
        {
            _gate.Release();
            _gate.Dispose();
        }
    }

    /// <inheritdoc/>
    void IDisposable.Dispose()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        // Run on the thread pool so synchronous disposal cannot deadlock under a SynchronizationContext
        Task.Run(() => (this as IAsyncDisposable).DisposeAsync().AsTask()).GetAwaiter().GetResult();
    }

    /// <summary>
    /// Loads a plugin from <paramref name="file"/>, registers it under its resolved identifier
    /// (falling back to <paramref name="logicalId"/> for non-physical providers), tears down any
    /// replaced instance, and notifies subscribed lifecycle handlers.
    /// </summary>
    ///
    /// <param name="file">
    /// The assembly file info representing the plugin candidate.
    /// </param>
    ///
    /// <param name="logicalId">
    /// An optional logical identifier used when <paramref name="file"/> has no physical path,
    /// such as a relative <c>subpath/filename</c> from a virtual <see cref="IFileProvider"/>.
    /// </param>
    ///
    /// <param name="cancellationToken">
    /// A token used to observe cancellation requests.
    /// </param>
    ///
    /// <returns>
    /// The identifier assigned to the loaded plugin context.
    /// </returns>
    private async Task<String> LoadCoreAsync(IFileInfo file, String? logicalId, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        String pluginId = GetPluginId(file, logicalId);
        SemaphoreSlim loadGate = _loadGates.GetOrAdd(pluginId, static _ => new SemaphoreSlim(1, 1));

        using Activity? activity = PluginDiagnostics.StartLoadActivity(typeof(TContract).Name, file.Name);
        Int64 startTimestamp = Stopwatch.GetTimestamp();
        TagList metricTags = PluginDiagnostics.CreateContractTags(typeof(TContract).Name);

        try
        {
            await loadGate.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                // Verify the PluginLoader has not been disposed
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

                // Create the PluginContext outside _gate so unrelated loads/unloads aren't blocked,
                // while still serialized against concurrent loads for this same pluginId
                PluginContext<TContract> pluginContext = CreatePluginContext(file, logicalId);
                Boolean published = false;

                try
                {
                    await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    await ReleaseAsync(pluginContext).ConfigureAwait(false);
                    throw;
                }

                try
                {
                    // Verify the PluginLoader has not been disposed
                    ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

                    Boolean replaced = false;

                    // Remove and completely tear down any previous PluginContext before publishing replacement
                    if (_registry.TryRemove(pluginContext.Id, out IPluginContext<TContract>? previous))
                    {
                        replaced = true;
                        Log.ReplacingPlugin(_logger, pluginContext.Id);

                        await TearDownAsync(previous, cancellationToken).ConfigureAwait(false);

                        // Clear from async state machine so the unloaded ALC is not rooted during OnLoadedAsync
                        // ReSharper disable once RedundantAssignment
                        previous = null;
                    }

                    // Publish the replacement only after the old context is torn down
                    _registry[pluginContext.Id] = pluginContext;
                    PluginDiagnostics.LoadedPlugins.Add(1, metricTags);
                    published = true;
                    activity?.SetTag(PluginDiagnostics.Tags.Id, pluginContext.Id);
                    activity?.SetTag(PluginDiagnostics.Tags.Replaced, replaced);

                    // Notify lifecycle handlers
                    foreach (IPluginLifecycleHandler<TContract> handler in _handlers)
                    {
                        try
                        {
                            await handler.OnLoadedAsync(pluginContext, cancellationToken).ConfigureAwait(false);
                        }
                        catch (Exception exception)
                        {
                            Log.LifecycleLoadHandlerFailed(_logger, exception, pluginContext.Id);
                        }
                    }

                    return pluginContext.Id;
                }
                catch
                {
                    if (!published)
                    {
                        await ReleaseAsync(pluginContext).ConfigureAwait(false);
                    }

                    throw;
                }
                finally
                {
                    ReleaseGateSafe();
                }
            }
            finally
            {
                loadGate.Release();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            PluginDiagnostics.LoadFailures.Add(1, metricTags);
            activity?.SetStatus(ActivityStatusCode.Error, exception.Message);
            Log.CandidateLoadFailedDebug(_logger, exception, file.Name);

            throw;
        }
        finally
        {
            TimeSpan elapsed = Stopwatch.GetElapsedTime(startTimestamp);
            PluginDiagnostics.LoadDurationMs.Record(elapsed.TotalMilliseconds, metricTags);
        }
    }

    /// <summary>
    /// Loads an <see cref="Assembly"/> via <see cref="_pluginLoadContextFactory"/>, discovers matching plugin
    /// <see langword="type"/>s, and constructs an isolated
    /// <see cref="IPluginContext{TContract}"/>.
    /// </summary>
    ///
    /// <param name="file">
    /// The assembly file info representing the plugin candidate.
    /// </param>
    ///
    /// <param name="logicalId">
    /// An optional logical identifier used when <paramref name="file"/> has no physical path.
    /// </param>
    ///
    /// <returns>
    /// An initialized <see cref="IPluginContext{TContract}"/> containing the plugin's
    /// context and dependencies.
    /// </returns>
    ///
    /// <exception cref="Exception">
    /// Re-throws any exception encountered during type discovery or container creation
    /// after safely unloading the <see cref="AssemblyLoadContext"/>.
    /// </exception>
    private PluginContext<TContract> CreatePluginContext(IFileInfo file, String? logicalId = null)
    {
        // Load the provided file and create an assembly load context
        PluginLoadResult loadResult = _pluginLoadContextFactory.Load(file);
        AssemblyLoadContext assemblyLoadContext = loadResult.Context;

        // Define the service registration strategy
        IServiceRegistrationStrategy strategy = _serviceRegistrationStrategy;

        try
        {
            // Discover plugin types in the assembly load context
            IReadOnlyCollection<Type> types = _pluginTypeDiscoverer.Discover(assemblyLoadContext);

            // Create a service provider for the loaded assembly load context and contained types
            IServiceProvider serviceProvider = _pluginContainerFactory.Create(assemblyLoadContext, types, strategy, _serviceProvider, _serviceDescriptors);

            // Construct a new plugin context instance
            PluginContext<TContract> pluginContext = new(GetPluginId(file, logicalId))
            {
                Types = types,
                Context = assemblyLoadContext,
                Provider = serviceProvider,
                EntryAssembly = loadResult.EntryAssembly,
                SourceFile = file,
                LoadedAt = DateTimeOffset.UtcNow,
            };

            // Return the constructed plugin context instance
            return pluginContext;
        }
        catch
        {
            // Unload the assembly load context
            assemblyLoadContext.Unload();

            // Re-throw exception
            throw;
        }
    }

    /// <summary>
    /// Gets the identifier for the plugin loaded from the provided file. The full physical
    /// path is used when available so plugins with the same file name in different directories
    /// do not collide while reloading the same file is recognized. For non-physical files,
    /// <paramref name="logicalId"/> is used before falling back to <see cref="IFileInfo.Name"/>.
    /// </summary>
    ///
    /// <param name="file">
    /// The assembly file info representing the plugin.
    /// </param>
    ///
    /// <param name="logicalId">
    /// An optional logical identifier (such as <c>subpath/filename</c>) used when
    /// <paramref name="file"/> has no physical path.
    /// </param>
    ///
    /// <returns>
    /// The plugin's identifier.
    /// </returns>
    private static String GetPluginId(IFileInfo file, String? logicalId = null)
    {
        // If the file's physical path is available, return it
        if (!String.IsNullOrEmpty(file.PhysicalPath))
            return Path.GetFullPath(file.PhysicalPath);

        // If the provided logical ID is available, return it
        if (!String.IsNullOrEmpty(logicalId))
            return logicalId;

        return file.Name;
    }

    /// <summary>
    /// Removes and tears down all currently registered plugin contexts. Must be called while
    /// holding <see cref="_gate"/>.
    /// </summary>
    ///
    /// <param name="cancellationToken">
    /// A token passed on to teardown handlers and checked between plugins.
    /// </param>
    ///
    /// <returns>
    /// A <see cref="Task"/> that represents the asynchronous tear-down operation across all plugins.
    /// </returns>
    private async Task TearDownAllLockedAsync(CancellationToken cancellationToken)
    {
        foreach (String id in _registry.Keys.ToArray())
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (_registry.TryRemove(id, out IPluginContext<TContract>? pluginContext))
            {
                await TearDownAsync(pluginContext, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Notifies handlers that a plugin is unloading, then disposes the plugin's service
    /// provider and unloads its <see cref="AssemblyLoadContext"/>.
    /// </summary>
    ///
    /// <remarks>
    /// Handlers are notified (and have finished handling the notification) before anything is
    /// disposed, so they can safely use the plugin's services while shutting down. The plugin
    /// is always released, even if a handler fails or the operation was canceled.
    /// </remarks>
    ///
    /// <param name="pluginContext">
    /// The plugin context to tear down. It must no longer be present in the registry.
    /// </param>
    ///
    /// <param name="cancellationToken">
    /// A token passed on to the handlers.
    /// </param>
    ///
    /// <returns>
    /// A <see cref="Task"/> that represents the asynchronous tear-down operation.
    /// </returns>
    private async Task TearDownAsync(IPluginContext<TContract> pluginContext, CancellationToken cancellationToken)
    {
        using Activity? activity = PluginDiagnostics.StartUnloadActivity(typeof(TContract).Name, pluginContext.Id);
        TagList metricTags = PluginDiagnostics.CreateContractTags(typeof(TContract).Name);

        // Notify the lifecycle handlers in the reverse of the order they subscribed
        IPluginLifecycleHandler<TContract>[] handlers = _handlers;
        for (Int32 index = handlers.Length - 1; index >= 0; index--)
        {
            try
            {
                await handlers[index].OnUnloadingAsync(pluginContext, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                Log.LifecycleUnloadHandlerFailed(_logger, exception, pluginContext.Id);
            }
        }

        await ReleaseAsync(pluginContext).ConfigureAwait(false);
        PluginDiagnostics.LoadedPlugins.Add(-1, metricTags);
    }

    /// <summary>
    /// Disposes the plugin's service provider and unloads its <see cref="AssemblyLoadContext"/>.
    /// </summary>
    ///
    /// <param name="pluginContext">
    /// The plugin context to release.
    /// </param>
    ///
    /// <returns>
    /// A <see cref="Task"/> that represents the asynchronous release operation.
    /// </returns>
    private static async Task ReleaseAsync(IPluginContext<TContract> pluginContext)
    {
        try
        {
            // Dispose the plugin context's provider
            switch (pluginContext.Provider)
            {
                case IAsyncDisposable asyncDisposable:
                    await asyncDisposable.DisposeAsync().ConfigureAwait(false);
                    break;
                case IDisposable disposable:
                    disposable.Dispose();
                    break;
            }
        }
        finally
        {
            // Unload the plugin context's assembly load context, even if disposal failed
            pluginContext.Context.Unload();
        }
    }

    /// <summary>
    /// Releases <see cref="_gate"/>, ignoring <see cref="ObjectDisposedException"/> if the loader
    /// was concurrently disposed while an operation was unwinding.
    /// </summary>
    private void ReleaseGateSafe()
    {
        try
        {
            _gate.Release();
        }
        catch (ObjectDisposedException)
        {
            // DisposeAsync already released and disposed the gate
        }
    }
}
