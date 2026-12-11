# Mauren.Extensions.Plugins.Endpoints

ASP.NET Core integration for [Mauren.Extensions.Plugins](../../README.md). Plugins can expose Minimal API HTTP endpoints and routable Blazor Razor components that are dynamically added to the host's routing table when a plugin loads and removed when it unloads.

## Installation

```bash
dotnet add package Mauren.Extensions.Plugins.Endpoints
```

## Usage

```csharp
builder.Services.AddPluginLoader<IMyPlugin>(builder.Configuration);
builder.Services.AddPluginEndpoints<IMyPlugin>();

var app = builder.Build();
app.MapPluginEndpoints<IMyPlugin>();
```

`AddPluginEndpoints<TContract>` registers a contract-specific `EndpointDataSource` singleton (via `TryAddSingleton`), and `MapPluginEndpoints<TContract>` attaches it to the host's `IEndpointRouteBuilder`. The data source subscribes to `IPluginLoader<TContract>` and signals ASP.NET Core routing via an `IChangeToken` whenever plugins load, reload, or unload.

Plugins loaded before `MapPluginEndpoints<TContract>` is called are picked up automatically, so you can scan for plugins either before or after mapping endpoints. If a reloaded plugin maps no endpoints, any endpoints previously registered for that plugin are cleared. Errors while mapping a plugin's endpoints are logged and do not affect other plugins.

## Default plugin convention

By default, endpoints are discovered from any concrete (non-abstract) class in a plugin's loaded assemblies whose name ends with `Startup` (case-insensitive) and that exposes a public `MapEndpoints(IEndpointRouteBuilder)` method. The method may be static or an instance method; instances are created via `ActivatorUtilities` using the plugin's `IServiceProvider`.

```csharp
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;

public class Startup
{
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/my-plugin/hello", (IMyPluginService service) => service.GetGreeting());
    }
}
```

## Dynamic Razor Components (Blazor)

To dynamically discover and route Razor components (`@page`) bundled inside plugins, call `AddRazorComponents<TRootComponent>()` on `PluginEndpointOptions`, specifying the host application's root Razor component (for example, `App`):

```csharp
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddPluginLoader<IMyPlugin>(builder.Configuration);
builder.Services.AddPluginEndpoints<IMyPlugin>(options =>
{
    options.AddRazorComponents<App>(components =>
    {
        components.AddInteractiveServerRenderMode();
    });
});

var app = builder.Build();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.MapPluginEndpoints<IMyPlugin>();
```

A plugin simply includes public Razor components decorated with `@page` (i.e., `[RouteAttribute]`):

```razor
@page "/my-plugin/dashboard"
@inject IMyPluginService PluginService

<h1>@PluginService.Title</h1>
```

How Razor component discovery works:

- Scans each assembly in the plugin's `AssemblyLoadContext` for public, non-abstract `IComponent` classes decorated with `[RouteAttribute]`.
- Maps those assemblies inside `TRootComponent` using `MapRazorComponents<TRootComponent>().AddAdditionalAssemblies(...)` and applies the optional `configure` convention callback (such as `.AddInteractiveServerRenderMode()` or `.RequireAuthorization()`).
- Filters the generated endpoints via `ComponentTypeMetadata` so only plugin-owned component endpoints are added (host pages are not duplicated).
- Runs alongside `EndpointRegistrationStrategy`, so a single plugin can expose both Minimal APIs and Razor components.

## Request service scoping

Each request routed to a plugin endpoint (Minimal API or Razor component) creates a per-request `AsyncServiceScope` from the plugin's `IServiceProvider` and sets `HttpContext.RequestServices` to a composite service provider for the duration of the request:

1. Services are resolved from the **host's HTTP request scope first**.
2. If not found in the host scope, resolution falls back to the **plugin's per-request scope**.

This ensures ASP.NET Core and Blazor request-scoped framework services (such as `NavigationManager`, antiforgery, and authentication services) remain bound to the host's HTTP request scope while plugin-specific services resolve seamlessly from the plugin's isolated container.

- Supports keyed services (`IKeyedServiceProvider`) and service probing (`IServiceProviderIsService`, `IServiceProviderIsKeyedService`).
- For `IEnumerable<T>` (and keyed `IEnumerable<T>`), returns the host's sequence when non-empty and falls back to the plugin's scope otherwise.
- When the request completes, the plugin's `AsyncServiceScope` is disposed asynchronously and the host's original `HttpContext.RequestServices` is restored.

> **Note:** Because the host request scope is queried first, if the same service type is registered in both the host and a plugin, endpoint parameter injection and Razor `@inject` resolve the host's registration. Dependencies injected into services constructed inside the plugin's own container continue to resolve from the plugin's container.

## Customizing endpoint discovery

`IEndpointRegistrationStrategy` mirrors `IServiceRegistrationStrategy`. Implement it to define which plugin types provide endpoints and how they are mapped. During `Apply`, `endpoints.ServiceProvider` is the plugin's `IServiceProvider`:

```csharp
using Mauren.Extensions.Plugins.Endpoints;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

public class MyEndpointStrategy : IEndpointRegistrationStrategy
{
    public Predicate<Type> ProvidesEndpoints =>
        type => type is { IsClass: true, IsAbstract: false } && typeof(IMyEndpointModule).IsAssignableFrom(type);

    public void Apply(Type type, IEndpointRouteBuilder endpoints)
    {
        var module = (IMyEndpointModule)ActivatorUtilities.CreateInstance(endpoints.ServiceProvider, type);
        module.Map(endpoints);
    }
}
```

Register your custom strategy via `PluginEndpointOptions` (`Mauren.Extensions.Plugins.Endpoints`):

```csharp
builder.Services.AddPluginEndpoints<IMyPlugin>(options =>
{
    options.EndpointRegistrationStrategy = new MyEndpointStrategy();
});
```

## Options

| Option / Method | Default | Description |
| --- | --- | --- |
| `EndpointRegistrationStrategy` | Built-in `Startup` convention | Strategy used to discover and map endpoints from plugin types. |
| `AddRazorComponents<TRootComponent>(configure)` | disabled | Enables dynamic endpoint registration for routable Razor components (`IComponent` with `[RouteAttribute]`) rendered inside the host's `TRootComponent` shell, with an optional `Action<RazorComponentsEndpointConventionBuilder>` callback. |

## Related packages

- `Mauren.Extensions.Plugins.Abstractions`: the contracts this package depends on.
- `Mauren.Extensions.Plugins`: the default loader implementation.
- `Mauren.Extensions.Plugins.Hosting`: runs plugin `IHostedService`s.
