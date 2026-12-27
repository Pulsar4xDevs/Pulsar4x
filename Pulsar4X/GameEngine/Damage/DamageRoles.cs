using System.Collections.Generic;
using GameEngine.People;
using Pulsar4X.Components;
using Pulsar4X.Damage.Abstractions;
using Pulsar4X.Energy;
using Pulsar4X.JumpPoints;
using Pulsar4X.Modding;
using Pulsar4X.Movement;
using Pulsar4X.Sensors;
using Pulsar4X.Ships;
using Pulsar4X.Ships.Layout;
using Pulsar4X.Storage;
using Pulsar4X.Weapons;

namespace Pulsar4X.Damage;

/// <summary>
/// What a component is to a damage engine (<see cref="ModuleRole"/>), read from its attributes. Beside
/// <see cref="ShipDesignLayout.CategoryOf"/>, which classifies for the layout; this one is finer (point defence, launchers, fire
/// control, magazines, batteries). See docs/plans/damagesim3d-full-integration.md §3.3.
/// </summary>
public static class DamageRoles
{
    /// <summary>The first role that matches (see <see cref="All"/>), or <see cref="ModuleRole.Other"/>.</summary>
    public static ModuleRole Of(ComponentDesign design)
    {
        var roles = All(design);
        return roles.Count > 0 ? roles[0] : ModuleRole.Other;
    }

    /// <summary>
    /// Every role that matches the component's attributes, each once, in this order: point defence, launcher, weapon (beam,
    /// generic or kinetic), fire control, sensor, bridge (admin space or officer slots), crew quarters, storage (ordnance store a
    /// magazine, fuel store a fuel tank, any other store cargo), reactor (power plant or energy generation), battery, engine
    /// (newtonian thrust), warp drive, jump drive, solar, hull section (structure).
    /// </summary>
    public static List<ModuleRole> All(ComponentDesign design)
    {
        var roles = new List<ModuleRole>();
        void Add(bool when, ModuleRole role)
        {
            if (when && !roles.Contains(role))
                roles.Add(role);
        }

        Add(design.HasAttribute<PointDefenceAtb>(), ModuleRole.PointDefence);
        Add(design.HasAttribute<MissileLauncherAtb>(), ModuleRole.Launcher);
        Add(design.HasAttribute<GenericBeamWeaponAtb>() || design.HasAttribute<GenericWeaponAtb>() || design.HasAttribute<KineticWeaponAtb>(),
            ModuleRole.Weapon);
        Add(design.HasAttribute<BeamFireControlAtbDB>(), ModuleRole.FireControl);
        Add(design.HasAttribute<SensorReceiverAtb>(), ModuleRole.Sensor);
        Add(ShipCrew.IsBridge(design) || design.HasAttribute<OfficerSlotsAtb>(), ModuleRole.Bridge);
        Add(design.HasAttribute<CrewQuartersAtb>(), ModuleRole.Crew);
        if (design.TryGetAttribute<CargoStorageAtb>(out var storage))
            Add(true, storage.StoreTypeID switch
            {
                ShipDesignLayout.OrdnanceStoreTypeId => ModuleRole.Magazine,
                ShipDesignLayout.FuelStoreTypeId => ModuleRole.FuelTank,
                _ => ModuleRole.Cargo,
            });
        Add(design.HasAttribute<PowerPlantAtb>() || design.HasAttribute<EnergyGenerationAtb>(), ModuleRole.Reactor);
        Add(design.HasAttribute<EnergyStoreAtb>(), ModuleRole.Battery);
        Add(design.HasAttribute<NewtonionThrustAtb>(), ModuleRole.Engine);
        Add(design.HasAttribute<WarpDriveAtb>(), ModuleRole.WarpDrive);
        Add(design.HasAttribute<JumpDriveAtb>(), ModuleRole.JumpDrive);
        Add(design.HasAttribute<EnergySolarGenerationAtb>(), ModuleRole.Solar);
        Add(design.HasAttribute<Pulsar4X.Ships.Hulls.HullSectionAtb>(), ModuleRole.Structure);
        return roles;
    }

    /// <summary>Where the module sits: the layout's own mount kind (<see cref="LayoutRules.ClassifyKind"/>, Auto worked out from the category).</summary>
    public static ModuleMount MountOf(ComponentDesign design, ModDataStore? data)
        => LayoutRules.ClassifyKind(ShipDesignLayout.SlotInput("", design, data)) switch
        {
            LayoutMountKind.Surface => ModuleMount.Surface,
            LayoutMountKind.External => ModuleMount.External,
            LayoutMountKind.Straddle => ModuleMount.Straddle,
            _ => ModuleMount.Internal,
        };
}
