using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.AspNetCore.Components;

namespace Mauren.Extensions.Plugins.Endpoints.Internal;

/// <summary>
/// Reflection extension methods for safely inspecting plugin assemblies.
/// </summary>
internal static class AssemblyExtensions
{
    /// <summary>
    /// Returns all types defined in <paramref name="assembly"/> that can be loaded,
    /// tolerating partial <see cref="ReflectionTypeLoadException"/> failures caused by
    /// missing optional dependencies.
    /// </summary>
    ///
    /// <param name="assembly">
    /// The <see cref="Assembly"/> to inspect for loadable types.
    /// </param>
    ///
    /// <returns>
    /// An <see cref="IEnumerable{T}"/> of successfully loaded <see cref="Type"/> instances.
    /// </returns>
    public static IEnumerable<Type> GetLoadableTypes(this Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException exception)
        {
            return exception.Types.OfType<Type>();
        }
    }

    /// <summary>
    /// Determines whether <paramref name="assembly"/> contains at least one public, concrete
    /// <see cref="IComponent"/> decorated with <see cref="RouteAttribute"/>.
    /// </summary>
    ///
    /// <param name="assembly">
    /// The <see cref="Assembly"/> to inspect.
    /// </param>
    ///
    /// <returns>
    /// <see langword="true"/> if <paramref name="assembly"/> defines at least one routable Razor component;
    /// otherwise, <see langword="false"/>.
    /// </returns>
    public static Boolean HasRoutableComponents(this Assembly assembly) => assembly.GetLoadableTypes().Any(type =>
        // Filter to non-abstract, non-generic public classes
        type is { IsClass: true, IsAbstract: false, IsPublic: true, ContainsGenericParameters: false } &&
        typeof(IComponent).IsAssignableFrom(type) &&
        type.IsDefined(typeof(RouteAttribute), inherit: false));
}
