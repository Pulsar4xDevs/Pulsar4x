using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using Newtonsoft.Json;
using Pulsar4X.Blueprints;
using Pulsar4X.Components;
using Pulsar4X.DataStructures;
using Pulsar4X.Industry;
using Pulsar4X.Interfaces;
using Pulsar4X.Factions;
using Pulsar4X.Damage;
using Pulsar4X.Storage;
using Pulsar4X.Engine;
using Pulsar4X.Movement;
using Pulsar4X.Api;

namespace Pulsar4X.Weapons
{
    public class OrdnanceDesign : ICargoable, IConstructableDesign, ISerializable
    {
        public ConstructableGuiHints GuiHints { get; } = ConstructableGuiHints.IsOrdinance;
        public int ID { get; private set; } = Game.GetEntityID();
        public string UniqueID { get; private set; } = Guid.NewGuid().ToString();
        public string Name { get; set; }
        public bool IsValid {get; set; } = true;
        public string CargoTypeID { get; private set; }
        public int DesignVersion = 0;
        public bool IsObsolete = false;
        public long MassPerUnit { get; set; }
        public double VolumePerUnit { get; set; }

        /// <summary>
        /// Wet Density;
        /// </summary>
        public double Density { get; private set; }
        public double WetMass { get; private set; }
        public double DryMass { get; private set; }
        public double ExaustVelocity { get; private set; }
        public double BurnRate { get; private set; }

        /// <summary>Wet mass of the missiles carried in submunition bays, kg. Part of both <see cref="WetMass"/> and <see cref="DryMass"/>.</summary>
        [JsonProperty]
        public double SubmunitionMass { get; private set; }

        /// <summary>Carrier levels: 0 with no submunition bay, 1 for a bus of plain missiles, and so on.</summary>
        [JsonProperty]
        public int NestingDepth { get; private set; }

        /// <summary>Why the design is not valid (<see cref="IsValid"/> false); empty when it is.</summary>
        [JsonProperty]
        public List<string> ValidationErrors { get; private set; } = new();

        /// <summary>Δv of one missile from full tanks, m/s: exhaust velocity x ln(wet / dry). Carried missiles count as dry mass.</summary>
        public double DeltaV_ms => ExaustVelocity > 0 && DryMass > 0 && WetMass > DryMass
            ? ExaustVelocity * Math.Log(WetMass / DryMass)
            : 0;

        /// <summary>Propellant the engine burns (its cargo type id); null with no engine.</summary>
        [JsonProperty]
        public string? FuelType { get; private set; }

        /// <summary>Density of <see cref="FuelType"/>, kg/m^3, looked up when the design was made; 0 on a design saved before it was kept.</summary>
        [JsonProperty]
        public double FuelDensity_kgm3 { get; private set; }

        MissileBodyGeometry? _body;

        /// <summary>
        /// The body (<see cref="MissileBody.Compute"/>): engine calibre wide, its sections end to end with the fuel tank
        /// at the body diameter.
        /// </summary>
        [JsonIgnore]
        public MissileBodyGeometry Body => _body ??= MissileBody.Compute(Components ?? new List<(ComponentDesign, int)>(), WetMass - DryMass, FuelDensity_kgm3);

        /// <summary>Diameter of the body cylinder with its armour skin, m (<see cref="Body"/> + 2 x armour): what a launcher's Max Calibre is checked against.</summary>
        [JsonIgnore]
        public double BodyDiameter_m => Components == null ? 0 : Body.Diameter_m + 2 * ArmorThickness_m;

        /// <summary>Length of the body with its nose armour, m (<see cref="Body"/> + armour): what a launcher's Max Length is checked against.</summary>
        [JsonIgnore]
        public double BodyLength_m => Components == null ? 0 : Body.Length_m + ArmorThickness_m;

        /// <summary>What the missile locks onto, from its first electronics suite. Ship with no suite.</summary>
        [JsonIgnore]
        public MissileTargetClass TargetClass
        {
            get
            {
                if (Components != null)
                {
                    foreach (var (design, _) in Components)
                    {
                        if (design.TryGetAttribute<ElectronicsSuite>(out var suite))
                            return suite.TargetClass;
                    }
                }
                return MissileTargetClass.Ship;
            }
        }

