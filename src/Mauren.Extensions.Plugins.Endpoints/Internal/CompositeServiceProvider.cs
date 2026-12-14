using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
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
/// <para>
/// Resolving <see cref="IServiceScopeFactory"/> returns a composite scope factory when both providers
/// expose one, creating paired host and plugin scopes and disposing the plugin scope before the host scope.
/// </para>
/// <para>
/// Resolving <see cref="IEnumerable{T}"/> (keyed or unkeyed) merges host items followed by plugin items,
/// deduplicating reference-type instances by reference equality while preserving duplicate value types.
/// </para>
/// </remarks>
internal sealed class CompositeServiceProvider : IServiceProvider, IKeyedServiceProvider, IServiceProviderIsService,
    IServiceProviderIsKeyedService
{
    /// <summary>
    /// The host's request <see cref="IServiceProvider"/>, queried first.
    /// </summary>
    private readonly IServiceProvider _hostServiceProvider;

    /// <summary>
    /// The host's <see cref="IKeyedServiceProvider"/>, cached when supported by <see cref="_hostServiceProvider"/>.
    /// </summary>
    private readonly IKeyedServiceProvider? _hostKeyedServiceProvider;

    /// <summary>
    /// The host's <see cref="IServiceProviderIsService"/>, cached when available.
    /// </summary>
    private readonly IServiceProviderIsService? _hostServiceProviderIsService;

    /// <summary>
    /// The host's <see cref="IServiceProviderIsKeyedService"/>, cached when available.
    /// </summary>
    private readonly IServiceProviderIsKeyedService? _hostServiceProviderIsKeyedService;

    /// <summary>
    /// The host's <see cref="IServiceScopeFactory"/>, cached when available.
    /// </summary>
    private readonly IServiceScopeFactory? _hostServiceScopeFactory;

    /// <summary>
    /// The plugin's per-request <see cref="IServiceProvider"/>, queried when a service is not found in the host.
    /// </summary>
    private readonly IServiceProvider _pluginServiceProvider;

    /// <summary>
    /// The plugin's <see cref="IKeyedServiceProvider"/>, cached when supported by <see cref="_pluginServiceProvider"/>.
    /// </summary>
    private readonly IKeyedServiceProvider? _pluginKeyedServiceProvider;

    /// <summary>
    /// The plugin's <see cref="IServiceProviderIsService"/>, cached when available.
    /// </summary>
    private readonly IServiceProviderIsService? _pluginServiceProviderIsService;

    /// <summary>
    /// The plugin's <see cref="IServiceProviderIsKeyedService"/>, cached when available.
    /// </summary>
    private readonly IServiceProviderIsKeyedService? _pluginServiceProviderIsKeyedService;

    /// <summary>
    /// The plugin's <see cref="IServiceScopeFactory"/>, cached when available.
    /// </summary>
    private readonly IServiceScopeFactory? _pluginServiceScopeFactory;

    /// <summary>
    /// Cached composite <see cref="IServiceScopeFactory"/> created lazily when both providers supply one.
    /// </summary>
    private IServiceScopeFactory? _compositeServiceScopeFactory;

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
        _hostKeyedServiceProvider = hostServiceProvider as IKeyedServiceProvider;
        _hostServiceProviderIsService = hostServiceProvider as IServiceProviderIsService ??
                         hostServiceProvider.GetService<IServiceProviderIsService>();
        _hostServiceProviderIsKeyedService = hostServiceProvider as IServiceProviderIsKeyedService ??
                              hostServiceProvider.GetService<IServiceProviderIsKeyedService>();
        _hostServiceScopeFactory = hostServiceProvider.GetService<IServiceScopeFactory>();

        _pluginServiceProvider = pluginServiceProvider;
        _pluginKeyedServiceProvider = pluginServiceProvider as IKeyedServiceProvider;
        _pluginServiceProviderIsService = pluginServiceProvider as IServiceProviderIsService ??
                           pluginServiceProvider.GetService<IServiceProviderIsService>();
        _pluginServiceProviderIsKeyedService = pluginServiceProvider as IServiceProviderIsKeyedService ??
                                pluginServiceProvider.GetService<IServiceProviderIsKeyedService>();
        _pluginServiceScopeFactory = pluginServiceProvider.GetService<IServiceScopeFactory>();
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

        if (serviceType == typeof(IServiceScopeFactory))
        {
            if (_hostServiceScopeFactory is not null && _pluginServiceScopeFactory is not null)
            {
                return _compositeServiceScopeFactory ??=
                    new CompositeServiceScopeFactory(_hostServiceScopeFactory, _pluginServiceScopeFactory);
            }
            
            return _hostServiceScopeFactory ?? _pluginServiceScopeFactory;
        }

        if (IsEnumerableService(serviceType))
        {
            Object? hostService = _hostServiceProvider.GetService(serviceType);
            Object? pluginService = _pluginServiceProvider.GetService(serviceType);
            return MergeEnumerables(serviceType, hostService, pluginService);
        }

        return _hostServiceProvider.GetService(serviceType) ?? _pluginServiceProvider.GetService(serviceType);
    }

    /// <inheritdoc/>
    Object? IKeyedServiceProvider.GetKeyedService(Type serviceType, Object? serviceKey)
    {
        if (IsEnumerableService(serviceType))
        {
            Object? hostService = _hostKeyedServiceProvider?.GetKeyedService(serviceType, serviceKey);
            Object? pluginService = _pluginKeyedServiceProvider?.GetKeyedService(serviceType, serviceKey);
            return MergeEnumerables(serviceType, hostService, pluginService);
        }

        return _hostKeyedServiceProvider?.GetKeyedService(serviceType, serviceKey) ??
               _pluginKeyedServiceProvider?.GetKeyedService(serviceType, serviceKey);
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

        if (serviceType == typeof(IServiceScopeFactory))
        {
            return _hostServiceScopeFactory is not null || _pluginServiceScopeFactory is not null;
        }

        Boolean hostServiceProviderIsService = _hostServiceProviderIsService?
            .IsService(serviceType) is true;
        Boolean pluginServiceProviderIsService = _pluginServiceProviderIsService?
            .IsService(serviceType) is true;
        return hostServiceProviderIsService || pluginServiceProviderIsService;
    }

    /// <inheritdoc/>
    Boolean IServiceProviderIsKeyedService.IsKeyedService(Type serviceType, Object? serviceKey)
    {
        Boolean hostServiceProviderIsKeyedService = _hostServiceProviderIsKeyedService?
            .IsKeyedService(serviceType, serviceKey) is true;
        Boolean pluginServiceProviderIsKeyedService = _pluginServiceProviderIsKeyedService?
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
    /// Merges resolved host and plugin <see cref="IEnumerable{T}"/> results into a typed <see cref="List{T}"/>,
    /// preserving host-then-plugin order and deduplicating reference types by reference equality.
    /// </summary>
    ///
    /// <param name="enumerableServiceType">
    /// The closed generic <see cref="IEnumerable{T}"/> service <see cref="Type"/>.
    /// </param>
    ///
    /// <param name="hostService">
    /// The enumerable resolved from the host provider, or <see langword="null"/> if unavailable.
    /// </param>
    ///
    /// <param name="pluginService">
    /// The enumerable resolved from the plugin provider, or <see langword="null"/> if unavailable.
    /// </param>
    ///
    /// <returns>
    /// The non-null side when only one provider resolved a value, a merged <see cref="List{T}"/> when both did,
    /// or <see langword="null"/> when neither did.
    /// </returns>
    private static Object? MergeEnumerables(Type enumerableServiceType, Object? hostService, Object? pluginService)
    {
        // Fast paths when only one side resolved a value
        if (hostService is null) return pluginService;
        if (pluginService is null) return hostService;

        Type elementType = enumerableServiceType.GetGenericArguments()[0];
        Type listType = typeof(List<>).MakeGenericType(elementType);
        IList merged = (IList)Activator.CreateInstance(listType)!;
        
        // Only deduplicate reference types so forwarded host singletons aren't returned twice;
        // value types may have intentional duplicate registrations.
        Boolean shouldDeduplicate = !elementType.IsValueType;
        HashSet<Object>? seen = shouldDeduplicate ? new HashSet<Object>(ReferenceEqualityComparer.Instance) : null;

        if (hostService is IEnumerable hostEnumerable)
        {
            foreach (Object? item in hostEnumerable)
            {
                if (item is not null && seen is not null)
                {
                    seen.Add(item);
                }

                merged.Add(item);
            }
        }

        if (pluginService is IEnumerable pluginEnumerable)
        {
            foreach (Object? item in pluginEnumerable)
            {
                if (item is not null && seen is not null && !seen.Add(item))
                {
                    continue;
                }

                merged.Add(item);
            }
        }

        return merged;
    }
}

