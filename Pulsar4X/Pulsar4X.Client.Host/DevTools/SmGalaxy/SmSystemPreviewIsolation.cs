using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Newtonsoft.Json;
using Pulsar4X.Engine;

namespace Pulsar4X.Client.Host;

/// <summary>
/// Makes an SM preview of an unbuilt star without touching the live game.
///
/// Why a separate load context: the engine keeps process-wide state that any generation in this process would touch.
/// <c>EntityIDGenerator</c>'s counter is static (every entity a generator makes takes the next id, and the live game's
/// later ids, and its save, would shift), cargoable ids come from the static <c>Game.EntityIDCounter</c>, and
/// <c>new Game</c> / <c>Game.Load</c> clear the static <c>EventManager</c> and <c>MessagePublisher</c> singletons the live
/// game is subscribed to. So the generator runs against a second copy of GameEngine (and every other app assembly)
/// loaded into a collectible <see cref="AssemblyLoadContext"/>: its own statics, its own Game loaded from the save text,
/// its own streams derived from the seed. Only strings cross the boundary, and the context is unloaded afterwards.
/// </summary>
public static class SmSystemPreviewIsolation
{
    /// <summary>Generates star <paramref name="starId"/> from a copy of the save, in an isolated, throwaway load context.</summary>
    public static SmSystemPreview Generate(string saveJson, string modsPath, int starId)
    {
        string json = RunIsolated(saveJson, modsPath, starId, out var unloaded);
        _ = unloaded;
        return JsonConvert.DeserializeObject<SmSystemPreview>(json)
               ?? throw new InvalidOperationException("The preview came back empty.");
    }

    /// <summary>
    /// Runs the worker in a fresh context and asks it to unload. Known limit: after <c>Game.Load</c> the context is not
    /// collected (something shared with the default context still references the copy's types), so each preview leaves
    /// that copy of the assemblies loaded. The copy's game is released (its event singletons are cleared).
    /// <paramref name="context"/> lets a test watch for the unload.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static string RunIsolated(string saveJson, string modsPath, int starId, out WeakReference context)
    {
        string directory = Path.GetDirectoryName(typeof(SmSystemPreviewIsolation).Assembly.Location)!;
        var alc = new IsolatedContext(directory);
        context = new WeakReference(alc);
        try
        {
            using (alc.EnterContextualReflection())
            {
                var host = alc.LoadFromAssemblyPath(typeof(SmSystemPreviewIsolation).Assembly.Location);
                if (ReferenceEquals(host, typeof(SmSystemPreviewIsolation).Assembly))
                    throw new InvalidOperationException("The preview context did not get its own copy of the host.");
                var worker = host.GetType(typeof(SmSystemPreviewWorker).FullName!, throwOnError: true)!;
                var method = worker.GetMethod(nameof(SmSystemPreviewWorker.Generate), BindingFlags.Public | BindingFlags.Static)!;
                // A short-lived thread of its own, so nothing the copy leaves in thread-static storage outlives it.
                string? result = null;
                Exception? failure = null;
                var thread = new System.Threading.Thread(() =>
                {
                    try
                    {
                        using (alc.EnterContextualReflection())
                            result = (string)method.Invoke(null, new object[] { saveJson, modsPath, starId })!;
                    }
                    catch (TargetInvocationException e) when (e.InnerException != null) { failure = e.InnerException; }
                    catch (Exception e) { failure = e; }
                }, 64 * 1024 * 1024) { IsBackground = true, Name = "sm-system-preview" };
                thread.Start();
                thread.Join();
                if (failure != null)
                    throw new InvalidOperationException("The preview could not be generated: " + failure.Message, failure);
                return result!;
            }
        }
        finally
        {
            alc.Unload();
        }
    }

    /// <summary>Loads every app assembly found next to the host into this context; the framework stays shared.</summary>
    sealed class IsolatedContext : AssemblyLoadContext
    {
        readonly string _directory;

        public IsolatedContext(string directory) : base("sm-system-preview", isCollectible: true)
        {
            _directory = directory;
        }

        protected override Assembly? Load(AssemblyName name)
        {
            if (name.Name == null) return null;
            string path = Path.Combine(_directory, name.Name + ".dll");
            return File.Exists(path) ? LoadFromAssemblyPath(path) : null;
        }
    }
}

/// <summary>
/// Runs inside the preview's load context only. Loads the save text into a game that exists nowhere else, builds the
/// star there through the galaxy's normal request path (<c>RequestBuild</c> then <c>RunPendingBuilds</c>, as the time
/// pulse does between steps), and returns the result as json. The copy is dropped when this returns.
/// </summary>
public static class SmSystemPreviewWorker
{
    public static string Generate(string saveJson, string modsPath, int starId)
    {
        if (AssemblyLoadContext.GetLoadContext(typeof(SmSystemPreviewWorker).Assembly) == AssemblyLoadContext.Default)
            throw new InvalidOperationException("The preview worker must not run in the default load context: it would touch the live game's statics.");
        GameSetup.ModsPath = modsPath;
        try
        {
            var game = Game.Load(saveJson);
            var galaxy = game.Galaxy ?? throw new InvalidOperationException("The save has no lazy galaxy.");
            galaxy.RequestBuild(starId);
            galaxy.RunPendingBuilds();
            return JsonConvert.SerializeObject(SmSystemPreviewExtractor.Extract(game, starId));
        }
        finally
        {
            // This context's own event singletons hold the copy's subscriptions; empty them so the copy can be
            // collected even if the context itself stays loaded. (Game.ClearGlobalState is internal; this is the
            // isolated copy's method, never the live game's.)
            typeof(Game).GetMethod("ClearGlobalState", BindingFlags.NonPublic | BindingFlags.Static)?.Invoke(null, null);
        }
    }
}
