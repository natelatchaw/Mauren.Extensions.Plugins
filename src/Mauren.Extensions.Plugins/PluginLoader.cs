using Mauren.Extensions.Plugins.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading;
using System.Threading.Tasks;

namespace Mauren.Extensions.Plugins
{
    internal class PluginLoader<TContract> : IPluginLoader<TContract>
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
        public IReadOnlyCollection<IPluginContext<TContract>> Plugins => _registry.Values.ToArray();

        /// <summary>
        /// Serializes load and unload operations (and their handler notifications), so that
        /// handlers never observe overlapping notifications.
        /// </summary>
        private readonly SemaphoreSlim _gate = new(1, 1);

        /// <summary>
        /// Guards modifications of <see cref="_handlers"/>.
        /// </summary>
        private readonly Lock _handlersLock = new();

        /// <summary>
        /// The subscribed lifecycle handlers, in subscription order. The array is replaced, never
        /// modified, so it can be enumerated without locking.
        /// </summary>
        private volatile IPluginLifecycleHandler<TContract>[] _handlers = [];

        /// <inheritdoc/>
        public IDisposable Subscribe(IPluginLifecycleHandler<TContract> handler)
        {
            ArgumentNullException.ThrowIfNull(handler);

            lock (_handlersLock)
            {
                _handlers = [.. _handlers, handler];
            }

            return new Subscription(this, handler);
        }

        private void Unsubscribe(IPluginLifecycleHandler<TContract> handler)
        {
            lock (_handlersLock)
            {
                Int32 index = Array.IndexOf(_handlers, handler);
                if (index < 0) return;

                _handlers = [.. _handlers[..index], .. _handlers[(index + 1)..]];
            }
        }

        private sealed class Subscription(PluginLoader<TContract> loader, IPluginLifecycleHandler<TContract> handler) : IDisposable
        {
            private Int32 _disposed;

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
        public PluginLoader(
            ILogger<PluginLoader<TContract>> logger,
            IPluginLoadContextFactory pluginLoadContextFactory,
            IPluginTypeDiscoverer<TContract> pluginTypeDiscoverer,
            IPluginContainerFactory pluginContainerFactory,
            IServiceRegistrationStrategy serviceRegistrationStrategy,
            IServiceProvider serviceProvider,
            IEnumerable<ServiceDescriptor> serviceDescriptors)
        {
            _logger = logger;
            _pluginLoadContextFactory = pluginLoadContextFactory;
            _pluginTypeDiscoverer = pluginTypeDiscoverer;
            _pluginContainerFactory = pluginContainerFactory;
            _serviceRegistrationStrategy = serviceRegistrationStrategy;
            _serviceProvider = serviceProvider;
            _serviceDescriptors = serviceDescriptors;
        }

        /// <inheritdoc/>
        async Task<String> IPluginLoader.LoadAsync(IFileInfo file, CancellationToken cancellationToken)
        {
            try
            {
                // Create a plugin context for the provided file (the slow part, so done outside the gate)
                IPluginContext<TContract> context = CreatePluginContext(file);

                try
                {
                    await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    // Cancelled before registration; release what was just created
                    await ReleaseAsync(context).ConfigureAwait(false);
                    throw;
                }

                try
                {
                    // Add the plugin context to the registry, capturing any context it replaces
                    IPluginContext<TContract>? previous = null;
                    _registry.AddOrUpdate(context.Id, context, (String _, IPluginContext<TContract> existing) =>
                    {
                        previous = existing;
                        return context;
                    });

                    // If a plugin with the same id was already loaded (a reload), tear it down completely
                    // (unloading notification, provider disposal, load context unload) before announcing its replacement
                    if (previous is not null)
                    {
                        if (_logger.IsEnabled(LogLevel.Information))
                            _logger.Log(LogLevel.Information, "Replacing already loaded plugin '{id}'", context.Id);

                        await TearDownAsync(previous, cancellationToken).ConfigureAwait(false);
                    }

                    // Notify the lifecycle handlers
                    foreach (IPluginLifecycleHandler<TContract> handler in _handlers)
                    {
                        try
                        {
                            await handler.OnLoadedAsync(context, cancellationToken).ConfigureAwait(false);
                        }
                        catch (Exception exception)
                        {
                            if (_logger.IsEnabled(LogLevel.Error))
                                _logger.Log(LogLevel.Error, exception, "A plugin lifecycle handler failed to handle the load of plugin '{id}'", context.Id);
                        }
                    }

                    // Return a task with the plugin context's identifier
                    return context.Id;
                }
                finally
                {
                    _gate.Release();
                }
            }
            catch (Exception exception)
            {
                if (_logger.IsEnabled(LogLevel.Debug))
                    _logger.Log(LogLevel.Debug, exception, "Failed to load plugin context from candidate file '{fileName}'", file.Name);

                // Throw
                throw;
            }
        }