/// <summary>
/// An <see cref="IServiceScopeFactory"/> that creates paired host and plugin scopes and exposes them
/// through a <see cref="CompositeServiceProvider"/>.
/// </summary>
file sealed class CompositeServiceScopeFactory : IServiceScopeFactory
{
    /// <summary>
    /// The host container's <see cref="IServiceScopeFactory"/>.
    /// </summary>
    private readonly IServiceScopeFactory _hostServiceScopeFactory;

    /// <summary>
    /// The plugin container's <see cref="IServiceScopeFactory"/>.
    /// </summary>
    private readonly IServiceScopeFactory _pluginServiceScopeFactory;

    /// <summary>
    /// Initializes a new instance of the <see cref="CompositeServiceScopeFactory"/> class.
    /// </summary>
    ///
    /// <param name="hostServiceScopeFactory">
    /// The host container's <see cref="IServiceScopeFactory"/>.
    /// </param>
    ///
    /// <param name="pluginServiceScopeFactory">
    /// The plugin container's <see cref="IServiceScopeFactory"/>.
    /// </param>
    public CompositeServiceScopeFactory(IServiceScopeFactory hostServiceScopeFactory,
        IServiceScopeFactory pluginServiceScopeFactory)
    {
        _hostServiceScopeFactory = hostServiceScopeFactory;
        _pluginServiceScopeFactory = pluginServiceScopeFactory;
    }

    /// <inheritdoc/>
    IServiceScope IServiceScopeFactory.CreateScope()
    {
        IServiceScope hostServiceScope = _hostServiceScopeFactory.CreateScope();
        try
        {
            IServiceScope pluginServiceScope = _pluginServiceScopeFactory.CreateScope();
            return new CompositeServiceScope(hostServiceScope, pluginServiceScope);
        }
        catch
        {
            hostServiceScope.Dispose();
            throw;
        }
    }
}

