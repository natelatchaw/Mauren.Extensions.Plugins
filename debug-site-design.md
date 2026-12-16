# Design: `Mauren.Extensions.Plugins.Debugging` — F5 Debug Site for Plugin Projects

## 1. What we're actually solving

A plugin is a class library. To make "F5 → browser opens → my pages/endpoints run" work, four constraints must hold at once:

| # | Constraint | Why it's hard |
|---|---|---|
| C1 | **An entry point** | Class libraries have no `Main`; IDEs refuse to launch them. |
| C2 | **No publish step** | `bin/Debug` of a *library* doesn't contain its NuGet dependencies (`CopyLocalLockFileAssemblies=false`), so `AssemblyDependencyResolver` can't find them. |
| C3 | **Fidelity** | The plugin must go through the **real** `PluginLoader` (collectible ALC, child container, `Startup` conventions, composite scoping). Otherwise the debug site can hide real bugs, e.g. `ARCH-03` (internal `Startup`) or `BUG-05` (scope factory). |
| C4 | **Zero Release leakage** | The production plugin must stay a library with no apphost, no `runtimeconfig.json`, and no `Mauren.Extensions.Plugins*.dll` / shell assets in its output. |

## 2. Recommended architecture (Approach A: in-project entry point)

```mermaid
flowchart LR
    subgraph PluginProject["MyPlugin.csproj (Debug config)"]
        P1["build/*.props: OutputType=Exe, PLUGIN_DEBUG_SITE"]
        P2["DebugSite.cs: one line"]
    end
    subgraph DebugPkg["Mauren.Extensions.Plugins.Debugging"]
        D1["BuildPluginDebugSite&lt;TContract&gt;()"]
        D2["PluginDebugSiteLoader (IHostedService)"]
        D3["Shell RCL: DebugShellApp, Routes, DebugLayout, /_debug"]
    end
    P2 --> D1
    D1 -->|"AddPluginLoader / Endpoints / RazorComponents / Hosting"| Core["Plugins + Endpoints + Hosting packages"]
    D2 -->|"LoadAsync(bin/Debug/MyPlugin.dll)"| ALC["Collectible PluginLoadContext"]
    ALC --> D3
```

The package has three parts:

1. **MSBuild `build/` assets.** In Debug they flip the plugin to an `Exe`, which solves C1. As a side effect the SDK copies every dependency into `bin` and generates `runtimeconfig.json`, which solves C2. Release builds stay untouched, which covers C4.
2. **Runtime API.** One builder extension wires the real loader stack. It then loads the plugin's own build output into a collectible ALC through `IPluginLoader<TContract>.LoadAsync`, which covers C3.
3. **Shell RCL.** A minimal Blazor host made of `App`, `Routes`, a layout, and a `/_debug` dashboard. It stands in for the production host.

### 2.1 What the plugin developer writes

```xml
<!-- MyPlugin.csproj -->
<PackageReference Include="Mauren.Extensions.Plugins.Debugging" Version="0.4.0" PrivateAssets="all" />
```

```csharp
// DebugSite.cs: compiled only when the debug site is enabled (see §3)
await WebApplication.CreateBuilder(args).BuildPluginDebugSite<IMyPlugin>().RunAsync();
```

> [!NOTE]
> **On the name `.WithDebugSite()`:** in ASP.NET Core, `With*` means "a convention on the same builder" (`WithName`, `WithOpenApi`). This call builds and returns a `WebApplication`, so `BuildPluginDebugSite<TContract>()` describes it more accurately. To match `ARCH-01`, also expose the primitives `AddPluginDebugSite<TContract>()` and `MapPluginDebugSite<TContract>()`, and make the one-liner a shortcut over them. C# 14 static extension members would also allow `await WebApplication.RunPluginDebugSiteAsync<IMyPlugin>(args);`.

### 2.2 Runtime sketch (follows solution conventions)