        /// <inheritdoc/>
        async Task IPluginLoader.UnloadAsync(String id, CancellationToken cancellationToken)
        {
            try
            {
                await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    // Try to remove the plugin context referenced by the provided id from the registry
                    if (_registry.TryRemove(id, out IPluginContext<TContract>? pluginContext) is false)
                        throw new InvalidOperationException($"Could not find registered plugin context '{id}'");

                    // Tear down the plugin context
                    await TearDownAsync(pluginContext, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    _gate.Release();
                }
            }
            catch (Exception exception)
            {
                if (_logger.IsEnabled(LogLevel.Warning))
                    _logger.Log(LogLevel.Warning, exception, "Failed to unload plugin context with id '{id}'", id);

                throw;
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
        /// is always released, even if a handler fails or the operation was cancelled.
        /// </remarks>
        /// 
        /// <param name="pluginContext">
        /// The plugin context to tear down. It must no longer be present in the registry.
        /// </param>
        /// 
        /// <param name="cancellationToken">
        /// A token passed on to the handlers.
        /// </param>
        private async Task TearDownAsync(IPluginContext<TContract> pluginContext, CancellationToken cancellationToken)
        {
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
                    if (_logger.IsEnabled(LogLevel.Error))
                        _logger.Log(LogLevel.Error, exception, "A plugin lifecycle handler failed to handle the unload of plugin '{id}'", pluginContext.Id);
                }
            }

            await ReleaseAsync(pluginContext).ConfigureAwait(false);
        }

        /// <summary>
        /// Disposes the plugin's service provider and unloads its <see cref="AssemblyLoadContext"/>.
        /// </summary>
        /// 
        /// <param name="pluginContext">
        /// The plugin context to release.
        /// </param>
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

        /// <inheritdoc/>
        async Task IPluginLoader.ScanAsync(IFileProvider fileProvider, CancellationToken cancellationToken)
        {
            // Get the directory contents from the file provider's root directory
            IDirectoryContents directoryContents = fileProvider.GetDirectoryContents(String.Empty);

            // Enumerate all sub-directories in the root directory
            IEnumerable<IFileInfo> directories = directoryContents
                // Filter to directory items
                .Where((IFileInfo fileInfo) => fileInfo.IsDirectory is true);

            // Get the implementation as the interface
            IPluginLoader pluginLoader = this;

            // Iterate over enumerated directories
            foreach (IFileInfo directory in directories)
            {
                // Get a task representing the directory scan operation
                await pluginLoader.ScanAsync(fileProvider, directory.Name, cancellationToken);
            }
        }