        /// <summary>
        /// True when the missile may be launched at <paramref name="target"/>: an anti-missile design only at a missile, a
        /// ship design only at anything that is not a missile, an Any design at either.
        /// </summary>
        public bool CanTarget(Entity target)
        {
            bool isMissile = target.HasDataBlob<MissileGuidanceDB>() && !target.HasDataBlob<Ships.ShipInfoDB>();
            return TargetClass switch
            {
                MissileTargetClass.Missile => isMissile,
                MissileTargetClass.Ship => !isMissile,
                _ => true,
            };
        }

        public double Volume;
        public List<(ComponentDesign design, int count)> Components;

        /// <summary>
        /// The missile's armour: an armor.json type and its thickness in mm, as a ship's (<see cref="Ships.ShipDesign.Armor"/>). A skin
        /// over the body's sides and nose (<see cref="MissileArmor"/>); the tail is left open for the nozzle. No type, or 0 mm, is no armour.
        /// </summary>
        public (ArmorBlueprint type, float thickness) Armor;

        /// <summary>Mass of the armour skin, kg (<see cref="MissileArmor.Mass_kg"/>); part of <see cref="DryMass"/> and <see cref="WetMass"/>. 0 without armour.</summary>
        [JsonProperty]
        public double ArmorMass_kg { get; private set; }

        /// <summary>Armour thickness, m; 0 without armour.</summary>
        [JsonIgnore]
        public double ArmorThickness_m => Armor.type != null ? Math.Max(0, Armor.thickness) / 1000.0 : 0;
        public Dictionary<string, long> ResourceCosts { get; internal set; } = new Dictionary<string, long>();
        public Dictionary<string, long> MineralCosts = new Dictionary<string, long>();
        public Dictionary<string, long> MaterialCosts = new Dictionary<string, long>();
        public Dictionary<string, long> ComponentCosts = new Dictionary<string, long>();
        public Dictionary<string, long> ShipInstanceCost = new Dictionary<string, long>();
        public int CrewReq;
        public long IndustryPointCosts { get; private set; }

        /// <summary>Build energy of one round, kWh: IP x ordnance-construction EnergyPerPoint.</summary>
        [JsonProperty]
        public double EnergyCost { get; private set; }

        //TODO: this is one of those places where moddata has bled into hardcode...
        //the guid here is from IndustryTypeData.json "Ordinance Construction"
        public string IndustryTypeID { get; private set; } = CoreIds.OrdnanceConstruction; //new Guid("5ADBF620-3740-4FD7-98BE-E8670D58945F");
        public ushort OutputAmount
        {
            get { return 1; }
        }

        public void OnConstructionComplete(Entity industryEntity, CargoStorageDB storage, string productionLine, IndustryJob batchJob, IConstructableDesign designInfo)
        {
            if (!industryEntity.TryGetDataBlob<IndustryAbilityDB>(out var industryDB)) throw new KeyNotFoundException(nameof(IndustryAbilityDB));
            batchJob.NumberCompleted++;
            batchJob.ResourcesRequiredRemaining = new Dictionary<string, long>(designInfo.ResourceCosts);
            batchJob.ProductionPointsLeft = designInfo.IndustryPointCosts;

        }

        public int CreditCost;
        public EntityDamageProfileDB DamageProfileDB;

        [JsonConstructor]
        internal OrdnanceDesign()
        {
        }

