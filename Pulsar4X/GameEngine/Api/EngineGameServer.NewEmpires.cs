using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Pulsar4X.Api;
using Pulsar4X.Extensions;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;

namespace Pulsar4X.Engine.Api
{
    /// <summary>
    /// Empires that players found when they join (<see cref="NewEmpirePolicy"/>, saved with the game), and host-only. The empire gets
    /// the start the scenario gives its own players, in a system chosen by the policy's spawn mode. See
    /// docs/design/host-only-new-empires.md.
    /// </summary>
    public sealed partial class EngineGameServer
    {
        /// <summary>How many systems the host is offered for a request it is to place.</summary>
        public const int HostPlacementChoices = 6;

        /// <summary>Whether a host console is there to place an empire (<see cref="NewEmpireSpawn.Host"/>). Null or false: nobody
        /// is, and the request starts as Fresh at once. The server program sets it.</summary>
        public Func<bool>? HostConsoleOnline { get; set; }

        /// <summary>The saved rules for new empires, and host-only.</summary>
        public NewEmpirePolicy NewEmpirePolicy => _game.NewEmpires;

        /// <summary>The game has left its start date: the clock has run.</summary>
        public bool ClockHasStarted => _game.TimePulse.GameGlobalDateTime > _game.Settings.StartDateTime;

        private sealed class PendingRecord
        {
            public required PendingNewEmpire View;
            public required NewEmpireRequest Request;
            public required List<NewcomerSite> Sites;
            public readonly TaskCompletionSource<NewcomerSite?> Placed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        private readonly object _empireLock = new();
        private readonly Dictionary<string, PendingRecord> _pendingEmpires = new();

        /// <summary>Requests waiting for the host to place them, oldest first.</summary>
        public IReadOnlyList<PendingNewEmpire> PendingNewEmpires
        {
            get { lock (_empireLock) return _pendingEmpires.Values.Select(p => p.View).OrderBy(v => v.DeadlineUtc).ToList(); }
        }

        /// <summary>Replace the policy (the server program at start, or the host console). Refuses an invalid one.</summary>
        public string? SetNewEmpirePolicy(NewEmpirePolicy policy)
        {
            if (policy is null) return "No policy given.";
            if (policy.Validate() is { } why) return why;
            _game.NewEmpires = policy;
            return null;
        }

        /// <summary>Why a player may not found an empire now, or null when they may.</summary>
        public string? NewEmpireRefusal()
        {
            var policy = _game.NewEmpires;
            if (!policy.Enabled) return "This game does not take new empires.";
            if (!policy.AllowMidGame && ClockHasStarted) return "New empires may only start before the game's clock first runs.";
            if (_game.NextFactionMaskIndex >= Game.MaxFactions) return "The game has no room for another faction.";
            return null;
        }

        /// <summary>What the join screen offers: whether a new empire may start now, the playable species and the pre-made starts left.</summary>
        public NewEmpireOffer GetNewEmpireOffer()
        {
            var policy = _game.NewEmpires;
            var data = _game.StartingGameData;
            var species = data.Species.Values.Where(s => s.Playable).OrderBy(s => s.UniqueID == StartSpecies() ? 0 : 1).ThenBy(s => s.Name)
                .Select(s => new NewEmpireSpecies(s.UniqueID, s.Name)).ToList();
            var premades = new List<NewEmpireStartChoice>();
            if (policy.Spawn == NewEmpireSpawn.Premades)
                foreach (var start in _game.PremadeStarts.ToList())
                    if (_game.Systems.FirstOrDefault(s => s.ID == start.SystemId) is { } system)
                        premades.Add(new NewEmpireStartChoice(start.SystemId, system.NameDB?.DefaultName ?? start.SystemId));
            var refusal = NewEmpireRefusal();
            return new NewEmpireOffer(refusal == null, refusal, policy.Spawn, species, premades, policy.HostOnly);
        }

