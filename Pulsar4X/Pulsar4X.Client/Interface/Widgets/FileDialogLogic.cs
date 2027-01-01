using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Pulsar4X.Client.Interface.Widgets;

/// <summary>A sidebar shortcut the caller supplies to <see cref="FileDialog"/>.</summary>
public readonly record struct FileDialogLocation(string Label, string? Path, string? Tooltip = null);

/// <summary>Caller-provided settings for one display of <see cref="FileDialog"/>.</summary>
public readonly record struct FileDialogOptions
{
    public IReadOnlyList<FileDialogLocation> Locations { get; init; } = System.Array.Empty<FileDialogLocation>();
    public string? FilterExtension { get; init; }
    public string? Title { get; init; }
    /// <summary>Extra files to show in the current folder (e.g. autosaves a <c>*.sav</c> filter would hide).
    /// Called with the folder path each time the listing is built.</summary>
    public Func<string, IReadOnlyList<FileDialogLogic.ExtraEntry>>? ExtraEntries { get; init; }

    public FileDialogOptions() {}
}

public enum FileDialogStatusKind
{
    Success,
    Error,
}

public readonly record struct FileDialogStatus(string Message, FileDialogStatusKind Kind)
{
    public static FileDialogStatus Success(string message) => new(message, FileDialogStatusKind.Success);
    public static FileDialogStatus Error(string message) => new(message, FileDialogStatusKind.Error);
}

/// <summary>
/// Pure save/load dialog rules: listing, sorting, the filter, delete-path
/// validation, and overwrite detection. No ImGui.
/// </summary>
public static class FileDialogLogic
{
    /// <summary>ASCII folder marker. The default font has no icon glyphs.</summary>
    public const string DirectoryMarker = "[DIR]";

    public readonly record struct Entry(
        string Name,
        bool IsDirectory,
        DateTime Modified,
        long? SizeBytes,
        string? DisplayName = null,
        string? GroupKey = null,
        int GroupOrder = 0);

    /// <summary>An extra file to merge into a listing (name in the folder, optional group under a base save).</summary>
    public readonly record struct ExtraEntry(
        string Name,
        string DisplayName,
        DateTime Modified,
        long? SizeBytes,
        string? GroupKey,
        int GroupOrder);

    public enum SortColumn
    {
        Name = 0,
        Modified = 1,
        Size = 2,
    }

    public enum SortOrder
    {
        Ascending,
        Descending,
    }

