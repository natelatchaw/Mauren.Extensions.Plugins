using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System;
using Microsoft.AspNetCore.Http.Headers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.AspNetCore.Routing;
using Microsoft.Net.Http.Headers;

namespace Mauren.Extensions.Plugins.AspNetCore;

/// <summary>
/// Builds ASP.NET Core <see cref="RouteEndpoint"/> instances for discovered plugin static assets.
/// </summary>
internal static class PluginStaticAssetEndpointFactory
{
    /// <summary>
    /// Extracts an unquoted short fingerprint suitable for the <c>?v=</c> query string.
    /// </summary>
    /// <param name="eTag">The quoted strong ETag (e.g., <c>"A1B2C3..."</c>).</param>
    /// <returns>The unquoted version token.</returns>
    internal static String ToVersionToken(String eTag)
    {
        return eTag.Trim('"');
    }

    /// <summary>
    /// Creates a <see cref="RouteEndpointBuilder"/> serving <paramref name="asset"/> at
    /// <c>/_content/{assemblyName}/{asset.RequestPath}</c>.
    /// </summary>
    /// <param name="assemblyName">The simple name of the plugin entry assembly.</param>
    /// <param name="asset">The discovered static asset descriptor.</param>
    /// <param name="gate">The unload drain gate belonging to the owning plugin registration.</param>
    /// <returns>A configured <see cref="RouteEndpointBuilder"/> ready for conventions and <c>Build()</c>.</returns>
    internal static RouteEndpointBuilder CreateEndpointBuilder(String assemblyName, PluginStaticAsset asset,
        PluginRequestGate gate)
    {
        String versionToken = ToVersionToken(asset.ETag);
        String rawPattern = $"/_content/{assemblyName}/{asset.RequestPath}";

        RouteEndpointBuilder builder = new(
            requestDelegate: httpContext => ServeAssetAsync(httpContext, asset, versionToken, gate),
            routePattern: RoutePatternFactory.Parse(rawPattern),
            order: 0)
        {
            DisplayName = $"Plugin static asset {rawPattern}"
        };
        
        // Restrict to GET and HEAD so ASP.NET Core returns 405 Method Not Allowed for POST/PUT/DELETE
        builder.Metadata.Add(new HttpMethodMetadata([HttpMethods.Get, HttpMethods.Head]));

        return builder;
    }

    /// <summary>
    /// Handles a <c>GET</c> or <c>HEAD</c> request for a single plugin static asset.
    /// </summary>
    /// <param name="httpContext">The active HTTP context.</param>
    /// <param name="asset">The asset to serve.</param>
    /// <param name="versionToken">The unquoted fingerprint matching the <c>v</c> query parameter.</param>
    /// <param name="gate">The unload drain gate for the owning plugin.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous write operation.</returns>
    private static async Task ServeAssetAsync(HttpContext httpContext, PluginStaticAsset asset, String versionToken,
        PluginRequestGate gate)
    {
        // Reject requests that raced route matching while the plugin was unloading
        if (gate.TryEnter() is false)
        {
            httpContext.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        try
        {
            IHeaderDictionary headers = httpContext.Response.Headers;
            EntityTagHeaderValue entityTag = new(asset.ETag);

            headers.ETag = entityTag.ToString();

            // Immutable cache only when the client requested the exact fingerprinted version (?v=...)
            String requestedVersion = httpContext.Request.Query["v"].ToString();
            headers.CacheControl = String.Equals(requestedVersion, versionToken, StringComparison.Ordinal)
                ? "public, max-age=31536000, immutable"
                : "no-cache";

            // Short circuit with 304 Not Modified when If-None-Match matches
            RequestHeaders typedRequestHeaders = httpContext.Request.GetTypedHeaders();
            if (typedRequestHeaders.IfNoneMatch.Count > 0 &&
                MatchesAnyETag(typedRequestHeaders.IfNoneMatch, entityTag))
            {
                httpContext.Response.StatusCode = StatusCodes.Status304NotModified;
                return;
            }

            httpContext.Response.StatusCode = StatusCodes.Status200OK;
            httpContext.Response.ContentType = asset.ContentType;
            httpContext.Response.ContentLength = asset.Length;

            if (HttpMethods.IsHead(httpContext.Request.Method))
            {
                return;
            }

            await using Stream assetStream = await asset
                .OpenReadAsync(httpContext.RequestAborted)
                .ConfigureAwait(false);

            await assetStream
                .CopyToAsync(httpContext.Response.Body, httpContext.RequestAborted)
                .ConfigureAwait(false);
        }
        finally
        {
            gate.Exit();
        }
    }

    /// <summary>
    /// Evaluates whether <paramref name="ifNoneMatch"/> matches <paramref name="currentETag"/>
    /// using HTTP weak comparison (per RFC 9110 §13.1.2).
    /// </summary>
    /// <param name="ifNoneMatch">The parsed <c>If-None-Match</c> header values.</param>
    /// <param name="currentETag">The asset's current strong ETag.</param>
    /// <returns><see langword="true"/> when a match or wildcard is present.</returns>
    private static Boolean MatchesAnyETag(IList<EntityTagHeaderValue> ifNoneMatch, EntityTagHeaderValue currentETag)
    {
        return ifNoneMatch.Any(candidate => 
            candidate.Equals(EntityTagHeaderValue.Any) || 
            candidate.Compare(currentETag, useStrongComparison: false));
    }
}