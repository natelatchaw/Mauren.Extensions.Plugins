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

### Endpoint conventions and route groups

`MapPluginEndpoints<TContract>` returns a `PluginEndpointConventionBuilder` implementing `IEndpointConventionBuilder`, so standard ASP.NET Core endpoint conventions can be chained fluently and apply across all plugin endpoints (Minimal APIs and Razor components):

```csharp
app.MapPluginEndpoints<IMyPlugin>()
    .RequireAuthorization("PluginPolicy")
    .RequireCors("Plugins")
    .RequireRateLimiting("Default");
```

You can also mount plugin endpoints inside a route group to share a route prefix and group-level conventions:

```csharp
app.MapGroup("/plugins")
    .RequireAuthorization()
    .MapPluginEndpoints<IMyPlugin>();
```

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

### Blazor `<Router>` integration (Interactive Server navigation)

While SSR and Enhanced Navigation match plugin `@page` routes directly via ASP.NET Core endpoint routing, in-circuit Interactive Server navigation uses Blazor's `<Router>`. When `AddRazorComponents<TRootComponent>()` is enabled, `IPluginComponentAssemblies` is registered in the host container and aggregates routable plugin assemblies across all configured plugin contracts.

Inject `IPluginComponentAssemblies` into your host's `Routes.razor` and pass `Assemblies` to `<Router AdditionalAssemblies="...">`:

```razor
@using Mauren.Extensions.Plugins.Endpoints
@implements IDisposable
@inject IPluginComponentAssemblies PluginAssemblies

<Router AppAssembly="typeof(Program).Assembly"
        AdditionalAssemblies="PluginAssemblies.Assemblies">
    <Found Context="routeData">
        <RouteView RouteData="routeData" DefaultLayout="typeof(Layout.MainLayout)" />
        <FocusOnNavigate RouteData="routeData" Selector="h1" />
    </Found>
</Router>

@code {
    protected override void OnInitialized() =>
        PluginAssemblies.Changed += OnPluginAssembliesChanged;

    private void OnPluginAssembliesChanged() =>
        _ = InvokeAsync(StateHasChanged);

    public void Dispose() =>
        PluginAssemblies.Changed -= OnPluginAssembliesChanged;
}
```

### Interactive Server and child component DI scoping

In addition to per-request scoping on plugin HTTP endpoints, `@inject` property activation for Razor components is assembly-aware:

- **Interactive Server circuits (`/_blazor`):** A plugin `AsyncServiceScope` is lazily created per plugin and bound to the host circuit's DI scope, so multiple components from the same plugin share circuit-scoped plugin services. Cached plugin scopes are proactively evicted and disposed immediately when a plugin unloads—even while circuits remain open—as well as when the circuit disconnects.
- **Host-rendered plugin child components (widgets):** Non-routable plugin components rendered inside host pages (for example, via `<DynamicComponent>`) automatically resolve their `@inject` properties from a composite host/plugin scope tied to the host's request or circuit scope.
- **Cross-plugin child components:** A plugin page rendering a child component from another plugin resolves each component's services from its own plugin container (with host-first fallback).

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
| `AddRazorComponents<TRootComponent>(configure)` | disabled | Enables dynamic endpoint registration for routable Razor components (`IComponent` with `[RouteAttribute]`) rendered inside the host's `TRootComponent` shell, registers `IPluginComponentAssemblies` for `<Router AdditionalAssemblies>`, and enables composite DI scoping for SSR, Interactive Server circuits, and plugin child components. |

## Related packages

- `Mauren.Extensions.Plugins.Abstractions`: the contracts this package depends on.
- `Mauren.Extensions.Plugins`: the default loader implementation.
- `Mauren.Extensions.Plugins.Hosting`: runs plugin `IHostedService`s.
