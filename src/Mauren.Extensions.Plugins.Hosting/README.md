# Mauren.Extensions.Plugins.Hosting

Generic Host integration for [Mauren.Extensions.Plugins](../../README.md). It automatically starts and stops `IHostedService` background workers bundled inside plugins as plugins load, unload, or when the host shuts down.

## Installation

```bash
dotnet add package Mauren.Extensions.Plugins.Hosting
```

## Usage

```csharp
builder.Services.AddPluginLoader<IMyPlugin>(builder.Configuration);
builder.Services.AddPluginHostedServices<IMyPlugin>();
```

`AddPluginHostedServices<TContract>` registers a background service that subscribes to `IPluginLoader<TContract>` as an `IPluginLifecycleHandler<TContract>`. Once the host is running, the loader awaits it on every load and unload—so a plugin's hosted services have started when `LoadAsync` returns and have stopped before the plugin's container is disposed. Plugins loaded before the host starts are picked up automatically when the host starts.

## Behavior

- **On load:** Subscribes to `IPluginLoader<TContract>` first and then catches up on `IPluginLoader<TContract>.Plugins` so plugins loaded before host startup are not missed (duplicate starts are prevented). It resolves all `IHostedService` instances from the plugin's `IServiceProvider` and keeps only those defined in assemblies belonging to the plugin's `AssemblyLoadContext`—host services copied into the plugin container are ignored. Each hosted service is started via `StartAsync` with a per-plugin `CancellationToken` linked to `IHostApplicationLifetime.ApplicationStopping` so plugin callbacks detach cleanly on unload. If one service fails to start, the error is logged and the remaining services still start. If a plugin unloads while its services are starting, those services are stopped automatically.
- **On unload:** Cancels the plugin's linked stopping token, stops all running hosted services for that plugin concurrently (passing a 5-second timeout token to each `StopAsync` call), and disposes the linked `CancellationTokenSource` to detach from host shutdown. Failures are logged individually and do not prevent other services from stopping.
- **On host shutdown:** Unsubscribes from the plugin loader first so no new plugin services start during shutdown, then stops all running hosted services across all loaded plugins concurrently (each with a 5-second timeout).

A plugin only needs to register its hosted services in its own container, for example from `Startup.ConfigureServices`:

```csharp
using Microsoft.Extensions.DependencyInjection;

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
- `Mauren.Extensions.Plugins`: the default loader implementation.
- `Mauren.Extensions.Plugins.AspNetCore`: exposes plugin ASP.NET Core HTTP endpoints and routable Razor components.
