using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Pulsar4X.Naming
{
    /// <summary>
    /// A faction's auto-naming rules (<see cref="Pulsar4X.Factions.FactionInfoDB.NamingRules"/>), saved with
    /// <see cref="Pulsar4X.Api.SaveNamingRuleCommand"/>: one component rule for every template, optional per-template rules that
    /// replace it, and one ship rule. A rule is a token pattern; see <see cref="AutoNaming"/>.
    /// </summary>
    public class NamingRules
    {
        public const string DefaultComponentRule = "{Template} {Attr1} {Attr2} {Roman}";
        public const string DefaultShipRule = "{Role} {Tonnage} {Roman}";

        public string ComponentRule { get; set; } = DefaultComponentRule;
        public string ShipRule { get; set; } = DefaultShipRule;

        /// <summary>
        /// Built-in rules for templates whose default name needs more than the sliders: the mines pick their mineral from a
        /// dropdown, which {Attr1}/{Attr2} skip, so their default name puts the mineral after the template name. The ship parts
        /// likewise name a dropdown's choice, give a unitless slider its unit, or leave out a slider that says little.
        /// </summary>
        public static readonly IReadOnlyDictionary<string, string> BuiltInTemplateRules = new Dictionary<string, string>
        {
            ["dedicated-mine"] = DefaultMineRule,
            ["mantle-mine"] = DefaultMineRule,
            ["seabed-mine"] = DefaultMineRule,
            ["alcubierre-warp-drive"] = "{Template} {Attr1} {Roman}",
            ["steam-turbine-reactor"] = "{Template} {Attr1} {Roman}",
            ["conventional-engine"] = "{Template} {Fuel Type} {Attr1} {Roman}",
            ["general-cargo-hold"] = "{Template} {Storage Volume} m³ {Roman}",
            ["ordnance-cargo-hold"] = "{Template} {Rack Size} kg {Ejectable} {Roman}",
            ["crew-quarters"] = "{Template} {Berths}-berth {Roman}",
            ["passenger-hold"] = "{Template} {Berths}-berth {Roman}",
            ["cargo-Shuttlebay"] = "{Template} {Shuttle Count} {Shuttle Class} {Roman}",
            ["hull-body"] = "{Template} {Diameter} x {Length} {Roman}",
            ["hull-nose"] = "{Template} {Diameter} x {Length} {Roman}",
            ["ship-construction"] = "{Template} size {Size} {Roman}",
            ["ship-command"] = "{Template} {Seat 1} {Flag Deck} {Roman}",
            ["ship-command-hardened"] = "{Template} {Seat 1} {Flag Deck} {Roman}",
        };

        public const string DefaultMineRule = "{Template} {Mineral Type} {Attr1} {Roman}";

        /// <summary>Per-template rules by component template id; a template listed here ignores <see cref="ComponentRule"/>.</summary>
        public Dictionary<string, string> TemplateRules { get; set; } = new();

        /// <summary>
        /// The rule a design of this template is named by: its own rule, else the faction default. While the faction default is
        /// still the built-in component rule, a template with a built-in rule of its own (<see cref="BuiltInTemplateRules"/>) uses
        /// that; a faction that changed its default component rule names every template by it.
        /// </summary>
        public string ComponentRuleFor(string? templateId)
        {
            if (templateId != null && TemplateRules.TryGetValue(templateId, out var rule))
                return rule;
            if (templateId != null && ComponentRule == DefaultComponentRule
                && BuiltInTemplateRules.TryGetValue(templateId, out var builtIn))
                return builtIn;
            return ComponentRule;
        }

        /// <summary>Whether this template is named by a built-in rule of its own rather than the faction default.</summary>
        public bool UsesBuiltInTemplateRule(string? templateId)
            => templateId != null && !TemplateRules.ContainsKey(templateId) && ComponentRule == DefaultComponentRule
               && BuiltInTemplateRules.ContainsKey(templateId);

        public NamingRules Clone() => new()
        {
            ComponentRule = ComponentRule,
            ShipRule = ShipRule,
            TemplateRules = new Dictionary<string, string>(TemplateRules),
        };
    }

    /// <summary>One named value of a component design, already formatted for a name ("100 kW", "Iron").</summary>
    /// <param name="Name">The template's attribute name ("Storage Volume"), the token name.</param>
    /// <param name="Text">The formatted value; empty when it has none (an unticked checkbox).</param>
    /// <param name="IsSlider">A player-set number (a slider): these fill {Attr1} and {Attr2}, in template order.</param>
    public sealed record NameAttribute(string Name, string Text, bool IsSlider);

    /// <summary>What a component design's name can be made from.</summary>
    /// <param name="Body">The designer's "Preview at" body; empty when the template has no such picker.</param>
    /// <param name="Star">The star that body is previewed under; empty likewise.</param>
    public sealed record ComponentNameFacts(
        string TemplateId,
        string TemplateName,
        IReadOnlyList<NameAttribute> Attributes,
        double MassKg,
        double VolumeM3,
        double BuildPoints,
        string Body = "",
        string Star = "");

    /// <summary>What a ship design's name can be made from. <see cref="Role"/> and <see cref="Class"/> may be empty.</summary>
    public sealed record ShipNameFacts(string Role, string Class, double MassKg, double DeltaV, double BuildPoints);

    /// <summary>
    /// Token-based auto-naming for component and ship designs. A rule such as <c>{Template} {Attr1} {Attr2} {Roman}</c> has each
    /// <c>{Token}</c> replaced by a value; token names are matched without regard to case (and named attribute tokens also
    /// without regard to spaces). A token that is known but has no value vanishes with the separator next to it, so no double
    /// spaces, empty brackets or dangling dashes are left. An unknown token is left as typed (<c>{Powr}</c>), so a typo shows.
    /// <para>Versions: {Roman} and {Version} give I, II, III...; {Mark} gives "Mk I", "Mk II". The number is one more than the
    /// highest version among the existing names that the same rule gives for this design (the rest of the name equal, case
    /// ignored; an existing name with the version left off counts as version I); I when there is none. A number already taken
    /// is skipped, so the name is never a duplicate. A rule with no version token is not numbered. A name that would be only
    /// the numeral is empty.</para>
    /// </summary>
    public static class AutoNaming
    {
        public static readonly string[] ComponentTokens = { "Template", "Attr1", "Attr2", "Mass", "Volume", "Cost", "Body", "Star", "Roman", "Mark", "Version" };
        public static readonly string[] ShipTokens = { "Role", "Class", "Tonnage", "Speed", "DeltaV", "Cost", "Roman", "Mark", "Version" };

        // Stand-ins while rendering: an empty token, and the place a version numeral goes.
        const char EmptyMark = '\u0001';
        const char VersionMark = '\u0002';
        // What an empty token takes with it: spaces and the usual separators. Brackets are handled on their own; '.' is not one
        // (it ends abbreviations, "Mk.").
        const string Sep = @"[\s\-–—/|,:;·_+&]";
        const string TrimChars = " \t-–—/|,:;·_+&";
        static readonly Regex TokenRegex = new(@"\{([^{}]*)\}", RegexOptions.Compiled);
        static readonly Regex MergeEmpties = new($"{EmptyMark}{Sep}*{EmptyMark}", RegexOptions.Compiled);
        static readonly Regex EmptyBrackets = new($@"[(\[]{Sep}*{EmptyMark}{Sep}*[)\]]", RegexOptions.Compiled);
        static readonly Regex EmptyWithSeparators = new($"(?<l>{Sep}*){EmptyMark}(?<r>{Sep}*)", RegexOptions.Compiled);
        static readonly Regex Spaces = new(@"\s+", RegexOptions.Compiled);

        /// <summary>
        /// Replaces each token of <paramref name="pattern"/> by <paramref name="resolve"/>(token name): null for an unknown token
        /// (left as typed), empty for a known token with no value (removed cleanly).
        /// </summary>
        public static string Render(string? pattern, Func<string, string?> resolve)
        {
            if (string.IsNullOrEmpty(pattern))
                return "";
            string s = TokenRegex.Replace(pattern, m =>
            {
                string? value = resolve(m.Groups[1].Value.Trim());
                if (value == null)
                    return m.Value;
                value = value.Trim();
                return value.Length == 0 ? EmptyMark.ToString() : value;
            });
            return Collapse(s);
        }

        static string Collapse(string s)
        {
            if (s.IndexOf(EmptyMark) >= 0)
            {
                s = MergeAll(s);
                s = EmptyBrackets.Replace(s, EmptyMark.ToString());
                s = MergeAll(s);
                // Keep one of the two runs of separators either side: the one with punctuation in it, else a space.
                s = EmptyWithSeparators.Replace(s, m =>
                {
                    string l = m.Groups["l"].Value, r = m.Groups["r"].Value;
                    bool lPunct = l.Trim().Length > 0, rPunct = r.Trim().Length > 0;
                    if (lPunct && !rPunct)
                        return l;
                    if (rPunct)
                        return r;
                    return l.Length > 0 || r.Length > 0 ? " " : "";
                });
            }
            s = Spaces.Replace(s, " ");
            s = s.Replace("( ", "(").Replace(" )", ")").Replace("[ ", "[").Replace(" ]", "]");
            return s.Trim(TrimChars.ToCharArray());
        }

        static string MergeAll(string s)
        {
            string before;
            do
            {
                before = s;
                s = MergeEmpties.Replace(s, EmptyMark.ToString());
            } while (s != before);
            return s;
        }

        /// <summary>Token names compare without case; named attributes also without spaces ({StorageVolume}).</summary>
        static string Key(string token) => token.Trim().ToLowerInvariant();
        static string Squashed(string token) => Spaces.Replace(token, "").ToLowerInvariant();

        /// <summary>The name <paramref name="pattern"/> gives a component design, numbered against <paramref name="existingNames"/>.</summary>
        public static string ComponentName(string? pattern, ComponentNameFacts facts, IEnumerable<string> existingNames)
            => Versioned(pattern, version => token => ResolveComponent(token, facts, version), existingNames);

        /// <summary>The name <paramref name="pattern"/> gives a ship design, numbered against <paramref name="existingNames"/>.</summary>
        public static string ShipName(string? pattern, ShipNameFacts facts, IEnumerable<string> existingNames)
            => Versioned(pattern, version => token => ResolveShip(token, facts, version), existingNames);

        /// <summary>
        /// The value of a component token, with <paramref name="version"/> as the numeral for {Roman}/{Mark}/{Version}; null when
        /// the token is unknown. Generic tokens come first: a template attribute named "Mass" is reached as {Attr1}, not {Mass}.
        /// </summary>
        public static string? ResolveComponent(string token, ComponentNameFacts facts, string version)
        {
            switch (Key(token))
            {
                case "template": return facts.TemplateName;
                case "attr1": return Attr(facts, 0);
                case "attr2": return Attr(facts, 1);
                case "mass": return FormatQuantity(facts.MassKg, "kg");
                case "volume": return FormatQuantity(facts.VolumeM3, "m³");
                case "cost": return FormatPoints(facts.BuildPoints);
                case "body": return facts.Body;
                case "star": return facts.Star;
            }
            if (VersionToken(token, version) is { } numbered)
                return numbered;
            return NamedAttribute(facts, token)?.Text;
        }

        /// <summary>The value of a ship token (see <see cref="ResolveComponent"/>); null when the token is unknown.</summary>
        public static string? ResolveShip(string token, ShipNameFacts facts, string version)
        {
            switch (Key(token))
            {
                case "role": return facts.Role;
                case "class": return facts.Class;
                case "tonnage": return facts.MassKg > 0 ? FormatNumber(facts.MassKg / 1000) + " t" : "";
                case "speed":
                case "deltav":
                case "delta-v":
                case "dv": return facts.DeltaV > 0 ? FormatQuantity(facts.DeltaV, "m/s") : "";
                case "cost": return FormatPoints(facts.BuildPoints);
            }
            return VersionToken(token, version);
        }

        static string? VersionToken(string token, string version)
        {
            switch (Key(token))
            {
                case "roman":
                case "version": return version;
                case "mark":
                case "mk": return version.Length > 0 ? "Mk " + version : "";
            }
            return null;
        }

        /// <summary>{Attr1}/{Attr2}: the first two sliders in template order; a template with none uses its mass, then volume.</summary>
        static string Attr(ComponentNameFacts facts, int index)
        {
            var sliders = facts.Attributes.Where(a => a.IsSlider).ToList();
            if (sliders.Count > 0)
                return index < sliders.Count ? sliders[index].Text : "";
            return index == 0 ? FormatQuantity(facts.MassKg, "kg") : FormatQuantity(facts.VolumeM3, "m³");
        }

        /// <summary>The template's attribute a token names: same name ignoring case, else ignoring spaces too.</summary>
        public static NameAttribute? NamedAttribute(ComponentNameFacts facts, string token)
        {
            string key = Key(token);
            var exact = facts.Attributes.FirstOrDefault(a => Key(a.Name) == key);
            if (exact != null)
                return exact;
            string squashed = Squashed(token);
            return facts.Attributes.FirstOrDefault(a => Squashed(a.Name) == squashed);
        }

        /// <summary>The tokens offered as chips for this template's own attributes: one per attribute not hidden by a generic token.</summary>
        public static IReadOnlyList<string> NamedAttributeTokens(ComponentNameFacts facts)
        {
            var generic = new HashSet<string>(ComponentTokens.Select(Squashed));
            return facts.Attributes.Select(a => a.Name.Trim())
                .Where(n => n.Length > 0 && !generic.Contains(Squashed(n)))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>
        /// Renders the rule with the version numbering described on <see cref="AutoNaming"/>. <paramref name="resolverFor"/> gives
        /// the token resolver for a version numeral.
        /// </summary>
        static string Versioned(string? pattern, Func<string, Func<string, string?>> resolverFor, IEnumerable<string> existingNames)
        {
            string marked = Render(pattern, resolverFor(VersionMark.ToString()));
            if (marked.IndexOf(VersionMark) < 0)
                return marked;

            var existing = new HashSet<string>(existingNames.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()),
                StringComparer.OrdinalIgnoreCase);
            string unnumbered = Render(pattern, resolverFor(""));
            // A version numeral on its own is no name (a ship with no parts yet).
            if (unnumbered.Length == 0)
                return "";
            var match = new Regex("^" + Regex.Escape(marked).Replace(VersionMark.ToString(), @"(?<v>[IVXLCDM]+|\d+)") + "$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            int highest = 0;
            foreach (var name in existing)
            {
                if (string.Equals(name, unnumbered, StringComparison.OrdinalIgnoreCase))
                    highest = Math.Max(highest, 1);
                var m = match.Match(name);
                if (m.Success && ParseVersion(m.Groups["v"].Value) is int v)
                    highest = Math.Max(highest, v);
            }
            int next = highest + 1;
            string result = marked.Replace(VersionMark.ToString(), ToRoman(next));
            while (existing.Contains(result))
            {
                next++;
                result = marked.Replace(VersionMark.ToString(), ToRoman(next));
            }
            return result;
        }

        static int? ParseVersion(string text)
        {
            if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int n))
                return n > 0 ? n : null;
            return FromRoman(text);
        }

        static readonly (int Value, string Numeral)[] RomanTable =
        {
            (1000, "M"), (900, "CM"), (500, "D"), (400, "CD"), (100, "C"), (90, "XC"),
            (50, "L"), (40, "XL"), (10, "X"), (9, "IX"), (5, "V"), (4, "IV"), (1, "I"),
        };

        /// <summary>1 → I, 4 → IV, 14 → XIV. Numbers below 1 or above 3999 are written in digits.</summary>
        public static string ToRoman(int number)
        {
            if (number < 1 || number > 3999)
                return number.ToString(CultureInfo.InvariantCulture);
            var sb = new StringBuilder();
            foreach (var (value, numeral) in RomanTable)
            {
                while (number >= value)
                {
                    sb.Append(numeral);
                    number -= value;
                }
            }
            return sb.ToString();
        }

        /// <summary>A well-formed Roman numeral's value (any case); null for anything else ("IIII", "VX", "Iron").</summary>
        public static int? FromRoman(string text)
        {
            if (string.IsNullOrEmpty(text))
                return null;
            string upper = text.ToUpperInvariant();
            int total = 0, i = 0;
            foreach (var (value, numeral) in RomanTable)
            {
                while (i + numeral.Length <= upper.Length && string.CompareOrdinal(upper, i, numeral, 0, numeral.Length) == 0)
                {
                    total += value;
                    i += numeral.Length;
                }
            }
            if (i != upper.Length || total == 0 || ToRoman(total) != upper)
                return null;
            return total;
        }

        /// <summary>A number for a name: thousands separated, three significant figures or so (2,000; 12.5; 0.75).</summary>
        public static string FormatNumber(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
                return "";
            double abs = Math.Abs(value);
            string format = abs >= 100 ? "#,0" : abs >= 10 ? "#,0.#" : abs >= 1 ? "0.##" : "0.###";
            string text = value.ToString(format, CultureInfo.InvariantCulture);
            return text == "-0" ? "0" : text;
        }

        /// <summary>Build points ("1,200 BP"); empty for none.</summary>
        public static string FormatPoints(double points) => points > 0 ? FormatNumber(points) + " BP" : "";

        // A bigger unit once a value reaches 1000 of the smaller.
        static readonly Dictionary<string, string> NextUnit = new()
        {
            ["kg"] = "t", ["W"] = "kW", ["kW"] = "MW", ["MW"] = "GW", ["GW"] = "TW", ["m"] = "km", ["J"] = "kJ", ["kJ"] = "MJ",
            ["MJ"] = "GJ", ["N"] = "kN", ["kN"] = "MN", ["m/s"] = "km/s",
        };

        static readonly Dictionary<string, string> UnitSpelling = new(StringComparer.OrdinalIgnoreCase)
        {
            ["unknown"] = "", ["m^2"] = "m²", ["m2"] = "m²", ["m^3"] = "m³", ["m3"] = "m³", ["percent"] = "%", ["degrees"] = "°",
            ["meters"] = "m", ["metres"] = "m", ["watt"] = "W", ["kj"] = "kJ", ["kw"] = "kW",
        };

        /// <summary>
        /// A value with its unit, tidied for a name: "100 kW", "2,000 t" (from 2,000,000 kg), "12.5 m³", "50%". Units the game
        /// writes loosely ("m^3", "KW", "percent") are spelt properly; a value of 1000 or more of kg, W, kW, m, J, N or m/s moves up
        /// to the next unit. An unknown unit is kept as written.
        /// </summary>
        public static string FormatQuantity(double value, string? unit)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
                return "";
            unit = (unit ?? "").Trim();
            if (UnitSpelling.TryGetValue(unit, out var spelt))
                unit = spelt;
            while (Math.Abs(value) >= 1000 && NextUnit.TryGetValue(unit, out var bigger))
            {
                value /= 1000;
                unit = bigger;
            }
            string number = FormatNumber(value);
            if (unit.Length == 0)
                return number;
            return unit is "%" or "°" ? number + unit : number + " " + unit;
        }
    }
}
