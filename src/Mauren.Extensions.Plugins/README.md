# Mauren.Extensions.Plugins

The core implementation of the [Mauren.Extensions.Plugins](../../README.md) plugin engine. It loads plugin assemblies into isolated `AssemblyLoadContext`s, discovers the `TContract` implementations inside them, and builds a child `IServiceProvider` for each plugin.

## Installation

```
dotnet add package Mauren.Extensions.Plugins
```

## Usage

Register a loader for your plugin contract, then scan a directory of plugins:

```csharp
builder.Services.AddPluginLoader<IMyPlugin>(builder.Configuration);

var app = builder.Build();

var loader = app.Services.GetRequiredService<IPluginLoader<IMyPlugin>>();
loader.Subscribe(new MyLifecycleHandler()); // implements IPluginLifecycleHandler<IMyPlugin>

// Each sub-directory of "plugins" is scanned for *.dll files
await loader.ScanAsync(new PhysicalFileProvider(Path.Combine(AppContext.BaseDirectory, "plugins")));
```

Plugin files must come from a file provider that exposes physical paths (such as `PhysicalFileProvider`). Unload a plugin with `loader.UnloadAsync(id)`, which disposes its service provider and unloads its load context.

## How it works

1. `ScanAsync` looks at each sub-directory of the provider root and tries to load every `.dll` in it.
2. `PluginLoadContextFactory` loads the assembly into a dedicated `AssemblyLoadContext`.
3. `PluginTypeDiscoverer<TContract>` finds the exported, concrete classes assignable to `TContract`. A load fails if none exist.
4. `PluginContainerFactory` builds the plugin's service provider:
   - host services are copied in first (singletons are shared as the host's existing instances, so plugin registrations can override them if needed),
   - the `IServiceRegistrationStrategy` registers services from the plugin's exported types,
   - each discovered plugin type is registered as transient.
5. Subscribed `IPluginLifecycleHandler<TContract>`s are awaited (`OnLoadedAsync`) with the new `IPluginContext<TContract>`, before `LoadAsync` completes. Unloading awaits `OnUnloadingAsync` first, then disposes the plugin's provider and unloads its load context.

Loads and unloads on a loader are serialized. A plugin's id is the full path of its DLL, so loading the same file again replaces the old plugin (the old one is unloaded first). A handler that throws is logged and doesn't fail the operation.

## Options

`AddPluginLoader<TContract>` takes an `IConfiguration` and an optional `Action<PluginLoaderOptions>`.

By default, each plugin container receives a small set of host infrastructure services: `IConfiguration`, `ILoggerFactory`, `ILogger<T>`, `IHostEnvironment` (when running under a Generic Host), and options services (`IOptions<T>`, `IOptionsSnapshot<T>`, `IOptionsMonitor<T>`). You can forward additional host services by type or opt out of the defaults:

```csharp
builder.Services.AddPluginLoader<IMyPlugin>(builder.Configuration, options =>
{
    // Replace the default service registration strategy
    options.ServiceRegistrationStrategy = new MyStrategy();

    // Forward specific services from the host container
    options.ForwardHostService<IHttpClientFactory>();
    options.ForwardHostService<IMySharedService>();

    // Opt out of the built-in host infrastructure services if you want an empty container
    // options.IncludeDefaultHostServices = false;
});
```

| Option | Default |
| --- | --- |
| `ServiceRegistrationStrategy` | `StartupClass` |
| `IncludeDefaultHostServices` | `true` |
| `ForwardedHostServiceTypes` | empty |
| `HostServiceDescriptors` | none (for advanced scenarios needing explicit `ServiceDescriptor`s) |

## Default plugin conventions (`StartupClass`)

A plugin can register its own services by exporting a class that:

- has a name ending in `Startup`,
- has a constructor taking `IConfiguration`, or a parameterless constructor,
- has a public method `void ConfigureServices(IServiceCollection services)`.

```csharp
public class Startup
{
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<IMyDependency, MyDependency>();
    }
}
```

## Related packages

- `Mauren.Extensions.Plugins.Abstractions`: the contracts this package implements.
- `Mauren.Extensions.Plugins.Hosting`: runs plugin `IHostedService`s.
- `Mauren.Extensions.Plugins.Endpoints`: exposes plugin ASP.NET Core endpoints.

