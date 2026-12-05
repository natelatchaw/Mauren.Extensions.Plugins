# Mauren.Extensions.Plugins.Endpoints

ASP.NET Core integration for [Mauren.Extensions.Plugins](../../README.md). Plugins map their own endpoints, and they are added to the host's routing table when a plugin loads and removed when it unloads.

## Installation

```
dotnet add package Mauren.Extensions.Plugins.Endpoints
```

## Usage

```csharp
builder.Services.AddPluginLoader<IMyPlugin>(builder.Configuration);
builder.Services.AddPluginEndpoints<IMyPlugin>();

var app = builder.Build();
app.MapPluginEndpoints<IMyPlugin>();
```

`AddPluginEndpoints<TContract>` registers a `PluginEndpointDataSource<TContract>`. `MapPluginEndpoints<TContract>` adds it to the host's endpoint data sources. The data source listens to `IPluginLoader<TContract>` and notifies the routing system through a change token whenever the set of endpoints changes. Plugins that were loaded before the data source was created are picked up too, so it doesn't matter whether you scan for plugins before or after calling `MapPluginEndpoints`.

## Default plugin convention

By default, a plugin provides endpoints through a concrete class whose name ends with `Startup` (case-insensitive) and that has a public `MapEndpoints(IEndpointRouteBuilder)` method. The method can be static or an instance method. An instance is created with `ActivatorUtilities` using the plugin's service provider.

```csharp
public class Startup
{
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/my-plugin/hello", () => "Hello from the plugin");
    }
}
```

Each request to a plugin endpoint runs in a new scope of the plugin's service provider, so the handler resolves plugin services rather than host services. The host's `RequestServices` is restored afterwards.

## Customizing endpoint discovery

`IEndpointRegistrationStrategy` mirrors `IServiceRegistrationStrategy`. It defines which plugin types provide endpoints and how they are mapped:

```csharp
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

Pass it through the options:

```csharp
builder.Services.AddPluginEndpoints<IMyPlugin>(options =>
{
    options.EndpointRegistrationStrategy = new MyEndpointStrategy();
});
```

| Option | Default |
| --- | --- |
| `EndpointRegistrationStrategy` | `StartupEndpointRegistrationStrategy` |

## Related packages

- `Mauren.Extensions.Plugins.Abstractions`: the contracts this package depends on.
- `Mauren.Extensions.Plugins`: the loader implementation.

