using Mauren.Extensions.Plugins;
using Mauren.Extensions.Plugins.Internal;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System;
using System.Collections.Generic;

// ReSharper disable once CheckNamespace - Dependency Injection extensions
namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Extension methods for setting up plugin services in an <see cref="IServiceCollection"/>.
/// </summary>
public static class PluginServiceCollectionExtensions
{
    /// <summary>
    /// Registers core, non-generic plugin loader infrastructure services
    /// (load context factory and child container factory) if they have not already been registered.
    /// </summary>
    ///
    /// <param name="services">
    /// The <see cref="IServiceCollection"/> to add services to.
    /// </param>
    ///
    /// <returns>
    /// The <see cref="IServiceCollection"/> for chaining.
    /// </returns>
    public static IServiceCollection AddPluginCore(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // Try to add the plugin load context factory as a singleton service
        services.TryAddSingleton<IPluginLoadContextFactory>(serviceProvider =>
        {
            PluginAssemblySharingOptions sharingOptions = ResolveSharingOptions(serviceProvider);
            return new PluginLoadContextFactory(sharingOptions);
        });

        // Try to add the plugin container factory as a singleton service
        services.TryAddSingleton<IPluginContainerFactory, PluginContainerFactory>();

        // Return the service collection for chaining
        return services;
    }

    /// <summary>
    /// Registers an isolated <see cref="IPluginLoader{TContract}"/> and its <typeparamref name="TContract"/>
    /// <see langword="type"/> discoverer, resolving <see cref="IConfiguration"/> from the host service
    /// provider (falling back to an empty configuration when none is registered).
    /// </summary>
    ///
    /// <typeparam name="TContract">
    /// The plugin contract <see langword="interface"/> or base <see langword="class"/> <see langword="type"/>.
    /// </typeparam>
    ///
    /// <param name="services">
    /// The <see cref="IServiceCollection"/> to add services to.
    /// </param>
    ///
    /// <param name="configureOptions">
    /// An optional <see langword="delegate"/> to configure custom loader options or registration strategies.
    /// Multiple calls compose cleanly via <c>Microsoft.Extensions.Options</c>.
    /// </param>
    ///
    /// <returns>
    /// The <see cref="IServiceCollection"/> for chaining.
    /// </returns>
    public static IServiceCollection AddPluginLoader<TContract>(this IServiceCollection services,
        Action<PluginLoaderOptions>? configureOptions = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        return AddPluginLoaderCore<TContract>(services, explicitConfiguration: null, configureOptions);
    }

    /// <summary>
    /// Registers an isolated <see cref="IPluginLoader{TContract}"/> and its <typeparamref name="TContract"/>
    /// <see langword="type"/> discoverer.
    /// </summary>
    ///
    /// <typeparam name="TContract">
    /// The plugin contract <see langword="interface"/> or base <see langword="class"/> <see langword="type"/>.
    /// </typeparam>
    ///
    /// <param name="services">
    /// The <see cref="IServiceCollection"/> to add services to.
    /// </param>
    ///
    /// <param name="configuration">
    /// The host application's <see cref="IConfiguration"/>.
    /// </param>
    ///
    /// <param name="configureOptions">
    /// An optional <see langword="delegate"/> to configure custom loader options or registration strategies.
    /// Multiple calls compose cleanly via <c>Microsoft.Extensions.Options</c>.
    /// </param>
    ///
    /// <returns>
    /// The <see cref="IServiceCollection"/> for chaining.
    /// </returns>
    public static IServiceCollection AddPluginLoader<TContract>(this IServiceCollection services,
        IConfiguration configuration, Action<PluginLoaderOptions>? configureOptions = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        return AddPluginLoaderCore<TContract>(services, configuration, configureOptions);
    }

