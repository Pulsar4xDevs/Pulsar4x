using System;
using System.Collections.Generic;
using System.Linq;
using ImGuiNET;
using Pulsar4X.Api;
using Vector2 = System.Numerics.Vector2;

namespace Pulsar4X.Client
{
    /// <summary>
    /// The ship window's Fire Control tab. Left: each fire control with its target, open/cease fire and its weapons
    /// (fire control assignment and loaded ordnance per weapon), then the weapons no fire control holds and the
    /// ordnance in the hold. Right: point defence and anti-missile settings (mount mode, targeting priority,
    /// interceptor doctrine, interceptors per incoming missile). Reads only <see cref="FireControlView"/>; every change
    /// goes out as a command through <c>submit</c>.
    /// </summary>
    public sealed class ShipFireControlDisplay
    {
        bool _showOwnAsTargets;

        static readonly string[] ModeLabels = { "Off", "Point defence", "Area defence", "Final defensive fire" };
        static readonly string[] ModeHelp =
        {
            "Mounts hold fire.",
            "Mounts fire at missiles aimed at this ship, at full range.",
            "Mounts fire at missiles aimed at this ship or any friendly ship.",
            "Mounts fire at missiles aimed at this ship, held to half range for a better hit chance.",
        };
        static readonly string[] PriorityLabels = { "Threat", "Largest", "Smallest", "Fastest", "Closest", "Furthest" };
        static readonly string[] DoctrineLabels = { "Hold", "Tight", "Free" };
        static readonly string[] DoctrineHelp =
        {
            "Interceptor launchers never fire on their own.",
            "Interceptors go for missiles aimed at this ship.",
            "Interceptors go for missiles aimed at this ship or any friendly ship.",
        };

        public void Display(IClientSystem? system, EntitySnapshot ship, FireControlView view, Action<GameCommand> submit)
        {
            if (ImGui.BeginTable("FireControlTab", 2, ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.BordersInnerV))
            {
                ImGui.TableSetupColumn("FireControls", ImGuiTableColumnFlags.WidthStretch, 0.6f);
                ImGui.TableSetupColumn("PointDefence", ImGuiTableColumnFlags.WidthStretch, 0.4f);
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                FireControls(system, ship, view, submit);
                ImGui.TableNextColumn();
                PointDefence(ship, view, submit);
                ImGui.EndTable();
            }
        }

