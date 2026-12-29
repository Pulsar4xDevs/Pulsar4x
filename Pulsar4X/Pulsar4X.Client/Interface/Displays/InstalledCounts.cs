using System;
using System.Collections.Generic;
using System.Linq;
using Pulsar4X.Api;

namespace Pulsar4X.Client
{
    /// <summary>How many of each design are installed at one place, and how many of the other designs made from the same template.</summary>
    public sealed class InstalledCounts
    {
        readonly Dictionary<string, InstallationGroup> _byDesign = new(StringComparer.Ordinal);
        readonly Dictionary<string, List<InstallationGroup>> _byTemplate = new(StringComparer.Ordinal);
        readonly IReadOnlyDictionary<string, ComponentDesignSummary> _designs;

        static ComponentDesignsSnapshot? _indexed;
        static Dictionary<string, ComponentDesignSummary> _index = new(StringComparer.Ordinal);

        /// <summary>The place counted.</summary>
        public string PlaceName { get; }

        public InstalledCounts(InstallationsView? installations, ComponentDesignsSnapshot? designs, string placeName = "")
        {
            PlaceName = placeName;
            _designs = Index(designs);
            if (installations == null)
                return;
            foreach (var group in installations.Installations)
            {
                if (group.Count <= 0)
                    continue;
                _byDesign[group.DesignId] = group;
                string template = TemplateKey(group.DesignId, group.TemplateName);
                if (template.Length == 0)
                    continue;
                if (!_byTemplate.TryGetValue(template, out var list))
                    _byTemplate[template] = list = new List<InstallationGroup>();
                list.Add(group);
            }
        }

        static Dictionary<string, ComponentDesignSummary> Index(ComponentDesignsSnapshot? designs)
        {
            if (designs == null)
                return new Dictionary<string, ComponentDesignSummary>(StringComparer.Ordinal);
            if (!ReferenceEquals(designs, _indexed))
            {
                var index = new Dictionary<string, ComponentDesignSummary>(StringComparer.Ordinal);
                foreach (var d in designs.Designs)
                    index[d.Id] = d;
                _index = index;
                _indexed = designs;
            }
            return _index;
        }

        public static InstalledCounts At(EntitySnapshot entity, IClientGalaxy? galaxy)
            => new(entity.GetView<InstallationsView>(), galaxy?.ComponentDesigns, entity.GetView<NameView>()?.Name ?? "");

        /// <summary>The counts at an entity found by id in the known systems. Null when it is not there.</summary>
        public static InstalledCounts? At(int entityId, IClientGalaxy? galaxy)
        {
            if (galaxy == null || entityId == 0)
                return null;
            foreach (var summary in galaxy.KnownSystems)
                if (galaxy.GetSystem(summary.SystemId)?.GetEntity(entityId) is { } entity)
                    return At(entity, galaxy);
            return null;
        }

        /// <summary>A design that mounts on a colony.</summary>
        public static bool IsFacility(ConstructibleItemView design)
            => !design.IsShipDesign && !design.IsMaterial && design.MountFlags.HasFlag(ComponentMountFlags.PlanetInstallation);

        string TemplateKey(string designId, string templateName)
        {
            if (_designs.TryGetValue(designId, out var d) && d.TemplateId.Length > 0)
                return "id:" + d.TemplateId;
            return templateName.Length > 0 ? "name:" + templateName : "";
        }

        public int Count(string designId) => _byDesign.TryGetValue(designId, out var g) ? g.Count : 0;

        /// <summary>The other designs of the same template installed here.</summary>
        public IReadOnlyList<InstallationGroup> Others(string designId, string templateName = "")
        {
            string template = TemplateKey(designId, templateName);
            if (template.Length == 0 || !_byTemplate.TryGetValue(template, out var list))
                return Array.Empty<InstallationGroup>();
            return list.Where(g => g.DesignId != designId).OrderByDescending(g => g.Count).ThenBy(g => g.Name, StringComparer.CurrentCulture).ToList();
        }

        /// <summary>"3 installed".</summary>
        public string Text(string designId) => $"{Count(designId):N0} installed";

        /// <summary>The count with the place, and the other designs of its template there when there are any.</summary>
        public string Tip(string designId, string templateName = "")
        {
            string where = PlaceName.Length > 0 ? " at " + PlaceName : " here";
            string tip = $"{Count(designId):N0} of this design installed{where}.";
            string others = OthersText(designId, templateName);
            return others.Length > 0 ? tip + "\n" + others : tip;
        }

        /// <summary>"Also 4 of other Factory designs: Factory 500 (3), Factory 100 (1)." Empty when there are none.</summary>
        public string OthersText(string designId, string templateName = "")
        {
            var others = Others(designId, templateName);
            if (others.Count == 0)
                return "";
            if (templateName.Length == 0)
                templateName = _designs.TryGetValue(designId, out var d) ? d.TemplateName : others[0].TemplateName;
            int total = others.Sum(g => g.Count);
            const int most = 5;
            string names = string.Join(", ", others.Take(most).Select(g => $"{g.Name} ({g.Count:N0})"));
            if (others.Count > most)
                names += $" and {others.Count - most} more";
            string kind = templateName.Length > 0 ? templateName + " " : "";
            return $"Also {total:N0} of other {kind}designs: {names}.";
        }
    }
}
