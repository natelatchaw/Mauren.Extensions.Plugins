using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Reflection;

namespace Mauren.Extensions.Plugins.Endpoints
{
    /// <summary>
    /// The default <see cref="IEndpointRegistrationStrategy"/>. Looks for a concrete
    /// class whose name ends with <c>Startup</c> (case-insensitive) exposing a public
    /// <c>MapEndpoints(IEndpointRouteBuilder)</c> method.
    /// </summary>
    public class StartupEndpointRegistrationStrategy : IEndpointRegistrationStrategy
    {
        private const String MethodName = "MapEndpoints";
        private const BindingFlags MethodBindingFlags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;

        /// <inheritdoc/>
        public Predicate<Type> ProvidesEndpoints => (Type type) =>
        {
            // Skip non-class and abstract types
            if (type.IsClass is false || type.IsAbstract)
                return false;

            // Skip non-Startup classes
            if (type.Name.EndsWith("Startup", StringComparison.OrdinalIgnoreCase) is false)
                return false;

            return FindMapMethod(type) is not null;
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

        private static MethodInfo? FindMapMethod(Type type)
        {
            Type[] types = [typeof(IEndpointRouteBuilder)];
            return type.GetMethod(MethodName, MethodBindingFlags, binder: null, types: types, modifiers: null);
        }
    }
}

