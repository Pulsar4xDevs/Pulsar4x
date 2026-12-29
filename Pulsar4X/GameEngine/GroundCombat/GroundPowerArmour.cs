using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Modding;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// Power armour: one person who stands in a powered frame (<see cref="GroundComponentKind.PoweredFrame"/>). It has a species as a soldier does, so
/// it fights, hides and gets hurt as one; the frame makes it a class of its own. Shots go through the shell into the pilot, the power pack on
/// the back or the actuators at the limbs.
/// </summary>
public static class GroundPowerArmour
{
    /// <summary>The scene slots of the power pack and the actuators begin with these.</summary>
    public const string PackSlot = "power-pack", ActuatorSlot = "actuator-";

    /// <summary>The pilot stands so much higher than on bare feet.</summary>
    const double SoleM = 0.05;

    /// <summary>No gun that weighs more is offered for a mount.</summary>
    const double MostGunKg = 120;

    /// <summary>What only power armour has.</summary>
    public static bool IsPartOf(GroundComponentBlueprint c) => c.Kind is GroundComponentKind.PoweredFrame or GroundComponentKind.PowerPack or GroundComponentKind.Actuators
        or GroundComponentKind.PoweredShell or GroundComponentKind.LifeSupport or GroundComponentKind.WeaponMount;

    /// <summary>A gun of a vehicle, which needs a mount.</summary>
    static bool OnMount(GroundComponentBlueprint c) => c.Kind == GroundComponentKind.Gun && !GroundDesigner.ForSoldiers(c);

    /// <summary>What power armour can have: its own parts, all that a soldier carries but does not wear, and light guns of vehicles with their ammunition.</summary>
    public static bool Takes(GroundComponentBlueprint c) => IsPartOf(c) || c.Kind != GroundComponentKind.WornArmour && GroundDesigner.ForSoldiers(c)
        || OnMount(c) && c.MassKg <= MostGunKg && !c.Indirect && c.AirToAirRangeM <= 0 && c.RangeM > 0 || c.Kind == GroundComponentKind.Ammunition && c.Rounds > 0;

    public static GroundComponentBlueprint? FrameOf(IEnumerable<GroundComponentBlueprint> parts) => parts.FirstOrDefault(p => p.Kind == GroundComponentKind.PoweredFrame);

    public static bool Is(GroundDesignBlueprint design, ModDataStore data) => design.Species != "" && FrameOf(PartsAsTheyCome(design, data)) != null;

    static IEnumerable<GroundComponentBlueprint> PartsAsTheyCome(GroundDesignBlueprint design, ModDataStore data)
        => design.Components.Select(c => data.GroundComponents.GetValueOrDefault(c)).OfType<GroundComponentBlueprint>();

    /// <summary>The seats that one of a design takes in a transport or aboard a vessel: more than one in a powered frame. 0 for a vehicle.</summary>
    public static int SeatsFor(GroundDesignBlueprint design, ModDataStore data)
        => design.Species == "" ? 0 : Math.Max(1, FrameOf(PartsAsTheyCome(design, data))?.SeatsTaken ?? 1);

    /// <summary>The pace of a person of these parts, against one on foot.</summary>
    public static double PaceOf(IEnumerable<GroundComponentBlueprint> parts) => parts.Where(p => p.Kind == GroundComponentKind.Actuators).Select(p => p.PaceShare).DefaultIfEmpty(1).Min();

    /// <summary>What its actuators carry, the frame with it.</summary>
    public static double CarriesKg(IEnumerable<GroundComponentBlueprint> parts) => parts.Where(p => p.Kind == GroundComponentKind.Actuators).Sum(p => p.CarriesKg);

