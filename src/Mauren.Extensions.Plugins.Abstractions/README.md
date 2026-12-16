# Mauren.Extensions.Plugins.Abstractions

Contracts for the [Mauren.Extensions.Plugins](../../README.md) plugin engine (defined in the `Mauren.Extensions.Plugins` namespace). Reference this package from host applications, plugin projects, or integration libraries that need to interact with the plugin loader without depending on its implementation.

## Installation

```bash
dotnet add package Mauren.Extensions.Plugins.Abstractions
```

## Contents

| Type | Purpose |
| --- | --- |
| `IPluginLoader` | Non-generic loader API: `ScanAsync(IFileProvider, CancellationToken)` (scans subdirectories under the root), `ScanAsync(IFileProvider, string subpath, CancellationToken)` (scans a single directory), `LoadAsync(IFileInfo, CancellationToken)` (loads a single assembly file and returns its context ID), and `UnloadAsync(string id, CancellationToken)` (unloads by context ID). |
| `IPluginLoader<TContract>` | Contract-specific loader inheriting `IPluginLoader`. Adds `Subscribe(IPluginLifecycleHandler<TContract>)` (returns an `IDisposable` to unsubscribe) and `Plugins` (`IReadOnlyCollection<IPluginContext<TContract>>`), a snapshot of currently loaded plugins. |
| `IPluginLifecycleHandler<TContract>` | Async handler notified when a plugin loads (`OnLoadedAsync`) and just before it unloads (`OnUnloadingAsync`). Handlers are awaited in subscription order on load and reverse subscription order on unload. |
| `IPluginContext<TContract>` | Represents a loaded plugin: its unique `Id`, the discovered `Types`, the isolated `AssemblyLoadContext` (`Context`), and the plugin's child `IServiceProvider` (`Provider`). |
| `IPluginTypeDiscoverer<TContract>` | Discovers concrete types assignable to `TContract` inside an `AssemblyLoadContext`. |
| `IPluginLoadContextFactory` | Creates an isolated `AssemblyLoadContext` and loads a plugin assembly from an `IFileInfo`. |
| `IPluginContainerFactory` | Builds a plugin's child `IServiceProvider` from its load context, discovered types, service registration strategy, and propagated host services. |
| `IServiceRegistrationStrategy` | Determines which exported plugin types contribute service registrations (`ProvidesServices`) and applies them to an `IServiceCollection` (`Apply`). |

## Handling plugin lifecycle events

Implement `IPluginLifecycleHandler<TContract>` to react asynchronously as plugins load and unload:

```csharp
using Mauren.Extensions.Plugins;

public class MyLifecycleHandler : IPluginLifecycleHandler<IMyPlugin>
{
    public ValueTask OnLoadedAsync(IPluginContext<IMyPlugin> plugin, CancellationToken cancellationToken)
    {
        // Plugin is registered and its services are ready to use
        return ValueTask.CompletedTask;
    }

    public ValueTask OnUnloadingAsync(IPluginContext<IMyPlugin> plugin, CancellationToken cancellationToken)
    {
        // Called before plugin.Provider is disposed and plugin.Context is unloaded
        return ValueTask.CompletedTask;
    }
}
```

### Catching up on already-loaded plugins

`Subscribe` does not replay plugins that were loaded beforehand. To observe both existing and future plugins without missing any, subscribe **first** and then enumerate `Plugins`:

```csharp
using IDisposable subscription = loader.Subscribe(handler);

foreach (IPluginContext<IMyPlugin> plugin in loader.Plugins)
{
    // Handle existing plugin (ensure handling is idempotent in case a plugin is seen in both)
}
```

### Execution guarantees

- The loader serializes load and unload operations and awaits each handler, so handlers never observe overlapping notifications.
- Because operations are serialized, a handler must **not** call `LoadAsync` or `UnloadAsync` on the same loader and wait for the result inside a notification — doing so will deadlock.
- Exceptions thrown by a handler are logged and do not abort the operation or prevent other handlers from running.
- On reload (loading the same file again), `OnUnloadingAsync` completes and the previous plugin is torn down before `OnLoadedAsync` runs for the replacement.

## Customizing service registration

Implement `IServiceRegistrationStrategy` to change how plugins register their own services:

```csharp
using Mauren.Extensions.Plugins;
using Microsoft.Extensions.DependencyInjection;

public class MyStrategy : IServiceRegistrationStrategy
{
    // Which exported plugin types contribute services?
    public Predicate<Type> ProvidesServices =>
        type => type is { IsClass: true, IsAbstract: false } && typeof(IMyModule).IsAssignableFrom(type);

    // Apply a matching type's registrations.
    public void Apply(Type type, IServiceCollection services)
    {
        var module = (IMyModule)Activator.CreateInstance(type)!;
        module.Register(services);
    }
}
```

A default `Startup`-class convention is provided by `Mauren.Extensions.Plugins`.

## Related packages

- `Mauren.Extensions.Plugins`: the default loader implementation, load contexts, and child DI container engine.
- `Mauren.Extensions.Plugins.Hosting`: runs plugin `IHostedService`s.
- `Mauren.Extensions.Plugins.AspNetCore`: exposes plugin ASP.NET Core HTTP endpoints and routable Razor components.
