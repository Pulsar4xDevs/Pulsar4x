using Newtonsoft.Json;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.People;

namespace GameEngine.People;

/// <summary>
/// The flag seat of a ship or station that carries a Flag Bridge, a Command Room with a rated Flag Deck (docs/plans/bridge-levels-review.md).
/// <see cref="FlagOfficerID"/> is the Flag Officer (a second seat beside the ship's captain). <see cref="AutofillCaptains"/>
/// is the "Flag Officer fills captains" checkbox. <see cref="Rated"/> is the widest Flag Bridge mounted; it is read from the
/// parts when the entity has any, and only stands on its own for an entity with no parts (test ships).
/// </summary>
public class FlagBridgeDB : BaseDataBlob
{
    [JsonProperty] public int FlagOfficerID { get; set; } = -1;

    [JsonProperty] public bool AutofillCaptains { get; set; }

    [JsonProperty] public FlagReach Rated { get; set; } = FlagReach.None;

    /// <summary>For an entity with no Flag Bridge part (test ships): false is a disabled Flag Bridge. Parts use their own health.</summary>
    [JsonProperty] public bool Working { get; set; } = true;

    [JsonConstructor]
    public FlagBridgeDB() { }

    public FlagBridgeDB(FlagBridgeDB other)
    {
        FlagOfficerID = other.FlagOfficerID;
        AutofillCaptains = other.AutofillCaptains;
        Rated = other.Rated;
        Working = other.Working;
    }

    public override object Clone() => new FlagBridgeDB(this);

    /// <summary>Empties the flag seat; the officer is free to be seated again.</summary>
    public static void Unseat(Entity holder, FlagBridgeDB db)
    {
        int leaving = db.FlagOfficerID;
        db.FlagOfficerID = -1;
        if (leaving >= 0 && holder.Manager != null
            && holder.Manager.TryGetGlobalEntityById(leaving, out var officer)
            && officer.TryGetDataBlob<CommanderDB>(out var commander)
            && commander.AssignedTo == holder.Id)
            commander.AssignedTo = -1;
    }
}
