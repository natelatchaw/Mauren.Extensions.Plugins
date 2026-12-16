# Mauren.Extensions.Plugins.AspNetCore

ASP.NET Core integration for [Mauren.Extensions.Plugins](../../README.md). Plugins can expose Minimal API HTTP endpoints and routable Blazor Razor components that are dynamically added to the host's routing table when a plugin loads and removed when it unloads.

## Installation

```bash
dotnet add package Mauren.Extensions.Plugins.AspNetCore
```

## Minimal API Endpoints

```csharp
builder.Services.AddPluginLoader<IMyPlugin>(builder.Configuration);
builder.Services.AddPluginEndpoints<IMyPlugin>();

var app = builder.Build();
app.MapPluginEndpoints<IMyPlugin>();
```

`AddPluginEndpoints<TContract>` registers the required services and contract-scoped named options (via `Microsoft.Extensions.Options` / `IOptionsMonitor<PluginEndpointOptions>`), so repeated calls compose cleanly without overwriting other contracts. Each call to `MapPluginEndpoints<TContract>` creates a dedicated `EndpointDataSource` with isolated conventions and tracks it for disposal on host shutdown. Each data source subscribes to `IPluginLoader<TContract>` and signals ASP.NET Core routing via an `IChangeToken` whenever plugins load, reload, or unload.

Plugins loaded before `MapPluginEndpoints<TContract>` is called are picked up automatically, so you can scan for plugins either before or after mapping endpoints. If a reloaded plugin maps no endpoints, any endpoints previously registered for that plugin are cleared. Errors while mapping a plugin's endpoints are logged and do not affect other plugins.

### Endpoint conventions and route groups

`MapPluginEndpoints<TContract>` returns a `PluginEndpointConventionBuilder` implementing `IEndpointConventionBuilder`, so standard ASP.NET Core endpoint conventions can be chained fluently and apply across all plugin Minimal API endpoints:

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

### Default plugin convention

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

Plugin Razor component registration mirrors ASP.NET Core's `AddRazorComponents` / `MapRazorComponents` pattern:

- Register plugin component DI services with `builder.Services.AddPluginRazorComponents<TContract>()`.
- Map routable plugin `@page` components with `app.MapPluginRazorComponents<TContract, TRootComponent>()`, specifying the host application's root Razor component (for example, `App`).

```csharp
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddPluginLoader<IMyPlugin>(builder.Configuration);
builder.Services.AddPluginRazorComponents<IMyPlugin>();

var app = builder.Build();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.MapPluginRazorComponents<IMyPlugin, App>()
    .AddInteractiveServerRenderMode();
```

`AddPluginRazorComponents<TContract>` and `MapPluginRazorComponents<TContract, TRootComponent>` are completely independent of `AddPluginEndpoints<TContract>` / `MapPluginEndpoints<TContract>`:

- A Blazor-only host can register only `AddPluginRazorComponents<IMyPlugin>()` + `MapPluginRazorComponents<IMyPlugin, App>()`.
- A host that only renders non-routable plugin child components (widgets) via `<DynamicComponent>` only needs `builder.Services.AddPluginRazorComponents<IMyPlugin>()`.
- A host using both Minimal APIs and Razor components can apply separate route groups and conventions to each:

```csharp
app.MapGroup("/api")
    .RequireAuthorization("ApiPolicy")
    .MapPluginEndpoints<IMyPlugin>();

app.MapPluginRazorComponents<IMyPlugin, App>()
    .AddInteractiveServerRenderMode()
    .RequireAuthorization("UiPolicy");
```

`MapPluginRazorComponents<TContract, TRootComponent>` returns a `PluginRazorComponentsEndpointConventionBuilder` implementing `IEndpointConventionBuilder`, so `.AddInteractiveServerRenderMode()`, `.RequireAuthorization(...)`, `.RequireCors(...)`, `app.MapGroup(...)`, and other standard conventions all chain fluently. For additional `RazorComponentsEndpointConventionBuilder` extensions (such as WebAssembly render mode), pass the optional `configure` callback:

```csharp
app.MapPluginRazorComponents<IMyPlugin, App>(components =>
{
    components.AddInteractiveWebAssemblyRenderMode();
})
.AddInteractiveServerRenderMode();
```

A plugin simply includes public Razor components decorated with `@page` (i.e., `[RouteAttribute]`):

```razor
@page "/my-plugin/dashboard"
@inject IMyPluginService PluginService

<h1>@PluginService.Title</h1>
```

How Razor component discovery works:

- Scans each assembly in the plugin's `AssemblyLoadContext` for public, non-abstract `IComponent` classes decorated with `[RouteAttribute]`.
- Maps those assemblies inside `TRootComponent` using `MapRazorComponents<TRootComponent>().AddAdditionalAssemblies(...)` and applies any configured render modes or `RazorComponentsEndpointConventionBuilder` callbacks.
- Filters the generated endpoints via `ComponentTypeMetadata` so only plugin-owned component endpoints are added (host pages are not duplicated).

