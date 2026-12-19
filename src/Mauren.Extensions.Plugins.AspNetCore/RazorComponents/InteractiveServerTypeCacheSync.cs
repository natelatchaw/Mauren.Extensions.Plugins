using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Server;

namespace Mauren.Extensions.Plugins.AspNetCore;

/// <summary>
/// Synchronizes ASP.NET Core Interactive Server DI singleton type caches
/// (<c>RootTypeCache</c> and <c>ComponentParametersTypeCache</c>) with plugin load and unload
/// lifecycle events so active plugin assemblies win over unloading contexts and unloaded
/// collectible <see cref="System.Runtime.Loader.AssemblyLoadContext"/> instances are not pinned.
/// </summary>
internal sealed class InteractiveServerTypeCacheSync
{
    private readonly IServiceProvider? _serviceProvider;
    private readonly Lock _lock = new();
    private Boolean _initialized;
    private TypeCacheHandle? _rootTypeCache;
    private TypeCacheHandle? _parametersTypeCache;

    /// <summary>
    /// Initializes a new instance of the <see cref="InteractiveServerTypeCacheSync"/> class.
    /// </summary>
    ///
    /// <param name="serviceProvider">
    /// The host <see cref="IServiceProvider"/> used to optionally resolve Interactive Server
    /// type cache singletons, or <see langword="null"/> when unavailable.
    /// </param>
    public InteractiveServerTypeCacheSync(IServiceProvider? serviceProvider)
    {
        _serviceProvider = serviceProvider;
    }

    /// <summary>
    /// Pre-seeds <c>RootTypeCache</c> and <c>ComponentParametersTypeCache</c> with all concrete
    /// <see cref="IComponent"/> types and plugin-defined <see cref="ParameterAttribute"/> property
    /// types in <paramref name="assemblies"/> so active plugin assemblies always take precedence
    /// over unloading contexts still present in <see cref="AppDomain.GetAssemblies()"/>.
    /// </summary>
    ///
    /// <param name="assemblies">
    /// The loaded assemblies belonging to the registering plugin.
    /// </param>
    public void SeedAssemblies(IReadOnlyCollection<Assembly> assemblies)
    {
        if (assemblies.Count == 0 || _serviceProvider is null)
        {
            return;
        }

        lock (_lock)
        {
            EnsureInitializedLocked();
            if (_rootTypeCache is null && _parametersTypeCache is null)
            {
                return;
            }

            HashSet<Assembly> pluginAssemblySet = [.. assemblies];

            foreach (Assembly assembly in assemblies)
            {
                String? assemblyName = assembly.GetName().Name;
                if (String.IsNullOrEmpty(assemblyName))
                {
                    continue;
                }

                foreach (Type type in assembly.GetLoadableTypes())
                {
                    if (!typeof(IComponent).IsAssignableFrom(type) || type.IsAbstract || type.IsInterface)
                    {
                        continue;
                    }

                    try
                    {
                        if (_rootTypeCache is not null && type.FullName is { } fullName)
                        {
                            Object key = _rootTypeCache.CreateKey(assemblyName, fullName);
                            _rootTypeCache.Dictionary[key] = type;
                        }

                        if (_parametersTypeCache is not null)
                        {
                            SeedComponentParameterTypes(type, pluginAssemblySet, _parametersTypeCache);
                        }
                    }
                    catch
                    {
                        // Best-effort synchronization: never break plugin load if framework internals change.
                    }
                }
            }
        }
    }

    /// <summary>
    /// Removes all entries from <c>RootTypeCache</c> and <c>ComponentParametersTypeCache</c>
    /// whose cached <see cref="Type"/> value references any assembly in
    /// <paramref name="unloadedAssemblies"/>.
    /// </summary>
    ///
    /// <param name="unloadedAssemblies">
    /// The assemblies belonging to the plugin being unloaded.
    /// </param>
    public void EvictAssemblies(IReadOnlyCollection<Assembly> unloadedAssemblies)
    {
        if (unloadedAssemblies.Count == 0 || _serviceProvider is null)
        {
            return;
        }

        lock (_lock)
        {
            EnsureInitializedLocked();
            if (_rootTypeCache is null && _parametersTypeCache is null)
            {
                return;
            }

            HashSet<Assembly> assemblySet = [.. unloadedAssemblies];
            EvictFromCache(_rootTypeCache, assemblySet);
            EvictFromCache(_parametersTypeCache, assemblySet);
        }
    }

