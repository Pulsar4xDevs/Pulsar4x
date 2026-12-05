using System;
using NUnit.Framework;
using Pulsar4X.Galaxy;

namespace Pulsar4X.Tests;

[TestFixture]
public class NewGameGalaxyOptionsTests
{
    [Test]
    public void ClientOptions_MirrorTheEngineDefaultsAndShapes()
    {
        var client = new Pulsar4X.Client.NewGameGalaxyOptions();
        var engine = Pulsar4X.Client.Host.GameLifecycle.ToGalaxySettings(client)!;
        var defaults = new GalaxyGraphSettings();
        Assert.That(Pulsar4X.Client.NewGameGalaxyOptions.Shapes, Is.EqualTo(Enum.GetNames(typeof(GalaxyShape))));
        Assert.That(Pulsar4X.Client.NewGameGalaxyOptions.MaxGalaxySize, Is.EqualTo(GalaxyGraphSettings.MaxStarCount));
        defaults.StarCount = engine.StarCount;
        Assert.That(engine.ToString(), Is.EqualTo(defaults.ToString()));
    }
}
