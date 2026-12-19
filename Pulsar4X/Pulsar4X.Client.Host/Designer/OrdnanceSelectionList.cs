using System.Collections.Generic;
using Pulsar4X.Weapons;

namespace Pulsar4X.Client
{
    /// <summary>The rows of the launcher's ordnance combo in the component designer. No ImGui.</summary>
    public static class OrdnanceSelectionList
    {
        /// <summary>
        /// One name and one design per missile design, in the dictionary's order, so row <c>i</c> of the combo
        /// picks <c>Designs[i]</c>.
        /// </summary>
        public static (string[] Names, OrdnanceDesign[] Designs) Build(Dictionary<string, OrdnanceDesign> missileDesigns)
        {
            var names = new string[missileDesigns.Count];
            var designs = new OrdnanceDesign[missileDesigns.Count];
            int i = 0;
            foreach (var design in missileDesigns.Values)
            {
                names[i] = design.Name;
                designs[i] = design;
                i++;
            }
            return (names, designs);
        }
    }
}
