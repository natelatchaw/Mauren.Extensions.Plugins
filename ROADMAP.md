# Mauren.Extensions.Plugins — Engineering Roadmap & Refactoring Guide

> **Repository Baseline (as of audit)**
> - **Branch:** `feat/razor-config-and-clean-unloading`
> - **Version:** `0.3.0` | **TFM:** `net10.0;net11.0` (`AspNetCore`: `net11.0`) | **Build:** Clean (0 warnings) | **Tests:** 146 / 146 passing
> - **Packages:** `Mauren.Extensions.Plugins.Abstractions`, `Mauren.Extensions.Plugins`, `Mauren.Extensions.Plugins.Hosting`, `Mauren.Extensions.Plugins.AspNetCore`
>
> **Versioned Roadmaps Convention:** Root `ROADMAP.md` tracks the active release (`v0.3.0`). Past releases: [`v0.1.0`](docs/roadmaps/v0.1.0.md), [`v0.2.0`](docs/roadmaps/v0.2.0.md). Next release: [`v0.4.0`](docs/roadmaps/v0.4.0.md). On release, archive this file to `docs/roadmaps/v0.3.0.md` and promote `docs/roadmaps/v0.4.0.md` to `ROADMAP.md`.

---

> **Workflow Protocol:** See [`PROTOCOL.md`](PROTOCOL.md) for how to use this roadmap with an AI orchestrator.

---

## Recommended Weekly Plan (Dependency-Ordered)

Work in this order to avoid reworking code twice (especially before Step 3 Dynamic Static Assets):

1. [x] **Day 1 — Core Correctness & DI Safety:**
   - [x] `BUG-01`
   - [x] `BUG-02`
   - [x] `BUG-04`
   - [x] `TEST-02` (core subset)
2. [x] **Day 2 — Assembly Isolation, Hosting & Unload Concurrency:**
   - [x] `BUG-03`
   - [x] `BUG-06`
   - [x] `CONC-01`
   - [x] `CONC-02`
   - [x] `CONC-03`
   - [x] `CONC-04`
3. [x] **Day 3 — Blazor / Endpoints Scoping, Performance & Structure:**
   - [x] `BUG-05`
   - [x] `BUG-07`
   - [x] `PERF-01`
   - [x] `PERF-02`
   - [x] `PERF-03`
   - [x] `ARCH-01`
   - [x] `ARCH-02`
   - [x] `ARCH-03`
4. [x] **Day 4 — Contract Evolution & Step 3 Prep:**
   - [x] `ARCH-04` (decision)
   - [x] `ARCH-05`
   - [x] `ARCH-06`
   - [x] `TEST-01`
5. [x] **Day 5 — Feature Delivery & Hardening:**
   - [x] `FEAT-01` (Step 3: Dynamic Static Assets & Scoped CSS)
   - [x] `BUG-08`
   - [x] `BUG-09`
   - [x] `DEVX-01`
   - [x] `DEVX-02`
   - [x] `TEST-03`

```mermaid
flowchart TD
    classDef done fill:#1e4620,stroke:#4caf50,color:#e8f5e9
    classDef todo fill:#1f2937,stroke:#60a5fa,color:#f3f4f6
    classDef optional fill:#2d2638,stroke:#a78bfa,color:#f3e8ff,stroke-dasharray: 4 3

    subgraph D1["Day 1 — Core Correctness & DI Safety"]
        BUG01["BUG-01 (done): CopyHostServices"]:::done
        BUG02["BUG-02 (done): Open generics & static Startup"]:::done
        BUG04["BUG-04 (done): ScanAsync cancellation & IDs"]:::done
    end

    subgraph D2["Day 2 — Isolation, Hosting & Unload Concurrency"]
        BUG03["BUG-03 (done): HostedServiceManager CT & timeout"]:::done
        BUG06["BUG-06 (done): Assembly sharing isolation"]:::done
        CONC01["CONC-01 (done): Endpoint unload drain"]:::done
        CONC02["CONC-02 (done): MapPluginEndpoints dedup"]:::done
        CONC03["CONC-03 (done): Reload registry ordering"]:::done
        CONC04["CONC-04 (done): Lazy factory creation"]:::done
    end

    subgraph D3["Day 3 — Blazor Scoping, Perf & Structure"]
        BUG05["BUG-05 (done): CompositeServiceProvider"]:::done
        BUG07["BUG-07 (done): Property activator parity"]:::done
        PERF01["PERF-01 (done): Compiled property setters"]:::done
        PERF02["PERF-02 (done): O(N^2) snapshot cleanup"]:::done
        PERF03["PERF-03 (done): Batch RemapLoadedPlugins"]:::done
        ARCH01["ARCH-01 (done): API naming & overload parity"]:::done
        ARCH02["ARCH-02 (done): Endpoints folder & SRP"]:::done
        ARCH03["ARCH-03 (done): Type discovery asymmetry"]:::done
    end

    subgraph D4["Day 4 — Contract Evolution & Step 3 Prep"]
        ARCH04["ARCH-04 (done): Package boundary decision"]:::done
        ARCH05["ARCH-05 (done): Enrich IPluginContext & lifecycle"]:::done
        ARCH06["ARCH-06 (done): Public XML doc cleanup"]:::done
        TEST01["TEST-01 (done): TestServer E2E routing"]:::done
        TEST04["TEST-04 (done): Split Razor test suite"]:::done
    end

    subgraph D5["Day 5 — Feature Delivery & Hardening"]
        FEAT01["FEAT-01 (done): Dynamic Static Assets & CSS"]:::done
        BUG08["BUG-08 (done): ShadowCopy guards & cleanup"]:::done
        BUG09["BUG-09 (done): CI SourceLink timing"]:::done
        PERF04["PERF-04 (done): LoggerMessage migration"]:::done
        DEVX01["DEVX-01 (done): .editorconfig hygiene"]:::done
        DEVX02["DEVX-02 (done): Analyzers & CI gates"]:::done
        DEVX03["DEVX-03 (done): LICENSE & multi-targeting"]:::done
        TEST02["TEST-02 (done): Regression & parity tests"]:::done
        TEST03["TEST-03 (done): Collectible ALC GC tests"]:::done
        TEST05["TEST-05 (done): Blazor static cache eviction"]:::done
    end

    subgraph OPT["Follow-Up / Optional Features"]
        FEAT02["FEAT-02 (deferred v0.4.0): Dynamic auth policies"]:::optional
        FEAT03["FEAT-03 (done): Hot-reload file watcher"]:::done
        FEAT04["FEAT-04 (done): Metrics & ActivitySource"]:::done
    end

    %% Core correctness into Day 2
    BUG01 --> BUG03
    BUG01 --> BUG06
    BUG02 --> CONC02
    BUG04 --> CONC03

    %% Day 2 into Day 3
    CONC01 --> PERF03
    CONC02 --> ARCH02
    CONC03 --> BUG08
    CONC04 --> BUG08
    BUG03 --> ARCH01
    BUG03 --> ARCH05
    BUG06 --> ARCH05

    %% Day 3 internal & into Day 4
    BUG05 --> TEST01
    BUG07 --> PERF01
    BUG07 --> TEST02
    PERF01 --> TEST03
    PERF02 --> ARCH02
    PERF03 --> ARCH02
    ARCH01 --> ARCH04
    ARCH02 --> ARCH04
    ARCH03 --> ARCH05
    ARCH06 --> DEVX02

    %% Day 4 into Day 5
    ARCH04 --> FEAT01
    ARCH05 --> FEAT01
    TEST01 --> FEAT01
    TEST04 --> TEST01
    TEST04 --> TEST02
    TEST04 --> TEST03

    %% Day 5 & Optional follow-ups
    BUG08 --> TEST03
    BUG09 --> DEVX03
    PERF04 --> DEVX01
    DEVX01 --> DEVX02
    FEAT01 --> FEAT02
    ARCH05 --> FEAT03
    PERF04 --> FEAT04
```

---

## Master Index

| ID | Priority | Status | Area / Package | Summary |
| :--- | :---: | :---: | :--- | :--- |
| `BUG-01` | **P0** | [x] | `Plugins` | `CopyHostServices` crashes on keyed services, duplicates multi-registered singletons, and swallows errors |
| `BUG-02` | **P0** | [x] | `Plugins` / `Endpoints` | Open generic types crash discovery; `static class Startup` rejected despite static method support |
| `BUG-03` | **P1** | [x] | `Hosting` | `HostedServiceManager` ignores `CancellationToken`s, hardcodes 5s timeout, and stops unstarted services |
| `BUG-04` | **P1** | [x] | `Plugins` | `ScanAsync` swallows `OperationCanceledException`; missing null/existence guards; virtual `GetPluginId` collisions |
| `BUG-05` | **P1** | [x] | `Endpoints` | `CompositeServiceProvider` breaks `IServiceScopeFactory` inside plugins and hides plugin `IEnumerable<T>` items |
| `BUG-06` | **P1** | [x] | `Plugins` | `PluginLoadContextBase` unconditionally shares any host-loaded assembly and misses lazily loaded contracts |
| `BUG-07` | **P1** | [x] | `Endpoints` | `PluginComponentPropertyActivator` registration-order fragility and Blazor default parity gaps |
| `BUG-08` | **P2** | [x] | `Plugins` | `ShadowCopyPluginLoadContextFactory` missing disposed guard, symlink cycle guard, and crash-orphan cleanup |
| `BUG-09` | **P2** | [x] | CI / Packaging | GitHub Actions passes `RepositoryUrl` on `pack --no-build` (breaking SourceLink) + missing license metadata |
| `CONC-01` | **P1** | [x] | `Endpoints` | `PluginEndpointDataSource` missing `_disposed` guard + in-flight HTTP request race during plugin unload |
| `CONC-02` | **P1** | [x] | `Endpoints` | Calling `MapPluginEndpoints<TContract>()` twice attaches duplicate singleton data source & leaks conventions |
| `CONC-03` | **P2** | [x] | `Plugins` | Reload exposes new context in `_registry` before old teardown completes; concurrent same-file loads duplicate work |
| `CONC-04` | **P2** | [x] | `Plugins` | `PluginLoaderOptions` eagerly instantiates disposable `IPluginLoadContextFactory` (leaks if overridden/unused) |
| `ARCH-01` | **P1** | [x] | All Packages | Unify naming (`AddHostedServiceManager` -> `AddPluginHostedServices`), `Add*`/`Map*` parity, and duplicate-call semantics |
| `ARCH-02` | **P1** | [x] | `Endpoints` | Reorganize flat folder layout, decompose `PluginComponentRegistry` (SRP), and deduplicate convention builders |
| `ARCH-03` | **P1** | [x] | `Plugins` / `Endpoints` | Reconcile public-only (`GetLoadableExportedTypes`) vs public+internal (`GetLoadableTypes`) discovery asymmetry |
| `ARCH-04` | **P2** | [x] | Solution Structure | Decide package boundary for Blazor/Razor components & static assets (`Endpoints` vs `AspNetCore` / split package) |
| `ARCH-05` | **P2** | [x] | `Abstractions` / `Hosting` | Enrich `IPluginContext<TContract>` (entry assembly, source path/file), `IPluginLoader`, and `IHostedLifecycleService` |
| `ARCH-06` | **P2** | [x] | `Plugins` / `Endpoints` | Fix public XML docs referencing `internal` types (`PluginEndpointDataSource`, `StartupEndpointRegistrationStrategy`, etc.) |
| `PERF-01` | **P1** | [x] | `Endpoints` | Replace reflection `PropertyInfo.SetValue` in `PluginComponentPropertyActivator` with compiled expression trees/delegates |
| `PERF-02` | **P2** | [x] | `Hosting` / `Endpoints` | Eliminate O(N²) `_pluginLoader.Plugins.Contains(...)` array snapshots and hoist `HashSet<Assembly>` outside `.Where()` |
| `PERF-03` | **P2** | [x] | `Endpoints` | Batch `PluginEndpointDataSource.RemapLoadedPlugins()` into one lock acquisition and one change-token swap |
| `PERF-04` | **P2** | [x] | All Packages | Migrate runtime `_logger.Log(...)` calls to source-generated `[LoggerMessage]` and unify structured log keys |
| `FEAT-01` | **P1** | [x] | `Endpoints` | **Step 3 — Dynamic Static Web Assets & Scoped CSS** (`wwwroot`, `/_content/{Asm}/...`, `*.styles.css` / `*.bundle.scp.css`) |
| `FEAT-02` | **P2** | Deferred | `AspNetCore` | **Step 4 — Plugin-Defined Authorization Policies & Handlers** (deferred to [`docs/roadmaps/v0.4.0.md`](docs/roadmaps/v0.4.0.md)) |
| `FEAT-03` | **P3** | [x] | `Plugins` / `Hosting` | Optional debounced hot-reload file watcher (`IFileProvider.Watch`) |
| `FEAT-04` | **P3** | [x] | All Packages | Observability: `System.Diagnostics.Metrics` counters and `ActivitySource` tracing spans |
| `TEST-01` | **P1** | [x] | `Test` | End-to-end ASP.NET Core routing tests (`TestServer`) covering `EndpointRoutingMiddleware`, 404 on unload, auth, groups |
| `TEST-02` | **P1** | [x] | `Test` | Regression tests covering `BUG-01`–`BUG-08` and cancellation/error edge cases |
| `TEST-03` | **P2** | [x] | `Test` | Collectible-ALC `WeakReference` GC tests across `HostedServiceManager`, `Endpoints`, `RazorComponents`, and `ShadowCopy` |
| `TEST-04` | **P2** | [x] | `Test` | Split `PluginRazorComponentsTests.cs` (1,125 lines) and extract shared test harness builders |
| `TEST-05` | **P2** | [x] | `Test` / `AspNetCore` | Investigate `MapRazorComponents` ALC retention after rendering a plugin `@page` |
| `DEVX-01` | **P2** | [x] | All Packages | Enforce `.editorconfig` hygiene (`var`, implicit lambdas, `ConfigureAwait(false)`, `using` ordering, EOF newlines) |
| `DEVX-02` | **P2** | [x] | Build / CI | Enable `AnalysisLevel=latest-recommended`, `EnforceCodeStyleInBuild`, `TreatWarningsAsErrors`, `dotnet format` & coverage |
| `DEVX-03` | **P3** | [x] | Packaging | Add `LICENSE` + `<PackageLicenseExpression>` and evaluate multi-targeting (`net10.0;net11.0` vs `net11.0`-only) |

