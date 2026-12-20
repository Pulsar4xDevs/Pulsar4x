using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Pulsar4X.Api;

namespace Pulsar4X.Client
{
    public enum SurveyTreeNodeState
    {
        Done,
        InProgress,
        Available,
        Locked,
        NotApplicable,
    }

    public enum SurveyTreeEdgeKind
    {
        /// <summary>The source stage is not done, or the destination does not apply.</summary>
        Closed,
        /// <summary>The source is done and the destination can be started.</summary>
        Open,
        /// <summary>The destination is under way or finished.</summary>
        Travelled,
    }

    /// <summary>Colony-side facts the survey tree needs, which are not on <see cref="GeoSurveyView"/>.</summary>
    public readonly record struct SurveyTreeColony(
        bool IsColonizable,
        bool HasColony,
        bool HasInstalledInfrastructure,
        /// <summary>Ground survey station layers built on the colony ("crust", "mantle", "seabed").</summary>
        IReadOnlyList<string>? GroundSurveyStationLayers = null);

    public sealed record SurveyTreeNode(
        string Id,
        string Label,
        SurveyTreeNodeState State,
        float Fill,
        string Status,
        string Tooltip);

    public sealed record SurveyTreeEdge(
        string FromId,
        string ToId,
        SurveyTreeEdgeKind Kind);

    public sealed record SurveyTreeModel(
        IReadOnlyList<SurveyTreeNode> Nodes,
        IReadOnlyList<SurveyTreeEdge> Edges)
    {
        public SurveyTreeNode? Node(string id) => Nodes.FirstOrDefault(n => n.Id == id);
    }

    /// <summary>Stable ids for the nodes in <see cref="GeoSurveyUi.BuildTree"/>.</summary>
    public static class SurveyTreeIds
    {
        /// <summary>Kept for callers; the Unsurveyed stage is now the root node's unsurveyed state.</summary>
        public const string Unsurveyed = "unsurveyed";
        /// <summary>The root node: labelled "Unsurveyed" until the surface survey is done, then "Surface".</summary>
        public const string Surface = "surface";
        /// <summary>Founding a colony; sits between Surface and Infra on colonisable bodies.</summary>
        public const string Colonize = "colonize";
        public const string Crust = "crust";
        public const string Infra = "infra";
        public const string Seabed = "seabed";
        public const string Mantle = "mantle";
    }

    public static partial class GeoSurveyUi
    {
        /// <summary>
        /// The entity-tab survey graphic. One root node on the left reads "Unsurveyed" until the
        /// surface survey is done and "Surface" afterwards. From it, Crust forks up-right (ship
        /// survey, no colony needed). On colonisable bodies the lower branch runs Surface →
        /// Colonize → Infra → Mantle (and Seabed), because a colony must be founded before Infra.
        /// Infra is a gate, not a geological survey level — stations are built on an established
        /// colony. Colonize, Infra, Seabed and Mantle are left out of the tree (and have no
        /// connecting line) when they do not apply.
        /// </summary>
        public static SurveyTreeModel BuildTree(GeoSurveyView? view, SurveyTreeColony colony = default)
        {
            var surface = SurfaceNode(view);
            var crust = CrustNode(view);
            var colonize = ColonizeNode(view, colony);
            var infra = InfraNode(view, colony);
            var seabed = FacilityNode(view, DepositLayer.Seabed, SurveyTreeIds.Seabed, "Seabed",
                "No ocean", "This body has no ocean, so a seabed survey does not apply.",
                "a Seabed Survey Station", infra);
            var mantle = FacilityNode(view, DepositLayer.Mantle, SurveyTreeIds.Mantle, "Mantle",
                "No mantle", "This body has no mantle, so a mantle survey does not apply.",
                "a Mantle Survey Station", infra);

            var nodes = new List<SurveyTreeNode> { surface, crust };
            var edges = new List<SurveyTreeEdge>
            {
                Edge(surface, crust),
            };
            if (infra.State != SurveyTreeNodeState.NotApplicable)
            {
                nodes.Add(colonize);
                edges.Add(Edge(surface, colonize));
                // Ground crust survey (Crust Survey Station) comes from colony infrastructure.
                edges.Add(Edge(infra, crust));
                nodes.Add(infra);
                edges.Add(Edge(colonize, infra));
                if (seabed.State != SurveyTreeNodeState.NotApplicable)
                {
                    nodes.Add(seabed);
                    edges.Add(Edge(infra, seabed));
                }
                if (mantle.State != SurveyTreeNodeState.NotApplicable)
                {
                    nodes.Add(mantle);
                    edges.Add(Edge(infra, mantle));
                }
            }
            return new SurveyTreeModel(nodes, edges);
        }

