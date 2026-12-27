using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

internal enum GroundWeaponKind : byte { Gun, Laser, Railgun }

/// <summary>What feeds a weapon: a magazine, a box with a belt, a power pack, or capacitors.</summary>
internal enum GroundWeaponFeed : byte { None, Magazine, BeltBox, PowerPack, Capacitors }

internal enum GroundWeaponOptic : byte { None, IronSights, RedDot, Scope, Ballistic }

internal enum GroundWeaponSupport : byte { None, Bipod, Tripod }

/// <summary>
/// What a weapon on the sliders of the kit designer looks like, in metres, without anything drawn: <see cref="GroundModel3D.MakeWeapon"/> makes
/// the figure. Two that are equal look the same.
/// </summary>
internal sealed record GroundWeaponShape
{
    public GroundWeaponKind Kind { get; private init; }
    /// <summary>A soldier carries it, so it has a stock and a grip; otherwise it is on a gun carriage.</summary>
    public bool Carried { get; private init; }
    /// <summary>It lobs its shells, so its barrel points up.</summary>
    public bool Indirect { get; private init; }
    /// <summary>What is in front of the body: the barrel, the rails or the tube with the lens. True to the design but for the extremes.</summary>
    public float BarrelM { get; private init; }
    /// <summary>Across the barrel or tube; of a railgun one rail.</summary>
    public float BarrelThickM { get; private init; }
    /// <summary>Between the rails of a railgun.</summary>
    public float GapM { get; private init; }
    /// <summary>Across the lens; 0 for what has none.</summary>
    public float LensM { get; private init; }
    /// <summary>The receiver, breech or housing: length, width and height.</summary>
    public Vector3 BodyM { get; private init; }
    public GroundWeaponFeed Feed { get; private init; }
    /// <summary>The magazine, box or pack: length, width and height. Of capacitors one.</summary>
    public Vector3 FeedM { get; private init; }
    public int Capacitors { get; private init; }
    /// <summary>It is loaded with a bolt, that has a handle.</summary>
    public bool Bolt { get; private init; }
    public GroundWeaponOptic Optic { get; private init; }
    public GroundWeaponSupport Support { get; private init; }
    /// <summary>The size of the carriage against that of a 75 mm gun; 0 for none.</summary>
    public float Carriage { get; private init; }
    public string Caption { get; private init; } = "";

    /// <summary>
    /// The shape of a design, or null for an engine and for a template of a mod that is none of the known weapons. It goes by the properties
    /// of the template, not by its id.
    /// </summary>
    /// <param name="values">By property; one that is not here has its default.</param>
    /// <param name="carried"><see cref="GroundKitStats.ForSoldiers"/>.</param>
    public static GroundWeaponShape? Of(GroundKitTemplateView template, IReadOnlyDictionary<string, double> values, bool carried)
    {
        if (template.Kind != "Weapon")
            return null;
        var defaults = template.Properties.ToDictionary(p => p.Id, p => p.Default);
        float Value(string id) => (float)(values.TryGetValue(id, out double value) ? value : defaults.GetValueOrDefault(id));
        if (defaults.ContainsKey("CalibreMm") && defaults.ContainsKey("BarrelCalibres"))
            return Gun(Value("CalibreMm") / 1000, Value("BarrelCalibres"), (int)Value("Loading"), (int)Value("Optics"), (int)Value("Support"), Value("Indirect") != 0, carried);
        if (defaults.ContainsKey("ApertureMm"))
            return Laser(Value("ApertureMm") / 1000, Value("PulseKJ"), Value("Reserve"), carried);
        if (defaults.ContainsKey("BoreMm") && defaults.ContainsKey("RailM"))
            return Railgun(Value("BoreMm") / 1000, Value("RailM"), (int)Value("Reserve"), carried);
        return null;
    }

    static string Say(bool carried, string size) => (carried ? "Carried by a soldier. " : "On a gun carriage. ") + size;

    /// <summary>A length that stays in proportion to the rest of the weapon.</summary>
    static float Long(float metres, bool carried, float carriage) => carried ? Math.Clamp(metres, 0.12f, 2) : Math.Clamp(metres, 0.5f * carriage, 9);

