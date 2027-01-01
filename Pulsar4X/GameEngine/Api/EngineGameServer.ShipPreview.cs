using System;
using System.Collections.Generic;
using Pulsar4X.Api;
using Pulsar4X.Components;
using Pulsar4X.Factions;
using Pulsar4X.Movement;
using Pulsar4X.Storage;

namespace Pulsar4X.Engine.Api
{
    public sealed partial class EngineGameServer : IShipDesignPreviewer
    {
        /// <summary>
        /// The fuel, delta-v, burn time and acceleration of a ship class with these parts and armour, for the browser's ship designer
        /// (see <see cref="ShipDesignPreview"/>). The class is built as <see cref="SaveShipDesignCommand"/> builds it, and not registered.
        /// Its tanks are full of the fuel its engines burn; delta-v and burn time are worked out as the desktop designer does.
        /// </summary>
        public ShipDesignPreview PreviewShipDesign(PlayerSession session, IReadOnlyList<ShipComponentCount> components, string armorId, float armorThickness, float? armorTopBottom, bool station)
        {
            if (!IsValidSession(session) || !_game.Factions.TryGetValue(session.FactionId, out var faction))
                return ShipDesignPreview.None("not connected");
            if (!faction.TryGetDataBlob<FactionInfoDB>(out var info))
                return ShipDesignPreview.None("The faction has no design data.");
            if (armorId == null || !info.Data.Armor.TryGetValue(armorId, out var armor))
                return ShipDesignPreview.None("Choose an armour.");
            if (armorThickness < 0 || !float.IsFinite(armorThickness) || armorTopBottom is { } tb && (tb < 0 || !float.IsFinite(tb)))
                return ShipDesignPreview.None("Armour thickness cannot be negative.");

            var parts = new List<(ComponentDesign design, int count)>();
            foreach (var entry in components ?? Array.Empty<ShipComponentCount>())
            {
                if (entry == null || !info.ComponentDesigns.TryGetValue(entry.ComponentDesignId, out var design))
                    return ShipDesignPreview.None($"Component design {entry?.ComponentDesignId} not found.");
                if (entry.Count > 0)
                    parts.Add((design, entry.Count));
            }
            if (parts.Count == 0)
                return ShipDesignPreview.None("A class needs at least one component.");

            using var scope = _game.EnterScope();
            try
            {
                var ship = new Pulsar4X.Ships.ShipDesign(info, "preview", parts, (armor, armorThickness), station: station, armorTopBottom: armorTopBottom);
                double dry = ship.MassPerUnit;

                double thrust = 0, burnRate = 0;
                string fuelId = "";
                var tanks = new Dictionary<string, double>();
                foreach (var (design, count) in parts)
                {
                    if (design.TryGetAttribute<NewtonionThrustAtb>(out var engine))
                    {
                        thrust += engine.ExhaustVelocity * engine.FuelBurnRate * count;
                        burnRate += engine.FuelBurnRate * count;
                        fuelId = engine.FuelType;
                    }
                    if (design.TryGetAttribute<CargoStorageAtb>(out var tank))
                        tanks[tank.StoreTypeID] = tanks.GetValueOrDefault(tank.StoreTypeID) + tank.MaxVolume * count;
                }

                double fuelVolume = 0, fuelMass = 0;
                string fuelName = "";
                if (fuelId != "" && info.Data.CargoGoods.GetAny(fuelId) is { } fuel)
                {
                    fuelName = fuel.Name;
                    fuelVolume = tanks.GetValueOrDefault(fuel.CargoTypeID);
                    if (fuel.VolumePerUnit > 0)
                        fuelMass = fuelVolume * fuel.MassPerUnit / fuel.VolumePerUnit;
                }

                double wet = dry + fuelMass;
                double ve = burnRate > 0 ? thrust / burnRate : 0;
                return new ShipDesignPreview("")
                {
                    ArmorMassKg = ship.ArmorMassKg,
                    DryMassKg = dry,
                    WetMassKg = wet,
                    FuelName = fuelName,
                    FuelVolumeM3 = fuelVolume,
                    FuelMassKg = fuelMass,
                    ThrustN = thrust,
                    ExhaustVelocityMps = ve,
                    DeltaVMps = dry > 0 && wet > dry ? ve * Math.Log(wet / dry) : 0,
                    BurnTimeS = burnRate > 0 ? fuelMass / burnRate : 0,
                    WetAccelerationMps2 = wet > 0 ? thrust / wet : 0,
                    MaxAccelerationMps2 = dry > 0 ? thrust / dry : 0,
                };
            }
            catch (Exception e)
            {
                return ShipDesignPreview.None($"The class cannot be worked out: {e.Message}");
            }
        }
    }
}