```csharp
// ReSharper disable once CheckNamespace - WebApplicationBuilder extensions
namespace Microsoft.AspNetCore.Builder;

/// <summary>
/// Provides extension methods that turn a plugin project into a self-hosted debug site.
/// </summary>
public static class PluginDebugSiteWebApplicationBuilderExtensions
{
    /// <summary>
    /// Registers the plugin infrastructure for <typeparamref name="TContract"/>, builds the application,
    /// maps the debug shell and plugin endpoints, and schedules the current plugin assembly to load on startup.
    /// </summary>
    /// <typeparam name="TContract">The plugin contract implemented by the plugin under development.</typeparam>
    /// <param name="builder">The <see cref="WebApplicationBuilder"/> to configure.</param>
    /// <param name="configure">An optional callback to customize the debug site.</param>
    /// <returns>The built <see cref="WebApplication"/>, ready to run.</returns>
    public static WebApplication BuildPluginDebugSite<TContract>(
        this WebApplicationBuilder builder,
        Action<PluginDebugSiteOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        PluginDebugSiteOptions options = new();
        configure?.Invoke(options);

        // Default to the running executable, which IS the plugin's build output in Debug.
        // Overridable so integration tests can point at a TestPluginCompiler output instead.
        String pluginPath = options.PluginAssemblyPath
            ?? Assembly.GetEntryAssembly()?.Location
            ?? throw new InvalidOperationException("Unable to determine the plugin assembly path; set PluginDebugSiteOptions.PluginAssemblyPath.");

        // Serve shell + plugin static web assets from the build output even when the environment isn't Development.
        builder.WebHost.UseStaticWebAssets();

        builder.Services.AddRazorComponents().AddInteractiveServerComponents();
        builder.Services.AddPluginLoader<TContract>(builder.Configuration, (PluginLoaderOptions loaderOptions) =>
            options.ConfigureLoader?.Invoke(loaderOptions));
        builder.Services.AddHostedServiceManager<TContract>();
        builder.Services.AddPluginEndpoints<TContract>();
        builder.Services.AddPluginRazorComponents<TContract>();
        builder.Services.AddSingleton(new PluginDebugSiteTarget(pluginPath));
        builder.Services.AddHostedService<PluginDebugSiteLoader<TContract>>();

        // Fakes/stand-ins for services the production host would normally forward.
        options.ConfigureHostServices?.Invoke(builder.Services);

        WebApplication app = builder.Build();
        app.UseAntiforgery();
        app.MapStaticAssets();
        app.MapRazorComponents<DebugShellApp>().AddInteractiveServerRenderMode();
        app.MapPluginEndpoints<TContract>();
        app.MapPluginRazorComponents<TContract, DebugShellApp>().AddInteractiveServerRenderMode();
        app.MapPluginDebugSiteApi<TContract>(); // /_debug/reload, /_debug/info, /_debug/gc-check
        return app;
    }
}
```

`PluginDebugSiteLoader<TContract>` calls `LoadAsync(new PhysicalFileInfo(new FileInfo(path)))` inside `StartAsync` and **fails loudly** when it can't load the plugin. Two rules:

- If `context.Types.Count == 0`, log an error *and* show it on the shell page, e.g. "No public implementation of `IMyPlugin` found". Today that case fails silently.
- Never swallow exceptions. The debug site exists to surface errors.

### 2.3 Shell features worth building

- **`/_debug` dashboard:** plugin ID, ALC name, discovered `Types`, routable components (from `IPluginComponentAssemblies`), and mapped Minimal API routes (read from `EndpointDataSource`).
- **Layout stand-in:** `options.UseLayout<TLayout>()` so a host team can ship a "host chrome" RCL that plugin authors reference in Debug only. This lets them test layout against the real look.
- **Reload button:** `UnloadAsync` + `LoadAsync` exercises the unload paths.
- **GC check:** after unload, hold a `WeakReference` to the old ALC, force a GC, and report "collected ✅ / still rooted ❌". It gives plugin authors early warning of the leaks `TEST-03` is meant to catch.

## 3. MSBuild assets: the parts that are easy to get wrong