        /// <summary>
        /// Founds a player's empire, as the policy says (<see cref="NewEmpirePolicy"/>): checks the request, picks the system by the
        /// spawn mode, and founds the faction between two steps of the clock with the scenario's start. With
        /// <see cref="NewEmpireSpawn.Host"/> and a host console there, it waits until the host places it or
        /// <see cref="NewEmpirePolicy.HostTimeoutSeconds"/> runs out. The caller mints the token (<see cref="NetworkGameHost.StartNewEmpireAsync"/>).
        /// </summary>
        public async Task<(int? FactionId, string? Refusal, string? SystemName)> StartNewEmpireAsync(NewEmpireRequest? request)
        {
            if (request == null) return (null, "No request given.", null);
            if (NewEmpireRefusal() is { } closed) return (null, closed, null);
            if (CheckNewEmpire(request, out var name, out var abbreviation, out var settings) is { } bad) return (null, bad, null);
            var policy = _game.NewEmpires;

            NewcomerSite? placed = null;
            if (policy.Spawn == NewEmpireSpawn.Host && HostConsoleOnline?.Invoke() == true)
            {
                List<NewcomerSite> sites = new();
                _game.TimePulse.BetweenSteps(() => sites = NewcomerSpawner.FindSites(_game, settings, HostPlacementChoices));
                if (sites.Count > 0)
                {
                    var deadline = Clock.GetUtcNow().UtcDateTime.AddSeconds(policy.HostTimeoutSeconds);
                    var pending = new PendingRecord
                    {
                        Request = request, Sites = sites,
                        View = new PendingNewEmpire(Guid.NewGuid().ToString("N"), name, NetworkGameHost.CleanPlayerName(request.PlayerName),
                            settings.SpeciesId, deadline, sites.Select(s => new NewEmpireStartChoice(s.System.ID, SystemName(s.System))).ToList()),
                    };
                    lock (_empireLock) _pendingEmpires[pending.View.Id] = pending;
                    var timeout = Task.Delay(TimeSpan.FromSeconds(policy.HostTimeoutSeconds), Clock);
                    if (await Task.WhenAny(pending.Placed.Task, timeout).ConfigureAwait(false) == pending.Placed.Task)
                        placed = pending.Placed.Task.Result;
                    lock (_empireLock) _pendingEmpires.Remove(pending.View.Id);
                }
            }

            (int?, string?, string?) result = default;
            _game.TimePulse.BetweenSteps(() =>
            {
                // Checked again: the game may have moved on while the host was asked.
                if (SmHoldsClock) { result = (null, "The game is held for the space master just now. Try again later.", null); return; }
                if (NewEmpireRefusal() is { } late) { result = (null, late, null); return; }
                if (CheckNewEmpire(request, out _, out _, out _) is { } taken) { result = (null, taken, null); return; }
                try
                {
                    var (faction, system) = Found(request, name, abbreviation, settings, placed);
                    result = (faction.Id, null, SystemName(system));
                }
                catch (InvalidOperationException e) { result = (null, e.Message, null); }
            });
            return result;
        }

        /// <summary>The host places a waiting request in one of the systems it was offered, or with <paramref name="systemId"/> null
        /// lets the game choose (Fresh). Null when done, else why not.</summary>
        public string? AdminPlaceNewEmpire(string? requestId, string? systemId)
        {
            PendingRecord? pending;
            lock (_empireLock) _pendingEmpires.TryGetValue(requestId ?? "", out pending);
            if (pending == null) return "That request is no longer waiting.";
            NewcomerSite? site = null;
            if (systemId != null && (site = pending.Sites.FirstOrDefault(s => s.System.ID == systemId)) == null)
                return "That system was not one of those offered.";
            return pending.Placed.TrySetResult(site) ? null : "That request is no longer waiting.";
        }

