using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace Mauren.Extensions.Plugins.Internal;

/// <summary>
/// Reflection extension methods for safely inspecting exported types in plugin assemblies.
/// </summary>
internal static class AssemblyExtensions
{
    /// <summary>
    /// Returns all exported types from <paramref name="assembly"/> that can be loaded,
    /// tolerating partial <see cref="ReflectionTypeLoadException"/> failures caused by
    /// missing optional dependencies.
    /// </summary>
    ///
    /// <param name="assembly">
    /// The <see cref="Assembly"/> to inspect for loadable exported types.
    /// </param>
    ///
    /// <returns>
    /// An <see cref="IEnumerable{T}"/> of successfully loaded public <see cref="Type"/> instances.
    /// </returns>
    public static IEnumerable<Type> GetLoadableExportedTypes(this Assembly assembly)
    {
        try
        {
            return assembly.GetExportedTypes();
        }
        catch (ReflectionTypeLoadException exception)
        {
            return exception.Types
                .OfType<Type>()
                .Where((Type type) => type.IsPublic || type.IsNestedPublic);
        }
    }

    /// <summary>
    /// Returns all types (public and non-public) from <paramref name="assembly"/> that can be loaded,
    /// tolerating partial <see cref="ReflectionTypeLoadException"/> failures caused by missing optional
    /// dependencies.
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
}
