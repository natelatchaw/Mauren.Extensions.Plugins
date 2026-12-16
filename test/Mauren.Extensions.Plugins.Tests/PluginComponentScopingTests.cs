using System.Reflection;
using System.Runtime.CompilerServices;
using Mauren.Extensions.Plugins.Tests.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;

namespace Mauren.Extensions.Plugins.Tests;

[TestClass]
public sealed class PluginComponentScopingTests
{
    [TestMethod]
    public async Task AddPluginRazorComponents_DecoratesExistingHostComponentPropertyActivatorWithoutDoubleWrapping()
    {
        BlazorTestHarness.RecordingComponentPropertyActivator customActivator = new();

        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(BlazorTestHarness.RazorComponentPluginSource);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        (WebApplication app, EndpointDataSource dataSource) = BlazorTestHarness.CreateBlazorWebApp(
            configureServices: (IServiceCollection services) =>
            {
                services.AddSingleton<IComponentPropertyActivator>(customActivator);
                services.AddPluginLoader<ISecondaryTestPlugin>(new ConfigurationBuilder().Build());
                services.AddPluginRazorComponents<ISecondaryTestPlugin>();
            });

        await using (app)
        {
            IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

            RouteEndpoint pageEndpoint = dataSource.Endpoints
                .OfType<RouteEndpoint>()
                .Single((RouteEndpoint e) => e.RoutePattern.RawText == "/plugin/page");

            await BlazorTestHarness.RenderEndpointAsync(app.Services, pageEndpoint, "/plugin/page");

            Assert.IsGreaterThan(0, customActivator.InvocationCount, "Expected decorated host IComponentPropertyActivator to be invoked.");
            Assert.IsTrue(customActivator.SawPluginService, "Expected decorated activator to receive the composite host/plugin service provider.");
        }
    }

    [TestMethod]
    public async Task ComponentPropertyActivator_WithoutAmbientHttpRequest_ResolvesPluginAndHostServicesPerScopeAndDisposesWithScope()
    {
        const String interactiveCircuitPluginSource = """
            using System;
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Components;
            using Microsoft.Extensions.DependencyInjection;
            using Mauren.Extensions.Plugins.Tests.Infrastructure;

            public sealed class CircuitPlugin : ITestPlugin
            {
                public string Name => "CircuitPlugin";
            }

            public sealed class PluginCircuitState(TestEventRecorder recorder) : IAsyncDisposable
            {
                public int InstanceId { get; } = recorder.NextCounter();

                public ValueTask DisposeAsync()
                {
                    recorder.Record($"Disposed:{InstanceId}");
                    return ValueTask.CompletedTask;
                }
            }

            public sealed class Startup
            {
                public void ConfigureServices(IServiceCollection services)
                {
                    services.AddScoped<PluginCircuitState>();
                    services.AddKeyedSingleton<string>("circuit-key", "CircuitKeyedValue");
                }
            }

            [Route("/circuit/page")]
            public sealed class InteractivePluginPage : ComponentBase
            {
                [Inject]
                public PluginCircuitState State { get; set; } = default!;

                [Inject(Key = "circuit-key")]
                public string KeyedBanner { get; set; } = default!;

                [Inject]
                public HostOnlyService HostService { get; set; } = default!;

                public string Describe() => $"{State.InstanceId}|{KeyedBanner}|{HostService.Value}";
            }

            public sealed class InteractiveChildWidget : ComponentBase
            {
                [Inject]
                public PluginCircuitState State { get; set; } = default!;

                public int StateId => State.InstanceId;
            }
            """;

        TestEventRecorder recorder = new();
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(interactiveCircuitPluginSource, assemblyName: "InteractiveCircuitPlugin");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        (WebApplication app, _) = BlazorTestHarness.CreateBlazorWebApp(
            configureServices: (IServiceCollection services) => services.AddSingleton(recorder),
            configureLoader: (PluginLoaderOptions options) => options.ForwardHostService<TestEventRecorder>());

        await using (app)
        {
            IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

            IPluginContext<ITestPlugin> pluginContext = loader.Plugins.Single();
            Assembly pluginAssembly = pluginContext.Context.Assemblies.Single((Assembly a) => a.GetName().Name == "InteractiveCircuitPlugin");
            Type pageType = pluginAssembly.GetType("InteractivePluginPage", throwOnError: true)!;
            Type widgetType = pluginAssembly.GetType("InteractiveChildWidget", throwOnError: true)!;

            IComponentPropertyActivator activator = app.Services.GetRequiredService<IComponentPropertyActivator>();

            AsyncServiceScope circuitScope1 = app.Services.CreateAsyncScope();
            AsyncServiceScope circuitScope2 = app.Services.CreateAsyncScope();

            Int32 circuit1StateId;
            Int32 circuit2StateId;

            try
            {
                IComponent page1 = (IComponent)Activator.CreateInstance(pageType)!;
                IComponent widget1 = (IComponent)Activator.CreateInstance(widgetType)!;
                activator.GetActivator(pageType)(circuitScope1.ServiceProvider, page1);
                activator.GetActivator(widgetType)(circuitScope1.ServiceProvider, widget1);

                String page1Summary = (String)pageType.GetMethod("Describe")!.Invoke(page1, null)!;
                Int32 widget1StateId = (Int32)widgetType.GetProperty("StateId")!.GetValue(widget1)!;
                circuit1StateId = widget1StateId;

                Assert.AreEqual($"{circuit1StateId}|CircuitKeyedValue|host-blazor-svc", page1Summary);

                IComponent page2 = (IComponent)Activator.CreateInstance(pageType)!;
                activator.GetActivator(pageType)(circuitScope2.ServiceProvider, page2);

                String page2Summary = (String)pageType.GetMethod("Describe")!.Invoke(page2, null)!;
                circuit2StateId = Int32.Parse(page2Summary.Split('|')[0], System.Globalization.CultureInfo.InvariantCulture);
                Assert.AreNotEqual(circuit1StateId, circuit2StateId);
                Assert.AreEqual($"{circuit2StateId}|CircuitKeyedValue|host-blazor-svc", page2Summary);

                await circuitScope1.DisposeAsync();
                CollectionAssert.Contains(recorder.Events.ToList(), $"Disposed:{circuit1StateId}");
                CollectionAssert.DoesNotContain(recorder.Events.ToList(), $"Disposed:{circuit2StateId}");
            }
            finally
            {
                await circuitScope1.DisposeAsync();
                await circuitScope2.DisposeAsync();
            }

            CollectionAssert.Contains(recorder.Events.ToList(), $"Disposed:{circuit2StateId}");
        }
    }

