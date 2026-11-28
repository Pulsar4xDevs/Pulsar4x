using System;
using System.IO;
using System.Linq;
using System.Reflection;

namespace Pulsar4X.Client;

/// <summary>
/// Build identity for the overlay, <c>--version</c>, feedback, and save stamps.
/// Prefers the assembly informational version (the same string as <c>--version</c>,
/// including a <c>+sha</c> when the SDK recorded one). Looks at a git checkout
/// only when that is missing, and never returns a git error string.
/// </summary>
public static class AssemblyInfo
{
    static readonly Lazy<string> DisplayVersion = new(ReadDisplayVersion);
    static readonly Lazy<string?> GitHash = new(ReadGitHash);

    /// <summary>Informational version of the running app (host when that is loaded, else this assembly).</summary>
    public static string GetDisplayVersion() => GetDisplayVersion(VersionAssembly);

    public static string GetDisplayVersion(Assembly assembly)
    {
        var info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
            return info;
        return assembly.GetName().Version?.ToString() ?? "unknown";
    }

    /// <summary>
    /// A commit id when one is known (baked metadata, the informational-version
    /// <c>+sha</c>, or <c>.git</c> in a dev checkout). Otherwise the display version.
    /// Never a git error message.
    /// </summary>
    public static string GetGitHash() => GitHash.Value ?? DisplayVersion.Value;

    static Assembly VersionAssembly
    {
        get
        {
            var entry = Assembly.GetEntryAssembly();
            var entryName = entry?.GetName().Name;
            if (entryName == "Pulsar4X.Client.Host")
                return entry!;
            return typeof(AssemblyInfo).Assembly;
        }
    }

    static string ReadDisplayVersion() => GetDisplayVersion(VersionAssembly);

    static string? ReadGitHash()
    {
        var baked = VersionAssembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "GitHash")?.Value;
        if (!string.IsNullOrWhiteSpace(baked))
            return baked;

        var info = GetDisplayVersion();
        var plus = info.LastIndexOf('+');
        if (plus >= 0 && plus < info.Length - 1)
            return info[(plus + 1)..];

        return TryReadGitHeadHash();
    }

    static string? TryReadGitHeadHash()
    {
        try
        {
            var directoryInfo = new DirectoryInfo(Directory.GetCurrentDirectory());
            while (directoryInfo != null && !Directory.Exists(Path.Combine(directoryInfo.FullName, ".git")))
                directoryInfo = directoryInfo.Parent;
            if (directoryInfo == null)
                return null;

            string gitHeadLogPath = Path.Combine(directoryInfo.FullName, ".git", "logs", "HEAD");
            if (!File.Exists(gitHeadLogPath))
                return null;

            string[] lines = File.ReadAllLines(gitHeadLogPath);
            if (lines.Length == 0)
                return null;

            string lastLine = lines[lines.Length - 1];
            string[] parts = lastLine.Split(' ');
            if (parts.Length > 1 && parts[1].Length >= 7)
                return parts[1].Substring(0, 7);
            return null;
        }
        catch
        {
            return null;
        }
    }
}
