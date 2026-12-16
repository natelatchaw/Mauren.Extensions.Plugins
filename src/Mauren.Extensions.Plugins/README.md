# Mauren.Extensions.Plugins

The core implementation of the [Mauren.Extensions.Plugins](../../README.md) plugin engine. It loads plugin assemblies into isolated, collectible `AssemblyLoadContext` instances, discovers concrete `TContract` implementations inside them, and builds a child `IServiceProvider` for each plugin.

## Installation

```bash
dotnet add package Mauren.Extensions.Plugins
```

## Usage

Register a loader for your plugin contract, then scan a directory of plugins or load individual assemblies:

```csharp
using Mauren.Extensions.Plugins;
using Microsoft.Extensions.FileProviders;

builder.Services.AddPluginLoader<IMyPlugin>(builder.Configuration);

var app = builder.Build();

var loader = app.Services.GetRequiredService<IPluginLoader<IMyPlugin>>();
using var subscription = loader.Subscribe(new MyLifecycleHandler()); // implements IPluginLifecycleHandler<IMyPlugin>

// Scans each subdirectory of "plugins"
var fileProvider = new PhysicalFileProvider(Path.Combine(AppContext.BaseDirectory, "plugins"));
await loader.ScanAsync(fileProvider);
```

### Scanning, loading, and unloading

- **Scan all plugin subdirectories:** `await loader.ScanAsync(fileProvider)` scans every direct subdirectory under the provider root.
- **Scan a single subdirectory:** `await loader.ScanAsync(fileProvider, "MyPlugin")` scans only the specified relative subpath (throws `InvalidOperationException` if it does not exist).
- **Load a single assembly:** `string id = await loader.LoadAsync(fileInfo)` loads one assembly file directly and returns its context ID (throws on failure).
- **Unload a plugin:** `await loader.UnloadAsync(id)` runs unloading handlers, disposes the plugin's service provider, and unloads its `AssemblyLoadContext`.

With the default direct-from-disk loader (`PluginLoadContextFactory`) and shadow-copy loader (`ShadowCopyPluginLoadContextFactory`), plugin files must come from an `IFileProvider` that exposes physical paths (such as `PhysicalFileProvider`), because dependency resolution uses `AssemblyDependencyResolver`. The in-memory loader (`InMemoryPluginLoadContextFactory`) also supports non-physical `IFileInfo` implementations via `CreateReadStream()` for self-contained single-assembly plugins.

### Multi-contract applications

Each call to `AddPluginLoader<TContract>` registers both `IPluginLoader<TContract>` and an entry for the non-generic `IPluginLoader` interface. Applications with multiple plugin contracts can resolve `IEnumerable<IPluginLoader>` to scan all registered loaders without knowing each contract type at the call site. Calling `AddPluginLoader<TContract>` more than once for the same `TContract` is a no-op.

## Assembly Loading Strategies

`Mauren.Extensions.Plugins` ships three concrete `IPluginLoadContextFactory` implementations so you can choose the right trade-off between startup overhead, debugging fidelity, and Windows file-locking behavior (or implement your own `IPluginLoadContextFactory`):

| Strategy | Factory | Locks original managed `.dll`/`.pdb`? | Locks original native `.dll`? | Preserves `Assembly.Location`? |
| --- | --- | --- | --- | --- |
| **Direct (default)** | `PluginLoadContextFactory` | Yes (until GC collects ALC) | Yes | Yes |
| **In-Memory** | `InMemoryPluginLoadContextFactory` | **No** | Yes (OS loader requires disk path) | No (`""`) |
| **Shadow Copy** | `ShadowCopyPluginLoadContextFactory` | **No** | **No** | Yes (shadow path) |

### Configuring globally (all contracts)

```csharp
// Option 1: Load managed DLLs and PDBs into memory via streams (never locks managed files)
builder.Services.UseInMemoryPluginLoading(loadSymbols: true);

// Option 2: Shadow-copy each plugin directory to an isolated temp directory (never locks managed or native files)
builder.Services.UseShadowCopyPluginLoading(shadow =>
{
    shadow.BaseDirectory = Path.Combine(Path.GetTempPath(), "MyApp", "ShadowPlugins");
    shadow.CopySubdirectories = true;
});

// Option 3: Plug in a custom IPluginLoadContextFactory methodology
builder.Services.UsePluginLoadContextFactory<MyCustomLoadContextFactory>();
```

Global `Use*` methods replace `IPluginLoadContextFactory` in `IServiceCollection` regardless of whether they are called before or after `AddPluginLoader<TContract>`.

### Configuring per contract

```csharp
builder.Services.AddPluginLoader<IReportPlugin>(builder.Configuration, options =>
{
    options.UseInMemoryLoading(loadSymbols: true);
});

builder.Services.AddPluginLoader<INativeMediaPlugin>(builder.Configuration, options =>
{
    options.UseShadowCopying(shadow =>
    {
        shadow.BaseDirectory = Path.Combine(appDataPath, "shadow-plugins");
    });
});
```