    [TestMethod]
    public async Task PluginComponentScopeCache_UnloadingPluginWhileCircuitOpen_EvictsAndDisposesOnlyUnloadedPluginScopeOnce()
    {
        const String evictablePluginASource = """
            using System;
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Components;
            using Microsoft.Extensions.DependencyInjection;
            using Mauren.Extensions.Plugins.Tests.Infrastructure;

            public sealed class EvictablePluginA : ITestPlugin
            {
                public string Name => "EvictablePluginA";
            }

            public sealed class PluginAScopedState(TestEventRecorder recorder) : IAsyncDisposable
            {
                public ValueTask DisposeAsync()
                {
                    recorder.Record("PluginAScopeDisposed");
                    return ValueTask.CompletedTask;
                }
            }

            public sealed class Startup
            {
                public void ConfigureServices(IServiceCollection services)
                {
                    services.AddScoped<PluginAScopedState>();
                }
            }

            public sealed class PluginAWidget : ComponentBase
            {
                [Inject]
                public PluginAScopedState State { get; set; } = default!;
            }
            """;

        const String evictablePluginBSource = """
            using System;
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Components;
            using Microsoft.Extensions.DependencyInjection;
            using Mauren.Extensions.Plugins.Tests.Infrastructure;

            public sealed class EvictablePluginB : ITestPlugin
            {
                public string Name => "EvictablePluginB";
            }

            public sealed class PluginBScopedState(TestEventRecorder recorder) : IAsyncDisposable
            {
                public ValueTask DisposeAsync()
                {
                    recorder.Record("PluginBScopeDisposed");
                    return ValueTask.CompletedTask;
                }
            }

            public sealed class Startup
            {
                public void ConfigureServices(IServiceCollection services)
                {
                    services.AddScoped<PluginBScopedState>();
                }
            }

            public sealed class PluginBWidget : ComponentBase
            {
                [Inject]
                public PluginBScopedState State { get; set; } = default!;
            }
            """;

        TestEventRecorder recorder = new();
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiledA = workspace.CompilePlugin(evictablePluginASource, subdirectory: "EvictA", assemblyName: "EvictPluginA");
        CompiledPlugin compiledB = workspace.CompilePlugin(evictablePluginBSource, subdirectory: "EvictB", assemblyName: "EvictPluginB");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        (WebApplication app, _) = BlazorTestHarness.CreateBlazorWebApp(
            configureServices: (IServiceCollection services) => services.AddSingleton(recorder),
            configureLoader: (PluginLoaderOptions options) => options.ForwardHostService<TestEventRecorder>());

        await using (app)
        {
            IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            String idA = await loader.LoadAsync(fileProvider.GetFileInfo(compiledA.RelativePath));
            await loader.LoadAsync(fileProvider.GetFileInfo(compiledB.RelativePath));

            Assembly assemblyA = loader.Plugins.SelectMany((IPluginContext<ITestPlugin> p) => p.Context.Assemblies).Single((Assembly a) => a.GetName().Name == "EvictPluginA");
            Assembly assemblyB = loader.Plugins.SelectMany((IPluginContext<ITestPlugin> p) => p.Context.Assemblies).Single((Assembly a) => a.GetName().Name == "EvictPluginB");
            Type widgetAType = assemblyA.GetType("PluginAWidget", throwOnError: true)!;
            Type widgetBType = assemblyB.GetType("PluginBWidget", throwOnError: true)!;

            IComponentPropertyActivator activator = app.Services.GetRequiredService<IComponentPropertyActivator>();

            await using (AsyncServiceScope circuitScope = app.Services.CreateAsyncScope())
            {
                IComponent widgetA = (IComponent)Activator.CreateInstance(widgetAType)!;
                IComponent widgetB = (IComponent)Activator.CreateInstance(widgetBType)!;
                activator.GetActivator(widgetAType)(circuitScope.ServiceProvider, widgetA);
                activator.GetActivator(widgetBType)(circuitScope.ServiceProvider, widgetB);

                Assert.AreEqual(0, recorder.Events.Count);

                await loader.UnloadAsync(idA);

                Assert.AreEqual(1, recorder.Events.Count((String e) => e == "PluginAScopeDisposed"),
                    "Expected Plugin A's cached circuit scope to be proactively disposed during UnloadAsync.");
                Assert.AreEqual(0, recorder.Events.Count((String e) => e == "PluginBScopeDisposed"),
                    "Unloading Plugin A must NOT evict Plugin B's cached circuit scope.");
            }

            Assert.AreEqual(1, recorder.Events.Count((String e) => e == "PluginAScopeDisposed"));
            Assert.AreEqual(1, recorder.Events.Count((String e) => e == "PluginBScopeDisposed"));
        }
    }

