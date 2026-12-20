// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Diagnostics.CodeAnalysis;

namespace Quorix.FinancialSkills.Importer.Journal;

/// <summary>
/// The journal folder, read only inside itself: a file is opened only when its real path, with every link in
/// it resolved, lies inside the folder's real path, and on Linux the opened handle is checked again, so a link
/// swapped in between the check and the open is caught as well. A folder is listed only when its real path
/// lies inside as well, so the names of files outside never reach the report. Paths are compared ordinally on
/// every platform: a case-insensitive comparison would let a sibling such as <c>JOURNAL</c> pass for
/// <c>journal</c> on a case-sensitive volume. Every failure is a reason, never an exception.
/// </summary>
public sealed class JournalFolder
{
    private const int MaxLinkHops = 32;

    private readonly string _realRoot;

    /// <exception cref="DirectoryNotFoundException">The folder does not exist.</exception>
    public JournalFolder(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (!Directory.Exists(Root))
        {
            throw new DirectoryNotFoundException($"The journal folder {Root} does not exist; pass the value-journal folder.");
        }

        _realRoot = RealPath(Root) ?? Root;
    }

    /// <summary>The folder's full path, without a trailing separator.</summary>
    public string Root { get; }

    /// <summary>The path relative to the root, with forward slashes.</summary>
    public string Relative(string full) => Path.GetRelativePath(Root, full).Replace('\\', '/');

    /// <summary>
    /// Opens <paramref name="path"/> (relative to the root, or full) for reading, or says why not: it is outside
    /// the journal, reaches outside it through a link, is missing, or cannot be read.
    /// </summary>
    public bool TryOpen(string path, [NotNullWhen(true)] out FileStream? stream, [NotNullWhen(false)] out string? problem)
    {
        ArgumentNullException.ThrowIfNull(path);
        stream = null;
        if (!TryLocate(path, out string? real, out problem))
        {
            return false;
        }

        if (Directory.Exists(real))
        {
            problem = "the path is a folder, not a file";
            return false;
        }

        if (!File.Exists(real))
        {
            problem = "the file is missing";
            return false;
        }

        try
        {
            stream = new FileStream(real, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            problem = $"the file cannot be read ({exception.Message})";
            return false;
        }

        if (OperatingSystem.IsLinux() && new FileInfo($"/proc/self/fd/{stream.SafeFileHandle.DangerousGetHandle()}").LinkTarget is { } opened && !Inside(opened, _realRoot))
        {
            stream.Dispose();
            stream = null;
            problem = "the path leads outside the journal folder through a link";
            return false;
        }

        problem = null;
        return true;
    }

    /// <summary>The files matching <paramref name="pattern"/> directly in <paramref name="folder"/>, in name order; or why the folder cannot be listed.</summary>
    public IReadOnlyList<string> Files(string folder, string pattern, out string? problem)
    {
        string directory = Path.Combine(Root, folder);
        problem = null;
        if (!Directory.Exists(directory))
        {
            return [];
        }

        if (folder.Length > 0 && !TryLocate(folder, out _, out problem))
        {
            return [];
        }

        try
        {
            // Listed under its own path, so reported names stay relative to the journal; each file is located
            // again when it is opened.
            return [.. Directory.EnumerateFiles(directory, pattern, SearchOption.TopDirectoryOnly).Order(StringComparer.Ordinal)];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            problem = $"the folder cannot be listed ({exception.Message})";
            return [];
        }
    }

    /// <summary>The real path of <paramref name="path"/> when it and its real path are inside the journal; otherwise why not.</summary>
    private bool TryLocate(string path, [NotNullWhen(true)] out string? real, [NotNullWhen(false)] out string? problem)
    {
        real = null;
        string full;
        try
        {
            full = Path.GetFullPath(Path.Combine(Root, path));
            if (!Inside(full, Root))
            {
                problem = "the path is outside the journal folder";
                return false;
            }

            real = RealPath(full);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            problem = "the path is not a valid file path";
            return false;
        }

        if (real is null || !Inside(real, _realRoot))
        {
            real = null;
            problem = "the path leads outside the journal folder through a link";
            return false;
        }

        problem = null;
        return true;
    }

    private static bool Inside(string path, string root) =>
        path.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, StringComparison.Ordinal);

    /// <summary>The path with every link in it resolved, or null when the links loop or cannot be read.</summary>
    private static string? RealPath(string path, int hops = 0)
    {
        if (hops > MaxLinkHops)
        {
            return null;
        }

        string full = Path.GetFullPath(path);
        string root = Path.GetPathRoot(full)!;
        string[] parts = full[root.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        string current = root;
        for (int i = 0; i < parts.Length; i++)
        {
            string next = Path.Combine(current, parts[i]);
            string? target;
            try
            {
                target = new FileInfo(next).LinkTarget;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return null;
            }

            if (target is not null)
            {
                string resolved = Path.IsPathRooted(target) ? target : Path.Combine(current, target);
                return RealPath(Path.Combine([resolved, .. parts[(i + 1)..]]), hops + 1);
            }

            current = next;
        }

        return current;
    }
}
