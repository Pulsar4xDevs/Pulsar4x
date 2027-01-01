using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Pulsar4X.Sensors;

namespace Pulsar4X.Energy;

/// <summary>One light-absorbing layer of a solar panel.</summary>
/// <param name="Material">The <see cref="Pulsar4X.Blueprints.SolarCellBlueprint"/> it is made of.</param>
/// <param name="Cutoff_nm">It absorbs the light bluer than this. Of the energy of light at λ it keeps λ / cutoff.</param>
/// <param name="Quality">The share, 0-1, of an ideal layer's current it gives: its material's quality × the tech factor.</param>
public readonly record struct SolarLayer(string Material, double Cutoff_nm, double Quality);

/// <summary>
/// The cells of a solar panel: up to four layers, the bluest on top, and how they are wired. The one calculation of solar power,
/// for ships, colonies, prefabs, creatures and the designer (docs/design/solar-panels.md).
/// <para>Each photon bluer than a layer's cutoff that reaches the layer gives one electron, at the energy of the cutoff. So a
/// layer's current goes with ∫ light(λ) × λ dλ over its slice of the light, and its power is the current / cutoff. In series one
/// current runs through all the layers, the smallest of theirs; wired separately each gives its own.</para>
/// </summary>
public class SolarCellStack
{
    /// <summary>The share of the light that gets through the converter film on the front.</summary>
    public const double ConverterTransmission = 0.97;

    /// <summary>
    /// The converter splits a photon with at least twice the energy of the top layer's cutoff into two photons at that cutoff, of
    /// which this share, 0-1, comes out. So it never gives more energy than it takes.
    /// </summary>
    public const double ConverterYield = 0.85;

    /// <summary>The layers, the shortest cutoff (the top of the stack) first.</summary>
    [JsonProperty]
    public IReadOnlyList<SolarLayer> Layers { get; private set; }

    /// <summary>Each layer has its own wires (four-terminal), rather than all of them in series.</summary>
    [JsonProperty]
    public bool SeparateWiring { get; private set; }

    /// <summary>A film on the front turns each blue or UV photon into up to two that the top layer can use.</summary>
    [JsonProperty]
    public bool Converter { get; private set; }

    public SolarCellStack(IEnumerable<SolarLayer> layers, bool separateWiring = false, bool converter = false)
    {
        Layers = layers.OrderBy(l => l.Cutoff_nm).ToArray();
        SeparateWiring = separateWiring && Layers.Count > 1;
        Converter = converter;
    }

    /// <summary>The converter works on light bluer than this, nm: half the top layer's cutoff, as it makes two photons of one.</summary>
    [JsonIgnore]
    public double ConverterLimit_nm => Converter && Layers.Count > 0 ? Layers[0].Cutoff_nm / 2 : 0;

    /// <summary>What the stack makes of <paramref name="light"/>, all of it taken together, per m²: W for light in W.</summary>
    public double Power(IReadOnlyList<EMData> light)
    {
        double smallest = double.PositiveInfinity, bandgaps = 0, separate = 0;
        for (int i = 0; i < Layers.Count; i++)
        {
            double current = Current(i, light);
            smallest = Math.Min(smallest, current);
            bandgaps += 1 / Layers[i].Cutoff_nm;
            separate += current / Layers[i].Cutoff_nm;
        }
        if (Layers.Count == 0)
            return 0;
        return SeparateWiring ? separate : smallest * bandgaps;
    }

    /// <summary>The share, 0-1, of a blackbody's light at <paramref name="kelvin"/> that the stack turns into power.</summary>
    public double Efficiency(double kelvin) => Power(Blackbody(kelvin));

    /// <summary>1 W/m² of a blackbody's light.</summary>
    internal static EMData[] Blackbody(double kelvin) => new[] { new EMData { WaveForm = SensorTools.BlackbodyWaveform(kelvin), Magnitude = 1 } };

    /// <summary>The current of layer <paramref name="index"/> on its own: W/m² × nm, so that divided by a cutoff in nm it is power.</summary>
    public double Current(int index, IReadOnlyList<EMData> light)
    {
        double from = index > 0 ? Layers[index - 1].Cutoff_nm : 0;
        double to = Layers[index].Cutoff_nm;
        double converted = index == 0 ? ConverterLimit_nm : 0;
        double current = 0;
        for (int i = 0; i < light.Count; i++)
        {
            var wave = light[i].WaveForm;
            double photons = PhotonsBelow(wave, to) - PhotonsBelow(wave, from);
            if (converted > 0)
                photons += (2 * ConverterYield - 1) * PhotonsBelow(wave, converted);
            current += light[i].Magnitude * photons;
        }
        return current * Layers[index].Quality * (Converter ? ConverterTransmission : 1);
    }