### Blazor `<Router>` integration (Interactive Server navigation)

While SSR and Enhanced Navigation match plugin `@page` routes directly via ASP.NET Core endpoint routing, in-circuit Interactive Server navigation uses Blazor's `<Router>`. Calling `AddPluginRazorComponents<TContract>()` registers `IPluginComponentAssemblies` in the host container and aggregates routable plugin assemblies across all configured plugin contracts.

Inject `IPluginComponentAssemblies` into your host's `Routes.razor` and pass `Assemblies` to `<Router AdditionalAssemblies="...">`:

```razor
@using Mauren.Extensions.Plugins.AspNetCore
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

In addition to per-request scoping on plugin HTTP endpoints, `@inject` property activation for Razor components is assembly-aware when `AddPluginRazorComponents<TContract>()` is registered:

- **Interactive Server circuits (`/_blazor`):** A plugin `AsyncServiceScope` is lazily created per plugin and bound to the host circuit's DI scope, so multiple components from the same plugin share circuit-scoped plugin services. Cached plugin scopes are proactively evicted and disposed immediately when a plugin unloads—even while circuits remain open—as well as when the circuit disconnects.
- **Host-rendered plugin child components (widgets):** Non-routable plugin components rendered inside host pages (for example, via `<DynamicComponent>`) automatically resolve their `@inject` properties from a composite host/plugin scope tied to the host's request or circuit scope.
- **Cross-plugin child components:** A plugin page rendering a child component from another plugin resolves each component's services from its own plugin container (with host-first fallback).

> **Note:** If you register a custom non-keyed `IComponentPropertyActivator`, register it **before** calling `AddPluginEndpoints<TContract>()` or `AddPluginRazorComponents<TContract>()`. If a custom activator is registered **afterward**, call `services.EnsurePluginComponentPropertyActivator()` to re-wrap it; otherwise `MapPluginEndpoints<TContract>()` and `MapPluginRazorComponents<TContract, TRootComponent>()` fail fast with an `InvalidOperationException`. Keyed `IComponentPropertyActivator` registrations are left untouched.
>
> **Clean Unloading & ASP.NET Core Static Caches:** ASP.NET Core's Blazor renderer caches per-component metadata in process-static dictionaries (`CascadingParameterState`, `ComponentFactory`, `DefaultComponentActivator`, `RouteView`, `RouteTable`, `ComponentProperties`, and `EndpointComponentState`). On plugin unload, `Mauren.Extensions.Plugins.AspNetCore` performs best-effort targeted eviction of entries belonging only to the unloaded plugin's assemblies so collectible `AssemblyLoadContext` instances can be garbage collected even after rendering Razor pages. Lookups degrade gracefully if a future .NET version renames an internal field.

## Request service scoping

Each request routed to a plugin endpoint (Minimal API or Razor component) creates a per-request `AsyncServiceScope` from the plugin's `IServiceProvider` and sets `HttpContext.RequestServices` to a composite service provider for the duration of the request:

1. Services are resolved from the **host's HTTP request scope first**.
2. If not found in the host scope, resolution falls back to the **plugin's per-request scope**.

This ensures ASP.NET Core and Blazor request-scoped framework services (such as `NavigationManager`, antiforgery, and authentication services) remain bound to the host's HTTP request scope while plugin-specific services resolve seamlessly from the plugin's isolated container.

- Supports keyed services (`IKeyedServiceProvider`) and service probing (`IServiceProviderIsService`, `IServiceProviderIsKeyedService`).
- Resolving `IServiceScopeFactory` returns a composite scope factory (when both host and plugin expose one) that creates paired host and plugin scopes exposed through a composite `IServiceProvider`, disposing the plugin scope before the host scope (supports both `IDisposable` and `IAsyncDisposable`).
- For `IEnumerable<T>` (and keyed `IEnumerable<T>`), merges host items followed by plugin items into a typed `List<T>`, deduplicating reference-type instances by reference equality while preserving duplicate value types.
- When the request completes, the plugin's `AsyncServiceScope` is disposed asynchronously and the host's original `HttpContext.RequestServices` is restored.

> **Note:** Because the host request scope is queried first, if the same service type is registered in both the host and a plugin, endpoint parameter injection and Razor `@inject` resolve the host's registration. Dependencies injected into services constructed inside the plugin's own container continue to resolve from the plugin's container.

## Customizing endpoint discovery

`IEndpointRegistrationStrategy` mirrors `IServiceRegistrationStrategy`. Implement it to define which plugin types provide endpoints and how they are mapped. During `Apply`, `endpoints.ServiceProvider` is the plugin's `IServiceProvider`:

```csharp
using Mauren.Extensions.Plugins.AspNetCore;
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

Register your custom strategy or configure graceful unload draining via `PluginEndpointOptions` (`Mauren.Extensions.Plugins.AspNetCore`):

