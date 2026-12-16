using System.Reflection;
using System;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Mauren.Extensions.Plugins.Internal;

/// <summary>
/// The default <see cref="IServiceRegistrationStrategy"/>. Looks for a concrete class
/// whose name ends with <c>Startup</c> (case-insensitive), has a parameterless or
/// <see cref="IConfiguration"/> constructor, and exposes a public
/// <c>void ConfigureServices(IServiceCollection)</c> method.
/// </summary>
///
/// <param name="configuration">
/// The host application's <see cref="IConfiguration"/> passed to startup classes that accept it.
/// </param>
internal sealed class StartupServiceRegistrationStrategy(IConfiguration configuration) : IServiceRegistrationStrategy
{
    /// <summary>
    /// The conventional method name invoked to register plugin services.
    /// </summary>
    private const String MethodName = "ConfigureServices";

    /// <summary>
    /// The binding flags used to locate the service registration method.
    /// </summary>
    private const BindingFlags MethodBindingFlags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;

    /// <inheritdoc/>
    public Predicate<Type> ProvidesServices => type =>
    {
        // If the type is not a class or contains generic parameters
        if (!type.IsClass || type.ContainsGenericParameters)
            return false;

        // If the type's name does not end in 'Startup'
        if (!type.Name.EndsWith("Startup", StringComparison.OrdinalIgnoreCase))
            return false;

        MethodInfo? methodInfo = FindConfigureServicesMethod(type);
        if (methodInfo is null || methodInfo.ReturnType != typeof(void))
            return false;

        // If the method is static
        if (methodInfo.IsStatic)
            return true;

        // If the type is abstract
        if (type.IsAbstract)
            return false;

        ConstructorInfo? constructorInfo =
            type.GetConstructor([typeof(IConfiguration)]) ?? type.GetConstructor(Type.EmptyTypes);
        
        return constructorInfo is not null;
    };

    /// <inheritdoc/>
    public void Apply(Type type, IServiceCollection services)
    {
        if (FindConfigureServicesMethod(type) is not MethodInfo methodInfo || methodInfo.ReturnType != typeof(void))
            return;

        Object? instance = null;
        // If the `ConfigureServices` method is not static
        if (methodInfo is { IsStatic: false })
        {
            if (type.GetConstructor([typeof(IConfiguration)]) is not null)
            {
                instance = Activator.CreateInstance(type, configuration);
            }
            else if (type.GetConstructor(Type.EmptyTypes) is not null)
            {
                instance = Activator.CreateInstance(type);
            }
            else
            {
                throw new InvalidOperationException($"Could not determine appropriate constructor for {type.FullName}");
            }

            if (instance is null)
                return;
        }

        // Invoke the ConfigureServices method
        methodInfo.Invoke(instance, [services]);
    }

    /// <summary>
    /// Locates a public static or instance <c>ConfigureServices(IServiceCollection)</c> method
    /// on the specified <paramref name="type"/>.
    /// </summary>
    ///
    /// <param name="type">
    /// The plugin startup <see cref="Type"/> to inspect.
    /// </param>
    ///
    /// <returns>
    /// The matching <see cref="MethodInfo"/>, or <see langword="null"/> if none was found.
    /// </returns>
    private static MethodInfo? FindConfigureServicesMethod(Type type)
    {
        Type[] types = [typeof(IServiceCollection)];
        return type.GetMethod(MethodName, MethodBindingFlags, binder: null, types: types, modifiers: null);
    }
}
