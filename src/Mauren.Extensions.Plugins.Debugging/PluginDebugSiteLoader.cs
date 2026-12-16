using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.FileProviders.Physical;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Mauren.Extensions.Plugins.Debugging;

/// <summary>
/// Hosted service that loads the target plugin assembly into the real
/// <see cref="IPluginLoader{TContract}"/> on startup and supports interactive reloads.
/// </summary>
/// <typeparam name="TContract">The plugin contract interface or base class type.</typeparam>
public sealed class PluginDebugSiteLoader<TContract> : IHostedService, IDisposable
{
    private readonly ILogger<PluginDebugSiteLoader<TContract>> _logger;
    private readonly IPluginLoader<TContract> _pluginLoader;
    private readonly PluginDebugSiteTarget _target;
    private readonly PluginDebugSiteState _state;
    private readonly SemaphoreSlim _reloadLock = new(1, 1);

    /// <summary>
    /// Initializes a new instance of the <see cref="PluginDebugSiteLoader{TContract}"/> class.
    /// </summary>
    public PluginDebugSiteLoader(
        ILogger<PluginDebugSiteLoader<TContract>> logger,
        IPluginLoader<TContract> pluginLoader,
        PluginDebugSiteTarget target,
        PluginDebugSiteState state)
    {
        _logger = logger;
        _pluginLoader = pluginLoader;
        _target = target;
        _state = state;

        _state.Initialize(typeof(TContract).Name, _target.PluginAssemblyPath);
        _state.ReloadCallback = ReloadAsync;
    }

    /// <inheritdoc/>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await LoadCoreAsync(unloadExisting: false, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// Unloads the current plugin context (if loaded), tracks it for GC leak checking,
    /// and loads the plugin assembly again from disk.
    /// </summary>
    public async Task<PluginDebugSiteInfo> ReloadAsync(CancellationToken cancellationToken = default)
    {
        await LoadCoreAsync(unloadExisting: true, cancellationToken).ConfigureAwait(false);
        return _state.GetSnapshot();
    }

    private async Task LoadCoreAsync(Boolean unloadExisting, CancellationToken cancellationToken)
    {
        await _reloadLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (unloadExisting)
            {
                await UnloadExistingAsync(cancellationToken).ConfigureAwait(false);
            }

            FileInfo fileInfo = new(_target.PluginAssemblyPath);
            if (!fileInfo.Exists)
            {
                String missingMessage = $"Plugin assembly not found at '{fileInfo.FullName}'.";
                _state.SetError(missingMessage);
                Log.PluginAssemblyMissing(_logger, missingMessage);
                throw new FileNotFoundException(missingMessage, fileInfo.FullName);
            }

            String pluginId;
            try
            {
                pluginId = await _pluginLoader.LoadAsync(new PhysicalFileInfo(fileInfo), cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                _state.SetError(exception.Message);
                Log.PluginLoadFailed(_logger, exception, fileInfo.FullName);
                throw;
            }

            IPluginContext<TContract>? context = _pluginLoader.Plugins
                .FirstOrDefault(plugin => String.Equals(plugin.Id, pluginId, StringComparison.OrdinalIgnoreCase));

            List<String> discoveredTypes = context?.Types
                .Select(type => type.FullName ?? type.Name)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToList() ?? [];

            String? alcName = context?.Context.Name;
            if (discoveredTypes.Count == 0)
            {
                String warning = $"No public implementation of '{typeof(TContract).Name}' was found in '{fileInfo.FullName}'.";
                _state.SetLoaded(pluginId, alcName, discoveredTypes);
                _state.SetError(warning);
                Log.NoContractImplementationsFound(_logger, warning);
                return;
            }

            _state.SetLoaded(pluginId, alcName, discoveredTypes);
            Log.DebugPluginLoaded(
                _logger,
                pluginId,
                alcName,
                discoveredTypes.Count,
                typeof(TContract).Name);
        }
        finally
        {
            _reloadLock.Release();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private async Task UnloadExistingAsync(CancellationToken cancellationToken)
    {
        List<String> existingIds = _pluginLoader.Plugins.Select(plugin => plugin.Id).ToList();
        foreach (String id in existingIds)
        {
            TrackContextWeakRef(id);
            await _pluginLoader.UnloadAsync(id, cancellationToken).ConfigureAwait(false);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void TrackContextWeakRef(String id)
    {
        IPluginContext<TContract>? context = _pluginLoader.Plugins
            .FirstOrDefault(plugin => String.Equals(plugin.Id, id, StringComparison.OrdinalIgnoreCase));

        if (context is not null)
        {
            _state.TrackUnloadedContext(context.Context);
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _reloadLock.Dispose();
    }
}
