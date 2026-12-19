using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Mauren.Extensions.Plugins.AspNetCore;
using Mauren.Extensions.Plugins.Tests.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;

namespace Mauren.Extensions.Plugins.Tests;

[TestClass]
public sealed class InteractiveServerPluginTests
{
    private const String InteractivePluginTemplate = """
        using System;
        using Microsoft.AspNetCore.Components;
        using Microsoft.AspNetCore.Components.Rendering;
        using Microsoft.AspNetCore.Components.Web;
        using Microsoft.Extensions.DependencyInjection;
        using Mauren.Extensions.Plugins.Tests.Infrastructure;

        public sealed class InteractivePlugin : ITestPlugin
        {
            public string Name => "InteractivePlugin___VERSION__";
        }

        public enum PluginMode
        {
            Alpha,
            Beta
        }

        public sealed class PluginParamModel
        {
            public string Label { get; set; } = "__VERSION__";
        }

        public sealed class PluginSingletonService
        {
            public Guid InstanceId { get; } = Guid.NewGuid();
            public string Version => "__VERSION__";
        }

        public sealed class PluginScopedService
        {
            public string Version => "__VERSION__";
        }

        public static class Startup
        {
            public static void ConfigureServices(IServiceCollection services)
            {
                services.AddSingleton<PluginSingletonService>();
                services.AddScoped<PluginScopedService>();
            }
        }

        [Route("/interactive/page")]
        public sealed class InteractivePage : ComponentBase
        {
            [Inject]
            public PluginSingletonService Singleton { get; set; } = default!;

            [Inject]
            public PluginScopedService Scoped { get; set; } = default!;

            [Parameter]
            public PluginParamModel? ParamModel { get; set; }

            [Parameter]
            public PluginMode? Mode { get; set; }

            public void HandleClick(EventArgs args) { }

            protected override void BuildRenderTree(RenderTreeBuilder builder)
            {
                builder.OpenElement(0, "div");
                builder.AddAttribute(1, "data-version", Scoped.Version);
                builder.AddContent(2, $"{Singleton.InstanceId}|{Scoped.Version}");
                builder.CloseElement();
            }
        }

        __EXTRA_TYPES__
        """;

    [TestMethod]
    public async Task ColdStart_InteractiveServer_ResolvesPluginTypeAndSharesSingletonAcrossSsrAndCircuit()
    {
        String source = InteractivePluginTemplate
            .Replace("__VERSION__", "v1")
            .Replace("__EXTRA_TYPES__", "");

        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(source, assemblyName: "InteractiveColdStartPlugin");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        (WebApplication app, EndpointDataSource dataSource) = BlazorTestHarness.CreateBlazorWebApp(
            configureConventions: static (PluginRazorComponentsEndpointConventionBuilder c) => c.AddInteractiveServerRenderMode(),
            enableInteractiveServer: true);

        await using (app)
        {
            IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

            // 1. SSR render
            RouteEndpoint pageEndpoint = dataSource.Endpoints
                .OfType<RouteEndpoint>()
                .Single((RouteEndpoint e) => e.RoutePattern.RawText == "/interactive/page");

            (Int32 statusCode, String html) = await BlazorTestHarness.RenderEndpointAsync(
                app.Services,
                pageEndpoint,
                "/interactive/page");

            Assert.AreEqual(200, statusCode);
            StringAssert.Contains(html, "v1");

            // 2. Interactive Server resolution via RootTypeCache & ComponentParametersTypeCache
            Type? resolvedPageType = InvokeRootTypeCacheGetRootType(
                app.Services,
                "InteractiveColdStartPlugin",
                "InteractivePage");
            Assert.IsNotNull(resolvedPageType);

            Type? resolvedParamType = InvokeParametersTypeCacheGetParameterType(
                app.Services,
                "InteractiveColdStartPlugin",
                "PluginParamModel");
            Assert.IsNotNull(resolvedParamType);

            // 3. Activate in a circuit scope (no ambient PluginRequestServicesContext)
            IComponentPropertyActivator activator = app.Services.GetRequiredService<IComponentPropertyActivator>();
            await using AsyncServiceScope circuitScope = app.Services.CreateAsyncScope();

            IComponent component = (IComponent)Activator.CreateInstance(resolvedPageType)!;
            activator.GetActivator(resolvedPageType)(circuitScope.ServiceProvider, component);

            Object singleton = resolvedPageType.GetProperty("Singleton")!.GetValue(component)!;
            String singletonId = singleton.GetType().GetProperty("InstanceId")!.GetValue(singleton)!.ToString()!;
            StringAssert.Contains(html, singletonId);
        }
    }