    /// <summary>What is wrong with power armour of these parts, or null.</summary>
    public static string? Problem(List<GroundComponentBlueprint> parts, BodyPlanBlueprint? body)
    {
        if (parts.FirstOrDefault(p => !Takes(p)) is { } other)
            return other.Kind == GroundComponentKind.WornArmour ? $"There is no room for {other.Name} under the shell of power armour." : $"{other.Name} is not for power armour.";
        GroundComponentBlueprint? frame = FrameOf(parts), pack = parts.FirstOrDefault(p => p.Kind == GroundComponentKind.PowerPack), mount = parts.FirstOrDefault(p => p.Kind == GroundComponentKind.WeaponMount);
        if (frame == null)
            return "Power armour needs a powered frame.";
        if (pack == null)
            return "Nothing powers it. Put a power pack on its back.";
        if (parts.All(p => p.Kind != GroundComponentKind.Actuators))
            return "Nothing moves its frame. Add actuators.";
        if (parts.Where(p => IsPartOf(p) && p.Kind != GroundComponentKind.PoweredShell).GroupBy(p => p.Kind).FirstOrDefault(p => p.Count() > 1) is { } twice)
            return $"There is place for only one of these: {string.Join(", ", twice.Select(p => p.Name))}.";
        var shells = parts.Where(p => p.Kind == GroundComponentKind.PoweredShell).ToList();
        if (body?.Areas.FirstOrDefault(a => shells.Count(s => s.Layers.Any(l => l.Area == a.Id)) > 1) is { } both)
            return $"There is place for only one shell on the {both.Name.ToLowerInvariant()}.";
        double needs = parts.Sum(p => p.NeedsKw);
        if (needs > pack.PowerKw)
            return $"Its {pack.Name.ToLowerInvariant()} gives {pack.PowerKw:0.#} kW, and it needs {needs:0.#} kW. Put on a stronger one, or take off what needs power.";
        double kg = parts.Sum(p => p.MassKg), carries = CarriesKg(parts);
        if (kg > carries)
            return $"Its actuators carry {carries:0} kg, and it weighs {kg:0} kg. Put on stronger ones, or take weight off.";
        if (parts.Any(p => p.Sealed))
        {
            if (!frame.Closed)
                return $"The {frame.Name.ToLowerInvariant()} is open and cannot keep air in. Take a closed frame.";
            if (body?.Areas.FirstOrDefault(a => !shells.Any(s => s.Layers.Any(l => l.Area == a.Id))) is { } bare)
                return $"It cannot keep air in without a shell on the {bare.Name.ToLowerInvariant()}.";
        }
        var guns = parts.Where(p => p.Kind == GroundComponentKind.Gun).ToList();
        if (guns.Count == 0 && parts.All(p => p.MedicalCare <= 0 && p.RepairSkill <= 0))
            return "It needs a weapon, or the gear of a medic or a mechanic.";
        var mounted = guns.Where(OnMount).ToList();
        if (guns.Count - mounted.Count > 1)
            return "It holds one weapon in its hands.";
        if (mounted.Count > 1)
            return "It has place for one gun on a mount.";
        if (mounted.Count == 1 && mount == null)
            return $"The {mounted[0].Name} is too large for the hands. Add a weapon mount.";
        if (mounted.Count == 1 && mounted[0].MassKg > mount!.CarriesKg)
            return $"The {mount.Name.ToLowerInvariant()} carries a gun of {mount.CarriesKg:0.#} kg, and the {mounted[0].Name} weighs {mounted[0].MassKg:0.#} kg.";
        return null;
    }

    // ----- what is shot at -----

    /// <summary>How far ahead of the middle of the shell the pilot stands: the pack takes up the back.</summary>
    static double AheadM(List<GroundComponentBlueprint> parts) => parts.Where(p => p.Kind == GroundComponentKind.PowerPack).Select(p => p.SizeM[2] / 2).DefaultIfEmpty(0).Max();

    /// <summary>The room round the pilot: that of the frame, and the shell where it is thickest, with the gaps between its layers.</summary>
    static double RoundM(List<GroundComponentBlueprint> parts) => FrameOf(parts)!.StandoffM
        + parts.Where(p => p.Kind == GroundComponentKind.PoweredShell).SelectMany(p => p.Layers).GroupBy(l => l.Area).Select(a => a.Sum(l => l.ThicknessMm + l.GapMm)).DefaultIfEmpty(0).Max() / 1000;

