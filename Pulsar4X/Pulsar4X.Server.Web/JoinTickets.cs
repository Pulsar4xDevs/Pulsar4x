using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;

namespace Pulsar4X.Server.Web;

/// <summary>
/// One-time tickets for joining from the server's own machine. A ticket stands in for a faction's token in a single connect, so
/// the token itself is never shown, sent or typed. Each works once, for one faction, for <see cref="Lifetime"/> (or the lifetime
/// given: the host console's codes last longer, so they can be sent to someone).
/// </summary>
internal sealed class JoinTickets
{
    public const string Prefix = "ticket:";
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);

    private readonly Dictionary<string, (int FactionId, DateTime ExpiresUtc)> _open = new();
    private readonly TimeProvider _clock;

    public JoinTickets(TimeProvider clock) => _clock = clock;

    public string Issue(int factionId) => Issue(factionId, Lifetime);

    public string Issue(int factionId, TimeSpan lifetime)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var ticket = Prefix + Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        lock (_open)
        {
            foreach (var stale in _open.Where(kv => kv.Value.ExpiresUtc <= now).Select(kv => kv.Key).ToList()) _open.Remove(stale);
            _open[ticket] = (factionId, now + lifetime);
        }
        return ticket;
    }

    /// <summary>Uses the ticket up. True when it was open and made for this faction.</summary>
    public bool Redeem(string ticket, int factionId)
    {
        lock (_open)
            return _open.Remove(ticket, out var t) && t.FactionId == factionId && t.ExpiresUtc > _clock.GetUtcNow().UtcDateTime;
    }
}