        /// <summary>
        /// Colonize stage between Surface and Infra: locked until the surface survey is done,
        /// available (the card's Colonize button) once it is, done once the player has a colony.
        /// </summary>
        private static SurveyTreeNode ColonizeNode(GeoSurveyView? view, SurveyTreeColony colony)
        {
            if (colony.HasColony)
            {
                return new SurveyTreeNode(SurveyTreeIds.Colonize, "Colonized",
                    SurveyTreeNodeState.Done, 1f, "Colonized",
                    "Colonized\nYou have a colony on this body.");
            }
            if (!CanFoundColony(view))
            {
                return new SurveyTreeNode(SurveyTreeIds.Colonize, "Colonize",
                    SurveyTreeNodeState.Locked, 0f, "Locked",
                    "Colonize\nLocked\n\nScan this body with a passive sensor, or finish the Surface survey, before a colony can be founded.\n"
                    + SensorScanText(view));
            }
            return new SurveyTreeNode(SurveyTreeIds.Colonize, "Colonize",
                SurveyTreeNodeState.Available, 0f, "Available",
                "Colonize\nAvailable\n\nClick the Colonize button to found a colony on this body. A colony is needed before infrastructure and ground survey stations can be built here.");
        }

        private static SurveyTreeNode SurfaceNode(GeoSurveyView? view)
        {
            int level = EffectiveLevel(view);
            if (level >= ReconLevel)
            {
                return new SurveyTreeNode(SurveyTreeIds.Surface, "Surface",
                    SurveyTreeNodeState.Done, 1f, "Surveyed",
                    "Surface\nSurveyed\n\nGravity, temperature and atmosphere are known, along with approximate mineral amounts. A colony can be founded. A Crust Surveyor is needed for exact crust minerals.");
            }

            string stage = StageProgressText(view);
            string points = ShipPointsText(view);
            if (stage.Length > 0)
            {
                string tooltip = "Unsurveyed\nIn progress " + stage
                    + (points.Length > 0 ? "\n" + points : "")
                    + "\n\nSend a ship with a Surface Surveyor to finish this stage."
                    + "\n" + SensorScanText(view);
                return new SurveyTreeNode(SurveyTreeIds.Surface, "Unsurveyed",
                    SurveyTreeNodeState.InProgress, ShipFill(view), "In progress " + stage, tooltip);
            }

            return new SurveyTreeNode(SurveyTreeIds.Surface, "Unsurveyed",
                SurveyTreeNodeState.Available, 0f, "Available",
                "Unsurveyed\nNot surveyed\n\nNot started. Send a ship with geo-survey ability to scan this body. A surface survey reveals gravity, temperature and atmosphere, and approximate mineral amounts.\n\n"
                + SensorScanText(view)
                + (view != null && view.SensorScanned ? "\nA colony can be founded already; a survey adds the large deposits." : ""));
        }

        private static SurveyTreeNode CrustNode(GeoSurveyView? view)
        {
            int level = EffectiveLevel(view);
            if (level >= CrustLevel)
            {
                return new SurveyTreeNode(SurveyTreeIds.Crust, "Crust",
                    SurveyTreeNodeState.Done, 1f, "Surveyed",
                    "Crust\nSurveyed\nExact crust mineral amounts are known.");
            }

            if (level < ReconLevel)
            {
                return new SurveyTreeNode(SurveyTreeIds.Crust, "Crust",
                    SurveyTreeNodeState.Locked, 0f, "Locked",
                    "Crust\nLocked\n\nFinish the Surface survey first. Then send a ship with a Crust Surveyor, or later build a Crust Survey Station on a colony here, for exact crust minerals.");
            }

            if (IsCappedBelowCrust(view))
            {
                return new SurveyTreeNode(SurveyTreeIds.Crust, "Crust",
                    SurveyTreeNodeState.Locked, 0f, "Locked",
                    "Crust\nLocked\n\nShips are limited to the Surface survey until Crust Survey is researched and a Crust Surveyor is fitted.");
            }

            string stage = StageProgressText(view);
            string points = ShipPointsText(view);
            if (stage.Length > 0 && NeedsShipSurvey(view))
            {
                string tooltip = "Crust\nIn progress " + stage
                    + (points.Length > 0 ? "\n" + points : "")
                    + "\n\nA Crust Surveyor ship or a colony Crust Survey Station is scanning for exact crust minerals.";
                return new SurveyTreeNode(SurveyTreeIds.Crust, "Crust",
                    SurveyTreeNodeState.InProgress, ShipFill(view), "In progress " + stage, tooltip);
            }

            return new SurveyTreeNode(SurveyTreeIds.Crust, "Crust",
                SurveyTreeNodeState.Available, 0f, "Available",
                "Crust\nAvailable\n\nSend a ship with a Crust Surveyor, or build a Crust Survey Station on a colony on this body, for exact crust mineral amounts.");
        }