```csharp
builder.Services.AddPluginEndpoints<IMyPlugin>(options =>
{
    options.EndpointRegistrationStrategy = new MyEndpointStrategy();
    options.UnloadDrainTimeout = TimeSpan.FromSeconds(10); // default: 5s
});
```

`UnloadDrainTimeout` is read live via `IOptionsMonitor<PluginEndpointOptions>` on each plugin unload. In-flight requests already admitted to a plugin endpoint are drained up to the configured timeout before container disposal; late requests racing route matching receive `503 Service Unavailable`.

## Dynamic Static Web Assets & Scoped CSS

Plugins can ship static web assets (CSS, JavaScript, images) and Razor CSS isolation bundles (`{AssemblyName}.bundle.scp.css` / `{AssemblyName}.styles.css`) that are served dynamically under `/_content/{AssemblyName}/...` via ASP.NET Core endpoint routing:

```csharp
builder.Services.AddPluginLoader<IMyPlugin>(builder.Configuration);
builder.Services.AddPluginStaticAssets<IMyPlugin>();

var app = builder.Build();
app.MapPluginStaticAssets<IMyPlugin>();
```

Assets are discovered from:

1. Physical files under `_content/{AssemblyName}/` or `wwwroot/` adjacent to the plugin assembly (`FileShare.ReadWrite | FileShare.Delete`, skipping reparse points and validating against path traversal).
2. Embedded resources under `wwwroot/` when built with `<GenerateEmbeddedFilesManifest>true</GenerateEmbeddedFilesManifest>` (snapshotted in memory so serving never retains the plugin `Assembly`).

Each asset endpoint supports `GET` and `HEAD`, accurate `Content-Type` headers, strong SHA-256 `ETag`s with `304 Not Modified` handling (`If-None-Match`), immutable caching when requested with a matching `?v={hash}` token, graceful unload draining, and immediate `404 Not Found` on unload.

Inject `IPluginStaticAssets` into your host's `App.razor` or layout component to render cache-busted `<link rel="stylesheet">` tags dynamically as plugins load, reload, or unload:

```razor
@using Mauren.Extensions.Plugins.AspNetCore
@implements IDisposable
@inject IPluginStaticAssets PluginStaticAssets

<head>
    @foreach (PluginStylesheet sheet in PluginStaticAssets.Stylesheets)
    {
        <link rel="stylesheet" href="@sheet.Href" />
    }
</head>

@code {
    protected override void OnInitialized() =>
        PluginStaticAssets.Changed += OnStaticAssetsChanged;

    private void OnStaticAssetsChanged() =>
        _ = InvokeAsync(StateHasChanged);

    public void Dispose() =>
        PluginStaticAssets.Changed -= OnStaticAssetsChanged;
}
```

## Registration API Summary

| Method | Target | Description |
| --- | --- | --- |
| `AddPluginEndpoints<TContract>(configureOptions)` | `IServiceCollection` | Registers dynamic Minimal API endpoint services and named `PluginEndpointOptions` for `TContract` plugins (`EndpointRegistrationStrategy` defaults to the built-in `Startup` convention; `UnloadDrainTimeout` defaults to 5s). |
| `MapPluginEndpoints<TContract>()` | `IEndpointRouteBuilder` | Attaches a dedicated `TContract` Minimal API endpoint data source (with isolated conventions and host-shutdown disposal tracking) and returns a `PluginEndpointConventionBuilder`. |
| `AddPluginRazorComponents<TContract>()` | `IServiceCollection` | Registers `IPluginComponentAssemblies` for `<Router AdditionalAssemblies>`, composite host/plugin `@inject` scoping (SSR, Interactive Server circuits, and child widgets), and plugin unload scope eviction. |
| `EnsurePluginComponentPropertyActivator()` | `IServiceCollection` | Re-applies plugin component property activation so it decorates the last registered non-keyed `IComponentPropertyActivator` (idempotent when already active). |
| `MapPluginRazorComponents<TContract, TRootComponent>(configure)` | `IEndpointRouteBuilder` | Dynamically maps routable (`@page`) plugin Razor components inside `TRootComponent` and returns a `PluginRazorComponentsEndpointConventionBuilder` (supporting `.AddInteractiveServerRenderMode()`, `MapGroup`, and standard endpoint conventions). |
| `AddPluginStaticAssets<TContract>()` | `IServiceCollection` | Registers `IPluginStaticAssets` and the default physical and embedded static web asset discovery providers for `TContract` plugins. |
| `MapPluginStaticAssets<TContract>()` | `IEndpointRouteBuilder` | Attaches a dedicated dynamic static asset endpoint data source serving `/_content/{AssemblyName}/...` and returns a `PluginEndpointConventionBuilder`. |

## Related packages

- [Architecture & Concurrency Guide](../../docs/architecture.md): high-level lifecycle, locking, batch remap, and unload invariants.
- `Mauren.Extensions.Plugins.Abstractions`: the contracts this package depends on.
- `Mauren.Extensions.Plugins`: the default loader implementation.
- `Mauren.Extensions.Plugins.Hosting`: runs plugin `IHostedService`s.
