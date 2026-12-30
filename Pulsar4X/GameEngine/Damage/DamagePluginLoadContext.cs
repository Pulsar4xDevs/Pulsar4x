using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;

namespace Pulsar4X.Damage;

/// <summary>
/// The load context of one damage engine plugin DLL. The plugin's own managed dependencies (for instance SandSim.Core.dll) and
/// native libraries (libsandsim_c.so / sandsim_c.dll) are found next to it (through its .deps.json when it has one, by file
/// name when it does not), while <c>Pulsar4X.Damage.Abstractions</c> and anything the host has already loaded (the framework,
/// Pulsar4X itself) always come from the host, so the plugin's <c>IDamageEngine</c> is the host's <c>IDamageEngine</c>.
/// </summary>
public sealed class DamagePluginLoadContext : AssemblyLoadContext
{
    /// <summary>Assemblies that always resolve from the host, even when the plugin folder carries its own copy.</summary>
    public static readonly IReadOnlyList<string> HostAssemblies = new[] { "Pulsar4X.Damage.Abstractions" };

    readonly AssemblyDependencyResolver? _resolver;
    readonly Dictionary<string, Assembly> _loaded = new(StringComparer.Ordinal);

    /// <summary>The plugin DLL this context was made for.</summary>
    public string PluginPath { get; }

    /// <summary>The folder of <see cref="PluginPath"/>; dependencies are looked up here first.</summary>
    public string PluginDirectory { get; }

    public DamagePluginLoadContext(string pluginDllPath)
        : base("damage-plugin:" + Path.GetFileNameWithoutExtension(pluginDllPath), isCollectible: false)
    {
        PluginPath = Path.GetFullPath(pluginDllPath);
        PluginDirectory = Path.GetDirectoryName(PluginPath) ?? ".";
        try
        {
            _resolver = new AssemblyDependencyResolver(PluginPath);
        }
        catch (Exception)
        {
            _resolver = null; // no hostpolicy, or an unreadable deps.json: plain probing in the plugin folder still works
        }
    }

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        string? name = assemblyName.Name;
        if (string.IsNullOrEmpty(name))
            return null;
        // Null hands the request to the default context: the host's copy.
        foreach (string shared in HostAssemblies)
            if (string.Equals(name, shared, StringComparison.OrdinalIgnoreCase))
                return null;
        foreach (var loaded in Default.Assemblies)
            if (string.Equals(loaded.GetName().Name, name, StringComparison.OrdinalIgnoreCase))
                return null;

        string? path = _resolver?.ResolveAssemblyToPath(assemblyName);
        if (path == null || !File.Exists(path))
        {
            path = Path.Combine(PluginDirectory, name + ".dll");
            if (!File.Exists(path))
                return null; // not ours: the default context may still have it
        }
        return LoadManagedAssembly(path);
    }

    /// <summary>
    /// Loads a managed plugin assembly or dependency from bytes, so Windows does not keep its file locked: the plugin
    /// can be deleted or replaced while it is loaded. An assembly loaded this way has an empty Location; the context
    /// knows where the plugin is through <see cref="PluginPath"/>.
    /// </summary>
    internal Assembly LoadManagedAssembly(string path)
    {
        string full = Path.GetFullPath(path);
        lock (_loaded)
        {
            if (_loaded.TryGetValue(full, out var existing))
                return existing;
            using var assemblyStream = new MemoryStream(File.ReadAllBytes(full));
            Assembly assembly;
            string pdb = Path.ChangeExtension(full, ".pdb");
            if (File.Exists(pdb))
            {
                using var symbols = new MemoryStream(File.ReadAllBytes(pdb));
                try
                {
                    assembly = LoadFromStream(assemblyStream, symbols);
                }
                catch (BadImageFormatException)
                {
                    // A non-portable or stale PDB: load without symbols.
                    assemblyStream.Position = 0;
                    assembly = LoadFromStream(assemblyStream);
                }
            }
            else
            {
                assembly = LoadFromStream(assemblyStream);
            }
            _loaded[full] = assembly;
            return assembly;
        }
    }

    protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
    {
        string? path = ResolveNativeLibraryPath(unmanagedDllName);
        return path == null ? IntPtr.Zero : LoadUnmanagedDllFromPath(path);
    }

    /// <summary>
    /// The file a native library name (as written in a DllImport, "sandsim_c", or with an extension) is found at: the
    /// dependency resolver's answer first, then the plugin folder, <c>runtimes/&lt;rid&gt;/native</c> and the generic
    /// <c>runtimes/&lt;os&gt;/native</c> beside it, trying the platform's file name forms (<see cref="NativeFileNames"/>). Null when none exists.
    /// </summary>
    public string? ResolveNativeLibraryPath(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;
        try
        {
            string? resolved = _resolver?.ResolveUnmanagedDllToPath(name);
            if (resolved != null && File.Exists(resolved))
                return resolved;
        }
        catch (Exception)
        {
            // fall through to probing
        }
        var folders = new List<string> { PluginDirectory };
        foreach (string rid in RuntimeFolders())
            folders.Add(Path.Combine(PluginDirectory, "runtimes", rid, "native"));
        return FindNativeLibrary(folders, name, OperatingSystem.IsWindows(), OperatingSystem.IsMacOS());
    }

    /// <summary>The first existing file, folder by folder, for <paramref name="name"/> in any of <see cref="NativeFileNames"/>.</summary>
    public static string? FindNativeLibrary(IEnumerable<string> folders, string name, bool windows, bool macOs)
    {
        foreach (string folder in folders)
        {
            if (!Directory.Exists(folder))
                continue;
            foreach (string file in NativeFileNames(name, windows, macOs))
            {
                string path = Path.Combine(folder, file);
                if (File.Exists(path))
                    return path;
            }
        }
        return null;
    }

    /// <summary>
    /// The file names a native library may have, best first. Linux: the name as given, <c>lib&lt;name&gt;.so</c>, <c>&lt;name&gt;.so</c>;
    /// Windows: the name as given, <c>&lt;name&gt;.dll</c>; macOS: the name as given, <c>lib&lt;name&gt;.dylib</c>, <c>&lt;name&gt;.dylib</c>.
    /// A name that already carries the platform extension is not given it twice, and one with a folder part gives nothing (it is no bare name).
    /// </summary>
    public static IReadOnlyList<string> NativeFileNames(string name, bool windows, bool macOs)
    {
        var names = new List<string>();
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(new[] { '/', '\\' }) >= 0)
            return names;
        void add(string n)
        {
            if (!names.Contains(n))
                names.Add(n);
        }
        string ext = windows ? ".dll" : macOs ? ".dylib" : ".so";
        bool hasExt = name.EndsWith(ext, StringComparison.OrdinalIgnoreCase) || (!windows && !macOs && name.Contains(".so.", StringComparison.Ordinal));
        add(name);
        if (windows)
        {
            if (!hasExt)
                add(name + ext);
            return names;
        }
        if (!hasExt)
        {
            add("lib" + name + ext);
            add(name + ext);
        }
        else if (!name.StartsWith("lib", StringComparison.Ordinal))
        {
            add("lib" + name);
        }
        return names;
    }

    static IEnumerable<string> RuntimeFolders()
    {
        string os = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux";
        string arch = RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant();
        yield return $"{os}-{arch}";
        yield return os;
        string rid = RuntimeInformation.RuntimeIdentifier;
        if (!string.IsNullOrEmpty(rid) && rid != $"{os}-{arch}")
            yield return rid;
    }
}