    [TestMethod]
    public async Task HostPage_RenderingNonRoutablePluginWidget_WorksWithAddPluginRazorComponentsAlone()
    {
        const String widgetPluginSource = """
            using System;
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Components;
            using Microsoft.AspNetCore.Components.Rendering;
            using Microsoft.Extensions.DependencyInjection;
            using Mauren.Extensions.Plugins.Tests.Infrastructure;

            public sealed class WidgetPlugin : ITestPlugin
            {
                public string Name => "WidgetPlugin";
            }

            public sealed class WidgetService(TestEventRecorder recorder) : IAsyncDisposable
            {
                public string Text => "FromPluginWidgetService";

                public ValueTask DisposeAsync()
                {
                    recorder.Record("WidgetScopeDisposed");
                    return ValueTask.CompletedTask;
                }
            }

            public sealed class Startup
            {
                public void ConfigureServices(IServiceCollection services)
                {
                    services.AddScoped<WidgetService>();
                }
            }

            public sealed class DashboardWidget : ComponentBase
            {
                [Inject]
                private WidgetService WidgetSvc { get; set; } = default!;

                [Inject]
                private HostOnlyService HostSvc { get; set; } = default!;

                protected override void BuildRenderTree(RenderTreeBuilder builder)
                {
                    builder.OpenElement(0, "span");
                    builder.AddContent(1, $"{WidgetSvc.Text}|{HostSvc.Value}");
                    builder.CloseElement();
                }
            }
            """;

        TestEventRecorder recorder = new();
        PluginWidgetHolder holder = new();
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(widgetPluginSource, assemblyName: "HostRenderedWidgetPlugin");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Services.AddRazorComponents();
        builder.Services.AddScoped((IServiceProvider _) => new HostOnlyService("host-blazor-svc"));
        builder.Services.AddSingleton(recorder);
        builder.Services.AddSingleton(holder);
        builder.Services.AddPluginLoader<ITestPlugin>(builder.Configuration,
            (PluginLoaderOptions options) => options.ForwardHostService<TestEventRecorder>());
        builder.Services.AddPluginRazorComponents<ITestPlugin>();

        await using WebApplication app = builder.Build();
        app.MapRazorComponents<TestRouterApp>();

        IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
        await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

        Assembly pluginAssembly = loader.Plugins.Single().Context.Assemblies
            .Single((Assembly a) => a.GetName().Name == "HostRenderedWidgetPlugin");
        holder.WidgetType = pluginAssembly.GetType("DashboardWidget", throwOnError: true)!;

        RouteEndpoint hostEndpoint = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany((EndpointDataSource ds) => ds.Endpoints)
            .OfType<RouteEndpoint>()
            .Single((RouteEndpoint e) => e.RoutePattern.RawText == "/host-widget-page");

        (Int32 statusCode, String html) = await BlazorTestHarness.RenderEndpointAsync(app.Services, hostEndpoint, "/host-widget-page");

        Assert.AreEqual(200, statusCode);
        StringAssert.Contains(html, "host-widget-host");
        StringAssert.Contains(html, "FromPluginWidgetService|host-blazor-svc");
        CollectionAssert.Contains(recorder.Events.ToList(), "WidgetScopeDisposed");
    }