---

## 1. Bugs & Correctness Defects

### [x] `BUG-01` (`P0`) — `PluginContainerFactory.CopyHostServices` Keyed Services Crash & Multi-Singleton Bug
- **Files & Symbols:**
  - `src/Mauren.Extensions.Plugins/PluginContainerFactory.cs` (`CopyHostServices`, lines 73–111)
  - `src/Mauren.Extensions.Plugins/PluginServiceCollectionExtensions.cs` (`BuildHostServiceDescriptors`, lines 257–319)
- **Problem / Current Behavior:**
  1. **Crash on Keyed Services:** Line 80 reads `serviceDescriptor.ImplementationInstance` unconditionally. In `Microsoft.Extensions.DependencyInjection.Abstractions`, accessing `ImplementationInstance` on a keyed `ServiceDescriptor` (`IsKeyedService == true`) throws `InvalidOperationException`. Because `BuildHostServiceDescriptors` matches on `descriptor.ServiceType == serviceType` without filtering `IsKeyedService`, forwarding any service type that has a keyed registration crashes plugin loading.
  2. **Silent Corruption of Multi-Registered Singletons:** Lines 87–102 call `serviceProvider.GetService(serviceDescriptor.ServiceType)` for each singleton descriptor. If the host registered 2+ singletons for the same `ServiceType` (e.g., multiple `IMyHandler` or `ILoggerProvider`), `GetService` returns only the *last* registered instance every time, duplicating the last instance N times and silently dropping the earlier registrations.
  3. **Silent Exception Swallowing:** Line 105 `catch { }` swallows resolution failures and falls through to `services.Add(serviceDescriptor)`, which can cause the plugin child container to instantiate a *second copy* of a host singleton (and dispose it on unload!).
  4. **Un-forwarded Transitive Dependencies on Scoped/Transient Services:** Copying a raw host `Scoped` or `Transient` `ServiceDescriptor` fails if its implementation constructor depends on another host service that was not forwarded.
  5. **Late Capture of Mutable `IServiceCollection`:** `AddPluginLoader<TContract>` captures the mutable `services` parameter in the singleton factory closure (line 121), rather than snapshotting or decoupling descriptor lookup cleanly.
- **Architectural Design Direction & Learning Topics:**
  - Inspect `ServiceDescriptor.IsKeyedService`, `ServiceKey`, `KeyedImplementationInstance`, and `IKeyedServiceProvider.GetKeyedService` vs `GetKeyedServices`.
  - Group host singleton descriptors by `(ServiceType, IsKeyedService, ServiceKey)`: for a single registration use `GetService`/`GetKeyedService`; for multi-registrations resolve `IEnumerable<T>` (via `GetServices` / `GetKeyedServices`) once and register each resolved instance (or forward via a non-owning factory delegate `_ => hostProvider.GetRequiredService(...)`—note that factory-registered singletons *are* tracked for disposal by the child container, whereas instance-registered singletons are *not*!).
  - Understand **MS.DI disposal ownership rules**: why `services.AddSingleton(type, instance)` never disposes `instance`, whereas `services.AddSingleton(type, sp => instance)` *does* dispose `instance` when the child `ServiceProvider` is disposed!
  - Decide whether `ForwardHostService` should also offer `ForwardKeyedHostService<TService>(Object? serviceKey)` and whether logging a warning on unresolvable forwarded singletons is better than silent `catch { }`.
- **Acceptance Criteria:**
  - Forwarding a service type with keyed registrations does not throw; keyed singletons are forwarded without transferring disposal ownership.
  - Forwarding a service type with multiple host singletons preserves all distinct instances in order.
  - No empty `catch { }` blocks remain.
- **Decisions Recorded:**
  - Expose both `ForwardHostService<T>()` (non-keyed only) and `ForwardKeyedHostService<T>(Object? serviceKey)` (plus non-generic `Type` overloads).
  - Use warn-and-skip (`LogLevel.Warning`) when forwarded singleton or fallback resolution fails.
  - Dropped the explicit lambda parameter types convention (IDE annotates them).

---

### [x] `BUG-02` (`P0`) — Open Generic Types Crash Discovery & `static class Startup` Is Rejected
- **Files & Symbols:**
  - `src/Mauren.Extensions.Plugins/PluginTypeDiscoverer.cs` (`Discover`, lines 13–32)
  - `src/Mauren.Extensions.Plugins/Internal/StartupServiceRegistrationStrategy.cs` (`ProvidesServices`, `Apply`, lines 31–79)
  - `src/Mauren.Extensions.Plugins.Endpoints/Internal/StartupEndpointRegistrationStrategy.cs` (`ProvidesEndpoints`, `Apply`, lines 26–53)
  - `src/Mauren.Extensions.Plugins.Endpoints/Internal/AssemblyExtensions.cs` (`HasRoutableComponents`, lines 52–57)
- **Problem / Current Behavior:**
  1. **Open Generic Types:** `typeof(TContract).IsAssignableFrom(type)` returns `true` for open generic classes like `public class GenericPlugin<T> : IMyPlugin`! Because `!type.ContainsGenericParameters` (and `!type.IsGenericTypeDefinition`) is not checked, `PluginTypeDiscoverer` returns it and `PluginContainerFactory` line 48 calls `services.AddTransient(type)`, which throws an `ArgumentException` when building the service provider. The same missing check exists in `StartupServiceRegistrationStrategy`, `StartupEndpointRegistrationStrategy`, and `HasRoutableComponents`.
  2. **`static class Startup` Broken:** Both `StartupServiceRegistrationStrategy` (line 28) and `StartupEndpointRegistrationStrategy` (line 23) include `BindingFlags.Static` in `MethodBindingFlags` to support `public static void ConfigureServices(...)` / `MapEndpoints(...)`. However:
     - In C#, a `static class` is compiled as `abstract sealed` (`type.IsAbstract == true && type.IsSealed == true`). Both strategies reject `type.IsAbstract`, so `public static class Startup` is **never discovered**!
     - Worse, `StartupServiceRegistrationStrategy` lines 41–43 still require a public constructor (`IConfiguration` or parameterless) and lines 56–71 still instantiate `Startup` even when `ConfigureServices` is `static`!
     - `StartupEndpointRegistrationStrategy` does not verify `methodInfo.ReturnType == typeof(void)` (or document whether non-void return types are allowed).
- **Architectural Design Direction & Learning Topics:**
  - Learn CLR reflection semantics for generic types (`IsGenericType`, `IsGenericTypeDefinition`, `ContainsGenericParameters`) and static classes (`IsAbstract && IsSealed`).
  - Design a clean predicate rule:
    - Reject `type.ContainsGenericParameters`.
    - For `Startup*` strategies: locate the target `MethodInfo` first. If `methodInfo.IsStatic`, allow `static class` (`IsAbstract && IsSealed`) and invoke with `instance: null` (skipping constructor checks entirely). If instance method, require `!type.IsAbstract` and appropriate constructor/DI activation.
  - Also consider supporting optional `IConfiguration` parameter on `static void ConfigureServices(IServiceCollection, IConfiguration)` as a natural ergonomic upgrade.
- **Acceptance Criteria:**
  - A plugin assembly containing `public class GenericPlugin<T> : ITestPlugin` alongside a concrete plugin loads cleanly (ignoring the open generic).
  - `public static class Startup { public static void ConfigureServices(IServiceCollection s) ... public static void MapEndpoints(IEndpointRouteBuilder e) ... }` works in both `Plugins` and `Endpoints`.

---

### [x] `BUG-03` (`P1`) — `HostedServiceManager` Ignores `CancellationToken`s, Hardcodes Timeout & Stops Unstarted Services
- **Files & Symbols:**
  - `src/Mauren.Extensions.Plugins.Hosting/HostedServiceManager.cs` (lines 100–135, 192–223, 319–346)
- **Problem / Current Behavior:**
  1. **Dropped `CancellationToken`s:** `OnLoadedAsync` (line 125) and `OnUnloadingAsync` (line 131) ignore their `cancellationToken` parameters. `StopAsync(CancellationToken cancellationToken)` (line 100) also ignores the host's shutdown `cancellationToken`.
  2. **Hardcoded 5-Second Stop Timeout:** Line 332 hardcodes `new CancellationTokenSource(TimeSpan.FromSeconds(5))`, ignoring `IOptions<HostOptions>.Value.ShutdownTimeout` and any caller-supplied `cancellationToken`.
  3. **Wrong Token Passed to `StartAsync`:** Line 199 passes `stoppingToken` (the long-lived stopping token) to `hostedService.StartAsync(stoppingToken)`, rather than linking with the startup `cancellationToken` from `IHostedService.StartAsync` / `OnLoadedAsync`. (Note: `BackgroundService.StartAsync(ct)` cancels its internal `ExecuteAsync` if `StartAsync` is called, wait—for `BackgroundService`, `ExecuteAsync` receives its *own* internal `_stoppingCts` canceled by `StopAsync`, NOT the `StartAsync` token; whereas custom `IHostedService` implementations use the `StartAsync` token for startup cancellation! Linking `stoppingToken` + `startCancellationToken` or documenting the contract carefully is essential—notice existing test `UnloadPlugin_CancelsPerPluginLinkedStoppingTokenWithoutCancellingHostLifetime` explicitly asserts that the token passed to `StartAsync` cancels on unload, so keep it linked to `stoppingTokenSource` AND optionally to the incoming `cancellationToken`.)
  4. **Stops Services That Failed or Never Started:** Lines 192–212 catch start exceptions and `break` if canceled, yet line 212 still passes the full original `hostedServices` list into `active`—so `StopAsync` is called on services that threw in `StartAsync` or were skipped after cancellation.
