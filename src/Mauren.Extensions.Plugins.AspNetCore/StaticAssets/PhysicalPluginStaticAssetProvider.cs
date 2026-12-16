using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Threading;
using System;
using Microsoft.AspNetCore.StaticFiles;

namespace Mauren.Extensions.Plugins.AspNetCore;

/// <summary>
/// Discovers static web assets from <c>_content/{AssemblyName}/</c> or <c>wwwroot/</c>
/// next to a plugin's physical assembly file.
/// </summary>
/// <typeparam name="TContract">The plugin contract type.</typeparam>
internal sealed class PhysicalPluginStaticAssetProvider<TContract> : IPluginStaticAssetProvider<TContract>
{
    /// <summary>
    /// Maps file extensions to MIME content types.
    /// </summary>
    private readonly FileExtensionContentTypeProvider _contentTypeProvider = new();

    /// <inheritdoc/>
    async ValueTask<IReadOnlyList<PluginStaticAsset>> IPluginStaticAssetProvider<TContract>.DiscoverAsync(
        IPluginContext<TContract> pluginContext, CancellationToken cancellationToken)
    {
        String? physicalPath = pluginContext.SourceFile.PhysicalPath;
        if (String.IsNullOrWhiteSpace(physicalPath))
        {
            return [];
        }

        String? pluginDirectory = Path.GetDirectoryName(physicalPath);
        String? assemblyName = pluginContext.EntryAssembly.GetName().Name;
        if (String.IsNullOrWhiteSpace(pluginDirectory) || String.IsNullOrWhiteSpace(assemblyName))
        {
            return [];
        }

        String[] candidateRoots =
        [
            Path.Combine(pluginDirectory, "_content", assemblyName),
            Path.Combine(pluginDirectory, "wwwroot"),
        ];

        List<PluginStaticAsset> assets = [];
        HashSet<String> seenPaths = new(StringComparer.OrdinalIgnoreCase);

        foreach (String rootDirectory in candidateRoots)
        {
            if (!Directory.Exists(rootDirectory))
            {
                continue;
            }
            
            // Skip reparse-point root directories to avoid escaping the plugin folder
            if ((File.GetAttributes(rootDirectory) & FileAttributes.ReparsePoint) != 0)
            {
                continue;
            }

            await CollectDirectoryAsync(rootDirectory, rootDirectory, assemblyName, seenPaths, assets, cancellationToken)
                .ConfigureAwait(false);
        }
        
        return assets;
    }

    /// <summary>
    /// Recursively enumerates files under <paramref name="currentDirectory"/> and appends
    /// valid static assets to <paramref name="assets"/>.
    /// </summary>
    /// <param name="rootDirectory">The trusted asset root directory used for relative-path computation and containment checks.</param>
    /// <param name="currentDirectory">The directory currently being traversed.</param>
    /// <param name="assemblyName">The simple name of the plugin entry assembly.</param>
    /// <param name="seenPaths">The set of normalized relative paths already discovered for this plugin.</param>
    /// <param name="assets">The list accumulating discovered static asset descriptors.</param>
    /// <param name="cancellationToken">A token that cancels asset discovery.</param>
    /// <returns>A <see cref="ValueTask"/> representing the asynchronous traversal.</returns>
    private async ValueTask CollectDirectoryAsync(String rootDirectory, String currentDirectory, String assemblyName,
        HashSet<String> seenPaths,
        List<PluginStaticAsset> assets, CancellationToken cancellationToken)
    {
        foreach (String subdirectory in Directory.EnumerateDirectories(currentDirectory))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if ((File.GetAttributes(subdirectory) & FileAttributes.ReparsePoint) != 0)
            {
                continue;
            }

            await CollectDirectoryAsync(rootDirectory, subdirectory, assemblyName, seenPaths, assets,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        foreach (String filePath in Directory.EnumerateFiles(currentDirectory))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if ((File.GetAttributes(filePath) & FileAttributes.ReparsePoint) != 0)
            {
                continue;
            }
            
            if (!StaticAssetPathValidator.IsUnderRoot(rootDirectory, filePath))
            {
                continue;
            }

            String rawRelativePath = Path.GetRelativePath(rootDirectory, filePath)
                .Replace(Path.DirectorySeparatorChar, '/');

            if (!StaticAssetPathValidator.TryNormalize(rawRelativePath, out String? normalizedPath))
            {
                continue;
            }
            
            // First matching root wins (_content/{AssemblyName}/ overrides wwwroot/)
            if (!seenPaths.Add(normalizedPath))
            {
                continue;
            }

            if (!_contentTypeProvider.TryGetContentType(normalizedPath, out String? contentType))
            {
                contentType = "application/octet-stream";
            }
            
            FileInfo fileInfo = new(filePath);
            String eTag = await ComputeETagAsync(filePath, cancellationToken).ConfigureAwait(false);
            Boolean isScopedCssBundle = ScopedCssHelper.IsScopedCssBundle(assemblyName, normalizedPath);
            String capturedPath = filePath;

            Func<CancellationToken, ValueTask<Stream>> openReadAsync = _ =>
            {
                FileStream fileStream = new(capturedPath, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete,
                    bufferSize: 4096, useAsync: true);
                return ValueTask.FromResult<Stream>(fileStream);
            };

            PluginStaticAsset asset = new(RequestPath: normalizedPath, ContentType: contentType, ETag: eTag,
                Length: fileInfo.Length, OpenReadAsync: openReadAsync, IsScopedCssBundle: isScopedCssBundle);
            
            assets.Add(asset);
        }
    }

    /// <summary>
    /// Computes a quoted, truncated SHA-256 ETag for the file at <paramref name="filePath"/>.
    /// </summary>
    /// <param name="filePath">The full path to the asset file.</param>
    /// <param name="cancellationToken">A token that cancels hashing.</param>
    /// <returns>The quoted strong ETag string.</returns>
    private static async ValueTask<String> ComputeETagAsync(String filePath, CancellationToken cancellationToken)
    {
        await using FileStream stream = new(filePath, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, useAsync: true);

        Byte[] hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        String shortHex = Convert.ToHexStringLower(hash.AsSpan(0, 16));
        return $"\"{shortHex}\"";
    }
}