        void FireControls(IClientSystem? system, EntitySnapshot ship, FireControlView view, Action<GameCommand> submit)
        {
            var targets = Targets(system, ship);
            if (view.FireControls.Count == 0)
                ImGui.TextColored(Styles.DescriptiveColor, "No fire controls on this ship.");
            else
                ImGui.Checkbox("List own and friendly ships as targets", ref _showOwnAsTargets);

            foreach (var fc in view.FireControls)
            {
                ImGui.PushID(fc.Id);
                ImGui.SeparatorText(fc.Name);

                ImGui.Text("Target");
                ImGui.SameLine();
                ImGui.SetNextItemWidth(220);
                string current = fc.TargetId != null ? fc.TargetName ?? "Unknown" : "None";
                if (ImGui.BeginCombo("##target", current))
                {
                    if (targets.Count == 0 && view.GroundTargets.Count == 0)
                        ImGui.TextDisabled("Nothing to target in this system.");
                    foreach (var (id, name, hostile) in targets)
                    {
                        if (!hostile)
                            ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                        if (ImGui.Selectable(name + "##t" + id, fc.TargetId == id))
                            submit(new SetFireControlTargetCommand(ship.Id, fc.Id, id));
                        if (!hostile)
                            ImGui.PopStyleColor();
                    }
                    if (view.GroundTargets.Count > 0)
                    {
                        ImGui.SeparatorText("Colonies below");
                        foreach (var ground in view.GroundTargets)
                        {
                            string label = ground.InStrikeRange ? ground.Name : ground.BelowHorizon ? ground.Name + " (below the horizon)" : ground.Name + " (too high to strike)";
                            if (ImGui.Selectable(label + "##g" + ground.ColonyId, fc.TargetId == ground.ColonyId))
                                submit(new SetFireControlTargetCommand(ship.Id, fc.Id, ground.ColonyId));
                        }
                    }
                    ImGui.EndCombo();
                }

                ImGui.SameLine();
                if (fc.TargetId == null)
                {
                    ImGui.TextColored(Styles.BadColor, "No target");
                }
                else if (fc.IsEngaging)
                {
                    if (ImGui.Button("Cease Fire"))
                        submit(new SetFireModeCommand(ship.Id, fc.Id, OpenFire: false));
                }
                else if (ImGui.Button("Open Fire"))
                {
                    submit(new SetFireModeCommand(ship.Id, fc.Id, OpenFire: true));
                }

                LockLine(fc);

                // A doom body's chance of hitting: from tracking its orbit, never a forecast of this strike.
                if (fc.TargetId is int doomId && system?.GetEntity(doomId)?.GetView<DoomBodyView>() is { } doom)
                {
                    ImGui.TextUnformatted($"Target's chance of hitting {doom.TargetName}:");
                    ImGui.SameLine();
                    DoomAsteroidDisplay.Coloured(DoomAsteroidDisplay.ColourOf(doom.Chance), doom.ChanceText);
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip(DoomAsteroidDisplay.ChanceTip);
                }

                var groundTarget = view.GroundTargets.FirstOrDefault(g => g.ColonyId == fc.TargetId);
                if (groundTarget != null)
                    AimAt(ship, fc, groundTarget, submit);

                var assigned = view.Weapons.Where(w => w.FireControlId == fc.Id).ToList();
                if (assigned.Count == 0)
                    ImGui.TextColored(Styles.DescriptiveColor, "No weapons assigned.");
                else
                    WeaponTable("##weapons", ship, view, assigned, submit);
                ImGui.PopID();
            }

            var free = view.Weapons.Where(w => w.FireControlId == null).ToList();
            if (free.Count > 0)
            {
                ImGui.SeparatorText("Unassigned weapons");
                WeaponTable("##unassigned", ship, view, free, submit);
            }

            ImGui.SeparatorText("Ordnance in the hold");
            if (view.Ordnance.Count == 0)
                ImGui.TextColored(Styles.DescriptiveColor, "None.");
            foreach (var ordnance in view.Ordnance)
                ImGui.Text($"{ordnance.Name}: {ordnance.Stored}");
        }

        /// <summary>
        /// A colony target: strike the whole colony (hits land anywhere on it, mostly open ground and people) or aim at one
        /// installation (hits land on it as often as the weapons' spread allows). Missiles always strike the whole colony.
        /// </summary>
        /// <summary>How far a fire control is with its target: locked (weapons fire), tracking (a contact, no echo), or no track.</summary>
        public enum LockLevel { NoTarget, NoTrack, Tracking, Locked }

