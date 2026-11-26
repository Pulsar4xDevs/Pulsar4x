using NUnit.Framework;
using Pulsar4X.Client;

namespace Pulsar4X.Tests;

[TestFixture]
public class DesignerModifierStepTests
{
    [Test]
    public void NoModifiers_LeaveTheBaseStepAlone()
    {
        Assert.That(DesignerModifierStep.Multiplier(false, false), Is.EqualTo(1));
        Assert.That(DesignerModifierStep.Amount(1, false, false), Is.EqualTo(1));
        Assert.That(DesignerModifierStep.Amount(0.25, false, false), Is.EqualTo(0.25));
    }

    [Test]
    public void Shift_MultipliesByTen()
    {
        Assert.That(DesignerModifierStep.Multiplier(true, false), Is.EqualTo(10));
        Assert.That(DesignerModifierStep.Amount(1, true, false), Is.EqualTo(10));
        Assert.That(DesignerModifierStep.Amount(0.25, true, false), Is.EqualTo(2.5));
    }

    [Test]
    public void Ctrl_MultipliesByOneHundred()
    {
        Assert.That(DesignerModifierStep.Multiplier(false, true), Is.EqualTo(100));
        Assert.That(DesignerModifierStep.Amount(1, false, true), Is.EqualTo(100));
        Assert.That(DesignerModifierStep.Amount(0.25, false, true), Is.EqualTo(25));
    }

    [Test]
    public void CtrlTakesPrecedenceWhenBothAreHeld()
    {
        Assert.That(DesignerModifierStep.Multiplier(true, true), Is.EqualTo(100));
        Assert.That(DesignerModifierStep.Amount(1, true, true), Is.EqualTo(100));
    }
}
