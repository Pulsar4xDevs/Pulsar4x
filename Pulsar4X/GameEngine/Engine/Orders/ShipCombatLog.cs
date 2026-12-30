using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Damage;
using Pulsar4X.Engine;
using Pulsar4X.Extensions;
using Pulsar4X.Weapons;

namespace GameEngine.Engine.Orders;

/// <summary>A weapon burst still being written into one log line (<see cref="ShipLogDB.Bursts"/>).</summary>
class ShipLogBurst
{
    public ShipLogEntry Entry = null!;
    public DateTime LastFired;
    public int Total;
}

/// <summary>
/// Combat lines in a ship's log: what the ship fired, what its missiles did (reported back to the launcher), and the
/// hits it took, with a link to the hit's replay when one was captured.
/// </summary>
static class ShipCombatLog
{
    /// <summary>A shot later than this after the last one of the same weapon at the same target starts a new line.</summary>
    internal static readonly TimeSpan BurstGap = TimeSpan.FromSeconds(60);

    /// <summary>
    /// <paramref name="count"/> missiles of <paramref name="designName"/> launched: "Fired 4 Hornet at MCRN Donnager."
    /// Launches of the same design at the same target within <see cref="BurstGap"/> add up on one line.
    /// </summary>
    public static void NoteMissilesFired(Entity shooter, Entity target, string designName, int count, DateTime at)
        => NoteFired(shooter, target, "missile:" + designName, LogCategory.WeaponsFire, count, at,
            (n, name) => $"Fired {n} {designName} at {name}.");

    /// <summary>
    /// A gun or beam fired <paramref name="shots"/> <paramref name="unit"/>s: "Fired Laser at MCRN Donnager: 5 pulses."
    /// Shots of the same weapon at the same target within <see cref="BurstGap"/> of the last add up on one line.
    /// </summary>
    public static void NoteWeaponFired(Entity shooter, Entity target, string weaponName, int shots, string unit, DateTime at)
        => NoteFired(shooter, target, "gun:" + weaponName, LogCategory.WeaponsFire, shots, at,
            (n, name) => $"Fired {weaponName} at {name}: {n} {unit}{(n == 1 ? "" : "s")}.");

    /// <summary>
    /// Writes a new line for a burst, or adds <paramref name="count"/> to the line of a burst still going (same key and
    /// target, the last shot no more than <see cref="BurstGap"/> ago, its line still in the book). The line keeps the
    /// time the burst began.
    /// </summary>
    static void NoteFired(Entity shooter, Entity target, string weaponKey, LogCategory category, int count, DateTime at, Func<int, string, string> text)
    {
        if (shooter == null || !shooter.IsValid || target == null || count < 1)
            return;
        var book = ShipLogBook.BookOf(shooter);
        string key = weaponKey + "|" + target.Id;
        string targetName = NameFor(target, shooter.FactionOwnerID, "an unknown target");

        if (book.Bursts.TryGetValue(key, out var burst) && at - burst.LastFired <= BurstGap && book.Entries.Contains(burst.Entry))
        {
            burst.Total += count;
            burst.LastFired = at;
            burst.Entry.Text = text(burst.Total, targetName);
            return;
        }

        // Bursts that have ended are dropped, so the table holds only what is firing now.
        foreach (var old in book.Bursts.Where(kv => at - kv.Value.LastFired > BurstGap).Select(kv => kv.Key).ToList())
            book.Bursts.Remove(old);

        var entry = new ShipLogEntry
        {
            At = at,
            Kind = ShipLogKind.Action,
            OtherEntityId = target.Id,
            Text = text(count, targetName),
            Category = category,
        };
        ShipLogBook.Add(shooter, book, entry);
        book.Bursts[key] = new ShipLogBurst { Entry = entry, LastFired = at, Total = count };
    }

    /// <summary>
    /// A missile (salvo entity) reports to the ship that launched it (<see cref="MissileGuidanceDB.LaunchedById"/>; for a
    /// submunition, the ship that launched the bus): "From Hornet x4 — hit MCRN Donnager: 2 components damaged."
    /// Nothing is written when the launcher is gone.
    /// </summary>
    public static void NoteMissileReport(Entity missile, string outcome, DateTime at)
    {
        if (missile?.Manager == null || !missile.TryGetDataBlob<MissileGuidanceDB>(out var db))
            return;
        if (!TryGetLauncher(missile, db.LaunchedById, out var launcher))
            return;
        // Two salvoes can report the same thing in turn, so a repeat of the last line is still written.
        string name = NameFor(missile, launcher.FactionOwnerID, "Missile");
        ShipLogBook.Add(launcher, ShipLogBook.BookOf(launcher), new ShipLogEntry
        {
            At = at,
            Kind = ShipLogKind.From,
            OtherEntityId = missile.Id,
            Text = "From " + name + " — " + outcome,
            Category = LogCategory.Outgoing,
        });
    }