- **Architectural Design Direction & Learning Topics:**
  - Track a separate `List<IHostedService> startedServices` containing only services whose `StartAsync` succeeded.
  - Inject optional `IOptions<HostOptions>?` (or introduce `PluginHostingOptions`) so stop timeout defaults to `HostOptions.ShutdownTimeout` (or configurable override) and links with the incoming `cancellationToken` via `CancellationTokenSource.CreateLinkedTokenSource`.
  - Consider `IHostedLifecycleService` (`StartingAsync` / `StartedAsync` / `StoppingAsync` / `StoppedAsync`) from .NET 8+ (see `ARCH-05`).
- **Acceptance Criteria:**
  - A hosted service that throws in `StartAsync` does **not** have `StopAsync` called on unload.
  - Stop timeout honors `HostOptions.ShutdownTimeout` (or `PluginHostingOptions`) and respects incoming `CancellationToken` cancellation.

---

### [x] `BUG-04` (`P1`) — `PluginLoader.ScanAsync` Swallows Cancellation, Lacks Guards & Virtual `GetPluginId` Collides
- **Files & Symbols:**
  - `src/Mauren.Extensions.Plugins/PluginLoader.cs` (`LoadAsync`, `UnloadAsync`, `ScanAsync`, `GetPluginId`, lines 215–327, 421–501, 572–578)
- **Problem / Current Behavior:**
  1. **`OperationCanceledException` Swallowed in `ScanAsync`:** Lines 483–496 wrap `await pluginLoader.LoadAsync(file, cancellationToken)` in `catch (Exception exception)`. If `cancellationToken` fires *during* `LoadAsync`, the `OperationCanceledException` is caught, logged as a Warning ("Failed to load plugin context..."), and swallowed (returning normally if it was the last candidate file).
  2. **Missing Argument Validation:** `LoadAsync(file)`, `UnloadAsync(id)`, and both `ScanAsync` overloads do not validate `ArgumentNullException.ThrowIfNull(...)` / `ArgumentException.ThrowIfNullOrWhiteSpace(...)`.
  3. **Root `ScanAsync` Existence Inconsistency:** `ScanAsync(IFileProvider, String subpath)` checks `if (directoryContents.Exists is false) throw new InvalidOperationException(...)`, whereas `ScanAsync(IFileProvider)` does not check `directoryContents.Exists` and does not check `cancellationToken.ThrowIfCancellationRequested()` between subdirectories.
  4. **`GetPluginId` Collisions for Non-Physical `IFileProvider`:** Line 575 falls back to `file.Name` when `file.PhysicalPath` is null/empty. With `InMemoryPluginLoadContextFactory` + a virtual `IFileProvider` (e.g., `EmbeddedFileProvider` or custom virtual provider), `PluginA/Plugin.dll` and `PluginB/Plugin.dll` both receive ID `"Plugin.dll"`, causing the second plugin to silently overwrite and unload the first!
  5. **Double Logging on Candidate Failure:** `LoadAsync` logs at `Debug` and rethrows; `ScanAsync` catches and logs at `Warning`.
- **Architectural Design Direction & Learning Topics:**
  - Add `catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }` before `catch (Exception)` in `ScanAsync`.
  - Pass an optional logical subpath/identity helper from `ScanAsync(fileProvider, subpath)` into internal loading (or normalize `subpath + "/" + file.Name` when `file.PhysicalPath` is null).
  - Add `ArgumentNullException.ThrowIfNull` / `ArgumentException.ThrowIfNullOrWhiteSpace` guards at public/explicit interface entry points and `.ConfigureAwait(false)` on lines 440 & 489.
- **Acceptance Criteria:**
  - Canceling `ScanAsync` mid-load propagates `OperationCanceledException` immediately without logging a false plugin-load failure warning.
  - Virtual `IFileProvider` plugins in distinct subdirectories with identical filenames get distinct IDs.
  - Null arguments throw `ArgumentNullException` consistently.

---

### [x] `BUG-05` (`P1`) — `CompositeServiceProvider` Breaks `IServiceScopeFactory` & Hides Plugin `IEnumerable<T>` Items
- **Files & Symbols:**
  - `src/Mauren.Extensions.Plugins.Endpoints/Internal/CompositeServiceProvider.cs` (lines 52–133)
- **Problem / Current Behavior:**
  1. **`IServiceScopeFactory` Leakage (Major Real-World Blazor Pitfall):** Resolving `IServiceScopeFactory` (e.g., inside a Blazor Interactive Server component or Minimal API endpoint to run background/unit-of-work DB operations) hits `_hostServiceProvider.GetService(typeof(IServiceScopeFactory))` first and returns the **host's** scope factory. Any scope created from it (`using var scope = scopeFactory.CreateScope()`) is a host-only scope that **cannot resolve any plugin services**!
  2. **`IEnumerable<T>` Shadowing:** Lines 62–68 and 79–86 return *only* the host's elements whenever the host has at least 1 registration for `T`, completely hiding plugin registrations for `T`. (For example, if both host and plugin register `IValidator<Order>` or `IMenuContributor`, injecting `IEnumerable<IMenuContributor>` inside a plugin endpoint drops the plugin's own contributors!)
  3. **Per-Probe Allocation in `IsService` / `IsKeyedService`:** Lines 113–131 resolve `IServiceProviderIsService` / `IServiceProviderIsKeyedService` via `GetService<T>()` on every call instead of casting directly (`_hostServiceProvider as IServiceProviderIsService ?? ...`) or caching in the constructor.
- **Architectural Design Direction & Learning Topics:**
  - Design a `CompositeServiceScopeFactory` / `CompositeAsyncServiceScope` returned when `serviceType == typeof(IServiceScopeFactory)` that creates paired host + plugin `AsyncServiceScope`s, exposes a `CompositeServiceProvider` over them, and disposes both scopes cleanly on `Dispose`/`DisposeAsync`!
  - Carefully evaluate `IEnumerable<T>` resolution semantics:
    - Option A (Current): Host-first fallback (avoids mixing host framework internal collections like `IEnumerable<IConfigureOptions<...>>` unexpectedly).
    - Option B (Merge/Concat): Concatenate host + plugin enumerables (deduplicating shared forwarded singletons by reference equality!). Understand why merging `IEnumerable<IConfigureOptions<T>>` could matter and test thoroughly before changing!
- **Acceptance Criteria:**
  - Injecting `IServiceScopeFactory` in a plugin endpoint or Blazor component and calling `CreateScope()` / `CreateAsyncScope()` resolves both host and plugin scoped services and disposes both scopes cleanly.
  - Document and test the chosen `IEnumerable<T>` policy explicitly.

---

### [x] `BUG-06` (`P1`) — `PluginLoadContextBase` Assembly-Sharing Isolation & Lazy-Loading Flaw
- **Files & Symbols:**
  - `src/Mauren.Extensions.Plugins/Internal/PluginLoadContextBase.cs` (`Load`, `LoadUnmanagedDll`, lines 53–101)
- **Problem / Current Behavior:**
  1. **Breaks Dependency Version Isolation:** Lines 56–57 check `AssemblyLoadContext.Default.Assemblies.FirstOrDefault(a => a.GetName().Name == assemblyName.Name)`. If the host happens to load *any* library (e.g., `Newtonsoft.Json 13.0`, `Serilog 4.0`, `Humanizer`), a plugin that ships a different/incompatible version is silently forced onto the host's copy—defeating one of the core guarantees of isolated `AssemblyLoadContext`s.
  2. **Lazy-Loaded Shared Contract Hazard:** Conversely, if a shared contract/DTO assembly is referenced by the host, **not yet loaded** into `AssemblyLoadContext.Default` at plugin load time (because .NET loads assemblies lazily on first JIT use), `AssemblyLoadContext.Default.Assemblies` won't contain it yet! The plugin then loads its *own* private copy from its directory, causing subtle `InvalidCastException` / type identity mismatches when the host later loads the same assembly.
  3. **No Culture/Satellite Assembly Fallback Without `.deps.json`:** Lines 67–74 only look for `{baseDir}/{name}.dll`, missing `{baseDir}/{culture}/{name}.dll` for localized `.resources.dll` files when `.deps.json` is absent.
  4. **No Sibling Native DLL Fallback Without `.deps.json`:** `LoadUnmanagedDll` only queries `_resolver`, which returns `null` when `.deps.json` is absent.
- **Architectural Design Direction & Learning Topics:**
  - Study .NET's official plugin isolation model (`AssemblyLoadContext` + `ExcludeAssets="runtime"` on shared contract project references in plugin `.csproj` files):
    - When a plugin builds with `<Private>false</Private><ExcludeAssets>runtime</ExcludeAssets>` on shared contracts, the contract DLL is *not* in the plugin folder/deps, so returning `null` from `Load(AssemblyName)` automatically falls back to `AssemblyLoadContext.Default` (even if lazily loaded!).
    - When a plugin *does* ship a dependency, should host-first or plugin-first win?
  - Design an explicit **Assembly Sharing Policy** (e.g., `PluginAssemblySharingOptions` / `SharedAssemblies` allow-list + default contract assembly auto-sharing, or `HostFirst` vs `PluginIsolated` modes) so hosts can opt into strict dependency isolation while keeping shared contracts type-identical!
- **Acceptance Criteria:**
  - Shared contracts resolve to `AssemblyLoadContext.Default` reliably even before the host has JIT-touched them.
  - A plugin shipping a different version of a third-party library than the host can run isolated without `MissingMethodException` / version collision (when configured for isolation).
- **Decisions Recorded:**
  - Decoupled `PluginAssemblySharingOptions` from individual `Use*` calls via global `services.ConfigurePluginAssemblySharing(...)` (DI `IOptions<PluginAssemblySharingOptions>`) plus order-independent per-contract `PluginLoaderOptions.ConfigureAssemblySharing(...)`. Built-in factories keep optional `PluginAssemblySharingOptions?` constructor parameters for direct non-DI construction; `PluginLoadContextBase` remains `internal` for now.

---

### [x] `BUG-07` (`P1`) — `PluginComponentPropertyActivator` Registration-Order Fragility & Blazor Parity
- **Files & Symbols:**
  - `src/Mauren.Extensions.Plugins.Endpoints/Internal/PluginComponentPropertyActivator.cs` (lines 70–100, 234–287)
- **Problem / Current Behavior:**
  1. **Registration-Order Fragility:** `Register(services)` inspects `services` at registration time. If the user calls `services.AddSingleton<IComponentPropertyActivator, MyCustomActivator>()` *after* `AddPluginRazorComponents<TContract>()`, `MyCustomActivator` completely overwrites `PluginComponentPropertyActivator`, silently breaking all plugin `@inject` resolution!
  2. **Property Hiding (`new`) vs Override Detection:** Line 256 deduplicates properties across the inheritance hierarchy using `setter.IsPrivate is false && seenOverridableNames.Add(property.Name)`. If a derived component hides a base property using the `new` keyword (with a different property type), or overrides a virtual property with a non-virtual base, checking by name alone diverges from Blazor's `DefaultComponentPropertyActivator` (which uses `PropertyInfo.GetBaseDefinition` / method-level `GetBaseDefinition()`).
  3. **Missing `[Inject]` Support on `IKeyedServiceProvider` When `Key` Is Missing vs Null:** Good that keyed injection is supported; verify parity with ASP.NET Core 11's `DefaultComponentPropertyActivator` (including `KeyedService.AnyKey` or optional/cascading behaviors if any were added in .NET 10/11).
