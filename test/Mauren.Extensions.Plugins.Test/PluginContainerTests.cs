using Mauren.Extensions.Plugins.Test.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Mauren.Extensions.Plugins.Test;

[TestClass]
public sealed class PluginContainerTests
{
    private const String MinimalPluginSource = """
        using Mauren.Extensions.Plugins.Test.Infrastructure;

        public sealed class MinimalPlugin : ITestPlugin
        {
            public string Name => "Minimal";
        }
        """;

    [TestMethod]
    public async Task DefaultHostServices_WhenEnabled_ProvidesConfigurationLoggingHostEnvironmentAndOptions()
    {
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(MinimalPluginSource);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<String, String?> { ["Sample:Message"] = "Hello" })
            .Build();

        FakeHostEnvironment hostEnvironment = new();
        ServiceCollection services = new();
        services.AddLogging();
        services.AddSingleton<IHostEnvironment>(hostEnvironment);
        services.AddPluginLoader<ITestPlugin>(configuration);

        using ServiceProvider hostProvider = services.BuildServiceProvider();
        IPluginLoader<ITestPlugin> loader = hostProvider.GetRequiredService<IPluginLoader<ITestPlugin>>();

        await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));
        IServiceProvider pluginProvider = loader.Plugins.Single().Provider;

        Assert.AreEqual("Hello", pluginProvider.GetRequiredService<IConfiguration>()["Sample:Message"]);
        Assert.IsNotNull(pluginProvider.GetService<ILoggerFactory>());
        Assert.IsNotNull(pluginProvider.GetService<ILogger<PluginContainerTests>>());
        Assert.AreSame(hostEnvironment, pluginProvider.GetService<IHostEnvironment>());
        Assert.IsNotNull(pluginProvider.GetService<IOptions<SamplePluginSettings>>());
    }

    [TestMethod]
    public async Task DefaultHostServices_WhenDisabled_DoesNotPopulateHostInfrastructureServices()
    {
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(MinimalPluginSource);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        IConfiguration configuration = new ConfigurationBuilder().Build();
        ServiceCollection services = new();
        services.AddLogging();
        services.AddSingleton<IHostEnvironment>(new FakeHostEnvironment());
        services.AddPluginLoader<ITestPlugin>(configuration, options =>
        {
            options.IncludeDefaultHostServices = false;
        });

        using ServiceProvider hostProvider = services.BuildServiceProvider();
        IPluginLoader<ITestPlugin> loader = hostProvider.GetRequiredService<IPluginLoader<ITestPlugin>>();

        await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));
        IServiceProvider pluginProvider = loader.Plugins.Single().Provider;

        Assert.IsNull(pluginProvider.GetService<IConfiguration>());
        Assert.IsNull(pluginProvider.GetService<ILoggerFactory>());
        Assert.IsNull(pluginProvider.GetService<IHostEnvironment>());
        Assert.IsNull(pluginProvider.GetService<IOptions<SamplePluginSettings>>());
    }

    [TestMethod]
    public async Task ForwardHostService_SharesSingletonWithoutDisposingOnUnloadAndForwardsOpenGenerics()
    {
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(MinimalPluginSource);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        TrackingHostSingleton hostSingleton = new();
        IConfiguration configuration = new ConfigurationBuilder().Build();
        ServiceCollection services = new();
        services.AddSingleton<ISharedService>(hostSingleton);
        services.AddSingleton(typeof(ITestRepository<>), typeof(HostTestRepository<>));
        services.AddPluginLoader<ITestPlugin>(configuration, options =>
        {
            options.ForwardHostService<ISharedService>()
                .ForwardHostService(typeof(ITestRepository<>));
        });

        using ServiceProvider hostProvider = services.BuildServiceProvider();
        IPluginLoader<ITestPlugin> loader = hostProvider.GetRequiredService<IPluginLoader<ITestPlugin>>();

        String id = await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));
        IServiceProvider pluginProvider = loader.Plugins.Single().Provider;

        Assert.AreSame(hostSingleton, pluginProvider.GetRequiredService<ISharedService>());
        Assert.AreEqual("HostRepo<String>", pluginProvider.GetRequiredService<ITestRepository<String>>().Describe());

        await loader.UnloadAsync(id);

        // Regression check: unloading plugin container must NOT dispose shared host singletons
        Assert.IsFalse(hostSingleton.IsDisposed);
    }

    [TestMethod]
    public void ForwardHostService_NullType_ThrowsArgumentNullException()
    {
        IConfiguration configuration = new ConfigurationBuilder().Build();
        ServiceCollection services = new();

        Assert.ThrowsExactly<ArgumentNullException>(() =>
        {
            services.AddPluginLoader<ITestPlugin>(configuration, options =>
            {
                options.ForwardHostService(null!);
            });
        });
    }

    [TestMethod]
    public async Task HostServiceDescriptors_ExplicitDescriptorsArePropagatedIntoPluginContainer()
    {
        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(MinimalPluginSource);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        HostOnlyService explicitService = new("explicit-descriptor");
        IConfiguration configuration = new ConfigurationBuilder().Build();
        ServiceCollection services = new();
        services.AddPluginLoader<ITestPlugin>(configuration, options =>
        {
            options.HostServiceDescriptors = [ServiceDescriptor.Singleton(explicitService)];
        });

        using ServiceProvider hostProvider = services.BuildServiceProvider();
        IPluginLoader<ITestPlugin> loader = hostProvider.GetRequiredService<IPluginLoader<ITestPlugin>>();

        await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));
        IServiceProvider pluginProvider = loader.Plugins.Single().Provider;

        Assert.AreSame(explicitService, pluginProvider.GetRequiredService<HostOnlyService>());
    }

    [TestMethod]
    public async Task StartupConvention_PrefersIConfigurationConstructorAndSupportsOverridesAndTryAdd()
    {
        const String startupPluginSource = """
            using Microsoft.Extensions.Configuration;
            using Microsoft.Extensions.DependencyInjection;
            using Microsoft.Extensions.DependencyInjection.Extensions;
            using Microsoft.Extensions.Options;
            using Mauren.Extensions.Plugins.Test.Infrastructure;

            public sealed class ConfiguredPlugin(IOptions<SamplePluginSettings> settings, ISharedService shared) : ITestPlugin
            {
                public string Name => $"{settings.Value.Message}|{shared.Source}";
            }

            public sealed class PluginOverrideService : ISharedService
            {
                public string Source => "PluginOverride";
            }

            public sealed class CustomPluginStartup
            {
                private readonly IConfiguration? _configuration;

                public CustomPluginStartup() { }

                public CustomPluginStartup(IConfiguration configuration)
                {
                    _configuration = configuration;
                }

                public void ConfigureServices(IServiceCollection services)
                {
                    if (_configuration is not null)
                    {
                        services.Configure<SamplePluginSettings>(_configuration.GetSection("Plugin"));
                    }

                    // Host service is copied first, so AddSingleton overrides it
                    services.AddSingleton<ISharedService, PluginOverrideService>();

                    // TryAddSingleton preserves the forwarded host service
                    services.TryAddSingleton(new HostOnlyService("from-plugin-tryadd"));
                }
            }
            """;

        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(startupPluginSource);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<String, String?> { ["Plugin:Message"] = "FromConfig" })
            .Build();

        ServiceCollection services = new();
        services.AddSingleton<ISharedService>(new TrackingHostSingleton());
        services.AddSingleton(new HostOnlyService("from-host"));
        services.AddPluginLoader<ITestPlugin>(configuration, options =>
        {
            options.ForwardHostService<ISharedService>()
                .ForwardHostService<HostOnlyService>();
        });

        using ServiceProvider hostProvider = services.BuildServiceProvider();
        IPluginLoader<ITestPlugin> loader = hostProvider.GetRequiredService<IPluginLoader<ITestPlugin>>();

        await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));
        IPluginContext<ITestPlugin> context = loader.Plugins.Single();

        ITestPlugin plugin = (ITestPlugin)context.Provider.GetRequiredService(context.Types.Single());
        Assert.AreEqual("FromConfig|PluginOverride", plugin.Name);
        Assert.AreEqual("from-host", context.Provider.GetRequiredService<HostOnlyService>().Value);
    }

    [TestMethod]
    public async Task CustomServiceRegistrationStrategy_ReplacesDefaultStartupConvention()
    {
        const String modulePluginSource = """
            using Microsoft.Extensions.DependencyInjection;
            using Mauren.Extensions.Plugins.Test.Infrastructure;

            public sealed class ModulePlugin(ISharedService service) : ITestPlugin
            {
                public string Name => service.Source;
            }

            public sealed class ModuleProvidedService : ISharedService
            {
                public string Source => "FromCustomModule";
            }

            public sealed class MyPluginModule : ICustomServiceModule
            {
                public void Register(IServiceCollection services)
                {
                    services.AddSingleton<ISharedService, ModuleProvidedService>();
                }
            }
            """;

        using TestPluginWorkspace workspace = new();
        CompiledPlugin compiled = workspace.CompilePlugin(modulePluginSource);
        using PhysicalFileProvider fileProvider = workspace.CreateFileProvider();

        IConfiguration configuration = new ConfigurationBuilder().Build();
        ServiceCollection services = new();
        services.AddPluginLoader<ITestPlugin>(configuration, options =>
        {
            options.ServiceRegistrationStrategy = new CustomModuleStrategy();
        });

        using ServiceProvider hostProvider = services.BuildServiceProvider();
        IPluginLoader<ITestPlugin> loader = hostProvider.GetRequiredService<IPluginLoader<ITestPlugin>>();

        await loader.LoadAsync(fileProvider.GetFileInfo(compiled.RelativePath));
        IPluginContext<ITestPlugin> context = loader.Plugins.Single();

        ITestPlugin plugin = (ITestPlugin)context.Provider.GetRequiredService(context.Types.Single());
        Assert.AreEqual("FromCustomModule", plugin.Name);
    }

    private sealed class CustomModuleStrategy : IServiceRegistrationStrategy
    {
        public Predicate<Type> ProvidesServices =>
            type => type is { IsClass: true, IsAbstract: false } && typeof(ICustomServiceModule).IsAssignableFrom(type);

        public void Apply(Type type, IServiceCollection services)
        {
            ICustomServiceModule module = (ICustomServiceModule)Activator.CreateInstance(type)!;
            module.Register(services);
        }
    }

    private sealed class FakeHostEnvironment : IHostEnvironment
    {
        public String EnvironmentName { get; set; } = "Testing";
        public String ApplicationName { get; set; } = "Mauren.Extensions.Plugins.Test";
        public String ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
