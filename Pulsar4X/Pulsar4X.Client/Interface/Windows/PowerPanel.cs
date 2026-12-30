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
    /// The Power function (docs/design/ui-power-window.md): one line on whether anything is short, then the chosen colony or ship:
    /// how it stands in a sentence and a bar, what to do when it is short, what makes its power and what uses it. Drawn with <see cref="Kit"/>.
    /// </summary>
    public class PowerPanel : UniquePulsarGuiWindow<PowerPanel>
    {
        internal const string Title = "Power";

        /// <summary>A colony or ship that makes or uses power.</summary>
        sealed record Place(string SystemId, string SystemName, EntitySnapshot Entity, PowerPicture Power)
        {
            public string Name => Entity.GetView<NameView>()?.Name ?? "?";
            public bool Ship => Power.Ship;
        }

        int? _entityId;

        private PowerPanel() { }

        internal static PowerPanel GetInstance()
        {
            if (_uiState.WindowManager.TryGetUniqueWindow<PowerPanel>(out var window))
                return window;
            return _uiState.WindowManager.AddUniqueWindow(new PowerPanel());
        }

        internal void Open(int? entityId)
        {
            if (entityId is { } id)
                _entityId = id;
            SetActive(true);
        }

        internal override void Display()
        {
            if (!IsActive) return;
            var galaxy = _uiState.GameClient?.Galaxy;
            if (galaxy == null) return;

            ImGui.PushStyleColor(ImGuiCol.WindowBg, Kit.Canvas);
            using (var w = Window.Scope(Title, ref IsActive))
            {
                ImGui.PopStyleColor();
                if (!w.Visible) return;

                Kit.PushBody();
                ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(10, 10));
                ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, 10f);
                Content(galaxy);
                ImGui.PopStyleVar(2);
                Kit.PopFont();
            }
        }

        private void Content(IClientGalaxy galaxy)
        {
            var places = Places(galaxy);
            Kit.Title(Title, Kit.HeroPx);
            // The switcher says how many need you; when none does, say so, and where a new facility has the most room.
            if (places.Count > 0 && !places.Any(p => p.Power.NeedsYou))
            {
                var roomiest = places.Where(p => !p.Ship).OrderByDescending(p => p.Power.Spare_kW).FirstOrDefault();
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 6);
                Kit.Wrapped(PowerWords.AllWell(roomiest?.Name, roomiest?.Power.Spare_kW ?? 0), Kit.Muted, Kit.SmallPx + 1);
            }

            ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
            if (ImGui.BeginChild("##power-body", Vector2.Zero, ImGuiChildFlags.None, ImGuiWindowFlags.None))
            {
                if (places.Count == 0)
                    Kit.Empty("power-none", Kit.Glyph.Bolt, "Nothing of yours makes or uses power yet",
                        "A colony with facilities, or a ship with a power plant, shows here with what it makes and what it uses.");
                else
                    Body(galaxy, places);
                ImGui.Dummy(new Vector2(0, 8));
            }
            ImGui.EndChild();
            ImGui.PopStyleColor();
        }

        private void Body(IClientGalaxy galaxy, List<Place> places)
        {
            var selected = places.FirstOrDefault(p => p.Entity.Id == _entityId) ?? places[0];
            _entityId = selected.Entity.Id;

            // The places in the switcher, colonies then ships by name; the short ones need you, and the worst show as tiles.
            bool manySystems = places.Select(p => p.SystemId).Distinct().Count() > 1;
            var options = places.OrderBy(p => p.Ship).ThenBy(p => p.Name, StringComparer.CurrentCulture)
                .Select(p => Option(galaxy, p, manySystems)).ToList();
            if (PlaceSwitcher.Draw("power-place", options, selected.Entity.Id, out int chosen))
                _entityId = chosen;
            var worstFirst = places.Select(p => options.First(o => o.Id == p.Entity.Id)).ToList();
            if (PlaceSwitcher.Problems("power-place", "Short of power", worstFirst, selected.Entity.Id, out int picked))
                _entityId = picked;
            ImGui.Dummy(new Vector2(0, 2));
            selected = places.FirstOrDefault(p => p.Entity.Id == _entityId) ?? selected;
            Detail(selected);
        }

        private static PlaceOption Option(IClientGalaxy galaxy, Place place, bool manySystems)
        {
            var power = place.Power;
            return new PlaceOption(place.Entity.Id, place.Name, place.Ship ? "Ships" : "Colonies",
                PlaceSwitcher.Where(galaxy, place.SystemId, place.Entity, place.SystemName, manySystems), 0,
                power.NeedsYou ? PowerCards.Colour(power.State) : null,
                power.NeedsYou ? PowerWords.Note(power) : null,
                place.Ship ? Kit.Glyph.Rocket : Kit.Glyph.Globe);
        }

        private void Detail(Place place)
        {
            var power = place.Power;
            var colony = place.Entity.GetView<ColonyPowerView>();
            var ship = place.Entity.GetView<ShipPowerView>();
            var colour = PowerCards.Colour(power.State);

            // How it stands: name, state, the sentence and the bar, and what to do when it is short.
            if (Kit.BeginCard("power-hero", power.NeedsYou ? colour : null, padding: 16))
            {
                Kit.IconTile(place.Ship ? Kit.Glyph.Rocket : Kit.Glyph.Globe, Kit.Accent, 44);
                ImGui.SameLine(0, 14);
                ImGui.BeginGroup();
                Kit.Title(place.Name, Kit.TitlePx + 3);
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 6);
                Kit.Small($"{(place.Ship ? "Ship" : "Colony")} in {place.SystemName}");
                ImGui.EndGroup();
                ImGui.SameLine();
                string state = PowerWords.Short(power.State);
                Kit.RightAlign(Kit.Measure(state, Kit.SmallPx).X + 34);
                Kit.Pill(state, colour, glyph: power.State == PowerState.Enough ? Kit.Glyph.Check : power.NeedsYou ? Kit.Glyph.Warning : Kit.Glyph.Bolt);

                PowerCards.Overview(power, colony != null ? ColonyPowerDisplay.MeterTip(colony) : ship != null ? ShipPowerDisplay.MeterTip(ship) : "");
                bool fuel = power.EmptyFuel != null;
                if (PowerWords.Advice(power) is { } advice && Kit.Callout("power-advice", Kit.Glyph.Warning, colour, advice.Title, advice.Body,
                        place.Ship ? null : fuel ? "Open Stock" : "Open Production"))
                {
                    if (fuel)
                        StockPanel.GetInstance().Open(place.Entity.Id);
                    else
                        ProductionPanel.GetInstance().Open(place.Entity.Id, place.SystemId);
                }
            }
            Kit.EndCard();

            Action<GameCommand> submit = command => _uiState.GameClient?.SubmitCommandAsync(command);
            if (colony != null)
                ColonyPowerDisplay.Display(colony, place.Entity.Id, submit);
            else if (ship != null)
                ShipPowerDisplay.Display(ship, place.Entity.Id, submit);
        }

        /// <summary>Every colony and ship of the player's that makes or uses power, the worst off first, then by name.</summary>
        private static List<Place> Places(IClientGalaxy galaxy)
        {
            var list = new List<Place>();
            foreach (var summary in galaxy.KnownSystems)
            {
                var system = galaxy.GetSystem(summary.SystemId);
                if (system == null) continue;
                foreach (var e in system.Entities)
                {
                    if (e.Relation != OwnerRelation.Owned) continue;
                    var power = e.GetView<ColonyPowerView>() is { } colony ? PowerPicture.Of(colony)
                        : e.GetView<ShipPowerView>() is { } ship ? PowerPicture.Of(ship) : null;
                    if (power != null)
                        list.Add(new Place(summary.SystemId, summary.Name, e, power));
                }
            }
            return list.OrderByDescending(p => p.Power.NeedsYou).ThenByDescending(p => p.Power.State).ThenBy(p => p.Power.Share)
                .ThenBy(p => p.Name, StringComparer.CurrentCulture).ToList();
        }
    }
}
