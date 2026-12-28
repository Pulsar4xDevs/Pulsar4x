using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using Pulsar4X.Colonies;
using Pulsar4X.Datablobs;
using Pulsar4X.Engine;
using Pulsar4X.Factions;
using Pulsar4X.Galaxy;
using Pulsar4X.Interfaces;
using Pulsar4X.Names;
using Pulsar4X.People;
using Pulsar4X.Ships;

namespace Pulsar4X.Playthrough;

/// <summary>A script value that names nothing, or more than one thing. The run stops with the candidates.</summary>
public sealed class ScriptLookupException : Exception
{
    public IReadOnlyList<string> Candidates { get; }
    public ScriptLookupException(string message, IReadOnlyList<string> candidates)
        : base(candidates.Count == 0 ? message : message + " Candidates: " + string.Join(", ", candidates.Take(80)) + (candidates.Count > 80 ? ", …" : ""))
        => Candidates = candidates;
}

/// <summary>
/// Resolves script names. A number is an entity id. A string matches the exact name, then the name ignoring case,
/// then a unique prefix (ignoring case); none or several matches throw <see cref="ScriptLookupException"/>.
/// Designs and techs match their id first, then their name, the same way.
/// </summary>
public sealed class NameResolver
{
    readonly Game _game;
    readonly Entity _faction;

    public NameResolver(Game game, Entity faction)
    {
        _game = game;
        _faction = faction;
    }

    FactionInfoDB Info => _faction.TryGetDataBlob<FactionInfoDB>(out var factionInfoDB) ? factionInfoDB : throw new KeyNotFoundException(nameof(FactionInfoDB));

