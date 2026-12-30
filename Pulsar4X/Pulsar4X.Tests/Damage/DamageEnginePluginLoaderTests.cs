using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using NUnit.Framework;
using Pulsar4X.Damage;
using Pulsar4X.Damage.Abstractions;

namespace Pulsar4X.Tests.Damage;

/// <summary>
/// The damage engine plugin loader against a real plugin: the fixture project (Pulsar4X.Tests.DamagePlugin, with its own
/// dependency library and its own copy of the abstractions) is built beside the tests and copied into damage-plugin-fixture/fixture-engine.
/// </summary>
[TestFixture]
public class DamageEnginePluginLoaderTests
{
    static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "damage-plugin-fixture", "fixture-engine");
    string _root = null!;

    [SetUp]
    public void MakeTempRoot()
    {
        _root = Path.Combine(Path.GetTempPath(), "pulsar-damage-plugins-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    [TearDown]
    public void RemoveTempRoot()
    {
        Directory.Delete(_root, true);
    }

    string CopyFixtureTo(params string[] relative)
    {
        string dest = Path.Combine(new[] { _root }.Concat(relative).ToArray());
        Directory.CreateDirectory(dest);
        foreach (string file in Directory.GetFiles(FixtureDir))
            File.Copy(file, Path.Combine(dest, Path.GetFileName(file)));
        return dest;
    }

    static DamageEngineContext ContextWith(string key, string value, List<string>? log = null)
        => new(new Dictionary<string, string> { [key] = value }, 3, log == null ? null : log.Add);

    static ShipScene EmptyScene() => new("d", 1, "hash-1", Array.Empty<MaterialProfile>(),
        new[] { new SceneSlice("plan", 1, 1, 1, Array.Empty<Vec2d>(), Array.Empty<SceneBlock>()) }, 0.1);

    [Test]
    public void FixtureIsBuiltBesideTheTests()
    {
        Assert.That(File.Exists(Path.Combine(FixtureDir, "Pulsar4X.Tests.DamagePlugin.dll")), Is.True, FixtureDir);
        Assert.That(File.Exists(Path.Combine(FixtureDir, "Pulsar4X.Tests.DamagePluginDependency.dll")), Is.True);
        Assert.That(File.Exists(Path.Combine(FixtureDir, "Pulsar4X.Damage.Abstractions.dll")), Is.True, "the plugin ships its own copy of the contract");
    }

    [Test]
    public void Plugin_LoadsInItsOwnContext_ButSharesTheHostsContract()
    {
        CopyFixtureTo("fixture-engine");
        var report = DamageEnginePluginLoader.LoadAll(new[] { _root });

        Assert.That(report.Factories.Select(f => f.Info.Id), Is.EquivalentTo(new[] { "fixture-engine", "fixture-factory" }));
        var registry = new DamageEngineRegistry();
        report.RegisterInto(registry);
        Assert.That(registry.Engines.Select(e => e.Id), Is.EqualTo(new[] { "fixture-engine", "fixture-factory", "simple" }));

        var options = new List<string>();
        var engine = registry.Create("fixture-engine", ContextWith("DustMaxMassKg", "2.5", options));
        Assert.That(engine, Is.InstanceOf<IDamageEngine>());
        Assert.That(engine.Info.Id, Is.EqualTo("fixture-engine"));
        Assert.That(engine.Info.Caps, Is.EqualTo(DamageCaps.Kinetic | DamageCaps.Deferred));

        var type = engine.GetType();
        var alc = AssemblyLoadContext.GetLoadContext(type.Assembly)!;
        Assert.That(alc, Is.Not.SameAs(AssemblyLoadContext.Default));
        Assert.That(alc, Is.InstanceOf<DamagePluginLoadContext>());
        Assert.That(((DamagePluginLoadContext)alc).PluginPath, Is.EqualTo(Path.Combine(_root, "fixture-engine", "Pulsar4X.Tests.DamagePlugin.dll")));
        Assert.That(report.Plugins.Select(p => p.AssemblyPath), Has.All.EqualTo(((DamagePluginLoadContext)alc).PluginPath));
        // The plugin folder carries its own Pulsar4X.Damage.Abstractions.dll; the host's copy must be the one in use.
        Assert.That(alc.Assemblies.Select(a => a.GetName().Name), Has.None.EqualTo("Pulsar4X.Damage.Abstractions"));
        Assert.That(typeof(IDamageEngine).Assembly, Is.SameAs(typeof(DamageEngineContext).Assembly));

        // The engine got the game's options through IDamageEngineConfigurable, and its dependency came from the plugin folder, into the plugin's context.
        var context = (DamageEngineContext)type.GetProperty("Context")!.GetValue(engine)!;
        Assert.That(context.Options["DustMaxMassKg"], Is.EqualTo("2.5"));
        Assert.That(context.ThreadCount, Is.EqualTo(3));
        Assert.That(type.GetProperty("DependencyGreeting")!.GetValue(engine), Is.EqualTo("from-dependency"));
        Assert.That(type.GetProperty("DependencyLoadContext")!.GetValue(engine), Is.EqualTo(alc.Name));

        // And it can be called through the host's interfaces.
        using var scene = engine.PrepareScene(EmptyScene(), null);
        Assert.That(scene.SceneHash, Is.EqualTo("hash-1"));
        Assert.That(engine.CaptureState(scene), Is.Null);
    }

    [Test]
    public void EachCreate_IsANewEngine_AndAFactoryTypeGetsTheContextDirectly()
    {
        CopyFixtureTo("fixture-engine");
        var registry = new DamageEngineRegistry();
        DamageEnginePluginLoader.LoadAll(new[] { _root }).RegisterInto(registry);

        var a = registry.Create("fixture-engine", DamageEngineContext.Default);
        var b = registry.Create("fixture-engine", DamageEngineContext.Default);
        Assert.That(a, Is.Not.SameAs(b));

        var viaFactory = registry.Create("fixture-factory", ContextWith("k", "v"));
        Assert.That(viaFactory.Info.Id, Is.EqualTo("fixture-engine"), "the fixture factory makes a fixture engine");
        var context = (DamageEngineContext)viaFactory.GetType().GetProperty("Context")!.GetValue(viaFactory)!;
        Assert.That(context.Options["k"], Is.EqualTo("v"));
    }

    [Test]
    public void SkipsWhatIsNotAnEngine_AndSaysWhy()
    {
        CopyFixtureTo("fixture-engine");
        var report = DamageEnginePluginLoader.LoadAll(new[] { _root });

        // The plain dependency DLL is not a plugin (not loaded as one, not noted); the abstractions' own copy neither.
        Assert.That(report.Messages, Has.None.Contains("Pulsar4X.Tests.DamagePluginDependency.dll"));
        Assert.That(report.Messages, Has.None.Contains("Pulsar4X.Damage.Abstractions.dll"));
        // A taken id ("simple"), a constructor that throws: skipped and noted. Abstract classes and ones needing arguments are not engines at all.
        Assert.That(report.Messages, Has.Some.Contains("'simple'").And.Contains("already taken"));
        Assert.That(report.Messages, Has.Some.Contains("FixtureBrokenEngine").And.Contains("refuses to start"));
        Assert.That(report.Messages, Has.None.Contains("FixtureNeedsArguments"));
        Assert.That(report.Messages, Has.None.Contains("FixtureEngineBase"));
        Assert.That(report.Plugins.Select(p => p.EngineId), Is.EquivalentTo(new[] { "fixture-engine", "fixture-factory" }));
    }

    [Test]
    public void MissingFolder_IsNotedAndSkipped_ButTheDefaultFolderMayBeMissingSilently()
    {
        string missing = Path.Combine(_root, "nope");
        var report = DamageEnginePluginLoader.LoadAll(new[] { missing });
        Assert.That(report.Factories, Is.Empty);
        Assert.That(report.Messages, Has.Some.Contains("nope").And.Contains("does not exist"));

        // damage-engines beside the application is optional: absent is the normal case.
        Assume.That(Directory.Exists(DamageEnginePluginLoader.DefaultPluginsPath), Is.False);
        Assert.That(DamageEnginePluginLoader.LoadAll(new[] { DamageEnginePluginLoader.DefaultPluginsPath }).Messages, Is.Empty);
    }

    [Test]
    public void CorruptDll_NextToAPlugin_IsSkippedAndNoted_TheRestStillLoads()
    {
        string dir = CopyFixtureTo("fixture-engine");
        File.WriteAllBytes(Path.Combine(dir, "corrupt.dll"), new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 });
        // A truncated real plugin is corrupt too.
        byte[] real = File.ReadAllBytes(Path.Combine(dir, "Pulsar4X.Tests.DamagePlugin.dll"));
        File.WriteAllBytes(Path.Combine(dir, "truncated.dll"), real.Take(real.Length / 4).ToArray());

        var report = DamageEnginePluginLoader.LoadAll(new[] { _root });
        Assert.That(report.Factories.Select(f => f.Info.Id), Is.EquivalentTo(new[] { "fixture-engine", "fixture-factory" }));
        Assert.That(report.Messages, Has.Some.Contains("corrupt.dll").And.Contains("not a readable"));
        Assert.That(report.Messages, Has.Some.Contains("truncated.dll"));
    }

    [Test]
    public void CorruptDll_OnItsOwn_GivesNoEnginesAndDoesNotThrow()
    {
        string dir = Path.Combine(_root, "broken");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "Pulsar4X.Damage.Nothing.dll"), "this is not an assembly");
        DamagePluginLoadReport? report = null;
        Assert.DoesNotThrow(() => report = DamageEnginePluginLoader.LoadAll(new[] { _root }));
        Assert.That(report!.Factories, Is.Empty);
        Assert.That(report.Messages, Has.Count.EqualTo(1));
    }

    [Test]
    public void DuplicateEngineIds_FirstSearchEntryWins()
    {
        string first = CopyFixtureTo("first", "fixture-engine");
        string second = CopyFixtureTo("second", "fixture-engine");
        var report = DamageEnginePluginLoader.LoadAll(new[] { Path.Combine(_root, "first"), Path.Combine(_root, "second") });

        Assert.That(report.Factories, Has.Count.EqualTo(2));
        Assert.That(report.Plugins.Select(p => p.AssemblyPath), Has.All.StartWith(first));
        Assert.That(report.Messages, Has.Some.Contains("'fixture-engine'").And.Contains("already taken").And.Contains(second));
    }

    [Test]
    public void ReservedIds_AreNotTakenByPlugins()
    {
        CopyFixtureTo("fixture-engine");
        var report = DamageEnginePluginLoader.LoadAll(new[] { _root }, new[] { "fixture-engine" });
        Assert.That(report.Factories.Select(f => f.Info.Id), Is.EqualTo(new[] { "fixture-factory" }));
    }

    [Test]
    public void SearchEntry_MayBeAPluginFolder_AParentFolder_OrTheDllItself()
    {
        string dir = CopyFixtureTo("parent", "fixture-engine");
        foreach (string entry in new[] { dir, Path.Combine(_root, "parent"), Path.Combine(dir, "Pulsar4X.Tests.DamagePlugin.dll") })
        {
            var report = DamageEnginePluginLoader.LoadAll(new[] { entry });
            Assert.That(report.Factories.Select(f => f.Info.Id), Is.EquivalentTo(new[] { "fixture-engine", "fixture-factory" }), entry);
        }
    }

    [Test]
    public void SearchPaths_AreTheEnvironmentEntriesThenTheDefaultFolder()
    {
        string a = Path.Combine(_root, "a"), b = Path.Combine(_root, "b"), dflt = Path.Combine(_root, "damage-engines");
        string value = string.Join(Path.PathSeparator, a, " ", b, a);
        Assert.That(DamageEnginePluginLoader.SearchPaths(value, dflt), Is.EqualTo(new[] { a, b, dflt }));
        Assert.That(DamageEnginePluginLoader.SearchPaths("", dflt), Is.EqualTo(new[] { dflt }));
        Assert.That(DamageEnginePluginLoader.SearchPaths(null, null).Last(), Is.EqualTo(Path.Combine(AppContext.BaseDirectory, "damage-engines").TrimEnd(Path.DirectorySeparatorChar)));
    }

    [Test]
    public void EnvironmentVariable_FeedsTheSearch()
    {
        CopyFixtureTo("dev-build");
        string? old = Environment.GetEnvironmentVariable(DamageEnginePluginLoader.EnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(DamageEnginePluginLoader.EnvironmentVariable, Path.Combine(_root, "dev-build"));
            var paths = DamageEnginePluginLoader.SearchPaths();
            Assert.That(paths[0], Is.EqualTo(Path.Combine(_root, "dev-build")));
            Assert.That(DamageEnginePluginLoader.LoadAll(paths).Factories.Select(f => f.Info.Id), Does.Contain("fixture-engine"));
        }
        finally
        {
            Environment.SetEnvironmentVariable(DamageEnginePluginLoader.EnvironmentVariable, old);
        }
    }

    [Test]
    public void RegisterInto_NeverReplacesAnEngineTheRegistryHas()
    {
        CopyFixtureTo("fixture-engine");
        var report = DamageEnginePluginLoader.LoadAll(new[] { _root });
        var registry = new DamageEngineRegistry();
        var own = report.Factories.First(f => f.Info.Id == "fixture-factory");
        registry.Register(own);
        report.RegisterInto(registry);
        Assert.That(registry.TryGet("fixture-factory", out var kept), Is.True);
        Assert.That(kept, Is.SameAs(own));
        Assert.That(registry.Engines, Has.Count.EqualTo(3));
    }

    [Test]
    public void SharedReport_NeverThrows_AndKeepsSimple()
    {
        var registry = new DamageEngineRegistry();
        Assert.DoesNotThrow(() => DamageEnginePluginLoader.Shared.RegisterInto(registry));
        Assert.That(registry.Engines.Select(e => e.Id), Does.Contain("simple"));
    }

    [Test]
    public void NativeFileNames_FollowThePlatform()
    {
        Assert.That(DamagePluginLoadContext.NativeFileNames("sandsim_c", false, false), Is.EqualTo(new[] { "sandsim_c", "libsandsim_c.so", "sandsim_c.so" }));
        Assert.That(DamagePluginLoadContext.NativeFileNames("sandsim_c", true, false), Is.EqualTo(new[] { "sandsim_c", "sandsim_c.dll" }));
        Assert.That(DamagePluginLoadContext.NativeFileNames("sandsim_c", false, true), Is.EqualTo(new[] { "sandsim_c", "libsandsim_c.dylib", "sandsim_c.dylib" }));
        Assert.That(DamagePluginLoadContext.NativeFileNames("libsandsim_c.so", false, false), Is.EqualTo(new[] { "libsandsim_c.so" }));
        Assert.That(DamagePluginLoadContext.NativeFileNames("sandsim_c.so", false, false), Is.EqualTo(new[] { "sandsim_c.so", "libsandsim_c.so" }));
        Assert.That(DamagePluginLoadContext.NativeFileNames("sandsim_c.dll", true, false), Is.EqualTo(new[] { "sandsim_c.dll" }));
        Assert.That(DamagePluginLoadContext.NativeFileNames("libz.so.1", false, false), Is.EqualTo(new[] { "libz.so.1" }));
        Assert.That(DamagePluginLoadContext.NativeFileNames("../evil", false, false), Is.Empty);
    }

    [Test]
    public void NativeLibrary_IsFoundBesideThePlugin_OrUnderRuntimes_ByItsPlatformFileName()
    {
        string dir = CopyFixtureTo("fixture-engine");
        var alc = new DamagePluginLoadContext(Path.Combine(dir, "Pulsar4X.Tests.DamagePlugin.dll"));
        Assert.That(alc.ResolveNativeLibraryPath("sandsim_c"), Is.Null);
        Assert.That(alc.ResolveNativeLibraryPath("   "), Is.Null);

        string fileName = DamagePluginLoadContext.NativeFileNames("sandsim_c", OperatingSystem.IsWindows(), OperatingSystem.IsMacOS()).Last();
        string besideIt = Path.Combine(dir, fileName);
        File.WriteAllText(besideIt, "x");
        Assert.That(alc.ResolveNativeLibraryPath("sandsim_c"), Is.EqualTo(besideIt));
        File.Delete(besideIt);

        string os = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux";
        string arch = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant();
        string native = Path.Combine(dir, "runtimes", os + "-" + arch, "native");
        Directory.CreateDirectory(native);
        File.WriteAllText(Path.Combine(native, fileName), "x");
        Assert.That(alc.ResolveNativeLibraryPath("sandsim_c"), Is.EqualTo(Path.Combine(native, fileName)));
    }

    [Test]
    public void FindNativeLibrary_ChecksFoldersInOrder()
    {
        string one = Path.Combine(_root, "one"), two = Path.Combine(_root, "two");
        Directory.CreateDirectory(one);
        Directory.CreateDirectory(two);
        File.WriteAllText(Path.Combine(two, "libfoo.so"), "x");
        Assert.That(DamagePluginLoadContext.FindNativeLibrary(new[] { one, two, Path.Combine(_root, "none") }, "foo", false, false), Is.EqualTo(Path.Combine(two, "libfoo.so")));
        File.WriteAllText(Path.Combine(one, "foo.so"), "x");
        Assert.That(DamagePluginLoadContext.FindNativeLibrary(new[] { one, two }, "foo", false, false), Is.EqualTo(Path.Combine(one, "foo.so")));
        Assert.That(DamagePluginLoadContext.FindNativeLibrary(new[] { one, two }, "bar", false, false), Is.Null);
    }
}