- **Architectural Design Direction & Learning Topics:**
  - Understand ASP.NET Core's `IComponentPropertyActivator` resolution in `ComponentFactory`: by default, `AddRazorComponents()` does **not** register `IComponentPropertyActivator` in DI (Blazor falls back to an internal singleton).
  - Explore options for order-independent decoration (e.g., documenting registration order clearly vs decorating via `IHostedService`/startup validation vs `TryAdd` + explicit `DecorateComponentPropertyActivator` helper).
  - Align property walking logic with `setter.GetBaseDefinition()` so `override` is deduplicated accurately while `new` shadowed properties on base classes still receive their injected dependencies.
- **Acceptance Criteria:**
  - Base-class `[Inject]` property hidden by a derived `new` `[Inject]` property of a different type populates both properties properly.
  - Behavior is verified against Blazor's built-in property injection semantics.
- **Decisions Recorded:**
  - Chose Option B: kept `Register` idempotent against the *last* non-keyed `IComponentPropertyActivator` descriptor (ignoring keyed descriptors), exposed `IServiceCollection.EnsurePluginComponentPropertyActivator()` to re-wrap later custom registrations, and added `EnsureActive(serviceProvider)` fail-fast validation in both `MapPluginEndpoints` and `MapPluginRazorComponents`.
  - Deduplicated overridden setters via `MethodInfo.GetBaseDefinition()` while preserving `new` hidden base properties, skipped indexers, and included keyed service keys in missing-service exception messages.

---

### [x] `BUG-08` (`P2`) — `ShadowCopyPluginLoadContextFactory` Edge Cases & Orphan Cleanup
- **Files & Symbols:**
  - `src/Mauren.Extensions.Plugins/ShadowCopyPluginLoadContextFactory.cs` (lines 56–157)
  - `src/Mauren.Extensions.Plugins/ShadowCopyOptions.cs`
- **Problem / Current Behavior:**
  1. **Missing Disposed Guard:** Calling `Load()` after `Dispose()` does not throw `ObjectDisposedException`; it silently recreates directories inside the disposed `_sessionDirectory` and leaks them permanently.
  2. **Symlink / Reparse-Point Cycle Risk:** `CopyDirectory` guards against recursing into `_baseDirectory`, but does not check `(File.GetAttributes(subdirectory) & FileAttributes.ReparsePoint) != 0`, so directory junctions/symlinks inside a plugin folder can cause infinite recursion or copy arbitrary host directories.
  3. **Crash Orphan Accumulation:** If the host crashes abruptly (`SIGKILL`, OOM, power loss), `Dispose()` never runs and `{ProcessId}_{Guid}` directories accumulate indefinitely under `%TEMP%\Mauren.Extensions.Plugins\ShadowCopy`.
- **Architectural Design Direction & Learning Topics:**
  - Add `Interlocked` `_disposed` tracking + `ObjectDisposedException.ThrowIf` in `Load()`.
  - Guard against `FileAttributes.ReparsePoint` (or configurable symlink policy) in `CopyDirectory`.
  - Add an optional `CleanStaleSessionsOnStartup` option on `ShadowCopyOptions`: parse `{pid}_{guid}` folder names under `_baseDirectory` and delete directories whose PID no longer corresponds to a running process (with safe `ArgumentException` / `InvalidOperationException` handling around `Process.GetProcessById`).
- **Acceptance Criteria:**
  - Calling `Load()` on a disposed factory throws `ObjectDisposedException`.
  - Stale session directories from terminated processes are safely pruned when enabled.

---

### [x] `BUG-09` (`P2`) — CI SourceLink `RepositoryUrl` Timing Bug
- **Files & Symbols:**
  - `.github/workflows/ci.yml` (lines 46, 65)
  - `Directory.Build.props` (lines 20–36)
- **Problem / Current Behavior:**
  - In `.github/workflows/ci.yml`, `dotnet build` runs on line 46 **without** `-p:RepositoryUrl`, and then `dotnet pack --no-build` passes `-p:RepositoryUrl="https://github.com/${{ github.repository }}.git"` on line 65.
  - SourceLink generates the embedded `sourcelink.json` mapping inside the DLL/PDB during **compile (`build`)**, not during `pack --no-build`! Consequently, NuGet packages built on GitHub Actions have GitHub in their `.nuspec` metadata but still embed the GitLab URL (`gitlab.mauren.social`) in their SourceLink symbols.
- **Architectural Design Direction & Learning Topics:**
  - Pass `-p:RepositoryUrl="https://github.com/${{ github.repository }}.git"` on **both** `dotnet build` and `dotnet pack` in `.github/workflows/ci.yml` (or set it via `Directory.Build.props` conditionally when `GITHUB_ACTIONS == 'true'`).
- **Acceptance Criteria:**
  - Inspecting a `.nupkg` built under GitHub Actions confirms both `.nuspec` and embedded PDB SourceLink JSON point to GitHub.

---

## 2. Concurrency, Lifecycle & Clean-Unload Hardening

### [x] `CONC-01` (`P1`) — `PluginEndpointDataSource` Disposal Race & In-Flight Request Unload Safety
- **Files & Symbols:**
  - `src/Mauren.Extensions.Plugins.Endpoints/PluginEndpointDataSource.cs` (lines 209–376, 463–473)
  - `src/Mauren.Extensions.Plugins.Endpoints/Internal/PluginEndpointRouteBuilder.cs` (lines 83–107)
- **Problem / Current Behavior:**
  1. **No `_disposed` Guard in `PluginEndpointDataSource`:** `Dispose()` disposes `_changeTokenSource` inside `_lock` without setting a `_disposed` flag. If `Register`, `Unregister`, or `AddConventionCore` runs concurrently with or after `Dispose()`, `RebuildAndSwapTokenLocked()` allocates a new undisposed `CancellationTokenSource` and/or cancels an already-disposed one (`ObjectDisposedException`).
  2. **In-Flight Request Unload Race:** Between ASP.NET Core matching a route and `PluginEndpointRouteBuilder`'s wrapped `RequestDelegate` running (or while an async endpoint is actively executing), `PluginLoader.UnloadAsync` can dispose the plugin's `IServiceProvider` and unload its `AssemblyLoadContext`. That causes `_serviceProvider.CreateAsyncScope()` to throw `ObjectDisposedException` (an unhandled HTTP 500) or tears down scoped services mid-request!
- **Architectural Design Direction & Learning Topics:**
  - Add a `_disposed` flag checked under `_lock` in `PluginEndpointDataSource` (short-circuiting `Register`/`Unregister`/`AddConventionCore` cleanly if disposed).
  - Explore **graceful in-flight request draining** on plugin unload:
    - Track an atomic per-plugin active request counter (e.g., `CountdownEvent` / `AsyncCountdown` / `ReaderWriterLockSlim`-style gate) attached to the plugin's wrapped endpoints.
    - During `OnUnloadingAsync`: (1) remove endpoints and signal `IChangeToken` so no *new* requests match, (2) reject late-arriving requests that raced route matching with `503 Service Unavailable` or `404 Not Found` (rather than crashing with `ObjectDisposedException`), and (3) optionally await in-flight requests up to a configurable drain timeout before returning to `PluginLoader` to dispose the container!
- **Acceptance Criteria:**
  - Disposing `PluginEndpointDataSource` concurrently with load/unload/convention calls never throws `ObjectDisposedException` or leaks a `CancellationTokenSource`.
  - Unloading a plugin while an HTTP request is mid-flight drains cleanly (up to timeout) without throwing `ObjectDisposedException` inside the active request.

---

### [x] `CONC-02` (`P1`) — Duplicate `MapPluginEndpoints<TContract>()` Registration & Shared Convention Mutation
- **Files & Symbols:**
  - `src/Mauren.Extensions.Plugins.Endpoints/PluginEndpointRouteBuilderExtensions.cs` (lines 31–41)
  - `src/Mauren.Extensions.Plugins.Endpoints/PluginEndpointServiceCollectionExtensions.cs` (lines 47–63)
  - `src/Mauren.Extensions.Plugins.Endpoints/PluginRazorComponentsEndpointRouteBuilderExtensions.cs` (lines 51–88)
- **Problem / Current Behavior:**
  - `AddPluginEndpoints<TContract>` registers `PluginEndpointDataSource<TContract>` directly as a **singleton**. Calling `MapPluginEndpoints<TContract>()` twice (e.g., under two groups or accidentally twice) adds the *same* `EndpointDataSource` instance twice to `endpoints.DataSources` (causing `AmbiguousMatchException` at runtime!) and mutates shared `_conventions`.
  - By contrast, `MapPluginRazorComponents<TContract, TRootComponent>()` creates a *new* `PluginEndpointDataSource<TContract>` per call and validates `PluginRazorComponentsMarker<TContract>` with a helpful exception message, whereas `MapPluginEndpoints<TContract>()` throws an obscure `InvalidOperationException` naming the `internal` type `PluginEndpointDataSource<T>` if `AddPluginEndpoints` wasn't called!
- **Architectural Design Direction & Learning Topics:**
  - Align `AddPluginEndpoints<TContract>` / `MapPluginEndpoints<TContract>` with the cleaner factory/marker pattern used by `MapPluginRazorComponents`:
    - Register a `PluginEndpointsMarker<TContract>` (or options/factory service) in `AddPluginEndpoints<TContract>()`.
    - Validate the marker in `MapPluginEndpoints<TContract>()` with a clear actionable error message.
    - Create a dedicated `PluginEndpointDataSource<TContract>` per `MapPluginEndpoints` call (or guard against duplicate attachment), and ensure its lifecycle is cleanly disposed with host shutdown via a dedicated host-lifetime disposable tracker (not stuffed into `PluginComponentRegistry`, see `ARCH-02`).
- **Acceptance Criteria:**
  - Calling `MapPluginEndpoints<TContract>()` without `AddPluginEndpoints<TContract>()` throws a clear `InvalidOperationException` naming `AddPluginEndpoints<TContract>()`.
  - Calling `MapPluginEndpoints<TContract>()` under two separate `MapGroup`s (or guarding duplicate calls) behaves predictably without shared convention corruption.

---

### [x] `CONC-03` (`P2`) — Reload Registry Ordering & Concurrent Same-File Load Deduplication
- **Files & Symbols:**
  - `src/Mauren.Extensions.Plugins/PluginLoader.cs` (`LoadAsync`, lines 215–285)
- **Problem / Current Behavior:**
  1. **Observable Uninitialized State During Reload:** Lines 245–262 insert the *new* `context` into `_registry` **before** `await TearDownAsync(previous, cancellationToken)` completes. While `OnUnloadingAsync(previous)` is executing, `loader.Plugins` already exposes the new context even though its `OnLoadedAsync` handlers haven't run yet!
  2. **Wasted Concurrent Same-File Loads:** Because `CreatePluginContext(file)` runs outside `_gate`, two concurrent `LoadAsync` calls for the exact same file both load the assembly, build a DI container, and then serialize inside `_gate`—immediately loading and tearing down the first copy.
- **Architectural Design Direction & Learning Topics:**
  - On reload inside `_gate`: check `_registry.TryRemove(context.Id, out previous)` first -> `await TearDownAsync(previous)` -> insert new `context` into `_registry` -> notify `OnLoadedAsync`. That guarantees `loader.Plugins` never exposes a half-replaced plugin while `previous` is still tearing down (and aligns with `IPluginLifecycleHandler` docs!).
  - Evaluate whether per-ID single-flight or simply moving `CreatePluginContext` (or keeping it outside `_gate` with documented behavior) is preferable; note that keeping heavy I/O outside `_gate` avoids blocking unrelated unloads, while a per-ID lock or fast-path check could prevent duplicate work.