    /// <summary>
    /// Core registration helper for <see cref="IPluginLoader{TContract}"/> supporting optional explicit
    /// <see cref="IConfiguration"/> and composable named <see cref="PluginLoaderOptions"/>.
    /// </summary>
    ///
    /// <typeparam name="TContract">
    /// The plugin contract <see langword="interface"/> or base <see langword="class"/> <see langword="type"/>.
    /// </typeparam>
    ///
    /// <param name="services">
    /// The <see cref="IServiceCollection"/> to add services to.
    /// </param>
    ///
    /// <param name="explicitConfiguration">
    /// An explicitly supplied <see cref="IConfiguration"/>, or <see langword="null"/> to resolve from DI.
    /// </param>
    ///
    /// <param name="configureOptions">
    /// An optional <see langword="delegate"/> to configure <see cref="PluginLoaderOptions"/>.
    /// </param>
    ///
    /// <returns>
    /// The <see cref="IServiceCollection"/> for chaining.
    /// </returns>
    private static IServiceCollection AddPluginLoaderCore<TContract>(IServiceCollection services,
        IConfiguration? explicitConfiguration, Action<PluginLoaderOptions>? configureOptions)
    {
        // Ensure core infrastructure is registered
        services.AddPluginCore();

        // Store per-contract options in a singleton holder so repeated AddPluginLoader calls
        // compose synchronously (preserving fail-fast validation inside configureOptions)
        PluginLoaderOptions options = GetOrCreateLoaderOptions<TContract>(services);
        configureOptions?.Invoke(options);

        // Try to add the plugin type discoverer as a singleton service
        services.TryAddSingleton<IPluginTypeDiscoverer<TContract>, PluginTypeDiscoverer<TContract>>();

        Boolean alreadyRegistered = false;
        foreach (ServiceDescriptor service in services)
        {
            if (service.ServiceType == typeof(IPluginLoader<TContract>))
            {
                alreadyRegistered = true;
                break;
            }
        }

        if (!alreadyRegistered)
        {
            // Add the contract-specific plugin loader as a singleton service
            services.AddSingleton<IPluginLoader<TContract>>(serviceProvider =>
            {
                IConfiguration configuration = explicitConfiguration
                    ?? serviceProvider.GetService<IConfiguration>()
                    ?? NullConfiguration.Instance;

                ILogger<PluginLoader<TContract>> logger =
                    serviceProvider.GetService<ILogger<PluginLoader<TContract>>>() switch
                    {
                        { } value => value,
                        _ => new NullLogger<PluginLoader<TContract>>(),
                    };

                PluginAssemblySharingOptions sharingOptions =
                    ResolveSharingOptions(serviceProvider, options.AssemblySharingConfigurators);
                
                IPluginLoadContextFactory pluginLoadContextFactory;
                Boolean ownsLoadContextFactory;
                if (options.LoadContextFactoryProvider is { } factoryProvider)
                {
                    pluginLoadContextFactory = factoryProvider.Invoke(serviceProvider, sharingOptions);
                    ownsLoadContextFactory = options.OwnsLoadContextFactory;
                }
                else if (options.AssemblySharingConfigurators.Count > 0)
                {
                    // Per-contract sharing override without a custom Use* strategy:
                    // create a contract-specific default factory so we don't ignore the override
                    pluginLoadContextFactory = new PluginLoadContextFactory(sharingOptions);
                    ownsLoadContextFactory = false;
                }
                else
                {
                    pluginLoadContextFactory = serviceProvider.GetRequiredService<IPluginLoadContextFactory>();
                    ownsLoadContextFactory = false;
                }

                IPluginContainerFactory pluginContainerFactory =
                    serviceProvider.GetRequiredService<IPluginContainerFactory>();
                IPluginTypeDiscoverer<TContract> pluginTypeDiscoverer =
                    serviceProvider.GetRequiredService<IPluginTypeDiscoverer<TContract>>();

                // Get a reference to the host application's service provider
                IServiceProvider hostProvider = serviceProvider;
                // Build the collection of host service descriptors to propagate into plugin containers
                List<ServiceDescriptor> hostServiceDescriptors =
                    BuildHostServiceDescriptors(services, hostProvider, configuration, options, logger);

                // Get the service registration strategy if provided via options (or the default strategy)
                IServiceRegistrationStrategy serviceRegistrationStrategy =
                    options.ServiceRegistrationStrategy ?? new StartupServiceRegistrationStrategy(configuration);

                // Construct a plugin loader instance and return it
                return new PluginLoader<TContract>(logger, pluginLoadContextFactory, pluginTypeDiscoverer,
                    pluginContainerFactory, serviceRegistrationStrategy, hostProvider, hostServiceDescriptors,
                    ownsLoadContextFactory);
            });

            // Also expose this contract's loader through the non-generic IPluginLoader interface
            // so multi-contract applications can enumerate all loaders via IEnumerable<IPluginLoader>
            services.AddSingleton<IPluginLoader>(serviceProvider =>
                serviceProvider.GetRequiredService<IPluginLoader<TContract>>());
        }

        // Return the service collection for chaining
        return services;
    }