        /// <inheritdoc/>
        async Task IPluginLoader.ScanAsync(IFileProvider fileProvider, String subpath, CancellationToken cancellationToken)
        {
            // Get the directory contents from the file provider at the provided sub-directory
            IDirectoryContents directoryContents = fileProvider.GetDirectoryContents(subpath);

            // If the file provider's subpath directory does not exist
            if (directoryContents.Exists is false)
                throw new InvalidOperationException($"The provided {nameof(IFileProvider)} does not contain a directory named '{subpath}'");

            if (_logger.IsEnabled(LogLevel.Information))
                _logger.Log(LogLevel.Information, "Scanning directory '{path}' for {contract} plugins", subpath, typeof(TContract).Name);

            // Materialize non-directory files in the target directory
            List<IFileInfo> directoryFiles = directoryContents
                .Where((IFileInfo fileInfo) => fileInfo.IsDirectory is false)
                .ToList();

            // If the directory contains *.deps.json files (standard dotnet build/publish output),
            // prefer only the matching entry-point *.dll files so dependency DLLs are not probed as plugins
            HashSet<String> entryPointDlls = directoryFiles
                .Where((IFileInfo fileInfo) => fileInfo.Name.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase))
                .Select((IFileInfo fileInfo) => $"{fileInfo.Name[..^".deps.json".Length]}.dll")
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            IEnumerable<IFileInfo> files = entryPointDlls.Count > 0
                ? directoryFiles.Where((IFileInfo fileInfo) => entryPointDlls.Contains(fileInfo.Name))
                : directoryFiles.Where((IFileInfo fileInfo) => fileInfo.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));

            Int32 loadedCount = 0;

            // Iterate over enumerated files
            foreach (IFileInfo file in files)
            {
                // Throw an exception if cancellation was requested
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    // Get the implementation as the interface
                    IPluginLoader pluginLoader = this;

                    // Delegate call to LoadAsync
                    await pluginLoader.LoadAsync(file, cancellationToken);
                    loadedCount++;
                }
                catch (Exception exception)
                {
                    if (_logger.IsEnabled(LogLevel.Warning))
                        _logger.Log(LogLevel.Warning, exception, "Failed to load plugin context from candidate file '{fileName}'", file.Name);
                }
            }

            if (_logger.IsEnabled(LogLevel.Information))
                _logger.Log(LogLevel.Information, "Scanning directory '{path}' completed: discovered {count} contexts.", subpath, loadedCount);
        }

        /// <summary>
        /// Loads an <see cref="Assembly"/> from disk, discovers matching plugin 
        /// <see langword="type"/>s, and constructs an isolated 
        /// <see cref="IPluginContext{TContract}"/>.
        /// </summary>
        /// 
        /// <param name="file">
        /// The assembly file info representing the plugin candidate.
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
        private IPluginContext<TContract> CreatePluginContext(IFileInfo file)
        {
            // Load the provided file and create an assembly load context
            AssemblyLoadContext assemblyLoadContext = _pluginLoadContextFactory.Load(file);

            // Define the service registration strategy
            IServiceRegistrationStrategy strategy = _serviceRegistrationStrategy;

            try
            {
                // Discover plugin types in the assembly load context
                IReadOnlyCollection<Type> types = _pluginTypeDiscoverer.Discover(assemblyLoadContext);

                // Create a service provider for the loaded assembly load context and contained types
                IServiceProvider serviceProvider = _pluginContainerFactory.Create(assemblyLoadContext, types, strategy, _serviceProvider, _serviceDescriptors);

                // Construct a new plugin context instance
                PluginContext<TContract> pluginContext = new(GetPluginId(file))
                {
                    Types = types,
                    Context = assemblyLoadContext,
                    Provider = serviceProvider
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
        /// path is used, so plugins with the same file name in different directories do not
        /// collide, while loading the same file again is recognized as a reload.
        /// </summary>
        /// 
        /// <param name="file">
        /// The assembly file info representing the plugin.
        /// </param>
        /// 
        /// <returns>
        /// The plugin's identifier.
        /// </returns>
        private static String GetPluginId(IFileInfo file)
        {
            // Fall back to the file name if no physical path is available
            if (String.IsNullOrEmpty(file.PhysicalPath)) return file.Name;

            return Path.GetFullPath(file.PhysicalPath);
        }
    }
}