    /// <summary>
    /// The share, 0-1, of the light at a wavelength that layer <paramref name="index"/> would turn into power on its own: a ramp up
    /// to its quality at its cutoff, over the slice of the light that reaches it. With a converter the top layer has a second one.
    /// </summary>
    public double EfficiencyAt(int index, double wavelength_nm)
    {
        var layer = Layers[index];
        if (wavelength_nm > layer.Cutoff_nm || (index > 0 && wavelength_nm <= Layers[index - 1].Cutoff_nm))
            return 0;
        double efficiency = layer.Quality * wavelength_nm / layer.Cutoff_nm * (Converter ? ConverterTransmission : 1);
        return index == 0 && wavelength_nm <= ConverterLimit_nm ? efficiency * 2 * ConverterYield : efficiency;
    }

    /// <summary>
    /// The light of 1 W of <paramref name="light"/> up to a wavelength, as a count of photons: ∫ spectrum(λ) × λ dλ from 0, nm.
    /// Exact for both shapes of light: a blackbody's, and the triangle of any other emission (<see cref="SensorTools.SpectrumAt"/>).
    /// </summary>
    public static double PhotonsBelow(EMWaveForm light, double wavelength_nm)
    {
        if (wavelength_nm <= 0)
            return 0;
        if (light.Blackbody_K > 0)
            return BlackbodyPhotonsBelow(light.Blackbody_K, wavelength_nm);

        double a = light.WavelengthMin_nm, b = light.WavelengthMax_nm;
        if (b <= a)
            return wavelength_nm >= a ? a : 0; // all of it at one wavelength
        double c = Math.Clamp(light.WavelengthAverage_nm, a, b);
        double x = Math.Clamp(wavelength_nm, a, b);
        double peak = 2 / (b - a);
        // ∫ (λ - a) λ dλ from a to x is (x - a)² (2x + a) / 6, and the falling side is its mirror image.
        double rising = Math.Min(x, c);
        double photons = c > a ? peak / (c - a) * (rising - a) * (rising - a) * (2 * rising + a) / 6 : 0;
        if (x > c)
            photons += peak / (b - c) * ((b - c) * (b - c) * (2 * c + b) - (b - x) * (b - x) * (2 * x + b)) / 6;
        return photons;
    }

    /// <summary>Planck's second radiation constant, hc / k, in nm K.</summary>
    const double C2 = 1.438776877e7;

    /// <summary><see cref="PhotonsBelow"/> of Planck's law. With x = C2 / λT it is C2 / T × 15 / π⁴ × ∫ x² / (eˣ - 1) dx from x up.</summary>
    static double BlackbodyPhotonsBelow(double kelvin, double wavelength_nm)
    {
        double x = C2 / (wavelength_nm * kelvin);
        double integral = 0;
        if (x < 1)
        {
            // The whole integral, 2 ζ(3), less the start of it from the power series.
            double x2 = x * x;
            integral = 2.404113806319189 - x2 * (0.5 - x / 6 + x2 * (1 / 48.0 - x2 * (1 / 4320.0 - x2 / 241920)));
        }
        else
        {
            double e = Math.Exp(-x), power = e;
            for (int n = 1; power > 1e-15 && n < 40; n++, power *= e)
                integral += power * (x * x / n + 2 * x / (n * n) + 2.0 / (n * n * n));
        }
        return C2 / kelvin * (15 / (Math.PI * Math.PI * Math.PI * Math.PI)) * integral;
    }

    /// <summary>The spectrum of 1 W of <paramref name="light"/> at a wavelength, per nm, in the shape the panels work with.</summary>
    public static double SpectrumAt(EMWaveForm light, double wavelength_nm)
    {
        if (light.Blackbody_K <= 0)
            return SensorTools.SpectrumAt(light, wavelength_nm);
        if (wavelength_nm <= 0)
            return 0;
        double x = C2 / (wavelength_nm * light.Blackbody_K);
        return 15 / (Math.PI * Math.PI * Math.PI * Math.PI) * x * x * x * x / (Math.Exp(x) - 1) / wavelength_nm;
    }
}
