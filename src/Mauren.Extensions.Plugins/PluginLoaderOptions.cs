using System;
using System.Collections.Generic;
using Microsoft.Extensions.DependencyInjection;

namespace Mauren.Extensions.Plugins;

/// <summary>
/// Options for configuring a contract-specific <see cref="IPluginLoader{TContract}"/>.
/// </summary>
public sealed class PluginLoaderOptions
{
    /// <summary>
    /// Gets or sets the strategy used to discover and register plugin services inside child containers.
    /// </summary>
    public IServiceRegistrationStrategy? ServiceRegistrationStrategy { get; set; }

    /// <summary>
    /// Gets or sets whether a default set of host infrastructure services
    /// (<c>ILoggerFactory</c>, <c>ILogger&lt;T&gt;</c>, <c>IConfiguration</c>,
    /// <c>IHostEnvironment</c>, and options services such as <c>IOptions&lt;T&gt;</c>
    /// and <c>IOptionsMonitor&lt;T&gt;</c>) is automatically made available in each
    /// plugin's child container. Defaults to <see langword="true"/>.
    /// </summary>
    public Boolean IncludeDefaultHostServices { get; set; } = true;

    /// <summary>
    /// Gets the set of additional host service types to forward from the host container
    /// into each plugin's child container.
    /// </summary>
    internal HashSet<Type> ForwardedHostServices { get; } = [];
    
    /// <summary>
    /// Gets the set of additional keyed host service registrations to forward from the host container
    /// into each plugin's child container.
    /// </summary>
    internal HashSet<(Type ServiceType, Object? ServiceKey)> ForwardedKeyedHostServices { get; } = [];

    /// <summary>
    /// Gets or sets an optional collection of explicit <see cref="ServiceDescriptor"/> instances
    /// to copy or propagate into loaded plugin child containers.
    /// </summary>
    internal IEnumerable<ServiceDescriptor>? HostServiceDescriptors { get; private set; }
    
    /// <summary>
    /// Per-contract delegates configuring <see cref="PluginAssemblySharingOptions"/> on top of
    /// the global DI defaults.
    /// </summary>
    internal List<Action<PluginAssemblySharingOptions>> AssemblySharingConfigurators { get; } = [];
    
    /// <summary>
    /// Gets a delegate that lazily creates or resolves a contract-specific
    /// <see cref="IPluginLoadContextFactory"/> overriding the default factory registered in dependency injection.
    /// </summary>
    internal Func<IServiceProvider, PluginAssemblySharingOptions, IPluginLoadContextFactory>? LoadContextFactoryProvider { get; private set; }

    /// <summary>
    /// Indicates whether the factory created by <see cref="LoadContextFactoryProvider"/> was constructed
    /// by this options instance and should be disposed when the owning <see cref="PluginLoader{TContract}"/> is disposed.
    /// </summary>
    internal Boolean OwnsLoadContextFactory { get; private set; }

    /// <summary>
    /// Initializes a new instance of the <see cref="PluginLoaderOptions"/> class.
    /// </summary>
    internal PluginLoaderOptions() { }

    /// <summary>
    /// Adds a host service type to be forwarded into each plugin's child container.
    /// </summary>
    ///
    /// <typeparam name="TService">
    /// The service type registered in the host container to forward.
    /// </typeparam>
    ///
    /// <returns>
    /// This <see cref="PluginLoaderOptions"/> instance for chaining.
    /// </returns>
    public PluginLoaderOptions ForwardHostService<TService>() => ForwardHostService(typeof(TService));

    /// <summary>
    /// Adds a host service type to be forwarded into each plugin's child container.
    /// </summary>
    ///
    /// <param name="serviceType">
    /// The service type registered in the host container to forward. It may be a closed type
    /// or an open generic type definition.
    /// </param>
    ///
    /// <returns>
    /// This <see cref="PluginLoaderOptions"/> instance for chaining.
    /// </returns>
    public PluginLoaderOptions ForwardHostService(Type serviceType)
    {
        ArgumentNullException.ThrowIfNull(serviceType);

        ForwardedHostServices.Add(serviceType);
        return this;
    }
    
    /// <summary>
    /// Adds a keyed host service registration to be forwarded into each plugin's child container.
    /// </summary>
    ///
    /// <typeparam name="TService">
    /// The service type registered in the host container to forward.
    /// </typeparam>
    ///
    /// <param name="serviceKey">
    /// The service key associated with the registration to forward.
    /// </param>
    ///
    /// <returns>
    /// This <see cref="PluginLoaderOptions"/> instance for chaining.
    /// </returns>
    public PluginLoaderOptions ForwardKeyedHostService<TService>(Object? serviceKey)
        => ForwardKeyedHostService(typeof(TService), serviceKey);