    /// <summary>
    /// The body of a species with the shell round it: the pilot, 1:1, stands on the soles a little ahead of the middle, and the outline is that of the shell. The areas
    /// of the body are where they were on it.
    /// </summary>
    public static BodyPlanBlueprint BodyIn(List<GroundComponentBlueprint> parts, BodyPlanBlueprint body)
    {
        double ahead = AheadM(parts), round = RoundM(parts), top = body.Stations[^1].XM;
        double Up(double x) => x <= 0 ? 0 : x >= top ? x + SoleM + round : x + SoleM;
        return new BodyPlanBlueprint
        {
            UniqueID = body.UniqueID, Species = body.Species, SkinMaterial = body.SkinMaterial, SkinMm = body.SkinMm, SimpleCutM = Up(body.SimpleCutM), SimpleCutThicknessM = body.SimpleCutThicknessM,
            Stations = body.Stations.Select(s => new GroundStationBlueprint { XM = Up(s.XM), HalfWidthM = s.HalfWidthM + round, HalfHeightM = s.HalfHeightM + ahead + round }).ToList(),
            Areas = body.Areas.Select(a => new BodyAreaBlueprint
            {
                Id = a.Id, Name = a.Name, Stretches = a.Stretches.Select(s => new BodyAreaBlueprint.StretchBlueprint { Name = s.Name, FromM = Up(s.FromM), ToM = Up(s.ToM), Zones = s.Zones }).ToList(),
            }).ToList(),
            Parts = body.Parts.Select(p => new BodyPartBlueprint
            {
                Id = p.Id, Role = p.Role, Material = p.Material, MassKg = p.MassKg, HitPoints = p.HitPoints, Form = p.Form, SizeM = p.SizeM,
                CentreM = new[] { p.CentreM[0] + SoleM, p.CentreM[1], p.CentreM[2] + ahead },
            }).ToList(),
        };
    }

    /// <summary>A machine in the shell with its pilot: along the body, across and ahead.</summary>
    /// <param name="Share">Of the weight of its component.</param>
    public sealed record Machine(string SlotId, GroundComponentBlueprint Part, double Share, SolidForm Form, Vec3d CentreM, Vec3d SizeM);

    /// <summary>The power pack behind the chest, and the actuators behind both legs and both arms.</summary>
    /// <param name="inShell">Of <see cref="BodyIn"/>.</param>
    public static List<Machine> Machines(List<GroundComponentBlueprint> parts, BodyPlanBlueprint inShell)
    {
        var machines = new List<Machine>();
        // The back of the pilot is where the body is deepest, and the pack is between that and the shell.
        double deepest = inShell.Stations.Max(s => s.HalfHeightM), top = inShell.Stations.Last(s => s.HalfHeightM == deepest).XM, back = deepest - RoundM(parts);
        if (parts.FirstOrDefault(p => p.Kind == GroundComponentKind.PowerPack) is { } pack)
            machines.Add(new Machine(PackSlot, pack, 1, SolidForm.Column, new Vec3d(top - pack.SizeM[0] / 2, 0, pack.SizeM[2] / 2 - back), new Vec3d(pack.SizeM[0], pack.SizeM[1], pack.SizeM[2])));
        if (parts.FirstOrDefault(p => p.Kind == GroundComponentKind.Actuators) is { } servos)
        {
            const double thick = 0.055;
            var limbs = inShell.Parts.Where(p => p.Role is GroundPartRole.Mobility or GroundPartRole.WeaponArm).ToList();
            // Twice as much of them moves a leg as an arm.
            double Of(BodyPartBlueprint limb) => limb.Role == GroundPartRole.Mobility ? 2 : 1;
            foreach (var limb in limbs)
                machines.Add(new Machine(ActuatorSlot + limb.Id, servos, Of(limb) / limbs.Sum(Of), SolidForm.Cylinder,
                    new Vec3d(limb.CentreM[0], limb.CentreM[1], limb.CentreM[2] - limb.SizeM[2] / 2 - thick / 2 - 0.005), new Vec3d(0.9 * limb.SizeM[0], thick, thick)));
        }
        return machines;
    }
}
