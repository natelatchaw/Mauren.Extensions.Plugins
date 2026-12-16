using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading;
using Mauren.Extensions.Plugins.Internal;
using Microsoft.Extensions.FileProviders;

namespace Mauren.Extensions.Plugins;

/// <summary>
/// An <see cref="IPluginLoadContextFactory"/> that copies each plugin's directory into an
/// isolated shadow-copy folder before loading, leaving the original plugin files completely
/// unlocked on disk for both managed and native assemblies.
/// </summary>
public sealed class ShadowCopyPluginLoadContextFactory : IPluginLoadContextFactory, IDisposable
{
    /// <summary>
    /// Normalized root directory under which per-session shadow-copy folders are created.
    /// </summary>
    private readonly String _baseDirectory;

    /// <summary>
    /// Unique per-factory session directory holding shadow-copied plugin folders for this instance.
    /// </summary>
    private readonly String _sessionDirectory;

    /// <summary>
    /// Indicates whether subdirectories inside a plugin's folder are copied alongside its root files.
    /// </summary>
    private readonly Boolean _copySubdirectories;

    /// <summary>
    /// Queue of shadow-copy directory paths belonging to unloaded plugins awaiting best-effort deletion.
    /// </summary>
    private readonly ConcurrentQueue<String> _pendingDeletions = new();

    /// <summary>
    /// Optional assembly sharing options forwarded to created load contexts.
    /// </summary>
    private readonly PluginAssemblySharingOptions? _sharingOptions;

    /// <summary>
    /// Tracks whether this factory has been disposed (<c>0</c> = active, <c>1</c> = disposed).
    /// </summary>
    private Int32 _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="ShadowCopyPluginLoadContextFactory"/> class.
    /// </summary>
    ///
    /// <param name="options">
    /// Optional <see cref="ShadowCopyOptions"/> configuring the shadow-copy root directory and
    /// subdirectory copy behavior.
    /// </param>
    ///
    /// <param name="sharingOptions">
    /// Optional <see cref="PluginAssemblySharingOptions"/> controlling how plugin load contexts
    /// share assemblies with the host's default load context.
    /// </param>
    public ShadowCopyPluginLoadContextFactory(ShadowCopyOptions? options = null, PluginAssemblySharingOptions? sharingOptions = null)
    {
        ShadowCopyOptions effective = options ?? new ShadowCopyOptions();
        ArgumentException.ThrowIfNullOrWhiteSpace(effective.BaseDirectory, nameof(options));

        _baseDirectory = Path.GetFullPath(effective.BaseDirectory);
        _sessionDirectory = Path.Combine(_baseDirectory, $"{Environment.ProcessId}_{Guid.NewGuid():N}");
        _copySubdirectories = effective.CopySubdirectories;
        _sharingOptions = sharingOptions;

        if (effective.CleanStaleSessionsOnStartup)
        {
            CleanStaleSessions();
        }
    }

    /// <inheritdoc/>
    public PluginLoadResult Load(IFileInfo fileInfo)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(fileInfo);

        if (String.IsNullOrEmpty(fileInfo.PhysicalPath))
        {
            throw new ArgumentException("The provided file does not provide physical path information.", nameof(fileInfo));
        }

        // Opportunistically clean up shadow folders from previously unloaded plugins
        SweepPendingDeletions();

        String sourceFilePath = Path.GetFullPath(fileInfo.PhysicalPath);
        String sourceDirectory = Path.GetDirectoryName(sourceFilePath)
            ?? throw new ArgumentException("The provided file path does not contain a directory.", nameof(fileInfo));

        String pluginFolderName = Path.GetFileNameWithoutExtension(sourceFilePath);
        String shadowDirectory = Path.Combine(_sessionDirectory, $"{pluginFolderName}_{Guid.NewGuid():N}");
        String shadowEntryPath = Path.Combine(shadowDirectory, Path.GetFileName(sourceFilePath));

        try
        {
            CopyDirectory(sourceDirectory, shadowDirectory);

            PluginLoadContext loadContext = new(shadowEntryPath, fileInfo.Name, sharingOptions: _sharingOptions);
            try
            {
                loadContext.Unloading += _ => _pendingDeletions.Enqueue(shadowDirectory);
                Assembly entryAssembly = loadContext.LoadFromAssemblyPath(shadowEntryPath);
                return new PluginLoadResult(loadContext, entryAssembly);
            }
            catch
            {
                loadContext.Unload();
                throw;
            }
        }
        catch
        {
            TryDeleteDirectory(shadowDirectory);
            throw;
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        SweepPendingDeletions();
        TryDeleteDirectory(_sessionDirectory);
    }