        private static SurveyTreeNode InfraNode(GeoSurveyView? view, SurveyTreeColony colony)
        {
            bool site = colony.IsColonizable || colony.HasColony;
            if (!site)
            {
                return new SurveyTreeNode(SurveyTreeIds.Infra, "Infra",
                    SurveyTreeNodeState.NotApplicable, 0f, "N/A",
                    "Infra\nN/A\n\nThis body cannot host a colony, so survey stations for mantle and seabed cannot be built here.");
            }

            if (colony.HasInstalledInfrastructure)
            {
                // Pie fill: infrastructure itself plus each applicable ground survey station type
                // whose layer is not yet surveyed (by ship, ground station or bought intel). A layer
                // already surveyed drops out, so no slice is left for a station no longer needed.
                var built = colony.GroundSurveyStationLayers ?? Array.Empty<string>();
                var layers = view?.Layers ?? Array.Empty<GeoSurveyLayerView>();
                bool mantleApplies = layers.Any(l => l.Layer == DepositLayer.Mantle);
                bool seabedApplies = layers.Any(l => l.Layer == DepositLayer.Seabed);
                bool mantleDone = layers.Any(l => l.Layer == DepositLayer.Mantle && l.IsComplete);
                bool seabedDone = layers.Any(l => l.Layer == DepositLayer.Seabed && l.IsComplete);
                var applicable = new List<(string Key, string Name, bool Surveyed)>
                {
                    ("crust", "Crust Survey Station", HasCrust(view)),
                };
                if (mantleApplies)
                    applicable.Add(("mantle", "Mantle Survey Station", mantleDone));
                if (seabedApplies)
                    applicable.Add(("seabed", "Seabed Survey Station", seabedDone));
                var pending = applicable.Where(x => !x.Surveyed).ToList();
                int have = pending.Count(x => built.Contains(x.Key));
                float fill = (1f + have) / (1f + pending.Count);
                var tip = new System.Text.StringBuilder("Infra\nInstalled");
                if (pending.Count > 0)
                {
                    tip.Append("\n\nGround survey stations for unsurveyed layers: " + have + " / " + pending.Count + " built.");
                    foreach (var x in pending)
                        tip.Append("\n" + (built.Contains(x.Key) ? "Built: " : "Missing: ") + x.Name);
                }
                var done = applicable.Where(x => x.Surveyed).Select(x => x.Name.Replace(" Survey Station", "")).ToList();
                if (done.Count > 0 && pending.Count > 0)
                    tip.Append("\nAlready surveyed: " + string.Join(", ", done));
                return new SurveyTreeNode(SurveyTreeIds.Infra, "Infra",
                    SurveyTreeNodeState.Done, fill, "Installed",
                    tip.ToString());
            }

            if (EffectiveLevel(view) < ReconLevel)
            {
                return new SurveyTreeNode(SurveyTreeIds.Infra, "Infra",
                    SurveyTreeNodeState.Locked, 0f, "Locked",
                    "Infra\nLocked\n\nFinish the Surface survey and found a colony first. Survey stations for mantle and seabed are built on an established colony.");
            }

            if (!colony.HasColony)
            {
                return new SurveyTreeNode(SurveyTreeIds.Infra, "Infra",
                    SurveyTreeNodeState.Locked, 0f, "Locked",
                    "Infra\nLocked\n\nFound a colony on this body first (Colonize). Survey stations for mantle and seabed are built on an established colony.");
            }

            string body = "Deliver infrastructure to this colony to bring it online. Once infrastructure is installed you can build Crust, Mantle and Seabed Survey Stations here.";
            return new SurveyTreeNode(SurveyTreeIds.Infra, "Infra",
                SurveyTreeNodeState.Available, 0f, "Available",
                "Infra\nAvailable\n\n" + body);
        }

