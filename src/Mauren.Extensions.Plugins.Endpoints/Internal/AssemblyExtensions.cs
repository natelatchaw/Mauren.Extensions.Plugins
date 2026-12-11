using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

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
}