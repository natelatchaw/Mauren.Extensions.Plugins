using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Mauren.Extensions.Plugins.Endpoints.Internal;

/// <summary>
/// An <see cref="IComponentPropertyActivator"/> that resolves <see cref="InjectAttribute"/>-annotated
/// Razor component properties against the active <see cref="PluginRequestServicesContext.Current"/>
/// composite service provider when rendering a plugin endpoint, falling back to the renderer's
/// default <see cref="IServiceProvider"/> otherwise.
/// </summary>
internal sealed class PluginComponentPropertyActivator : IComponentPropertyActivator
{
    /// <summary>
    /// The binding flags used to inspect declared instance properties along a component's inheritance chain.
    /// </summary>
    private const BindingFlags PropertyBindingFlags =
        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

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
    /// <param name="inner">
    /// An optional existing <see cref="IComponentPropertyActivator"/> to decorate.
    /// </param>
    public PluginComponentPropertyActivator(IComponentPropertyActivator? inner = null)
    {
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
        // Avoid double-wrapping when AddPluginEndpoints is called for multiple contracts
        if (services.Any(IsPluginActivatorDescriptor))
        {
            return;
        }

        ServiceDescriptor? existing = services.LastOrDefault(
            (ServiceDescriptor d) => d.ServiceType == typeof(IComponentPropertyActivator));

        if (existing is null)
        {
            services.AddSingleton<IComponentPropertyActivator>(new PluginComponentPropertyActivator());
            return;
        }

        services.Remove(existing);

        services.Add(new ServiceDescriptor(
            typeof(IComponentPropertyActivator),
            (IServiceProvider sp) => new PluginComponentPropertyActivator(ResolveExisting(sp, existing)),
            existing.Lifetime));
    }

    /// <inheritdoc/>
    public Action<IServiceProvider, IComponent> GetActivator(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] Type componentType)
    {
        ArgumentNullException.ThrowIfNull(componentType);

        if (_inner is not null)
        {
            Action<IServiceProvider, IComponent> innerActivator = _inner.GetActivator(componentType);
            return (IServiceProvider serviceProvider, IComponent component) =>
            {
                innerActivator(PluginRequestServicesContext.Current ?? serviceProvider, component);
            };
        }

        Action<IServiceProvider, IComponent> defaultActivator = _activators.GetValue(componentType, CreateDefaultActivator);
        return (IServiceProvider serviceProvider, IComponent component) =>
        {
            defaultActivator(PluginRequestServicesContext.Current ?? serviceProvider, component);
        };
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
    private static Boolean IsPluginActivatorDescriptor(ServiceDescriptor descriptor) =>
        descriptor.ServiceType == typeof(IComponentPropertyActivator) &&
        (descriptor.ImplementationType == typeof(PluginComponentPropertyActivator) ||
         descriptor.ImplementationInstance is PluginComponentPropertyActivator ||
         descriptor.ImplementationFactory?.Method.DeclaringType == typeof(PluginComponentPropertyActivator));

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
        List<InjectableProperty> properties = [];
        HashSet<String> seenOverridableNames = new(StringComparer.Ordinal);

        for (Type? current = componentType; current is not null && current != typeof(Object); current = current.BaseType)
        {
            foreach (PropertyInfo property in current.GetProperties(PropertyBindingFlags))
            {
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

                // Skip base-class virtual/override properties already handled by a derived declaration
                if (setter.IsPrivate is false && seenOverridableNames.Add(property.Name) is false)
                {
                    continue;
                }

                properties.Add(new InjectableProperty(property, injectAttribute.Key));
            }
        }

        if (properties.Count == 0)
        {
            return static (_, _) => { };
        }

        InjectableProperty[] captured = properties.ToArray();

        return (IServiceProvider serviceProvider, IComponent component) =>
        {
            foreach (InjectableProperty injectable in captured)
            {
                Object? value = ResolvePropertyService(serviceProvider, injectable);
                if (value is null)
                {
                    throw new InvalidOperationException(
                        $"Cannot provide a value for property '{injectable.Property.Name}' on type '{componentType.FullName}'. " +
                        $"There is no registered service of type '{injectable.Property.PropertyType}'.");
                }

                injectable.Property.SetValue(component, value);
            }
        };
    }

    /// <summary>
    /// Resolves the service value for an <see cref="InjectableProperty"/>, supporting both
    /// standard and keyed <see cref="InjectAttribute"/> declarations.
    /// </summary>
    ///
    /// <param name="serviceProvider">
    /// The <see cref="IServiceProvider"/> used to resolve the service.
    /// </param>
    ///
    /// <param name="injectable">
    /// The metadata describing the target property and optional service key.
    /// </param>
    ///
    /// <returns>
    /// The resolved service instance, or <see langword="null"/> if not registered.
    /// </returns>
    private static Object? ResolvePropertyService(IServiceProvider serviceProvider, InjectableProperty injectable)
    {
        if (injectable.Key is null)
        {
            return serviceProvider.GetService(injectable.Property.PropertyType);
        }

        if (serviceProvider is IKeyedServiceProvider keyedServiceProvider)
        {
            return keyedServiceProvider.GetKeyedService(injectable.Property.PropertyType, injectable.Key);
        }

        throw new InvalidOperationException(
            $"Cannot provide a value for keyed property '{injectable.Property.Name}': " +
            "the service provider does not implement IKeyedServiceProvider.");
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