    /// <summary>
    /// Copies files (and optionally subdirectories) from <paramref name="sourceDirectory"/>
    /// into <paramref name="destinationDirectory"/>, stripping <see cref="FileAttributes.ReadOnly"/>
    /// flags on copied files so later cleanup succeeds.
    /// </summary>
    ///
    /// <param name="sourceDirectory">
    /// The source plugin directory to copy from.
    /// </param>
    ///
    /// <param name="destinationDirectory">
    /// The destination shadow-copy directory to copy into.
    /// </param>
    private void CopyDirectory(String sourceDirectory, String destinationDirectory)
    {
        Directory.CreateDirectory(destinationDirectory);

        foreach (String sourceFile in Directory.EnumerateFiles(sourceDirectory))
        {
            if ((File.GetAttributes(sourceFile) & FileAttributes.ReparsePoint) != 0)
            {
                continue;
            }

            String destinationFile = Path.Combine(destinationDirectory, Path.GetFileName(sourceFile));
            File.Copy(sourceFile, destinationFile, overwrite: true);

            // Strip ReadOnly attribute so shadow cleanup can delete the copy cleanly
            FileAttributes attributes = File.GetAttributes(destinationFile);
            if ((attributes & FileAttributes.ReadOnly) != 0)
            {
                File.SetAttributes(destinationFile, attributes & ~FileAttributes.ReadOnly);
            }
        }

        if (!_copySubdirectories)
        {
            return;
        }

        foreach (String subdirectory in Directory.EnumerateDirectories(sourceDirectory))
        {
            String fullSubdirectory = Path.GetFullPath(subdirectory);

            if ((File.GetAttributes(fullSubdirectory) & FileAttributes.ReparsePoint) != 0)
            {
                continue;
            }

            // Prevent infinite recursion if BaseDirectory was placed inside the plugin directory tree
            if (fullSubdirectory.Equals(_baseDirectory, StringComparison.OrdinalIgnoreCase) ||
                fullSubdirectory.StartsWith(_baseDirectory + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            String destinationSubdirectory = Path.Combine(destinationDirectory, Path.GetFileName(subdirectory));
            CopyDirectory(fullSubdirectory, destinationSubdirectory);
        }
    }

    /// <summary>
    /// Attempts a single pass over <see cref="_pendingDeletions"/>, re-enqueuing any directory
    /// that is still locked by an uncollected <see cref="AssemblyLoadContext"/>.
    /// </summary>
    private void SweepPendingDeletions()
    {
        Int32 count = _pendingDeletions.Count;
        for (Int32 i = 0; i < count; i++)
        {
            if (!_pendingDeletions.TryDequeue(out String? directory))
            {
                break;
            }

            if (!TryDeleteDirectory(directory) && Directory.Exists(directory))
            {
                // Still locked by an uncollected ALC; retry on a later sweep or Dispose
                _pendingDeletions.Enqueue(directory);
            }
        }
    }

    /// <summary>
    /// Best-effort deletes <c>{processId}_{guid}</c> session directories under <see cref="_baseDirectory"/>
    /// whose owning process is no longer running.
    /// </summary>
    private void CleanStaleSessions()
    {
        if (!Directory.Exists(_baseDirectory))
        {
            return;
        }

        foreach (String directory in Directory.EnumerateDirectories(_baseDirectory))
        {
            String folderName = Path.GetFileName(directory);
            Int32 separatorIndex = folderName.IndexOf('_');
            if (separatorIndex <= 0)
            {
                continue;
            }

            if (!Int32.TryParse(folderName.AsSpan(0, separatorIndex), out Int32 processId) || processId <= 0)
            {
                continue;
            }

            if (processId == Environment.ProcessId || IsProcessRunning(processId))
            {
                continue;
            }

            TryDeleteDirectory(directory);
        }
    }

    /// <summary>
    /// Determines whether a process with the specified <paramref name="processId"/> is currently running.
    /// </summary>
    ///
    /// <param name="processId">
    /// The operating system process identifier to probe.
    /// </param>
    ///
    /// <returns>
    /// <see langword="true"/> if the process exists and has not exited; otherwise, <see langword="false"/>.
    /// </returns>
    private static Boolean IsProcessRunning(Int32 processId)
    {
        try
        {
            using Process process = Process.GetProcessById(processId);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>
    /// Attempts to recursively delete <paramref name="path"/> if it exists, swallowing
    /// transient file-lock errors.
    /// </summary>
    ///
    /// <param name="path">
    /// The directory path to delete.
    /// </param>
    ///
    /// <returns>
    /// <see langword="true"/> if the directory no longer exists or was deleted;
    /// otherwise, <see langword="false"/>.
    /// </returns>
    private static Boolean TryDeleteDirectory(String path)
    {
        if (!Directory.Exists(path))
        {
            return true;
        }

        try
        {
            Directory.Delete(path, recursive: true);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
