using Newtonsoft.Json;
using NUnit.Framework;
using Pulsar4X.Client;

namespace Pulsar4X.Tests;

/// <summary>The settings window saves by itself when a setting changes, once per change (Rider's Stop skips the save on exit).</summary>
[TestFixture]
public class SettingsAutoSaveTests
{
    [Test]
    public void ACheckbox_SavesOnRelease_Once()
    {
        var settings = new GameSettings();
        string Snapshot() => JsonConvert.SerializeObject(settings);
        var auto = new SettingsAutoSave(Snapshot());

        Assert.That(auto.ShouldSave(true, Snapshot), Is.False, "pressed");
        settings.ShowTutorial = false;
        Assert.That(auto.ShouldSave(false, Snapshot), Is.True, "released: the box changed");
        Assert.That(auto.ShouldSave(false, Snapshot), Is.False, "already saved");
    }

    [Test]
    public void ADraggedSlider_SavesOnce_WhenLetGo()
    {
        var settings = new GameSettings();
        string Snapshot() => JsonConvert.SerializeObject(settings);
        var auto = new SettingsAutoSave(Snapshot());

        for (int i = 0; i < 10; i++)
        {
            settings.MasterVolume = i / 20f;
            Assert.That(auto.ShouldSave(true, Snapshot), Is.False, "still held");
        }
        Assert.That(auto.ShouldSave(false, Snapshot), Is.True);
    }

    [Test]
    public void AClickThatChangesNothing_DoesNotSave()
    {
        var settings = new GameSettings();
        string Snapshot() => JsonConvert.SerializeObject(settings);
        var auto = new SettingsAutoSave(Snapshot());

        auto.ShouldSave(true, Snapshot);
        Assert.That(auto.ShouldSave(false, Snapshot), Is.False);
    }

    [Test]
    public void ShowTutorial_IsOnByDefault_AndForASettingsFileWithoutIt()
    {
        Assert.That(new GameSettings().ShowTutorial, Is.True);
        Assert.That(JsonConvert.DeserializeObject<GameSettings>("{}")!.ShowTutorial, Is.True);
    }
}
