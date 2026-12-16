using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;

namespace Mauren.Extensions.Plugins.Hosting;

/// <summary>
/// Background service that watches a plugin directory via <see cref="IFileProvider.Watch"/>,
/// debounces bursts of file-system events, and reconciles loaded <typeparamref name="TContract"/> plugins.
/// </summary>
///
/// <typeparam name="TContract">
/// The plugin contract interface or base class type.
/// </typeparam>
internal sealed class PluginHotReloadWatcher<TContract> : BackgroundService
{
    /// <summary>
    /// Named options key isolating hot-reload configuration per plugin contract.
    /// </summary>
    internal static readonly String OptionsName = typeof(TContract).FullName ?? typeof(TContract).Name;

    /// <summary>
    /// The plugin loader reconciled when file changes settle.
    /// </summary>
    private readonly IPluginLoader<TContract> _pluginLoader;

    /// <summary>
    /// The effective hot-reload options for <typeparamref name="TContract"/>.
    /// </summary>
    private readonly PluginHotReloadOptions _options;

    /// <summary>
    /// The logger used to record hot-reload warnings.
    /// </summary>
    private readonly ILogger<PluginHotReloadWatcher<TContract>> _logger;

    /// <summary>
    /// Coalesces rapid file-change notifications onto the background reconcile loop.
    /// </summary>
    private readonly SemaphoreSlim _changeSignal = new(0, 1);

    /// <summary>
    /// Last observed file-change timestamp (UTC ticks) used to debounce event bursts.
    /// </summary>
    private Int64 _lastEventTimestamp;

    /// <summary>
    /// Initializes a new instance of the <see cref="PluginHotReloadWatcher{TContract}"/> class.
    /// </summary>
    ///
    /// <param name="pluginLoader">
    /// The plugin loader to reconcile.
    /// </param>
    ///
    /// <param name="optionsMonitor">
    /// The options monitor supplying named <see cref="PluginHotReloadOptions"/>.
    /// </param>
    ///
    /// <param name="logger">
    /// The logger used to record hot-reload diagnostics.
    /// </param>
    public PluginHotReloadWatcher(
        IPluginLoader<TContract> pluginLoader,
        IOptionsMonitor<PluginHotReloadOptions> optionsMonitor,
        ILogger<PluginHotReloadWatcher<TContract>> logger)
    {
        ArgumentNullException.ThrowIfNull(pluginLoader);
        ArgumentNullException.ThrowIfNull(optionsMonitor);
        ArgumentNullException.ThrowIfNull(logger);

        _pluginLoader = pluginLoader;
        _options = optionsMonitor.Get(OptionsName);
        _logger = logger;

        if (_options.FileProvider is null)
        {
            throw new InvalidOperationException(
                $"Plugin hot-reload for '{typeof(TContract).Name}' requires a non-null FileProvider.");
        }
    }

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        IFileProvider fileProvider = _options.FileProvider!;

        using IDisposable watchSubscription = ChangeToken.OnChange(
            () => fileProvider.Watch(BuildWatchPattern()),
            OnFileChanged);

        if (_options.ScanOnStart)
        {
            await ReconcileAsync(fileProvider, stoppingToken).ConfigureAwait(false);
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            await _changeSignal.WaitAsync(stoppingToken).ConfigureAwait(false);

            // Wait until no new events arrive for DebounceDelay
            while (!stoppingToken.IsCancellationRequested)
            {
                Int64 elapsedTicks = DateTime.UtcNow.Ticks - Interlocked.Read(ref _lastEventTimestamp);
                TimeSpan remaining = _options.DebounceDelay - TimeSpan.FromTicks(Math.Max(0L, elapsedTicks));
                if (remaining <= TimeSpan.Zero)
                {
                    break;
                }

                await Task.Delay(remaining, stoppingToken).ConfigureAwait(false);
            }

            await ReconcileAsync(fileProvider, stoppingToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc/>
    public override void Dispose()
    {
        base.Dispose();
        _changeSignal.Dispose();
    }

    /// <summary>
    /// Records the latest change timestamp and wakes the debounce loop if idle.
    /// </summary>
    private void OnFileChanged()
    {
        Interlocked.Exchange(ref _lastEventTimestamp, DateTime.UtcNow.Ticks);
        if (_changeSignal.CurrentCount == 0)
        {
            try
            {
                _changeSignal.Release();
            }
            catch (ObjectDisposedException)
            {
                // Watcher is shutting down
            }
        }
    }

    /// <summary>
    /// Unloads plugins whose physical source files disappeared and rescans the watched directory.
    /// </summary>
    ///
    /// <param name="fileProvider">
    /// The file provider being watched.
    /// </param>
    ///
    /// <param name="cancellationToken">
    /// A token used to observe shutdown cancellation requests.
    /// </param>
    ///
    /// <returns>
    /// A <see cref="Task"/> representing the reconcile operation.
    /// </returns>
    private async Task ReconcileAsync(IFileProvider fileProvider, CancellationToken cancellationToken)
    {
        try
        {
            if (_options.UnloadRemovedPlugins)
            {
                List<String> toUnload = [];
                foreach (IPluginContext<TContract> pluginContext in _pluginLoader.Plugins)
                {
                    String? physicalPath = pluginContext.SourceFile.PhysicalPath;
                    if (!String.IsNullOrEmpty(physicalPath) && !File.Exists(physicalPath))
                    {
                        toUnload.Add(pluginContext.Id);
                    }
                }

                foreach (String pluginId in toUnload)
                {
                    await _pluginLoader.UnloadAsync(pluginId, cancellationToken).ConfigureAwait(false);
                }
            }

            if (String.IsNullOrEmpty(_options.Subpath))
            {
                await _pluginLoader.ScanAsync(fileProvider, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await _pluginLoader.ScanAsync(fileProvider, _options.Subpath, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Log.HotReloadReconcileFailed(_logger, exception, typeof(TContract).Name);
        }
    }

    /// <summary>
    /// Builds the glob pattern passed to <see cref="IFileProvider.Watch"/>.
    /// </summary>
    ///
    /// <returns>
    /// The combined subpath and filter pattern.
    /// </returns>
    private String BuildWatchPattern()
    {
        if (String.IsNullOrEmpty(_options.Subpath))
        {
            return _options.Filter;
        }

        return $"{_options.Subpath.TrimEnd('/', '\\')}/{_options.Filter}";
    }
}