    [TestMethod]
    public async Task CrossPluginChildComponent_RenderedInsideAnotherPluginPage_ResolvesEachPluginsOwnServices()
    {
        const String pluginASource = """
            using Microsoft.AspNetCore.Components;
            using Microsoft.AspNetCore.Components.Rendering;
            using Microsoft.Extensions.DependencyInjection;
            using Mauren.Extensions.Plugins.Tests.Infrastructure;

            public sealed class PluginA : ITestPlugin
            {
                public string Name => "PluginA";
            }

            public sealed class PluginAService
            {
                public string Label => "ServiceFromPluginA";
            }

            public sealed class Startup
            {
                public void ConfigureServices(IServiceCollection services)
                {
                    services.AddScoped<PluginAService>();
                }
            }

            [Route("/plugin-a/composite")]
            public sealed class PluginAPage : ComponentBase
            {
                [Inject]
                private PluginAService ServiceA { get; set; } = default!;

                [Inject]
                private PluginWidgetHolder Holder { get; set; } = default!;

                protected override void BuildRenderTree(RenderTreeBuilder builder)
                {
                    builder.OpenElement(0, "div");
                    builder.AddContent(1, ServiceA.Label);
                    if (Holder.WidgetType is not null)
                    {
                        builder.OpenComponent(2, Holder.WidgetType);
                        builder.CloseComponent();
                    }
                    builder.CloseElement();
                }
            }
            """;

        const String pluginBSource = """
            using Microsoft.AspNetCore.Components;
            using Microsoft.AspNetCore.Components.Rendering;
            using Microsoft.Extensions.DependencyInjection;
            using Mauren.Extensions.Plugins.Tests.Infrastructure;

            public sealed class PluginB : ITestPlugin
            {
                public string Name => "PluginB";
            }

            public sealed class PluginBService
            {
                public string Label => "ServiceFromPluginB";
            }

            public sealed class Startup
            {
                public void ConfigureServices(IServiceCollection services)
                {
                    services.AddScoped<PluginBService>();
                }
            }

            public sealed class PluginBWidget : ComponentBase
            {
                [Inject]
                private PluginBService ServiceB { get; set; } = default!;

                protected override void BuildRenderTree(RenderTreeBuilder builder)
                {
                    builder.OpenElement(0, "em");
                    builder.AddContent(1, ServiceB.Label);
                    builder.CloseElement();
                }
            }
            """;

        PluginWidgetHolder holder = new();
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiledA = workspace.CompilePlugin(pluginASource, assemblyName: "CrossPluginA");
        CompiledPlugin compiledB = workspace.CompilePlugin(pluginBSource, assemblyName: "CrossPluginB");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        (WebApplication app, EndpointDataSource dataSource) = BlazorTestHarness.CreateBlazorWebApp(
            configureServices: (IServiceCollection services) => services.AddSingleton(holder));

        await using (app)
        {
            IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            await loader.LoadAsync(fileProvider.GetFileInfo(compiledA.RelativePath));
            await loader.LoadAsync(fileProvider.GetFileInfo(compiledB.RelativePath));

            Assembly pluginBAssembly = loader.Plugins
                .SelectMany((IPluginContext<ITestPlugin> p) => p.Context.Assemblies)
                .Single((Assembly a) => a.GetName().Name == "CrossPluginB");
            holder.WidgetType = pluginBAssembly.GetType("PluginBWidget", throwOnError: true)!;

            RouteEndpoint pluginAPageEndpoint = dataSource.Endpoints
                .OfType<RouteEndpoint>()
                .Single((RouteEndpoint e) => e.RoutePattern.RawText == "/plugin-a/composite");

            (Int32 statusCode, String html) = await BlazorTestHarness.RenderEndpointAsync(app.Services, pluginAPageEndpoint, "/plugin-a/composite");

            Assert.AreEqual(200, statusCode);
            StringAssert.Contains(html, "ServiceFromPluginA");
            StringAssert.Contains(html, "ServiceFromPluginB");
        }
    }

