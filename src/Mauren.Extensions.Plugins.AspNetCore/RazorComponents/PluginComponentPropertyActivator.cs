using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Mauren.Extensions.Plugins.AspNetCore;

/// <summary>
/// An <see cref="IComponentPropertyActivator"/> that resolves <see cref="InjectAttribute"/>-annotated
/// Razor component properties against a composite host/plugin <see cref="IServiceProvider"/> across
/// SSR plugin endpoints, Interactive Server circuits, and host-rendered plugin child components,
/// falling back to the renderer's default <see cref="IServiceProvider"/> otherwise.
/// </summary>
internal sealed class PluginComponentPropertyActivator : IComponentPropertyActivator
{
    /// <summary>
    /// The binding flags used to inspect declared instance properties along a component's inheritance chain.
    /// </summary>
    private const BindingFlags PropertyBindingFlags =
        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    /// <summary>
    /// Cached <see cref="MethodInfo"/> for <see cref="ResolveRequiredService"/>, invoked by compiled property activators.
    /// </summary>
    private static readonly MethodInfo ResolveRequiredServiceMethod = typeof(PluginComponentPropertyActivator)
        .GetMethod(nameof(ResolveRequiredService), BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>
    /// Cached <see cref="MethodInfo"/> for <see cref="ResolveRequiredKeyedService"/>, invoked by compiled property activators.
    /// </summary>
    private static readonly MethodInfo ResolveRequiredKeyedServiceMethod = typeof(PluginComponentPropertyActivator)
            .GetMethod(nameof(ResolveRequiredKeyedService), BindingFlags.NonPublic | BindingFlags.Static)!;


    /// <summary>
    /// The shared registry used to map plugin component assemblies to their owning plugin service providers.
    /// </summary>
    private readonly PluginComponentRegistry _registry;

    /// <summary>
    /// An optional host-registered <see cref="IComponentPropertyActivator"/> decorated by this instance.
    /// </summary>
    private readonly IComponentPropertyActivator? _inner;

    /// <summary>
    /// Weak-keyed cache mapping component <see cref="Type"/> instances to compiled property-injection
    /// delegates so unloaded plugin assemblies are not rooted in memory.
    /// </summary>
    private readonly ConditionalWeakTable<Type, Action<IServiceProvider, IComponent>> _activators = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="PluginComponentPropertyActivator"/> class.
    /// </summary>
    ///
    /// <param name="registry">
    /// The shared <see cref="PluginComponentRegistry"/> used to locate plugin service providers by assembly.
    /// </param>
    ///
    /// <param name="inner">
    /// An optional existing <see cref="IComponentPropertyActivator"/> to decorate.
    /// </param>
    public PluginComponentPropertyActivator(PluginComponentRegistry registry, IComponentPropertyActivator? inner = null)
    {
        ArgumentNullException.ThrowIfNull(registry);

        _registry = registry;
        _inner = inner;
    }

    /// <summary>
    /// Registers <see cref="PluginComponentPropertyActivator"/> in <paramref name="services"/>,
    /// decorating any previously registered <see cref="IComponentPropertyActivator"/> without
    /// double-wrapping across multiple calls.
    /// </summary>
    ///
    /// <param name="services">
    /// The host application's <see cref="IServiceCollection"/>.
    /// </param>
    public static void Register(IServiceCollection services)
    {
        ServiceDescriptor? existing = services
            .Where(serviceDescriptor => !serviceDescriptor.IsKeyedService)
            .LastOrDefault(serviceDescriptor => serviceDescriptor.ServiceType == typeof(IComponentPropertyActivator));

        if (existing is null)
        {
            services.AddSingleton<IComponentPropertyActivator>(serviceProvider =>
            {
                PluginComponentRegistry registry = serviceProvider.GetRequiredService<PluginComponentRegistry>();
                return new PluginComponentPropertyActivator(registry);
            });
            return;
        }

        // Avoid double-wrapping when PluginComponentPropertyActivator is already the active (last) registration
        if (IsPluginActivatorDescriptor(existing))
        {
            return;
        }

        services.Remove(existing);

        ServiceDescriptor serviceDescriptor = new(typeof(IComponentPropertyActivator), serviceProvider =>
        {
            PluginComponentRegistry registry = serviceProvider.GetRequiredService<PluginComponentRegistry>();
            IComponentPropertyActivator propertyActivator = ResolveExisting(serviceProvider, existing);
            return new PluginComponentPropertyActivator(registry, propertyActivator);
        }, existing.Lifetime);
        services.Add(serviceDescriptor);
    }

    /// <summary>
    /// Validates that <see cref="PluginComponentPropertyActivator"/> is the active
    /// <see cref="IComponentPropertyActivator"/> registration in <paramref name="serviceProvider"/>.
    /// </summary>
    ///
    /// <param name="serviceProvider">
    /// The host application's <see cref="IServiceProvider"/>.
    /// </param>
    ///
    /// <exception cref="InvalidOperationException">
    /// Thrown when <see cref="IComponentPropertyActivator"/> is missing or was overwritten by
    /// another registration after plugin endpoint/component services were added.
    /// </exception>
    public static void EnsureActive(IServiceProvider serviceProvider)
    {
        ArgumentNullException.ThrowIfNull(serviceProvider);

        IComponentPropertyActivator? activator = serviceProvider.GetService<IComponentPropertyActivator>();
        if (activator is PluginComponentPropertyActivator)
        {
            return;
        }

        throw new InvalidOperationException(
            "Plugin component property injection is not active because IComponentPropertyActivator " +
            "was overwritten or removed after plugin services were registered. " +
            "Register custom IComponentPropertyActivator services before calling AddPluginEndpoints() or " +
            "AddPluginRazorComponents(), or call services.EnsurePluginComponentPropertyActivator() afterwards.");
    }

    /// <inheritdoc/>
    public Action<IServiceProvider, IComponent> GetActivator(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] Type componentType)
    {
        ArgumentNullException.ThrowIfNull(componentType);

        if (_inner is not null)
        {
            Action<IServiceProvider, IComponent> innerActivator = _inner.GetActivator(componentType);
            return (serviceProvider, component) =>
            {
                IServiceProvider effectiveServiceProvider = ResolveEffectiveServiceProvider(serviceProvider, componentType);
                innerActivator.Invoke(effectiveServiceProvider, component);
            };
        }

        Action<IServiceProvider, IComponent> defaultActivator = _activators.GetValue(componentType, CreateDefaultActivator);
        return (serviceProvider, component) =>
        {
            IServiceProvider effectiveServiceProvider = ResolveEffectiveServiceProvider(serviceProvider, componentType);
            defaultActivator.Invoke(effectiveServiceProvider, component);
        };
    }

