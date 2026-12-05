using Mauren.Extensions.Plugins.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Reflection;

namespace Mauren.Extensions.Plugins.Strategies
{
    /// <summary>
    /// The default <see cref="IServiceRegistrationStrategy"/>. Looks for a concrete class
    /// whose name ends with <c>Startup</c> (case-insensitive), has a parameterless or
    /// <see cref="IConfiguration"/> constructor, and exposes a public
    /// <c>void ConfigureServices(IServiceCollection)</c> method.
    /// </summary>
    public class StartupClass(IConfiguration configuration) : IServiceRegistrationStrategy
    {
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

            String name = "ConfigureServices";
            BindingFlags bindingFlags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;
            Binder? binder = null;
            Type[] types = [typeof(IServiceCollection)];
            ParameterModifier[]? modifiers = null;
            // If the type does not have a 'void ConfigureServices(IServiceCollection _)' method
            MethodInfo? methodInfo = type.GetMethod(name, bindingFlags, binder, types, modifiers);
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

            String methodName = "ConfigureServices";
            BindingFlags methodBindingFlags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;
            Binder? methodBinder = null;
            Type[] methodTypes = [typeof(IServiceCollection)];
            ParameterModifier[]? methodModifiers = null;
            // If the instance does not have a ConfigureServices method
            if (type.GetMethod(methodName, methodBindingFlags, methodBinder, methodTypes, methodModifiers) is not MethodInfo methodInfo)
                return;

            // Invoke the ConfigureServices method
            methodInfo.Invoke(instance, [services]);
        }
    }
}