    [TestMethod]
    public async Task UnloadAndReloadWithoutGc_ResolvesV2TypesAndServicesInsteadOfStaleV1()
    {
        String v1Source = InteractivePluginTemplate
            .Replace("__VERSION__", "v1")
            .Replace("__EXTRA_TYPES__", "");

        String v2Source = InteractivePluginTemplate
            .Replace("__VERSION__", "v2")
            .Replace("__EXTRA_TYPES__", """
                [Route("/interactive/v2only")]
                public sealed class V2OnlyPage : ComponentBase
                {
                    [Inject]
                    public PluginScopedService Scoped { get; set; } = default!;
                }
                """);

        using TestPluginWorkspace workspace = new();
        CompiledPlugin v1Compiled = workspace.CompilePlugin(
            v1Source,
            subdirectory: "ReloadV1",
            assemblyName: "InteractiveReloadPlugin");
        CompiledPlugin v2Compiled = workspace.CompilePlugin(
            v2Source,
            subdirectory: "ReloadV2",
            assemblyName: "InteractiveReloadPlugin");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        (WebApplication app, _) = BlazorTestHarness.CreateBlazorWebApp(
            configureLoader: static (PluginLoaderOptions o) => o.UseInMemoryLoading(loadSymbols: false),
            enableInteractiveServer: true);

        await using (app)
        {
            IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();

            // Load v1 and populate RootTypeCache
            await loader.LoadAsync(fileProvider.GetFileInfo(v1Compiled.RelativePath));
            IPluginContext<ITestPlugin> v1Context = loader.Plugins.Single();
            Assembly v1Assembly = v1Context.EntryAssembly;

            Type? v1Resolved = InvokeRootTypeCacheGetRootType(app.Services, "InteractiveReloadPlugin", "InteractivePage");
            Assert.AreSame(v1Assembly, v1Resolved?.Assembly);

            // Unload v1 and immediately load v2 WITHOUT forcing GC
            await loader.UnloadAsync(v1Context.Id);
            await loader.LoadAsync(fileProvider.GetFileInfo(v2Compiled.RelativePath));

            IPluginContext<ITestPlugin> v2Context = loader.Plugins.Single();
            Assembly v2Assembly = v2Context.EntryAssembly;
            Assert.AreNotSame(v1Assembly, v2Assembly);

            // RootTypeCache must resolve v2's InteractivePage and V2OnlyPage (not stale v1)
            Type? v2Resolved = InvokeRootTypeCacheGetRootType(app.Services, "InteractiveReloadPlugin", "InteractivePage");
            Assert.IsNotNull(v2Resolved);
            Assert.AreSame(v2Assembly, v2Resolved.Assembly);

            Type? v2OnlyResolved = InvokeRootTypeCacheGetRootType(app.Services, "InteractiveReloadPlugin", "V2OnlyPage");
            Assert.IsNotNull(v2OnlyResolved);
            Assert.AreSame(v2Assembly, v2OnlyResolved.Assembly);

            // Property activation on v2Resolved must use v2's plugin provider
            IComponentPropertyActivator activator = app.Services.GetRequiredService<IComponentPropertyActivator>();
            await using AsyncServiceScope circuitScope = app.Services.CreateAsyncScope();

            IComponent component = (IComponent)Activator.CreateInstance(v2Resolved)!;
            activator.GetActivator(v2Resolved)(circuitScope.ServiceProvider, component);

            Object scoped = v2Resolved.GetProperty("Scoped")!.GetValue(component)!;
            String version = (String)scoped.GetType().GetProperty("Version")!.GetValue(scoped)!;
            Assert.AreEqual("v2", version);
        }
    }

