using System;
using System.IO;
using System.Reflection;
using System.Linq;
using NUnit.Framework;
using Pulsar4X.Client.Host;

namespace Pulsar4X.Tests;

/// <summary>Command-line handling in Pulsar4X.Client.Host, with no window and no game.</summary>
[TestFixture]
public class HostArgumentsTests
{
    [Test]
    public void VersionFlag_IsCaseInsensitive()
    {
        Assert.That(HostArguments.WantsVersion(new[] { "--version" }), Is.True);
        Assert.That(HostArguments.WantsVersion(new[] { "--VERSION" }), Is.True);
        Assert.That(HostArguments.WantsVersion(new[] { "--Version" }), Is.True);
        Assert.That(HostArguments.WantsVersion(new[] { "--help" }), Is.False);
        Assert.That(HostArguments.WantsVersion(Array.Empty<string>()), Is.False);
    }

    [Test]
    public void FormatVersion_StartsWithPulsar4X()
    {
        var text = HostArguments.FormatVersion(Assembly.GetExecutingAssembly());
        Assert.That(text, Does.StartWith("Pulsar4X "));
        Assert.That(text.Length, Is.GreaterThan("Pulsar4X ".Length));
    }

    [Test]
    public void NoDataFlag_AppendsTheShippedDefault_WhenThatFolderExists()
    {
        using var dir = new TempDir();
        var warn = new StringWriter();
        var result = HostArguments.ApplyShippedModsDefault(new[] { "--foo" }, dir.Path, warn);
        Assert.That(result, Is.EqualTo(new[] { "--foo", "--data", dir.Path }));
        Assert.That(warn.ToString(), Is.Empty);
    }

    [Test]
    public void NoDataFlag_LeavesArgsAlone_WhenTheShippedFolderIsMissing()
    {
        var missing = Path.Combine(Path.GetTempPath(), "pulsar4x-no-such-data-" + Guid.NewGuid().ToString("N"));
        var warn = new StringWriter();
        var original = new[] { "--foo" };
        var result = HostArguments.ApplyShippedModsDefault(original, missing, warn);
        Assert.That(result, Is.SameAs(original));
        Assert.That(warn.ToString(), Is.Empty);
    }

    [Test]
    public void DataFlagWithAPath_IsLeftAlone()
    {
        using var dir = new TempDir();
        foreach (var args in new[]
                 {
                     new[] { "--data", "/custom/mods" },
                     new[] { "-d", "/custom/mods" },
                     new[] { "--DATA", "/custom/mods" },
                     new[] { "-D", "/custom/mods" },
                 })
        {
            var warn = new StringWriter();
            var result = HostArguments.ApplyShippedModsDefault(args, dir.Path, warn);
            Assert.That(result, Is.EqualTo(args), string.Join(' ', args));
            Assert.That(warn.ToString(), Is.Empty, string.Join(' ', args));
        }
    }

    [Test]
    public void BareDataFlag_IsTreatedAsUnset_Warns_AndUsesTheShippedDefault()
    {
        using var dir = new TempDir();
        foreach (var args in new[]
                 {
                     new[] { "--data" },
                     new[] { "-d" },
                     new[] { "--DATA" },
                     new[] { "-d", "--version" }, // next token is another flag, not a path
                 })
        {
            var warn = new StringWriter();
            var result = HostArguments.ApplyShippedModsDefault(args, dir.Path, warn);
            Assert.That(result, Is.EqualTo(args.Concat(new[] { "--data", dir.Path }).ToArray()), string.Join(' ', args));
            Assert.That(warn.ToString(), Does.Contain("no path").And.Contain(dir.Path), string.Join(' ', args));
        }
    }

    sealed class TempDir : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "pulsar4x-hostargs-" + Guid.NewGuid().ToString("N"));
        public TempDir() => Directory.CreateDirectory(Path);
        public void Dispose() { try { Directory.Delete(Path, true); } catch { /* best effort */ } }
    }
}
