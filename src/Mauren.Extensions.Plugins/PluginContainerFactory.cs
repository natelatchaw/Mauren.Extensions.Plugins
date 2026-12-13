using Mauren.Extensions.Plugins.Internal;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Mauren.Extensions.Plugins;

/// <inheritdoc/>
internal sealed class PluginContainerFactory : IPluginContainerFactory
{
    /// <inheritdoc/>
    IServiceProvider IPluginContainerFactory.Create(AssemblyLoadContext assemblyLoadContext, IEnumerable<Type> types,
        IServiceRegistrationStrategy serviceRegistrationStrategy, IServiceProvider serviceProvider,
        IEnumerable<ServiceDescriptor>? serviceDescriptors)
    {
        // Construct a new service collection instance
        IServiceCollection services = new ServiceCollection();

        // Copy host services first so that plugin registrations can override them if needed,
        // while TryAdd* calls inside plugins preserve the host defaults
        if (serviceDescriptors != null)
        {
            ILogger logger = serviceProvider.GetService<ILogger<PluginContainerFactory>>()
                ?? NullLogger<PluginContainerFactory>.Instance;
            CopyHostServices(services, serviceProvider, serviceDescriptors, logger);
        }

        // Get a collection of exported types from the assembly load context's assemblies collection
        // that have been determined to be capable of registering services
        IEnumerable<Type> exportedTypes = assemblyLoadContext.Assemblies
            // Select loadable exported types from each assembly
            .SelectMany((Assembly assembly) => assembly.GetLoadableExportedTypes())
            // Filter to types matching the service registration strategy's predicate
            .Where(serviceRegistrationStrategy.ProvidesServices.Invoke);

        // Iterate over the collection of exported types
        foreach (Type exportedType in exportedTypes)
        {
            // Apply the type's registration logic to the service collection instance
            serviceRegistrationStrategy.Apply(exportedType, services);
        }

        // Iterate over the collection of discovered types
        foreach (Type type in types)
        {
            // Add the discovered type as a transient service
            services.AddTransient(type);
        }

        // Return the built service provider
        return services.BuildServiceProvider();
    }

    /// <summary>
    /// Copies or delegates <see cref="ServiceDescriptor"/>s from the host application
    /// into the plugin's <see cref="IServiceCollection"/>, preserving singleton instances
    /// where available.
    /// </summary>
    ///
    /// <param name="services">
    /// The target <see cref="IServiceCollection"/> for the plugin context.
    /// </param>
    ///
    /// <param name="serviceProvider">
    /// The host application's <see cref="IServiceProvider"/> used to resolve active
    /// singleton instances.
    /// </param>
    ///
    /// <param name="serviceDescriptors">
    /// The host application's collection of <see cref="ServiceDescriptor"/>s to propagate.
    /// </param>
    ///
    /// <param name="logger">
    /// The <see cref="ILogger"/> used to report warnings when forwarded host singletons cannot be resolved.
    /// </param>
    private static void CopyHostServices(IServiceCollection services, IServiceProvider serviceProvider,
        IEnumerable<ServiceDescriptor> serviceDescriptors, ILogger logger)
    {
        // Pass 1: preserve non-singleton descriptors and open generics.
        // Collect resolvable singletons grouped by (ServiceType, IsKeyedService, ServiceKey).
        Dictionary<ServiceGroupKey, List<ServiceDescriptor>> singletonGroups = [];

        // Iterate over each service descriptor in the collection
        foreach (ServiceDescriptor descriptor in serviceDescriptors)
        {
            // Handle non-singleton and open-generic service descriptors
            if (descriptor is not { Lifetime: ServiceLifetime.Singleton } || descriptor.ServiceType.IsGenericTypeDefinition)
            {
                services.Add(descriptor);
                continue;
            }

            // Create service group key for service descriptor
            ServiceGroupKey key = new(descriptor.ServiceType, descriptor.IsKeyedService,
                descriptor.IsKeyedService ? descriptor.ServiceKey : null);

            // Try to get list entry for the service group key, otherwise...
            if (!singletonGroups.TryGetValue(key, out List<ServiceDescriptor>? singletonGroup))
            {
                // Initialize singleton group list
                singletonGroup = [];
                // Store the initialized list under the service group key
                singletonGroups[key] = singletonGroup;
            }

            // Add the service descriptor to the singleton group
            singletonGroup.Add(descriptor);
        }

        // Pass 2: Resolve each singleton group once and register raw instances so disposal stays with the host.
        foreach ((ServiceGroupKey key, List<ServiceDescriptor> group) in singletonGroups)
        {
            if (key.IsKeyed)
            {
                CopyKeyedSingletonGroup(services, serviceProvider, key, group, logger);
            }
            else
            {
                CopySingletonGroup(services, serviceProvider, key, group, logger);
            }
        }
    }

