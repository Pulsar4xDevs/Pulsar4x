using System.Security.Cryptography;
using System.Text;

namespace Pulsar4X.Api.Net;

/// <summary>
/// Hash of a mod set's data files, so server and client can check they share identical definitions
/// (<see cref="ConnectRequest.ModManifestHash"/>). Order-independent over folders, stable over paths
/// (relative, '/'-separated) and content.
/// </summary>
public static class ModManifestHasher
{
    public static string Compute(IEnumerable<string> modFolders)
    {
        using var all = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var entries = new List<string>();
        foreach (var folder in modFolders.Select(Path.GetFullPath).Distinct().OrderBy(f => Path.GetFileName(f), StringComparer.Ordinal))
        {
            if (!Directory.Exists(folder)) continue;
            string modName = Path.GetFileName(folder);
            foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            {
                string rel = modName + "/" + Path.GetRelativePath(folder, file).Replace('\\', '/');
                using var sha = SHA256.Create();
                using var fs = File.OpenRead(file);
                entries.Add(rel + ":" + Convert.ToHexString(sha.ComputeHash(fs)));
            }
        }
        foreach (var e in entries.OrderBy(e => e, StringComparer.Ordinal))
            all.AppendData(Encoding.UTF8.GetBytes(e + "\n"));
        return Convert.ToHexString(all.GetHashAndReset()).ToLowerInvariant();
    }
}
