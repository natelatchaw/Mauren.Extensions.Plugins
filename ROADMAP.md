# Initiative Roadmap: Razor Configuration & Clean Plugin Unloading

This document tracks progress and remaining work for adding full ASP.NET Core / Blazor Razor configuration support to `Mauren.Extensions.Plugins.Endpoints` and ensuring plugins unload cleanly without leaking memory or locking files on disk.

---

## Completed

- [x] **Step 1 — Endpoint Conventions (`PluginEndpointConventionBuilder`)**
  - `MapPluginEndpoints<TContract>()` returns `PluginEndpointConventionBuilder : IEndpointConventionBuilder` so standard ASP.NET Core conventions (`RequireAuthorization`, `RequireCors`, `RequireRateLimiting`, `DisableAntiforgery`, `WithMetadata`, etc.) and `MapGroup` apply uniformly to both Minimal API and Razor Component plugin endpoints.
  - Added rollback-safe convention application in `PluginEndpointDataSource`, full XML documentation, README updates, and unit tests.
- [x] **Step 2 — Blazor Routing & Interactive / Child Component DI Scoping**
  - Added `IPluginComponentAssemblies` (backed by `PluginComponentRegistry` and `PluginComponentSource<TContract>`) so `<Router AdditionalAssemblies="@PluginComponents.Assemblies">` stays synchronized across plugin loads, reloads, and unloads.
  - Added `PluginComponentScopeCache` and updated `PluginComponentPropertyActivator` so plugin components resolve both plugin and host DI services (including keyed services) across SSR, Interactive Server circuits, host-rendered non-routable plugin widgets, and cross-plugin child components.
  - Added full XML documentation, README updates, and unit tests.
- [x] **Clean Unload (Phase 1) — Library-Side GC Roots & Lifecycle Leaks**
  - **Per-plugin linked stopping token (`HostedServiceManager`):** Replaced direct `ApplicationStopping` forwarding with a per-plugin linked `CancellationTokenSource` that cancels and disposes on plugin unload, detaching plugin callbacks from the host's lifetime token.
  - **Proactive circuit scope eviction (`PluginComponentRegistry` & `PluginComponentScopeCache`):** Track active host-scoped `PluginComponentScopeCache` instances and immediately evict/dispose cached plugin `AsyncServiceScope` entries during `OnUnloadingAsync` instead of waiting for long-lived Blazor circuits to disconnect.
  - **Host shutdown teardown (`PluginLoader<TContract>`):** Implemented `IAsyncDisposable` and `IDisposable` on `PluginLoader<TContract>` to tear down remaining plugins on host disposal, with safe concurrency handling and `ObjectDisposedException` guards on subsequent operations; cleared replaced `previous` context reference before `OnLoadedAsync` notifications on reload.
  - Added full XML documentation and unit tests (`56/56` passing, `0` warnings).

---

## Remaining Work

### 1. Clean Unload (Phase 2) — Disk Unlocking & Folder Deletion on Windows

Even after eliminating library-side GC roots, deleting a plugin's parent folder on disk immediately after `UnloadAsync` can still fail on Windows because:
- `PluginLoadContext` (`src/Mauren.Extensions.Plugins/Internal/PluginLoadContext.cs`) currently loads managed assemblies from disk via `LoadFromAssemblyPath`, which memory-maps `.dll`/`.pdb` files until the `AssemblyLoadContext` is garbage-collected.
- Native dependencies loaded via `LoadUnmanagedDllFromPath` keep OS file locks until unloaded/collected.
- ASP.NET Core / Blazor framework internals (e.g., reflection/delegate/router caches) may retain short- or long-lived references to plugin `Type` objects, delaying or preventing `AssemblyLoadContext` collection.

**Tasks:**
- [ ] Decide on the disk-unlocking strategy (configurable via `PluginLoaderOptions`):
  - **Option A — In-memory loading (`LoadFromStream`):** Load managed `.dll` (and optional `.pdb`) bytes into memory streams so managed files are never locked on disk. *(Trade-off: `Assembly.Location` becomes empty; native `.dll`s still need separate handling.)*
  - **Option B — Shadow copying:** Copy the plugin directory/binaries into an ephemeral per-load temp folder, load from the shadow copy, and clean up shadow folders on unload/next startup. *(Works for managed assemblies, PDBs, native DLLs, and preserves `Assembly.Location`.)*
- [ ] Implement the chosen strategy in `PluginLoadContext` / `PluginLoadContextFactory` and expose any configuration on `PluginLoaderOptions`.
- [ ] Add unit/integration tests verifying:
  - Collectible `AssemblyLoadContext` unload (`WeakReference` + GC verification for core loader).
  - Immediate deletion/overwrite of the plugin's parent directory on disk after `UnloadAsync`.
- [ ] Document host/framework caveats (e.g., Blazor/ASP.NET Core internal reflection caches and plugin-authored static/event-handler hygiene) in `README.md`.

---

### 2. Step 3 — Dynamic Static Assets & Scoped CSS

Support static web assets shipped by dynamically loaded Razor Class Library plugins (`wwwroot/`, `/_content/{AssemblyName}/...`, and Blazor CSS isolation bundles such as `{AssemblyName}.styles.css` / `*.bundle.scp.css`).

**Tasks:**
- [ ] Design dynamic asset discovery for loaded plugins:
  - Resolve static files from embedded `ManifestEmbeddedFileProvider` / assembly resources and/or disk (`wwwroot` / `_content/{AssemblyName}` alongside the plugin directory, respecting the disk-unlocking strategy so static files aren't locked either).
  - Discover scoped CSS bundles generated by Razor Class Libraries.
- [ ] Implement dynamic serving & lifecycle management in `Mauren.Extensions.Plugins.Endpoints`:
  - Dynamically register/unregister plugin static asset providers on plugin load, reload, and unload.
  - Expose an ergonomic host endpoint/middleware registration API (e.g., `app.MapPluginStaticAssets<TContract>()` or integration within `MapPluginEndpoints<TContract>()`).
  - Expose a reactive service (similar to `IPluginComponentAssemblies`) listing active plugin stylesheet URLs so host layouts (`App.razor`) can dynamically render `<link rel="stylesheet" ... />` tags for loaded plugins.
- [ ] Add unit/integration tests covering load, reload (cache busting / updated content), unload (404 after unload), and multi-plugin asset isolation.
- [ ] Update `src/Mauren.Extensions.Plugins.Endpoints/README.md`.

---

### 3. Step 4 (Optional) — Plugin-Defined Authorization Policies & Handlers

Host-level authorization via `app.MapPluginEndpoints<TContract>().RequireAuthorization(...)` and `[Authorize]` attributes on plugin endpoints/components is already supported. Evaluate whether plugins also need to contribute their own authorization primitives at runtime.

**Tasks:**
- [ ] Evaluate demand and design for dynamic `IAuthorizationPolicyProvider` / `IAuthorizationHandler` aggregation across loaded plugins.
- [ ] Ensure any plugin-registered policies or handlers are cleanly unregistered on unload without leaving references rooted in the host authorization pipeline.
- [ ] Add unit tests and README documentation if implemented.