    /// <summary>
    /// True when <paramref name="name"/> is a single path segment that cannot
    /// walk out of the current folder (no slashes, no <c>.</c>/<c>..</c>, not rooted).
    /// </summary>
    public static bool IsPlainEntryName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;
        if (name is "." or "..")
            return false;
        if (name.IndexOfAny(['/', '\\']) >= 0)
            return false;
        if (Path.IsPathRooted(name))
            return false;
        return true;
    }

    public static bool PathsEqual(string a, string b)
    {
        a = Path.TrimEndingDirectorySeparator(a);
        b = Path.TrimEndingDirectorySeparator(b);
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return string.Equals(a, b, comparison);
    }

    /// <summary>
    /// Resolve <paramref name="name"/> inside <paramref name="folder"/> and
    /// confirm the parent of the result is still that folder.
    /// </summary>
    public static bool TryResolveInFolder(string? folder, string? name, out string fullPath)
    {
        fullPath = "";
        if (string.IsNullOrWhiteSpace(folder) || !IsPlainEntryName(name))
            return false;
        string folderFull;
        string combined;
        try
        {
            folderFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            combined = Path.GetFullPath(Path.Combine(folderFull, name!));
        }
        catch (Exception ex) when (ex is ArgumentException or PathTooLongException or NotSupportedException)
        {
            return false;
        }

        var parent = Path.GetDirectoryName(combined);
        if (parent == null)
            return false;
        parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent));
        if (!PathsEqual(parent, folderFull))
            return false;
        fullPath = combined;
        return true;
    }

    /// <summary>The parent of <paramref name="folder"/>, or null at a filesystem root.</summary>
    public static string? ParentPath(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
            return null;
        try
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            return Directory.GetParent(full)?.FullName;
        }
        catch (Exception ex) when (ex is ArgumentException or PathTooLongException or NotSupportedException or IOException)
        {
            return null;
        }
    }

    public static bool MatchesSaveFilter(string fileName, bool isDirectory, bool showAllFiles, string? extension)
    {
        if (isDirectory)
            return true;
        if (showAllFiles || string.IsNullOrEmpty(extension))
            return true;
        return fileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase);
    }

    public static List<Entry> SortEntries(IEnumerable<Entry> entries, SortColumn column, SortOrder order)
    {
        int dir = order == SortOrder.Descending ? -1 : 1;
        var list = new List<Entry>(entries);
        bool grouped = list.Exists(e => !string.IsNullOrEmpty(e.GroupKey));
        if (!grouped)
        {
            list.Sort((a, b) => ComparePlain(a, b, column, dir));
            return list;
        }

        string Key(Entry e) => e.IsDirectory ? "\0" + e.Name : (e.GroupKey ?? e.Name);
        var groupScore = new Dictionary<string, (DateTime Modified, long? Size, string Name)>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in list)
        {
            if (e.IsDirectory) continue;
            string k = Key(e);
            if (!groupScore.TryGetValue(k, out var s))
                groupScore[k] = (e.Modified, e.SizeBytes, k);
            else
            {
                var newest = e.Modified > s.Modified ? e.Modified : s.Modified;
                long? size = s.Size;
                if (e.SizeBytes is { } es && (size is null || es > size)) size = es;
                groupScore[k] = (newest, size, k);
            }
        }

        list.Sort((a, b) =>
        {
            int byKind = a.IsDirectory.CompareTo(b.IsDirectory);
            if (byKind != 0)
                return -byKind; // directories first
            string ka = Key(a), kb = Key(b);
            int cmp;
            if (!string.Equals(ka, kb, StringComparison.OrdinalIgnoreCase))
            {
                groupScore.TryGetValue(ka, out var sa);
                groupScore.TryGetValue(kb, out var sb);
                cmp = column switch
                {
                    SortColumn.Modified => sa.Modified.CompareTo(sb.Modified),
                    SortColumn.Size => Nullable.Compare(sa.Size, sb.Size),
                    _ => string.Compare(ka, kb, StringComparison.OrdinalIgnoreCase),
                };
                if (cmp == 0)
                    cmp = string.Compare(ka, kb, StringComparison.OrdinalIgnoreCase);
                return cmp * dir;
            }
            int byOrder = a.GroupOrder.CompareTo(b.GroupOrder);
            if (byOrder != 0) return byOrder; // base first, then autosaves newest first
            return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });
        return list;
    }

    static int ComparePlain(Entry a, Entry b, SortColumn column, int dir)
    {
        int byKind = a.IsDirectory.CompareTo(b.IsDirectory);
        if (byKind != 0)
            return -byKind; // directories first, in either sort direction
        int cmp = column switch
        {
            SortColumn.Modified => a.Modified.CompareTo(b.Modified),
            SortColumn.Size => Nullable.Compare(a.SizeBytes, b.SizeBytes),
            _ => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase),
        };
        if (cmp == 0)
            cmp = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        return cmp * dir;
    }

    /// <summary>Adds or decorates listing rows from <paramref name="extras"/>, and tags matching
    /// <c>GroupKey.sav</c> (or already-listed) files so sort can keep a group together.</summary>
    public static List<Entry> MergeExtras(IEnumerable<Entry> entries, IEnumerable<ExtraEntry> extras)
    {
        var list = new List<Entry>(entries);
        var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < list.Count; i++)
            index[list[i].Name] = i;

        var groups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var x in extras)
        {
            if (!string.IsNullOrEmpty(x.GroupKey))
                groups.Add(x.GroupKey);
        }

        for (int i = 0; i < list.Count; i++)
        {
            var e = list[i];
            if (e.IsDirectory || !string.IsNullOrEmpty(e.GroupKey)) continue;
            string stem = Path.GetFileNameWithoutExtension(e.Name);
            if (groups.Contains(stem))
                list[i] = e with { GroupKey = stem, GroupOrder = 0 };
        }

        foreach (var x in extras)
        {
            if (string.IsNullOrWhiteSpace(x.Name)) continue;
            if (index.TryGetValue(x.Name, out int i))
            {
                var e = list[i];
                list[i] = e with
                {
                    DisplayName = string.IsNullOrEmpty(x.DisplayName) ? e.DisplayName : x.DisplayName,
                    GroupKey = x.GroupKey ?? e.GroupKey,
                    GroupOrder = x.GroupOrder,
                };
            }
            else
            {
                index[x.Name] = list.Count;
                list.Add(new Entry(x.Name, false, x.Modified, x.SizeBytes, x.DisplayName, x.GroupKey, x.GroupOrder));
            }
        }
        return list;
    }

    public static bool TryListFolder(
        string? folder,
        bool showAllFiles,
        out List<Entry> entries,
        out string? error,
        string? extension = null)
    {
        entries = new List<Entry>();
        error = null;
        if (string.IsNullOrWhiteSpace(folder))
        {
            error = "No folder is selected.";
            return false;
        }

        string full;
        try
        {
            full = Path.GetFullPath(folder);
        }
        catch (Exception ex) when (ex is ArgumentException or PathTooLongException or NotSupportedException)
        {
            error = "That path is not valid.";
            return false;
        }

        DirectoryInfo dir;
        try
        {
            dir = new DirectoryInfo(full);
        }
        catch (Exception ex) when (ex is ArgumentException or PathTooLongException or NotSupportedException)
        {
            error = "That path is not valid.";
            return false;
        }

        if (!dir.Exists)
        {
            error = "That folder does not exist.";
            return false;
        }

        FileSystemInfo[] infos;
        try
        {
            infos = dir.GetFileSystemInfos();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = ex.Message;
            return false;
        }

        foreach (var info in infos)
        {
            bool isDir;
            try
            {
                isDir = IsDirectoryEntry(info);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            if (!MatchesSaveFilter(info.Name, isDir, showAllFiles, extension))
                continue;

            long? size = null;
            if (!isDir && info is FileInfo file)
            {
                try { size = file.Length; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }

            DateTime modified = default;
            try { modified = info.LastWriteTime; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

            entries.Add(new Entry(info.Name, isDir, modified, size));
        }

        return true;
    }

    static bool IsDirectoryEntry(FileSystemInfo info)
    {
        if (info is DirectoryInfo)
            return true;
        try
        {
            return (info.Attributes & FileAttributes.Directory) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// A file in <paramref name="folder"/> may be deleted only when it is a regular
    /// file (not a directory, including a symlinked directory) whose name is in the
    /// current listing and whose resolved parent is that folder.
    /// </summary>
    public static bool TryGetDeletableFile(
        string? folder,
        string? name,
        IReadOnlyCollection<string> listingFileNames,
        out string fullPath,
        out string? refusal)
    {
        fullPath = "";
        if (!TryResolveInFolder(folder, name, out fullPath))
        {
            refusal = "That item cannot be deleted.";
            return false;
        }

        if (!ContainsName(listingFileNames, name!))
        {
            refusal = "That item is not in the current folder listing.";
            return false;
        }

        if (IsDirectoryOrDirectoryLink(fullPath))
        {
            refusal = "Folders cannot be deleted from this dialog.";
            return false;
        }

        if (!File.Exists(fullPath))
        {
            refusal = "That file is no longer in this folder.";
            return false;
        }

        refusal = null;
        return true;
    }

    public static bool TryDeleteFile(
        string? folder,
        string? name,
        IReadOnlyCollection<string> listingFileNames,
        out string? error)
    {
        if (!TryGetDeletableFile(folder, name, listingFileNames, out var path, out error))
            return false;
        try
        {
            File.Delete(path);
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = "Could not delete '" + name + "': " + ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Save-mode file name: trimmed, and <paramref name="extension"/> appended when the
    /// name has no extension. A name that already has an extension is kept as typed.
    /// If <paramref name="extension"/> is null or empty, the trimmed name is returned unchanged.
    /// </summary>
    public static string NormalizeSaveName(string? name, string? extension)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "";
        string trimmed = name.Trim();
        if (trimmed is "." or "..")
            return trimmed;
        if (Path.HasExtension(trimmed) || string.IsNullOrEmpty(extension))
            return trimmed;
        if (!extension.StartsWith('.'))
            extension = "." + extension;
        trimmed = trimmed.TrimEnd('.');
        return trimmed.Length == 0 ? "" : trimmed + extension;
    }

    public static bool WouldOverwrite(string? folder, string? fileName)
    {
        if (!TryResolveInFolder(folder, fileName, out var path))
            return false;
        return File.Exists(path) && !IsDirectoryOrDirectoryLink(path);
    }

    public readonly record struct DeleteItemResult(string Name, bool Ok, string? Error);

    /// <summary>Delete each name through <see cref="TryDeleteFile"/> and collect the results.</summary>
    public static List<DeleteItemResult> DeleteFiles(
        string? folder,
        IReadOnlyList<string> names,
        IReadOnlyCollection<string> listingFileNames)
    {
        var results = new List<DeleteItemResult>(names.Count);
        foreach (var name in names)
        {
            bool ok = TryDeleteFile(folder, name, listingFileNames, out var error);
            results.Add(new DeleteItemResult(name, ok, error));
        }
        return results;
    }

    /// <summary>
    /// e.g. "2 deleted", or "2 deleted, 1 failed: x.sav (reason)".
    /// </summary>
    public static FileDialogStatus FormatDeleteSummary(IReadOnlyList<DeleteItemResult> results)
    {
        int deleted = 0;
        var failed = new List<DeleteItemResult>();
        foreach (var r in results)
        {
            if (r.Ok)
                deleted++;
            else
                failed.Add(r);
        }
        if (failed.Count == 0)
            return FileDialogStatus.Success(deleted + " deleted");
        var parts = new List<string>(failed.Count);
        foreach (var f in failed)
            parts.Add(f.Name + " (" + ShortDeleteReason(f.Name, f.Error) + ")");
        return FileDialogStatus.Error(deleted + " deleted, " + failed.Count + " failed: " + string.Join("; ", parts));
    }

    public static string DeleteConfirmHeader(IReadOnlyList<string> names)
    {
        if (names.Count == 1)
            return DeleteConfirmMessage(names[0]);
        return "Delete " + names.Count + " files? This cannot be undone.";
    }

    static string ShortDeleteReason(string name, string? error)
    {
        if (string.IsNullOrWhiteSpace(error))
            return "failed";
        string prefix = "Could not delete '" + name + "': ";
        if (error.StartsWith(prefix, StringComparison.Ordinal))
            return error.Substring(prefix.Length);
        return error;
    }

    public static string DeleteConfirmMessage(string fileName)
        => "Delete '" + fileName + "'? This cannot be undone.";

    public static string OverwriteConfirmMessage(string fileName)
        => "'" + fileName + "' already exists. Overwrite it?";

    public static string FormatSize(long? bytes)
    {
        if (bytes == null)
            return "-";
        long n = bytes.Value;
        if (n < 1024)
            return n + " B";
        double kb = n / 1024.0;
        if (kb < 1024)
            return kb.ToString("0.#") + " KB";
        double mb = kb / 1024.0;
        if (mb < 1024)
            return mb.ToString("0.#") + " MB";
        return (mb / 1024.0).ToString("0.#") + " GB";
    }

    public static string FormatModified(DateTime value)
        => value == default ? "" : value.ToString("yyyy-MM-dd HH:mm");

    public static string DisplayName(Entry entry)
    {
        if (!string.IsNullOrEmpty(entry.DisplayName))
            return entry.DisplayName;
        return entry.IsDirectory ? DirectoryMarker + " " + entry.Name : entry.Name;
    }


    /// <summary>
    /// A sidebar location is usable only when its path is a real directory.
    /// </summary>
    public static bool IsLocationAvailable(FileDialogLocation location, out string? unavailableReason)
    {
        if (string.IsNullOrWhiteSpace(location.Path))
        {
            unavailableReason = UnavailableTooltip(location);
            return false;
        }

        try
        {
            string full = Path.GetFullPath(location.Path);
            if (Directory.Exists(full))
            {
                unavailableReason = null;
                return true;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or PathTooLongException or NotSupportedException or IOException)
        {
            unavailableReason = UnavailableTooltip(location);
            return false;
        }

        unavailableReason = UnavailableTooltip(location);
        return false;
    }

    public static string UnavailableTooltip(FileDialogLocation location)
    {
        if (!string.IsNullOrWhiteSpace(location.Tooltip))
            return location.Tooltip.TrimEnd('.') + " is not available.";
        return "That folder is not available.";
    }

    static bool ContainsName(IReadOnlyCollection<string> names, string name)
    {
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        foreach (var n in names)
        {
            if (string.Equals(n, name, comparison))
                return true;
        }
        return false;
    }

    static bool IsDirectoryOrDirectoryLink(string path)
    {
        try
        {
            if (Directory.Exists(path))
                return true;
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                // ResolveLinkTarget works even when Exists is ambiguous.
            }

            FileAttributes attr;
            try { attr = File.GetAttributes(path); }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return false;
            }

            if ((attr & FileAttributes.Directory) != 0)
                return true;

            if ((attr & FileAttributes.ReparsePoint) != 0)
            {
                var target = File.ResolveLinkTarget(path, returnFinalTarget: true);
                if (target is DirectoryInfo)
                    return true;
                if (target != null && Directory.Exists(target.FullName))
                    return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // If we cannot tell, treat an existing directory-looking path as a directory.
            try { return Directory.Exists(path); }
            catch { return true; }
        }

        return false;
    }
}
