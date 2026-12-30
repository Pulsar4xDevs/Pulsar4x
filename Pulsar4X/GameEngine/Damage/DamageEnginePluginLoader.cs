using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Damage;

/// <summary>One engine found in a plugin.</summary>
public sealed record LoadedDamagePlugin(string EngineId, string AssemblyPath, string TypeName);

/// <summary>What a plugin search found: the engine factories to register and a line for everything it skipped or failed on.</summary>
public sealed class DamagePluginLoadReport
{
    public static DamagePluginLoadReport Empty { get; } = new(Array.Empty<IDamageEngineFactory>(), Array.Empty<LoadedDamagePlugin>(), Array.Empty<string>());

    public IReadOnlyList<IDamageEngineFactory> Factories { get; }
    public IReadOnlyList<LoadedDamagePlugin> Plugins { get; }
    /// <summary>Skips, failures and notes, in search order. Nothing in here stopped startup.</summary>
    public IReadOnlyList<string> Messages { get; }

    public DamagePluginLoadReport(IReadOnlyList<IDamageEngineFactory> factories, IReadOnlyList<LoadedDamagePlugin> plugins, IReadOnlyList<string> messages)
    {
        Factories = factories;
        Plugins = plugins;
        Messages = messages;
    }

    /// <summary>Registers every found factory whose id the registry does not have yet (a plugin never replaces a registered engine).</summary>
    public void RegisterInto(DamageEngineRegistry registry)
    {
        foreach (var factory in Factories)
            if (!registry.TryGet(factory.Info.Id, out _))
                registry.Register(factory);
    }
}

/// <summary>
/// Finds damage engines in plugin folders and loads each plugin DLL into its own <see cref="DamagePluginLoadContext"/>.
/// <para>Where it looks (<see cref="SearchPaths"/>), in this order, the first engine with an id winning:
/// every entry of the <see cref="EnvironmentVariable"/> environment variable (a <see cref="Path.PathSeparator"/> separated list), then
/// <c>damage-engines</c> next to the application (<see cref="DefaultPluginsPath"/>). An entry is a plugin folder (it holds a plugin DLL),
/// a folder of plugin folders (<c>&lt;entry&gt;/&lt;engine-name&gt;/Pulsar4X.Damage.SandSim.dll</c>), or a plugin DLL itself.</para>
/// <para>What counts as a plugin DLL: a managed assembly in the folder (not in its sub folders) that references
/// <c>Pulsar4X.Damage.Abstractions</c>. Its dependencies (SandSim.Core.dll, native libraries) are not plugins and are skipped
/// without being loaded as such. In it, each public, non-abstract class with a public parameterless constructor that is an
/// <see cref="IDamageEngineFactory"/> or an <see cref="IDamageEngine"/> is an engine (a type that is both counts once, as its
/// factory). An <see cref="IDamageEngine"/> receives its <see cref="DamageEngineContext"/> through <see cref="IDamageEngineConfigurable"/>.</para>
/// <para>Nothing here throws on a bad plugin: a missing folder, a corrupt or incompatible DLL, a type that will not construct or an id
/// that is already taken (the built-in "simple" included) is skipped and noted in <see cref="DamagePluginLoadReport.Messages"/>.</para>
/// </summary>
public static class DamageEnginePluginLoader
{
    public const string EnvironmentVariable = "PULSAR4X_DAMAGE_PLUGINS";
    public const string DefaultFolderName = "damage-engines";

    static readonly Lazy<DamagePluginLoadReport> SharedReport = new(() => LoadAll(SearchPaths()), true);

    /// <summary>The plugins of this process's default search paths, loaded once on first use and shared by every game.</summary>
    public static DamagePluginLoadReport Shared => SharedReport.Value;

    /// <summary><c>damage-engines</c> beside the application.</summary>
    public static string DefaultPluginsPath => Path.Combine(AppContext.BaseDirectory, DefaultFolderName);

