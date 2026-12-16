using System.Collections.Concurrent;

namespace Mauren.Extensions.Plugins.Tests.Infrastructure;

/// <summary>
/// Test <see cref="IPluginLifecycleHandler{TContract}"/> that records lifecycle events
/// and supports optional callbacks for ordering, concurrency, and exception-isolation testing.
/// </summary>
internal sealed class RecordingLifecycleHandler<TContract>(
    String name,
    ConcurrentQueue<String>? sharedLog = null,
    Func<IPluginContext<TContract>, CancellationToken, ValueTask>? onLoaded = null,
    Func<IPluginContext<TContract>, CancellationToken, ValueTask>? onUnloading = null)
    : IPluginLifecycleHandler<TContract>
{
    public List<IPluginContext<TContract>> LoadedPlugins { get; } = [];
    public List<IPluginContext<TContract>> UnloadingPlugins { get; } = [];

    public async ValueTask OnLoadedAsync(IPluginContext<TContract> pluginContext, CancellationToken cancellationToken)
    {
        LoadedPlugins.Add(pluginContext);
        sharedLog?.Enqueue($"{name}:Loaded:{Path.GetFileName(pluginContext.Id)}");

        if (onLoaded is not null)
        {
            await onLoaded(pluginContext, cancellationToken);
        }
    }

    public async ValueTask OnUnloadingAsync(IPluginContext<TContract> pluginContext, CancellationToken cancellationToken)
    {
        UnloadingPlugins.Add(pluginContext);
        sharedLog?.Enqueue($"{name}:Unloading:{Path.GetFileName(pluginContext.Id)}");

        if (onUnloading is not null)
        {
            await onUnloading(pluginContext, cancellationToken);
        }
    }
}