    static GroundWeaponShape Gun(float bore, float calibres, int loading, int optics, int support, bool indirect, bool carried)
    {
        float carriage = Math.Clamp(0.55f + 6 * bore, 0.55f, 1.5f);
        var feed = loading switch { 1 => GroundWeaponFeed.Magazine, 2 => GroundWeaponFeed.BeltBox, _ => GroundWeaponFeed.None };
        return new GroundWeaponShape
        {
            Kind = GroundWeaponKind.Gun, Carried = carried, Indirect = indirect, Carriage = carried ? 0 : carriage,
            BarrelM = Long(bore * calibres, carried, carriage), BarrelThickM = 0.008f + 1.7f * bore,
            BodyM = carried ? new(0.2f + 6 * bore, 0.03f + 1.3f * bore, 0.05f + 1.6f * bore) : new(0.8f * carriage + 4 * bore, 0.3f * carriage + 1.6f * bore, 0.3f * carriage + 1.6f * bore),
            Feed = feed,
            FeedM = feed switch
            {
                GroundWeaponFeed.None => default,
                GroundWeaponFeed.Magazine => carried ? new(0.03f + 6 * bore, 0.014f + 1.3f * bore, 0.1f + 6 * bore) : new(0.2f * carriage + bore, 0.15f * carriage + bore, 0.2f * carriage + bore),
                _ => carried ? new(0.1f + 8 * bore, 0.07f + 6 * bore, 0.1f + 6 * bore) : new(0.4f * carriage + 2 * bore, 0.35f * carriage + bore, 0.3f * carriage + bore),
            },
            Bolt = carried && loading == 0,
            // A vehicle or carriage aims and steadies its gun already: there they do and weigh nothing.
            Optic = !carried ? GroundWeaponOptic.None : optics switch { 1 => GroundWeaponOptic.RedDot, 2 => GroundWeaponOptic.Scope, 3 => GroundWeaponOptic.Ballistic, _ => GroundWeaponOptic.IronSights },
            Support = !carried ? GroundWeaponSupport.None : support switch { 1 => GroundWeaponSupport.Bipod, 2 => GroundWeaponSupport.Tripod, _ => GroundWeaponSupport.None },
            Caption = Say(carried, $"The barrel is {bore * calibres:0.00} m long."),
        };
    }

    static GroundWeaponShape Laser(float aperture, float pulseKJ, float reserve, bool carried)
    {
        // Longer with every ten times the energy.
        float carriage = Math.Clamp(0.55f + 2.25f * aperture, 0.55f, 1.5f), energy = MathF.Log10(MathF.Max(10, pulseKJ) / 10);
        return new GroundWeaponShape
        {
            Kind = GroundWeaponKind.Laser, Carried = carried, Carriage = carried ? 0 : carriage,
            BarrelM = (carried ? 0.05f : 0.25f) + 0.8f * aperture, BarrelThickM = 1.2f * aperture, LensM = aperture,
            BodyM = carried
                ? new(0.3f + 1.2f * aperture + 0.06f * energy, 0.04f + 0.6f * aperture, 0.05f + 0.8f * aperture)
                : new(carriage + 0.2f * energy, 0.2f * carriage + aperture, 0.2f * carriage + aperture),
            Feed = GroundWeaponFeed.PowerPack,
            FeedM = carried ? new(0.1f + 0.015f * reserve, 0.07f, 0.07f + 0.01f * reserve) : new((0.5f + 0.06f * reserve) * carriage, 0.4f * carriage, 0.35f * carriage),
            Optic = carried ? GroundWeaponOptic.IronSights : GroundWeaponOptic.None,
            Caption = Say(carried, $"The lens is {1000 * aperture:0} mm wide."),
        };
    }

    static GroundWeaponShape Railgun(float bore, float railM, int reserve, bool carried)
    {
        float carriage = Math.Clamp(0.6f + 10 * bore, 0.6f, 1.5f);
        return new GroundWeaponShape
        {
            Kind = GroundWeaponKind.Railgun, Carried = carried, Carriage = carried ? 0 : carriage,
            BarrelM = Long(railM, carried, carriage), BarrelThickM = 0.012f + 0.8f * bore, GapM = 0.006f + bore,
            BodyM = carried
                ? new(0.32f + 8 * bore, 0.05f + 1.5f * bore, 0.07f + 2.5f * bore)
                : new(1.1f * carriage + 4 * bore, 0.3f * carriage + 2.6f * bore, 0.3f * carriage + 2.6f * bore),
            Feed = GroundWeaponFeed.Capacitors, Capacitors = Math.Clamp(reserve, 1, 6) + 1,
            FeedM = carried ? new(0.024f, 0.024f, 0.07f) : new(0.1f * carriage, 0.1f * carriage, 0.35f * carriage),
            Optic = carried ? GroundWeaponOptic.IronSights : GroundWeaponOptic.None,
            Caption = Say(carried, $"The rails are {railM:0.0} m long."),
        };
    }
}
