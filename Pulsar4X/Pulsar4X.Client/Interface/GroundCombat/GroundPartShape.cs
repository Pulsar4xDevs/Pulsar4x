using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Pulsar4X.Api;

namespace Pulsar4X.Client;

/// <summary>
/// Tube: a missile launcher on a shoulder. Launcher: missiles in tubes on a vehicle. Rack: missiles or bombs under an aircraft. Pod: rockets
/// under one. The rest from Piston on are engines.
/// </summary>
internal enum GroundPartForm : byte { Gun, Laser, Railgun, Tube, Launcher, Rack, Pod, Piston, Turbine, FuelCell, Reactor, Jet, Turboshaft, RocketPumps }

/// <summary>What feeds a weapon: a magazine, a box with a belt, a power pack, or capacitors.</summary>
internal enum GroundWeaponFeed : byte { None, Magazine, BeltBox, PowerPack, Capacitors }

internal enum GroundWeaponOptic : byte { None, IronSights, RedDot, Scope, Ballistic }

internal enum GroundWeaponSupport : byte { None, Bipod, Tripod }

/// <summary>
/// What a weapon or engine with a template looks like, in metres, without anything drawn: <see cref="GroundModel3D.MakePart"/> makes the figure,
/// for the kit designer and the unit designer alike. Two that are equal look the same.
/// </summary>
internal sealed record GroundPartShape
{
    public GroundPartForm Kind { get; private init; }
    /// <summary>A soldier carries it, so it has a stock and a grip; otherwise it is part of a vehicle or an aircraft, which holds it, and it is bare.</summary>
    public bool Carried { get; private init; }
    /// <summary>It lobs its shells: a short barrel with a long recoil.</summary>
    public bool Indirect { get; private init; }
    /// <summary>The barrel, the rails, the tube with the lens, or a missile, bomb or rocket. True to the design but for the extremes.</summary>
    public float BarrelM { get; private init; }
    /// <summary>Barrels, missiles or bombs, rockets in one pod, or the cylinders or cells of an engine.</summary>
    public int Number { get; private init; } = 1;
    /// <summary>Across the fins of a missile or bomb.</summary>
    public float FinsM { get; private init; }
    /// <summary>From the middle of a ring of barrels to the middle of one; 0 for one alone. Two in a vehicle are side by side.</summary>
    public float RingM => Number < 2 || Kind != GroundPartForm.Gun ? 0 : Number == 2 && !Carried ? 0.25f * BodyM.Y : 0.55f * BarrelThickM / MathF.Sin(MathF.PI / Number);
    /// <summary>Across the barrel, tube or munition; of a railgun one rail.</summary>
    public float BarrelThickM { get; private init; }
    /// <summary>Between the rails of a railgun.</summary>
    public float GapM { get; private init; }
    /// <summary>Across the lens; 0 for what has none.</summary>
    public float LensM { get; private init; }
    /// <summary>Length, width and height: of the receiver of a carried weapon, and otherwise the size of the part, which the hull is wrapped round.</summary>
    public Vector3 BodyM { get; private init; }
    public GroundWeaponFeed Feed { get; private init; }
    /// <summary>The magazine, box or pack of a carried weapon: length, width and height. Of capacitors one.</summary>
    public Vector3 FeedM { get; private init; }
    public int Capacitors { get; private init; }
    /// <summary>It is loaded with a bolt, that has a handle.</summary>
    public bool Bolt { get; private init; }
    public GroundWeaponOptic Optic { get; private init; }
    public GroundWeaponSupport Support { get; private init; }
    /// <summary>How much of an engine's length its fuel tanks take.</summary>
    public float TankShare { get; private init; }
    /// <summary>0 to 1: the fan of a jet round its core, or the heat exchanger of a turbine.</summary>
    public float Wide { get; private init; }
    /// <summary>An engine in a thick casing.</summary>
    public bool Cased { get; private init; }
    public string Caption { get; private init; } = "";

    /// <summary>As a standing soldier has it: with nothing under the barrel to rest it on.</summary>
    public GroundPartShape InHand() => this with { Support = GroundWeaponSupport.None };