        /// <summary>The lock state of <paramref name="fc"/> and its words: the track (FireControlTrack) as projected.</summary>
        public static (LockLevel level, string text) LockStatus(FireControlSnapshot fc)
        {
            if (fc.TargetId == null)
                return (LockLevel.NoTarget, "");
            if (fc.Locked)
                return (LockLevel.Locked, fc.ClutterToNoise > 1 ? $"Locked, echo SNR {fc.SignalToNoise:0.#} over ground clutter" : $"Locked, echo SNR {fc.SignalToNoise:0.#}");
            if (fc.BelowHorizon)
                return (LockLevel.NoTrack, "Blocked: below the horizon (no line of sight)");
            // A colony in sight whose echo does not stand out of the ground round it: it knows where to point, but has no lock.
            if (fc.ClutterToNoise > 1)
                return (LockLevel.Tracking, fc.LockRange_m > 0 ? $"No lock: lost in ground clutter (locks inside {Stringify.Distance(fc.LockRange_m, "#,0")})" : "No lock: lost in ground clutter");
            if (fc.HasContact)
                return (LockLevel.Tracking, fc.LockRange_m > 0 ? $"Tracking, no echo (locks inside {Stringify.Distance(fc.LockRange_m, "#,0")})" : "Tracking, no echo");
            return (LockLevel.NoTrack, "No track");
        }

        /// <summary>The lock state and the torch, for a fire control with a target.</summary>
        static void LockLine(FireControlSnapshot fc)
        {
            var (level, text) = LockStatus(fc);
            if (level == LockLevel.NoTarget)
                return;
            ImGui.TextColored(level switch
            {
                LockLevel.Locked => Styles.GoodColor,
                LockLevel.Tracking => Styles.OkColor,
                _ => Styles.BadColor,
            }, text);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Weapons fire only on the fire control's own torch lock: its echo over the receiver threshold (SNR 1 at the lock range).\n"
                    + "A colony must also stand out of the bare ground its torch spot lights round it (ground clutter): SNR = echo / (ground echo + noise).\n"
                    + "The spot widens with range, so a small outpost is lost in its ground until the ship is closer.\n"
                    + "Tracking: the faction has a contact, the torch does not yet get an echo. No track: no contact and no lock.");
            ImGui.SameLine();
            ImGui.TextColored(fc.TorchOn ? Styles.OkColor : Styles.DescriptiveColor, fc.TorchOn ? $"Torch on ({Stringify.Power(fc.TorchPower_W / 1000)})" : "Torch off");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("The torch is on while the fire control engages a target. Everyone with a receiver in its band hears it, much further than it locks.");
        }

        /// <summary>The strike times the Fire Control tab offers for ground attack missiles, minutes from now.</summary>
        static readonly int[] StrikeInMinutes = { 15, 30, 60, 90, 120, 240 };

        static void AimAt(EntitySnapshot ship, FireControlSnapshot fc, GroundTargetSnapshot colony, Action<GameCommand> submit)
        {
            ImGui.Text("Aim at");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(220);
            var aimed = colony.Installations.FirstOrDefault(i => i.SlotId == fc.AimSlotId);
            string current = aimed != null ? $"{aimed.Name} ({aimed.Health:P0})" : "Whole colony";
            if (ImGui.BeginCombo("##aim", current))
            {
                if (ImGui.Selectable("Whole colony", aimed == null))
                    submit(new SetFireControlTargetCommand(ship.Id, fc.Id, colony.ColonyId) { StrikeInS = fc.GroundStrikeInS });
                foreach (var installation in colony.Installations)
                {
                    if (ImGui.Selectable($"{installation.Name} ({installation.Health:P0})##{installation.SlotId}", installation.SlotId == fc.AimSlotId))
                        submit(new SetFireControlTargetCommand(ship.Id, fc.Id, colony.ColonyId, installation.SlotId) { StrikeInS = fc.GroundStrikeInS });
                }
                ImGui.EndCombo();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Whole colony: hits land anywhere on its ground, mostly among its people.\n" +
                                 "An installation: hits land on it as often as the weapons' spread at this altitude allows.\n" +
                                 "Ground attack missiles come down on it too, spread by their guidance's accuracy.");
            // Ground attack missiles: as soon as they can, or launched now to strike later (they coast round and burn in time).
            ImGui.Text("Missiles strike");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(160);
            string when = fc.GroundStrikeInS is { } inS ? (inS > 0 ? $"in {Math.Ceiling(inS / 60):0} min" : "now (time reached)") : "Earliest";
            if (ImGui.BeginCombo("##strike", when))
            {
                if (ImGui.Selectable("Earliest", fc.GroundStrikeInS == null))
                    submit(new SetFireControlTargetCommand(ship.Id, fc.Id, colony.ColonyId, fc.AimSlotId));
                foreach (int minutes in StrikeInMinutes)
                {
                    if (ImGui.Selectable($"In {minutes} min", false))
                        submit(new SetFireControlTargetCommand(ship.Id, fc.Id, colony.ColonyId, fc.AimSlotId) { StrikeInS = minutes * 60 });
                }
                ImGui.EndCombo();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Ground attack missiles launch as soon as they have a plan, even from behind the planet: they coast round and burn later.\n" +
                                 "Earliest: they strike as soon as they can. A time: they still launch now, and burn so they strike then (or at the first chance after),\n" +
                                 "so the ship can launch and leave before the colony can answer.");
            if (colony.BelowHorizon)
                ImGui.TextColored(Styles.BadColor, "Blocked: the colony is below the horizon. Beams and rounds hold fire until it rises into view; ground attack missiles launch and coast round.");
            else if (!colony.InStrikeRange)
                ImGui.TextColored(Styles.BadColor, "Too high to strike: descend to within a quarter of the body's radius (at least 500 km).");
        }

        /// <summary>One row per weapon: name, magazine, fire control, loaded ordnance.</summary>
        static void WeaponTable(string id, EntitySnapshot ship, FireControlView view, List<WeaponSnapshot> weapons, Action<GameCommand> submit)
        {
            if (!ImGui.BeginTable(id, 4, ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.RowBg))
                return;
            ImGui.TableSetupColumn("Weapon", ImGuiTableColumnFlags.WidthStretch, 0.3f);
            ImGui.TableSetupColumn("Magazine", ImGuiTableColumnFlags.WidthStretch, 0.2f);
            ImGui.TableSetupColumn("Fire control", ImGuiTableColumnFlags.WidthStretch, 0.25f);
            ImGui.TableSetupColumn("Ordnance", ImGuiTableColumnFlags.WidthStretch, 0.25f);
            ImGui.TableHeadersRow();

            foreach (var weapon in weapons)
            {
                ImGui.PushID(weapon.Id);
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.Text(weapon.Name);
                if (weapon.IsInterceptor)
                {
                    ImGui.SameLine();
                    ImGui.TextColored(Styles.GoodColor, "[PD]");
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip("Loaded with an anti-missile interceptor: point defence fires it at incoming missiles,\nas the interceptor doctrine on the right allows.");
                }

                ImGui.TableNextColumn();
                float fill = weapon.MagazineSize > 0 ? (float)weapon.MagazineCurrent / weapon.MagazineSize : 0;
                ImGui.ProgressBar(fill, new Vector2(-1, 0), $"{weapon.MagazineCurrent}/{weapon.MagazineSize}");

                ImGui.TableNextColumn();
                ImGui.SetNextItemWidth(-1);
                string fcName = view.FireControls.FirstOrDefault(f => f.Id == weapon.FireControlId)?.Name ?? "None";
                if (ImGui.BeginCombo("##fc", fcName))
                {
                    if (ImGui.Selectable("None", weapon.FireControlId == null) && weapon.FireControlId != null)
                        Unassign(ship, view, weapon, submit);
                    foreach (var fc in view.FireControls)
                    {
                        if (ImGui.Selectable(fc.Name + "##" + fc.Id, fc.Id == weapon.FireControlId) && fc.Id != weapon.FireControlId)
                        {
                            Unassign(ship, view, weapon, submit);
                            submit(new SetFireControlWeaponsCommand(ship.Id, fc.Id, fc.AssignedWeaponIds.Append(weapon.Id).ToList()));
                        }
                    }
                    ImGui.EndCombo();
                }

                ImGui.TableNextColumn();
                ImGui.SetNextItemWidth(-1);
                string loaded = weapon.OrdnanceName != null ? $"{weapon.OrdnanceName} ({weapon.OrdnanceStored})" : "-";
                if (ImGui.BeginCombo("##ordnance", loaded))
                {
                    if (view.Ordnance.Count == 0)
                        ImGui.TextDisabled("No ordnance in the hold.");
                    foreach (var ordnance in view.Ordnance)
                    {
                        if (ImGui.Selectable($"{ordnance.Name} ({ordnance.Stored})##{ordnance.Id}", ordnance.Id == weapon.OrdnanceId))
                            submit(new AssignOrdnanceCommand(ship.Id, weapon.Id, ordnance.Id));
                    }
                    ImGui.EndCombo();
                }
                ImGui.PopID();
            }
            ImGui.EndTable();
        }

        static void Unassign(EntitySnapshot ship, FireControlView view, WeaponSnapshot weapon, Action<GameCommand> submit)
        {
            var holder = view.FireControls.FirstOrDefault(f => f.Id == weapon.FireControlId);
            if (holder != null)
                submit(new SetFireControlWeaponsCommand(ship.Id, holder.Id, holder.AssignedWeaponIds.Where(w => w != weapon.Id).ToList()));
        }

        /// <summary>Hostile entities with a position in the ship's system, then (when asked) own and friendly ones, by name.</summary>
        List<(int id, string name, bool hostile)> Targets(IClientSystem? system, EntitySnapshot ship)
        {
            var list = new List<(int, string, bool)>();
            if (system == null)
                return list;
            foreach (var target in system.Entities)
            {
                if (target.Id == ship.Id || !target.HasView<PositionView>())
                    continue;
                bool hostile = target.Relation == OwnerRelation.Hostile;
                bool own = target.Relation is OwnerRelation.Owned or OwnerRelation.Friendly;
                if (hostile || (own && _showOwnAsTargets))
                    list.Add((target.Id, target.GetView<NameView>()?.Name ?? "Unknown", hostile));
            }
            return list.OrderByDescending(t => t.Item3).ThenBy(t => t.Item2, StringComparer.CurrentCulture).ThenBy(t => t.Item1).ToList();
        }

        static void PointDefence(EntitySnapshot ship, FireControlView view, Action<GameCommand> submit)
        {
            DisplayHelpers.Header("Point Defence / Anti-Missile",
                "Point defence mounts and anti-missile interceptors fire on their own at incoming missiles.\n" +
                "These are the ship's standing settings; a tactical officer may later override them.");
            var pd = view.PointDefence;
            if (pd == null)
            {
                ImGui.TextColored(Styles.DescriptiveColor, "No point defence mounts or missile launchers.");
                return;
            }

            int interceptorLaunchers = view.Weapons.Count(w => w.IsInterceptor);
            ImGui.Text($"Working PD mounts: {pd.Mounts}");
            ImGui.Text($"Interceptor launchers: {interceptorLaunchers}");
            ImGui.Text($"Interceptors in flight: {pd.InterceptorsInFlight}");

            var mode = pd.Mode;
            var priority = pd.Priority;
            var doctrine = pd.Doctrine;
            int shots = pd.ShotsPerIncoming;
            bool changed = false;

            ImGui.SeparatorText("Targeting");
            ImGui.SetNextItemWidth(160);
            int p = (int)priority;
            if (ImGui.Combo("Targeting priority", ref p, PriorityLabels, PriorityLabels.Length))
            {
                priority = (TargetingPriorityChoice)p;
                changed = true;
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Which incoming missile mounts and interceptors take first.\nThreat: the one that will detonate or arrive soonest.");

            ImGui.SeparatorText("PD mounts");
            ImGui.SetNextItemWidth(160);
            int m = (int)mode;
            if (ImGui.Combo("Mode", ref m, ModeLabels, ModeLabels.Length))
            {
                mode = (PointDefenceModeChoice)m;
                changed = true;
            }
            ImGui.TextColored(Styles.DescriptiveColor, ModeHelp[(int)mode]);

            ImGui.SeparatorText("Interceptors");
            for (int i = 0; i < DoctrineLabels.Length; i++)
            {
                if (i > 0)
                    ImGui.SameLine();
                if (ImGui.RadioButton(DoctrineLabels[i], (int)doctrine == i) && (int)doctrine != i)
                {
                    doctrine = (InterceptorDoctrineChoice)i;
                    changed = true;
                }
            }
            ImGui.TextColored(Styles.DescriptiveColor, DoctrineHelp[(int)doctrine]);

            ImGui.SetNextItemWidth(120);
            if (ImGui.InputInt("Shots per incoming", ref shots, 1))
            {
                shots = Math.Clamp(shots, 1, 8);
                changed = shots != pd.ShotsPerIncoming || changed;
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Interceptors kept in flight at each incoming missile (a salvo of n wants n times this).");
            if (interceptorLaunchers == 0)
                ImGui.TextColored(Styles.DescriptiveColor, "Load a launcher with a missile whose electronics target Missile to use interceptors.");

            if (changed)
                submit(new SetPointDefenceSettingsCommand(ship.Id, mode, priority, doctrine, shots));
        }
    }
}
