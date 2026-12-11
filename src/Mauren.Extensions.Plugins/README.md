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

Plugin files must come from an `IFileProvider` that exposes physical paths (such as `PhysicalFileProvider`), because dependency resolution uses `AssemblyDependencyResolver`.

### Multi-contract applications

Each call to `AddPluginLoader<TContract>` registers both `IPluginLoader<TContract>` and an entry for the non-generic `IPluginLoader` interface. Applications with multiple plugin contracts can resolve `IEnumerable<IPluginLoader>` to scan all registered loaders without knowing each contract type at the call site. Calling `AddPluginLoader<TContract>` more than once for the same `TContract` is a no-op.

## How it works

1. **Candidate selection (`ScanAsync`):** If a scanned directory contains `*.deps.json` files (standard `dotnet build` / `dotnet publish` output), `ScanAsync` probes only the matching `<name>.dll` entry-point assemblies so dependency DLLs are not loaded as plugin candidates. Otherwise, it probes all `*.dll` files in the directory. Candidate failures during `ScanAsync` are logged as warnings and skipped.
2. **Isolated assembly loading (`IPluginLoadContextFactory`):** Each candidate assembly is loaded into a dedicated, collectible `AssemblyLoadContext` backed by `AssemblyDependencyResolver` (supporting both managed assemblies and unmanaged/native DLLs). Assemblies already loaded in `AssemblyLoadContext.Default` are reused by simple name so shared contract types maintain type identity across the host/plugin boundary, while plugin-only dependencies stay isolated.
3. **Type discovery (`IPluginTypeDiscoverer<TContract>`):** Finds loadable exported, concrete (non-abstract) classes assignable to `TContract` (tolerating partial `ReflectionTypeLoadException` failures). Loading fails—and the load context is unloaded—if no matching types are found.
4. **Child container creation (`IPluginContainerFactory`):** Builds an isolated `IServiceProvider` for the plugin:
   - Host services are copied in first. Resolved host singletons are registered as existing instances so they are shared with the host and **not** disposed when the plugin unloads. Copying host services first lets plugin `TryAdd*` calls keep host defaults while `Add*` calls can override them.
   - The configured `IServiceRegistrationStrategy` inspects loadable exported types and applies plugin service registrations.
   - Each discovered `TContract` implementation is registered as transient by its concrete type (`services.AddTransient(type)`), so instances can be resolved via `plugin.Provider.GetRequiredService(type)`.
5. **Lifecycle notifications & teardown:** Subscribed `IPluginLifecycleHandler<TContract>` instances are awaited in subscription order (`OnLoadedAsync`) before `LoadAsync` returns. On unload, handlers are awaited in reverse subscription order (`OnUnloadingAsync`) while the plugin's services are still usable; then the plugin's `IServiceProvider` is disposed (`IAsyncDisposable` or `IDisposable`) and its `AssemblyLoadContext` is unloaded.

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

    // Opt out of the built-in host infrastructure services if you want an empty container
    // options.IncludeDefaultHostServices = false;
});
```

| Option / Method | Default | Description |
| --- | --- | --- |
| `ServiceRegistrationStrategy` | Built-in `Startup` convention | Strategy used to discover and apply plugin service registrations. |
| `IncludeDefaultHostServices` | `true` | Propagates default host infrastructure services (`IConfiguration`, logging, `IHostEnvironment`, and options). |
| `ForwardHostService<TService>()` / `ForwardHostService(Type)` | — | Fluent helpers to forward closed or open generic host service types into each plugin container. Closed types with no matching host `ServiceDescriptor` fall back to resolving an instance directly from the host `IServiceProvider`. |
| `HostServiceDescriptors` | `null` | Explicit `ServiceDescriptor` instances to propagate into plugin containers for advanced scenarios. |

### Replacing core infrastructure services

`AddPluginCore()` registers the default `IPluginLoadContextFactory` and `IPluginContainerFactory` using `TryAddSingleton`, and `AddPluginLoader<TContract>` registers `IPluginTypeDiscoverer<TContract>` the same way. Register your own implementations in `IServiceCollection` **before** calling `AddPluginLoader<TContract>` to replace any of them.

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
- `Mauren.Extensions.Plugins.Endpoints`: exposes plugin ASP.NET Core HTTP endpoints and routable Razor components.