    [TestMethod]
    public async Task PropertyActivator_PopulatesBothBaseAndDerivedNewInjectProperties()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Services.AddLogging();
        builder.Services.AddPluginLoader<ITestPlugin>(builder.Configuration);
        builder.Services.AddPluginRazorComponents<ITestPlugin>();
        builder.Services.AddSingleton(new BaseInjectDependency("from-base"));
        builder.Services.AddSingleton(new DerivedInjectDependency("from-derived"));

        WebApplication app = builder.Build();
        await using (app)
        {
            IComponentPropertyActivator activator = app.Services.GetRequiredService<IComponentPropertyActivator>();
            HiddenPropertyDerivedComponent component = new();

            activator.GetActivator(typeof(HiddenPropertyDerivedComponent)).Invoke(app.Services, component);

            Assert.AreEqual("from-base", component.BaseDependency.Value);
            Assert.AreEqual("from-derived", component.Dependency.Value);
        }
    }

    [TestMethod]
    public async Task PropertyActivator_DeduplicatesOverriddenInjectProperty()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Services.AddLogging();
        builder.Services.AddPluginLoader<ITestPlugin>(builder.Configuration);
        builder.Services.AddPluginRazorComponents<ITestPlugin>();
        builder.Services.AddSingleton(new BaseInjectDependency("override-value"));

        WebApplication app = builder.Build();
        await using (app)
        {
            IComponentPropertyActivator activator = app.Services.GetRequiredService<IComponentPropertyActivator>();
            OverriddenPropertyDerivedComponent component = new();

            activator.GetActivator(typeof(OverriddenPropertyDerivedComponent)).Invoke(app.Services, component);

            Assert.AreEqual(1, component.DerivedSetCount);
            Assert.AreEqual(0, component.BaseSetCount);
            Assert.AreEqual("override-value", component.Dependency.Value);
        }
    }

    [TestMethod]
    public async Task PropertyActivator_MissingKeyedInjectProperty_IncludesKeyInExceptionMessage()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Services.AddLogging();
        builder.Services.AddPluginLoader<ITestPlugin>(builder.Configuration);
        builder.Services.AddPluginRazorComponents<ITestPlugin>();

        WebApplication app = builder.Build();
        await using (app)
        {
            IComponentPropertyActivator activator = app.Services.GetRequiredService<IComponentPropertyActivator>();
            KeyedPropertyComponent component = new();

            InvalidOperationException exception = Assert.ThrowsExactly<InvalidOperationException>(() =>
                activator.GetActivator(typeof(KeyedPropertyComponent)).Invoke(app.Services, component));

            StringAssert.Contains(exception.Message, "Dependency");
            StringAssert.Contains(exception.Message, typeof(KeyedPropertyComponent).FullName!);
            StringAssert.Contains(exception.Message, typeof(BaseInjectDependency).ToString());
            StringAssert.Contains(exception.Message, "'missing-key'");
        }
    }

    [TestMethod]
    public async Task AddPluginRazorComponents_LeavesKeyedComponentPropertyActivatorUntouched()
    {
        BlazorTestHarness.RecordingComponentPropertyActivator keyedActivator = new();

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Services.AddLogging();
        builder.Services.AddKeyedSingleton<IComponentPropertyActivator>("custom-key", keyedActivator);
        builder.Services.AddPluginLoader<ITestPlugin>(builder.Configuration);
        builder.Services.AddPluginRazorComponents<ITestPlugin>();

        WebApplication app = builder.Build();
        await using (app)
        {
            IComponentPropertyActivator resolvedKeyed =
                app.Services.GetRequiredKeyedService<IComponentPropertyActivator>("custom-key");
            Assert.AreSame(keyedActivator, resolvedKeyed);
        }
    }

    [TestMethod]
    public async Task MapPluginRazorComponents_ThrowsWhenPropertyActivatorOverwritten()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Services.AddLogging();
        builder.Services.AddRazorComponents();
        builder.Services.AddPluginLoader<ITestPlugin>(builder.Configuration);
        builder.Services.AddPluginRazorComponents<ITestPlugin>();
        builder.Services.AddSingleton<IComponentPropertyActivator>(new BlazorTestHarness.RecordingComponentPropertyActivator());

        WebApplication app = builder.Build();
        await using (app)
        {
            InvalidOperationException exception = Assert.ThrowsExactly<InvalidOperationException>(() =>
                app.MapPluginRazorComponents<ITestPlugin, TestRouterApp>());

            StringAssert.Contains(exception.Message, "EnsurePluginComponentPropertyActivator");
        }
    }

    [TestMethod]
    public async Task MapPluginEndpoints_ThrowsWhenPropertyActivatorOverwritten()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Services.AddLogging();
        builder.Services.AddPluginLoader<ITestPlugin>(builder.Configuration);
        builder.Services.AddPluginEndpoints<ITestPlugin>();
        builder.Services.AddSingleton<IComponentPropertyActivator>(new BlazorTestHarness.RecordingComponentPropertyActivator());

        WebApplication app = builder.Build();
        await using (app)
        {
            InvalidOperationException exception = Assert.ThrowsExactly<InvalidOperationException>(() =>
                app.MapPluginEndpoints<ITestPlugin>());

            StringAssert.Contains(exception.Message, "EnsurePluginComponentPropertyActivator");
        }
    }

    [TestMethod]
    public async Task EnsurePluginComponentPropertyActivator_WrapsActivatorRegisteredAfterAddPluginRazorComponents()
    {
        BlazorTestHarness.RecordingComponentPropertyActivator customActivator = new();

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Services.AddLogging();
        builder.Services.AddRazorComponents();
        builder.Services.AddPluginLoader<ITestPlugin>(builder.Configuration);
        builder.Services.AddPluginRazorComponents<ITestPlugin>();
        builder.Services.AddSingleton<IComponentPropertyActivator>(customActivator);
        builder.Services.EnsurePluginComponentPropertyActivator();
        builder.Services.EnsurePluginComponentPropertyActivator();
        builder.Services.AddSingleton(new BaseInjectDependency("wrapped-value"));

        WebApplication app = builder.Build();
        await using (app)
        {
            app.MapPluginRazorComponents<ITestPlugin, TestRouterApp>();

            IComponentPropertyActivator activator = app.Services.GetRequiredService<IComponentPropertyActivator>();
            OverriddenPropertyBaseComponent component = new();
            activator.GetActivator(typeof(OverriddenPropertyBaseComponent)).Invoke(app.Services, component);

            Assert.AreEqual(1, customActivator.InvocationCount);
            Assert.AreEqual("wrapped-value", component.Dependency.Value);
        }
    }

    [TestMethod]
    public async Task PropertyActivator_PopulatesValueTypeInjectProperty()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Services.AddLogging();
        builder.Services.AddPluginLoader<ITestPlugin>(builder.Configuration);
        builder.Services.AddPluginRazorComponents<ITestPlugin>();
        builder.Services.AddSingleton(typeof(ValueTypeInjectDependency), new ValueTypeInjectDependency(42));

        WebApplication app = builder.Build();
        await using (app)
        {
            IComponentPropertyActivator activator = app.Services.GetRequiredService<IComponentPropertyActivator>();
            ValueTypePropertyComponent component = new();

            activator.GetActivator(typeof(ValueTypePropertyComponent)).Invoke(app.Services, component);

            Assert.AreEqual(42, component.Dependency.Number);
        }
    }

    [TestMethod]
    public async Task PropertyActivator_CompiledActivator_DoesNotPreventCollectiblePluginAlcUnload()
    {
        const String pluginSource = """
            using Microsoft.AspNetCore.Components;
            using Microsoft.Extensions.DependencyInjection;
            using Mauren.Extensions.Plugins.Tests.Infrastructure;

            public sealed class CollectibleActivatorPlugin : ITestPlugin
            {
                public string Name => "CollectibleActivator";
            }

            public sealed class CollectibleDependency
            {
                public string Message { get; } = "HelloFromPlugin";
            }

            public static class Startup
            {
                public static void ConfigureServices(IServiceCollection services)
                {
                    services.AddSingleton<CollectibleDependency>();
                }
            }

            public sealed class CollectibleComponent : ComponentBase
            {
                [Inject]
                public CollectibleDependency Dependency { get; set; } = null!;
            }
            """;

        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(pluginSource, assemblyName: "CollectibleActivatorPlugin");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Services.AddLogging();
        builder.Services.AddPluginLoader<ITestPlugin>(builder.Configuration, options => options.UseInMemoryLoading());
        builder.Services.AddPluginRazorComponents<ITestPlugin>();

        WebApplication app = builder.Build();
        await using (app)
        {
            IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            IComponentPropertyActivator activator = app.Services.GetRequiredService<IComponentPropertyActivator>();

            WeakReference alcWeakRef = await LoadActivateComponentAndUnloadAsync(
                loader,
                activator,
                fileProvider.GetFileInfo(compiled.RelativePath));

            for (Int32 i = 0; i < 20 && alcWeakRef.IsAlive; i++)
            {
                await Task.Yield();
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
                GC.WaitForPendingFinalizers();
            }

            Assert.IsFalse(
                alcWeakRef.IsAlive,
                "Expected unloaded collectible AssemblyLoadContext with compiled property activator to be garbage collected.");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> LoadActivateComponentAndUnloadAsync(
        IPluginLoader<ITestPlugin> loader,
        IComponentPropertyActivator activator,
        IFileInfo fileInfo)
    {
        String id = await loader.LoadAsync(fileInfo);
        IPluginContext<ITestPlugin> context = loader.Plugins.Single();
        WeakReference weakRef = new(context.Context, trackResurrection: true);

        Assembly pluginAssembly = context.Types.Single().Assembly;
        Type componentType = pluginAssembly.GetType("CollectibleComponent", throwOnError: true)!;
        IComponent component = (IComponent)Activator.CreateInstance(componentType)!;

        activator.GetActivator(componentType).Invoke(context.Provider, component);

        Object? injectedValue = componentType.GetProperty("Dependency")!.GetValue(component);
        Assert.IsNotNull(injectedValue);

        await loader.UnloadAsync(id);
        return weakRef;
    }

    private sealed record BaseInjectDependency(String Value);

    private sealed record DerivedInjectDependency(String Value);

    private readonly record struct ValueTypeInjectDependency(Int32 Number);

    private sealed class ValueTypePropertyComponent : ComponentBase
    {
        [Inject]
        public ValueTypeInjectDependency Dependency { get; set; }
    }

    private class HiddenPropertyBaseComponent : ComponentBase
    {
        [Inject]
        public BaseInjectDependency Dependency { get; set; } = null!;

        public BaseInjectDependency BaseDependency => Dependency;
    }

    private sealed class HiddenPropertyDerivedComponent : HiddenPropertyBaseComponent
    {
        [Inject]
        public new DerivedInjectDependency Dependency { get; set; } = null!;
    }

    private class OverriddenPropertyBaseComponent : ComponentBase
    {
        private BaseInjectDependency _dependency = null!;

        public Int32 BaseSetCount { get; private set; }

        [Inject]
        public virtual BaseInjectDependency Dependency
        {
            get => _dependency;
            set
            {
                BaseSetCount++;
                _dependency = value;
            }
        }
    }

    private sealed class OverriddenPropertyDerivedComponent : OverriddenPropertyBaseComponent
    {
        private BaseInjectDependency _derivedDependency = null!;

        public Int32 DerivedSetCount { get; private set; }

        [Inject]
        public override BaseInjectDependency Dependency
        {
            get => _derivedDependency;
            set
            {
                DerivedSetCount++;
                _derivedDependency = value;
            }
        }
    }

    private sealed class KeyedPropertyComponent : ComponentBase
    {
        [Inject(Key = "missing-key")]
        public BaseInjectDependency Dependency { get; set; } = null!;
    }
}