> **Note on unloading & framework caches:** Using `InMemoryPluginLoadContextFactory` or `ShadowCopyPluginLoadContextFactory` allows overwriting or deleting a plugin's original directory on Windows immediately—even if ASP.NET Core / Blazor framework reflection caches or delayed garbage collection keep a collectible `AssemblyLoadContext` alive briefly after `UnloadAsync`. Plugin authors should still dispose timers, detach static event handlers, and cancel background loops on unload so unloaded contexts can be garbage-collected promptly.

## Assembly Sharing Options

Plugin load contexts default to **`PluginAssemblySharingMode.Isolated`**: each plugin loads its own copy of shipped dependencies, while explicitly shared assemblies delegate to `AssemblyLoadContext.Default` (even if the host has not lazily loaded them yet).

Configure sharing globally via `ConfigurePluginAssemblySharing` on `IServiceCollection`, and/or override it per contract via `ConfigureAssemblySharing` on `PluginLoaderOptions` (works in any fluent order alongside `UseInMemoryLoading` / `UseShadowCopying`):

```csharp
using Mauren.Extensions.Plugins;

// Global default for all plugin contracts (Isolated by default):
builder.Services.ConfigurePluginAssemblySharing(sharing =>
{
    sharing.Mode = PluginAssemblySharingMode.Isolated;
    sharing.ShareCommonAbstractions()
           .ShareAssembly<IMyPlugin>();
});

// Per-contract override (clones global defaults so other contracts are unaffected):
builder.Services.AddPluginLoader<ILegacyPlugin>(builder.Configuration, options =>
{
    options.ConfigureAssemblySharing(sharing =>
           {
               sharing.Mode = PluginAssemblySharingMode.HostFirst;
           })
           .UseShadowCopying();
});
```

Global `UseInMemoryPluginLoading(...)` and `UseShadowCopyPluginLoading(...)` automatically pick up the DI-configured `PluginAssemblySharingOptions`. The same `PluginAssemblySharingOptions` can also be passed directly to `PluginLoadContextFactory`, `InMemoryPluginLoadContextFactory`, and `ShadowCopyPluginLoadContextFactory` when instantiating them outside DI.

> **Important (shared contract assemblies):** In `Isolated` mode, plugin projects should reference shared contract assemblies with `<Private>false</Private><ExcludeAssets>runtime</ExcludeAssets>` so the contract DLL is not copied into the plugin output folder. When the DLL is absent, `AssemblyLoadContext.Load` returns `null` and falls back to `AssemblyLoadContext.Default` automatically with no extra configuration. If a plugin *does* bundle a copy of the contract DLL, calling `.ShareAssembly<IMyPlugin>()` prevents loading a duplicate copy and avoids `"No concrete types assignable to 'TContract' were discovered"` failures.

## How it works

1. **Candidate selection (`ScanAsync`):** If a scanned directory contains `*.deps.json` files (standard `dotnet build` / `dotnet publish` output), `ScanAsync` probes only the matching `<name>.dll` entry-point assemblies so dependency DLLs are not loaded as plugin candidates. Otherwise, it probes all `*.dll` files in the directory. Candidate failures during `ScanAsync` are logged as warnings and skipped.
2. **Isolated assembly loading (`IPluginLoadContextFactory`):** Each candidate assembly is loaded into a dedicated, collectible `AssemblyLoadContext` backed by `AssemblyDependencyResolver` (with a sibling-DLL fallback when no `.deps.json` is present, and support for unmanaged/native DLLs). Assemblies already loaded in `AssemblyLoadContext.Default` are reused by simple name so shared contract types maintain type identity across the host/plugin boundary, while plugin-only dependencies stay isolated.
3. **Type discovery (`IPluginTypeDiscoverer<TContract>`):** Finds loadable exported, concrete (non-abstract) classes assignable to `TContract` (tolerating partial `ReflectionTypeLoadException` failures). Loading fails—and the load context is unloaded—if no matching types are found.
4. **Child container creation (`IPluginContainerFactory`):** Builds an isolated `IServiceProvider` for the plugin:
   - Host services are copied in first. Resolved host singletons are registered as existing instances so they are shared with the host and **not** disposed when the plugin unloads. Copying host services first lets plugin `TryAdd*` calls keep host defaults while `Add*` calls can override them.
   - The configured `IServiceRegistrationStrategy` inspects loadable exported types and applies plugin service registrations.
   - Each discovered `TContract` implementation is registered as transient by its concrete type (`services.AddTransient(type)`), so instances can be resolved via `plugin.Provider.GetRequiredService(type)`.
