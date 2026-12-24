using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Blueprints;
using Pulsar4X.Damage;
using Pulsar4X.Engine;
using Pulsar4X.Galaxy;
using Pulsar4X.Modding;

namespace Pulsar4X.GroundCombat;

/// <summary>
/// The air of the rooms of a ship or building. Through every opening it goes from the higher pressure to the lower, out into a vacuum or in
/// from a denser world, and takes its gases and smoke with it. There is no chance in it: the same map gives the same air.
/// </summary>
public static class InteriorAtmosphere
{
    /// <summary>The air outside, on the surface of a body; a vacuum on one without an atmosphere.</summary>
    public static RoomAir Of(Entity body, ModDataStore data)
        => body.TryGetDataBlob<AtmosphereDB>(out var atmosphere) ? Of(atmosphere.Composition, data) : default;

    /// <param name="composition">Partial pressures in atmospheres, by gas id. A gas that harms from some share of the air on counts as poison from there.</param>
    public static RoomAir Of(IReadOnlyDictionary<string, float> composition, ModDataStore data)
    {
        double total = composition.Values.Sum(p => (double)p);
        var air = new RoomAir();
        foreach (var (id, atm) in composition.OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            double kPa = atm * ColonySceneBuilder.PaPerAtm / 1000, percent = 100 * atm / total;
            var gas = data.AtmosphericGas.GetValueOrDefault(id);
            if (id == "oxygen")
                air += new RoomAir(kPa, 0);
            else if (gas != null && (gas.IsToxic || gas.IsHighlyToxic || percent >= gas.IsToxicAtPercentage || percent >= gas.IsHighlyToxicAtPercentage))
                air += new RoomAir(0, 0, kPa);
            else
                air += new RoomAir(0, kPa);
        }
        return air;
    }

    /// <summary>
    /// The map after <paramref name="seconds"/>: doors that stand open between unequal pressures shut themselves, the air moves through what
    /// is still open, and fires burn.
    /// </summary>
    public static InteriorMap After(InteriorMap map, double seconds, GroundInteriorRulesBlueprint rules)
    {
        var air = map.Rooms.Select(r => r.Air).ToArray();
        var fire = map.Rooms.Select(r => r.Fire).ToArray();
        var passages = map.Passages.ToList();
        double step = seconds / rules.AirSteps;
        for (int i = 0; i < rules.AirSteps; i++)
        {
            // In every step, so that a door shuts as soon as the pressure behind it begins to fall.
            passages = passages.Select(p => p.State == PassageState.Open && Math.Abs(At(p.RoomA).PressureKPa - At(p.RoomB).PressureKPa) > rules.DoorShutsAtKPa
                ? p with { State = PassageState.Closed } : p).ToList();
            var openings = passages.Where(p => p.IsOpen).Select(p => (A: p.RoomA, B: p.RoomB, p.AreaM2))
                .Concat(map.Rooms.Where(r => r.LeakM2 > 0).Select(r => (A: r.Id, B: InteriorMap.Outside, AreaM2: r.LeakM2))).ToList();
            // There and back again, so that no opening is always the first.
            for (int j = 0; j < openings.Count; j++)
            {
                var (a, b, area) = openings[i % 2 == 0 ? j : openings.Count - 1 - j];
                Exchange(a, b, area, step);
            }
            for (int r = 0; r < air.Length; r++)
                Burn(r, step);
        }
        return map with { Passages = passages, Rooms = map.Rooms.Select((r, i) => r with { Air = air[i], Fire = fire[i] }).ToList() };

        RoomAir At(int room) => room == InteriorMap.Outside ? map.OutsideAir : air[room];

        // The outside is a room without end: nothing changes there. Between two rooms no gas is lost or made.
        void Exchange(int a, int b, double area, double time)
        {
            double PerM3(int room) => room == InteriorMap.Outside ? 0 : 1 / map.Rooms[room].VolumeM3;
            void Give(int room, RoomAir amount)
            {
                if (room != InteriorMap.Outside)
                    air[room] += amount * PerM3(room);
            }

            // The difference of the pressures falls away evenly. What moves is the mixture of the fuller side.
            double both = PerM3(a) + PerM3(b), difference = At(a).PressureKPa - At(b).PressureKPa;
            var (from, to) = difference >= 0 ? (a, b) : (b, a);
            if (At(from).PressureKPa > 0)
            {
                double moved = Math.Abs(difference) / both * (1 - Math.Exp(-rules.FlowM3PerSM2 * area * both * time));
                var gas = At(from) * (moved / At(from).PressureKPa);
                Give(from, gas * -1);
                Give(to, gas);
            }
            var mixed = (At(a) - At(b)) * ((1 - Math.Exp(-rules.MixingM3PerSM2 * area * both * time)) / both);
            Give(a, mixed * -1);
            Give(b, mixed);
        }

        void Burn(int room, double time)
        {
            if (fire[room] <= 0)
                return;
            if (air[room].OxygenKPa < rules.FireNeedsOxygenKPa)
            {
                fire[room] = 0;
                return;
            }
            double strength = fire[room] / 100, volume = map.Rooms[room].VolumeM3;
            double burnt = Math.Min(air[room].OxygenKPa, strength * rules.FireOxygenKPaM3PerS * time / volume);
            air[room] = air[room] with
            {
                OxygenKPa = air[room].OxygenKPa - burnt, PoisonKPa = air[room].PoisonKPa + burnt,
                Smoke = Math.Min(100, air[room].Smoke + strength * rules.FireSmokeM3PerS * time / volume),
            };
            fire[room] = Math.Max(0, fire[room] - rules.FireFallPerMinute * time / 60);
        }
    }

    /// <summary>The chance in a beat that somebody in this air without a sealed suit is out: the worst of what is wrong with it.</summary>
    public static double Danger(RoomAir air, GroundInteriorRulesBlueprint rules)
        => air.PressureKPa < rules.VacuumBelowKPa ? rules.VacuumOutChance
            : Math.Max(air.PressureKPa > rules.MostPressureKPa ? rules.CrushOutChance : 0,
                Math.Max(air.OxygenKPa < rules.LeastOxygenKPa || air.PoisonKPa > rules.MostPoisonKPa ? rules.BadAirOutChance : 0, rules.SmokeOutChance * air.Smoke / 100));
}