    private static void SeedComponentParameterTypes(
        Type componentType,
        HashSet<Assembly> pluginAssemblySet,
        TypeCacheHandle parametersTypeCache)
    {
        foreach (PropertyInfo property in componentType.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        {
            if (!property.IsDefined(typeof(ParameterAttribute), inherit: true))
            {
                continue;
            }

            Type paramType = property.PropertyType;
            if (paramType.FullName is { } paramFullName &&
                paramType.Assembly.GetName().Name is { } paramAssemblyName &&
                BlazorStaticCacheEvictor.ReferencesAnyAssembly(paramType, pluginAssemblySet))
            {
                Object key = parametersTypeCache.CreateKey(paramAssemblyName, paramFullName);
                parametersTypeCache.Dictionary[key] = paramType;
            }
        }
    }

    private static void EvictFromCache(TypeCacheHandle? cache, HashSet<Assembly> assemblySet)
    {
        if (cache is null)
        {
            return;
        }

        try
        {
            if (cache.Dictionary.Count == 0)
            {
                return;
            }

            List<Object>? keysToRemove = null;
            foreach (DictionaryEntry entry in cache.Dictionary)
            {
                if (entry.Value is Type valueType &&
                    BlazorStaticCacheEvictor.ReferencesAnyAssembly(valueType, assemblySet))
                {
                    keysToRemove ??= [];
                    keysToRemove.Add(entry.Key);
                }
            }

            if (keysToRemove is null)
            {
                return;
            }

            foreach (Object key in keysToRemove)
            {
                cache.Dictionary.Remove(key);
            }
        }
        catch
        {
            // Best-effort cleanup: never break plugin unload if framework internals change.
        }
    }

    private void EnsureInitializedLocked()
    {
        if (_initialized || _serviceProvider is null)
        {
            return;
        }

        _initialized = true;

        try
        {
            Assembly serverAssembly = typeof(CircuitOptions).Assembly;
            _rootTypeCache = ResolveCache(_serviceProvider, serverAssembly, "Microsoft.AspNetCore.Components.RootTypeCache");
            _parametersTypeCache = ResolveCache(_serviceProvider, serverAssembly, "Microsoft.AspNetCore.Components.ComponentParametersTypeCache");
        }
        catch
        {
            // Best-effort resolution: return cleanly when Interactive Server services are not registered.
        }
    }

    private static TypeCacheHandle? ResolveCache(IServiceProvider serviceProvider, Assembly serverAssembly, String typeName)
    {
        Type? cacheType = serverAssembly.GetType(typeName, throwOnError: false);
        if (cacheType is null)
        {
            return null;
        }

        Object? instance = serviceProvider.GetService(cacheType);
        if (instance is null)
        {
            return null;
        }

        FieldInfo? lookupField = cacheType.GetField("_typeToKeyLookUp", BindingFlags.NonPublic | BindingFlags.Instance);
        if (lookupField?.GetValue(instance) is not IDictionary dictionary)
        {
            return null;
        }

        Type? keyType = cacheType.GetNestedType("Key", BindingFlags.Public | BindingFlags.NonPublic);
        ConstructorInfo? keyConstructor = keyType?.GetConstructor(
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
            binder: null,
            [typeof(String), typeof(String)],
            modifiers: null);

        return keyConstructor is null ? null : new TypeCacheHandle(dictionary, keyConstructor);
    }

    private sealed class TypeCacheHandle(IDictionary dictionary, ConstructorInfo keyConstructor)
    {
        public IDictionary Dictionary { get; } = dictionary;

        public Object CreateKey(String assemblyName, String typeName) =>
            keyConstructor.Invoke([assemblyName, typeName]);
    }
}
