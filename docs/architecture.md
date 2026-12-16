# Architecture & Concurrency Guide

A high-level map of `Mauren.Extensions.Plugins` — how the packages fit together, how plugin lifecycles flow, and why the concurrency primitives exist.

---

## 1. Package Map

| Package | Responsibility |
| :--- | :--- |
| **`Mauren.Extensions.Plugins.Abstractions`** | Public contracts only: `IPluginLoader`, `IPluginLoader<TContract>`, `IPluginContext<TContract>`, `IPluginLifecycleHandler<TContract>`. |
| **`Mauren.Extensions.Plugins`** | Core discovery, collectible `AssemblyLoadContext` strategies (`Default`, `InMemory`, `ShadowCopy`), per-plugin DI child containers, and `PluginLoader<TContract>`. |
| **`Mauren.Extensions.Plugins.Hosting`** | `HostedServiceManager<TContract>` — runs plugin-defined `IHostedService`s with linked stopping tokens and graceful shutdown. |
| **`Mauren.Extensions.Plugins.AspNetCore`** | Dynamic ASP.NET Core Minimal API endpoints, Blazor Razor Components, composite DI scoping, compiled `[Inject]` property activation, and in-flight HTTP request draining. |

---

## 2. The 3 Concurrency Rules

Almost every lock, gate, and token in the solution exists to uphold **three rules**:

1. **Never hold a lock across external work.**
   Endpoint mapping, lifecycle callbacks, and `CancellationTokenSource.Cancel()` always happen *outside* locks. This prevents deadlocks when plugin code or ASP.NET Core routing listeners re-enter the loader or data source.
2. **Subscribe before snapshotting.**
   Every lifecycle subscriber (`HostedServiceManager`, `PluginEndpointDataSource`, `PluginComponentSource`) follows the exact same catch-up pattern:
   ```csharp
   IDisposable subscription = _pluginLoader.Subscribe(this);

   // Subscribe before snapshotting so concurrent loads cannot be missed;
   // duplicate observations are safe because handling is idempotent
   foreach (IPluginContext<TContract> pluginContext in _pluginLoader.Plugins)
   {
       // Skip plugins that were unloaded or reloaded since the snapshot was taken
       if (!_pluginLoader.TryGetPlugin(pluginContext.Id, out IPluginContext<TContract>? current) ||
           !ReferenceEquals(current, pluginContext))
       {
           continue;
       }

       // Handle pluginContext...
   }
   ```
   `TryGetPlugin` is an O(1) dictionary lookup (no extra array snapshot), and `ReferenceEquals` detects a reload that replaced the plugin with a new instance under the same `Id`.
3. **One atomic state object per plugin lifetime.**
   Per-plugin state and its cancellation/drain control live together in one dictionary entry so add, remap, remove, and rollback happen in a single step:
   - **`PluginHostedServicesEntry`**: `(Services, StoppingTokenSource)` in `HostedServiceManager`
   - **`PluginEndpointRegistration`**: `(Endpoints, Gate)` in `PluginEndpointDataSource`

---

## 3. Lock & Primitive Inventory

| Class | Primitive | What it protects | Order / Rule |
| :--- | :--- | :--- | :--- |
| `PluginLoader<TContract>` | `_loadGates[pluginId]` (`SemaphoreSlim`) | Serializes concurrent loads targeting the *same* plugin ID without blocking other plugins. | **Always acquired before `_gate`.** Entries are never disposed (no OS handle unless `AvailableWaitHandle` is read). |
| `PluginLoader<TContract>` | `_gate` (`SemaphoreSlim`) | Serializes registry swaps and `OnLoadedAsync` / `OnUnloadingAsync` notifications so handlers never see overlapping events. | Acquired after `_loadGates[pluginId]`. |
| `PluginLoader<TContract>` | `_handlersLock` (`Lock`) | Guards copy-on-write updates to the `volatile` `_handlers` array. | Never held while invoking handlers. |
| `PluginEndpointDataSource<TContract>` | `_lock` (`Lock`) | Guards `_pluginEndpoints`, `_endpoints`, `_conventions`, `_finallyConventions`, `_changeTokenSource`, `_changeToken`, and `_disposed`. | Never held while mapping endpoints or cancelling `_changeTokenSource`. |
| `PluginEndpointDataSource<TContract>` | `PluginRequestGate` | Per-plugin in-flight HTTP request counter for graceful drain on unload. | Bound to the plugin's `RequestDelegate` wrappers; reused on remap. |
| `PluginComponentPropertyActivator` | `_activators` (`ConditionalWeakTable`) | Weak-keyed cache of compiled `Expression<Action<IServiceProvider, IComponent>>` delegates. | Ephemeron table ensures cached delegates never root unloaded plugin `Type`s or ALCs. |

