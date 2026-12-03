namespace Pulsar4X.Api;

/// <summary>
/// What a faction's component and ship designer needs, projected for a remote client: only what the
/// faction has unlocked and its own designs. Nothing about other factions, contacts, grants, stances,
/// or the techs and templates it has not unlocked. The engine fills <see cref="Json"/> and the
/// client-side replica reads it; the designer then evaluates formulas locally from these inputs
/// (rule 2: send inputs, not per-input round trips).
/// </summary>
/// <param name="Version">Bumped when the payload shape changes; a client refuses one it doesn't know.</param>
/// <param name="Json">The engine's design objects as JSON (type-tagged, whitelisted on read).</param>
public sealed record DesignDataSnapshot(int Version, string Json)
{
    public const int CurrentVersion = 1;
}