    /// <summary>The <see cref="ShipLogEntry.Group"/> of a shoot-down line: the log folds a run of them into one row.</summary>
    public const string ShotDownGroup = "shot-down";

    /// <summary>
    /// <paramref name="defender"/>'s <paramref name="weapon"/> (a point defence mount, or an interceptor) shot down
    /// <paramref name="kills"/> missiles of <paramref name="missile"/>'s salvo, <paramref name="left"/> still flying. One
    /// line in the defender's log ("Shot down Hornet x4 from MCRN Donnager with CIWS Turret.") and one
    /// <see cref="EventType.MissileShotDown"/> event to its faction. The missile's launcher is named when the defender's
    /// faction owns it or holds a sensor contact on it.
    /// </summary>
    public static void NoteShotDown(Entity defender, string weapon, Entity missile, int kills, int left, DateTime at)
    {
        if (defender?.Manager == null || !defender.IsValid || missile == null || kills < 1)
            return;
        int faction = defender.FactionOwnerID;
        string name = NameFor(missile, faction, "a missile");
        if (missile.TryGetDataBlob<ProjectileInfoDB>(out var info)
            && missile.Manager != null && missile.Manager.TryGetGlobalEntityById(info.LaunchedBy, out var launcher) && launcher.IsValid
            && (launcher.FactionOwnerID == faction || defender.Manager.HasSensorContact(faction, launcher.Id)))
        {
            string from = NameFor(launcher, faction, "");
            if (from.Length > 0)
                name += " from " + from;
        }
        string what = left <= 0 && kills == 1 ? name : left <= 0 ? $"{kills} of {name}" : $"{kills} of {name} ({left} still flying)";
        string text = $"Shot down {what} with {weapon}.";
        ShipLogBook.Add(defender, ShipLogBook.BookOf(defender), new ShipLogEntry
        {
            At = at,
            Kind = ShipLogKind.Action,
            OtherEntityId = missile.Id,
            Text = text,
            Group = ShotDownGroup,
            Category = LogCategory.PointDefence,
        });
        defender.Manager.Game.Events.Publish(Pulsar4X.Events.Event.Create(Pulsar4X.Events.EventType.MissileShotDown, at,
            NameFor(defender, faction, "Point defence") + ": " + text, faction, defender.Manager.ManagerID, defender.Id));
    }

    static bool TryGetLauncher(Entity missile, int launchedById, out Entity launcher)
    {
        launcher = null!;
        if (launchedById < 0 || !missile.Manager.TryGetGlobalEntityById(launchedById, out var found) || found == null || !found.IsValid)
            return false;
        launcher = found;
        return true;
    }

    /// <summary>The name of <paramref name="target"/> as the launcher of <paramref name="missile"/> knows it.</summary>
    public static string TargetNameForLauncher(Entity missile, Entity target)
    {
        int faction = missile.TryGetDataBlob<MissileGuidanceDB>(out var db) && TryGetLauncher(missile, db.LaunchedById, out var launcher)
            ? launcher.FactionOwnerID
            : missile.FactionOwnerID;
        return NameFor(target, faction, "the target");
    }

    /// <summary>
    /// What a detonation did to one ship, as the missile reports it: "destroyed X.", "hit X (Proximity): 2 components
    /// damaged, 1 destroyed.", or for the target only "detonated (Timer) 120 m from X, no damage." Null when a
    /// bystander took nothing.
    /// </summary>
    public static string? DetonationOutcome(string targetName, string trigger, double missDistance_m, DamageApplication? applied, bool isTheTarget)
    {
        if (applied != null && applied.ShipDestroyed)
            return $"destroyed {targetName}.";
        if (applied != null && (applied.ComponentsDamaged > 0 || applied.ComponentsDestroyed > 0))
            return $"hit {targetName} ({trigger}): {DamageSummary(applied)}.";
        if (!isTheTarget)
            return null;
        if (applied != null)
            return $"hit {targetName} ({trigger}), no damage got through.";
        return $"detonated ({trigger}) {missDistance_m:0.#} m from {targetName}, no damage.";
    }

