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

        /// <summary>
        /// Template ids this template replaced, each with the inputs that make it reproduce a design of that old
        /// template (its defaults). Design JSON and start lists that name an old id get this template.
        /// </summary>
        public Dictionary<string, List<ComponentDesignBlueprint.Property>>? FormerIds { get; set; }

        /// <summary>
        /// Inputs this template no longer has and nothing replaced (e.g. the missile launcher's old "Max Mass").
        /// Design JSON that still sets one loads without it.
        /// </summary>
        public List<string>? RetiredPropertyNames { get; set; }

        /// <summary>The template among <paramref name="templates"/> that lists <paramref name="id"/> as a former id, or null.</summary>
        public static ComponentTemplateBlueprint? FindByFormerId(IEnumerable<ComponentTemplateBlueprint> templates, string id)
        {
            foreach (var template in templates)
            {
                if (template.FormerIds != null && template.FormerIds.ContainsKey(id))
                    return template;
            }
            return null;
        }
    }
}