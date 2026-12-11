using System;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.AspNetCore.Routing;

namespace Mauren.Extensions.Plugins.Endpoints.Internal;

/// <summary>
/// Defines a plugin-level contributor that discovers and maps endpoints from a loaded
/// plugin's assemblies onto an <see cref="IEndpointRouteBuilder"/>.
/// </summary>
internal interface IPluginEndpointMapper
{
    /// <summary>
    /// Discovers and maps endpoints from <paramref name="assemblies"/> onto <paramref name="endpoints"/>.
    /// </summary>
    ///
    /// <param name="assemblies">
    /// The assemblies loaded inside the plugin's isolated load context.
    /// </param>
    ///
    /// <param name="endpoints">
    /// The plugin's <see cref="IEndpointRouteBuilder"/> used to collect endpoints for wrapping.
    /// </param>
    ///
    /// <param name="hostServices">
    /// The host application's root <see cref="IServiceProvider"/>.
    /// </param>
    void MapEndpoints(IReadOnlyCollection<Assembly> assemblies, IEndpointRouteBuilder endpoints,
        IServiceProvider hostServices);
}