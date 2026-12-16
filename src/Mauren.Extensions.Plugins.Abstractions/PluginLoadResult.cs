using System.Reflection;
using System.Runtime.Loader;

namespace Mauren.Extensions.Plugins;

/// <summary>
/// Represents the result of loading a plugin entry assembly into an isolated
/// <see cref="AssemblyLoadContext"/>.
/// </summary>
///
/// <param name="Context">
/// The isolated <see cref="AssemblyLoadContext"/> hosting the plugin and its dependencies.
/// </param>
///
/// <param name="EntryAssembly">
/// The exact entry-point <see cref="Assembly"/> loaded for the plugin file.
/// </param>
public sealed record PluginLoadResult(AssemblyLoadContext Context, Assembly EntryAssembly);
