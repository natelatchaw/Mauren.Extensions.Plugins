using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Endpoints;
using Microsoft.AspNetCore.Components.Routing;

namespace Mauren.Extensions.Plugins.AspNetCore;

/// <summary>
/// Best-effort evicts process-static ASP.NET Core / Blazor metadata caches for unloaded
/// plugin assemblies so collectible <see cref="System.Runtime.Loader.AssemblyLoadContext"/>
/// instances can be garbage collected after rendering Razor components.
/// </summary>
///
/// <remarks>
/// ASP.NET Core's Blazor renderer caches per-component metadata in private static
/// <c>ConcurrentDictionary&lt;Type, ...&gt;</c> fields that survive both plugin unload and
/// <c>WebApplication</c> disposal. All lookups fail gracefully if a future .NET version
/// renames or removes an internal field.
/// </remarks>
internal static class BlazorStaticCacheEvictor
{
    /// <summary>
    /// Cached references to known ASP.NET Core / Blazor static cache dictionaries keyed by <see cref="Type"/>.
    /// </summary>
    private static readonly FieldInfo[] TypeCacheFields = ResolveCacheFields();

    /// <summary>
    /// Removes all cached entries whose <see cref="Type"/> key belongs to any assembly in
    /// <paramref name="unloadedAssemblies"/>.
    /// </summary>
    ///
    /// <param name="unloadedAssemblies">
    /// The assemblies belonging to the plugin being unloaded.
    /// </param>
    internal static void EvictAssemblies(IReadOnlyCollection<Assembly> unloadedAssemblies)
    {
        if (unloadedAssemblies.Count == 0 || TypeCacheFields.Length == 0)
        {
            return;
        }

        HashSet<Assembly> assemblySet = [.. unloadedAssemblies];

        foreach (FieldInfo field in TypeCacheFields)
        {
            try
            {
                if (field.GetValue(null) is not IDictionary dictionary || dictionary.Count == 0)
                {
                    continue;
                }

                List<Object>? keysToRemove = null;
                foreach (DictionaryEntry entry in dictionary)
                {
                    if (EntryReferencesAssembly(entry, assemblySet))
                    {
                        keysToRemove ??= [];
                        keysToRemove.Add(entry.Key);
                    }
                }

                if (keysToRemove is null)
                {
                    continue;
                }

                foreach (Object key in keysToRemove)
                {
                    dictionary.Remove(key);
                }
            }
            catch
            {
                // Best-effort cleanup: never break plugin unload if framework internals change.
            }
        }
    }

    /// <summary>
    /// Resolves known private static cache fields in <c>Microsoft.AspNetCore.Components</c>
    /// and <c>Microsoft.AspNetCore.Components.Endpoints</c>.
    /// </summary>
    ///
    /// <returns>
    /// The resolved <see cref="FieldInfo"/> instances available in the current runtime.
    /// </returns>
    private static FieldInfo[] ResolveCacheFields()
    {
        const BindingFlags staticPrivate = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

        Assembly componentsAssembly = typeof(ComponentBase).Assembly;
        Assembly endpointsAssembly = typeof(ComponentTypeMetadata).Assembly;

        (Assembly Assembly, String TypeName, String FieldName)[] targets =
        [
            (componentsAssembly, "Microsoft.AspNetCore.Components.CascadingParameterState", "_cachedInfos"),
            (componentsAssembly, "Microsoft.AspNetCore.Components.ComponentFactory", "_cachedComponentTypeRenderModes"),
            (componentsAssembly, "Microsoft.AspNetCore.Components.DefaultComponentActivator", "_cachedComponentTypeInfo"),
            (componentsAssembly, typeof(RouteView).FullName ?? "Microsoft.AspNetCore.Components.RouteView", "_layoutAttributeCache"),
            (componentsAssembly, "Microsoft.AspNetCore.Components.Routing.RouteTable", "_routeEntryCache"),
            (componentsAssembly, "Microsoft.AspNetCore.Components.Reflection.ComponentProperties", "_cachedWritersByType"),
            (componentsAssembly, "Microsoft.AspNetCore.Components.RenderTree.EventArgsTypeCache", "Cache"),
            (componentsAssembly, "Microsoft.AspNetCore.Components.BindConverter+FormatterDelegateCache", "_cache"),
            (endpointsAssembly, "Microsoft.AspNetCore.Components.Endpoints.EndpointComponentState", "_streamRenderingAttributeByComponentType"),
        ];

        List<FieldInfo> resolved = new(targets.Length);
        foreach ((Assembly assembly, String typeName, String fieldName) in targets)
        {
            Type? type = assembly.GetType(typeName, throwOnError: false);
            FieldInfo? field = type?.GetField(fieldName, staticPrivate);
            if (field is not null)
            {
                resolved.Add(field);
            }
        }

        return [.. resolved];
    }

    /// <summary>
    /// Determines whether <paramref name="type"/> or any of its element or generic type arguments
    /// belongs to any assembly in <paramref name="assemblySet"/>.
    /// </summary>
    internal static Boolean ReferencesAnyAssembly(Type type, HashSet<Assembly> assemblySet)
    {
        if (assemblySet.Contains(type.Assembly))
        {
            return true;
        }

        if (type.HasElementType)
        {
            Type? elementType = type.GetElementType();
            if (elementType is not null && ReferencesAnyAssembly(elementType, assemblySet))
            {
                return true;
            }
        }

        if (type.IsGenericType)
        {
            foreach (Type genericArg in type.GetGenericArguments())
            {
                if (ReferencesAnyAssembly(genericArg, assemblySet))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static Boolean EntryReferencesAssembly(DictionaryEntry entry, HashSet<Assembly> assemblySet)
    {
        Boolean keyMatches = entry.Key switch
        {
            Type directType => ReferencesAnyAssembly(directType, assemblySet),
            ValueTuple<Type, String> tuple => ReferencesAnyAssembly(tuple.Item1, assemblySet),
            MethodInfo method => MethodReferencesAnyAssembly(method, assemblySet),
            _ => false,
        };

        if (keyMatches)
        {
            return true;
        }

        return entry.Value is Type valueType && ReferencesAnyAssembly(valueType, assemblySet);
    }

    private static Boolean MethodReferencesAnyAssembly(MethodInfo method, HashSet<Assembly> assemblySet)
    {
        if (method.DeclaringType is { } declaringType && ReferencesAnyAssembly(declaringType, assemblySet))
        {
            return true;
        }

        if (method.IsGenericMethod)
        {
            foreach (Type genericArg in method.GetGenericArguments())
            {
                if (ReferencesAnyAssembly(genericArg, assemblySet))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
