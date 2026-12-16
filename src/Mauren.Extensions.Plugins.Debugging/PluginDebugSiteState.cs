using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Threading;
using System.Threading.Tasks;

namespace Mauren.Extensions.Plugins.Debugging;

/// <summary>
/// Tracks runtime diagnostic state for the plugin debug site, including the last load error,
/// active plugin metadata, and weak references to unloaded <see cref="AssemblyLoadContext"/> instances.
/// </summary>
public sealed class PluginDebugSiteState
{
    private readonly Lock _gate = new();
    private readonly List<WeakReference<AssemblyLoadContext>> _unloadedContexts = [];

    /// <summary>
    /// Occurs when diagnostic state changes (load, reload, error, or GC check).
    /// </summary>
    public event Action? Changed;

    /// <summary>
    /// Gets the plugin contract type name being hosted.
    /// </summary>
    public String ContractName { get; private set; } = String.Empty;

    /// <summary>
    /// Gets the configured plugin assembly path.
    /// </summary>
    public String PluginAssemblyPath { get; private set; } = String.Empty;

    /// <summary>
    /// Gets the currently loaded plugin identifier, if any.
    /// </summary>
    public String? PluginId { get; private set; }

    /// <summary>
    /// Gets the name of the active <see cref="AssemblyLoadContext"/>, if any.
    /// </summary>
    public String? LoadContextName { get; private set; }

    /// <summary>
    /// Gets the discovered contract implementation type names for the active plugin.
    /// </summary>
    public IReadOnlyList<String> DiscoveredTypes { get; private set; } = [];

    /// <summary>
    /// Gets the most recent error message recorded during load or reload, if any.
    /// </summary>
    public String? LastError { get; private set; }

    /// <summary>
    /// Gets the timestamp (UTC) of the most recent successful load or reload.
    /// </summary>
    public DateTimeOffset? LastLoadedAt { get; private set; }

    /// <summary>
    /// Gets the delegate wired by <see cref="PluginDebugSiteLoader{TContract}"/> to trigger a reload.
    /// </summary>
    internal Func<CancellationToken, Task<PluginDebugSiteInfo>>? ReloadCallback { get; set; }

    /// <summary>
    /// Initializes metadata about the hosted plugin contract and target path.
    /// </summary>
    internal void Initialize(String contractName, String pluginAssemblyPath)
    {
        lock (_gate)
        {
            ContractName = contractName;
            PluginAssemblyPath = pluginAssemblyPath;
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// Records a successful plugin load and clears any previous error.
    /// </summary>
    internal void SetLoaded(String pluginId, String? loadContextName, IReadOnlyList<String> discoveredTypes)
    {
        lock (_gate)
        {
            PluginId = pluginId;
            LoadContextName = loadContextName;
            DiscoveredTypes = discoveredTypes;
            LastError = null;
            LastLoadedAt = DateTimeOffset.UtcNow;
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// Records a load or reload error for display on the debug shell and dashboard.
    /// </summary>
    internal void SetError(String errorMessage)
    {
        lock (_gate)
        {
            LastError = errorMessage;
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// Tracks a weak reference to a previously active <see cref="AssemblyLoadContext"/>
    /// so the debug site can verify whether it is garbage-collected after unload.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal void TrackUnloadedContext(AssemblyLoadContext context)
    {
        lock (_gate)
        {
            _unloadedContexts.Add(new WeakReference<AssemblyLoadContext>(context, trackResurrection: true));
        }
    }

    /// <summary>
    /// Forces a garbage collection cycle and reports how many unloaded contexts are still rooted.
    /// </summary>
    /// <returns>A summary of the GC check.</returns>
    public PluginDebugGcCheckResult CheckGarbageCollection()
    {
        Int32 totalTracked;
        Int32 stillAlive = 0;

        lock (_gate)
        {
            totalTracked = _unloadedContexts.Count;
        }

        if (totalTracked > 0)
        {
            for (Int32 i = 0; i < 10; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();

                stillAlive = CountAlive();
                if (stillAlive == 0)
                {
                    break;
                }
            }
        }

        Int32 collected = totalTracked - stillAlive;
        Changed?.Invoke();
        return new PluginDebugGcCheckResult(totalTracked, collected, stillAlive);
    }

    /// <summary>
    /// Gets an immutable snapshot of the current debug site status.
    /// </summary>
    public PluginDebugSiteInfo GetSnapshot()
    {
        lock (_gate)
        {
            Int32 alive = _unloadedContexts.Count(reference => reference.TryGetTarget(out _));
            return new PluginDebugSiteInfo(
                ContractName,
                PluginAssemblyPath,
                PluginId,
                LoadContextName,
                DiscoveredTypes,
                LastError,
                LastLoadedAt,
                _unloadedContexts.Count,
                alive);
        }
    }

    /// <summary>
    /// Triggers a reload of the target plugin assembly.
    /// </summary>
    public Task<PluginDebugSiteInfo> ReloadAsync(CancellationToken cancellationToken = default)
    {
        Func<CancellationToken, Task<PluginDebugSiteInfo>>? callback = ReloadCallback;
        if (callback is null)
        {
            throw new InvalidOperationException("Plugin debug site loader is not initialized.");
        }

        return callback(cancellationToken);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private Int32 CountAlive()
    {
        lock (_gate)
        {
            return _unloadedContexts.Count(reference => reference.TryGetTarget(out _));
        }
    }
}

/// <summary>
/// Immutable snapshot of plugin debug site diagnostics returned by <c>/_debug/info</c>.
/// </summary>
public sealed record PluginDebugSiteInfo(
    String ContractName,
    String PluginAssemblyPath,
    String? PluginId,
    String? LoadContextName,
    IReadOnlyList<String> DiscoveredTypes,
    String? LastError,
    DateTimeOffset? LastLoadedAt,
    Int32 TrackedUnloadedContexts,
    Int32 AliveUnloadedContexts);

/// <summary>
/// Result returned by <c>/_debug/gc-check</c>.
/// </summary>
public sealed record PluginDebugGcCheckResult(
    Int32 TotalTracked,
    Int32 Collected,
    Int32 StillAlive);