    /// <summary>The first match of <paramref name="name"/> among named candidates, by the lookup rules.</summary>
    public static T Match<T>(string kind, string name, IEnumerable<(string Name, T Item, string Label)> candidates)
    {
        var all = candidates.Where(c => !string.IsNullOrEmpty(c.Name)).ToList();
        foreach (var rule in new Func<string, bool>[]
                 {
                     n => string.Equals(n, name, StringComparison.Ordinal),
                     n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase),
                     n => n.StartsWith(name, StringComparison.OrdinalIgnoreCase),
                 })
        {
            var hits = all.Where(c => rule(c.Name)).GroupBy(c => c.Item).Select(g => g.First()).ToList();
            if (hits.Count == 1)
                return hits[0].Item;
            if (hits.Count > 1)
                throw new ScriptLookupException($"'{name}' names more than one {kind}.", hits.Select(h => h.Label).ToList());
        }
        // Closest first (shares a word with the name, or is part of it), so the cut-off list still shows them.
        var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int Score(string n) => words.Count(w => n.Contains(w, StringComparison.OrdinalIgnoreCase))
            + (name.Contains(n, StringComparison.OrdinalIgnoreCase) ? 1 : 0);
        throw new ScriptLookupException($"No {kind} named '{name}'.", all
            .GroupBy(c => c.Label).Select(g => (Label: g.Key, Score: g.Max(c => Score(c.Name))))
            .OrderByDescending(c => c.Score).ThenBy(c => c.Label, StringComparer.Ordinal).Select(c => c.Label).ToList());
    }

    string NameOf(Entity entity)
        => entity.TryGetDataBlob<NameDB>(out var name) ? name.GetName(_faction.Id) : "";

    IEnumerable<Entity> AllEntities<T>() where T : BaseDataBlob
        => _game.Systems.SelectMany(s => s.GetAllEntitiesWithDataBlob<T>())
            .Concat(_game.GlobalManager.GetAllEntitiesWithDataBlob<T>())
            .GroupBy(e => e.Id).Select(g => g.First());

    Entity ById(string kind, JToken token, Func<Entity, bool> accepts)
    {
        int id = token.Value<int>();
        if (!_game.GlobalManager.TryGetGlobalEntityById(id, out var entity) || !accepts(entity))
            throw new ScriptLookupException($"No {kind} with entity id {id}.", Array.Empty<string>());
        return entity;
    }

    Entity Entity(string kind, JToken? token, IEnumerable<(string Name, Entity Item)> candidates, Func<Entity, bool> accepts)
    {
        if (token == null || token.Type == JTokenType.Null)
            throw new ScriptLookupException($"A {kind} is required.", Array.Empty<string>());
        if (token.Type == JTokenType.Integer)
            return ById(kind, token, accepts);
        string name = token.Value<string>() ?? "";
        return Match(kind, name, candidates.Select(c => (c.Name, c.Item, $"{c.Name} (#{c.Item.Id})")));
    }

    /// <summary>A colony of the faction, by its own name or its planet's name.</summary>
    public Entity Colony(JToken? token)
    {
        bool Owned(Entity e) => e.HasDataBlob<ColonyInfoDB>() && e.FactionOwnerID == _faction.Id;
        var colonies = AllEntities<ColonyInfoDB>().Where(Owned).ToList();
        var names = colonies.Select(c => (NameOf(c), c))
            .Concat(colonies.Select(c => (NameOf((c.TryGetDataBlob<ColonyInfoDB>(out var colonyInfoDB) ? colonyInfoDB : throw new KeyNotFoundException(nameof(ColonyInfoDB))).PlanetEntity), c)));
        return Entity("colony", token, names, Owned);
    }

    /// <summary>A ship of the faction.</summary>
    public Entity Ship(JToken? token)
    {
        bool Owned(Entity e) => e.HasDataBlob<ShipInfoDB>() && e.FactionOwnerID == _faction.Id;
        return Entity("ship", token, AllEntities<ShipInfoDB>().Where(Owned).Select(s => (NameOf(s), s)), Owned);
    }

    /// <summary>A star system body (planet, moon, asteroid…), in any system.</summary>
    public Entity Body(JToken? token)
    {
        static bool IsBody(Entity e) => e.HasDataBlob<SystemBodyInfoDB>();
        return Entity("body", token, AllEntities<SystemBodyInfoDB>().Select(b => (NameOf(b), b)), IsBody);
    }

    /// <summary>A person of the faction.</summary>
    public Entity Commander(JToken? token, Func<Entity, bool>? eligible = null)
    {
        bool Owned(Entity e) => e.HasDataBlob<CommanderDB>() && e.FactionOwnerID == _faction.Id && (eligible?.Invoke(e) ?? true);
        var people = AllEntities<CommanderDB>().Where(Owned)
            .Select(p => ((p.TryGetDataBlob<CommanderDB>(out var commanderDB) ? commanderDB : throw new KeyNotFoundException(nameof(CommanderDB))).Name ?? NameOf(p), p));
        return Entity("person", token, people, Owned);
    }

    /// <summary>A design the faction can build (<see cref="FactionInfoDB.IndustryDesigns"/>), by id then name.</summary>
    public IConstructableDesign Design(JToken? token)
    {
        string text = token?.Value<string>() ?? throw new ScriptLookupException("A design is required.", Array.Empty<string>());
        if (Info.IndustryDesigns.TryGetValue(text, out var byId) && byId != null)
            return byId;
        return Match("design", text, Info.IndustryDesigns.Values.Where(d => d != null)
            .Select(d => (d.Name, d, $"{d.Name} ({d.UniqueID})")));
    }

    /// <summary>A tech the faction can research now (<see cref="FactionDataStore.Techs"/>), by id then name. Returns the tech id.
    /// A locked tech stops the run: queuing one makes the engine throw (KeyNotFoundException in the translator).</summary>
    public string Tech(JToken? token)
    {
        string text = token?.Value<string>() ?? throw new ScriptLookupException("A tech is required.", Array.Empty<string>());
        var data = Info.Data;
        if (data.Techs.ContainsKey(text))
            return text;
        var lockedHit = data.LockedTechs.Values.FirstOrDefault(t => t.UniqueID == text || string.Equals(t.Name, text, StringComparison.OrdinalIgnoreCase));
        if (lockedHit != null)
            throw new ScriptLookupException($"Tech '{lockedHit.Name}' ({lockedHit.UniqueID}) is locked: research what unlocks it first.", Array.Empty<string>());
        return Match("tech", text, data.Techs.Values.Select(t => (t.Name, t.UniqueID, $"{t.Name} ({t.UniqueID})")));
    }

    /// <summary>A cargo item (mineral, material, other) or a buildable design, by id then name. Returns the id.</summary>
    public string Item(JToken? token)
    {
        string text = token?.Value<string>() ?? throw new ScriptLookupException("An item is required.", Array.Empty<string>());
        var goods = Info.Data.CargoGoods.GetAll().Values.ToList();
        if (goods.Any(g => g.UniqueID == text) || Info.IndustryDesigns.ContainsKey(text))
            return text;
        return Match("item", text, goods.Select(g => (g.Name, g.UniqueID, $"{g.Name} ({g.UniqueID})"))
            .Concat(Info.IndustryDesigns.Values.Where(d => d != null).Select(d => (d.Name, d.UniqueID, $"{d.Name} ({d.UniqueID})"))));
    }

    /// <summary>A candidate in the colony's recruitment pool: "first", a candidate id, or a name.</summary>
    public int Candidate(Entity colony, JToken? token)
    {
        var pool = colony.TryGetDataBlob<CandidatePoolDB>(out var db) ? db.Candidates.ToList() : new List<Candidate>();
        if (token == null || (token.Type == JTokenType.String && token.Value<string>() == "first"))
            return pool.Count > 0 ? pool[0].Id
                : throw new ScriptLookupException("The recruitment pool is empty" + (Recruitment.EmptyReason(colony) is { } why ? ": " + why : "."), Array.Empty<string>());
        if (token.Type == JTokenType.Integer)
            return pool.Any(c => c.Id == token.Value<int>()) ? token.Value<int>()
                : throw new ScriptLookupException($"No candidate {token.Value<int>()} in the pool.", pool.Select(c => $"{c.Name} (#{c.Id})").ToList());
        return Match("candidate", token.Value<string>()!, pool.Select(c => (c.Name, c.Id, $"{c.Name} (#{c.Id})")));
    }
}
