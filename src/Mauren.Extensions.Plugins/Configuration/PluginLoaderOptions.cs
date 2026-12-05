using Mauren.Extensions.Plugins.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;

namespace Mauren.Extensions.Plugins.Configuration
{
    /// <summary>
    /// Options for configuring a contract-specific <see cref="IPluginLoader{TContract}"/>.
    /// </summary>
    public class PluginLoaderOptions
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
        public ISet<Type> ForwardedHostServiceTypes { get; } = new HashSet<Type>();

        /// <summary>
        /// Gets or sets an optional collection of explicit <see cref="ServiceDescriptor"/> instances
        /// to copy or propagate into loaded plugin child containers.
        /// </summary>
        public IEnumerable<ServiceDescriptor>? HostServiceDescriptors { get; set; }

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
        /// The service type registered in the host container to forward. May be a closed type
        /// or an open generic type definition.
        /// </param>
        ///
        /// <returns>
        /// This <see cref="PluginLoaderOptions"/> instance for chaining.
        /// </returns>
        public PluginLoaderOptions ForwardHostService(Type serviceType)
        {
            ArgumentNullException.ThrowIfNull(serviceType);

            ForwardedHostServiceTypes.Add(serviceType);
            return this;
        }
    }
}
