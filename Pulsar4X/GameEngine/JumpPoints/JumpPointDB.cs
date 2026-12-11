using System.Collections.Generic;
using Newtonsoft.Json;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;

namespace Pulsar4X.JumpPoints
{
    /// <summary>
    /// JumpPointDB defines a jump point
    /// </summary>
    public class JumpPointDB : BaseDataBlob
    {
        /// <summary>
        /// The Id of the entity that this jump point goes to
        /// </summary>
        public int DestinationId { get; internal set; }

        /// <summary>
        /// Determination if this jump point has a "gate" on it.
        /// </summary>
        /// <remarks>
        /// TODO: Gameplay Review
        /// We might want to use a TransitType enum, to allow different types of FTL using the same type of DB
        /// </remarks>
        public bool IsStabilized { get; internal set; }

        public HashSet<int> IsDiscovered { get; internal set; } = new HashSet<int>();

        /// <summary>
        /// The galaxy-graph id of the star this point leads to (negative for an anchored system), or null for a jump
        /// point from before the lazy galaxy. While <see cref="DestinationId"/> is 0 the point is a stub: the target's
        /// system is not built yet.
        /// </summary>
        public int? TargetStarId { get; internal set; }

        /// <summary>The grav anomaly (entity id, same system) whose survey reveals this point; 0 when not assigned.</summary>
        public int SurveyAnomalyId { get; internal set; }

        /// <summary>True for a lazy-galaxy point whose target system is not built yet.</summary>
        [JsonIgnore]
        public bool IsStub => DestinationId <= 0 && TargetStarId != null;

        public JumpPointDB() { }

        public JumpPointDB(int destinationId, bool isStabilized = false)
        {
            DestinationId = destinationId;
            IsStabilized = isStabilized;
        }

        public JumpPointDB(Entity destination, bool isStabilized = false)
            : this(destination.Id, isStabilized)
        {
        }

        public override object Clone()
        {
            return new JumpPointDB(DestinationId, IsStabilized) { TargetStarId = TargetStarId, SurveyAnomalyId = SurveyAnomalyId };
        }
    }
}