    /// <summary>
    /// The search entries: those of <paramref name="environmentValue"/> (the environment variable's value; null reads the real
    /// one) in order, then <paramref name="defaultPath"/> (null is <see cref="DefaultPluginsPath"/>), without repeats.
    /// </summary>
    public static IReadOnlyList<string> SearchPaths(string? environmentValue = null, string? defaultPath = null)
    {
        environmentValue ??= Environment.GetEnvironmentVariable(EnvironmentVariable);
        var paths = new List<string>();
        if (!string.IsNullOrWhiteSpace(environmentValue))
            paths.AddRange(environmentValue.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        paths.Add(defaultPath ?? DefaultPluginsPath);
        return paths.Select(Path.GetFullPath).Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>Searches <paramref name="searchPaths"/> (see the class remarks) and loads what it finds. Never throws.</summary>
    /// <param name="reservedIds">Ids no plugin may take, besides "simple".</param>
    public static DamagePluginLoadReport LoadAll(IEnumerable<string> searchPaths, IEnumerable<string>? reservedIds = null)
    {
        var factories = new List<IDamageEngineFactory>();
        var plugins = new List<LoadedDamagePlugin>();
        var messages = new List<string>();
        var taken = new HashSet<string>(reservedIds ?? Array.Empty<string>(), StringComparer.Ordinal) { SimpleDamageEngine.EngineId };
        var seenDlls = new HashSet<string>(StringComparer.Ordinal);
        string defaultRoot = Path.GetFullPath(DefaultPluginsPath);

        foreach (string entry in searchPaths)
        {
            try
            {
                foreach (string dll in PluginDlls(entry, defaultRoot, messages))
                    if (seenDlls.Add(dll))
                        LoadPlugin(dll, taken, factories, plugins, messages);
            }
            catch (Exception e)
            {
                messages.Add($"Damage plugins: searching '{entry}' failed, skipped: {e.Message}");
            }
        }
        return new DamagePluginLoadReport(factories, plugins, messages);
    }

    /// <summary>The plugin DLLs an entry stands for, in ordinal order. A missing entry is noted unless it is the default folder.</summary>
    static IEnumerable<string> PluginDlls(string entry, string defaultRoot, List<string> messages)
    {
        string full = Path.GetFullPath(entry);
        if (File.Exists(full))
        {
            if (IsPluginCandidate(full, messages))
                yield return full;
            yield break;
        }
        if (!Directory.Exists(full))
        {
            if (!string.Equals(full, defaultRoot, StringComparison.Ordinal))
                messages.Add($"Damage plugins: '{entry}' does not exist, skipped.");
            yield break;
        }

        var own = CandidatesIn(full, messages);
        if (own.Count > 0)
        {
            foreach (string dll in own)
                yield return dll;
            yield break;
        }
        foreach (string sub in Directory.EnumerateDirectories(full).OrderBy(d => d, StringComparer.Ordinal))
            foreach (string dll in CandidatesIn(sub, messages))
                yield return dll;
    }

    static List<string> CandidatesIn(string folder, List<string> messages)
    {
        var found = new List<string>();
        foreach (string dll in Directory.EnumerateFiles(folder, "*.dll").OrderBy(d => d, StringComparer.Ordinal))
            if (IsPluginCandidate(dll, messages))
                found.Add(dll);
        return found;
    }

    /// <summary>
    /// True for a managed assembly that references the abstractions, judged from its metadata without loading it. Native libraries and
    /// plain dependencies are false and not noted; a file that is not a valid assembly at all is false and noted.
    /// </summary>
    static bool IsPluginCandidate(string path, List<string> messages)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var pe = new PEReader(stream);
            if (!pe.HasMetadata)
                return false; // a native library
            var md = pe.GetMetadataReader();
            string? self = md.GetString(md.GetAssemblyDefinition().Name);
            if (DamagePluginLoadContext.HostAssemblies.Contains(self, StringComparer.OrdinalIgnoreCase))
                return false; // the contract's own copy
            foreach (var handle in md.AssemblyReferences)
                if (DamagePluginLoadContext.HostAssemblies.Contains(md.GetString(md.GetAssemblyReference(handle).Name), StringComparer.OrdinalIgnoreCase))
                    return true;
            return false;
        }
        catch (Exception e) when (e is BadImageFormatException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            messages.Add($"Damage plugins: '{path}' is not a readable .NET assembly, skipped ({e.GetType().Name}).");
            return false;
        }
    }

