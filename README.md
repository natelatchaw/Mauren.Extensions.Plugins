# Mauren.Extensions.Plugins

**Mauren.Extensions.Plugins** provides a modular, extensible engine for building pluggable .NET applications.

## Key Features

- **Context Isolation & Pluggable Loading Strategies:** Safely load, reload, and unload plugin assemblies at runtime using collectible `AssemblyLoadContext` instances with dependency resolution for managed and native libraries. Choose between direct-from-disk, in-memory stream loading, shadow-copying (for immediate disk unlocking on Windows), or custom `IPluginLoadContextFactory` implementations.
- **Child Dependency Injection:** Build isolated `IServiceProvider` containers for each plugin while selectively forwarding host-level services and sharing host singletons without transferring disposal ownership.
- **Generic Host Integration:** Automatically discover, start, and gracefully stop plugin-provided `IHostedService` background workers as plugins load, unload, or when the host shuts down.
- **Dynamic ASP.NET Core Endpoints & Razor Components:** Automatically add and remove Minimal API endpoints and routable Blazor Razor components as plugins load and unload—supporting standard ASP.NET Core conventions (`RequireAuthorization`, `MapGroup`, etc.), `<Router AdditionalAssemblies>` integration, and composite host/plugin DI scoping across SSR, Interactive Server circuits, and child components.
- **Contract-First Design:** Decoupled abstraction packages allow host applications, plugins, and integration libraries to depend only on contracts rather than the loader implementation.

## Requirements

- .NET 11 (`net11.0`)

## Packages

| Package | Description |
| --- | --- |
| [Mauren.Extensions.Plugins.Abstractions](src/Mauren.Extensions.Plugins.Abstractions/README.md) | Core contracts, plugin context, and async lifecycle interfaces. |
| [Mauren.Extensions.Plugins](src/Mauren.Extensions.Plugins/README.md) | Default plugin loader, pluggable `AssemblyLoadContext` factories (direct, in-memory, shadow-copy), type discoverer, and child DI container engine. |
| [Mauren.Extensions.Plugins.Hosting](src/Mauren.Extensions.Plugins.Hosting/README.md) | Generic Host integration for orchestrating plugin `IHostedService` instances. |
| [Mauren.Extensions.Plugins.Endpoints](src/Mauren.Extensions.Plugins.Endpoints/README.md) | ASP.NET Core integration for dynamic plugin HTTP endpoints, conventions, and Blazor Razor components. |

## Quick Start

### 1. Define a shared contract

Place your plugin contract in a shared assembly referenced by both the host application and your plugins:

```csharp
public interface IMyPlugin
{
    string Name { get; }
}
```

### 2. Implement a plugin

Create a plugin class library implementing your contract. Optionally add a `Startup` class to register plugin-scoped services and ASP.NET Core endpoints:

```csharp
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

public class WeatherPlugin : IMyPlugin
{
    public string Name => "Weather";
}

public class Startup
{
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<IWeatherService, WeatherService>();
        services.AddHostedService<WeatherRefreshWorker>();
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/plugins/weather", (IWeatherService weather) => weather.GetForecast());
    }
}
```

Publish or build each plugin into its own subdirectory under a root `plugins` folder:

```text
plugins/
└── WeatherPlugin/
    ├── WeatherPlugin.dll
    ├── WeatherPlugin.deps.json
    └── ... (plugin-specific dependencies)
```

> When a plugin folder contains `*.deps.json` files (standard `dotnet build` / `dotnet publish` output), `ScanAsync` automatically probes only the matching entry-point DLLs instead of every dependency assembly in the directory.

### 3. Configure the host application

Install the packages you need and wire up the plugin loader in `Program.cs`:

```csharp
using Mauren.Extensions.Plugins;
using Microsoft.Extensions.FileProviders;

var builder = WebApplication.CreateBuilder(args);

// Core plugin loader for IMyPlugin
builder.Services.AddPluginLoader<IMyPlugin>(builder.Configuration, options =>
{
    options.ForwardHostService<IHttpClientFactory>();
});

// Optional: manage plugin IHostedService workers
builder.Services.AddHostedServiceManager<IMyPlugin>();

// Optional: dynamically map plugin HTTP endpoints (and optionally Razor components)
builder.Services.AddPluginEndpoints<IMyPlugin>();

var app = builder.Build();

app.MapPluginEndpoints<IMyPlugin>();

// Scan subdirectories of ./plugins for plugins
var loader = app.Services.GetRequiredService<IPluginLoader<IMyPlugin>>();
var pluginsPath = Path.Combine(AppContext.BaseDirectory, "plugins");
if (Directory.Exists(pluginsPath))
{
    await loader.ScanAsync(new PhysicalFileProvider(pluginsPath));
}

await app.RunAsync();
```

## Documentation

See each package's README for full API details, configuration options, and customization guides:

- [Mauren.Extensions.Plugins.Abstractions](src/Mauren.Extensions.Plugins.Abstractions/README.md)
- [Mauren.Extensions.Plugins](src/Mauren.Extensions.Plugins/README.md)
- [Mauren.Extensions.Plugins.Hosting](src/Mauren.Extensions.Plugins.Hosting/README.md)
- [Mauren.Extensions.Plugins.Endpoints](src/Mauren.Extensions.Plugins.Endpoints/README.md)
