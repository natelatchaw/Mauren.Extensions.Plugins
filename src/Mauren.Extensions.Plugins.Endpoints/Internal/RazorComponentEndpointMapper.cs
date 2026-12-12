using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Endpoints;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Mauren.Extensions.Plugins.Endpoints.Internal;

/// <summary>
/// Discovers routable Razor <see cref="IComponent"/> types in a plugin's assemblies and
/// maps them as ASP.NET Core Razor Component endpoints hosted inside <typeparamref name="TRootComponent"/>.
/// </summary>
///
/// <typeparam name="TRootComponent">
/// The host application's root Razor component type (for example, <c>App</c>).
/// </typeparam>
internal sealed class RazorComponentEndpointMapper<TRootComponent> : IPluginEndpointMapper
    where TRootComponent : IComponent
{
    /// <summary>
    /// Synchronizes access to <see cref="_configurations"/>.
    /// </summary>
    private readonly Lock _lock = new();

    /// <summary>
    /// Callbacks applied to each generated <see cref="RazorComponentsEndpointConventionBuilder"/>.
    /// </summary>
    private readonly List<Action<RazorComponentsEndpointConventionBuilder>> _configurations = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="RazorComponentEndpointMapper{TRootComponent}"/> class.
    /// </summary>
    ///
    /// <param name="configure">
    /// An optional delegate to apply conventions to the generated
    /// <see cref="RazorComponentsEndpointConventionBuilder"/>.
    /// </param>
    public RazorComponentEndpointMapper(Action<RazorComponentsEndpointConventionBuilder>? configure = null)
    {
        if (configure is not null)
        {
            _configurations.Add(configure);
        }
    }

    /// <summary>
    /// Appends a configuration callback to apply to future (and remapped) Razor component endpoint builds.
    /// </summary>
    ///
    /// <param name="configure">
    /// The delegate to invoke on each generated <see cref="RazorComponentsEndpointConventionBuilder"/>.
    /// </param>
    internal void AddConfiguration(Action<RazorComponentsEndpointConventionBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);

        lock (_lock)
        {
            _configurations.Add(configure);
        }
    }

    /// <inheritdoc/>
    void IPluginEndpointMapper.MapEndpoints(IReadOnlyCollection<Assembly> assemblies, IEndpointRouteBuilder endpoints,
        IServiceProvider hostServices)
    {
        HashSet<Assembly> componentAssemblies = [];

        foreach (Assembly assembly in assemblies)
        {
            if (assembly.HasRoutableComponents())
            {
                componentAssemblies.Add(assembly);
            }
        }

        if (componentAssemblies.Count == 0)
        {
            return;
        }

        Action<RazorComponentsEndpointConventionBuilder>[] configurations;
        lock (_lock)
        {
            configurations = [.. _configurations];
        }

        // Initialize a temporary endpoint route builder via the host ServiceProvider
        HostEndpointRouteBuilder tempBuilder = new(hostServices);

        try
        {
            // Map the root component's Razor components, as well as components in the other assemblies
            RazorComponentsEndpointConventionBuilder conventionBuilder = tempBuilder
                .MapRazorComponents<TRootComponent>()
                .AddAdditionalAssemblies(componentAssemblies.ToArray());

            // Apply all conventions configured by the host
            foreach (Action<RazorComponentsEndpointConventionBuilder> configure in configurations)
            {
                configure.Invoke(conventionBuilder);
            }

            List<Endpoint> pluginPageEndpoints = tempBuilder.DataSources
                .SelectMany((EndpointDataSource endpointDataSource) => endpointDataSource.Endpoints)
                // Filter to concrete endpoints whose metadata indicates they are from a plugin component assembly
                .Where((Endpoint endpoint) =>
                    endpoint.Metadata.GetMetadata<ComponentTypeMetadata>() is { Type: { IsAbstract: false, Assembly: { } assembly } } &&
                    componentAssemblies.Contains(assembly))
                .ToList();

            if (pluginPageEndpoints.Count > 0)
            {
                // Initialize a new endpoint data source from the discovered endpoints
                DefaultEndpointDataSource dataSource = new DefaultEndpointDataSource(pluginPageEndpoints);
                // Add the created data source to the endpoint route builder's data sources
                endpoints.DataSources.Add(dataSource);
            }
        }
        finally
        {
            // Iterate over each data source in the temporary endpoint route builder
            foreach (EndpointDataSource endpointDataSource in tempBuilder.DataSources)
            {
                // Get the data source as an IDisposable, if applicable
                IDisposable? disposable = endpointDataSource as IDisposable;
                // Dispose the data source
                disposable?.Dispose();
            }
        }
    }
}

/// <summary>
/// A lightweight <see cref="IEndpointRouteBuilder"/> backed by the host's
/// <see cref="IServiceProvider"/>, used to capture endpoints generated by
/// <see cref="RazorComponentsEndpointRouteBuilderExtensions.MapRazorComponents{TRootComponent}"/>
/// before filtering them to plugin-owned components.
/// </summary>
file sealed class HostEndpointRouteBuilder : IEndpointRouteBuilder
{
    /// <summary>
    /// The host application's <see cref="IServiceProvider"/>.
    /// </summary>
    private readonly IServiceProvider _serviceProvider;

    /// <summary>
    /// The collected <see cref="EndpointDataSource"/> instances registered during temporary component mapping.
    /// </summary>
    private readonly List<EndpointDataSource> _dataSources = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="HostEndpointRouteBuilder"/> class.
    /// </summary>
    ///
    /// <param name="serviceProvider">
    /// The host application's <see cref="IServiceProvider"/>.
    /// </param>
    public HostEndpointRouteBuilder(IServiceProvider serviceProvider)
    {
        _serviceProvider = serviceProvider;
    }

    /// <inheritdoc/>
    IServiceProvider IEndpointRouteBuilder.ServiceProvider => _serviceProvider;

    /// <inheritdoc/>
    ICollection<EndpointDataSource> IEndpointRouteBuilder.DataSources => _dataSources;

    /// <inheritdoc/>
    IApplicationBuilder IEndpointRouteBuilder.CreateApplicationBuilder() => new ApplicationBuilder(_serviceProvider);

    /// <summary>
    /// Gets the collection of <see cref="EndpointDataSource"/> instances registered on this builder.
    /// </summary>
    public IReadOnlyList<EndpointDataSource> DataSources => _dataSources;
}