    /// <summary>
    /// A resolved batch of hits on <paramref name="ship"/>, in its own log: "Hit by Railgun from MCRN Donnager (4 impacts):
    /// 3 components damaged, 1 destroyed." It opens with <see cref="HitHeadline"/>. <paramref name="replaySequence"/> (or -1) links the line to the hit's replay.
    /// Nothing is written once the ship is gone.
    /// </summary>
    public static void NoteHitTaken(Entity ship, Entity? attacker, string source, int impacts, DamageApplication applied, long replaySequence, DateTime at)
    {
        if (ship == null || !ship.IsValid || applied.ShipDestroyed)
            return;
        string count = impacts == 1 ? "1 impact" : $"{impacts} impacts";
        string summary = applied.ComponentsDamaged > 0 || applied.ComponentsDestroyed > 0
            ? DamageSummary(applied)
            : "no damage got through";

        var book = ShipLogBook.BookOf(ship);
        ShipLogBook.Add(ship, book, new ShipLogEntry
        {
            At = at,
            Kind = ShipLogKind.Own,
            OtherEntityId = attacker?.Id ?? -1,
            Text = $"{HitHeadline(ship, attacker, source)} ({count}): {summary}.",
            ReplaySequence = replaySequence,
            Category = LogCategory.Incoming,
        });
    }

    /// <summary>
    /// What a fire or venting did to <paramref name="ship"/> between fights, in its own log: "Fire aboard: 2 components damaged."
    /// (<see cref="Pulsar4X.Damage.DamageService.BringUpToDate(Entity)"/>). Nothing is written when nothing was damaged or the ship is gone.
    /// </summary>
    public static void NoteFireDamage(Entity ship, DamageApplication applied, DateTime at)
    {
        if (ship == null || !ship.IsValid || applied.ShipDestroyed || (applied.ComponentsDamaged == 0 && applied.ComponentsDestroyed == 0))
            return;
        var book = ShipLogBook.BookOf(ship);
        ShipLogBook.Add(ship, book, new ShipLogEntry
        {
            At = at,
            Kind = ShipLogKind.Own,
            Text = $"Fire aboard: {DamageSummary(applied)}.",
            Category = LogCategory.Incoming,
        });
    }

    /// <summary>
    /// "Hit by Railgun from MCRN Donnager": what hit <paramref name="ship"/>, as its log line opens. The attacker is named when
    /// it is the ship's own faction or the ship's faction holds a sensor contact on it.
    /// </summary>
    public static string HitHeadline(Entity ship, Entity? attacker, string source)
    {
        string from = "";
        if (attacker != null && attacker.IsValid && attacker.Id != ship.Id
            && (attacker.FactionOwnerID == ship.FactionOwnerID || ship.Manager.HasSensorContact(ship.FactionOwnerID, attacker.Id)))
        {
            string name = NameFor(attacker, ship.FactionOwnerID, "");
            if (name.Length > 0)
                from = " from " + name;
        }
        return $"Hit by {source}{from}";
    }

    /// <summary>The weapon kind a batch of hits reads as, when the caller did not say: beam, kinetic rounds or blast.</summary>
    public static string SourceOf(IReadOnlyList<Pulsar4X.Damage.Abstractions.DamageEvent> events)
    {
        if (events.Any(e => e is Pulsar4X.Damage.Abstractions.BlastHit))
            return "a blast";
        if (events.All(e => e is Pulsar4X.Damage.Abstractions.InsideDetonation))
            return "a charge set off inside";
        if (events.All(e => e is Pulsar4X.Damage.Abstractions.BeamHit))
            return "a beam";
        if (events.All(e => e is Pulsar4X.Damage.Abstractions.KineticHit))
            return "kinetic rounds";
        return "weapons fire";
    }

    /// <summary>"3 components damaged, 1 destroyed" (destroyed only when there were any).</summary>
    static string DamageSummary(DamageApplication applied)
    {
        string text = applied.ComponentsDamaged == 1 ? "1 component damaged" : $"{applied.ComponentsDamaged} components damaged";
        if (applied.ComponentsDestroyed > 0)
            text += $", {applied.ComponentsDestroyed} destroyed";
        foreach (var magazine in applied.CookOffs ?? Array.Empty<Pulsar4X.Damage.MagazineCookOffResult>())
            text += magazine.Ejected
                ? $"; {magazine.Name} ejected with its load ({magazine.OrdnanceLost} lost)"
                : magazine.TntKg > 0
                    ? $"; {magazine.Name} cooked off ({magazine.TntKg:0} kg TNT, {magazine.ComponentsDestroyed} more destroyed)"
                    : $"; {magazine.Name} lost with its load ({magazine.OrdnanceLost})";
        return text;
    }

    static string NameFor(Entity entity, int factionId, string fallback)
    {
        string name = entity.GetName(factionId);
        return string.IsNullOrWhiteSpace(name) || name == "Unknown" ? fallback : name;
    }
}