    /// <summary>
    /// Retrieves the existing per-contract <see cref="PluginLoaderOptions"/> instance from
    /// <paramref name="services"/> or registers a new one if this is the first call for
    /// <typeparamref name="TContract"/>.
    /// </summary>
    ///
    /// <typeparam name="TContract">
    /// The plugin contract type.
    /// </typeparam>
    ///
    /// <param name="services">
    /// The <see cref="IServiceCollection"/> holding the options holder registration.
    /// </param>
    ///
    /// <returns>
    /// The shared <see cref="PluginLoaderOptions"/> instance for <typeparamref name="TContract"/>.
    /// </returns>
    private static PluginLoaderOptions GetOrCreateLoaderOptions<TContract>(IServiceCollection services)
    {
        foreach (ServiceDescriptor service in services)
        {
            if (service.ServiceType == typeof(PluginLoaderOptionsHolder<TContract>) &&
                service.ImplementationInstance is PluginLoaderOptionsHolder<TContract> existing)
            {
                return existing.Options;
            }
        }

        PluginLoaderOptionsHolder<TContract> holder = new();
        services.AddSingleton(holder);
        return holder.Options;
    }

    /// <summary>
    /// Holds the composed <see cref="PluginLoaderOptions"/> for a single <typeparamref name="TContract"/>
    /// across repeated <see cref="AddPluginLoader{TContract}(IServiceCollection, Action{PluginLoaderOptions}?)"/> calls.
    /// </summary>
    ///
    /// <typeparam name="TContract">
    /// The plugin contract type.
    /// </typeparam>
    private sealed class PluginLoaderOptionsHolder<TContract>
    {
        /// <summary>
        /// Gets the composed <see cref="PluginLoaderOptions"/> instance.
        /// </summary>
        public PluginLoaderOptions Options { get; } = new();
    }

    /// <summary>
    /// Configures <see cref="InMemoryPluginLoadContextFactory"/> as the default
    /// <see cref="IPluginLoadContextFactory"/> for all plugin loaders in <paramref name="services"/>,
    /// loading managed assemblies (and optional PDB symbols) via streams so managed files on disk
    /// are never locked.
    /// </summary>
    ///
    /// <param name="services">
    /// The <see cref="IServiceCollection"/> to configure.
    /// </param>
    ///
    /// <param name="loadSymbols">
    /// <see langword="true"/> to load sibling <c>.pdb</c> symbol files when present;
    /// otherwise, <see langword="false"/>. Defaults to <see langword="true"/>.
    /// </param>
    ///
    /// <returns>
    /// The <see cref="IServiceCollection"/> for chaining.
    /// </returns>
    public static IServiceCollection UseInMemoryPluginLoading(this IServiceCollection services,
        Boolean loadSymbols = true)
    {
        ArgumentNullException.ThrowIfNull(services);

        ServiceDescriptor serviceDescriptor = ServiceDescriptor.Singleton<IPluginLoadContextFactory>(serviceProvider =>
        {
            PluginAssemblySharingOptions sharingOptions = ResolveSharingOptions(serviceProvider);
            return new InMemoryPluginLoadContextFactory(loadSymbols, sharingOptions);
        });
        services.Replace(serviceDescriptor);

        return services;
    }

    /// <summary>
    /// Configures <see cref="ShadowCopyPluginLoadContextFactory"/> as the default
    /// <see cref="IPluginLoadContextFactory"/> for all plugin loaders in <paramref name="services"/>,
    /// copying plugin directories into isolated shadow-copy folders before loading so original
    /// managed and native files remain unlocked on disk.
    /// </summary>
    ///
    /// <param name="services">
    /// The <see cref="IServiceCollection"/> to configure.
    /// </param>
    ///
    /// <param name="configure">
    /// An optional callback to configure <see cref="ShadowCopyOptions"/>.
    /// </param>
    ///
    /// <returns>
    /// The <see cref="IServiceCollection"/> for chaining.
    /// </returns>
    public static IServiceCollection UseShadowCopyPluginLoading(this IServiceCollection services,
        Action<ShadowCopyOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        ServiceDescriptor serviceDescriptor = ServiceDescriptor.Singleton<IPluginLoadContextFactory>(serviceProvider =>
        {
            ShadowCopyOptions shadowCopyOptions = new();
            configure?.Invoke(shadowCopyOptions);

            PluginAssemblySharingOptions sharingOptions = ResolveSharingOptions(serviceProvider);
            
            return new ShadowCopyPluginLoadContextFactory(shadowCopyOptions, sharingOptions);
        });
        services.Replace(serviceDescriptor);

        return services;
    }

