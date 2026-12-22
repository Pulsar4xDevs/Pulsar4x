using System.Linq;
using Pulsar4X.Api;
using System.Collections.Generic;
using Pulsar4X.Components;
using Pulsar4X.Modding;

namespace Pulsar4X.Movement
{
    /// <summary>The main-thruster sound of a ship design's components, for <see cref="ThrustView.Sound"/>.</summary>
    public static class ThrusterSound
    {
        /// <summary>
        /// The <c>ThrusterSound</c> profile of the engine template that gives the design the most thrust (exhaust velocity ×
        /// fuel rate × count) among <paramref name="components"/> (a ship design's), or <see cref="ThrusterSoundProfile.Default"/>
        /// when that template sets none, is not loaded, or there is no newtonian engine.
        /// </summary>
        public static ThrusterSoundProfile Of(IEnumerable<(ComponentDesign design, int count)> components, ModDataStore? data)
        {
            string? templateId = null;
            double most = -1;
            foreach (var (component, count) in components.ToArray())
            {
                if (!component.TryGetAttribute<NewtonionThrustAtb>(out var engine))
                    continue;
                double thrust = engine.ExhaustVelocity * engine.FuelBurnRate * count;
                if (thrust > most)
                {
                    most = thrust;
                    templateId = component.TemplateID;
                }
            }
            if (data != null && templateId != null && data.ComponentTemplates.TryGetValue(templateId, out var template))
                return template.ThrusterSound ?? ThrusterSoundProfile.Default;
            return ThrusterSoundProfile.Default;
        }
    }
}