    [TestMethod]
    public async Task InteractiveCaches_AfterUnload_AreEvictedAndAlcIsCollected()
    {
        String source = InteractivePluginTemplate
            .Replace("__VERSION__", "gc")
            .Replace("__EXTRA_TYPES__", "");

        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(source, assemblyName: "InteractiveGcPlugin");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        WeakReference alcRef;
        {
            (WebApplication app, _) = BlazorTestHarness.CreateBlazorWebApp(
                configureLoader: static (PluginLoaderOptions o) => o.UseInMemoryLoading(loadSymbols: false),
                enableInteractiveServer: true);

            await using (app)
            {
                IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
                alcRef = await PopulateInteractiveCachesAndUnloadAsync(
                    app.Services,
                    loader,
                    fileProvider.GetFileInfo(compiled.RelativePath));

                AssertCacheHasNoEntriesForAssembly(
                    app.Services,
                    typeof(CircuitOptions).Assembly,
                    "Microsoft.AspNetCore.Components.RootTypeCache",
                    "_typeToKeyLookUp",
                    "InteractiveGcPlugin");

                AssertCacheHasNoEntriesForAssembly(
                    app.Services,
                    typeof(CircuitOptions).Assembly,
                    "Microsoft.AspNetCore.Components.ComponentParametersTypeCache",
                    "_typeToKeyLookUp",
                    "InteractiveGcPlugin");

                AssertStaticCacheHasNoEntriesForAssembly(
                    typeof(ComponentBase).Assembly,
                    "Microsoft.AspNetCore.Components.RenderTree.EventArgsTypeCache",
                    "Cache",
                    "InteractiveGcPlugin");

                AssertStaticCacheHasNoEntriesForAssembly(
                    typeof(ComponentBase).Assembly,
                    "Microsoft.AspNetCore.Components.BindConverter+FormatterDelegateCache",
                    "_cache",
                    "InteractiveGcPlugin");
            }
        }

        await AssertCollectedAsync(alcRef, "Interactive Server plugin ALC should be collected after unload.");
    }

