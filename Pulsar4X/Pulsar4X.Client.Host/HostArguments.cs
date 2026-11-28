using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace Pulsar4X.Client.Host;

/// <summary>
/// Early command-line handling in Pulsar4X.Client.Host, before the window starts.
/// Covered by Pulsar4X.Tests.HostArgumentsTests.
/// </summary>
internal static class HostArguments
{
    public static bool WantsVersion(IEnumerable<string> args)
        => args.Any(a => string.Equals(a, "--version", StringComparison.OrdinalIgnoreCase));

    public static string FormatVersion(Assembly assembly)
    {
        var info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                   ?? assembly.GetName().Version?.ToString();
        return "Pulsar4X " + info;
    }

    /// <summary>
    /// A published build carries its mods in <paramref name="shippedMods"/> (usually
    /// &lt;app&gt;/Data). An explicit <c>--data</c>/<c>-d</c> with a path still wins.
    /// A bare <c>-d</c>/<c>--data</c> with no path is treated as unset: a warning is
    /// written and the shipped default is used when that folder exists.
    /// </summary>
    public static string[] ApplyShippedModsDefault(string[] args, string shippedMods, TextWriter warn)
    {
        if (!Directory.Exists(shippedMods))
            return args;
        if (HasDataPath(args))
            return args;
        if (HasBareDataFlag(args))
            warn.WriteLine("warning: -d/--data was given with no path; using the shipped mods in " + shippedMods);
        return args.Concat(new[] { "--data", shippedMods }).ToArray();
    }

    internal static bool IsDataFlag(string arg)
        => string.Equals(arg, "--data", StringComparison.OrdinalIgnoreCase)
           || string.Equals(arg, "-d", StringComparison.OrdinalIgnoreCase);

    internal static bool HasDataPath(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (IsDataFlag(args[i]) && i + 1 < args.Length && !LooksLikeFlag(args[i + 1]))
                return true;
        }
        return false;
    }

    internal static bool HasBareDataFlag(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (IsDataFlag(args[i]) && (i + 1 >= args.Length || LooksLikeFlag(args[i + 1])))
                return true;
        }
        return false;
    }

    static bool LooksLikeFlag(string arg) => arg.StartsWith('-');
}