        // Founds the faction at its start. Between steps.
        private (Entity Faction, StarSystem System) Found(NewEmpireRequest request, string name, string abbreviation, NewcomerSettings settings, NewcomerSite? placed)
        {
            var policy = _game.NewEmpires;
            if (!_game.StartingGameData.SystemBodies.TryGetValue(settings.HomeworldId, out var homeworld))
                throw new InvalidOperationException($"Unknown body '{settings.HomeworldId}'.");
            StarSystem system; Entity body;
            if (policy.Spawn == NewEmpireSpawn.Premades && TakePremade(request.PremadeSystemId) is { } premade)
                (system, body) = premade;
            else
            {
                // A placed system was free when offered; if somebody has since taken it, a fresh one.
                var site = placed != null && !IsTaken(placed.System) ? placed : NewcomerSpawner.FindSite(_game, settings);
                using (_game.EnterScope())
                    SystemBodyFactory.MakeHomeworld(_game, site.Body, homeworld);
                (system, body) = (site.System, site.Body);
            }
            var faction = GameSetup.AddHumanFaction(_game, name, abbreviation, settings.StartingFunds, settings.SpeciesId, settings.ColonyId,
                system, body, startingPeople: true);
            return (faction, system);
        }

        // The pre-made start asked for (or the first left), off the list. Null when none is left.
        private (StarSystem, Entity)? TakePremade(string? systemId)
        {
            var starts = _game.PremadeStarts;
            while (starts.Count > 0)
            {
                var start = systemId != null ? starts.FirstOrDefault(s => s.SystemId == systemId) ?? starts[0] : starts[0];
                starts.Remove(start);
                var system = _game.Systems.FirstOrDefault(s => s.ID == start.SystemId);
                if (system == null || IsTaken(system) || !system.TryGetEntityById(start.BodyId, out var body)) continue;
                return (system, body);
            }
            return null;
        }

        private bool IsTaken(StarSystem system)
            => system.GetAllEntitiesWithDataBlob<Pulsar4X.Movement.PositionDB>().Any(e => _game.Factions.ContainsKey(e.FactionOwnerID));

        // The request's name, abbreviation and start (the scenario's own players' start, with the species asked for), or why not.
        private string? CheckNewEmpire(NewEmpireRequest request, out string name, out string abbreviation, out NewcomerSettings settings)
        {
            name = abbreviation = "";
            settings = Newcomers;
            if (NetworkGameHost.CleanPlayerName(request.Name) is not { } clean) return "Give the empire a name.";
            if (request.Name.Trim().Length > NewEmpirePolicy.MaxNameLength) return $"The name may be at most {NewEmpirePolicy.MaxNameLength} characters.";
            name = clean;
            string wanted = name;
            if (_game.Factions.Values.Any(f => string.Equals(f.GetDefaultName(), wanted, StringComparison.OrdinalIgnoreCase)))
                return "That name is taken.";
            abbreviation = string.IsNullOrWhiteSpace(request.Abbreviation)
                ? new string(name.Where(char.IsLetter).Take(3).ToArray()).ToUpperInvariant()
                : request.Abbreviation.Trim().ToUpperInvariant();
            if (abbreviation.Length > NewEmpirePolicy.MaxAbbreviationLength || !abbreviation.All(char.IsLetterOrDigit))
                return $"The abbreviation must be up to {NewEmpirePolicy.MaxAbbreviationLength} letters or digits.";
            string speciesId = string.IsNullOrWhiteSpace(request.SpeciesId) ? StartSpecies() : request.SpeciesId;
            if (!_game.StartingGameData.Species.TryGetValue(speciesId, out var species) || !species.Playable) return "That species cannot be played.";
            var start = _game.StartingGameData.ScenarioDefaultStart;
            string colonyId = start?.Colony is { Length: > 0 } c && _game.StartingGameData.Colonies.ContainsKey(c) ? c : Newcomers.ColonyId;
            settings = Newcomers with { SpeciesId = speciesId, ColonyId = colonyId, StartingFunds = start?.StartingFunds ?? Newcomers.StartingFunds };
            return null;
        }

        // The species the scenario's own players start as.
        private string StartSpecies()
            => _game.StartingGameData.ScenarioDefaultStart?.Species is { Length: > 0 } s && _game.StartingGameData.Species.ContainsKey(s) ? s : Newcomers.SpeciesId;

        private static string SystemName(StarSystem system) => system.NameDB?.DefaultName ?? system.ID;
    }
}
