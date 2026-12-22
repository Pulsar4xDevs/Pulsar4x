using System;
using NUnit.Framework;
using Pulsar4X.Client;

namespace Pulsar4X.Tests;

/// <summary>Performance Display cache-miss counters (<see cref="CacheMissCounter"/>): count where perf_event allows, else say why.</summary>
[TestFixture]
public class CacheMissCounterTests
{
    [Test]
    public void Counter_CountsMemoryWork_OrSaysWhyNot()
    {
        using var counter = new CacheMissCounter();
        if (counter.Unavailable != null)
        {
            TestContext.Out.WriteLine("Unavailable: " + counter.Unavailable);
            Assert.That(counter.Unavailable, Is.Not.Empty);
            Assert.That(counter.References, Is.Zero);
            return;
        }

        // Walk a buffer far larger than any last-level cache so the counters have something to see.
        var buffer = new byte[256 * 1024 * 1024];
        long sum = 0;
        for (int pass = 0; pass < 2; pass++)
            for (int i = 0; i < buffer.Length; i += 64)
                sum += buffer[i]++;
        counter.Sample();
        TestContext.Out.WriteLine($"References {counter.References:N0}, misses {counter.Misses:N0}");

        if (counter.Unavailable != null)
            Assert.Inconclusive("perf_event closed on sample: " + counter.Unavailable);
        Assert.That(counter.References, Is.GreaterThan(0UL), "sum " + sum);
        Assert.That(counter.Misses, Is.LessThanOrEqualTo(counter.References * 2));
    }

    [Test]
    public void MissRatio_IsMissesOverReferences_NullWithNone()
    {
        Assert.That(CacheMissCounter.MissRatio(0, 0), Is.Null);
        Assert.That(CacheMissCounter.MissRatio(200, 50), Is.EqualTo(0.25).Within(1e-12));
        Assert.That(CacheMissCounter.MissRatio(10, 20), Is.EqualTo(1.0));
    }
}
