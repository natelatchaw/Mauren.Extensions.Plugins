using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.FileProviders;

namespace Mauren.Extensions.Plugins.AspNetCore;

/// <summary>
/// Discovers static web assets embedded inside a plugin assembly via an embedded file manifest
/// (<c>Microsoft.Extensions.FileProviders.Embedded.Manifest.xml</c>) under <c>wwwroot/</c>.
/// </summary>
///
/// <typeparam name="TContract">
/// The plugin contract interface or base class type.
/// </typeparam>
internal sealed class EmbeddedPluginStaticAssetProvider<TContract> : IPluginStaticAssetProvider<TContract>
{
    /// <summary>
    /// The manifest resource name generated when <c>GenerateEmbeddedFilesManifest</c> is enabled.
    /// </summary>
    private const String EmbeddedManifestResourceName =
        "Microsoft.Extensions.FileProviders.Embedded.Manifest.xml";

    /// <summary>
    /// Maps file extensions to MIME content types.
    /// </summary>
    private readonly FileExtensionContentTypeProvider _contentTypeProvider = new();

    /// <inheritdoc/>
    async ValueTask<IReadOnlyList<PluginStaticAsset>> IPluginStaticAssetProvider<TContract>.DiscoverAsync(
        IPluginContext<TContract> pluginContext, CancellationToken cancellationToken)
    {
        Assembly assembly = pluginContext.EntryAssembly;
        String? assemblyName = assembly.GetName().Name;
        if (String.IsNullOrWhiteSpace(assemblyName))
        {
            return [];
        }

        // Skip assemblies built without <GenerateEmbeddedFilesManifest>true</GenerateEmbeddedFilesManifest>
        if (assembly.GetManifestResourceInfo(EmbeddedManifestResourceName) is null)
        {
            return [];
        }

        ManifestEmbeddedFileProvider fileProvider = new(assembly, "wwwroot");
        if (!fileProvider.GetDirectoryContents(String.Empty).Exists)
        {
            return [];
        }

        List<PluginStaticAsset> assets = [];
        await CollectDirectoryAsync(fileProvider, String.Empty, assemblyName, assets, cancellationToken)
            .ConfigureAwait(false);

        return assets;
    }

    /// <summary>
    /// Recursively enumerates embedded files under <paramref name="subpath"/> and snapshots
    /// their bytes so no delegate retains a reference to the plugin <see cref="Assembly"/>.
    /// </summary>
    ///
    /// <param name="fileProvider">
    /// The <see cref="ManifestEmbeddedFileProvider"/> rooted at <c>wwwroot/</c>.
    /// </param>
    ///
    /// <param name="subpath">
    /// The current virtual directory path relative to <c>wwwroot/</c>.
    /// </param>
    ///
    /// <param name="assemblyName">
    /// The simple name of the plugin entry assembly.
    /// </param>
    ///
    /// <param name="assets">
    /// The list accumulating discovered static asset descriptors.
    /// </param>
    ///
    /// <param name="cancellationToken">
    /// A token that cancels asset discovery.
    /// </param>
    ///
    /// <returns>
    /// A <see cref="ValueTask"/> representing the asynchronous traversal.
    /// </returns>
    private async ValueTask CollectDirectoryAsync(ManifestEmbeddedFileProvider fileProvider, String subpath,
        String assemblyName, List<PluginStaticAsset> assets, CancellationToken cancellationToken)
    {
        foreach (IFileInfo entry in fileProvider.GetDirectoryContents(subpath))
        {
            cancellationToken.ThrowIfCancellationRequested();

            String rawRelativePath = String.IsNullOrEmpty(subpath)
                ? entry.Name
                : $"{subpath}/{entry.Name}";

            if (entry.IsDirectory)
            {
                await CollectDirectoryAsync(fileProvider, rawRelativePath, assemblyName, assets, cancellationToken)
                    .ConfigureAwait(false);
                continue;
            }

            if (!StaticAssetPathValidator.TryNormalize(rawRelativePath, out String? normalizedPath))
            {
                continue;
            }

            if (!_contentTypeProvider.TryGetContentType(normalizedPath, out String? contentType))
            {
                contentType = "application/octet-stream";
            }

            // Snapshot bytes so serving requests never keeps the plugin Assembly rooted
            Byte[] content = await ReadAllBytesAsync(entry, cancellationToken).ConfigureAwait(false);
            String eTag = ComputeETag(content);
            Boolean isScopedCssBundle = ScopedCssHelper.IsScopedCssBundle(assemblyName, normalizedPath);

            Func<CancellationToken, ValueTask<Stream>> openReadAsync = _ =>
            {
                MemoryStream stream = new MemoryStream(content, writable: false);
                return ValueTask.FromResult<Stream>(stream);
            };
            
            PluginStaticAsset asset = new PluginStaticAsset(
                RequestPath: normalizedPath,
                ContentType: contentType,
                ETag: eTag,
                Length: content.LongLength,
                OpenReadAsync: openReadAsync,
                IsScopedCssBundle: isScopedCssBundle);
            
            assets.Add(asset);
        }
    }

    /// <summary>
    /// Reads all bytes from <paramref name="fileInfo"/> into a new array.
    /// </summary>
    ///
    /// <param name="fileInfo">
    /// The embedded file entry to read.
    /// </param>
    ///
    /// <param name="cancellationToken">
    /// A token that cancels reading.
    /// </param>
    ///
    /// <returns>
    /// The complete file contents.
    /// </returns>
    private static async ValueTask<Byte[]> ReadAllBytesAsync(IFileInfo fileInfo, CancellationToken cancellationToken)
    {
        await using Stream source = fileInfo.CreateReadStream();
        using MemoryStream buffer = new();
        await source.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        return buffer.ToArray();
    }

    /// <summary>
    /// Computes a quoted, truncated SHA-256 ETag for <paramref name="content"/>.
    /// </summary>
    ///
    /// <param name="content">
    /// The asset payload bytes.
    /// </param>
    ///
    /// <returns>
    /// The quoted strong ETag string.
    /// </returns>
    private static String ComputeETag(Byte[] content)
    {
        Byte[] hash = SHA256.HashData(content);
        String shortHex = Convert.ToHexStringLower(hash.AsSpan(0, 16));
        return $"\"{shortHex}\"";
    }
}