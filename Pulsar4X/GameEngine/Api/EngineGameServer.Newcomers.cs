using System;
using System.Linq;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;

namespace Pulsar4X.Engine.Api
{
    /// <summary>Taking a new player into the running game (<see cref="NewcomerSpawner"/>).</summary>
    public sealed partial class EngineGameServer
    {
        /// <summary>Where newcomers start and with what. The server program sets it; not saved.</summary>
        public NewcomerSettings Newcomers { get; set; } = new();

        /// <summary>
        /// Founds a faction for a new player between two steps of the clock. Gives its id, or why not. The caller mints its token
        /// (<see cref="NetworkGameHost.AddNewcomer"/>); no other player is told.
        /// </summary>
        public (int? FactionId, string? Refusal) AddNewcomer(string? name)
        {
            if (NetworkGameHost.CleanPlayerName(name) is not { } clean) return (null, "Give the faction a name.");
            (int?, string?) result = default;
            _game.TimePulse.BetweenSteps(() =>
            {
                if (SmHoldsClock) result = (null, "The game is held for the space master just now. Try again later.");
                else if (_game.Factions.Values.Any(f => string.Equals(f.GetDefaultName(), clean, StringComparison.OrdinalIgnoreCase)))
                    result = (null, "That name is taken.");
                else if (_game.Factions.Keys.Count(_game.IsHumanFaction) >= Newcomers.MaxPlayers || _game.NextFactionMaskIndex >= Game.MaxFactions)
                    result = (null, "The game is full.");
                else
                {
                    try { result = (NewcomerSpawner.Spawn(_game, clean, Newcomers).Faction.Id, null); }
                    catch (InvalidOperationException e) { result = (null, e.Message); }
                }
            });
            return result;
        }
    }
}
