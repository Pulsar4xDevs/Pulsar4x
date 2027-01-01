using Pulsar4X.Engine;

namespace Pulsar4X.Factions;

/// <summary>
/// The one rule for whether a faction knows another faction. Used by the diplomacy list
/// (<c>GameProjector.ProjectStances</c>) and by foreign hiring (<c>Recruitment.Knows</c>).
/// A faction knows another when it has stored a stance toward it, when either side has stored a grant
/// toward the other, or when it holds a sensor contact on something the other owns. A stance stored only
/// by the other side does not make them known.
/// </summary>
public static class FactionKnowledge
{
    /// <summary>Whether <paramref name="viewer"/> knows the faction with id <paramref name="otherFactionId"/>.</summary>
    public static bool KnowsFaction(Entity viewer, int otherFactionId)
    {
        if (viewer == null || otherFactionId == viewer.Id)
            return false;
        viewer.TryGetDataBlob<FactionInfoDB>(out var ours);
        Entity? other = null;
        viewer.Manager?.Game?.Factions.TryGetValue(otherFactionId, out other);
        FactionInfoDB? theirs = null;
        other?.TryGetDataBlob(out theirs);
        return KnowsFaction(viewer.Id, ours, otherFactionId, theirs);
    }

    /// <summary>Whether the faction <paramref name="viewerFactionId"/> knows <paramref name="otherFactionId"/>, from their faction records.</summary>
    public static bool KnowsFaction(int viewerFactionId, FactionInfoDB? ours, int otherFactionId, FactionInfoDB? theirs)
    {
        if (ours != null)
        {
            if (ours.Stances != null && ours.Stances.ContainsKey(otherFactionId))
                return true;
            if (ours.Grants != null && ours.Grants.ContainsKey(otherFactionId))
                return true;
            if (ours.SensorContacts != null)
            {
                foreach (var contact in ours.SensorContacts.Values)
                {
                    var target = contact?.ActualEntity;
                    if (target != null && target.IsValid && target.FactionOwnerID == otherFactionId)
                        return true;
                }
            }
        }
        // A stance the other side set toward us does not make them known (answer A1, 1 Jan 2027): it would give
        // away a faction we have never dealt with or seen. A grant from them still counts.
        if (theirs != null && theirs.Grants != null && theirs.Grants.ContainsKey(viewerFactionId))
            return true;
        return false;
    }
}