    static void LoadPlugin(string dll, HashSet<string> taken, List<IDamageEngineFactory> factories, List<LoadedDamagePlugin> plugins, List<string> messages)
    {
        Type[] types;
        Assembly assembly;
        try
        {
            assembly = new DamagePluginLoadContext(dll).LoadFromAssemblyPath(dll);
            types = assembly.GetExportedTypes();
        }
        catch (Exception e)
        {
            messages.Add($"Damage plugins: '{dll}' could not be loaded, skipped: {e.GetType().Name}: {e.Message}");
            return;
        }

        bool Candidate(Type t) => t is { IsClass: true, IsAbstract: false, IsGenericTypeDefinition: false } && t.GetConstructor(Type.EmptyTypes) != null;
        var factoryTypes = types.Where(t => Candidate(t) && typeof(IDamageEngineFactory).IsAssignableFrom(t));
        var engineTypes = types.Where(t => Candidate(t) && typeof(IDamageEngine).IsAssignableFrom(t) && !typeof(IDamageEngineFactory).IsAssignableFrom(t));
        int before = plugins.Count;
        foreach (var type in factoryTypes.Concat(engineTypes).OrderBy(t => t.FullName, StringComparer.Ordinal))
        {
            IDamageEngineFactory factory;
            try
            {
                factory = typeof(IDamageEngineFactory).IsAssignableFrom(type)
                    ? (IDamageEngineFactory)Activator.CreateInstance(type)!
                    : PluginEngineFactory.Probe(type);
                var info = factory.Info ?? throw new InvalidOperationException("Info is null");
                if (string.IsNullOrWhiteSpace(info.Id))
                    throw new InvalidOperationException("Info.Id is empty");
            }
            catch (Exception e)
            {
                messages.Add($"Damage plugins: {type.FullName} in '{dll}' would not start, skipped: {(e is TargetInvocationException { InnerException: { } inner } ? inner : e).Message}");
                continue;
            }
            string id = factory.Info.Id;
            if (!taken.Add(id))
            {
                messages.Add($"Damage plugins: engine id '{id}' from {type.FullName} in '{dll}' is already taken, skipped.");
                continue;
            }
            factories.Add(factory);
            plugins.Add(new LoadedDamagePlugin(id, dll, type.FullName ?? type.Name));
        }
        if (plugins.Count == before)
            messages.Add($"Damage plugins: '{dll}' references the damage contract but has no usable engine (needs a public class with a public parameterless constructor that implements IDamageEngine or IDamageEngineFactory).");
    }

    /// <summary>Makes an engine of a plugin's <see cref="IDamageEngine"/> class, handing it the context if it wants one.</summary>
    sealed class PluginEngineFactory : IDamageEngineFactory
    {
        readonly Type _type;
        public DamageEngineInfo Info { get; }

        PluginEngineFactory(Type type, DamageEngineInfo info)
        {
            _type = type;
            Info = info;
        }

        /// <summary>Makes one throwaway instance to read its <see cref="IDamageEngine.Info"/>.</summary>
        public static PluginEngineFactory Probe(Type type)
        {
            var engine = (IDamageEngine)Activator.CreateInstance(type)!;
            try
            {
                return new PluginEngineFactory(type, engine.Info ?? throw new InvalidOperationException("Info is null"));
            }
            finally
            {
                (engine as IDisposable)?.Dispose();
            }
        }

        public IDamageEngine Create(DamageEngineContext context)
        {
            var engine = (IDamageEngine)Activator.CreateInstance(_type)!;
            (engine as IDamageEngineConfigurable)?.Configure(context);
            return engine;
        }
    }
}

