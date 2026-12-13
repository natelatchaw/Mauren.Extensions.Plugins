using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Reflection;

namespace Mauren.Extensions.Plugins.Endpoints.Internal;

/// <summary>
/// The default <see cref="IEndpointRegistrationStrategy"/>. Looks for a concrete
/// class whose name ends with <c>Startup</c> (case-insensitive) exposing a public
/// <c>MapEndpoints(IEndpointRouteBuilder)</c> method.
/// </summary>
internal sealed class StartupEndpointRegistrationStrategy : IEndpointRegistrationStrategy
{
    /// <summary>
    /// The conventional method name invoked to map plugin endpoints.
    /// </summary>
    private const String MethodName = "MapEndpoints";

    /// <summary>
    /// The binding flags used to locate the endpoint mapping method.
    /// </summary>
    private const BindingFlags MethodBindingFlags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;

    /// <inheritdoc/>
    public Predicate<Type> ProvidesEndpoints => type =>
    {
        // If the type is not a class or contains generic parameters
        if (!type.IsClass || type.ContainsGenericParameters)
            return false;

        // If the type's name does not end in 'Startup'
        if (!type.Name.EndsWith("Startup", StringComparison.OrdinalIgnoreCase))
            return false;
        
        MethodInfo? mapMethod = FindMapMethod(type);
        if (mapMethod is null || mapMethod.ReturnType != typeof(void))
            return false;

        // If the type is abstract and the map method is not static
        if (type is { IsAbstract: true } && mapMethod is { IsStatic: false })
            return false;

        return true;
    };

    /// <inheritdoc/>
    public void Apply(Type type, IEndpointRouteBuilder endpoints)
    {
        if (FindMapMethod(type) is not MethodInfo mapMethod)
            return;

        Object? instance = mapMethod.IsStatic switch
        {
            true => null,
            false => ActivatorUtilities.CreateInstance(endpoints.ServiceProvider, type),
        };

        // Invoke the 'MapEndpoints' method
        mapMethod.Invoke(instance, [endpoints]);
    }

    /// <summary>
    /// Locates a public static or instance <c>MapEndpoints(IEndpointRouteBuilder)</c> method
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
    private static MethodInfo? FindMapMethod(Type type)
    {
        Type[] types = [typeof(IEndpointRouteBuilder)];
        return type.GetMethod(MethodName, MethodBindingFlags, binder: null, types: types, modifiers: null);
    }
}
