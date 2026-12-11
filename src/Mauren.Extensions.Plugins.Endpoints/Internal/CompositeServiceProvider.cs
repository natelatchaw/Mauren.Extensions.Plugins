using System;
using System.Collections;
using System.Collections.Generic;
using Microsoft.Extensions.DependencyInjection;

namespace Mauren.Extensions.Plugins.Endpoints.Internal;

/// <summary>
/// A composite <see cref="IServiceProvider"/> that resolves services from the host's
/// request scope first and falls back to a plugin's isolated service scope when not found.
/// </summary>
///
/// <remarks>
/// Used during plugin endpoint execution so ASP.NET Core and Blazor request-scoped
/// framework services remain bound to the host HTTP request scope while plugin-specific
/// services resolve from the plugin's container.
/// </remarks>
internal sealed class CompositeServiceProvider : IServiceProvider, IKeyedServiceProvider, IServiceProviderIsService,
    IServiceProviderIsKeyedService
{
    /// <summary>
    /// The host's request <see cref="IServiceProvider"/>, queried first.
    /// </summary>
    private readonly IServiceProvider _hostServiceProvider;

    /// <summary>
    /// The plugin's per-request <see cref="IServiceProvider"/>, queried when a service is not found in the host.
    /// </summary>
    private readonly IServiceProvider _pluginServiceProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="CompositeServiceProvider"/> class.
    /// </summary>
    ///
    /// <param name="hostServiceProvider">
    /// The host's request <see cref="IServiceProvider"/>, queried first.
    /// </param>
    ///
    /// <param name="pluginServiceProvider">
    /// The plugin's scoped <see cref="IServiceProvider"/>, queried as a fallback.
    /// </param>
    public CompositeServiceProvider(IServiceProvider hostServiceProvider, IServiceProvider pluginServiceProvider)
    {
        ArgumentNullException.ThrowIfNull(hostServiceProvider);
        ArgumentNullException.ThrowIfNull(pluginServiceProvider);

        _hostServiceProvider = hostServiceProvider;
        _pluginServiceProvider = pluginServiceProvider;
    }

    /// <inheritdoc/>
    Object? IServiceProvider.GetService(Type serviceType)
    {
        if (serviceType == typeof(IServiceProvider) ||
            serviceType == typeof(IKeyedServiceProvider) ||
            serviceType == typeof(IServiceProviderIsService) ||
            serviceType == typeof(IServiceProviderIsKeyedService))
        {
            return this;
        }

        if (IsEnumerableService(serviceType))
        {
            Object? hostService = _hostServiceProvider.GetService(serviceType);
            return HasElements(hostService)
                ? hostService
                : _pluginServiceProvider.GetService(serviceType) ?? hostService;
        }

        return _hostServiceProvider.GetService(serviceType) ?? _pluginServiceProvider.GetService(serviceType);
    }

    /// <inheritdoc/>
    Object? IKeyedServiceProvider.GetKeyedService(Type serviceType, Object? serviceKey)
    {
        IKeyedServiceProvider? hostKeyedServiceProvider = _hostServiceProvider as IKeyedServiceProvider;
        IKeyedServiceProvider? pluginKeyedServiceProvider = _pluginServiceProvider as IKeyedServiceProvider;

        if (IsEnumerableService(serviceType))
        {
            Object? hostService = hostKeyedServiceProvider?.GetKeyedService(serviceType, serviceKey);

            return HasElements(hostService)
                ? hostService
                : pluginKeyedServiceProvider?.GetKeyedService(serviceType, serviceKey) ?? hostService;
        }

        return hostKeyedServiceProvider?.GetKeyedService(serviceType, serviceKey) ??
               pluginKeyedServiceProvider?.GetKeyedService(serviceType, serviceKey);
    }

    /// <inheritdoc/>
    Object IKeyedServiceProvider.GetRequiredKeyedService(Type serviceType, Object? serviceKey)
    {
        IKeyedServiceProvider self = this;

        return self.GetKeyedService(serviceType, serviceKey)
               ?? throw new InvalidOperationException(
                   $"No service for type '{serviceType}' and key '{serviceKey}' has been registered.");
    }

    /// <inheritdoc/>
    Boolean IServiceProviderIsService.IsService(Type serviceType)
    {
        if (serviceType == typeof(IServiceProvider) ||
            serviceType == typeof(IKeyedServiceProvider) ||
            serviceType == typeof(IServiceProviderIsService) ||
            serviceType == typeof(IServiceProviderIsKeyedService))
        {
            return true;
        }

        Boolean hostServiceProviderIsService = _hostServiceProvider
            .GetService<IServiceProviderIsService>()?
            .IsService(serviceType) is true;
        Boolean pluginServiceProviderIsService = _pluginServiceProvider
            .GetService<IServiceProviderIsService>()?
            .IsService(serviceType) is true;
        return hostServiceProviderIsService || pluginServiceProviderIsService;
    }

    /// <inheritdoc/>
    Boolean IServiceProviderIsKeyedService.IsKeyedService(Type serviceType, Object? serviceKey)
    {
        Boolean hostServiceProviderIsKeyedService = _hostServiceProvider
            .GetService<IServiceProviderIsKeyedService>()?
            .IsKeyedService(serviceType, serviceKey) is true;
        Boolean pluginServiceProviderIsKeyedService = _pluginServiceProvider
            .GetService<IServiceProviderIsKeyedService>()?
            .IsKeyedService(serviceType, serviceKey) is true;
        return hostServiceProviderIsKeyedService || pluginServiceProviderIsKeyedService;
    }

    /// <summary>
    /// Determines whether <paramref name="serviceType"/> is a closed <see cref="IEnumerable{T}"/> service request.
    /// </summary>
    ///
    /// <param name="serviceType">
    /// The requested service <see cref="Type"/>.
    /// </param>
    ///
    /// <returns>
    /// <see langword="true"/> if <paramref name="serviceType"/> is a closed generic <see cref="IEnumerable{T}"/>;
    /// otherwise, <see langword="false"/>.
    /// </returns>
    private static Boolean IsEnumerableService(Type serviceType) =>
        serviceType.IsGenericType &&
        serviceType.GetGenericTypeDefinition() == typeof(IEnumerable<>);

    /// <summary>
    /// Determines whether <paramref name="value"/> is an <see cref="IEnumerable"/> containing at least one element.
    /// </summary>
    ///
    /// <param name="value">
    /// The resolved service object to inspect.
    /// </param>
    ///
    /// <returns>
    /// <see langword="true"/> if <paramref name="value"/> is a non-empty <see cref="IEnumerable"/>;
    /// otherwise, <see langword="false"/>.
    /// </returns>
    private static Boolean HasElements(Object? value)
    {
        if (value is not IEnumerable enumerable)
            return false;
        
        IEnumerator enumerator = enumerable.GetEnumerator();
        try
        {
            return enumerator.MoveNext();
        }
        finally
        {
            IDisposable? disposable = enumerator as IDisposable;
            disposable?.Dispose();
        }
    }
}