    /// <summary>
    /// Configures a custom <typeparamref name="TFactory"/> as the default
    /// <see cref="IPluginLoadContextFactory"/> for all plugin loaders in <paramref name="services"/>.
    /// </summary>
    ///
    /// <typeparam name="TFactory">
    /// The concrete <see cref="IPluginLoadContextFactory"/> implementation type to register.
    /// </typeparam>
    ///
    /// <param name="services">
    /// The <see cref="IServiceCollection"/> to configure.
    /// </param>
    ///
    /// <returns>
    /// The <see cref="IServiceCollection"/> for chaining.
    /// </returns>
    public static IServiceCollection UsePluginLoadContextFactory<TFactory>(this IServiceCollection services)
        where TFactory : class, IPluginLoadContextFactory
    {
        ArgumentNullException.ThrowIfNull(services);

        ServiceDescriptor serviceDescriptor = ServiceDescriptor.Singleton<IPluginLoadContextFactory, TFactory>();
        services.Replace(serviceDescriptor);

        return services;
    }
    
    /// <summary>
    /// Configures default <see cref="PluginAssemblySharingOptions"/> applied to plugin load context
    /// factories registered in <paramref name="services"/>.
    /// </summary>
    ///
    /// <param name="services">
    /// The <see cref="IServiceCollection"/> to configure.
    /// </param>
    ///
    /// <param name="configure">
    /// A callback to configure <see cref="PluginAssemblySharingOptions"/>.
    /// </param>
    ///
    /// <returns>
    /// The <see cref="IServiceCollection"/> for chaining.
    /// </returns>
    public static IServiceCollection ConfigurePluginAssemblySharing(this IServiceCollection services,
        Action<PluginAssemblySharingOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        services.AddOptions<PluginAssemblySharingOptions>().Configure(configure);
        return services;
    }

