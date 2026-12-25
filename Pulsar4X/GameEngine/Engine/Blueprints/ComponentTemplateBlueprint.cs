using System.Collections.Generic;
using Pulsar4X.DataStructures;

namespace Pulsar4X.Blueprints
{
    public class ComponentTemplateBlueprint : Blueprint
    {
        public string Name { get; set;}

        /// <summary>
        /// Description
        /// Mass
        /// Volume
        /// HTK
        /// CrewReq
        /// ResourceCost
        /// ResearchCost
        /// CreditCost
        /// BuildPointCost
        /// </summary>
        public Dictionary<string, string> Formulas { get; set;}
        public Dictionary<string, string> ResourceCost { get; set; }
        public string ComponentType { get; set; }
        public ComponentMountType MountType { get; set; }
        public string IndustryTypeID { get; set;}
        public string CargoTypeID { get; set;}
        public List<ComponentTemplatePropertyBlueprint> Properties { get; set; }

        /// <summary>Optional parametric shape for the damage engine; null uses <see cref="Pulsar4X.Ships.Shapes.ComponentShapes.Default"/>.</summary>
        public Pulsar4X.Ships.Shapes.ComponentShapeSpec? Shape { get; set; }

        /// <summary>Where other parts join this one on a ship built on hull mounts, as a hull mount template lists them; null uses
        /// a component's own ends (<see cref="Pulsar4X.Ships.Hulls.MountPoints.Of"/>).</summary>
        public List<Pulsar4X.Ships.Hulls.MountPointBlueprint>? MountPoints { get; set; }

        /// <summary>Optional main-thruster sound for an engine template (the client synthesizes it); null uses
        /// <see cref="Pulsar4X.Api.ThrusterSoundProfile.Default"/>, and a field left out of the block keeps its default.</summary>
        public Pulsar4X.Api.ThrusterSoundProfile? ThrusterSound { get; set; }

        /// <summary>
        /// Inputs this template no longer has and nothing replaced (e.g. the missile launcher's old "Max Mass").
        /// Design JSON that still sets one loads without it.
        /// </summary>
        public List<string>? RetiredPropertyNames { get; set; }
    }
}