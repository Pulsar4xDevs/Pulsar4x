using System;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client
{
    /// <summary>
    /// A station's surface link (docs/plans/stations.md, slice 3): the switch, the colony below, what the way up and down cost, what
    /// they moved, and the goods with what the station keeps of each and sends down.
    /// </summary>
    public sealed class SurfaceLinkDisplay
    {
        readonly CommandRefusalNotice _notice = new();
        // The bound being typed, and its text so far.
        string? _editing;
        string _draft = "";

        internal void Display(EntitySnapshot station, SurfaceLinkView link, IClientSystem? system, GlobalUIState uiState)
        {
            void Submit(GameCommand command) => _notice.Watch(station.Id, uiState.GameClient?.SubmitCommandAsync(command));

            bool on = link.Enabled;
            if (Kit.Toggle("##surface-link", "Surface link", ref on))
                Submit(new SetSurfaceLinkCommand(station.Id, on));
            Kit.Tip("Trades cargo with your colony below by itself: up go the inputs of the station's jobs, down goes what its lines made. "
                    + "All of it burns the colony's launch fuel.");
            var (state, colour) = State(link);
            ImGui.SameLine(0, 10);
            Kit.Pill(state, colour);
            _notice.Draw(station.Id);
            if (link.ColonyId is not int colonyId)
            {
                Kit.Empty("link-none", Kit.Glyph.Globe, "No colony below", "The link works with a colony of yours on the body the station orbits.", height: 100);
                return;
            }
            Kit.Small($"with {link.ColonyName} · {link.FuelAvailable_kg / 1000:N0} t of {link.FuelName} for launches there", Kit.Muted);
            if (link.Enabled && link.UpBlocker != null)
                Kit.Wrapped("Up: " + link.UpBlocker, Kit.Danger, Kit.SmallPx + 1);
            if (link.Enabled && link.DownBlocker != null)
                Kit.Wrapped("Down: " + link.DownBlocker, Kit.Danger, Kit.SmallPx + 1);

            float avail = ImGui.GetContentRegionAvail().X;
            int columns = avail >= 760 ? 4 : 2;
            float w = (avail - (columns - 1) * 10) / columns;
            Kit.StatTile("link-up", "Up to the station", Rate(link.UpRate_kgs), $"{FuelPerTonne(link.UpFuelPerKg)} of {link.FuelName} a tonne",
                link.UpBlocker != null ? Kit.Danger : Kit.Faint, Kit.Glyph.Up, w);
            ImGui.SameLine(0, 10);
            Kit.StatTile("link-down", "Down to the colony", Rate(link.DownRate_kgs), $"{FuelPerTonne(link.DownFuelPerKg)} of {link.FuelName} a tonne",
                link.DownBlocker != null ? Kit.Danger : Kit.Faint, Kit.Glyph.Down, w);
            if (columns == 4) ImGui.SameLine(0, 10);
            DayTile("link-today", "Today", link.Today, w);
            ImGui.SameLine(0, 10);
            DayTile("link-yesterday", "Yesterday", link.Yesterday, w);

            Kit.Eyebrow("Goods");
            Kit.Small("Keep: bring up to this many. Send above: land what is over this. Blank: the link follows the station's jobs.", Kit.Faint);
            if (link.Goods.Count > 0 && ImGui.BeginTable("link-goods", 6, Styles.TableFlags))
            {
                ImGui.TableSetupColumn("Good", ImGuiTableColumnFlags.WidthStretch, 2.4f);
                foreach (var name in new[] { "Aboard", "Wanted", "At the colony", "Keep", "Send above" })
                    ImGui.TableSetupColumn(name, ImGuiTableColumnFlags.WidthStretch, 1f);
                ImGui.TableHeadersRow();
                foreach (var good in link.Goods)
                {
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(good.Name);
                    if (good.IsProduct)
                        Kit.Tip("Made here: what the station does not need goes down.");
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(good.Held.ToString("N0"));
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(good.Wanted > 0 ? good.Wanted.ToString("N0") : "-");
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(good.AtColony.ToString("N0"));
                    ImGui.TableNextColumn();
                    if (Bound("keep-" + station.Id + good.CargoId, good.Keep, out var keep))
                        Submit(Rule(station.Id, good.CargoId, keep, good.SendAbove));
                    ImGui.TableNextColumn();
                    if (Bound("above-" + station.Id + good.CargoId, good.SendAbove, out var above))
                        Submit(Rule(station.Id, good.CargoId, good.Keep, above));
                }
                ImGui.EndTable();
            }

            // A good that is not on the list yet: any the colony has in store.
            var stock = system?.GetEntity(colonyId)?.GetView<CargoStorageView>()?.Stores.SelectMany(s => s.Items)
                .Where(i => i.CargoId.Length > 0 && link.Goods.All(g => g.CargoId != i.CargoId))
                .DistinctBy(i => i.CargoId).OrderBy(i => i.Name, StringComparer.CurrentCulture).ToList();
            if (stock is not { Count: > 0 })
                return;
            ImGui.SetNextItemWidth(260f);
            if (ImGui.BeginCombo("##link-add", "Add a good to keep aboard"))
            {
                foreach (var item in stock)
                    if (ImGui.Selectable(item.Name + "##link-" + item.CargoId))
                        Submit(new SetStockRuleCommand(station.Id, item.CargoId, 0, null));
                ImGui.EndCombo();
            }
        }

        /// <summary>The link in a word or two, and its colour.</summary>
        public static (string Text, Vector4 Colour) State(SurfaceLinkView link)
        {
            if (!link.Enabled) return ("Off", Kit.Faint);
            if (link.ColonyId == null) return ("No colony below", Kit.Faint);
            if ((link.UpBlocker ?? link.DownBlocker) is { } blocker)
                return (blocker.Split(". ")[0].TrimEnd('.'), Kit.Danger);
            return ("Working", Kit.Success);
        }

        static GameCommand Rule(int stationId, string cargoId, long? keep, long? above)
            => keep == null && above == null ? new ClearStockRuleCommand(stationId, cargoId) : new SetStockRuleCommand(stationId, cargoId, keep, above);

        static string Rate(double kgs) => $"{kgs * 86.4:N0} t a day";

        static string FuelPerTonne(double perKg) => double.IsFinite(perKg) ? $"{perKg * 1000:N0} kg" : "no end";

        static void DayTile(string id, string label, SurfaceLinkDayView day, float width)
            => Kit.StatTile(id, label, $"{day.Lifted_kg / 1000:N0} t up, {day.Landed_kg / 1000:N0} t down", $"{day.Fuel_kg / 1000:N1} t of fuel burned",
                day.Lifted_kg + day.Landed_kg > 0 ? Kit.Success : Kit.Faint, Kit.Glyph.Clock, width);

        /// <summary>A bound to type a number in, blank for none. True when it was changed.</summary>
        bool Bound(string id, long? value, out long? next)
        {
            string text = _editing == id ? _draft : value?.ToString() ?? "";
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##" + id, "-", ref text, 12, ImGuiInputTextFlags.CharsDecimal);
            bool changed = ImGui.IsItemDeactivatedAfterEdit();
            if (ImGui.IsItemActive())
                (_editing, _draft) = (id, text);
            else if (_editing == id)
                _editing = null;
            next = long.TryParse(text, out long units) ? units : null;
            return changed;
        }
    }
}
