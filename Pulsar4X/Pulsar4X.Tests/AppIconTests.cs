using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;

namespace Pulsar4X.Tests;

/// <summary>
/// The published Windows exe embeds Resources/pulsaricon.ico (ApplicationIcon).
/// Linux uses the PNG at runtime via SDL_SetWindowIcon.
/// </summary>
[TestFixture]
public class AppIconTests
{
    static string Resource(string name)
        => Path.Combine(AppContext.BaseDirectory, "Resources", name);

    [Test]
    public void PulsarIconPng_IsShippedWithTheClient()
    {
        Assert.That(File.Exists(Resource("pulsaricon.png")), Is.True, "Resources/pulsaricon.png should copy to the output");
        Assert.That(File.Exists(Resource("Pulsar4xSquare.png")), Is.True);
    }

    [Test]
    public void PulsarIconIco_HasTheStandardWindowsSizes()
    {
        var path = Resource("pulsaricon.ico");
        Assert.That(File.Exists(path), Is.True, "Resources/pulsaricon.ico should copy to the output");

        var data = File.ReadAllBytes(path);
        Assert.That(data.Length, Is.GreaterThan(16));
        ushort reserved = BitConverter.ToUInt16(data, 0);
        ushort type = BitConverter.ToUInt16(data, 2);
        ushort count = BitConverter.ToUInt16(data, 4);
        Assert.That(reserved, Is.EqualTo(0));
        Assert.That(type, Is.EqualTo(1)); // ICO
        Assert.That(count, Is.GreaterThanOrEqualTo(5));

        var sizes = new List<int>();
        for (int i = 0; i < count; i++)
        {
            int o = 6 + 16 * i;
            int w = data[o];
            sizes.Add(w == 0 ? 256 : w);
        }
        Assert.That(sizes, Is.SupersetOf(new[] { 16, 32, 48, 256 }));
    }
}