    [TestMethod]
    public void AddPluginServices_MultipleCalls_RegistersSingleNonWrappedPluginComponentPropertyActivator()
    {
        ServiceCollection services = new();
        services.AddLogging();
        services.AddPluginLoader<ITestPlugin>(_ => { });
        services.AddPluginEndpoints<ITestPlugin>();
        services.AddPluginRazorComponents<ITestPlugin>();
        services.AddPluginStaticAssets<ITestPlugin>();
        services.EnsurePluginComponentPropertyActivator();

        using ServiceProvider provider = services.BuildServiceProvider();
        IComponentPropertyActivator activator = provider.GetRequiredService<IComponentPropertyActivator>();

        Assert.AreEqual("PluginComponentPropertyActivator", activator.GetType().Name);
        FieldInfo? innerField = activator.GetType().GetField("_inner", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.IsNotNull(innerField);
        Assert.IsNull(innerField.GetValue(activator), "PluginComponentPropertyActivator must not double-wrap itself.");

        // Also verify wrapping a custom host activator only wraps once
        ServiceCollection customServices = new();
        customServices.AddLogging();
        BlazorTestHarness.RecordingComponentPropertyActivator customActivator = new();
        customServices.AddSingleton<IComponentPropertyActivator>(customActivator);
        customServices.AddPluginLoader<ITestPlugin>(_ => { });
        customServices.AddPluginEndpoints<ITestPlugin>();
        customServices.AddPluginRazorComponents<ITestPlugin>();
        customServices.EnsurePluginComponentPropertyActivator();

        using ServiceProvider customProvider = customServices.BuildServiceProvider();
        IComponentPropertyActivator wrapped = customProvider.GetRequiredService<IComponentPropertyActivator>();
        Assert.AreSame(customActivator, innerField.GetValue(wrapped));
    }

    [TestMethod]
    public async Task LazilyLoadedSecondaryAssembly_ResolvesPluginProviderInCircuitAndEvictsOnUnload()
    {
        const String secondarySource = """
            using Microsoft.AspNetCore.Components;

            public sealed class SecondaryWidget : ComponentBase
            {
                [Inject]
                public PrimaryService Service { get; set; } = default!;
            }
            """;

        const String primarySource = """
            using System;
            using System.IO;
            using System.Reflection;
            using System.Runtime.Loader;
            using Microsoft.AspNetCore.Components;
            using Microsoft.Extensions.DependencyInjection;
            using Mauren.Extensions.Plugins.Tests.Infrastructure;

            public sealed class PrimaryPlugin : ITestPlugin
            {
                public string Name => "PrimaryPlugin";
            }

            public sealed class PrimaryService
            {
                public string Value => "FromPrimaryPlugin";
            }

            public static class Startup
            {
                public static void ConfigureServices(IServiceCollection services)
                {
                    services.AddSingleton<PrimaryService>();
                }
            }

            public static class SecondaryLoader
            {
                public static Type LoadWidgetType(string dllPath)
                {
                    AssemblyLoadContext alc = AssemblyLoadContext.GetLoadContext(typeof(SecondaryLoader).Assembly)!;
                    Assembly secondary = alc.LoadFromAssemblyPath(dllPath);
                    return secondary.GetType("SecondaryWidget", throwOnError: true)!;
                }
            }
            """;

        using TestPluginWorkspace workspace = new();
        CompiledPlugin primary = workspace.CompilePlugin(
            primarySource,
            subdirectory: "LazySecondary",
            assemblyName: "PrimaryLazyPlugin");
        String primaryDllPath = Path.Combine(workspace.RootPath, primary.RelativePath);
        String secondaryDllPath = Path.Combine(
            Path.GetDirectoryName(primaryDllPath)!,
            "SecondaryWidgets.dll");
        TestPluginWorkspace.CompileToPath(
            secondarySource,
            "SecondaryWidgets",
            secondaryDllPath,
            extraReferencePaths: [primaryDllPath]);

        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        WeakReference alcRef;
        {
            (WebApplication app, _) = BlazorTestHarness.CreateBlazorWebApp(enableInteractiveServer: true);

            await using (app)
            {
                IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
                await loader.LoadAsync(fileProvider.GetFileInfo(primary.RelativePath));

                alcRef = await LoadSecondaryWidgetActivateAndUnloadAsync(
                    app.Services,
                    loader,
                    secondaryDllPath);

                AssertStaticCacheHasNoEntriesForAssembly(
                    typeof(ComponentBase).Assembly,
                    "Microsoft.AspNetCore.Components.DefaultComponentActivator",
                    "_cachedComponentTypeInfo",
                    "SecondaryWidgets");
            }
        }

        await AssertCollectedAsync(alcRef, "Plugin ALC with lazily loaded secondary assembly should be collected.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> PopulateInteractiveCachesAndUnloadAsync(
        IServiceProvider hostServices,
        IPluginLoader<ITestPlugin> loader,
        IFileInfo pluginFile)
    {
        await loader.LoadAsync(pluginFile);
        IPluginContext<ITestPlugin> context = loader.Plugins.Single();
        WeakReference alcRef = new(context.Context);

        Assembly pluginAsm = context.EntryAssembly;
        Type pageType = pluginAsm.GetType("InteractivePage", throwOnError: true)!;
        Type enumType = pluginAsm.GetType("PluginMode", throwOnError: true)!;

        // Populate RootTypeCache & ComponentParametersTypeCache
        InvokeRootTypeCacheGetRootType(hostServices, "InteractiveGcPlugin", "InteractivePage");
        InvokeParametersTypeCacheGetParameterType(hostServices, "InteractiveGcPlugin", "PluginParamModel");

        // Populate EventArgsTypeCache
        MethodInfo handleClick = pageType.GetMethod("HandleClick")!;
        Type? eventArgsCacheType = typeof(ComponentBase).Assembly.GetType("Microsoft.AspNetCore.Components.RenderTree.EventArgsTypeCache");
        MethodInfo? getEventArgsType = eventArgsCacheType?.GetMethod("GetEventArgsType", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
        getEventArgsType?.Invoke(null, [handleClick]);

        // Populate BindConverter+FormatterDelegateCache for enum, Nullable<enum>, and enum[]
        MethodInfo formatValueMethod = typeof(BindConverter)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .First((MethodInfo m) => m.Name == nameof(BindConverter.FormatValue) &&
                                     m.IsGenericMethodDefinition &&
                                     m.GetParameters().Length == 2);

        Object enumVal = Enum.ToObject(enumType, 1);
        formatValueMethod.MakeGenericMethod(enumType).Invoke(null, [enumVal, null]);

        Type nullableEnumType = typeof(Nullable<>).MakeGenericType(enumType);
        Object? nullableVal = Activator.CreateInstance(nullableEnumType, enumVal);
        formatValueMethod.MakeGenericMethod(nullableEnumType).Invoke(null, [nullableVal, null]);

        Type enumArrayType = enumType.MakeArrayType();
        Array enumArray = Array.CreateInstance(enumType, 1);
        enumArray.SetValue(enumVal, 0);
        formatValueMethod.MakeGenericMethod(enumArrayType).Invoke(null, [enumArray, null]);

        // Activate component in circuit scope then dispose scope
        IComponentPropertyActivator activator = hostServices.GetRequiredService<IComponentPropertyActivator>();
        await using (AsyncServiceScope circuitScope = hostServices.CreateAsyncScope())
        {
            IComponent component = (IComponent)Activator.CreateInstance(pageType)!;
            activator.GetActivator(pageType)(circuitScope.ServiceProvider, component);
        }

        await loader.UnloadAsync(context.Id);
        return alcRef;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> LoadSecondaryWidgetActivateAndUnloadAsync(
        IServiceProvider hostServices,
        IPluginLoader<ITestPlugin> loader,
        String secondaryDllPath)
    {
        IPluginContext<ITestPlugin> context = loader.Plugins.Single();
        WeakReference alcRef = new(context.Context);

        // Lazily load secondary assembly AFTER OnLoadedAsync has already run
        Type loaderType = context.EntryAssembly.GetType("SecondaryLoader", throwOnError: true)!;
        Type widgetType = (Type)loaderType.GetMethod("LoadWidgetType")!.Invoke(null, [secondaryDllPath])!;

        // Verify IComponentPropertyActivator resolves PrimaryService for the lazily loaded secondary assembly in a circuit scope
        IComponentPropertyActivator activator = hostServices.GetRequiredService<IComponentPropertyActivator>();
        await using (AsyncServiceScope circuitScope = hostServices.CreateAsyncScope())
        {
            IComponent widget = (IComponent)Activator.CreateInstance(widgetType)!;
            activator.GetActivator(widgetType)(circuitScope.ServiceProvider, widget);

            Object injectedService = widgetType.GetProperty("Service")!.GetValue(widget)!;
            Assert.AreEqual("FromPrimaryPlugin", injectedService.GetType().GetProperty("Value")!.GetValue(injectedService));
        }

        // Populate DefaultComponentActivator cache on the secondary widget type
        Type defaultActivatorType = typeof(ComponentBase).Assembly.GetType(
            "Microsoft.AspNetCore.Components.DefaultComponentActivator",
            throwOnError: true)!;
        IComponentActivator defaultActivator = (IComponentActivator)ActivatorUtilities.CreateInstance(
            hostServices,
            defaultActivatorType);
        _ = defaultActivator.CreateInstance(widgetType);

        await loader.UnloadAsync(context.Id);
        return alcRef;
    }

    private static Type? InvokeRootTypeCacheGetRootType(IServiceProvider services, String assemblyName, String typeName)
    {
        Type cacheType = typeof(CircuitOptions).Assembly.GetType("Microsoft.AspNetCore.Components.RootTypeCache", throwOnError: true)!;
        Object cache = services.GetRequiredService(cacheType);
        MethodInfo method = cacheType.GetMethod("GetRootType", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)!;
        return (Type?)method.Invoke(cache, [assemblyName, typeName]);
    }

    private static Type? InvokeParametersTypeCacheGetParameterType(IServiceProvider services, String assemblyName, String typeName)
    {
        Type cacheType = typeof(CircuitOptions).Assembly.GetType("Microsoft.AspNetCore.Components.ComponentParametersTypeCache", throwOnError: true)!;
        Object cache = services.GetRequiredService(cacheType);
        MethodInfo method = cacheType.GetMethod("GetParameterType", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)!;
        return (Type?)method.Invoke(cache, [assemblyName, typeName]);
    }

    private static void AssertCacheHasNoEntriesForAssembly(
        IServiceProvider services,
        Assembly cacheAssembly,
        String cacheTypeName,
        String fieldName,
        String targetAssemblyName)
    {
        Type cacheType = cacheAssembly.GetType(cacheTypeName, throwOnError: true)!;
        Object cache = services.GetRequiredService(cacheType);
        FieldInfo field = cacheType.GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance)!;
        IDictionary dictionary = (IDictionary)field.GetValue(cache)!;

        AssertDictionaryHasNoReferences(dictionary, targetAssemblyName, $"{cacheTypeName}.{fieldName}");
    }

    private static void AssertStaticCacheHasNoEntriesForAssembly(
        Assembly cacheAssembly,
        String cacheTypeName,
        String fieldName,
        String targetAssemblyName)
    {
        Type cacheType = cacheAssembly.GetType(cacheTypeName, throwOnError: true)!;
        FieldInfo field = cacheType.GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static)!;
        IDictionary dictionary = (IDictionary)field.GetValue(null)!;

        AssertDictionaryHasNoReferences(dictionary, targetAssemblyName, $"{cacheTypeName}.{fieldName}");
    }

    private static void AssertDictionaryHasNoReferences(IDictionary dictionary, String targetAssemblyName, String cacheLabel)
    {
        foreach (DictionaryEntry entry in dictionary)
        {
            if (entry.Key is Type kt && TypeReferencesAssemblyName(kt, targetAssemblyName))
            {
                Assert.Fail($"Cache '{cacheLabel}' still retains key Type '{kt.FullName}' from '{targetAssemblyName}'.");
            }

            if (entry.Key is MethodInfo km && km.DeclaringType is not null && TypeReferencesAssemblyName(km.DeclaringType, targetAssemblyName))
            {
                Assert.Fail($"Cache '{cacheLabel}' still retains key MethodInfo '{km.DeclaringType.FullName}.{km.Name}' from '{targetAssemblyName}'.");
            }

            if (entry.Value is Type vt && TypeReferencesAssemblyName(vt, targetAssemblyName))
            {
                Assert.Fail($"Cache '{cacheLabel}' still retains value Type '{vt.FullName}' from '{targetAssemblyName}'.");
            }
        }
    }

    private static Boolean TypeReferencesAssemblyName(Type type, String targetAssemblyName)
    {
        if (String.Equals(type.Assembly.GetName().Name, targetAssemblyName, StringComparison.Ordinal))
        {
            return true;
        }

        if (type.HasElementType && type.GetElementType() is { } elem && TypeReferencesAssemblyName(elem, targetAssemblyName))
        {
            return true;
        }

        if (type.IsGenericType)
        {
            foreach (Type arg in type.GetGenericArguments())
            {
                if (TypeReferencesAssemblyName(arg, targetAssemblyName))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static async Task AssertCollectedAsync(WeakReference alcRef, String message)
    {
        for (Int32 attempt = 0; attempt < 20 && alcRef.IsAlive; attempt++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            await Task.Delay(10);
        }

        Assert.IsFalse(alcRef.IsAlive, message);
    }
}
