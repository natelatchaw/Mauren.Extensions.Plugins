// SPIKE: the hand-written equivalent of
//     await WebApplication.CreateBuilder(args).BuildPluginDebugSite<ISpikePlugin>().RunAsync();
// Compiled only in Debug (PLUGIN_DEBUG_SITE), because top-level statements in a Library are error CS8805.
#if PLUGIN_DEBUG_SITE
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Threading;
using System.Threading.Tasks;
using Mauren.Extensions.Plugins;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.FileProviders.Physical;
using Spike.Contracts;
using Spike.DebugShell;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

// Serve shell + plugin static web assets straight from the build output (bin/obj manifests), in any environment.
builder.WebHost.UseStaticWebAssets();

builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddPluginLoader<ISpikePlugin>(builder.Configuration);
builder.Services.AddPluginHostedServices<ISpikePlugin>();
builder.Services.AddPluginEndpoints<ISpikePlugin>();
builder.Services.AddPluginRazorComponents<ISpikePlugin>();

String pluginAssemblyName = typeof(Program).Assembly.GetName().Name!;
ShellOptions shellOptions = new() { Title = $"{pluginAssemblyName} (debug site)" };
// SPIKE: candidate scoped-CSS bundle URLs. App-root ("Exe") projects emit {Asm}.styles.css; RCLs (production) emit
// _content/{Asm}/{Asm}.bundle.scp.css. /_debug/assets reports which one actually resolves.
shellOptions.Stylesheets.Add($"{pluginAssemblyName}.styles.css");
shellOptions.Stylesheets.Add($"_content/{pluginAssemblyName}/{pluginAssemblyName}.bundle.scp.css");
builder.Services.AddSingleton(shellOptions);

WebApplication app = builder.Build();

app.UseStaticFiles();
app.UseAntiforgery();

app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.MapPluginEndpoints<ISpikePlugin>();
app.MapPluginRazorComponents<ISpikePlugin, App>().AddInteractiveServerRenderMode();

// The running executable IS the plugin's build output. This Default-ALC copy only runs Main; the loader loads a
// second, collectible copy of the same file, which is the one that should serve every plugin page and endpoint.
String pluginPath = typeof(Program).Assembly.Location;
IFileInfo pluginFile = new PhysicalFileInfo(new FileInfo(pluginPath));
IPluginLoader<ISpikePlugin> loader = app.Services.GetRequiredService<IPluginLoader<ISpikePlugin>>();
String pluginId = await loader.LoadAsync(pluginFile).ConfigureAwait(false);

app.MapGet("/_debug/info", (IPluginLoader<ISpikePlugin> pluginLoader) =>
{
    Assembly hostCopy = typeof(Program).Assembly;

    return Results.Ok(new
    {
        ContractLoadContext = AssemblyLoadContext.GetLoadContext(typeof(ISpikePlugin).Assembly)?.Name,
        // Every loaded copy of the plugin assembly, in AppDomain order (Blazor resolves interactive component
        // types by assembly *name*, so the first match here matters for the circuit).
        PluginAssemblyCopies = AppDomain.CurrentDomain.GetAssemblies()
            .Where((Assembly assembly) => assembly.GetName().Name == pluginAssemblyName)
            .Select((Assembly assembly) => new
            {
                LoadContext = AssemblyLoadContext.GetLoadContext(assembly)?.Name,
                IsCollectible = assembly.IsCollectible,
                IsHostCopy = ReferenceEquals(assembly, hostCopy)
            }),
        Plugins = pluginLoader.Plugins.Select((IPluginContext<ISpikePlugin> plugin) => new
        {
            plugin.Id,
            LoadContext = plugin.Context.Name,
            plugin.Context.IsCollectible,
            // Non-empty => the contract's type identity is shared between host and plugin.
            DiscoveredTypes = plugin.Types.Select((Type type) => type.FullName).ToArray(),
            Assemblies = plugin.Context.Assemblies.Select((Assembly assembly) => assembly.GetName().Name).ToArray()
        })
    });
});

app.MapGet("/_debug/assets", (IWebHostEnvironment environment) =>
{
    String[] candidates =
    [
        "_content/Spike.DebugShell/shell.css",
        $"_content/{pluginAssemblyName}/spike.svg",
        "spike.svg",
        $"{pluginAssemblyName}.styles.css",
        $"_content/{pluginAssemblyName}/{pluginAssemblyName}.bundle.scp.css",
        "_framework/blazor.web.js"
    ];

    return Results.Ok(candidates.Select((String path) => new
    {
        Path = path,
        ExistsInWebRoot = environment.WebRootFileProvider.GetFileInfo(path).Exists
    }));
});

app.MapPost("/_debug/reload", async (IPluginLoader<ISpikePlugin> pluginLoader, CancellationToken cancellationToken) =>
{
    WeakReference unloadedContext = await UnloadAsync(pluginLoader, pluginId, cancellationToken).ConfigureAwait(false);

    for (Int32 attempt = 0; attempt < 10 && unloadedContext.IsAlive; attempt++)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        await Task.Delay(100, cancellationToken).ConfigureAwait(false);
    }

    Boolean collected = !unloadedContext.IsAlive;
    String reloadedId = await pluginLoader.LoadAsync(pluginFile, cancellationToken).ConfigureAwait(false);

    return Results.Ok(new { PreviousContextCollected = collected, ReloadedId = reloadedId });
});

await app.RunAsync().ConfigureAwait(false);

// Kept out of the async lambda's state machine so no strong reference to the old context survives the unload.
[MethodImpl(MethodImplOptions.NoInlining)]
static WeakReference CaptureContext(IPluginLoader<ISpikePlugin> pluginLoader, String id) =>
    new(pluginLoader.Plugins.Single((IPluginContext<ISpikePlugin> plugin) => plugin.Id == id).Context);

static async Task<WeakReference> UnloadAsync(IPluginLoader<ISpikePlugin> pluginLoader, String id, CancellationToken cancellationToken)
{
    WeakReference contextReference = CaptureContext(pluginLoader, id);
    await pluginLoader.UnloadAsync(id, cancellationToken).ConfigureAwait(false);
    return contextReference;
}
#endif