```xml
<!-- build/Mauren.Extensions.Plugins.Debugging.props -->
<Project>
  <PropertyGroup>
    <PluginDebugSiteEnabled Condition="'$(PluginDebugSiteEnabled)' == '' and '$(Configuration)' == 'Debug'">true</PluginDebugSiteEnabled>
    <PluginDebugSiteFile Condition="'$(PluginDebugSiteFile)' == ''">DebugSite.cs</PluginDebugSiteFile>
  </PropertyGroup>
  <PropertyGroup Condition="'$(PluginDebugSiteEnabled)' == 'true'">
    <OutputType>Exe</OutputType>
    <DefineConstants>$(DefineConstants);PLUGIN_DEBUG_SITE</DefineConstants>
  </PropertyGroup>
</Project>
```

```xml
<!-- build/Mauren.Extensions.Plugins.Debugging.targets -->
<Project>
  <!-- Top-level statements in a Library are error CS8805, so drop the entry file outside the debug site. -->
  <ItemGroup Condition="'$(PluginDebugSiteEnabled)' != 'true'">
    <Compile Remove="$(PluginDebugSiteFile)" />
  </ItemGroup>
  <!-- C4: strip the debug-site runtime closure from Release output (see 3.4). -->
  <Target Name="_PluginDebugSiteStripRuntimeAssets" AfterTargets="ResolvePackageAssets"
          Condition="'$(PluginDebugSiteEnabled)' != 'true'"> ... </Target>
</Project>
```

1. **`OutputType` must be set in `.props`, not `.targets`.** `Microsoft.NET.Sdk.BeforeCommon.targets` computes `_IsExecutable`, `UseAppHost`, and the runtimeconfig generation from `OutputType`, and NuGet's `.targets` are imported *after* it. The catch is that `.props` are imported *before* the csproj body, so a plugin that writes `<OutputType>Library</OutputType>` explicitly wins. Document that, or warn from a target.
2. **Use `build/`, not `buildTransitive/`.** `buildTransitive` would flip *every project that references the plugin*, including test projects and hosts, into an Exe. `PrivateAssets="all"` blocks that too, but don't depend on users adding it.
3. **Avoid a conditional `PackageReference` such as `Condition="'$(Configuration)'=='Debug'"`.** NuGet restore is configuration-agnostic in Visual Studio, and `project.assets.json` is shared across configurations. Keep the reference unconditional and do the gating inside the package.
4. **Release stripping.** Compile references in Release are harmless because nothing uses them. Runtime copy-local items from the Debugging package's closure would still land in `bin`/`publish`, so remove them from `RuntimeCopyLocalItems`. Don't strip any package the plugin references directly, e.g. Abstractions.
5. **Optional zero-code variant:** if `$(PluginDebugContract)` is set, the `.targets` write `obj/.../PluginDebugSite.g.cs` containing the one line, the same way the SDK generates `AssemblyInfo`. The plugin then contains no debug code at all.

## 4. Risks you must understand (and spike first)

> [!IMPORTANT]
> **The plugin assembly is loaded twice.** The exe copy lives in `AssemblyLoadContext.Default` and only runs `Main`. The real copy lives in the collectible ALC, loaded by `PluginLoadContextFactory.LoadFromAssemblyPath`. Consequences:
> - Their statics and `Type`s are *distinct*. The shell must never use `Assembly.GetEntryAssembly()` for discovery; it must use `IPluginComponentAssemblies` and `IPluginContext.Types`. `PluginContainerFactory` already scans only `Context.Assemblies`, which is good.
> - Contract type identity currently works *by accident* through `BUG-06`'s "share anything already loaded in Default" rule: `Main` touches `typeof(TContract)`. When `BUG-06` adds an explicit sharing policy, the debug site must add `typeof(TContract).Assembly` to the shared set.
> - Breakpoints bind in both copies, which is fine.