- **Acceptance Criteria:**
  - During `OnUnloadingAsync` of a reloaded plugin, `loader.Plugins` does not yet contain the replacement context; during `OnLoadedAsync` of the replacement, `loader.Plugins` contains only the replacement context.

---

### [x] `CONC-04` (`P2`) — Eager Factory Construction Leak in `PluginLoaderOptions`
- **Files & Symbols:**
  - `src/Mauren.Extensions.Plugins/PluginLoaderOptions.cs` (lines 42–48, 121–171)
  - `src/Mauren.Extensions.Plugins/PluginServiceCollectionExtensions.cs` (lines 107–110)
- **Problem / Current Behavior:**
  - `options.UseInMemoryLoading()` and `options.UseShadowCopying()` eagerly instantiate `new InMemoryPluginLoadContextFactory(...)` / `new ShadowCopyPluginLoadContextFactory(...)` inside the `Action<PluginLoaderOptions>` callback.
  - If a caller invokes `options.UseShadowCopying()` and later overrides it with `options.UseInMemoryLoading()` or `options.UseLoadContextFactory(...)`, or if `IPluginLoader<TContract>` is never resolved from DI, the eagerly constructed `ShadowCopyPluginLoadContextFactory` (which is `IDisposable`) is never disposed!
- **Architectural Design Direction & Learning Topics:**
  - Store `internal Func<IServiceProvider, IPluginLoadContextFactory>? LoadContextFactoryProvider { get; private set; }` on `PluginLoaderOptions` instead of eagerly instantiating the factory.
  - Invoke the factory delegate lazily inside `services.AddSingleton<IPluginLoader<TContract>>(sp => ...)`. As a bonus, this enables `options.UseLoadContextFactory<TFactory>()` resolved via DI (`ActivatorUtilities.CreateInstance` or `sp.GetRequiredService`)!
- **Acceptance Criteria:**
  - Calling `UseShadowCopying()` followed by `UseInMemoryLoading()` never constructs a `ShadowCopyPluginLoadContextFactory`.
  - No `IDisposable` objects are created until `IPluginLoader<TContract>` is actually resolved.

---

## 3. Architecture, Project Structure, Namespacing & API Consistency

### [x] `ARCH-01` (`P1`) — Cross-Package API Naming, Overloads & Registration Consistency
- **Files & Symbols:**
  - `src/Mauren.Extensions.Plugins.Hosting/PluginHostingServiceCollectionExtensions.cs` (`AddHostedServiceManager<TContract>`)
  - `src/Mauren.Extensions.Plugins/PluginServiceCollectionExtensions.cs` (`AddPluginLoader<TContract>`)
  - `src/Mauren.Extensions.Plugins.Endpoints/PluginEndpointServiceCollectionExtensions.cs` (`AddPluginEndpoints<TContract>`)
  - `src/Mauren.Extensions.Plugins.Endpoints/PluginRazorComponentsServiceCollectionExtensions.cs` (`AddPluginRazorComponents<TContract>`)
- **Problem / Current Behavior:**
  1. **Naming Inconsistency:** Every extension method starts with `AddPlugin*` (`AddPluginCore`, `AddPluginLoader`, `AddPluginEndpoints`, `AddPluginRazorComponents`) **except** `AddHostedServiceManager<TContract>()` in `Hosting`! This breaks IntelliSense discoverability (`services.AddPlugin...`) and sounds like a non-plugin generic host utility.
  2. **Mandatory `IConfiguration` Parameter on `AddPluginLoader`:** Unlike all other `AddPlugin*` methods, `AddPluginLoader<TContract>(IConfiguration, ...)` forces the user to pass `builder.Configuration` even though `IConfiguration` is already registered in DI (and `BuildHostServiceDescriptors` already checks `hostProvider.GetService<IConfiguration>()`).
  3. **Inconsistent Logger Resolution:** `PluginServiceCollectionExtensions` falls back gracefully to `NullLogger<PluginLoader<TContract>>()`, whereas `PluginEndpointServiceCollectionExtensions` and `PluginRazorComponentsEndpointRouteBuilderExtensions` call `GetRequiredService<ILogger<...>>()` (throwing in minimal `ServiceCollection` setups without `AddLogging()`).
  4. **Silent Ignore on Repeated `Add*` Calls:** Calling `AddPluginLoader<TContract>` or `AddPluginEndpoints<TContract>` a second time silently ignores the second `configureOptions` delegate (and in `AddPluginEndpoints`, actually executes `configureOptions` and throws away the result!). Standard .NET `IOptions<T>` / `Configure<T>(...)` composes multiple configuration calls cleanly.
- **Architectural Design Direction & Learning Topics:**
  - Rename `AddHostedServiceManager<TContract>` -> `AddPluginHostedServices<TContract>` (with `[Obsolete]` forwarding shim if preserving 0.x backwards compatibility, or clean break before 1.0).
  - Add parameterless-config overload: `AddPluginLoader<TContract>(this IServiceCollection services, Action<PluginLoaderOptions>? configureOptions = null)` resolving `IConfiguration` from `IServiceProvider` (falling back to an empty `IConfiguration`).
  - Use consistent `GetService<ILogger<T>>() ?? NullLogger<T>.Instance` (or `ILoggerFactory`) across all packages.
  - Explore migrating `PluginLoaderOptions` / `PluginEndpointOptions` / `ShadowCopyOptions` to standard `Microsoft.Extensions.Options` (`services.Configure<PluginLoaderOptions<TContract>>(...)` or keyed/named options) so multiple configuration callbacks compose instead of silently dropping!
- **Acceptance Criteria:**
  - All host DI entry points follow `AddPlugin*<TContract>` naming and work smoothly in minimal DI containers without `AddLogging()`.
  - `builder.Services.AddPluginLoader<IMyPlugin>()` works without passing `builder.Configuration`.
- **Decisions Recorded:**
  - Clean rename of `AddHostedServiceManager<TContract>` → `AddPluginHostedServices<TContract>` (no `[Obsolete]` shim, pre-1.0).
  - Added `AddPluginLoader<TContract>(this IServiceCollection, Action<PluginLoaderOptions>?)` overload resolving `IConfiguration` from DI with a zero-dependency `NullConfiguration` fallback, and stored per-contract `PluginLoaderOptions` in `PluginLoaderOptionsHolder<TContract>` so repeated calls compose synchronously (preserving fail-fast argument validation inside `configureOptions` and the `internal` constructor on `PluginLoaderOptions`).
  - Switched `MapPluginEndpoints` and `MapPluginRazorComponents` to `GetService<ILogger<...>>() ?? NullLogger<...>.Instance`.

---

### [x] `ARCH-02` (`P1`) — Folder Reorganization & SRP Decomposition in `Mauren.Extensions.Plugins.Endpoints`
- **Files & Symbols:**
  - `src/Mauren.Extensions.Plugins.Endpoints/` (all 25 files currently flat in root + flat `Internal/`)
  - `src/Mauren.Extensions.Plugins.Endpoints/Internal/PluginComponentRegistry.cs` (454 lines, 3 responsibilities)
  - `src/Mauren.Extensions.Plugins.Endpoints/PluginEndpointConventionBuilder.cs` & `PluginRazorComponentsEndpointConventionBuilder.cs`
- **Problem / Current Behavior:**
  1. **Flat Structure Won't Scale for Step 3 & Step 4:** Minimal API mapping, Blazor Razor Component mapping, composite DI scoping, and route-builder wrapping are all mixed flat in root and `Internal/`. Adding Step 3 (Static Assets) and Step 4 (Authorization) will make this directory cluttered and hard to navigate.
  2. **`PluginComponentRegistry` Violates Single Responsibility Principle (SRP):** It currently manages:
     - (a) `IPluginComponentAssemblies` (tracking loaded assemblies + routable assembly snapshots + `Changed` event),
     - (b) active `PluginComponentScopeCache` registration and proactive circuit eviction, AND
     - (c) arbitrary host-lifetime `IDisposable` tracking (`TrackDisposable(dataSource)` for `MapPluginRazorComponents`).
  3. **Duplicated Convention Builder Boilerplate:** `PluginEndpointConventionBuilder` and `PluginRazorComponentsEndpointConventionBuilder` duplicate identical `_addConvention` / `_addFinallyConvention` / `Add` / `Finally` plumbing.