    /// <summary>
    /// The shape of a design, or null for a template of a mod that is none of the known weapons and engines. It goes by the properties of the
    /// template, not by its id.
    /// </summary>
    /// <param name="values">By property; one that is not here has its default.</param>
    /// <param name="sizeM">Of the part: length, width and height. All 0, or none, for what a soldier carries.</param>
    public static GroundPartShape? Of(GroundKitTemplateView template, IReadOnlyDictionary<string, double> values, IReadOnlyList<double> sizeM)
    {
        var defaults = template.Properties.ToDictionary(p => p.Id, p => p.Default);
        bool Has(string id) => defaults.ContainsKey(id);
        float Value(string id) => (float)(values.TryGetValue(id, out double value) ? value : defaults.GetValueOrDefault(id));
        bool carried = sizeM.All(m => m == 0);
        var size = carried ? default : new Vector3((float)sizeM[0], (float)sizeM[1], (float)sizeM[2]);
        if (template.Kind == "Engine")
            return carried ? null : Engine(Has, Value, size);
        if (template.Kind != "Weapon")
            return null;
        if (Has("CalibreMm") && Has("BarrelCalibres"))
            return Gun(Value("CalibreMm") / 1000, Value("BarrelCalibres"), (int)Value("Loading"), (int)Value("Optics"), (int)Value("Support"), Value("Indirect") != 0,
                Math.Max(1, (int)Value("Barrels")), Has("Mount") && (int)Value("Mount") < 2, Has("Burst"), size);
        if (Has("ApertureMm"))
            return Laser(Value("ApertureMm") / 1000, Value("PulseKJ"), Value("Reserve"), size);
        if (Has("BoreMm") && Has("RailM"))
            return Railgun(Value("BoreMm") / 1000, Value("RailM"), (int)Value("Reserve"), size);
        // Missiles, bombs and rockets of the size that such ones have.
        if (Has("DiameterMm"))
        {
            float across = Value("DiameterMm") / 1000, reach = 0.05f * Value("RangeM") / 1000;
            if (carried)
                return Tube(across, 8 * across + 0.2f + reach);
            return Has("Tubes") ? Munitions(GroundPartForm.Launcher, "missile", across, 9 * across + 0.1f + reach, 2.6f, Value("Tubes"), size)
                : Munitions(GroundPartForm.Rack, "missile", across, 9 * across + reach, 2.8f, Value("PerAttack"), size);
        }
        if (carried)
            return null;
        if (Has("MissileKg"))
        {
            float third = MathF.Cbrt(Value("MissileKg") / 95);
            return Munitions((int)Value("Mount") == 1 ? GroundPartForm.Rack : GroundPartForm.Launcher, "missile", 0.16f * third, 2.8f * third, 3.2f, Value("Salvo"), size);
        }
        if (Has("BombKg"))
        {
            float third = MathF.Cbrt(Value("BombKg") / 125);
            return Munitions(GroundPartForm.Rack, "bomb", 0.23f * third, 1.5f * third, 1.7f, Value("PerAttack"), size);
        }
        if (Has("CalibreMm") && Has("PerAttack"))
            // In two pods.
            return Munitions(GroundPartForm.Pod, "rocket", Value("CalibreMm") / 1000, 0.02f * Value("CalibreMm"), 1, Value("PerAttack") / 2, size, 19);
        return null;
    }

    static GroundPartShape Tube(float across, float metres) => new()
    {
        Kind = GroundPartForm.Tube, Carried = true, BarrelM = metres, BarrelThickM = 1.25f * across, BodyM = new(0.3f, 0.06f, 0.09f), Optic = GroundWeaponOptic.Scope,
        Caption = Say(true, $"The tube is {metres:0.00} m long."),
    };

    /// <param name="fins">How far the fins are across, in widths of the body.</param>
    /// <param name="most">No more than are seen well.</param>
    static GroundPartShape Munitions(GroundPartForm kind, string what, float across, float metres, float fins, float number, Vector3 size, int most = 6) => new()
    {
        Kind = kind, BarrelM = metres, BarrelThickM = across, FinsM = fins * across, Number = Math.Clamp((int)number, 1, most), BodyM = size,
        Caption = (kind == GroundPartForm.Launcher ? "On a vehicle. " : "Under an aircraft. ") + $"Each {what} is {metres:0.00} m long.",
    };

    static string Say(bool carried, string size) => (carried ? "Carried by a soldier. " : "In a vehicle. ") + size;

    /// <summary>A length that stays in proportion to the rest of the weapon.</summary>
    static float Long(float metres, bool carried) => carried ? Math.Clamp(metres, 0.12f, 2) : Math.Clamp(metres, 0.3f, 9);

    /// <param name="inAircraft">For the words alone.</param>
    /// <param name="belt">It fires so fast that only a belt can feed it.</param>
    /// <param name="size">0 when a soldier carries it, as for the others below.</param>
    static GroundPartShape Gun(float bore, float calibres, int loading, int optics, int support, bool indirect, int barrels, bool inAircraft, bool belt, Vector3 size)
    {
        bool carried = size == default;
        var feed = belt ? GroundWeaponFeed.BeltBox : loading switch { 1 => GroundWeaponFeed.Magazine, 2 => GroundWeaponFeed.BeltBox, _ => GroundWeaponFeed.None };
        return new GroundPartShape
        {
            Kind = GroundPartForm.Gun, Carried = carried, Number = barrels, Indirect = indirect,
            BarrelM = Long(bore * calibres, carried), BarrelThickM = 0.008f + 1.7f * bore,
            BodyM = carried ? new(0.2f + 6 * bore, 0.03f + 1.3f * bore, 0.05f + 1.6f * bore) : size,
            Feed = feed,
            FeedM = !carried ? default : feed switch
            {
                GroundWeaponFeed.None => default,
                GroundWeaponFeed.Magazine => new(0.03f + 6 * bore, 0.014f + 1.3f * bore, 0.1f + 6 * bore),
                _ => new(0.1f + 8 * bore, 0.07f + 6 * bore, 0.1f + 6 * bore),
            },
            Bolt = carried && loading == 0 && !belt,
            // A vehicle aims and steadies its gun already: there they do and weigh nothing.
            Optic = !carried ? GroundWeaponOptic.None : optics switch { 1 => GroundWeaponOptic.RedDot, 2 => GroundWeaponOptic.Scope, 3 => GroundWeaponOptic.Ballistic, _ => GroundWeaponOptic.IronSights },
            Support = !carried ? GroundWeaponSupport.None : support switch { 1 => GroundWeaponSupport.Bipod, 2 => GroundWeaponSupport.Tripod, _ => GroundWeaponSupport.None },
            Caption = (inAircraft && !carried ? "In an aircraft. " : Say(carried, "")) + (barrels > 1 ? $"The {barrels} barrels are {bore * calibres:0.00} m long." : $"The barrel is {bore * calibres:0.00} m long."),
        };
    }