| Risk | What to verify in the spike |
|---|---|
| **Hot Reload into the ALC copy** | Edit a `.razor` file or method body while debugging and check that the *collectible* copy is updated, not just the inert Default copy. If it isn't, the reload button (rebuild, then `LoadAsync`) is the fallback. Note that the exe locks `bin`, so rebuilding while debugging needs a shadow-copy launch. |
| **Static web asset URLs** | An `Exe` is a "root" static-web-assets project. Its `wwwroot` is served at `/`, and scoped CSS is `{Asm}.styles.css`. As an RCL in production it gets `/_content/{Asm}/` and `{Asm}.bundle.scp.css`. Try `StaticWebAssetBasePath=_content/$(PackageId)` in the `.props`, and align with `FEAT-01`'s URL scheme so links behave the same in both. |
| **Missing host services** | Production hosts forward services (`ForwardHostService<T>`). The debug site needs `ConfigureHostServices` for fakes and should list unresolved `[Inject]`s on the dashboard. |
| **Environment** | Without a `launchSettings.json`, the environment is `Production`. The explicit `UseStaticWebAssets()` handles assets. Optionally set the environment to `Development` by default. |

## 5. Alternative (Approach B): external prebuilt host, zero code

The package ships a prebuilt host under `tools/`, and a launch profile runs `dotnet exec tools/host.dll --plugin $(TargetPath) --contract "Ns.IMyPlugin, Contracts"`. The host uses `MakeGenericMethod` to call `AddPluginLoader<T>` and the other registrations.

- **Pros:** best fidelity (only one copy of the plugin, which stays a library with no `OutputType` trick), `DevelopmentDependency=true` so nothing leaks, and zero lines of code.
- **Cons:** no compile-time `TContract` and no typed customization hook; F5 depends on an `Executable` launch profile (the IDE won't infer it); the bundled host's Mauren/ASP.NET versions can drift from the plugin's references; Hot Reload over an external launch is less reliable.

**Recommendation:** go with A, because it's what you described and it gives typed customization and native F5. If the double-load or static-asset spike fails badly, fall back to B.

## 6. Implementation plan

1. **Spike (½ day).** Build a sample RCL plugin with a hand-written conditional `OutputType` and inline host code. Check double-load behaviour, breakpoints, Hot Reload, and static-asset URLs, then decide between A and B.
2. **Package skeleton.** Create `src/Mauren.Extensions.Plugins.Debugging` (`Microsoft.NET.Sdk.Razor`, references Plugins, Hosting, and Endpoints), add `PluginDebugSiteOptions`, the builder extension, and the loader hosted service.
3. **Shell RCL.** Add `DebugShellApp`, `Routes` (wired to `IPluginComponentAssemblies.Changed`), `DebugLayout`, the `/_debug` dashboard, reload, and the GC check.
4. **MSBuild assets.** Add `build/*.props` and `*.targets`, packed with `<None Include="build\**" Pack="true" PackagePath="build\" />`. Inside the repo, the sample has to `<Import>` the props manually, because `ProjectReference` doesn't import package `build/` assets.
5. **Dogfood sample.** Add `samples/SamplePlugin` (page, Minimal API, hosted service) to the `.slnx`.
6. **Tests.**
   - `TestServer` integration: set `PluginAssemblyPath` to a `TestPluginCompiler` output. Then check: `GET /` serves the shell, the plugin `@page` returns 200, the plugin Minimal API returns 200, `POST /_debug/reload` yields a new context, and the old ALC is collected.
   - Diagnostics: a plugin with no `TContract` implementation shows the error on the shell.
   - Build tests (CI script): `dotnet build -c Debug` on the sample produces `SamplePlugin.runtimeconfig.json` and an apphost. `-c Release` produces neither, and no `Mauren.Extensions.Plugins.Debugging.dll` in `bin`/`publish`.
7. **Docs.** Write the package README and add a row to the root README's package table.

### Roadmap dependencies

- `ARCH-01`: final `Add*`/`Map*` names, and the overload that drops the `IConfiguration` parameter.
- `BUG-06`: the contract sharing policy.
- `FEAT-01`: plugin static asset URLs.
- `ARCH-04`: package boundary. The debug site depends on Endpoints, so a split changes its references.

Suggested ID: **`FEAT-05` (P2)**, scheduled after `FEAT-01`. The spike in step 1 can run any time.