        /// <param name="armor">The armour skin (<see cref="Armor"/>); null or 0 mm for none, as every design before missile armour.</param>
        public OrdnanceDesign(FactionInfoDB faction, string name, double fuelAmountKG,  List<(ComponentDesign design, int count)> components, string? id = null, bool startResearched = false,
            (ArmorBlueprint type, float thickness)? armor = null)
        {
            if(id != null)
                UniqueID = id;

            faction.MissileDesigns.Add(UniqueID, this);
            faction.IndustryDesigns[UniqueID] = this;
            Name = name;
            Components = components;

            //TODO! we're leaking softcode into hard code here! this is the "ordnance" cargo type, tells us to store this missile in "ordnance" type cargo.
            CargoTypeID = CoreIds.OrdnanceStorage; //new Guid("055E2026-20A4-4CFA-A8CA-A01915A48B5E");
            BurnRate = 0;
            string? fuelType = null;
            double fuelMass = fuelAmountKG;
            double mass = 0;
            double vol = 0;
            foreach (var component in components)
            {
                //If the mounttype does not include missiles, it will just ignore the component and wont add it.
                if((component.design.ComponentMountType & ComponentMountType.Missile) == ComponentMountType.Missile)
                {
                    mass += component.design.MassPerUnit * component.count;
                    vol += component.design.VolumePerUnit * component.count;
                    CreditCost += component.design.CreditCost * component.count;

                    if (ComponentCosts.ContainsKey(component.design.UniqueID))
                    {
                        ComponentCosts[component.design.UniqueID] = ComponentCosts[component.design.UniqueID] + component.count;
                    }
                    else
                    {
                        ComponentCosts.Add(component.design.UniqueID, component.count);
                    }

                    if (component.design.TryGetAttribute<NewtonionThrustAtb>(out NewtonionThrustAtb thrAtb))
                    {
                        //thrusters should all be of the same type.
                        ExaustVelocity = thrAtb.ExhaustVelocity;
                        BurnRate += thrAtb.FuelBurnRate;
                        fuelType = thrAtb.FuelType;
                    }
                }
            }


            // Submunition bays: the carried missiles are built first and go in whole. A bad bay (missing design, a
            // loop, too deep, does not fit) makes the design invalid and adds no mass.
            OrdnanceDesign? Lookup(string id) => faction.MissileDesigns.TryGetValue(id, out var d) ? d : null;
            ValidationErrors = OrdnanceSubmunitionRules.Validate(this, Lookup);
            IsValid = ValidationErrors.Count == 0;
            if (IsValid)
            {
                NestingDepth = OrdnanceSubmunitionRules.NestingDepth(this, Lookup);
                foreach (var (_, bay, bays) in OrdnanceSubmunitionRules.Bays(components))
                {
                    var child = Lookup(bay.DesignId)!;
                    SubmunitionMass += child.WetMass * bay.Count * bays;
                    if (ComponentCosts.ContainsKey(child.UniqueID))
                        ComponentCosts[child.UniqueID] += bay.Count * bays;
                    else
                        ComponentCosts.Add(child.UniqueID, bay.Count * bays);
                }
            }

            // One engine of a calibre no warhead is wider than (MissileBody).
            ValidationErrors.AddRange(MissileBody.Validate(components));
            IsValid = ValidationErrors.Count == 0;

            FuelType = fuelType;
            FuelDensity_kgm3 = MissileBody.FuelDensity_kgm3(faction.Data, fuelType);

            // The armour skin over the body the parts and fuel make (the body does not depend on the armour).
            if (armor is { type: not null } a && a.thickness > 0)
            {
                Armor = a;
                var inner = MissileBody.Compute(components, fuelMass, FuelDensity_kgm3);
                ArmorMass_kg = MissileArmor.Mass_kg(inner.Diameter_m, inner.Length_m, ArmorThickness_m, MissileArmor.Density_kgm3(a.type, faction.Data, Ships.ShipDesignLayout.DataFor(faction)));
                mass += ArmorMass_kg;
                if (!string.IsNullOrEmpty(a.type.ResourceID))
                    MaterialCosts[a.type.ResourceID] = MaterialCosts.GetValueOrDefault(a.type.ResourceID) + (long)Math.Ceiling(ArmorMass_kg);
            }

            WetMass = mass + SubmunitionMass + fuelMass;
            DryMass = mass + SubmunitionMass;
            Density = WetMass / 1000;

            MineralCosts.ToList().ForEach(x => ResourceCosts[x.Key] = x.Value);
            MaterialCosts.ToList().ForEach(x => ResourceCosts[x.Key] = x.Value);
            ComponentCosts.ToList().ForEach(x => ResourceCosts[x.Key] = x.Value);
            IndustryPointCosts = (int)mass;
            EnergyCost = IndustryPointCosts * faction.Data.EnergyPerPoint(IndustryTypeID);
            MassPerUnit = (int)WetMass;
            VolumePerUnit = vol;

            if(startResearched)
            {
                faction.Data.CargoGoods.Add(this);
            }
            else
            {
                faction.Data.LockedCargoGoods.Add(this);
            }
        }


        public void GetObjectData(SerializationInfo info, StreamingContext context)
        {
            info.AddValue(nameof(WetMass), WetMass);
            info.AddValue(nameof(DryMass), DryMass);
            info.AddValue(nameof(Density), Density);
        }
    }
}