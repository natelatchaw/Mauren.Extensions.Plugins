using System.Diagnostics.CodeAnalysis;
using System.IO;
using System;

namespace Mauren.Extensions.Plugins.AspNetCore;

/// <summary>
/// Normalizes and validates plugin static asset paths to prevent directory traversal.
/// </summary>
internal static class StaticAssetPathValidator
{
    /// <summary>
    /// Attempts to normalize a relative asset path for safe URL routing.
    /// </summary>
    /// <param name="rawRelativePath">The raw relative path reported by an asset provider.</param>
    /// <param name="normalizedPath">
    /// The validated, forward-slash-delimited path with no leading slash when valid.
    /// </param>
    /// <returns><see langword="true"/> if the path is safe; otherwise <see langword="false"/>.</returns>
    internal static Boolean TryNormalize(String rawRelativePath, [NotNullWhen(true)] out String? normalizedPath)
    {
        normalizedPath = null;

        if (String.IsNullOrWhiteSpace(rawRelativePath) ||
            rawRelativePath.Contains('\\', StringComparison.Ordinal) ||
            rawRelativePath.Contains('\0', StringComparison.Ordinal))
        {
            return false;
        }

        String trimmed = rawRelativePath.TrimStart('/');
        if (Path.IsPathRooted(trimmed))
        {
            return false;
        }
        String[] segments = trimmed.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return false;
        }

        foreach (String segment in segments)
        {
            if (segment is "." or "..")
            {
                return false;
            }
        }

        normalizedPath = String.Join('/', segments);
        return true;
    }

    /// <summary>
    /// Returns <see langword="true"/> if <paramref name="fullPath"/> is strictly contained within
    /// <paramref name="rootDirectory"/> after resolving relative segments.
    /// </summary>
    /// <param name="rootDirectory">The trusted base directory for plugin assets.</param>
    /// <param name="fullPath">The candidate file path to verify.</param>
    /// <returns><see langword="true"/> when contained inside the root directory.</returns>
    internal static Boolean IsUnderRoot(String rootDirectory, String fullPath)
    {
        String normalizedRoot = Path.GetFullPath(rootDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        
        String normalizedFullPath = Path.GetFullPath(fullPath);
        
        return normalizedFullPath.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase);
    }
}