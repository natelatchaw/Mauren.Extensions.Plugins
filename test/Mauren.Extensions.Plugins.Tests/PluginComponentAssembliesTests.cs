using System.Reflection;
using Mauren.Extensions.Plugins.AspNetCore;
using Mauren.Extensions.Plugins.Tests.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;

namespace Mauren.Extensions.Plugins.Tests;

[TestClass]
public sealed class PluginComponentAssembliesTests
{
    [TestMethod]
    public async Task PluginComponentAssemblies_TracksLoadReloadUnloadAndIgnoresNonRoutablePlugins()
    {
        const String nonRoutablePluginSource = """
            using Microsoft.AspNetCore.Components;
            using Mauren.Extensions.Plugins.Tests.Infrastructure;

            public sealed class WidgetOnlyPlugin : ITestPlugin
            {
                public string Name => "WidgetOnly";
            }

            public sealed class NonRoutableOnlyWidget : ComponentBase
            {
            }
            """;

        using TestPluginWorkspace workspace = new();
        CompiledPlugin routableCompiled = workspace.CompilePlugin(BlazorTestHarness.RazorComponentPluginSource, assemblyName: "RoutablePluginAsm");
        CompiledPlugin nonRoutableCompiled = workspace.CompilePlugin(nonRoutablePluginSource, assemblyName: "WidgetOnlyPluginAsm");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        (WebApplication app, _) = BlazorTestHarness.CreateBlazorWebApp();

        await using (app)
        {
            IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            IPluginComponentAssemblies componentAssemblies = app.Services.GetRequiredService<IPluginComponentAssemblies>();

            Int32 changeCount = 0;
            componentAssemblies.Changed += () => changeCount++;

            Assert.AreEqual(0, componentAssemblies.Assemblies.Count);

            IFileInfo routableFile = fileProvider.GetFileInfo(routableCompiled.RelativePath);
            String routableId = await loader.LoadAsync(routableFile);

            Assert.AreEqual(1, changeCount);
            Assert.AreEqual(1, componentAssemblies.Assemblies.Count);
            Assembly firstAssembly = componentAssemblies.Assemblies.Single();
            Assert.AreEqual("RoutablePluginAsm", firstAssembly.GetName().Name);

            await loader.LoadAsync(fileProvider.GetFileInfo(nonRoutableCompiled.RelativePath));
            Assert.AreEqual(1, changeCount);
            Assert.AreEqual(1, componentAssemblies.Assemblies.Count);

            await loader.LoadAsync(routableFile);
            Assert.AreEqual(3, changeCount);
            Assert.AreEqual(1, componentAssemblies.Assemblies.Count);
            Assembly reloadedAssembly = componentAssemblies.Assemblies.Single();
            Assert.AreNotSame(firstAssembly, reloadedAssembly);

            await loader.UnloadAsync(routableId);
            Assert.AreEqual(4, changeCount);
            Assert.AreEqual(0, componentAssemblies.Assemblies.Count);
        }
    }

    [TestMethod]
    public async Task PluginComponentAssemblies_PicksUpPluginsLoadedBeforeResolution()
    {
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(BlazorTestHarness.RazorComponentPluginSource, assemblyName: "PreLoadedRazorPlugin");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Services.AddRazorComponents();
        builder.Services.AddPluginLoader<ITestPlugin>(builder.Configuration);
        builder.Services.AddPluginRazorComponents<ITestPlugin>();

        await using WebApplication app = builder.Build();
        IPluginLoader<ITestPlugin> loader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();

        await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));

        IPluginComponentAssemblies componentAssemblies = app.Services.GetRequiredService<IPluginComponentAssemblies>();
        Assert.AreEqual(1, componentAssemblies.Assemblies.Count);
        Assert.AreEqual("PreLoadedRazorPlugin", componentAssemblies.Assemblies.Single().GetName().Name);
    }

    [TestMethod]
    public async Task PluginComponentAssemblies_AggregatesAcrossMultipleContractsAndIsolatesThrowingSubscribers()
    {
        const String secondaryRoutableSource = """
            using Microsoft.AspNetCore.Components;
            using Mauren.Extensions.Plugins.Tests.Infrastructure;

            public sealed class SecondaryBlazorPlugin : ISecondaryTestPlugin
            {
                public string Tag => "Secondary";
            }

            [Route("/secondary/page")]
            public sealed class SecondaryRoutablePage : ComponentBase
            {
            }
            """;

        using TestPluginWorkspace workspace = new();
        CompiledPlugin primaryCompiled = workspace.CompilePlugin(BlazorTestHarness.RazorComponentPluginSource, assemblyName: "PrimaryContractAsm");
        CompiledPlugin secondaryCompiled = workspace.CompilePlugin(secondaryRoutableSource, assemblyName: "SecondaryContractAsm");
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        (WebApplication app, _) = BlazorTestHarness.CreateBlazorWebApp(
            configureServices: (IServiceCollection services) =>
            {
                services.AddPluginLoader<ISecondaryTestPlugin>(new ConfigurationBuilder().Build());
                services.AddPluginRazorComponents<ISecondaryTestPlugin>();
            });

        await using (app)
        {
            IPluginComponentAssemblies componentAssemblies = app.Services.GetRequiredService<IPluginComponentAssemblies>();

            Int32 healthyNotifications = 0;
            componentAssemblies.Changed += () => throw new ObjectDisposedException("SimulatedDisposedCircuit");
            componentAssemblies.Changed += () => healthyNotifications++;

            IPluginLoader<ITestPlugin> primaryLoader = app.Services.GetRequiredService<IPluginLoader<ITestPlugin>>();
            IPluginLoader<ISecondaryTestPlugin> secondaryLoader = app.Services.GetRequiredService<IPluginLoader<ISecondaryTestPlugin>>();

            await primaryLoader.LoadAsync(fileProvider.GetFileInfo(primaryCompiled.RelativePath));
            String secondaryId = await secondaryLoader.LoadAsync(fileProvider.GetFileInfo(secondaryCompiled.RelativePath));

            Assert.AreEqual(2, healthyNotifications, "Throwing subscriber must not block subsequent subscribers.");
            List<String?> names = componentAssemblies.Assemblies.Select((Assembly a) => a.GetName().Name).ToList();
            CollectionAssert.Contains(names, "PrimaryContractAsm");
            CollectionAssert.Contains(names, "SecondaryContractAsm");

            await secondaryLoader.UnloadAsync(secondaryId);

            Assert.AreEqual(3, healthyNotifications);
            Assert.AreEqual(1, componentAssemblies.Assemblies.Count);
            Assert.AreEqual("PrimaryContractAsm", componentAssemblies.Assemblies.Single().GetName().Name);
        }
    }
}