    /// <summary>
    /// Resolves the effective <see cref="IServiceProvider"/> to use when injecting properties on
    /// <paramref name="componentType"/> across SSR plugin endpoints, Interactive Server circuits,
    /// and host-rendered plugin child components.
    /// </summary>
    ///
    /// <param name="hostServiceProvider">
    /// The host <see cref="IServiceProvider"/> supplied by the Blazor renderer for the current request or circuit.
    /// </param>
    ///
    /// <param name="componentType">
    /// The Razor component <see cref="Type"/> being activated.
    /// </param>
    ///
    /// <returns>
    /// The <see cref="IServiceProvider"/> to use for property injection.
    /// </returns>
    private IServiceProvider ResolveEffectiveServiceProvider(IServiceProvider hostServiceProvider, Type componentType)
    {
        PluginRequestServicesScope? ambientScope = PluginRequestServicesContext.Current;

        if (_registry.TryGetPluginProvider(componentType.Assembly, out IServiceProvider? pluginRootProvider))
        {
            // Already inside an SSR request for this exact plugin
            if (ambientScope is not null && ReferenceEquals(ambientScope.PluginRootProvider, pluginRootProvider))
            {
                return ambientScope.CompositeServices;
            }

            // Interactive Server circuit, host page rendering a plugin child component,
            // or cross-plugin child component: bind plugin scope to the active host scope
            PluginComponentScopeCache? scopeCache = hostServiceProvider.GetService<PluginComponentScopeCache>();
            if (scopeCache is not null)
            {
                return scopeCache.GetOrCreateCompositeProvider(pluginRootProvider);
            }
        }

        return ambientScope?.CompositeServices ?? hostServiceProvider;
    }

