using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace Mauren.Extensions.Plugins.Internal
{
    internal static class AssemblyExtensions
    {
        /// <summary>
        /// Returns all exported types from <paramref name="assembly"/> that can be loaded,
        /// tolerating partial <see cref="ReflectionTypeLoadException"/> failures caused by
        /// missing optional dependencies.
        /// </summary>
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
    }
}