- **Architectural Design Direction & Learning Topics:**
  - Reorganize folders cleanly by feature slice (while keeping public namespaces stable so consumers aren't broken!):
    ```text
    src/Mauren.Extensions.Plugins.Endpoints/
    ├── DependencyInjection/        # *ServiceCollectionExtensions.cs
    ├── Builder/                    # *RouteBuilderExtensions.cs, *ConventionBuilder*.cs
    ├── Routing/                    # PluginEndpointDataSource, PluginEndpointRouteBuilder, IPluginEndpointMapper, TypeEndpointRegistrationMapper, StartupEndpointRegistrationStrategy, IEndpointRegistrationStrategy, PluginEndpointOptions
    ├── Scoping/                    # CompositeServiceProvider, PluginRequestServicesContext
    ├── RazorComponents/            # IPluginComponentAssemblies, PluginComponentRegistry, PluginComponentScopeCache, PluginComponentPropertyActivator, PluginComponentSource, RazorComponentEndpointMapper, PluginRazorComponentsMarker
    ├── StaticAssets/               # (Upcoming FEAT-01)
    └── Internal/                   # Shared AssemblyExtensions, HostDisposableRegistry
    ```
  - Extract a tiny internal `PluginEndpointLifetimeTracker : IDisposable` (registered once as singleton) to own mapped `EndpointDataSource` lifetimes instead of hijacking `PluginComponentRegistry.TrackDisposable`.
  - Optionally extract a shared `internal abstract class PluginConventionBuilderBase : IEndpointConventionBuilder` (or keep sealed types delegating cleanly).
- **Acceptance Criteria:**
  - Feature boundaries are obvious at a glance in Solution Explorer; `PluginComponentRegistry` only owns component-assembly & component-scope tracking; all public namespaces remain clean and ergonomic.
- **Decisions Recorded:**
  - Reorganized into `DependencyInjection/`, `Builder/`, `Routing/`, `Scoping/`, `RazorComponents/`, and `Internal/` via `git mv`; `PluginEndpointLifetimeTracker` was already extracted during `CONC-02`.
  - Flattened `Mauren.Extensions.Plugins.Endpoints.Internal` into `Mauren.Extensions.Plugins.Endpoints` and configured `NamespaceFoldersToSkip` in `Mauren.Extensions.Plugins.Endpoints.csproj.DotSettings` so public API stays in one flat namespace without Rider warnings.
  - Kept `PluginEndpointConventionBuilder` and `PluginRazorComponentsEndpointConventionBuilder` as separate `sealed` classes (C# forbids `public` classes inheriting an `internal abstract` base class).
  - Added [architecture.md](docs/architecture.md) documenting the concurrency rules, lock order, batch remap, and graceful unload invariants.

---

### [x] `ARCH-03` (`P1`) — Reconcile Public vs. Internal Type Discovery Asymmetry
- **Files & Symbols:**
  - `src/Mauren.Extensions.Plugins/Internal/AssemblyExtensions.cs` (`GetLoadableExportedTypes` — public types only)
  - `src/Mauren.Extensions.Plugins.Endpoints/Internal/AssemblyExtensions.cs` (`GetLoadableTypes` — public + internal types)
  - `src/Mauren.Extensions.Plugins/PluginContainerFactory.cs` (line 33)
  - `src/Mauren.Extensions.Plugins/PluginTypeDiscoverer.cs` (line 18)
  - `src/Mauren.Extensions.Plugins.Endpoints/Internal/TypeEndpointRegistrationMapper.cs` (line 38)
- **Problem / Current Behavior:**
  - `StartupServiceRegistrationStrategy` only discovers **`public`** `Startup` classes (via `GetLoadableExportedTypes()`), whereas `StartupEndpointRegistrationStrategy` discovers **`internal` AND `public`** `Startup` classes (via `GetLoadableTypes()`, and `PluginEndpointsTests.StaticMapEndpointsMethod_IsSupportedByDefaultConvention` even uses `internal sealed class StaticStartup`).
  - A plugin author who writes `internal sealed class Startup` with both `ConfigureServices` and `MapEndpoints` will see `MapEndpoints` run while `ConfigureServices` is **silently skipped**!
- **Architectural Design Direction & Learning Topics:**
  - Decide on one intentional, documented policy across the entire framework:
    - **Recommended:** Keep `TContract` implementations and routable `@page` components `public` (external API of the plugin), and decide whether `Startup` classes should be `public`-only OR allow `internal` consistently in **both** `ConfigureServices` and `MapEndpoints`.
  - Update XML docs and package READMEs to state visibility requirements clearly.
- **Acceptance Criteria:**
  - `ConfigureServices` and `MapEndpoints` follow identical visibility rules for `Startup` classes, backed by tests for both.
- **Decisions Recorded:**
  - Option A: `Startup` classes allow `public` + `internal` in both `ConfigureServices` (`PluginContainerFactory` via `GetLoadableTypes()`) and `MapEndpoints` (`TypeEndpointRegistrationMapper`); `TContract` implementations and routable `@page` components remain `public`-only.

---

### [x] `ARCH-04` (`P2`) — Package Boundary Evaluation (`Endpoints` vs `AspNetCore` / `RazorComponents`)
- **Files & Symbols:**
  - `src/Mauren.Extensions.Plugins.Endpoints/Mauren.Extensions.Plugins.Endpoints.csproj`
- **Problem / Current Behavior:**
  - `Mauren.Extensions.Plugins.Endpoints` now hosts Minimal API endpoints, Blazor Razor Components, interactive circuit DI scoping, and soon Static Web Assets / Scoped CSS (`FEAT-01`) and potentially Authorization (`FEAT-02`).
  - The package name `.Endpoints` no longer accurately conveys Blazor components + static assets + auth, yet splitting into multiple packages has trade-offs since `Microsoft.AspNetCore.App` is a single shared `FrameworkReference` (so keeping them together adds zero extra NuGet dependencies!).
- **Architectural Design Direction & Learning Topics:**
  - Weigh the two canonical .NET library designs before v1.0:
    1. **Single ASP.NET Core integration package** (e.g., rename to `Mauren.Extensions.Plugins.AspNetCore`, or keep `Endpoints` for HTTP+Blazor): simpler versioning, shared `PluginEndpointDataSource` & `CompositeServiceProvider` without exposing extra `public` plumbing or `InternalsVisibleTo`.
    2. **Split packages** (`Mauren.Extensions.Plugins.AspNetCore` + `Mauren.Extensions.Plugins.AspNetCore.Components` / `Blazor`): cleaner conceptual separation, but requires making `CompositeServiceProvider` / `PluginEndpointDataSource` / `PluginRequestServicesContext` shared or public abstractions.
  - Record the final decision in this section before shipping `0.4.0` / `1.0.0`.
- **Acceptance Criteria:**
  - Explicit Architecture Decision Record (ADR) settled before Step 3 (`FEAT-01`) locks in public package names and namespaces.
- **Decisions Recorded:**
  - **Option B — Single package renamed to `Mauren.Extensions.Plugins.AspNetCore`:** Matches first-party/ecosystem `*.AspNetCore` conventions, keeps zero extra NuGet dependencies (`Microsoft.AspNetCore.App`), and avoids exposing internal plumbing across split packages. Rename completed across solution, namespaces, tests, samples, and docs.

---

### [x] `ARCH-05` (`P2`) — Enrich Core Abstractions (`IPluginContext`, `IPluginLoader`, `IHostedLifecycleService`)
- **Files & Symbols:**
  - `src/Mauren.Extensions.Plugins.Abstractions/IPluginContext.cs`
  - `src/Mauren.Extensions.Plugins.Abstractions/IPluginLoader.cs`
  - `src/Mauren.Extensions.Plugins.Hosting/HostedServiceManager.cs`
- **Problem / Current Behavior:**
  1. **`IPluginContext<TContract>` Lacks Source Location / Entry Assembly Metadata:** Currently exposes only `Id`, `Types`, `Context`, `Provider`. Notice that `FEAT-01` (Dynamic Static Assets) needs to know the plugin's **entry assembly** and **source directory / `IFileInfo`** (especially under `InMemoryPluginLoadContextFactory` where `Assembly.Location` is `""`, and under `ShadowCopyPluginLoadContextFactory` where `Assembly.Location` points to the shadow copy rather than the original directory!). Relying on `Path.GetDirectoryName(plugin.Id)` is brittle and breaks for virtual `IFileProvider`s.
  2. **Missing Convenience Methods on `IPluginLoader`:** Callers have no O(1) `TryGetPlugin(String id, out IPluginContext<TContract>? plugin)` (must linearly scan `Plugins` allocating an array) and no `UnloadAllAsync(CancellationToken)`.
  3. **Missing `IHostedLifecycleService` Support:** `HostedServiceManager` only calls `IHostedService.StartAsync` / `StopAsync` and ignores .NET 8+'s `IHostedLifecycleService` (`StartingAsync`, `StartedAsync`, `StoppingAsync`, `StoppedAsync`).
- **Architectural Design Direction & Learning Topics:**
  - Consider adding to `IPluginContext<TContract>`:
    - `Assembly EntryAssembly { get; }` (or `IFileInfo SourceFile { get; }`, `DateTimeOffset LoadedAt { get; }`). Note: `IPluginLoadContextFactory.Load(IFileInfo)` currently returns `AssemblyLoadContext`; either return a small `PluginLoadResult(AssemblyLoadContext Context, Assembly EntryAssembly, String? BaseDirectory)` or resolve from `Context.Assemblies.FirstOrDefault()`.
  - Evaluate `TryGetPlugin` / `UnloadAllAsync` on `IPluginLoader<TContract>` / `IPluginLoader` (remember default interface methods vs clean pre-1.0 contract additions).
  - Support `IHostedLifecycleService` stages in `HostedServiceManager` matching `Microsoft.Extensions.Hosting.Internal.Host` semantics.
- **Acceptance Criteria:**
  - `FEAT-01` (Dynamic Static Assets) can cleanly obtain a plugin's entry assembly and asset root without hacking `plugin.Id` or breaking under `InMemory`/`ShadowCopy`.
- **Progress Note:**
  - Completed: added `PluginLoadResult(AssemblyLoadContext Context, Assembly EntryAssembly)` returned by `IPluginLoadContextFactory.Load(IFileInfo)` so `EntryAssembly` is deterministic across all strategies, added `EntryAssembly`, `SourceFile`, and `LoadedAt` to `IPluginContext<TContract>`, added `TryGetPlugin` (in `PERF-02`) and `UnloadAllAsync` to `IPluginLoader`, and added full `IHostedLifecycleService` stage support (`StartingAsync` / `StartedAsync` / `StoppingAsync` / `StoppedAsync`) in `HostedServiceManager`.

---

### [x] `ARCH-06` (`P2`) — Public XML Docs Referencing `internal` Types
- **Files & Symbols:**
  - `src/Mauren.Extensions.Plugins.Endpoints/PluginEndpointOptions.cs` (lines 6, 12 — references `PluginEndpointDataSource{TContract}`, `StartupEndpointRegistrationStrategy`)
  - `src/Mauren.Extensions.Plugins.Endpoints/PluginEndpointServiceCollectionExtensions.cs` (line 18 — references `PluginEndpointDataSource{TContract}`)
  - `src/Mauren.Extensions.Plugins.Endpoints/PluginEndpointRouteBuilderExtensions.cs` (line 15 — references `PluginEndpointDataSource{TContract}`)
  - `src/Mauren.Extensions.Plugins/PluginLoaderOptions.cs` (line 46 — `internal` property doc referencing `PluginLoader{TContract}`, fine; audit all public XML docs solution-wide)
- **Problem / Current Behavior:**
  - Public API `<summary>` comments contain `<see cref="..."/>` links to `internal` classes. Downstream NuGet consumers see broken links or confusing references to inaccessible internal implementation details in IntelliSense and generated docs.
- **Acceptance Criteria:**
  - Public XML documentation references only `public` types/members or describes internal behavior in plain prose.

---

## 4. Performance & Allocation Optimizations

### [x] `PERF-01` (`P1`) — Replace Per-Activation Reflection in `PluginComponentPropertyActivator`
- **Files & Symbols:**
  - `src/Mauren.Extensions.Plugins.Endpoints/Internal/PluginComponentPropertyActivator.cs` (`CreateDefaultActivator`, lines 234–287)
- **Problem / Current Behavior:**
  - In standard Blazor apps, `AddRazorComponents()` does not register an `IComponentPropertyActivator` in DI, so `_inner` is `null` and `PluginComponentPropertyActivator` executes `CreateDefaultActivator`.
  - Line 284 invokes `injectable.Property.SetValue(component, value)` via **reflection on every single Razor component instantiation**, allocating parameter arrays and boxing value types on every render/navigation!
- **Architectural Design Direction & Learning Topics:**
  - Build a **compiled `Expression<Action<IServiceProvider, IComponent>>`** (or `Delegate.CreateDelegate` per setter) once per component `Type` and cache it inside the existing `ConditionalWeakTable<Type, Action<IServiceProvider, IComponent>> _activators`!
  - **Crucial GC-Collectibility Detail:** Verify that the compiled lambda / `Expression.Compile()` does **not** root the plugin `Type` outside the `ConditionalWeakTable` value! (In .NET, `DynamicMethod` / `Expression.Compile()` delegates held as values of a `ConditionalWeakTable<Type, ...>` are collectible as long as nothing static roots the delegate—and **do** write a `WeakReference` GC test in `TEST-03` to prove the compiled activator doesn't block ALC unloading!)
- **Acceptance Criteria:**
  - Zero `PropertyInfo.SetValue` calls on the hot component-activation path.
  - Verified collectible via a `WeakReference` ALC unload test.

---

### [x] `PERF-02` (`P2`) — Eliminate O(N²) Catch-Up Snapshots & Repeated `Assemblies` Enumeration
- **Files & Symbols:**
  - `src/Mauren.Extensions.Plugins.Hosting/HostedServiceManager.cs` (lines 88–96, 154–164)
  - `src/Mauren.Extensions.Plugins.Endpoints/PluginEndpointDataSource.cs` (lines 128–134, 188–194)
  - `src/Mauren.Extensions.Plugins.Endpoints/Internal/PluginComponentSource.cs` (lines 45–51)
- **Problem / Current Behavior:**
  1. All three subscribers run `foreach (var ctx in _pluginLoader.Plugins) { if (!_pluginLoader.Plugins.Contains(ctx)) continue; ... }`. Because `PluginLoader.Plugins` returns `_registry.Values.ToArray()`, calling `.Plugins.Contains(...)` inside the loop allocates a brand-new array on **every iteration** (O(N²) allocations and O(N²) linear scan!).
  2. In `HostedServiceManager.RunAsync` (lines 155–163), `pluginContext.Context.Assemblies` is enumerated inside `.Where(...)` for every `IHostedService` instance instead of building a `HashSet<Assembly>` once before filtering.
- **Architectural Design Direction & Learning Topics:**
  - Pair with `ARCH-05` (`TryGetPlugin(ctx.Id, out var current) && ReferenceEquals(current, ctx)`) for O(1) allocation-free liveness checks!
  - Hoist `HashSet<Assembly> contextAssemblies = [.. pluginContext.Context.Assemblies];` above the `.Where(...)` in `HostedServiceManager.RunAsync`.
  - Also pass `IReadOnlyList<IHostedService>` (not `IEnumerable<IHostedService>`) to `StopHostedServicesAsync` to avoid `.Any()`/`.Count()` multiple enumeration.
- **Acceptance Criteria:**
  - Catch-up loops perform O(N) total work with O(1) allocations per plugin.

---

### [x] `PERF-03` (`P2`) — Batch `PluginEndpointDataSource.RemapLoadedPlugins()` Updates
- **Files & Symbols:**
  - `src/Mauren.Extensions.Plugins.Endpoints/PluginEndpointDataSource.cs` (`RemapLoadedPlugins`, lines 180–195)
- **Problem / Current Behavior:**
  - When a host loads N plugins before calling `app.MapPluginRazorComponents<T, App>().AddInteractiveServerRenderMode()`, `RemapLoadedPlugins()` calls `Register(pluginContext)` N times in a loop—acquiring `_lock`, rebuilding the entire flattened endpoint list, and firing ASP.NET Core's `IChangeToken` (triggering a full DFA route-table rebuild!) **N separate times**.
- **Architectural Design Direction & Learning Topics:**
  - Build mapped endpoints for all currently loaded plugins outside `_lock`, then apply all updates under `_lock` and invoke `RebuildAndSwapTokenLocked()` **once**, firing a single `IChangeToken` notification.
- **Acceptance Criteria:**
  - Chaining `.AddInteractiveServerRenderMode()` with 5 preloaded plugins triggers exactly **1** change-token notification instead of 5.

---

### [x] `PERF-04` (`P2`) — Source-Generated High-Performance Logging (`[LoggerMessage]`)
- **Files & Symbols:**
  - `src/Mauren.Extensions.Plugins/PluginLoader.cs`
  - `src/Mauren.Extensions.Plugins.Hosting/HostedServiceManager.cs`
  - `src/Mauren.Extensions.Plugins.Endpoints/PluginEndpointDataSource.cs`
  - `src/Mauren.Extensions.Plugins.Endpoints/Internal/PluginComponentRegistry.cs`
  - `src/Mauren.Extensions.Plugins.Endpoints/Internal/PluginComponentScopeCache.cs`
- **Problem / Current Behavior:**
  - All logging uses `_logger.Log(LogLevel.X, "template", args...)`, which parses templates at runtime, allocates `Object[]` params arrays, boxes value types (`Int32 count`), and uses inconsistent structured property names (`{id}` vs `{pluginId}`, `{path}`, `{fileName}`, `{serviceType}`).
- **Architectural Design Direction & Learning Topics:**
  - Introduce internal `static partial class Log` classes per package using `[LoggerMessage(EventId = ..., Level = ..., Message = "...")]`.
  - Establish a clean EventId range per package (e.g., `1000–1999` Core, `2000–2999` Hosting, `3000–3999` Endpoints/Razor) and consistent property names (`{PluginId}`, `{Count}`, `{ServiceType}`).
- **Acceptance Criteria:**
  - Zero `_logger.Log(...)` calls remain in `src/`; all log events have typed EventIds and zero-boxing source-generated methods.

---

## 5. Planned Feature Initiatives

### [x] `FEAT-01` (`P1`) — Step 3: Dynamic Static Web Assets & Scoped CSS
- **Target Package:** `Mauren.Extensions.Plugins.Endpoints` (depends on `ARCH-02` & `ARCH-05`)
- **Goal:**
  Support static web assets shipped by dynamically loaded Razor Class Library (RCL) plugins:
  - General assets under `wwwroot/` served at `/_content/{AssemblyName}/...`
  - Blazor CSS isolation bundles (`{AssemblyName}.styles.css` and/or `{AssemblyName}.bundle.scp.css`)
  - Clean reload (updated content + cache-busting query/fingerprint) and clean unload (immediate 404, zero file locks, zero GC roots)
- **Architectural Design Breakdown & Key Questions to Explore Together:**
  1. **Asset Discovery & Storage Sources (Disk vs Embedded vs Shadow Copy):**
     - How RCL plugins package assets at build/publish time:
       - Physical disk: `wwwroot/` or `_content/{AssemblyName}/` alongside the plugin DLL (must respect `ShadowCopy` / `InMemory` disk-unlocking so static file serving doesn't re-lock plugin folders on Windows—e.g., reading from shadow copy or caching/streaming without holding open directory watchers on source dirs!).
       - Embedded resources: `ManifestEmbeddedFileProvider` (`<GenerateEmbeddedFilesManifest>true</GenerateEmbeddedFilesManifest>`) or standard embedded resource streams inside the plugin assembly.
       - Priority order & extensibility: design an `IPluginStaticAssetProvider` (or `IPluginStaticAssetResolver`) strategy so hosts can support disk, embedded, or custom asset sources cleanly.
  2. **Scoped CSS Bundle Discovery:**
     - Understand how .NET's Razor SDK generates `{AssemblyName}.bundle.scp.css` (in RCL output) vs `{AssemblyName}.styles.css` (in app publish output).
     - How to discover and expose scoped CSS URLs dynamically (e.g., `/_content/{AssemblyName}/{AssemblyName}.bundle.scp.css?v={versionHash}`).
  3. **Dynamic HTTP Serving & Routing Integration:**
     - Compare **Endpoint-based serving** (via `EndpointDataSource` mapped with `app.MapPluginStaticAssets<TContract>()`, inheriting `MapGroup`, `RequireAuthorization`, `IChangeToken` invalidation, and returning 404 automatically on unload!) vs **Dynamic `IFileProvider` middleware** (`UseStaticFiles` with a composite dynamic `IFileProvider`).
     - *Hint to explore:* Endpoint-based serving integrates natively with ASP.NET Core 9/10/11's `MapStaticAssets` philosophy, supports ETag / `Content-Type` (`FileExtensionContentTypeProvider`) / compression / `Cache-Control`, and avoids global middleware ordering pitfalls!
  4. **Reactive Stylesheet Service for Host Layouts (`App.razor`):**
     - Mirror `IPluginComponentAssemblies`: expose `IPluginStaticAssets` (or `IPluginStylesheets`) with `IReadOnlyCollection<PluginStylesheet> Stylesheets` (including cache-busted `Href` / `AssemblyName` / `PluginId`) and `event Action? Changed`, so `App.razor` / `<HeadContent>` can render `<link rel="stylesheet" href="@sheet.Href" />` dynamically on load/reload/unload.
  5. **Security & Path Traversal Hardening:**
     - Enforce strict path normalization (reject `..`, rooted paths, backslashes, and symlink escapes) and MIME type whitelisting / `FileExtensionContentTypeProvider`.
- **Acceptance Criteria:**
  - Loading a plugin with static assets serves `/_content/{AssemblyName}/...` with accurate `Content-Type` and `ETag`.
  - Reloading a plugin serves updated content and produces a new cache-busting version token/URL.
  - Unloading a plugin immediately returns `404 Not Found`, removes its stylesheet entries from the reactive service, and does not keep the plugin `AssemblyLoadContext` rooted or lock files on Windows.
  - Unit + `TestServer` integration tests and `README.md` documentation updated.

---

### [ ] `FEAT-02` (`P2`) — Step 4 (Deferred to `v0.4.0`): Plugin-Defined Authorization Policies & Handlers
- **Status:** Deferred to **[`docs/roadmaps/v0.4.0.md`](docs/roadmaps/v0.4.0.md)**.
- **Target Package:** `Mauren.Extensions.Plugins.Endpoints`
- **Goal:**
  Host-level authorization (`RequireAuthorization(...)` and `[Authorize]`) already works. Evaluate and—if needed—design runtime aggregation of plugin-contributed authorization policies and handlers.
- **Architectural Design Direction & Learning Topics:**
  - Study how `IAuthorizationPolicyProvider` and `IAuthorizationHandler` work in ASP.NET Core:
    - Decorating the host's `IAuthorizationPolicyProvider` to query a dynamic registry of plugin-defined policies (with collision policy: host wins vs error vs namespaced `"{Plugin}:{Policy}"`).
    - Routing `IAuthorizationHandler` execution through a dynamic host handler that resolves plugin handlers per-request from active plugin scopes **without** registering plugin handler instances as host singletons (which would permanently root the plugin ALC!).
  - Evaluate whether demand warrants the complexity vs requiring shared host policies.
- **Acceptance Criteria:**
  - Clear go/no-go decision recorded; if implemented, full unload GC collectibility proof + tests + README.

---

### [x] `FEAT-03` (`P3`) — Optional Debounced Hot-Reload File Watcher
- **Target Package:** `Mauren.Extensions.Plugins` / `Mauren.Extensions.Plugins.Hosting`
- **Goal:**
  Provide an opt-in background watcher (e.g., `AddPluginHotReload<TContract>(...)`) built on `IFileProvider.Watch` / `FileSystemWatcher` that automatically loads new plugins, reloads updated ones, and unloads deleted ones.
- **Architectural Design Direction & Learning Topics:**
  - Debouncing bursts of file-change events during `dotnet publish` / multi-file copies (e.g., configurable `DebounceDelay`, waiting until `.dll` + `.deps.json` are readable).
  - Requiring or warning if direct-disk loading is used on Windows (recommend pairing with `UseInMemoryPluginLoading()` or `UseShadowCopyPluginLoading()`).
  - Ensuring clean shutdown and error isolation when a partially copied file fails to load.

---

### [x] `FEAT-04` (`P3`) — Built-In Diagnostics (`System.Diagnostics.Metrics` & `ActivitySource`)
- **Target Package:** All packages
- **Goal:**
  Expose zero-dependency .NET diagnostics (`Meter` + `ActivitySource`) so production hosts can observe plugin health in OpenTelemetry / Prometheus / Aspire Dashboard.
- **Suggested Signals:**
  - `Meter("Mauren.Extensions.Plugins")`: `plugins.loaded` (UpDownCounter), `plugins.load.duration` (Histogram), `plugins.load.failures` (Counter), `plugins.endpoints.active` (ObservableGauge), `plugins.component_scopes.active` (UpDownCounter).
  - `ActivitySource("Mauren.Extensions.Plugins")`: spans for `plugin.scan`, `plugin.load`, `plugin.unload`.

---

## 6. Testing & Verification Gaps

### [x] `TEST-01` (`P1`) — True End-to-End ASP.NET Core Routing Integration Tests (`TestServer`)
- **Files & Symbols:**
  - `test/Mauren.Extensions.Plugins.Tests/PluginEndpointsTests.cs`
  - `test/Mauren.Extensions.Plugins.Tests/PluginRazorComponentsTests.cs`
- **Problem / Current Behavior:**
  - Current endpoint and Razor tests manually construct `DefaultHttpContext` and directly call `endpoint.RequestDelegate!(httpContext)`. They **never** run through ASP.NET Core's real `EndpointRoutingMiddleware`, `Matcher`, `AuthorizationMiddleware`, `AntiforgeryMiddleware`, or `IChangeToken`-driven route-table rebuild!
  - Bugs in route priority, ambiguous routes, 404 after unload, `MapGroup` prefix matching, or `IChangeToken` subscription would go completely undetected!
- **Architectural Design Direction & Learning Topics:**
  - Add `Microsoft.AspNetCore.TestHost` (in-memory `TestServer`) to `Mauren.Extensions.Plugins.Tests.csproj` and call `builder.WebHost.UseTestServer()` + `HttpClient client = app.GetTestClient()`.
  - Verify real HTTP requests (`GET /plugin/hello` -> `200`, `UnloadAsync` -> `404`, `MapGroup("/api")` -> `200`, `RequireAuthorization()` -> `401/403`, SSR Razor component -> `200` with expected HTML).
- **Acceptance Criteria:**
  - End-to-end `HttpClient` tests exercise full ASP.NET Core middleware + dynamic routing lifecycle for both Minimal APIs and Razor Components.

---

### [x] `TEST-02` (`P1`) — Regression Tests for Discovered Bugs & Edge Cases
- **Files & Symbols:**
  - `test/Mauren.Extensions.Plugins.Tests/`
- **Missing Test Scenarios to Add (ideally TDD-style before/while fixing each `BUG-*`):**
  - `BUG-01`: Forwarding a host service that has keyed registrations; forwarding multiple host singletons for the same service type.
  - `BUG-02`: Plugin assembly containing an open generic `GenericPlugin<T> : ITestPlugin`; `public static class Startup` for both `ConfigureServices` and `MapEndpoints`.
  - `BUG-03`: Hosted service failing in `StartAsync` must not receive `StopAsync`; cancellation token honored during `StartAsync`/`StopAsync`.
  - `BUG-04`: `CancellationToken` canceled mid-`ScanAsync` propagates `OperationCanceledException`; two virtual `IFileProvider` plugins with same filename in different subdirectories do not collide.
  - `BUG-05`: Resolving `IServiceScopeFactory` inside a plugin endpoint/component creates a scope that resolves plugin services.
  - `BUG-06`: Host/plugin dependency version isolation and lazy-loaded contract type identity.
  - `BUG-07` (parity test): Compare `PluginComponentPropertyActivator`'s fallback `_inner is null` path against Blazor's built-in `DefaultComponentPropertyActivator` (via a host component render / `TestServer`) across normal, `virtual`/`override`, `new`, `private set`, keyed, and missing-service `[Inject]` properties to catch future .NET TFM behavior drift.
  - `BUG-08`: `ShadowCopyPluginLoadContextFactory` with `CopySubdirectories = false`, failed load directory cleanup, and `Load()` after `Dispose()` throwing `ObjectDisposedException`.
  - `CONC-02`: Calling `MapPluginEndpoints<TContract>()` without `AddPluginEndpoints<TContract>()`, and calling it twice under different `MapGroup`s.

---

### [x] `TEST-03` (`P2`) — Collectible-ALC GC Unload Tests Across All Integrations
- **Files & Symbols:**
  - `test/Mauren.Extensions.Plugins.Tests/PluginLoadContextStrategyTests.cs` (currently only tests `InMemoryPluginLoadContextFactory` in isolation)
- **Problem / Current Behavior:**
  - Only a bare `InMemoryPluginLoadContextFactory` plugin has a `WeakReference` GC collectibility test. We do not have automated regression guards verifying that `HostedServiceManager`, `PluginEndpointDataSource`, `PluginComponentRegistry`, `PluginComponentScopeCache`, `PluginComponentPropertyActivator` (especially after `PERF-01` compiled delegates!), and `ShadowCopyPluginLoadContextFactory` release all strong references on unload!
- **Acceptance Criteria:**
  - Automated `WeakReference` GC collectibility tests exist for: Core (`InMemory` + `ShadowCopy`), `HostedServiceManager`, `PluginEndpointDataSource` (Minimal API), and `PluginComponentRegistry` + `PluginComponentPropertyActivator` (Razor component).

---

### [x] `TEST-04` (`P2`) — Test Suite Structure & Harness Cleanup
- **Files & Symbols:**
  - `test/Mauren.Extensions.Plugins.Tests/PluginRazorComponentsTests.cs` (1,125 lines)
  - `test/Mauren.Extensions.Plugins.Tests/PluginEndpointsTests.cs` (693 lines)
  - `test/Mauren.Extensions.Plugins.Tests/Infrastructure/`
- **Problem / Current Behavior:**
  - `PluginRazorComponentsTests.cs` has grown to 1,125 lines mixing routing, conventions, `IPluginComponentAssemblies`, circuit scoping, widget rendering, and cross-plugin rendering.
  - Boilerplate helpers (`CreateWebApp`, `InvokeEndpointAsync`, `RenderEndpointAsync`, `SimplePluginSource`) are duplicated across files.
- **Architectural Design Direction:**
  - Split `PluginRazorComponentsTests.cs` into focused test classes (`PluginRazorEndpointsTests`, `PluginComponentAssembliesTests`, `PluginComponentScopingTests`).
  - Extract shared test fixture builders into `test/.../Infrastructure/`.

---

### [x] `TEST-05` (`P2`) — Investigate `MapRazorComponents` ALC Retention After Render
- **Context:** In `v0.3.0`, `PluginComponentScopingTests.PropertyActivator_CompiledActivator_DoesNotPreventCollectiblePluginAlcUnload` passes, while `PluginCollectibilityTests.RazorComponentPlugin_AfterRenderAndUnload_IsGarbageCollected` shows ASP.NET Core's `MapRazorComponents` retaining a reference after rendering a plugin `@page`.
- **Root Cause (Proven Empirically):**
  - `RazorComponentPlugin_WithoutRender_AfterUnload_IsGarbageCollected` **passes** — proving `RazorComponentEndpointMapper`, `PluginComponentRegistry`, `PluginEndpointDataSource`, and `PluginComponentSource` do not retain the ALC.
  - `PropertyActivator_CompiledActivator_DoesNotPreventCollectiblePluginAlcUnload` **passes** — proving our compiled `Expression` activator does not retain the ALC.
  - `RazorComponentPlugin_AfterRenderAndUnload_IsGarbageCollected` stays alive **even after full `WebApplication.DisposeAsync()`**, proving the root is a **process-static cache inside ASP.NET Core / Blazor** (`Microsoft.AspNetCore.Components`), outside our library.
- **Resolution:** Added best-effort targeted eviction in `BlazorStaticCacheEvictor` (invoked from `PluginComponentRegistry.UnregisterPluginAsync`) clearing all 7 private static `ConcurrentDictionary` caches for the unloaded plugin's assemblies (`Type` and `ValueTuple<Type, String>` keys). Re-enabled `RazorComponentPlugin_AfterRenderAndUnload_IsGarbageCollected` — all 5/5 collectibility tests now pass in Release CI mode.

---

## 7. Code Style, Tooling & CI/CD Polish

### [x] `DEVX-01` (`P2`) — `.editorconfig` & Library Hygiene Pass
- **Files & Symbols:**
  - `src/Mauren.Extensions.Plugins.Hosting/HostedServiceManager.cs` (line 332 uses `using var`; line 345 missing `.ConfigureAwait(false)`)
  - `src/Mauren.Extensions.Plugins/PluginLoader.cs` (lines 440, 489 missing `.ConfigureAwait(false)`)
  - Multiple files in `src/` with implicitly typed lambda parameters (`fileInfo =>`, `assembly =>`, `type =>`, `serviceProvider =>`) conflicting with `.editorconfig` (`IDE0350`), inconsistent `using` directive ordering, and missing trailing EOF newlines.
- **Acceptance Criteria:**
  - Entire `src/` tree conforms cleanly to `.editorconfig`; all library `await`s use `.ConfigureAwait(false)`.

---

### [x] `DEVX-02` (`P2`) — Roslyn Analyzers, Warning Enforcement & CI Quality Gates
- **Files & Symbols:**
  - `Directory.Build.props`
  - `.github/workflows/ci.yml`
  - `.gitlab-ci.yml`
- **Problem / Current Behavior:**
  - `Directory.Build.props` does not enable `<AnalysisLevel>latest-recommended</AnalysisLevel>`, `<EnforceCodeStyleInBuild>true</EnforceCodeStyleInBuild>`, or `<TreatWarningsAsErrors Condition="'$(ContinuousIntegrationBuild)' == 'true'">true</TreatWarningsAsErrors>`.
  - Neither GitHub Actions nor GitLab CI runs `dotnet format --verify-no-changes` or publishes code coverage metrics (e.g., `Microsoft.Testing.Extensions.CodeCoverage` with `Microsoft.Testing.Platform`).
- **Architectural Design Direction & Learning Topics:**
  - Enable analyzers incrementally so CA/IDE diagnostics (such as `CA2007` `ConfigureAwait`, `CA2000` disposal, `CA1848` `LoggerMessage`, `IDE0350`) guard every PR automatically!
- **Acceptance Criteria:**
  - Analyzers enabled in `Directory.Build.props` with zero warnings in Release build; CI verifies formatting and collects coverage.

---

### [x] `DEVX-03` (`P3`) — NuGet License Metadata & Multi-Targeting Strategy
- **Files & Symbols:**
  - `Directory.Build.props`
  - Repository root (no `LICENSE` file currently present)
- **Problem / Current Behavior:**
  - `Directory.Build.props` omits `<PackageLicenseExpression>` (and there is no `LICENSE` file in the repository), which triggers NuGet packaging warnings / missing license badges.
  - All packages target `net11.0` exclusively (relying on .NET 11's inbox `Microsoft.Extensions.*.Abstractions` pruning).
- **Architectural Design Direction:**
  - Add a `LICENSE` file (e.g., MIT) and `<PackageLicenseExpression>MIT</PackageLicenseExpression>` in `Directory.Build.props`.
  - Decide explicitly whether to remain `net11.0`-only or multi-target LTS (`net10.0;net11.0`)—note that multi-targeting `net10.0` would require conditional `<PackageReference>` entries for `Microsoft.Extensions.*.Abstractions` on `net10.0`.
- **Decisions Recorded:**
  - Added MIT `LICENSE` + `<PackageLicenseExpression>MIT</PackageLicenseExpression>`.
  - Multi-targeted `Abstractions`, `Plugins`, and `Hosting` for `net10.0;net11.0` with conditional `10.0.*` `Microsoft.Extensions.*` package references.
  - Kept `AspNetCore` on `net11.0` only because `IComponentPropertyActivator` is a .NET 11 API not present in `net10.0`.

---

## 8. Completed Milestones (Archive)

<details>
<summary><strong>v0.2.0 – v0.3.0 Completed Work (click to expand)</strong></summary>

- [x] **Step 1 — Endpoint Conventions (`PluginEndpointConventionBuilder`)**
  - `MapPluginEndpoints<TContract>()` returns `PluginEndpointConventionBuilder : IEndpointConventionBuilder` with rollback-safe convention application in `PluginEndpointDataSource`, `MapGroup` support, XML docs, README, and unit tests.
- [x] **Step 2 — Blazor Routing & Interactive / Child Component DI Scoping**
  - Added `IPluginComponentAssemblies` (`PluginComponentRegistry` + `PluginComponentSource<TContract>`) for `<Router AdditionalAssemblies>`.
  - Added `PluginComponentScopeCache` and assembly-aware `PluginComponentPropertyActivator` supporting SSR, Interactive Server circuits, non-routable widgets, and cross-plugin child components.
- [x] **Razor Add/Map Paradigm Split (`1d9c701`)**
  - Split `AddPluginRazorComponents<TContract>()` + `MapPluginRazorComponents<TContract, TRootComponent>()` (`PluginRazorComponentsEndpointConventionBuilder` + `.AddInteractiveServerRenderMode()`) independently of Minimal API `AddPluginEndpoints` / `MapPluginEndpoints`.
- [x] **Clean Unload (Phase 1) — Library-Side GC Roots & Lifecycle Leaks**
  - Per-plugin linked stopping token in `HostedServiceManager`.
  - Proactive circuit scope eviction in `PluginComponentRegistry` & `PluginComponentScopeCache` on `OnUnloadingAsync`.
  - `IAsyncDisposable` / `IDisposable` host shutdown teardown on `PluginLoader<TContract>` and clearing `previous` context reference before `OnLoadedAsync` on reload.
- [x] **Clean Unload (Phase 2) — Pluggable Assembly Loading & Disk Unlocking Strategies**
  - Extracted `PluginLoadContextBase`, promoted `PluginLoadContextFactory` to `public`, added `InMemoryPluginLoadContextFactory` and `ShadowCopyPluginLoadContextFactory` + `ShadowCopyOptions`, with global and per-contract configuration and ownership disposal.

</details>