---

## 4. Plugin Lifecycle Flow

### Load & Reload
```mermaid
sequenceDiagram
    participant Caller
    participant Loader as PluginLoader
    participant Handler as Lifecycle Handlers
    participant DataSource as PluginEndpointDataSource
    participant Hosting as HostedServiceManager

    Caller->>Loader: LoadAsync(file)
    Loader->>Loader: Acquire _loadGates[pluginId]
    Loader->>Loader: Create ALC & child DI container (outside _gate)
    Loader->>Loader: Acquire _gate
    alt Reload (previous context exists)
        Loader->>Loader: Remove previous from _registry
        Loader->>Handler: OnUnloadingAsync(previous)
        Handler->>DataSource: Unregister -> swap token -> DrainAsync(gate)
        Handler->>Hosting: Cancel stoppingToken -> StopAsync -> dispose CTS
        Loader->>Loader: Dispose previous provider & unload ALC
    end
    Loader->>Loader: Insert new context into _registry
    Loader->>Handler: OnLoadedAsync(newContext)
    Handler->>DataSource: TryBuildPluginUpdate -> CommitPendingPluginUpdates
    Handler->>Hosting: Start plugin IHostedService instances
    Loader->>Loader: Release _gate & _loadGates[pluginId]
```

Notice the ordering invariant on reload:
- During `OnUnloadingAsync(previous)`, `loader.Plugins` does **not** expose the replacement yet.
- During `OnLoadedAsync(newContext)`, `loader.Plugins` exposes **only** the replacement.

### Batch Remap (`PERF-03`)
When `RemapLoadedPlugins()` runs (for example, chaining `.AddInteractiveServerRenderMode()` with multiple pre-loaded plugins), `PluginEndpointDataSource` splits work into two phases:

```mermaid
flowchart LR
    A["Snapshot live plugins\n(TryGetPlugin + ReferenceEquals)"] --> B["TryBuildPluginUpdate\n(outside _lock, per-plugin try/catch,\nreuses existing Gate)"]
    B --> C["CommitPendingPluginUpdates\n(1 _lock acquisition,\natomic rollback on error)"]
    C --> D["RebuildAndSwapTokenLocked\n(at most 1 token rotation)"]
    D --> E["Cancel & dispose old CTS\n(outside _lock)"]
```

- **`PluginEndpointRegistration(Endpoints, Gate)`** — stored in `_pluginEndpoints[pluginId]`.
- **`PluginEndpointUpdate(PluginId, Registration, ExistingGate)`** — a pending add, replace, or removal (`Registration == null`).
- **`PluginEndpointRollback(PluginId, Registration, HadPrevious)`** — prior state captured during commit so a throwing convention rolls back the entire batch atomically.
- **Race guard:** If `ExistingGate` is non-null, commit verifies the entry in `_pluginEndpoints` still holds that *exact* gate instance (`ReferenceEquals`). If the plugin was unloaded or replaced while mapping ran outside `_lock`, the stale update is skipped instead of resurrecting dead endpoints.

---

## 5. Graceful Unload & Collectible ALCs

To keep `AssemblyLoadContext.Unload()` working (verified by `WeakReference` GC tests), **no host singleton or static cache may hold a strong reference to a plugin `Type`, `Assembly`, `IServiceProvider`, or delegate**:

- **`PluginEndpointDataSource`**: Removes endpoints and rotates the `IChangeToken` *before* awaiting `gate.DrainAsync(...)`. Late requests that raced route matching receive `503 Service Unavailable` instead of `ObjectDisposedException`.
- **`PluginComponentRegistry` / `PluginComponentScopeCache`**: Evicts active Interactive Server circuit plugin scopes on `OnUnloadingAsync` before the plugin's root `IServiceProvider` is disposed.
- **`PluginComponentPropertyActivator`**: Caches compiled property-injection delegates in a `ConditionalWeakTable<Type, Action<IServiceProvider, IComponent>>`, so delegates referencing plugin types become collectible as soon as the plugin `Type` is unreachable.
- **`HostedServiceManager`**: Stops only services whose `StartAsync` succeeded, using a per-plugin linked stopping token and honoring `HostOptions.ShutdownTimeout`.