    /// <summary>
    /// Determines whether <paramref name="descriptor"/> already represents a
    /// <see cref="PluginComponentPropertyActivator"/> registration.
    /// </summary>
    ///
    /// <param name="descriptor">
    /// The <see cref="ServiceDescriptor"/> to inspect.
    /// </param>
    ///
    /// <returns>
    /// <see langword="true"/> if the descriptor registers <see cref="PluginComponentPropertyActivator"/>;
    /// otherwise, <see langword="false"/>.
    /// </returns>
    private static Boolean IsPluginActivatorDescriptor(ServiceDescriptor descriptor)
    {
        if (descriptor.ServiceType != typeof(IComponentPropertyActivator))
        {
            return false;
        }

        if (descriptor.ImplementationType == typeof(PluginComponentPropertyActivator) ||
            descriptor.ImplementationInstance is PluginComponentPropertyActivator)
        {
            return true;
        }

        // Walk DeclaringType chain to match compiler-generated lambda display classes (<>c, <>c__DisplayClass*)
        for (Type? declaringType = descriptor.ImplementationFactory?.Method.DeclaringType;
             declaringType is not null;
             declaringType = declaringType.DeclaringType)
        {
            if (declaringType == typeof(PluginComponentPropertyActivator))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Resolves an existing <see cref="IComponentPropertyActivator"/> instance from its captured
    /// <see cref="ServiceDescriptor"/>.
    /// </summary>
    ///
    /// <param name="serviceProvider">
    /// The host <see cref="IServiceProvider"/> used to instantiate the decorated activator.
    /// </param>
    ///
    /// <param name="descriptor">
    /// The original <see cref="ServiceDescriptor"/> that was replaced.
    /// </param>
    ///
    /// <returns>
    /// The resolved <see cref="IComponentPropertyActivator"/> instance.
    /// </returns>
    private static IComponentPropertyActivator ResolveExisting(IServiceProvider serviceProvider, ServiceDescriptor descriptor)
    {
        if (descriptor.ImplementationInstance is IComponentPropertyActivator instance)
        {
            return instance;
        }

        if (descriptor.ImplementationFactory is not null)
        {
            return (IComponentPropertyActivator)descriptor.ImplementationFactory(serviceProvider);
        }

        if (descriptor.ImplementationType is not null)
        {
            return (IComponentPropertyActivator)ActivatorUtilities.CreateInstance(serviceProvider, descriptor.ImplementationType);
        }

        throw new InvalidOperationException("Unsupported IComponentPropertyActivator service descriptor.");
    }

    /// <summary>
    /// Builds a property-injection delegate for all <see cref="InjectAttribute"/>-annotated
    /// writable instance properties on <paramref name="componentType"/> and its base types.
    /// </summary>
    ///
    /// <param name="componentType">
    /// The Razor component <see cref="Type"/> to inspect.
    /// </param>
    ///
    /// <returns>
    /// A delegate that populates all injectable properties on a component instance.
    /// </returns>
    private static Action<IServiceProvider, IComponent> CreateDefaultActivator(Type componentType)
    {
        // Discover all injectable properties on the provided component's type
        List<InjectableProperty> injectableProperties = DiscoverInjectableProperties(componentType);
        // If no injectable properties were found, return an empty delegate
        if (injectableProperties.Count == 0)
        {
            return static (_, _) => { };
        }

        // Define the lambda's parameters: (IServiceProvider serviceProvider, IComponent component) => ...
        ParameterExpression serviceProviderParameter = Expression.Parameter(typeof(IServiceProvider), "serviceProvider");
        ParameterExpression componentParameter = Expression.Parameter(typeof(IComponent), "component");

        // Each expression in this list becomes one statement inside the generated lambda body.
        List<Expression> statements = new(injectableProperties.Count);
        foreach ((PropertyInfo injectablePropertyInfo, Object? injectablePropertyKey) in injectableProperties)
        {
            MethodInfo setterMethodInfo = injectablePropertyInfo.SetMethod!;

            // Cast `component` to the exact type that declares the property: (DeclaringType)component.
            // Using DeclaringType (instead of componentType) is required for private/protected setters on base classes.
            UnaryExpression componentExpression = Expression.Convert(
                componentParameter,
                injectablePropertyInfo.DeclaringType!);

            // Build a call to our static helper that resolves the service (or throws if missing) and returns Object.
            // Constant expressions bake metadata directly into the lambda so no reflection happens at runtime.
            MethodCallExpression resolvedValue = injectablePropertyKey switch
            {
                // Keyed [Inject(Key = ...)] property
                not null => Expression.Call(
                    ResolveRequiredKeyedServiceMethod,
                    serviceProviderParameter,
                    Expression.Constant(injectablePropertyInfo.PropertyType, typeof(Type)),
                    Expression.Constant(injectablePropertyKey, typeof(Object)),
                    Expression.Constant(injectablePropertyInfo.Name, typeof(String)),
                    Expression.Constant(componentType.FullName ?? componentType.Name, typeof(String))),
                // Standard [Inject] property
                null => Expression.Call(
                    ResolveRequiredServiceMethod,
                    serviceProviderParameter,
                    Expression.Constant(injectablePropertyInfo.PropertyType, typeof(Type)),
                    Expression.Constant(injectablePropertyInfo.Name, typeof(String)),
                    Expression.Constant(componentType.FullName ?? componentType.Name, typeof(String))),
            };

            // Cast/unbox the returned Object to the property's actual type: (PropertyType)resolvedValue.
            UnaryExpression convertedExpression = Expression.Convert(
                resolvedValue,
                injectablePropertyInfo.PropertyType);

            // Invoke the property's set_<Name> method directly: ((DeclaringType)component).set_Property((PropertyType)resolvedValue).
            // Using Expression.Call (instead of Expression.Assign/Property) works cleanly for private and init-only setters.
            MethodCallExpression callExpression = Expression.Call(
                componentExpression,
                setterMethodInfo,
                convertedExpression);

            statements.Add(callExpression);
        }

        // Combine all setter statements into a single code block `{ stmt1; stmt2; ... }`.
        BlockExpression body = Expression.Block(statements);

        // Wrap the block into a typed lambda and compile it into executable IL:
        // (IServiceProvider serviceProvider, IComponent component) => { stmt1; stmt2; ... }
        return Expression
            .Lambda<Action<IServiceProvider, IComponent>>(body, serviceProviderParameter, componentParameter)
            .Compile();
    }

    /// <summary>
    /// Resolves a required non-keyed service for a component property, throwing if it is not registered.
    /// </summary>
    ///
    /// <param name="serviceProvider">
    /// The <see cref="IServiceProvider"/> used to resolve the service.
    /// </param>
    ///
    /// <param name="serviceType">
    /// The property's service <see cref="Type"/>.
    /// </param>
    ///
    /// <param name="propertyName">
    /// The name of the target component property.
    /// </param>
    ///
    /// <param name="componentTypeName">
    /// The full name of the component type being activated.
    /// </param>
    ///
    /// <returns>
    /// The resolved service instance.
    /// </returns>
    private static Object ResolveRequiredService(IServiceProvider serviceProvider, Type serviceType,
        String propertyName, String componentTypeName)
    {
        if (serviceProvider.GetService(serviceType) is not { } value)
        {
            throw new InvalidOperationException(String.Join(' ',
                $"Cannot provide a value for property '{propertyName}' on type '{componentTypeName}'.",
                $"There is no registered service of type '{serviceType}'."));
        }

        return value;
    }

    /// <summary>
    /// Resolves a required keyed service for a component property, throwing if the provider does not
    /// support keyed services or if the service is not registered.
    /// </summary>
    ///
    /// <param name="serviceProvider">
    /// The <see cref="IServiceProvider"/> used to resolve the service.
    /// </param>
    ///
    /// <param name="serviceType">
    /// The property's service <see cref="Type"/>.
    /// </param>
    ///
    /// <param name="serviceKey">
    /// The service key declared on <see cref="InjectAttribute.Key"/>.
    /// </param>
    ///
    /// <param name="propertyName">
    /// The name of the target component property.
    /// </param>
    ///
    /// <param name="componentTypeName">
    /// The full name of the component type being activated.
    /// </param>
    ///
    /// <returns>
    /// The resolved service instance.
    /// </returns>
    private static Object ResolveRequiredKeyedService(IServiceProvider serviceProvider, Type serviceType,
        Object serviceKey, String propertyName, String componentTypeName)
    {
        if (serviceProvider is not IKeyedServiceProvider keyedServiceProvider)
        {
            throw new InvalidOperationException(String.Join(' ',
                $"Cannot provide a value for keyed property '{propertyName}'.",
                $"The service provider does not implement IKeyedServiceProvider."));
        }

        if (keyedServiceProvider.GetKeyedService(serviceType, serviceKey) is not { } value)
        {
            throw new InvalidOperationException(String.Join(' ',
                $"Cannot provide a value for property '{propertyName}' on type '{componentTypeName}'.",
                $"There is no registered service of type '{serviceType}' and key '{serviceKey}'."));
        }

        return value;
    }

    /// <summary>
    /// Discovers all writable, non-indexer <see cref="InjectAttribute"/>-annotated instance properties
    /// declared on <paramref name="componentType"/> and its base types.
    /// </summary>
    ///
    /// <remarks>
    /// Overridden virtual setters are deduplicated by base definition so each virtual slot is
    /// populated once, while <see langword="new"/> properties that hide base-class properties are
    /// preserved so both properties are injected.
    /// </remarks>
    ///
    /// <param name="componentType">
    /// The Razor component <see cref="Type"/> to inspect.
    /// </param>
    ///
    /// <returns>
    /// A list of discovered <see cref="InjectableProperty"/> entries for <paramref name="componentType"/>.
    /// </returns>
    private static List<InjectableProperty> DiscoverInjectableProperties(Type componentType)
    {
        List<InjectableProperty> properties = [];
        HashSet<MethodInfo> seenSetterSlots = new();

        for (Type? currentType = componentType;
             currentType is not null && currentType != typeof(Object);
             currentType = currentType.BaseType)
        {
            foreach (PropertyInfo property in currentType.GetProperties(PropertyBindingFlags))
            {
                if (property.GetIndexParameters().Length != 0)
                {
                    continue;
                }

                InjectAttribute? injectAttribute = property.GetCustomAttribute<InjectAttribute>(inherit: false);
                if (injectAttribute is null)
                {
                    continue;
                }

                MethodInfo? setter = property.SetMethod;
                if (setter is null)
                {
                    continue;
                }

                // Deduplicate true virtual/override slots while keeping 'new' hidden base properties
                if (!setter.IsPrivate && !seenSetterSlots.Add(setter.GetBaseDefinition()))
                {
                    continue;
                }

                properties.Add(new InjectableProperty(property, injectAttribute.Key));
            }
        }

        return properties;
    }

    /// <summary>
    /// Represents a discovered <see cref="InjectAttribute"/>-annotated component property.
    /// </summary>
    ///
    /// <param name="Property">
    /// The target <see cref="PropertyInfo"/> to populate.
    /// </param>
    ///
    /// <param name="Key">
    /// The optional keyed service key declared on <see cref="InjectAttribute.Key"/>.
    /// </param>
    private readonly record struct InjectableProperty(PropertyInfo Property, Object? Key);
}
