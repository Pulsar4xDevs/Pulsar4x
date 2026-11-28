using Pulsar4X.Orbital;
using System;

namespace Pulsar4X.Tests
{
    using NUnit.Framework;
    using Pulsar4X.Engine;

    [TestFixture, Description("Tests for the unit conversion helpers in GameMath.cs")]
    class UnitHelperTests
    {

        /*
        [TestCase]//(new Vector4 { X = 100, Y = 0, Z = 0 }, new Vector4 { X = 0, Y = 1, Z = 0 }, ExpectedResult = 0.01)]
        public void AngleTest()//Vector4 position, Vector4 velocity, double value)
        {
            Vector4 position = new Vector4 { X = 100, Y = 0, Z = 0 };
            Vector4 velocity = new Vector4 { X = 0, Y = 1, Z = 0 };
            double speed = velocity.Length();
            Vector4 angularVelocity = Angle.AngularVelocityVector(position, velocity);
            Assert.That(angularVelocity.Length() / position.Length(), Is.EqualTo(speed).Within(0.0000000001));
        }*/



        [TestCase(33000, 33273.15, true)]
        [TestCase(0, 273.15, true)]
        [TestCase(-83, 190.15, true)]
        [TestCase(33273.15, 33000, false)]
        [TestCase(273.15, 0, false)]
        [TestCase(190.15, -83, false)]
        public void TemperatureConversionTest(double from, double to, bool toKelvin)
        {
            if (toKelvin)
            {
                Assert.That(Temperature.ToKelvin(from), Is.EqualTo(to).Within(0.000000001));
            }
            else
            {
                Assert.That(Temperature.ToCelsius(from), Is.EqualTo(to).Within(0.000000001));
            }
        }

        [TestCase(33000f, 33273.15f, true)]
        [TestCase(0f, 273.15f, true)]
        [TestCase(-83f, 190.15f, true)]
        [TestCase(33273.15f, 33000f, false)]
        [TestCase(273.15f, 0f, false)]
        [TestCase(190.15f, -83f, false)]
        public void TemperatureConversionTest(float from, float to, bool toKelvin)
        {
            if (toKelvin)
            {
                Assert.That(Temperature.ToKelvin(from), Is.EqualTo(to).Within(0.0001));
            }
            else
            {
                Assert.That(Temperature.ToCelsius(from), Is.EqualTo(to).Within(0.0001));
            }
        }




    }
}
