using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Reflection;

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
    public Predicate<Type> ProvidesServices => (Type type) =>
    {
        // If the type's name does not end in 'Startup'
        if (type.Name.EndsWith("Startup", StringComparison.OrdinalIgnoreCase) is false)
            return false;

        // If the type is not a class or is abstract
        if (!type.IsClass || type.IsAbstract)
            return false;

        ConstructorInfo? constructorInfo = type.GetConstructor([typeof(IConfiguration)]) ?? type.GetConstructor(Type.EmptyTypes);
        if (constructorInfo is null)
            return false;

        // If the type does not have a 'void ConfigureServices(IServiceCollection _)' method
        MethodInfo? methodInfo = FindConfigureServicesMethod(type);
        if (methodInfo is null || methodInfo.ReturnType != typeof(void))
            return false;

        return true;
    };

    /// <inheritdoc/>
    public void Apply(Type type, IServiceCollection services)
    {
        Object? instance;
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

        // If the instance does not have a ConfigureServices method
        if (FindConfigureServicesMethod(type) is not MethodInfo methodInfo)
            return;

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
