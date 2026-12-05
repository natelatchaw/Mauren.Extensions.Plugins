# Mauren.Extensions.Plugins.Hosting

Generic Host integration for [Mauren.Extensions.Plugins](../../README.md). It starts and stops the `IHostedService`s that plugins bring with them as the plugins load and unload.

## Installation

```
dotnet add package Mauren.Extensions.Plugins.Hosting
```

## Usage

```csharp
builder.Services.AddPluginLoader<IMyPlugin>(builder.Configuration);
builder.Services.AddHostedServiceManager<IMyPlugin>();
```

`AddHostedServiceManager<TContract>` registers a background service that subscribes to `IPluginLoader<TContract>` as an `IPluginLifecycleHandler<TContract>`. The loader awaits it, so a plugin's hosted services have started when `LoadAsync` returns and have stopped before the plugin is disposed.

## Behavior

- **On load:** it also picks up plugins that were already loaded before the host started (it subscribes first, then enumerates `IPluginLoader<TContract>.Plugins`). It resolves every `IHostedService` from the plugin's service provider and keeps only those defined in the plugin's own assemblies. Host services copied into the plugin container are ignored. It then calls `StartAsync` on each, passing the host's `ApplicationStopping` token. A service that fails to start is logged and the others still start.
- **On unload:** it calls `StopAsync` on that plugin's hosted services with a 5 second timeout.
- **On host shutdown:** it stops the hosted services of all loaded plugins.

A plugin only needs to register its hosted services, for example from its `Startup.ConfigureServices`:

```csharp
public class Startup
{
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddHostedService<MyBackgroundWorker>();
    }
}
```

## Related packages

- `Mauren.Extensions.Plugins.Abstractions`: the contracts this package depends on.
- `Mauren.Extensions.Plugins`: the loader implementation.

