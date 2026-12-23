using System;
using System.Collections.Generic;
using System.Linq;
using ImGuiNET;
using Pulsar4X.Client.Host;
using Pulsar4X.Client.Interface.Widgets;
using Pulsar4X.Names;
using Pulsar4X.Factions.Ai;

namespace Pulsar4X.Client
{
    /// <summary>
    /// Dev tools (AI faction goals Q8): a read-only look at every computer faction's brain, with its profile, pass count,
    /// next pass, commands sent and refused, faults, pass cost, goal weights from the last pass, and the recent decisions
    /// with the reason for each and any refusal's cause and fix. Nothing here changes the game.
    /// </summary>
    public class FactionAiWindow : UniquePulsarGuiWindow<FactionAiWindow>
    {
        int _selected = -1;

        private FactionAiWindow()
        {
            _flags = ImGuiWindowFlags.None;
        }

        internal static FactionAiWindow GetInstance()
        {
            if (_uiState.WindowManager.TryGetUniqueWindow<FactionAiWindow>(out var window))
                return window;

            return _uiState.WindowManager.AddUniqueWindow(new FactionAiWindow());
        }

        internal override void Display()
        {
            if (!IsActive)
                return;

            using (var w = Window.Scope("AI Factions", ref IsActive, _flags))
            {
                if (!w.Visible)
                    return;

                var game = GameLifecycle.Instance?.Game;
                if (game == null)
                {
                    ImGui.TextColored(Styles.DescriptiveColor, "No game running.");
                    return;
                }

                ImGui.Text($"Brain {(game.Settings.FactionAiEnabled ? "on" : "off")}, difficulty {game.Settings.FactionAiDifficulty}. "
                    + $"Pirates alive {PirateSpawner.Alive(game)}" + (PirateSpawner.LastRefusal.Length > 0 ? $", last roll: {PirateSpawner.LastRefusal}" : ""));

                // The simulation thread may be mid-pass: copy what is shown, and skip a frame if a list moved under us.
                List<(int Id, string Name, FactionAiDB Db)> brains;
                try
                {
                    brains = game.Factions.Values
                        .Where(f => f.IsValid && f.TryGetDataBlob<FactionAiDB>(out _))
                        .OrderBy(f => f.Id)
                        .Select(f => (f.Id, (f.TryGetDataBlob<NameDB>(out var nameDB) ? nameDB : throw new KeyNotFoundException(nameof(NameDB))).DefaultName, (FactionAiDB)(f.TryGetDataBlob<FactionAiDB>(out var factionAiDB) ? factionAiDB : throw new KeyNotFoundException(nameof(FactionAiDB))).Clone()))
                        .ToList();
                }
                catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
                {
                    return;
                }

                if (ImGui.BeginTable("faction-ai", 9, Styles.TableFlags))
                {
                    ImGui.TableSetupColumn("Faction");
                    ImGui.TableSetupColumn("Profile");
                    ImGui.TableSetupColumn("Passes");
                    ImGui.TableSetupColumn("Next pass");
                    ImGui.TableSetupColumn("Sent");
                    ImGui.TableSetupColumn("Refused");
                    ImGui.TableSetupColumn("Faults");
                    ImGui.TableSetupColumn("Avg ms");
                    ImGui.TableSetupColumn("Goal weights (last pass)");
                    ImGui.TableHeadersRow();
                    foreach (var (id, name, db) in brains)
                    {
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                        if (ImGui.Selectable(name + "##ai" + id, _selected == id, ImGuiSelectableFlags.SpanAllColumns))
                            _selected = id;
                        ImGui.TableNextColumn();
                        ImGui.Text(db.Kind.ToString());
                        ImGui.TableNextColumn();
                        ImGui.Text(db.Passes.ToString());
                        ImGui.TableNextColumn();
                        ImGui.Text(db.Kind == FactionAiProfileKind.Creature ? "-" : db.NextPass.ToString("yyyy-MM-dd"));
                        ImGui.TableNextColumn();
                        ImGui.Text(db.Issued.ToString());
                        ImGui.TableNextColumn();
                        ImGui.Text(db.Refused.ToString());
                        ImGui.TableNextColumn();
                        ImGui.Text(db.Faults.ToString());
                        ImGui.TableNextColumn();
                        ImGui.Text(db.Passes > 0 ? (db.TotalPassMicroseconds / db.Passes / 1000).ToString("0.00") : "-");
                        ImGui.TableNextColumn();
                        ImGui.Text(string.Join("  ", db.Weights.Where(kv => kv.Value > 0).OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key} {kv.Value:0.##}")));
                    }
                    ImGui.EndTable();
                }

                var chosen = brains.FirstOrDefault(b => b.Id == _selected);
                if (chosen.Db == null)
                {
                    ImGui.TextColored(Styles.DescriptiveColor, "Pick a faction to see its recent decisions.");
                    return;
                }

                ImGui.Separator();
                ImGui.Text($"{chosen.Name}: last {Math.Min(chosen.Db.Log.Count, FactionAiSettings.LogSize)} of {chosen.Db.TotalDecisions} decisions");
                if (ImGui.BeginTable("faction-ai-log", 6, Styles.TableFlags | ImGuiTableFlags.ScrollY, new System.Numerics.Vector2(0, 320)))
                {
                    ImGui.TableSetupScrollFreeze(0, 1);
                    ImGui.TableSetupColumn("Date");
                    ImGui.TableSetupColumn("Goal");
                    ImGui.TableSetupColumn("Action");
                    ImGui.TableSetupColumn("Target");
                    ImGui.TableSetupColumn("Reason");
                    ImGui.TableSetupColumn("Refused (cause and fix)");
                    ImGui.TableHeadersRow();
                    for (int i = chosen.Db.Log.Count - 1; i >= 0; i--)
                    {
                        var d = chosen.Db.Log[i];
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                        ImGui.Text(d.Date.ToString("yyyy-MM-dd"));
                        ImGui.TableNextColumn();
                        ImGui.Text(d.Goal.ToString());
                        ImGui.TableNextColumn();
                        ImGui.Text(d.Action);
                        ImGui.TableNextColumn();
                        ImGui.Text(d.TargetId >= 0 ? "#" + d.TargetId : "");
                        ImGui.TableNextColumn();
                        ImGui.TextWrapped(d.Reason);
                        ImGui.TableNextColumn();
                        if (!d.Accepted)
                            ImGui.TextColored(Styles.BadColor, d.Result);
                    }
                    ImGui.EndTable();
                }
            }
        }
    }
}