    /// <summary>
    /// Adds a keyed host service registration to be forwarded into each plugin's child container.
    /// </summary>
    ///
    /// <param name="serviceType">
    /// The service type registered in the host container to forward. It may be a closed type
    /// or an open generic type definition.
    /// </param>
    ///
    /// <param name="serviceKey">
    /// The service key associated with the registration to forward.
    /// </param>
    ///
    /// <returns>
    /// This <see cref="PluginLoaderOptions"/> instance for chaining.
    /// </returns>
    public PluginLoaderOptions ForwardKeyedHostService(Type serviceType, Object? serviceKey)
    {
        ArgumentNullException.ThrowIfNull(serviceType);

        ForwardedKeyedHostServices.Add((serviceType, serviceKey));
        return this;
    }

    /// <summary>
    /// Sets explicit <see cref="ServiceDescriptor"/> instances to copy or propagate into
    /// loaded plugin child containers.
    /// </summary>
    ///
    /// <param name="descriptors">
    /// The explicit service descriptors to propagate.
    /// </param>
    ///
    /// <returns>
    /// This <see cref="PluginLoaderOptions"/> instance for chaining.
    /// </returns>
    public PluginLoaderOptions UseHostServiceDescriptors(params IEnumerable<ServiceDescriptor> descriptors)
    {
        ArgumentNullException.ThrowIfNull(descriptors);

        HostServiceDescriptors = descriptors;
        return this;
    }
    
    /// <summary>
    /// Configures assembly sharing options for this plugin contract on top of any global defaults
    /// registered via <c>ConfigurePluginAssemblySharing</c>.
    /// </summary>
    ///
    /// <param name="configure">
    /// A callback to configure <see cref="PluginAssemblySharingOptions"/>.
    /// </param>
    ///
    /// <returns>
    /// This <see cref="PluginLoaderOptions"/> instance for chaining.
    /// </returns>
    public PluginLoaderOptions ConfigureAssemblySharing(Action<PluginAssemblySharingOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);

        AssemblySharingConfigurators.Add(configure);
        return this;
    }

    /// <summary>
    /// Configures a contract-specific <see cref="IPluginLoadContextFactory"/> overriding the
    /// default factory registered in dependency injection. The caller retains lifetime ownership
    /// of <paramref name="factory"/>.
    /// </summary>
    ///
    /// <param name="factory">
    /// The <see cref="IPluginLoadContextFactory"/> to use for this plugin contract.
    /// </param>
    ///
    /// <returns>
    /// This <see cref="PluginLoaderOptions"/> instance for chaining.
    /// </returns>
    public PluginLoaderOptions UseLoadContextFactory(IPluginLoadContextFactory factory)
    {
        ArgumentNullException.ThrowIfNull(factory);

        LoadContextFactoryProvider = (_, _) => factory;
        OwnsLoadContextFactory = false;
        return this;
    }

    /// <summary>
    /// Configures this plugin contract to load managed assemblies (and optional PDB symbols)
    /// into memory via <see cref="InMemoryPluginLoadContextFactory"/> so managed files on disk
    /// are never locked.
    /// </summary>
    ///
    /// <param name="loadSymbols">
    /// <see langword="true"/> to load sibling <c>.pdb</c> symbol files when present;
    /// otherwise, <see langword="false"/>. Defaults to <see langword="true"/>.
    /// </param>
    ///
    /// <returns>
    /// This <see cref="PluginLoaderOptions"/> instance for chaining.
    /// </returns>
    public PluginLoaderOptions UseInMemoryLoading(Boolean loadSymbols = true)
    {
        LoadContextFactoryProvider = (_, sharingOptions) =>
            new InMemoryPluginLoadContextFactory(loadSymbols, sharingOptions);
        OwnsLoadContextFactory = true;
        return this;
    }

    /// <summary>
    /// Configures this plugin contract to copy plugin directories into isolated shadow-copy
    /// folders via <see cref="ShadowCopyPluginLoadContextFactory"/> before loading, leaving
    /// original managed and native files unlocked on disk.
    /// </summary>
    ///
    /// <param name="configure">
    /// An optional callback to configure <see cref="ShadowCopyOptions"/>.
    /// </param>
    ///
    /// <returns>
    /// This <see cref="PluginLoaderOptions"/> instance for chaining.
    /// </returns>
    public PluginLoaderOptions UseShadowCopying(Action<ShadowCopyOptions>? configure = null)
    {
        LoadContextFactoryProvider = (_, sharingOptions) =>
        {
            ShadowCopyOptions shadowCopyOptions = new();
            configure?.Invoke(shadowCopyOptions);
            return new ShadowCopyPluginLoadContextFactory(shadowCopyOptions, sharingOptions);
        };
        OwnsLoadContextFactory = true;
        return this;
    }
}
