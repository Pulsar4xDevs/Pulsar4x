using System;
using Newtonsoft.Json;
using Pulsar4X.Datablobs;

namespace Pulsar4X.Thrumbrood;

/// <summary>
/// On a creature that is in a fight (slice E): its presence runs the combat pass (<see cref="ThrumbroodCombatProcessor"/>) for it every
/// <see cref="ThrumbroodSettings.CombatPassFrequency"/>. It is added when the daily pass sends the creature hunting or guarding, when an
/// armed enemy comes near, or when the creature is hit, and taken off when the fight ends, so a system with no fight runs no pass.
/// </summary>
public class ThrumbroodCombatDB : BaseDataBlob
{
    /// <summary>When the fight began.</summary>
    public DateTime Since;

    [JsonConstructor]
    public ThrumbroodCombatDB() { }

    public ThrumbroodCombatDB(ThrumbroodCombatDB db)
    {
        Since = db.Since;
    }

    public override object Clone() => new ThrumbroodCombatDB(this);
}
