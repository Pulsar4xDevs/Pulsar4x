using System.Reflection;
using NUnit.Framework;
using Pulsar4X.Client;
using Pulsar4X.Client.Feedback;
using Pulsar4X.Client.Host;

namespace Pulsar4X.Tests;

/// <summary>Build-version strings used by the overlay, --version, and feedback. No window.</summary>
[TestFixture]
public class AssemblyInfoTests
{
    static bool LooksLikeGitError(string text)
        => text.Contains("Could not find") || text.Contains(".git directory");

    [Test]
    public void GetDisplayVersion_IsTheInformationalVersion_NotAGitError()
    {
        var assembly = typeof(AssemblyInfo).Assembly;
        var expected = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                       ?? assembly.GetName().Version?.ToString();
        var text = AssemblyInfo.GetDisplayVersion(assembly);
        Assert.That(text, Is.EqualTo(expected).And.Not.Empty);
        Assert.That(LooksLikeGitError(text), Is.False);
    }

    [Test]
    public void GetDisplayVersion_OfTheRunningClient_IsNotAGitError()
    {
        var text = AssemblyInfo.GetDisplayVersion();
        Assert.That(text, Is.Not.Empty);
        Assert.That(LooksLikeGitError(text), Is.False);
    }

    [Test]
    public void GetGitHash_IsNotAGitError()
    {
        var text = AssemblyInfo.GetGitHash();
        Assert.That(text, Is.Not.Empty);
        Assert.That(LooksLikeGitError(text), Is.False);
    }

    [Test]
    public void FormatVersion_UsesTheSameInformationalVersion()
    {
        var assembly = typeof(AssemblyInfo).Assembly;
        Assert.That(HostArguments.FormatVersion(assembly), Is.EqualTo("Pulsar4X " + AssemblyInfo.GetDisplayVersion(assembly)));
    }

    [Test]
    public void ClientVersion_MatchesDisplayVersion()
    {
        Assert.That(FeedbackPackager.ClientVersion, Is.EqualTo(AssemblyInfo.GetDisplayVersion()));
        Assert.That(LooksLikeGitError(FeedbackPackager.ClientVersion), Is.False);
    }
}