    /// <summary>
    /// Builds the list of host <see cref="ServiceDescriptor"/> instances to propagate into
    /// each plugin's child container based on <paramref name="options"/>.
    /// </summary>
    ///
    /// <param name="hostServices">
    /// The host application's <see cref="IServiceCollection"/> used to look up forwarded service descriptors.
    /// </param>
    ///
    /// <param name="hostProvider">
    /// The host application's root <see cref="IServiceProvider"/> used to resolve default and fallback service instances.
    /// </param>
    ///
    /// <param name="configuration">
    /// The host application's <see cref="IConfiguration"/> fallback when no configuration service is registered in <paramref name="hostProvider"/>.
    /// </param>
    ///
    /// <param name="options">
    /// The configured <see cref="PluginLoaderOptions"/> controlling default, forwarded, and explicit host services.
    /// </param>
    ///
    /// <param name="logger">
    /// The <see cref="ILogger"/> used to report warnings when fallback resolution of forwarded host services fails.
    /// </param>
    ///
    /// <returns>
    /// A <see cref="List{T}"/> of <see cref="ServiceDescriptor"/> instances to copy into plugin containers.
    /// </returns>
    private static List<ServiceDescriptor> BuildHostServiceDescriptors(IServiceCollection hostServices,
        IServiceProvider hostProvider,
        IConfiguration configuration, PluginLoaderOptions options, ILogger logger)
    {
        List<ServiceDescriptor> descriptors = [];

        if (options.IncludeDefaultHostServices)
        {
            // Configuration
            IConfiguration hostConfiguration = hostProvider.GetService<IConfiguration>() ?? configuration;
            descriptors.Add(ServiceDescriptor.Singleton(typeof(IConfiguration), hostConfiguration));

            // Logging (ILoggerFactory + ILogger<T>)
            ILoggerFactory loggerFactory = hostProvider.GetService<ILoggerFactory>() ?? NullLoggerFactory.Instance;
            descriptors.Add(ServiceDescriptor.Singleton(typeof(ILoggerFactory), loggerFactory));
            descriptors.Add(ServiceDescriptor.Singleton(typeof(ILogger<>), typeof(Logger<>)));

            // Host environment, if running under a Generic Host
            if (hostProvider.GetService<IHostEnvironment>() is { } hostEnvironment)
            {
                descriptors.Add(ServiceDescriptor.Singleton(typeof(IHostEnvironment), hostEnvironment));
            }

            // Options infrastructure (IOptions<T>, IOptionsSnapshot<T>, IOptionsMonitor<T>, etc.)
            ServiceCollection optionsServices = new();
            optionsServices.AddOptions();
            descriptors.AddRange(optionsServices);
        }

        // Explicitly forwarded host service types
        foreach (Type serviceType in options.ForwardedHostServices)
        {
            Boolean matched = false;
            foreach (ServiceDescriptor descriptor in hostServices)
            {
                if (!descriptor.IsKeyedService && descriptor.ServiceType == serviceType)
                {
                    descriptors.Add(descriptor);
                    matched = true;
                }
            }

            // Fall back to resolving directly from the host provider if no descriptor was found
            if (!matched && !serviceType.IsGenericTypeDefinition)
            {
                try
                {
                    Object? instance = hostProvider.GetService(serviceType);
                    if (instance is not null)
                    {
                        descriptors.Add(ServiceDescriptor.Singleton(serviceType, instance));
                    }
                }
                catch (Exception exception)
                {
                    if (logger.IsEnabled(LogLevel.Warning))
                    {
                        logger.Log(LogLevel.Warning, exception,
                            "Skipping forwarded host service {ServiceType} because fallback resolution failed.",
                            serviceType.FullName);
                    }
                }
            }
        }

        // Explicitly forwarded keyed host service registrations
        foreach ((Type serviceType, Object? serviceKey) in options.ForwardedKeyedHostServices)
        {
            Boolean matched = false;
            foreach (ServiceDescriptor descriptor in hostServices)
            {
                if (descriptor.IsKeyedService &&
                    descriptor.ServiceType == serviceType &&
                    Equals(descriptor.ServiceKey, serviceKey))
                {
                    descriptors.Add(descriptor);
                    matched = true;
                }
            }

            if (!matched && !serviceType.IsGenericTypeDefinition &&
                hostProvider is IKeyedServiceProvider keyedServiceProvider)
            {
                try
                {
                    Object? instance = keyedServiceProvider.GetKeyedService(serviceType, serviceKey);
                    if (instance is not null)
                    {
                        ServiceDescriptor descriptor =
                            ServiceDescriptor.KeyedSingleton(serviceType, serviceKey, instance);
                        descriptors.Add(descriptor);
                    }
                }
                catch (Exception exception)
                {
                    if (logger.IsEnabled(LogLevel.Warning))
                    {
                        logger.Log(LogLevel.Warning, exception,
                            "Skipping forwarded keyed host service {ServiceType} (key: {ServiceKey}) because fallback resolution failed.",
                            serviceType.FullName, serviceKey);
                    }
                }
            }
        }

        // Explicit caller-supplied service descriptors
        if (options.HostServiceDescriptors is not null)
        {
            descriptors.AddRange(options.HostServiceDescriptors);
        }

        return descriptors;
    }

    /// <summary>
    /// Resolves effective <see cref="PluginAssemblySharingOptions"/> by cloning any global DI defaults
    /// and applying optional per-contract configurators.
    /// </summary>
    ///
    /// <param name="serviceProvider">
    /// The host application's <see cref="IServiceProvider"/>.
    /// </param>
    ///
    /// <param name="perContractConfigurators">
    /// Optional per-contract callbacks to apply on top of the global defaults.
    /// </param>
    ///
    /// <returns>
    /// A new <see cref="PluginAssemblySharingOptions"/> instance.
    /// </returns>
    private static PluginAssemblySharingOptions ResolveSharingOptions(IServiceProvider serviceProvider,
        IReadOnlyList<Action<PluginAssemblySharingOptions>>? perContractConfigurators = null)
    {
        IOptions<PluginAssemblySharingOptions>? globalOptions = serviceProvider.GetService<IOptions<PluginAssemblySharingOptions>>();
        PluginAssemblySharingOptions effective = globalOptions?.Value.Clone() ?? new PluginAssemblySharingOptions();

        if (perContractConfigurators is not null)
        {
            foreach (Action<PluginAssemblySharingOptions> configure in perContractConfigurators)
            {
                configure.Invoke(effective);
            }
        }

        return effective;
    }
}
