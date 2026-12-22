using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;
using Pulsar4X.Blueprints;
using Pulsar4X.Engine;

namespace Pulsar4X.Modding
{
    /// <summary>
    /// Finds the cargo good, cargo type or industry type that plays an engine role (docs/plans/mod-data-coupling.md,
    /// step 5). A role is named by its <see cref="CoreIds"/> value ("food", "ship-assembly" …). The entry whose
    /// <c>Roles</c> lists it plays it, so a mod can rename basemod's <c>food</c> and tag the new id. With no tagged
    /// entry the role is played by the entry of that id, which is how basemod and saves made before roles read.
    /// </summary>
    public static class CoreRoles
    {
        /// <summary>The kinds a role can be tagged on.</summary>
        public static readonly IReadOnlyList<CoreIdKind> Kinds = new[] { CoreIdKind.CargoGood, CoreIdKind.CargoType, CoreIdKind.IndustryType };

        /// <summary>
        /// The id that plays <paramref name="role"/> in <paramref name="data"/>: the tagged entry (the lowest id if a
        /// broken mod tags two), else <paramref name="role"/> itself. Any id that is not a role comes back unchanged.
        /// </summary>
        public static string Id(ModDataStore? data, CoreIdKind kind, string role)
        {
            if (data == null || string.IsNullOrEmpty(role))
                return role;
            // Inside a lookup scope (one agent planning pass) each answer is worked out once: the market pass asks for
            // the food and water ids twice per policy row. Outside a scope every call scans, so a role edited in the
            // data (mods, tests) is always read fresh.
            var memo = _scopeMemo;
            (ModDataStore, CoreIdKind, string) key = (data, kind, role);
            if (memo != null && memo.TryGetValue(key, out var known))
                return known;
            string result = Scan(data, kind, role);
            memo?[key] = result;
            return result;
        }

        [ThreadStatic] static Dictionary<(ModDataStore Data, CoreIdKind Kind, string Role), string>? _scopeMemo;

        /// <summary>
        /// Remembers role lookups on this thread until the returned scope is disposed. Scopes nest; the outermost one
        /// starts and ends the memo. Only use it around code that does not change mod data.
        /// </summary>
        public static LookupScope BeginLookupScope() => new LookupScope(true);

        public readonly struct LookupScope : IDisposable
        {
            readonly bool _outer;
            internal LookupScope(bool enter)
            {
                _outer = enter && _scopeMemo == null;
                if (_outer)
                    _scopeMemo = new Dictionary<(ModDataStore, CoreIdKind, string), string>();
            }

            public void Dispose()
            {
                if (_outer)
                    _scopeMemo = null;
            }
        }

        static string Scan(ModDataStore data, CoreIdKind kind, string role)
        {
            string? tagged = null;
            foreach (var (id, roles, _) in Entries(data, kind))
            {
                if (roles != null && roles.Contains(role) && (tagged == null || string.CompareOrdinal(id, tagged) < 0))
                    tagged = id;
            }
            return tagged ?? role;
        }

        /// <summary>The id that plays <paramref name="role"/> in the game <paramref name="entity"/> belongs to.</summary>
        public static string Id(Entity? entity, CoreIdKind kind, string role)
            => Id(entity?.Manager?.Game?.StartingGameData, kind, role);

        /// <summary>The id that plays <paramref name="role"/> in <paramref name="game"/>.</summary>
        public static string Id(Game? game, CoreIdKind kind, string role)
            => Id(game?.StartingGameData, kind, role);

        /// <summary>
        /// One error for each entry that claims a role another entry of its kind already claims (the lowest id keeps
        /// it); the engine would use only one of them.
        /// </summary>
        public static List<ModLoadError> FindDuplicates(ModDataStore data)
        {
            var errors = new List<ModLoadError>();
            foreach (var kind in Kinds)
            {
                var claims = Entries(data, kind)
                    .SelectMany(e => (e.Roles ?? new List<string>()).Select(role => (Role: role, e.Id, e.Blueprint)))
                    .GroupBy(c => c.Role)
                    .OrderBy(g => g.Key, StringComparer.Ordinal);
                foreach (var claim in claims)
                {
                    var ordered = claim.OrderBy(c => c.Id, StringComparer.Ordinal).ToList();
                    foreach (var (role, id, blueprint) in ordered.Skip(1))
                        errors.Add(new ModLoadError(blueprint.ModNamespace, blueprint.JsonFileName, kind.ToString(), id,
                            $"Roles (also claimed by '{ordered[0].Id}')", role));
                }
            }
            return errors;
        }

        static IEnumerable<(string Id, List<string>? Roles, Blueprint Blueprint)> Entries(ModDataStore data, CoreIdKind kind)
        {
            switch (kind)
            {
                case CoreIdKind.CargoGood:
                    foreach (var (id, mineral) in data.Minerals)
                        yield return (id, mineral.Roles, mineral);
                    foreach (var (id, material) in data.ProcessedMaterials)
                        yield return (id, material.Roles, material);
                    break;
                case CoreIdKind.CargoType:
                    foreach (var (id, type) in data.CargoTypes)
                        yield return (id, type.Roles, type);
                    break;
                case CoreIdKind.IndustryType:
                    foreach (var (id, type) in data.IndustryTypes)
                        yield return (id, type.Roles, type);
                    break;
            }
        }
    }
}
