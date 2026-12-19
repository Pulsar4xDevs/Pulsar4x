namespace Pulsar4X.Tests.DamagePluginDependency;

public static class FixtureDependency
{
    public static string Greeting() => "from-dependency";

    /// <summary>The load context the dependency was loaded into (not the default one, when loaded through a plugin).</summary>
    public static string LoadContextName()
        => System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(typeof(FixtureDependency).Assembly)?.Name ?? "";
}
