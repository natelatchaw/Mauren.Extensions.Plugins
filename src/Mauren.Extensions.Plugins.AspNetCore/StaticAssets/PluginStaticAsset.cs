using System.IO;
using System.Threading.Tasks;
using System.Threading;
using System;

namespace Mauren.Extensions.Plugins.AspNetCore;

/// <summary>
/// Describes a single static web asset discovered for a loaded plugin.
/// </summary>
/// <param name="RequestPath">
/// The normalized route path relative to <c>/_content/{AssemblyName}/</c>
/// (using forward slashes, with no leading slash or query string).
/// </param>
/// <param name="ContentType">The MIME content type to send in the HTTP response.</param>
/// <param name="ETag">The quoted strong ETag representing this asset's content.</param>
/// <param name="Length">The content length in bytes.</param>
/// <param name="OpenReadAsync">A factory that opens a fresh read-only stream for the asset.</param>
/// <param name="IsScopedCssBundle">
/// <see langword="true"/> if this asset is a Razor CSS isolation bundle
/// (e.g., <c>{AssemblyName}.bundle.scp.css</c> or <c>{AssemblyName}.styles.css</c>).
/// </param>
public sealed record PluginStaticAsset(String RequestPath, String ContentType, String ETag, Int64 Length, 
    Func<CancellationToken, ValueTask<Stream>> OpenReadAsync, Boolean IsScopedCssBundle);