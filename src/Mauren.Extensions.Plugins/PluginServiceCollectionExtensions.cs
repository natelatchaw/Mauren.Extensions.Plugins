using Mauren.Extensions.Plugins;
using Mauren.Extensions.Plugins.Internal;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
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
        services.TryAddSingleton<IPluginLoadContextFactory, PluginLoadContextFactory>();

        // Try to add the plugin container factory as a singleton service
        services.TryAddSingleton<IPluginContainerFactory, PluginContainerFactory>();

        // Return the service collection for chaining
        return services;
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

        // Ensure core infrastructure is registered
        services.AddPluginCore();

        // Construct a plugin loader options instance
        PluginLoaderOptions options = new();
        // Apply the caller's action to the plugin loader options instance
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
                ILogger<PluginLoader<TContract>> logger =
                    serviceProvider.GetService<ILogger<PluginLoader<TContract>>>() switch
                    {
                        { } value => value,
                        _ => new NullLogger<PluginLoader<TContract>>(),
                    };

                IPluginLoadContextFactory pluginLoadContextFactory =
                    serviceProvider.GetRequiredService<IPluginLoadContextFactory>();
                IPluginContainerFactory pluginContainerFactory =
                    serviceProvider.GetRequiredService<IPluginContainerFactory>();
                IPluginTypeDiscoverer<TContract> pluginTypeDiscoverer =
                    serviceProvider.GetRequiredService<IPluginTypeDiscoverer<TContract>>();

                // Get a reference to the host application's service provider
                IServiceProvider hostProvider = serviceProvider;
                // Build the collection of host service descriptors to propagate into plugin containers
                List<ServiceDescriptor> hostServiceDescriptors =
                    BuildHostServiceDescriptors(services, hostProvider, configuration, options);

                // Get the service registration strategy if provided via options (or the default strategy)
                IServiceRegistrationStrategy serviceRegistrationStrategy = options.ServiceRegistrationStrategy ??
                                                                           new StartupServiceRegistrationStrategy(
                                                                               configuration);

                // Construct a plugin loader instance and return it
                return new PluginLoader<TContract>(logger, pluginLoadContextFactory, pluginTypeDiscoverer,
                    pluginContainerFactory, serviceRegistrationStrategy, hostProvider, hostServiceDescriptors);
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
    /// <returns>
    /// A <see cref="List{T}"/> of <see cref="ServiceDescriptor"/> instances to copy into plugin containers.
    /// </returns>
    private static List<ServiceDescriptor> BuildHostServiceDescriptors(
        IServiceCollection hostServices,
        IServiceProvider hostProvider,
        IConfiguration configuration,
        PluginLoaderOptions options)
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
        foreach (Type serviceType in options.ForwardedHostServiceTypes)
        {
            Boolean matched = false;
            foreach (ServiceDescriptor descriptor in hostServices)
            {
                if (descriptor.ServiceType == serviceType)
                {
                    descriptors.Add(descriptor);
                    matched = true;
                }
            }

            // Fall back to resolving directly from the host provider if no descriptor was found
            if (matched is false && serviceType.IsGenericTypeDefinition is false)
            {
                Object? instance = hostProvider.GetService(serviceType);
                if (instance is not null)
                {
                    descriptors.Add(ServiceDescriptor.Singleton(serviceType, instance));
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
}
