using Microsoft.AspNetCore.Routing;
using System;

namespace Mauren.Extensions.Plugins.Endpoints
{
    /// <summary>
    /// Defines how endpoints are discovered within, and mapped from, the
    /// types of a loaded plugin.
    /// </summary>
    public interface IEndpointRegistrationStrategy
    {
        /// <summary>
        /// A <see cref="Predicate{T}"/> defining a set of criteria for determining
        /// if a given <see cref="Type"/> can provide endpoint registration.
        /// </summary>
        Predicate<Type> ProvidesEndpoints { get; }

        /// <summary>
        /// Applies the provided <paramref name="type"/>'s endpoint registration
        /// logic to the provided <paramref name="endpoints"/>.
        /// </summary>
        ///
        /// <param name="type">
        /// A <see cref="Type"/> potentially containing logic for endpoint
        /// registration. The provided value meets the criteria specified
        /// by <see cref="ProvidesEndpoints"/>.
        /// </param>
        ///
        /// <param name="endpoints">
        /// The endpoint route builder to apply registration logic to. Its
        /// <see cref="IEndpointRouteBuilder.ServiceProvider"/> is the plugin's
        /// service provider.
        /// </param>
        void Apply(Type type, IEndpointRouteBuilder endpoints);
    }
}

