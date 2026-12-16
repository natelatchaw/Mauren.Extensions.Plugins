# Mauren.Extensions.Plugins.Debugging

Self-hosted F5 debug site and shell Razor Class Library for developing `Mauren.Extensions.Plugins` plugin projects directly in `Debug` builds with zero Release leakage.

## What It Provides

- **MSBuild `build/` props & targets**
  - In `Debug`, switches `OutputType` to `Exe` and defines `PLUGIN_DEBUG_SITE` so the plugin project can be launched directly with F5 (no publish step required).
  - Outside `Debug` (e.g., `Release`), removes `$(PluginDebugSiteFile)` (default `DebugSite.cs`) from compilation and strips `Mauren.Extensions.Plugins.Debugging` from `RuntimeCopyLocalItems`.
  - Optional zero-code mode: set `<PluginDebugContract>MyNamespace.IMyPlugin</PluginDebugContract>` in your `.csproj` to generate `obj/.../PluginDebugSite.g.cs` automatically.
- **Runtime Builder & Routing Extensions**
  - `builder.BuildPluginDebugSite<TContract>(configure)` — registers the real `PluginLoader<TContract>` (with `TContract`'s assembly shared by default), hosted services, endpoints, Razor components, and debug shell, then builds and maps everything.
  - `builder.AddPluginDebugSite<TContract>(configure)` and `app.MapPluginDebugSite<TContract>()` / `app.MapPluginDebugSiteApi<TContract>()` for manual composition.
- **Built-in Shell & Dashboard (`/_debug`)**
  - Displays contract name, assembly path, plugin ID, `AssemblyLoadContext` name, discovered types, plugin component assemblies, mapped routes, and load errors.
  - Includes **Reload Plugin** (`POST /_debug/reload`) and **Run GC Check** (`POST /_debug/gc-check`) to verify collectible ALC unloading.
  - Diagnostic JSON snapshot available at `GET /_debug/info`.

## Quick Start

Add the package unconditionally with `PrivateAssets="all"`:

```xml
<ItemGroup>
  <PackageReference Include="Mauren.Extensions.Plugins.Debugging" Version="0.3.0" PrivateAssets="all" />
</ItemGroup>
```

Add `DebugSite.cs` to your plugin project:

```csharp
using Microsoft.AspNetCore.Builder;

await WebApplication.CreateBuilder(args)
    .BuildPluginDebugSite<IMyPlugin>()
    .RunAsync();
```

Press **F5** in your IDE and open `/_debug` to inspect your loaded plugin.

## Customization

```csharp
await WebApplication.CreateBuilder(args)
    .BuildPluginDebugSite<IMyPlugin>(options =>
    {
        options.UseLayout<MyHostLayout>();
        options.ConfigureHostServices = services =>
        {
            services.AddSingleton<IMyHostService, FakeHostService>();
        };
        options.ConfigureLoader = loaderOptions =>
        {
            loaderOptions.ForwardHostService<IMyHostService>();
        };
    })
    .RunAsync();
```

> Do not set `<OutputType>Library</OutputType>` explicitly in the plugin `.csproj`, as project-body properties override NuGet `.props` imports and prevent `Debug` builds from switching to `Exe`.
