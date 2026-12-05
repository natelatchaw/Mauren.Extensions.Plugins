# Mauren.Extensions.Plugins.Abstractions

Contracts for the [Mauren.Extensions.Plugins](../../README.md) plugin engine. Reference this package from host applications, plugin projects, or integration libraries that need to talk to the plugin loader without depending on its implementation.

## Installation

```
dotnet add package Mauren.Extensions.Plugins.Abstractions
```

## Contents

| Type | Purpose |
| --- | --- |
| `IPluginLoader` | Non-generic loader API: `ScanAsync` (a whole directory of plugin folders, or a single subpath), `LoadAsync` (a single assembly file), and `UnloadAsync` (by context id). |
| `IPluginLoader<TContract>` | Contract-specific loader. Adds `Subscribe` (register an `IPluginLifecycleHandler<TContract>`; dispose the result to unsubscribe) and `Plugins`, a snapshot of the currently loaded plugins (subscribe first, then enumerate `Plugins`, to avoid missing any). |
| `IPluginLifecycleHandler<TContract>` | Async handler notified when a plugin has loaded (`OnLoadedAsync`) and just before it unloads (`OnUnloadingAsync`). The loader awaits handlers and serializes load/unload operations. |
| `IPluginContext<TContract>` | A loaded plugin: its `Id`, the discovered `Types`, the isolated `AssemblyLoadContext`, and the plugin's own `IServiceProvider`. |
| `IPluginTypeDiscoverer<TContract>` | Finds the concrete types implementing `TContract` inside an `AssemblyLoadContext`. |
| `IPluginLoadContextFactory` | Creates the isolated `AssemblyLoadContext` for a plugin assembly file. |
| `IPluginContainerFactory` | Builds the plugin's child `IServiceProvider`. |
| `IServiceRegistrationStrategy` | Decides which plugin types provide service registrations and applies them to an `IServiceCollection`. |

## Customizing service registration

Implement `IServiceRegistrationStrategy` to change how plugins register their own services:

```csharp
public class MyStrategy : IServiceRegistrationStrategy
{
    // Which exported plugin types contribute services?
    public Predicate<Type> ProvidesServices => type => type.Name.EndsWith("Module");

    // Apply a matching type's registrations.
    public void Apply(Type type, IServiceCollection services)
    {
        var module = (IMyModule)Activator.CreateInstance(type)!;
        module.Register(services);
    }
}
```

The default implementation, `StartupClass`, lives in `Mauren.Extensions.Plugins`.

## Related packages

- `Mauren.Extensions.Plugins`: the loader implementation.
- `Mauren.Extensions.Plugins.Hosting`: runs plugin `IHostedService`s.
- `Mauren.Extensions.Plugins.Endpoints`: exposes plugin ASP.NET Core endpoints.