5. **Lifecycle notifications & teardown:** Subscribed `IPluginLifecycleHandler<TContract>` instances are awaited in subscription order (`OnLoadedAsync`) before `LoadAsync` returns. On unload (and when the host `IServiceProvider` is disposed), handlers are awaited in reverse subscription order (`OnUnloadingAsync`) while the plugin's services are still usable; then the plugin's `IServiceProvider` is disposed (`IAsyncDisposable` or `IDisposable`) and its `AssemblyLoadContext` is unloaded.

Loads and unloads on a loader are serialized. A plugin's `Id` is the normalized full physical path of its DLL (`Path.GetFullPath`), so loading the same file again reloads it (tearing down the old instance completely before announcing the replacement). Handler exceptions are logged and do not fail the load or unload operation. Do not call and await `LoadAsync` or `UnloadAsync` on the same loader from inside a lifecycle handler, as that will deadlock.

## Options

`AddPluginLoader<TContract>` takes the host `IConfiguration` and an optional `Action<PluginLoaderOptions>` (`Mauren.Extensions.Plugins`).

By default, each plugin container receives a standard set of host infrastructure services: `IConfiguration`, `ILoggerFactory`, `ILogger<T>`, `IHostEnvironment` (when running under a Generic Host), and options services (`IOptions<T>`, `IOptionsSnapshot<T>`, `IOptionsMonitor<T>`, etc.). You can forward additional host services (both closed types and open generic type definitions) or opt out of the defaults:

```csharp
builder.Services.AddPluginLoader<IMyPlugin>(builder.Configuration, options =>
{
    // Replace the default service registration strategy
    options.ServiceRegistrationStrategy = new MyStrategy();

    // Forward specific services from the host container (closed or open generic)
    options.ForwardHostService<IHttpClientFactory>();
    options.ForwardHostService<IMySharedService>();
    options.ForwardHostService(typeof(IRepository<>));

    // Override the assembly loading strategy for this contract
    options.UseShadowCopying();

    // Opt out of the built-in host infrastructure services if you want an empty container
    // options.IncludeDefaultHostServices = false;
});
```

| Option / Method | Default | Description |
| --- | --- | --- |
| `ServiceRegistrationStrategy` | Built-in `Startup` convention | Strategy used to discover and apply plugin service registrations. |
| `IncludeDefaultHostServices` | `true` | Propagates default host infrastructure services (`IConfiguration`, logging, `IHostEnvironment`, and options). |
| `ForwardHostService<TService>()` / `ForwardHostService(Type)` | — | Fluent helpers to forward closed or open generic host service types into each plugin container. Closed types with no matching host `ServiceDescriptor` fall back to resolving an instance directly from the host `IServiceProvider`. |
| `UseHostServiceDescriptors(...)` | — | Fluent helper to supply explicit `ServiceDescriptor` instances to propagate into plugin containers for advanced scenarios. |
| `ConfigureAssemblySharing(Action<PluginAssemblySharingOptions>)` | Global DI default (`Isolated`) | Composes per-contract assembly sharing settings on top of any global `ConfigurePluginAssemblySharing(...)` defaults (order-independent with `Use*`). |
| `UseInMemoryLoading(Boolean)` | — | Configures `InMemoryPluginLoadContextFactory` for this contract (loads managed DLLs and optional PDBs from streams). |
| `UseShadowCopying(Action<ShadowCopyOptions>?)` | — | Configures `ShadowCopyPluginLoadContextFactory` for this contract (copies plugin directories before loading). |
| `UseLoadContextFactory(IPluginLoadContextFactory)` | DI default | Configures a caller-owned custom `IPluginLoadContextFactory` for this contract. |

### Replacing core infrastructure services

`AddPluginCore()` registers the default `IPluginLoadContextFactory` and `IPluginContainerFactory` using `TryAddSingleton`, and `AddPluginLoader<TContract>` registers `IPluginTypeDiscoverer<TContract>` the same way. Register your own implementations in `IServiceCollection` **before** calling `AddPluginLoader<TContract>` (or use `UseInMemoryPluginLoading`, `UseShadowCopyPluginLoading`, or `UsePluginLoadContextFactory<TFactory>`) to replace any of them.

## Default plugin conventions

By default, a plugin registers its own services by exporting a public, concrete class that:

- has a name ending with `Startup` (case-insensitive),
- has a public constructor accepting `IConfiguration` (preferred if both exist) or a parameterless constructor, and
- has a public `void ConfigureServices(IServiceCollection services)` method (instance or static).

```csharp
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

public class Startup(IConfiguration configuration)
{
    public void ConfigureServices(IServiceCollection services)
    {
        services.Configure<MyPluginOptions>(configuration.GetSection("MyPlugin"));
        services.AddSingleton<IMyDependency, MyDependency>();
    }
}
```

## Related packages

- `Mauren.Extensions.Plugins.Abstractions`: the contracts this package implements.
- `Mauren.Extensions.Plugins.Hosting`: runs plugin `IHostedService`s.
- `Mauren.Extensions.Plugins.AspNetCore`: exposes plugin ASP.NET Core HTTP endpoints and routable Razor components.
