using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client
{
    /// <summary>
    /// The Mining &amp; Survey function: every body you mine or know deposits on, and how far each is surveyed, in one table by
    /// system; the selected body's mining and deposits beside it.
    /// </summary>
    public class MiningPanel : UniquePulsarGuiWindow<MiningPanel>
    {
        internal const string Title = "Mining & Survey";

        /// <summary>A body, with your colony on it when you have one.</summary>
        sealed record Site(string SystemId, string SystemName, EntitySnapshot Body, EntitySnapshot? Colony)
        {
            public string Name => Body.GetView<NameView>()?.Name ?? "?";
            public ColonyMiningView? Mining => Colony?.GetView<ColonyMiningView>();
            public MineralDepositsView? Deposits => Body.GetView<MineralDepositsView>();
            public GeoSurveyView? Survey => Body.GetView<GeoSurveyView>();
        }

        enum Show { All, Mined, Unmined, Unsurveyed }

        int? _bodyId;
        Show _show = Show.All;
        string _filter = "";

        private MiningPanel() { }

        internal static MiningPanel GetInstance()
        {
            if (_uiState.TryGetUniqueWindow<MiningPanel>(out var window))
                return window;
            return _uiState.AddUniqueWindow(new MiningPanel());
        }

        /// <summary>Open on a body, or on the body under a colony.</summary>
        internal void Open(int? bodyId)
        {
            if (bodyId is { } id)
                _bodyId = id;
            SetActive(true);
        }

        internal override void Display()
        {
            if (!IsActive) return;
            var galaxy = _uiState.GameClient?.Galaxy;
            if (galaxy == null) return;

            using (var w = Window.Scope(Title, ref IsActive))
            {
                if (!w.Visible) return;

                ImGui.SetNextItemWidth(Math.Min(200f, ImGui.GetContentRegionAvail().X * 0.35f));
                ImGui.InputTextWithHint("##mining-filter", "Filter bodies", ref _filter, 64);
                foreach (var (show, label) in new[] { (Show.All, "All"), (Show.Mined, "Mined"), (Show.Unmined, "Deposits, not mined"), (Show.Unsurveyed, "Not surveyed") })
                {
                    ImGui.SameLine();
                    if (ImGui.RadioButton(label + "##mining-show", _show == show))
                        _show = show;
                }

                var sites = Sites(galaxy).Where(Shows).ToList();
                if (sites.Count == 0)
                {
                    ImGui.TextDisabled("No body matches.");
                    return;
                }
                var selected = sites.FirstOrDefault(s => s.Body.Id == _bodyId || s.Colony?.Id == _bodyId) ?? sites[0];
                _bodyId = selected.Body.Id;

                var avail = ImGui.GetContentRegionAvail();
                bool sideBySide = avail.X >= 1000f;
                float rowsHeight = (sites.Count + 3) * ImGui.GetFrameHeightWithSpacing();
                var tableSize = sideBySide
                    ? new Vector2(avail.X * 0.45f, avail.Y)
                    : new Vector2(avail.X, Math.Clamp(rowsHeight, avail.Y * 0.15f, avail.Y * 0.4f));
                if (ImGui.BeginChild("##mining-table", tableSize))
                    DisplayTable(sites);
                ImGui.EndChild();
                if (sideBySide)
                    ImGui.SameLine();
                if (ImGui.BeginChild("##mining-detail", new Vector2(0, 0), ImGuiChildFlags.Borders))
                    DisplayDetail(selected);
                ImGui.EndChild();
            }
        }

        private static List<Site> Sites(IClientGalaxy galaxy)
        {
            var list = new List<Site>();
            foreach (var summary in galaxy.KnownSystems.OrderBy(s => s.Name))
            {
                var system = galaxy.GetSystem(summary.SystemId);
                if (system == null) continue;
                var colonies = system.Entities
                    .Where(e => e.Kind == BodyKind.Colony && e.Relation == OwnerRelation.Owned && e.GetView<ColonyView>()?.PlanetEntityId != null)
                    .ToDictionary(e => e.GetView<ColonyView>()!.PlanetEntityId!.Value, e => e);
                foreach (var body in system.Entities)
                {
                    if (body.Kind is not (BodyKind.Planet or BodyKind.DwarfPlanet or BodyKind.Moon or BodyKind.Asteroid or BodyKind.Comet))
                        continue;
                    colonies.TryGetValue(body.Id, out var colony);
                    bool known = body.GetView<MineralDepositsView>() is { Deposits.Count: > 0 } || colony?.GetView<ColonyMiningView>() != null;
                    bool surveyable = body.GetView<GeoSurveyView>() != null;
                    if (known || surveyable)
                        list.Add(new Site(summary.SystemId, summary.Name, body, colony));
                }
            }
            return list;
        }

        private bool Shows(Site site)
        {
            string filter = _filter.Trim();
            if (filter.Length > 0 && !site.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase))
                return false;
            return _show switch
            {
                Show.Mined => site.Mining is { NumberOfMines: > 0 },
                Show.Unmined => site.Mining is not { NumberOfMines: > 0 } && site.Deposits is { Deposits.Count: > 0 },
                Show.Unsurveyed => site.Survey is { IsSurveyComplete: false },
                _ => site.Mining != null || site.Deposits is { Deposits.Count: > 0 } || site.Survey is { HasSurveyStarted: true },
            };
        }

        private void DisplayTable(List<Site> sites)
        {
            var flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.ScrollY
                | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchProp;
            if (!ImGui.BeginTable("##mining", 4, flags))
                return;
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("Body", ImGuiTableColumnFlags.None, 0.3f);
            ImGui.TableSetupColumn("Mines", ImGuiTableColumnFlags.None, 0.14f);
            ImGui.TableSetupColumn("Output a year", ImGuiTableColumnFlags.None, 0.22f);
            ImGui.TableSetupColumn("Survey", ImGuiTableColumnFlags.None, 0.34f);
            ImGui.TableHeadersRow();
            bool manySystems = sites.Select(s => s.SystemId).Distinct().Count() > 1;
            string? system = null;
            foreach (var site in sites)
            {
                if (manySystems && site.SystemId != system)
                {
                    system = site.SystemId;
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.SeparatorText(site.SystemName);
                }
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                string label = site.Colony != null ? $"{site.Name} ({site.Colony.GetView<NameView>()?.Name})" : site.Name;
                if (ImGui.Selectable($"{label}##mining-{site.Body.Id}", site.Body.Id == _bodyId, ImGuiSelectableFlags.SpanAllColumns))
                    _bodyId = site.Body.Id;
                ImGui.TableNextColumn();
                if (site.Mining is { } mining)
                    ImGui.TextUnformatted(mining.NumberOfMines.ToString("N0"));
                ImGui.TableNextColumn();
                if (site.Mining is { } m && m.Minerals.Any(r => r.AnnualProduction > 0))
                    ImGui.TextUnformatted(Stringify.Quantity(m.Minerals.Sum(r => r.AnnualProduction)));
                ImGui.TableNextColumn();
                Finances.ColouredText(ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled], GeoSurveyUi.Summary(site.Survey));
            }
            ImGui.EndTable();
        }

        private static void DisplayDetail(Site site)
        {
            DisplayHelpers.Header(site.Colony != null ? $"{site.Name}: {site.Colony.GetView<NameView>()?.Name}" : site.Name);
            if (site.Mining is { } mining)
            {
                mining.Display(site.Survey);
                ImGui.Spacing();
            }
            if (site.Deposits is { } deposits)
            {
                ImGui.SeparatorText("Deposits");
                deposits.Display(site.Body.Id, site.Survey);
            }
            else if (site.Mining == null)
            {
                ImGui.TextWrapped(GeoSurveyUi.Summary(site.Survey));
                ImGui.TextDisabled("No deposits known here yet.");
            }
        }
    }
}