    /// <summary>
    /// Resolves and forwards a group of non-keyed host singleton descriptors sharing the same
    /// <see cref="Type"/>, registering raw instances so disposal ownership stays with the host.
    /// </summary>
    ///
    /// <param name="services">
    /// The target <see cref="IServiceCollection"/> for the plugin context.
    /// </param>
    ///
    /// <param name="serviceProvider">
    /// The host application's <see cref="IServiceProvider"/> used to resolve active singleton instances.
    /// </param>
    ///
    /// <param name="key">
    /// The grouping key identifying the singleton service type.
    /// </param>
    ///
    /// <param name="serviceDescriptors">
    /// The host singleton descriptors belonging to <paramref name="key"/>.
    /// </param>
    ///
    /// <param name="logger">
    /// The <see cref="ILogger"/> used to log a warning if resolution fails.
    /// </param>
    private static void CopySingletonGroup(IServiceCollection services, IServiceProvider serviceProvider,
        ServiceGroupKey key, List<ServiceDescriptor> serviceDescriptors, ILogger logger)
    {
        // If all provided service descriptors have implementation instances
        if (serviceDescriptors.All(serviceDescriptor => serviceDescriptor.ImplementationInstance is not null))
        {
            foreach (ServiceDescriptor serviceDescriptor in serviceDescriptors)
            {
                services.Add(serviceDescriptor);
            }

            return;
        }

        try
        {
            // If only one service descriptor is present
            if (serviceDescriptors.Count == 1)
            {
                Object? instance = serviceProvider.GetService(key.ServiceType);
                if (instance is not null)
                {
                    services.AddSingleton(key.ServiceType, instance);
                }
            }
            // If multiple service descriptors are present
            else
            {
                IEnumerable<Object?> instances = serviceProvider.GetServices(key.ServiceType);
                foreach (Object? instance in instances)
                {
                    if (instance is not null)
                    {
                        services.AddSingleton(key.ServiceType, instance);
                    }
                }
            }
        }
        catch (Exception exception)
        {
            if (logger.IsEnabled(LogLevel.Warning))
            {
                logger.Log(LogLevel.Warning, exception,
                    "Skipping forwarded host singleton {ServiceType} because it could not be resolved.",
                    key.ServiceType.FullName);
            }
        }
    }

    /// <summary>
    /// Resolves and forwards a group of keyed host singleton descriptors sharing the same
    /// <see cref="Type"/> and service key, registering raw instances so disposal ownership stays with the host.
    /// </summary>
    ///
    /// <param name="services">
    /// The target <see cref="IServiceCollection"/> for the plugin context.
    /// </param>
    ///
    /// <param name="serviceProvider">
    /// The host application's <see cref="IServiceProvider"/> used to resolve active keyed singleton instances.
    /// </param>
    ///
    /// <param name="key">
    /// The grouping key identifying the keyed singleton service type and key.
    /// </param>
    ///
    /// <param name="serviceDescriptors">
    /// The host keyed singleton descriptors belonging to <paramref name="key"/>.
    /// </param>
    ///
    /// <param name="logger">
    /// The <see cref="ILogger"/> used to log a warning if the provider is not keyed or resolution fails.
    /// </param>
    private static void CopyKeyedSingletonGroup(IServiceCollection services, IServiceProvider serviceProvider,
        ServiceGroupKey key, List<ServiceDescriptor> serviceDescriptors, ILogger logger)
    {
        // If all provided service descriptors have keyed implementation instances
        if (serviceDescriptors.All(serviceDescriptor => serviceDescriptor.KeyedImplementationInstance is not null))
        {
            foreach (ServiceDescriptor serviceDescriptor in serviceDescriptors)
            {
                services.Add(serviceDescriptor);
            }

            return;
        }
        
        // Ignore non-keyed service provider
        if (serviceProvider is not IKeyedServiceProvider keyedServiceProvider)
        {
            if (logger.IsEnabled(LogLevel.Warning))
            {
                logger.Log(LogLevel.Warning,
                    "Skipping forwarded keyed host singleton {ServiceType} (key: {ServiceKey}) because the host provider does not implement IKeyedServiceProvider.",
                    key.ServiceType.FullName, key.ServiceKey);
            }

            return;
        }

        try
        {
            if (serviceDescriptors.Count == 1)
            {
                Object? instance = keyedServiceProvider.GetKeyedService(key.ServiceType, key.ServiceKey);
                if (instance is not null)
                {
                    services.AddKeyedSingleton(key.ServiceType, key.ServiceKey, instance);
                }
            }
            else
            {
                IEnumerable<Object?> instances = keyedServiceProvider.GetKeyedServices(key.ServiceType, key.ServiceKey);
                foreach (Object? instance in instances)
                {
                    if (instance is not null)
                    {
                        services.AddKeyedSingleton(key.ServiceType, key.ServiceKey, instance);
                    }
                }
            }
        }
        catch (Exception exception)
        {
            if (logger.IsEnabled(LogLevel.Warning))
            {
                logger.Log(LogLevel.Warning, exception,
                    "Skipping forwarded keyed host singleton {ServiceType} (key: {ServiceKey}) because it could not be resolved.",
                    key.ServiceType.FullName, key.ServiceKey);
            }
        }
    }

    /// <summary>
    /// Grouping key identifying a distinct host singleton registration set by service type,
    /// keyed status, and optional service key.
    /// </summary>
    ///
    /// <param name="ServiceType">
    /// The registered service <see cref="Type"/>.
    /// </param>
    ///
    /// <param name="IsKeyed">
    /// <see langword="true"/> if the registration is keyed; otherwise, <see langword="false"/>.
    /// </param>
    ///
    /// <param name="ServiceKey">
    /// The service key for keyed registrations, or <see langword="null"/> for non-keyed registrations.
    /// </param>
    private sealed record ServiceGroupKey(Type ServiceType, Boolean IsKeyed, Object? ServiceKey);
}
