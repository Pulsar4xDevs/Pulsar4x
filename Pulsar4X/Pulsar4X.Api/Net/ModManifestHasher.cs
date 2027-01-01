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
    /// <summary>Hash of every top-level folder under a mods directory (the same set on server and client).</summary>
    public static string ComputeForModsDirectory(string modsDirectory)
        => Compute(Directory.Exists(modsDirectory) ? Directory.GetDirectories(modsDirectory) : Array.Empty<string>());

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
                // CR bytes are skipped so a Windows checkout (CRLF) and a Linux one hash alike.
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                using var fs = File.OpenRead(file);
                var buf = new byte[1 << 16];
                int n;
                while ((n = fs.Read(buf, 0, buf.Length)) > 0)
                {
                    int w = 0;
                    for (int i = 0; i < n; i++) if (buf[i] != 0x0D) buf[w++] = buf[i];
                    sha.AppendData(buf, 0, w);
                }
                entries.Add(rel + ":" + Convert.ToHexString(sha.GetHashAndReset()));
            }
        }
        foreach (var e in entries.OrderBy(e => e, StringComparer.Ordinal))
            all.AppendData(Encoding.UTF8.GetBytes(e + "\n"));
        return Convert.ToHexString(all.GetHashAndReset()).ToLowerInvariant();
    }
}