/// <summary>
/// Pairs a host <see cref="IServiceScope"/> and a plugin <see cref="IServiceScope"/> so both resolve
/// through a <see cref="CompositeServiceProvider"/> and are disposed together (plugin scope first).
/// </summary>
file sealed class CompositeServiceScope : IServiceScope, IAsyncDisposable
{
    /// <summary>
    /// The host <see cref="IServiceScope"/>.
    /// </summary>
    private readonly IServiceScope _hostServiceScope;

    /// <summary>
    /// The plugin <see cref="IServiceScope"/>.
    /// </summary>
    private readonly IServiceScope _pluginServiceScope;

    /// <inheritdoc/>
    public IServiceProvider ServiceProvider { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="CompositeServiceScope"/> class.
    /// </summary>
    ///
    /// <param name="hostServiceScope">
    /// The host <see cref="IServiceScope"/>.
    /// </param>
    ///
    /// <param name="pluginServiceScope">
    /// The plugin <see cref="IServiceScope"/>.
    /// </param>
    public CompositeServiceScope(IServiceScope hostServiceScope, IServiceScope pluginServiceScope)
    {
        _hostServiceScope = hostServiceScope;
        _pluginServiceScope = pluginServiceScope;

        ServiceProvider =
            new CompositeServiceProvider(hostServiceScope.ServiceProvider, pluginServiceScope.ServiceProvider);
    }

    /// <inheritdoc/>
    void IDisposable.Dispose()
    {
        // Dispose plugin scope first in case plugin services reference host services;
        // always ensure host scope is disposed even if plugin scope disposal throws.
        try
        {
            _pluginServiceScope.Dispose();
        }
        finally
        {
            _hostServiceScope.Dispose();
        }
    }

    /// <inheritdoc/>
    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        try
        {
            if (_pluginServiceScope is IAsyncDisposable pluginAsyncDisposable)
            {
                await pluginAsyncDisposable.DisposeAsync().ConfigureAwait(false);
            }
            else
            {
                _pluginServiceScope.Dispose();
            }
        }
        finally
        {
            if (_hostServiceScope is IAsyncDisposable hostAsyncDisposable)
            {
                await hostAsyncDisposable.DisposeAsync().ConfigureAwait(false);
            }
            else
            {
                _hostServiceScope.Dispose();
            }
        }
    }
}
