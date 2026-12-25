using GameEngine.People;
using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.DataStructures;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;

namespace Pulsar4X.Tests;

/// <summary>
/// Test colonies built by hand have no facilities, and a market or industry head needs a Market or Industry seat in a Colony Admin.
/// This gives them one with nothing else in it: no city-hall chair and no logistics.
/// </summary>
static class ColonyAdminTestKit
{
    /// <summary>Installs a Colony Admin with these seats, a Market and an Industry seat by default.</summary>
    public static ComponentInstance AddHeadSeats(Entity colony, params OfficerSeatRole[] roles)
    {
        var design = new ComponentDesign
        {
            UniqueID = "test-head-seats",
            Name = "Test Colony Admin",
            TemplateID = "admin-complex",
            TemplateName = "Colony Admin",
            CargoTypeID = "general-storage",
            MassPerUnit = 1000,
            VolumePerUnit = 10,
            ComponentMountType = ComponentMountType.PlanetInstallation,
        };
        design.AttributesByType[typeof(OfficerSeatsAtb)] =
            new OfficerSeatsAtb(roles.Length > 0 ? roles : new[] { OfficerSeatRole.Market, OfficerSeatRole.Industry });
        if (!colony.TryGetDataBlob<ComponentInstancesDB>(out var instances))
            colony.SetDataBlob(instances = new ComponentInstancesDB());
        // Not Entity.AddComponent: its recalculation would find no infrastructure on the hand-built colony and slow its lines.
        var instance = new ComponentInstance(design) { ParentEntity = colony };
        instances.AddComponentInstance(instance);
        design.GetAttribute<OfficerSeatsAtb>().OnComponentInstallation(colony, instance);
        return instance;
    }
}
