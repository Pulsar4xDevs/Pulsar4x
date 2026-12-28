using Pulsar4X.Components;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Interfaces;

namespace GameEngine.People;

/// <summary>
/// How far a Flag Bridge can coordinate a fleet (docs/plans/bridge-levels-review.md): the Flag Deck control of the
/// <c>ship-command</c> template (Command Room). None is a plain Command Room.
/// </summary>
public enum FlagReach
{
    None = 0,
    Well = 1,
    System = 2,
    Sector = 3,
}

/// <summary>
/// A Flag Bridge: the seat of a Flag Officer, who unlocks fleet goals and hub-and-spoke logistics. The <c>ship-command</c>
/// template (Command Room) carries it; it does something only when the Flag Deck is rated. It does not captain the ship: that
/// takes a Captain seat (<see cref="OfficerSeatsAtb"/>), here or in another room.
/// </summary>
public class FlagBridgeAtb : IComponentDesignAttribute
{
    public FlagReach Reach { get; set; }
    public int ConsoleSpace { get; set; }

    public FlagBridgeAtb(double reach, double console)
    {
        int value = (int)reach;
        Reach = value <= 0 ? FlagReach.None : value >= 3 ? FlagReach.Sector : (FlagReach)value;
        ConsoleSpace = (int)console;
    }

    public void OnComponentInstallation(Entity parentEntity, ComponentInstance componentInstance)
    {
        if (Reach == FlagReach.None)
            return;
        if (!parentEntity.TryGetDataBlob<FlagBridgeDB>(out var db))
        {
            db = new FlagBridgeDB();
            parentEntity.SetDataBlob(db);
        }
        if (Reach > db.Rated)
            db.Rated = Reach;
    }

    /// <summary>The last Flag Bridge gone (refit, destroyed): the Flag Officer is unseated and free to be seated again.</summary>
    public void OnComponentUninstallation(Entity parentEntity, ComponentInstance componentInstance)
    {
        if (Reach == FlagReach.None || !parentEntity.TryGetDataBlob<FlagBridgeDB>(out var db))
            return;
        var left = FlagReach.None;
        if (parentEntity.TryGetDataBlob<ComponentInstancesDB>(out var instances))
            foreach (var part in instances.AllComponents.Values)
                if (part != componentInstance && part.Design != null
                    && part.Design.TryGetAttribute<FlagBridgeAtb>(out var other) && other.Reach > left)
                    left = other.Reach;
        db.Rated = left;
        if (left == FlagReach.None)
            FlagBridgeDB.Unseat(parentEntity, db);
    }

    public string AtbName() => nameof(FlagBridgeAtb);

    public string AtbDescription() => "Flag Bridge: seat of a Flag Officer, for fleet goals and logistics networks";
}