        private static SurveyTreeNode FacilityNode(
            GeoSurveyView? view,
            DepositLayer layer,
            string id,
            string name,
            string absentStatus,
            string absentTooltip,
            string stationName,
            SurveyTreeNode infra)
        {
            var info = (view?.Layers ?? Array.Empty<GeoSurveyLayerView>())
                .FirstOrDefault(l => l.Layer == layer);
            if (info == null)
            {
                return new SurveyTreeNode(id, name,
                    SurveyTreeNodeState.NotApplicable, 0f, "N/A",
                    name + "\nN/A — " + absentStatus + "\n\n" + absentTooltip);
            }

            if (info.IsComplete)
            {
                return new SurveyTreeNode(id, name,
                    SurveyTreeNodeState.Done, 1f, "Surveyed",
                    name + "\nSurveyed\nExact " + name.ToLowerInvariant() + " mineral amounts are known.");
            }

            if (info.HasStarted && info.PercentComplete > 0)
            {
                string pct = Percent(info.PercentComplete);
                string points = PointsText(info.PointsCompleted, info.PointsRequired);
                string tooltip = name + "\nIn progress " + pct
                    + (points.Length > 0 ? "\n" + points : "")
                    + "\n\n" + stationName + " is surveying this layer.";
                float fill = (float)Math.Clamp(info.PercentComplete / 100.0, 0, 1);
                return new SurveyTreeNode(id, name,
                    SurveyTreeNodeState.InProgress, fill, "In progress " + pct, tooltip);
            }

            if (infra.State != SurveyTreeNodeState.Done)
            {
                return new SurveyTreeNode(id, name,
                    SurveyTreeNodeState.Locked, 0f, "Locked",
                    name + "\nLocked\n\nInstall colony infrastructure on a colony here first, then build " + stationName + " on that colony to survey this layer.");
            }

            return new SurveyTreeNode(id, name,
                SurveyTreeNodeState.Available, 0f, "Available",
                name + "\nAvailable\n\nBuild " + stationName + " on this colony to survey this layer.");
        }

        private static SurveyTreeEdge Edge(SurveyTreeNode from, SurveyTreeNode to)
        {
            SurveyTreeEdgeKind kind;
            if (to.State == SurveyTreeNodeState.NotApplicable
                || from.State == SurveyTreeNodeState.NotApplicable)
                kind = SurveyTreeEdgeKind.Closed;
            else if (to.State is SurveyTreeNodeState.Done or SurveyTreeNodeState.InProgress)
                kind = SurveyTreeEdgeKind.Travelled;
            else if (from.State == SurveyTreeNodeState.Done
                     && to.State is SurveyTreeNodeState.Available or SurveyTreeNodeState.Locked)
                kind = to.State == SurveyTreeNodeState.Available
                    ? SurveyTreeEdgeKind.Open
                    : SurveyTreeEdgeKind.Closed;
            else if (from.State == SurveyTreeNodeState.Done)
                kind = SurveyTreeEdgeKind.Open;
            else
                kind = SurveyTreeEdgeKind.Closed;
            return new SurveyTreeEdge(from.Id, to.Id, kind);
        }

        private static float ShipFill(GeoSurveyView? view)
        {
            if (view == null || !view.HasSurveyStarted) return 0f;
            return (float)Math.Clamp(view.PercentComplete / 100.0, 0, 1);
        }

        private static string ShipPointsText(GeoSurveyView? view)
        {
            if (view == null) return "";
            return PointsText(view.PointsCompleted, view.PointsRequired);
        }

        private static string PointsText(long completed, long required)
        {
            if (required <= 0) return "";
            return completed.ToString("N0", CultureInfo.InvariantCulture)
                + " / " + required.ToString("N0", CultureInfo.InvariantCulture) + " points";
        }
    }
}