    static GroundPartShape Laser(float aperture, float pulseKJ, float reserve, Vector3 size)
    {
        // Longer with every ten times the energy.
        bool carried = size == default;
        float energy = MathF.Log10(MathF.Max(10, pulseKJ) / 10);
        return new GroundPartShape
        {
            Kind = GroundPartForm.Laser, Carried = carried,
            BarrelM = (carried ? 0.05f : 0.25f) + 0.8f * aperture, BarrelThickM = 1.2f * aperture, LensM = aperture,
            BodyM = carried ? new(0.3f + 1.2f * aperture + 0.06f * energy, 0.04f + 0.6f * aperture, 0.05f + 0.8f * aperture) : size,
            Feed = GroundWeaponFeed.PowerPack,
            FeedM = carried ? new(0.1f + 0.015f * reserve, 0.07f, 0.07f + 0.01f * reserve) : default,
            Optic = carried ? GroundWeaponOptic.IronSights : GroundWeaponOptic.None,
            Caption = Say(carried, $"The lens is {1000 * aperture:0} mm wide."),
        };
    }

    static GroundPartShape Railgun(float bore, float railM, int reserve, Vector3 size)
    {
        bool carried = size == default;
        return new GroundPartShape
        {
            Kind = GroundPartForm.Railgun, Carried = carried,
            BarrelM = Long(railM, carried), BarrelThickM = 0.012f + 0.8f * bore, GapM = 0.006f + bore,
            BodyM = carried ? new(0.32f + 8 * bore, 0.05f + 1.5f * bore, 0.07f + 2.5f * bore) : size,
            Feed = GroundWeaponFeed.Capacitors, Capacitors = Math.Clamp(reserve, 1, 6) + 1,
            FeedM = carried ? new(0.024f, 0.024f, 0.07f) : default,
            Optic = carried ? GroundWeaponOptic.IronSights : GroundWeaponOptic.None,
            Caption = Say(carried, $"The rails are {railM:0.0} m long."),
        };
    }

    static GroundPartShape? Engine(Func<string, bool> has, Func<string, float> value, Vector3 size)
    {
        // The fuel of a ground engine is part of its size, that of an aircraft is not.
        float fuelM3 = 1.1f * value("FuelKg") / (value("OwnOxygen") != 0 ? 1000 : 840), power = value("PowerKw"), tank = Math.Clamp(fuelM3 / (size.X * size.Y * size.Z), 0.12f, 0.55f);
        GroundPartForm kind;
        if (has("PowerKw") && has("ExchangerPercent"))
            kind = GroundPartForm.Turbine;
        else if (has("PowerKw") && has("Source"))
            kind = value("Source") != 0 ? GroundPartForm.Reactor : GroundPartForm.FuelCell;
        else if (has("PowerKw"))
            kind = GroundPartForm.Piston;
        else if (has("BypassPercent"))
            kind = GroundPartForm.Jet;
        else if (has("ShaftKw"))
            kind = GroundPartForm.Turboshaft;
        else if (has("ThrustKn"))
            kind = GroundPartForm.RocketPumps;
        else
            return null;
        bool flies = kind is GroundPartForm.Jet or GroundPartForm.Turboshaft or GroundPartForm.RocketPumps;
        return new GroundPartShape
        {
            // Cylinders in each of two rows, or cells.
            Kind = kind, Number = kind == GroundPartForm.Piston ? Math.Clamp((int)(power / 90), 2, 8) : kind == GroundPartForm.FuelCell ? Math.Clamp((int)(power / 60), 2, 8) : 1,
            BodyM = size, Wide = Math.Clamp(value("ExchangerPercent") + value("BypassPercent"), 0, 100) / 100, TankShare = flies || kind == GroundPartForm.Reactor ? 0 : tank, Cased = value("Casing") >= 1.5f,
            Caption = (flies ? "In an aircraft. " : "In a vehicle. ") + $"It is {size.X:0.00} m long, {size.Y:0.00} m wide and {size.Z:0.00} m high.",
        };
    }
}
