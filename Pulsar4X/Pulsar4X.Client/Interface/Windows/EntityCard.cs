using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface;
using Pulsar4X.Client.Interface.Widgets;
// Engine usings: Stringify formatting, plus the deferred camera-pin / maneuver-panel bridges below.

namespace Pulsar4X.Client
{
    public record EntityCardEntity(int EntityId, string SystemId);

    internal static class EntityCardExtensions
    {
        private static int _idCounter = 0;

        /// <summary>
        /// Activates a card displaying the given entity.
        /// </summary>
        /// <param name="manager">The window manager instance.</param>
        /// <param name="entity">The entity requested for display.</param>
        public static EntityCard ActivateEntityCard(this WindowManager manager, EntityCardEntity entity)
        {
            void DeactivateAllOtherWindows(EntityCard keepActive)
            {
                if (manager.NamedWindowsByType.TryGetValue(typeof(EntityCard), out var windows))
                {
                    foreach (var window in windows.Cast<EntityCard>().Where(w => !ReferenceEquals(w, keepActive)))
                    {
                        window.SetActive(false);
                    }
                }
            }

            if (manager.NamedWindowsByType.TryGetValue(typeof(EntityCard), out var windowList))
            {
                var cards = windowList.Cast<EntityCard>().ToList();
                // A kept pane stays on its entity whatever is selected next.
                if (EntityCard.Kept && cards.FirstOrDefault(c => c.IsShowing) is { } kept)
                    return kept;
                EntityCard.Kept = false;
                var chosen = PreferExistingCard(cards, entity.EntityId, entity.SystemId);
                if (chosen != null)
                {
                    bool alreadyShowing = chosen.IsShowing &&
                        chosen.EntityId == entity.EntityId &&
                        chosen.SystemId == entity.SystemId;
                    if (!alreadyShowing)
                        chosen.SetEntity(entity.EntityId, entity.SystemId);
                    // Reopen a closing card; a card already showing this entity is left alone
                    // so the open animation does not replay (the shuffle/flicker).
                    if (!alreadyShowing)
                        chosen.SetActive(true);
                    DeactivateAllOtherWindows(chosen);
                    return chosen;
                }
            }
            string name = "EntityCard|" + _idCounter++;
            var entityCard = new EntityCard(name, entity.EntityId, entity.SystemId);
            manager.AddNamedWindow(name, entityCard);
            entityCard.SetActive(true);
            DeactivateAllOtherWindows(entityCard);
            return entityCard;
        }

        /// <summary>
        /// Pick a card to show <paramref name="entityId"/>: one already showing it, else any
        /// currently open card (swap its entity), else an inactive card to reuse.
        /// </summary>
        internal static EntityCard? PreferExistingCard(IEnumerable<EntityCard> cards, int entityId, string systemId)
        {
            EntityCard? matchingActive = null;
            EntityCard? otherActive = null;
            EntityCard? inactive = null;
            foreach (var card in cards)
            {
                if (card.IsShowing && card.EntityId == entityId && card.SystemId == systemId)
                    matchingActive ??= card;
                else if (card.IsShowing)
                    otherActive ??= card;
                else
                    inactive ??= card;
            }
            return matchingActive ?? otherActive ?? inactive;
        }
    }

    public class EntityCard : NamedPulsarGuiWindow
    {
        public int EntityId { get; private set; }
        public string SystemId { get; private set; }
        public string Title { get; private set; } = "Unknown";

        /// <summary>The pane stays on its entity while others are selected (the header's Keep button).</summary>
        internal static bool Kept;

        /// <summary>The navigator keeps at least this much height above the card: its rail and the gaps around it.</summary>
        internal static readonly float NavigatorKeeps = Navigator.RailHeight + DockLayout.Gap + 8f;

        private static float _screenTop;
        private static int _screenTopFrame = -10;

        /// <summary>
        /// Screen y of the card's top edge while a card is on screen (set last frame or this one), else null. The Navigator
        /// stops above it: they share the screen's right edge, the Navigator on top and the card under it.
        /// </summary>
        internal static float? ScreenTop => _screenTopFrame >= ImGui.GetFrameCount() - 1 ? _screenTop : null;

        // Re-resolved each frame: system snapshots are replaced wholesale by server pushes.
        private EntitySnapshot? _entity;
        private IClientSystem? _system;
        private UserOrbitSettings.OrbitBodyType _bodyType;
        private readonly ContactTrackControls _trackControls = new();
        private CommanderSnapshot? _commander;

        private Vector4 _accentColor;

        // Animation constants
        private const float AnimationDuration = 0.2f; // seconds
        private const float RightMargin = 4f;

        enum Section { Overview, Log }
        private Section _section = Section.Overview;
        private int _logShownId = -1;
        private int _logShownCount;
        private const float DetailWidth = 400f;
        private const float BottomMargin = 6f;
        private float _laidOutHeight = 200f;


        // Animation state
        private enum AnimationState { Closed, Opening, Open, Closing }
        private AnimationState _animationState = AnimationState.Closed;
        private float _animationProgress = 0f;
        private DateTime _animationStartTime;

        internal EntityCard(string name, int entityId, string systemId) : base(name)
        {
            EntityId = entityId;
            SystemId = systemId;
            _flags = ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoTitleBar;
        }

        public void SetEntity(int entityId, string systemId)
        {
            EntityId = entityId;
            SystemId = systemId;
        }

        /// <summary>True when the card is open or opening, not closing or closed.</summary>
        internal bool IsShowing => IsActive && _animationState != AnimationState.Closing;

        public new void SetActive(bool activeVal = true)
        {
            if (activeVal)
            {
                if (_animationState == AnimationState.Closing)
                {
                    // Re-selecting while the close animation is running: snap back open
                    // instead of spawning a second card.
                    _animationState = AnimationState.Open;
                    _animationProgress = 1f;
                    IsActive = true;
                }
                else if (!IsActive)
                {
                    // Starting to open
                    _animationState = AnimationState.Opening;
                    _animationStartTime = DateTime.Now;
                    _animationProgress = 0f;
                    IsActive = true;
                }
            }
            else if (IsActive)
            {
                // Starting to close
                _animationState = AnimationState.Closing;
                _animationStartTime = DateTime.Now;
                _animationProgress = 1f;
            }
        }

        public new void ToggleActive()
        {
            SetActive(!IsActive);
        }

        private float EaseOutCubic(float t)
        {
            return 1f - MathF.Pow(1f - t, 3f);
        }

        private float EaseInCubic(float t)
        {
            return t * t * t;
        }

        /// <summary>The colour each kind of thing has on its card and in the Navigator.</summary>
        internal static Vector4 ColourOf(UserOrbitSettings.OrbitBodyType type)
        {
            return type switch
            {
                UserOrbitSettings.OrbitBodyType.Star => new Vector4(1.0f, 0.8f, 0.3f, 1.0f),
                UserOrbitSettings.OrbitBodyType.Planet => new Vector4(0.3f, 0.6f, 1.0f, 1.0f),
                UserOrbitSettings.OrbitBodyType.DwarfPlanet => new Vector4(0.65f, 0.5f, 0.8f, 1.0f),
                UserOrbitSettings.OrbitBodyType.Moon => new Vector4(0.7f, 0.75f, 0.85f, 1.0f),
                UserOrbitSettings.OrbitBodyType.Asteroid => new Vector4(0.75f, 0.55f, 0.3f, 1.0f),
                UserOrbitSettings.OrbitBodyType.Comet => new Vector4(0.4f, 0.85f, 0.95f, 1.0f),
                UserOrbitSettings.OrbitBodyType.Colony => new Vector4(0.3f, 0.85f, 0.4f, 1.0f),
                UserOrbitSettings.OrbitBodyType.Ship => new Vector4(0.4f, 0.6f, 0.9f, 1.0f),
                _ => new Vector4(0.5f, 0.5f, 0.55f, 1.0f),
            };
        }

        private void UpdateAnimation()
        {
            if (_animationState == AnimationState.Open || _animationState == AnimationState.Closed)
                return;

            float elapsed = (float)(DateTime.Now - _animationStartTime).TotalSeconds;
            float t = Math.Clamp(elapsed / AnimationDuration, 0f, 1f);

            if (_animationState == AnimationState.Opening)
            {
                _animationProgress = EaseOutCubic(t);
                if (t >= 1f)
                {
                    _animationState = AnimationState.Open;
                    _animationProgress = 1f;
                }
            }
            else if (_animationState == AnimationState.Closing)
            {
                _animationProgress = 1f - EaseInCubic(t);
                if (t >= 1f)
                {
                    _animationState = AnimationState.Closed;
                    _animationProgress = 0f;
                    IsActive = false;
                }
            }
        }

        internal override void Display()
        {
            if (!IsActive && _animationState == AnimationState.Closed) return;

            UpdateAnimation();

            // Don't render if fully closed. Wide mode and the docked tools cover the map, so the card waits under them.
            if (_animationState == AnimationState.Closed || DockLayout.Wide || DockLayout.ToolOpen || DockLayout.DesignerOpen)
                return;

            _system = _uiState.GameClient?.Galaxy.GetSystem(SystemId);
            _entity = _system?.GetEntity(EntityId);

            // The entity left the faction's view (destroyed/hidden) — drop the window.
            if (_entity == null)
            {
                IsActive = false;
                _animationState = AnimationState.Closed;
                return;
            }

            _bodyType = UserOrbitSettings.FromBodyKind(_entity.Kind);
            _commander = FindCommander();
            Title = _entity.GetView<NameView>()?.Name ?? "Unknown";
            _accentColor = ColourOf(_bodyType);

            // The card sits in the screen's bottom-right corner, under the Navigator (which stops above it) and above the log,
            // and slides in from the right edge. It hugs its content: measured each frame, then pinned to the bottom so it
            // grows upward, leaving the Navigator at least its search, chips and a few rows.
            var work = ImGui.GetMainViewport();
            float top = Math.Max(work.WorkPos.Y, StatusStrip.Bottom) + NavigatorKeeps;
            float bottom = DockLayout.Bottom - BottomMargin;
            float workHeight = Math.Max(0f, bottom - top);
            float maxHeight = MaxLaidOutHeight(48f, workHeight, 0f);
            float paneRight = work.WorkPos.X + work.WorkSize.X;
            float finalX = paneRight - DetailWidth - RightMargin;
            float currentX = paneRight + (finalX - paneRight) * _animationProgress;
            float height = Math.Min(_laidOutHeight, maxHeight);
            _flags = ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.AlwaysAutoResize
                | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing;
            ImGui.SetNextWindowSizeConstraints(new Vector2(DetailWidth, 48f), new Vector2(DetailWidth, maxHeight));
            ImGui.SetNextWindowPos(new Vector2(currentX, bottom - height), ImGuiCond.Always);

            ImGui.PushStyleColor(ImGuiCol.WindowBg, Kit.Alpha(Kit.Canvas, 0.96f));
            ImGui.PushStyleColor(ImGuiCol.Border, Kit.Line);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 1f);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, Kit.WindowRounding);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(14, 12));

            bool windowOpen = true;
            string kindLabel = _commander != null ? _commander.Kind.ToString() : _bodyType.ToDescription();
            using (var w = Window.Scope(Title + " (" + kindLabel + ")" + "###" + EntityId, ref windowOpen, _flags))
            {
                if (w.Visible)
                {
                    ImGui.PopStyleVar(3);
                    ImGui.PopStyleColor(2);
                    Kit.PushBody();
                    ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(8, 8));
                    ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, 8f);
                    Glance();
                    ImGui.PopStyleVar(2);
                    Kit.PopFont();
                    // Measure content, not the window: a card pinned to the bottom grows upward, so a short first frame
                    // would otherwise freeze the height and clip it.
                    float actual = ImGui.GetCursorPosY() + ImGui.GetStyle().WindowPadding.Y;
                    actual = ClampLaidOutHeight(actual, 48f, workHeight, 0f);
                    ImGui.SetWindowPos(new Vector2(currentX, bottom - actual));
                    _laidOutHeight = actual;
                    _screenTop = bottom - actual;
                    _screenTopFrame = ImGui.GetFrameCount();
                }
                else
                {
                    ImGui.PopStyleVar(3);
                    ImGui.PopStyleColor(2);
                }
            }

            if (!windowOpen && _animationState != AnimationState.Closing)
                SetActive(false);
        }

        // ---- The glance ----------------------------------------------------------------------------------------------

        /// <summary>
        /// What the selected thing is and how it stands, at a glance (docs/design/ui-entity-card.md): who and what, one line
        /// on its state in words, a few figures, the parts that need a hand, and the verb that opens its full window.
        /// </summary>
        private void Glance()
        {
            var e = _entity!;
            Head();
            if (_section == Section.Log && LogOwner() != null)
            {
                DisplayLog();
                Actions();
                return;
            }

            if (_commander != null)
            {
                Kit.PushInherited();
                DisplayHelpers.PersonCard(_uiState, _commander, _uiState.GameClient?.Galaxy?.Time.GameDateTime ?? DateTime.UtcNow);
                Kit.PopInherited();
                Actions();
                return;
            }

            // A foreign contact: what our sensors make of it (identification ladder, estimates, its spectrum).
            if (e.GetView<ContactView>() is { } contact)
            {
                Kit.PushInherited();
                SensorContactPanel.Display(contact, _uiState.GameClient?.Galaxy?.Time.GameDateTime);
                if (e.Kind == BodyKind.Ship && contact.SharedBy == null && _system != null)
                    _trackControls.Display(_system, e, contact, _uiState.FactionId, command => _uiState.GameClient?.SubmitCommandAsync(command));
                Kit.PopInherited();
            }

            switch (_bodyType)
            {
                case UserOrbitSettings.OrbitBodyType.Ship:
                    ShipGlance(e);
                    break;
                case UserOrbitSettings.OrbitBodyType.Star:
                    StarGlance(e);
                    break;
                case UserOrbitSettings.OrbitBodyType.Planet:
                case UserOrbitSettings.OrbitBodyType.DwarfPlanet:
                case UserOrbitSettings.OrbitBodyType.Moon:
                case UserOrbitSettings.OrbitBodyType.Asteroid:
                case UserOrbitSettings.OrbitBodyType.Comet:
                    BodyGlance(e);
                    break;
                case UserOrbitSettings.OrbitBodyType.Colony:
                    ColonyGlance(e);
                    break;
                default:
                    OtherGlance(e);
                    break;
            }
            Actions();
        }

        /// <summary>The kind's glyph, the name, what it is and where; zoom, follow, keep and close on the right.</summary>
        private void Head()
        {
            var e = _entity!;
            float start = ImGui.GetCursorPosY();
            Kit.IconTile(KindGlyph(), _accentColor, 38);
            ImGui.SameLine(0, 12);
            ImGui.BeginGroup();
            float textW = ImGui.GetContentRegionAvail().X - 4 * 26 - 8;
            var p = ImGui.GetCursorScreenPos();
            Kit.TextFit(p, Title, textW, Kit.Text, Kit.TitlePx + 1);
            Kit.TextFit(p + new Vector2(0, Kit.TitlePx + 6), Subline(e), textW, Kit.Muted, Kit.SmallPx);
            ImGui.Dummy(new Vector2(textW, Kit.TitlePx + Kit.SmallPx + 8));
            ImGui.EndGroup();

            ImGui.SameLine();
            Kit.RightAlign(4 * 26 - 2);
            // Each icon sets its own y: after RightAlign's SameLine, ImGui puts a SameLine item on the line's first y, so
            // only the first would take the offset and the rest would sit higher.
            float iconY = start + 6;
            ImGui.SetCursorPosY(iconY);
            ImGui.PushID(EntityId);
            if (Kit.IconButton("##headerzoom", Kit.Glyph.Search, GlobalUIState.NamesForMenus[typeof(ZoomToThisBlankMenuHelper)]))
                MapZoomTo.ZoomAndPin(_uiState, new EntityState(e, SystemId));
            TutorialHighlight.Item("card-zoom", EntityId);
            ImGui.SameLine(0, 2);
            ImGui.SetCursorPosY(iconY);
            if (Kit.IconButton("##headerpin", Kit.Glyph.Scan, GlobalUIState.NamesForMenus[typeof(PinCameraBlankMenuHelper)]))
                _uiState.Camera.PinToEntity(EntityId, SystemId, _uiState);
            TutorialHighlight.Item("card-pin", EntityId);
            ImGui.SameLine(0, 2);
            ImGui.SetCursorPosY(iconY);
            if (Kit.IconButton("##headerkeep", Kit.Glyph.Flag, Kept
                    ? "Kept: this card stays on this while you select others. Click to let it follow the selection again."
                    : "Keep this card on this while you select others on the map or in the Navigator.", Kept ? Kit.Accent : null))
                Kept = !Kept;
            ImGui.SameLine(0, 2);
            ImGui.SetCursorPosY(iconY);
            if (Kit.IconButton("##headerclose", Kit.Glyph.Cross, "Close"))
            {
                SetActive(false);
                Kept = false;
            }
            ImGui.PopID();
            ImGui.SetCursorPosY(MathF.Max(ImGui.GetCursorPosY(), start + 42));
            ImGui.Dummy(Vector2.Zero);
        }

        private Kit.Glyph KindGlyph() => _commander != null ? Kit.Glyph.Person : GlyphOf(_bodyType);

        /// <summary>The glyph each kind of thing has on its card and in the Navigator.</summary>
        internal static Kit.Glyph GlyphOf(UserOrbitSettings.OrbitBodyType type)
        {
            return type switch
            {
                UserOrbitSettings.OrbitBodyType.Ship => Kit.Glyph.Rocket,
                UserOrbitSettings.OrbitBodyType.Star => Kit.Glyph.Sun,
                UserOrbitSettings.OrbitBodyType.Planet or UserOrbitSettings.OrbitBodyType.DwarfPlanet
                    or UserOrbitSettings.OrbitBodyType.Moon => Kit.Glyph.Globe,
                UserOrbitSettings.OrbitBodyType.Asteroid or UserOrbitSettings.OrbitBodyType.Comet => Kit.Glyph.Pick,
                UserOrbitSettings.OrbitBodyType.Colony => Kit.Glyph.Grid,
                _ => Kit.Glyph.Box,
            };
        }

        /// <summary>"Survey Cruiser · orbiting Earth", "Moon of Jupiter", "G2 V star", "Colony on Earth · Terran Union".</summary>
        private string Subline(EntitySnapshot e)
        {
            var bits = new List<string>();
            string? parent = GetParent()?.GetView<NameView>()?.Name;
            if (_commander != null)
            {
                bits.Add((_commander.RankName ?? "Rank " + _commander.Rank) + " · " + _commander.Kind);
                if (!string.IsNullOrEmpty(_commander.AssignmentName)) bits.Add(_commander.AssignmentName!);
            }
            else if (e.GetView<ShipView>() is { } ship)
            {
                if (ship.IsStation)
                    bits.Add("Station");
                bits.Add(string.IsNullOrEmpty(ship.DesignName) ? "Ship" : ship.DesignName);
                if (e.GetView<ContactView>() is { IsGhost: true } ghost)
                    bits.Add(SensorContactPanel.GhostTag(ghost, _uiState.GameClient?.Galaxy?.Time.GameDateTime ?? ghost.LastDetection));
                else if (e.GetView<WarpMovingView>() is { } warp)
                    bits.Add("warping at " + Stringify.Velocity(warp.SpeedMps));
                else if (e.GetView<TowView>() is { TowedByEntityId: not null } tow)
                    bits.Add("in tow behind " + tow.TowedByName);
                else if (parent != null)
                    bits.Add("orbiting " + parent);
            }
            else if (e.GetView<StarView>() is { } star)
                bits.Add(star.TypeDescription.Length > 0 ? StarText.Kind(star) : StarText.Kind(star) + " star");
            else if (e.Kind == BodyKind.Colony)
            {
                string? on = e.GetView<ColonyView>()?.PlanetEntityId is { } pid ? _system?.GetEntity(pid)?.GetView<NameView>()?.Name : null;
                bits.Add(on != null ? "Colony on " + on : "Colony");
            }
            else if (e.GetView<BodyView>() is { } body)
            {
                string type = _bodyType.ToDescription();
                bits.Add(parent != null && _bodyType == UserOrbitSettings.OrbitBodyType.Moon ? $"{type} of {parent}"
                    : parent != null ? $"{type} · orbits {parent}" : type);
            }
            else
                bits.Add(_bodyType.ToDescription());
            if (e.Relation != OwnerRelation.Owned && e.FactionId >= 0 && _uiState.GameClient?.Galaxy is { } galaxy
                && (e.Kind == BodyKind.Ship || e.Kind == BodyKind.Colony))
                bits.Add(ForeignEntities.FactionName(galaxy.Stances, e.FactionId));
            return string.Join(" · ", bits);
        }

        /// <summary>A dot and one line on how it stands, in words; grey when all is well.</summary>
        private static void State(string text, Vector4 colour, string tip = "")
        {
            var p = ImGui.GetCursorScreenPos();
            float w = ImGui.GetContentRegionAvail().X;
            var dl = ImGui.GetWindowDrawList();
            dl.AddCircleFilled(p + new Vector2(4, Kit.BodyPx * 0.5f + 2), 4f, Kit.U32(colour));
            Kit.TextFit(p + new Vector2(16, 1), text, w - 16, colour == Kit.Muted || colour == Kit.Faint ? Kit.Muted : Kit.Text, Kit.BodyPx);
            ImGui.Dummy(new Vector2(w, Kit.BodyPx + 4));
            if (tip.Length > 0)
                Kit.Tip(tip);
        }

        /// <summary>A figure for the grid. <paramref name="Glyph"/> set draws the value as a status label (a pill) with that glyph.</summary>
        private readonly record struct Fact(string Label, string Value, Vector4 Colour, string Tip = "", Action? Click = null, Kit.Glyph? Glyph = null);

        /// <summary>Figures three to a row: a small label over the value. A fact with a click opens or selects what it names.</summary>
        private static void Facts(List<Fact> facts)
        {
            if (facts.Count == 0) return;
            float w = ImGui.GetContentRegionAvail().X;
            const int columns = 3;
            float cell = (w - (columns - 1) * 8) / columns;
            float rowH = Kit.SmallPx + Kit.BodyPx + 10;
            var dl = ImGui.GetWindowDrawList();
            for (int r = 0; r < facts.Count; r += columns)
            {
                var row = ImGui.GetCursorScreenPos();
                for (int c = 0; c < columns && r + c < facts.Count; c++)
                {
                    var f = facts[r + c];
                    var p = row + new Vector2(c * (cell + 8), 0);
                    bool hover = ImGui.IsMouseHoveringRect(p, p + new Vector2(cell, rowH)) && ImGui.IsWindowHovered();
                    if (f.Click != null)
                    {
                        if (hover) dl.AddRectFilled(p - new Vector2(4, 2), p + new Vector2(cell, rowH - 2), Kit.U32(Kit.SurfaceHover), 6f);
                        if (hover && ImGui.IsMouseClicked(ImGuiMouseButton.Left)) f.Click();
                    }
                    Kit.TextAt(p, f.Label.ToUpperInvariant(), Kit.Faint, Kit.SmallPx - 1);
                    if (f.Glyph is { } glyph)
                    {
                        ImGui.SetCursorScreenPos(p + new Vector2(0, Kit.SmallPx + 1));
                        Kit.Pill(f.Value, f.Colour, glyph: glyph);
                    }
                    else
                        Kit.TextFit(p + new Vector2(0, Kit.SmallPx + 2), f.Value, cell - 4, f.Click != null && hover ? Kit.Accent : f.Colour, Kit.BodyPx);
                    if (hover && (f.Tip.Length > 0 || f.Click != null))
                        PlainText.Tooltip(f.Tip.Length > 0 ? f.Tip : "Open");
                }
                ImGui.SetCursorScreenPos(row);
                ImGui.Dummy(new Vector2(w, rowH));
            }
        }

        /// <summary>A tile for one function of a colony or ship: its name, and how it stands in words. Click opens it there.</summary>
        private static bool FunctionTile(string id, Kit.Glyph glyph, string label, string now, Vector4 colour, float width)
        {
            var size = new Vector2(width, 44);
            bool clicked = Kit.BeginTile(id, size, out var min, out bool hovered);
            var dl = ImGui.GetWindowDrawList();
            Kit.DrawGlyph(dl, glyph, min + new Vector2(18, 22), 14, Kit.U32(colour == Kit.Muted ? Kit.Faint : colour));
            Kit.TextFit(min + new Vector2(34, 6), label, width - 52, Kit.Text, Kit.SmallPx + 1);
            Kit.TextFit(min + new Vector2(34, 24), now, width - 52, colour, Kit.SmallPx);
            if (hovered)
                Kit.DrawGlyph(dl, Kit.Glyph.ChevronRight, min + new Vector2(width - 14, 22), 10, Kit.U32(Kit.Muted));
            Kit.EndTile(min, size);
            Kit.Tip("Open " + label + " here");
            return clicked;
        }

        /// <summary>Tiles two to a row.</summary>
        private static void Tiles(List<(string Id, Kit.Glyph Glyph, string Label, string Now, Vector4 Colour, Action Open)> tiles)
        {
            float w = (ImGui.GetContentRegionAvail().X - 8) / 2;
            for (int i = 0; i < tiles.Count; i++)
            {
                var t = tiles[i];
                if (i % 2 == 1) ImGui.SameLine(0, 8);
                if (FunctionTile(t.Id, t.Glyph, t.Label, t.Now, t.Colour, w))
                    t.Open();
            }
        }

        // ---- Ships ----

        private void ShipGlance(EntitySnapshot e)
        {
            var ship = e.GetView<ShipView>();
            bool own = e.Relation == OwnerRelation.Owned;

            // State: what it is doing.
            if (e.GetView<ShipRefitView>() is { } refit)
                State($"Refitting at {refit.YardName}: {refit.PointsAccumulated} of {refit.PointCost}", Kit.Accent,
                    RefitJobDisplay.PartsText(new RefitJobInfo(0, "", "", "") { Removing = refit.Removing, Mounting = refit.Mounting }));
            else if (RecycleUi.FindShipLock(e.Id, _uiState.GameClient?.Galaxy) is { } recycling)
                State($"Being taken apart at {recycling.YardName}", Kit.Warning, RecycleUi.ReturnsText(recycling.Returns));
            else if (ship?.Automated == true)
                State("Automated: no bridge, takes no orders", Kit.Muted);
            else if (e.GetView<OrdersView>() is { } orders)
            {
                // The action running now (else the next queued), labelled as the Orders window labels it (ADA-345).
                var next = orders.Orders.FirstOrDefault(o => o.IsRunning) ?? orders.Orders.FirstOrDefault(o => !o.IsFinished);
                if (orders.goal.Name.Length > 0)
                {
                    var colour = orders.goal.Status is "Failing" ? Kit.Danger : orders.goal.Status is "Holding" ? Kit.Warning : Kit.Accent;
                    State($"{orders.goal.Name} · {orders.goal.Status.ToLowerInvariant()}", colour, FleetWindow.GoalTip(orders.goal));
                    if (next != null)
                        Kit.Small("Now: " + WaitOrderUi.OrderLabel(next), Kit.Muted);
                }
                else if (next != null)
                {
                    int more = orders.Orders.Count(o => !o.IsFinished) - 1;
                    State(WaitOrderUi.OrderLabel(next) + (more > 0 ? $", then {more} more" : ""), Kit.Accent, next.Details);
                }
                else
                    State(own ? "Idle: nothing queued" : "No orders seen", Kit.Muted);
                // Its step and how far along: "Burn 2 of 3", with a thin bar.
                if (next != null && !string.IsNullOrEmpty(next.PhaseText))
                    OrderRowProgress.PhaseLine(next.PhaseText, next.PhaseProgress);
                else if (next?.Progress is { } done && done > 0)
                    Kit.Bar((float)done, Kit.Accent, -1, 4);
            }

            // Three rows: who runs it; how far it can go (fuel, then the Δv that buys); what it carries and its state.
            var facts = new List<Fact>();
            if (ship != null && !ship.Automated)
            {
                // Same test as Fleets & Orders (a seated captain id), so the card never says "none" for a ship whose captain
                // the fleet list shows. The name can be missing only if the person is gone; then say "Unknown" as the list does.
                bool noCaptain = ship.CommanderId == null && string.IsNullOrEmpty(ship.CommanderName);
                string captain = noCaptain ? "none" : string.IsNullOrEmpty(ship.CommanderName) ? "Unknown" : ship.CommanderName!;
                facts.Add(new("Captain", captain, noCaptain && own ? Kit.Warning : Kit.Text,
                    noCaptain && own ? "Without a captain every trip is plotted by hand. Seat one in Fleets & Orders." : ""));
                if (own)
                {
                    bool under = CrewRules.IsUnderCrewed(ship);
                    facts.Add(new("Crew", CrewBars.Indicator(ship), under ? Kit.Warning : Kit.Text, under ? ship.CrewNote : ""));
                }
            }
            if (e.GetView<ShipPowerView>() is { } power)
            {
                var (words, _, tip) = ShipPowerDisplay.ShortState(power);
                double served = ShipPowerTotals.Share(power);
                facts.Add(new("Power", words, served >= 1 ? Kit.Text : power.LoadsWaitOnCharge || PowerRing.BatteryCovers(power) ? Kit.Warning : Kit.Danger, tip));
            }
            while (facts.Count % 3 != 0) facts.Add(new("", "", Kit.Text));

            if (e.GetView<SurfaceLinkView>() is { } link)
            {
                var (state, colour) = SurfaceLinkDisplay.State(link);
                facts.Add(new("Surface link", state, state == "Working" ? Kit.Text : colour, link.ColonyId == null
                    ? "It trades by itself with a colony of yours on the body below."
                    : $"With {link.ColonyName}. Today {link.Today.Lifted_kg / 1000:N0} t up, {link.Today.Landed_kg / 1000:N0} t down, "
                      + $"{link.Today.Fuel_kg / 1000:N1} t of {link.FuelName} burned. {link.UpBlocker ?? link.DownBlocker}"));
            }
            if (e.GetView<ThrustView>() is { } thrust)
            {
                string fuelName = string.IsNullOrEmpty(thrust.FuelName) ? "fuel" : thrust.FuelName;
                if (thrust.FuelCapacityKg > 0)
                {
                    double tank = Math.Clamp(thrust.TotalFuelKg / thrust.FuelCapacityKg, 0, 1);
                    facts.Add(new("Fuel", tank <= 0 ? "empty" : $"{tank * 100:0}% full", tank < 0.25 ? (tank <= 0 ? Kit.Danger : Kit.Warning) : Kit.Text,
                        $"{Stringify.Mass(thrust.TotalFuelKg)} of {Stringify.Mass(thrust.FuelCapacityKg)} of {fuelName} in the tanks."
                        + (tank < 0.25 && own ? " Refuel at a colony with it in store." : "")));
                }
                else
                    facts.Add(new("Fuel", thrust.TotalFuelKg > 0 ? Stringify.Mass(thrust.TotalFuelKg) : "no tanks", Kit.Muted, ""));
                double share = thrust.MaxDeltaVMps > 0 ? thrust.DeltaVMps / thrust.MaxDeltaVMps : 1;
                facts.Add(new("Δv", Stringify.Velocity(thrust.DeltaVMps), share < 0.25 ? Kit.Warning : Kit.Text,
                    "Velocity change the fuel aboard buys at the mass aboard now"
                    + (thrust.MaxDeltaVMps > 0 ? $"; {Stringify.Velocity(thrust.MaxDeltaVMps)} on full tanks." : ".")));
            }
            if (own && e.GetView<CargoStorageView>() is { } storage)
            {
                var (used, max) = ShipHolds.CargoVolume(storage);
                if (max > 0)
                    facts.Add(new("Cargo hold", used <= 0 ? "empty" : $"{used / max * 100:0}% full", Kit.Text,
                        $"{Stringify.Volume(used)} of {Stringify.Volume(max)} used, {Stringify.Mass(ShipHolds.CargoMassKg(storage))} aboard. Fuel tanks are counted under Fuel."));
                else
                    facts.Add(new("Cargo hold", "none", Kit.Muted, "No cargo holds: it carries only its fuel."));
            }
            while (facts.Count % 3 != 0) facts.Add(new("", "", Kit.Text));

            if (ship != null && ship.TotalComponents > 0)
                facts.Add(PartsStatus(ship));
            if (e.GetView<TowView>() is { } towed && (towed.TowingEntityId ?? towed.TowedByEntityId) is { } otherEnd)
                facts.Add(new(towed.TowingEntityId != null ? "Towing" : "In tow behind", towed.TowingEntityId != null ? towed.TowingName : towed.TowedByName,
                    Kit.Accent, $"{Stringify.Mass(towed.TowedMassKg)} in tow. Select it", () => _uiState.EntityClicked(otherEnd, SystemId, MouseButtons.Primary)));
            while (facts.Count > 0 && facts[^1].Label.Length == 0) facts.RemoveAt(facts.Count - 1);
            if (!own && ship != null && ship.TotalComponents == 0 && facts.Count == 0)
                Kit.Small("Our sensors see little more than its shape.", Kit.Faint);
            Facts(facts);

            if (own)
            {
                Kit.PushInherited();
                SalvageDisplay.DisplayOwn(_system, e, _uiState);
                Kit.PopInherited();
            }
        }

/// <summary>The ship's parts as a status label: Intact, Worn, Damaged, Crippled or Disabled, with the count in the tip.</summary>
        private static Fact PartsStatus(ShipView ship)
        {
            int total = ship.TotalComponents, working = ship.OperationalComponents, down = total - working;
            double health = ship.AverageComponentHealth;
            var (word, colour, glyph) =
                working == 0 ? ("Disabled", Kit.Danger, Kit.Glyph.Cross)
                : down * 2 >= total ? ("Crippled", Kit.Danger, Kit.Glyph.Warning)
                : down > 0 ? (down == 1 ? "1 part down" : $"{down} parts down", Kit.Warning, Kit.Glyph.Warning)
                : health < 0.99 ? ("Worn", Kit.Warning, Kit.Glyph.Wrench)
                : ("Intact", Kit.Success, Kit.Glyph.Check);
            string tip = $"{working} of {total} parts working, average health {health * 100:0}%."
                + (ship.ArmorThicknessMm > 0 ? $" Armour {ship.ArmorThicknessMm:0.#} mm." : " No armour.");
            return new Fact("Condition", word, colour, tip, Glyph: glyph);
        }

        // ---- Stars ----

        private void StarGlance(EntitySnapshot e)
        {
            var star = e.GetView<StarView>();
            var mass = e.GetView<MassVolumeView>();
            if (star is { HasHabitableZone: true })
                State("Habitable zone " + StarText.HabitableZone(star), Kit.Muted,
                    "Planets orbiting in this band can hold liquid water.");
            else if (star != null)
                State("No habitable zone", Kit.Muted, star.IsBlackHole
                    ? "A black hole gives no light: its planets are frozen and solar panels make nothing."
                    : "A neutron star's light is X-rays: no distance from it is mild, and solar panels make nothing.");
            var facts = new List<Fact>();
            if (star != null)
            {
                facts.Add(new("Class", star.SpectralClass, Kit.Text, star.TypeDescription.Length > 0 ? star.TypeDescription : star.LuminosityClassDescription));
                if (!star.IsBlackHole)
                    facts.Add(new("Surface", star.SurfaceTemperatureC.ToString("#,##0") + " °C", Kit.Text));
                facts.Add(new("Luminosity", StarText.Luminosity(star.Luminosity) + (star.Luminosity > 0 ? " Sun" : ""), Kit.Text));
                if (star.HighEnergyLuminosity > 0)
                    facts.Add(new(star.IsPulsar ? "Beams" : "X-rays", StarText.Luminosity(star.HighEnergyLuminosity) + " Sun", Kit.Text, star.IsPulsar
                        ? "X-rays and radio from the two beams, averaged over a turn. A radio receiver hears them across the system."
                        : "X-rays from the hot gas falling into the black hole."));
                if (star.SpinPeriodS > 0)
                    facts.Add(new("Spin", StarText.Spin(star.SpinPeriodS), Kit.Text));
                if (star.PeakWavelengthNm > 0 && star.HasHabitableZone)
                    facts.Add(new("Best solar", star.PeakWavelengthNm.ToString("0") + " nm", Kit.Text,
                        "Peak emission wavelength. Tune solar panels near this for the best output."));
                facts.Add(new("Age", Stringify.Quantity(star.AgeYears) + " years", Kit.Text));
            }
            if (mass != null)
            {
                facts.Add(new("Mass", Stringify.CelestialMass(mass.MassKg), Kit.Text));
                facts.Add(new("Radius", Stringify.Distance(mass.RadiusMetres), Kit.Text));
            }
            Facts(facts);
            Kit.PushInherited();
            DisplaySurveyInfo();
            Kit.PopInherited();
        }

        // ---- Planets, moons and small bodies ----

        private void BodyGlance(EntitySnapshot e)
        {
            var geo = e.GetView<GeoSurveyView>();
            var colony = GetColony();
            bool ownColony = colony?.Relation == OwnerRelation.Owned;
            bool small = _bodyType is UserOrbitSettings.OrbitBodyType.Asteroid or UserOrbitSettings.OrbitBodyType.Comet;

            if (ownColony)
                State("Your colony: " + (colony!.GetView<NameView>()?.Name ?? "colony"), Kit.Muted);
            else if (geo != null)
            {
                int level = GeoSurveyUi.EffectiveLevel(geo);
                string survey = GeoSurveyUi.Summary(geo);
                if (level <= 0 && !geo.HasSurveyStarted)
                    State("Not surveyed: send a ship with a geo surveyor", Kit.Muted);
                else
                    State("Survey: " + survey, geo.HasSurveyStarted && GeoSurveyUi.StageProgressText(geo).Length > 0 ? Kit.Accent : Kit.Muted,
                        GeoSurveyUi.Tooltip(geo));
            }

            var facts = new List<Fact>();
            if (e.GetView<BodyView>() is { } body && !small)
            {
                facts.Add(new("Gravity", $"{body.GravityMetresPerSec2 / 9.81:0.##} g", Kit.Text, $"{body.GravityMetresPerSec2:0.##} m/s²."));
                facts.Add(new("Surface", $"{body.SurfaceTemperatureC:0} °C", Kit.Text));
                facts.Add(new("Day", DayText(body.DayLength), Kit.Text, body.AxialTiltDegrees != 0 ? $"Axial tilt {body.AxialTiltDegrees:0.#}°." : ""));
            }
            if (e.GetView<MassVolumeView>() is { } mass)
            {
                facts.Add(new("Mass", Stringify.CelestialMass(mass.MassKg), Kit.Text));
                facts.Add(new("Radius", Stringify.Distance(mass.RadiusMetres), Kit.Text));
            }
            if (GetParent() is { } parent)
                facts.Add(new("Orbits", parent.GetView<NameView>()?.Name ?? "?", Kit.Text, "Select it",
                    () => _uiState.EntityClicked(parent.Id, SystemId, MouseButtons.Primary)));
            Facts(facts);

            if (small)
            {
                Kit.PushInherited();
                DoomAsteroidDisplay.Display(_system, e, _uiState.GameClient?.Galaxy?.Time.GameDateTime ?? DateTime.UtcNow);
                Kit.PopInherited();
            }

            DisplayLayerSurvey(geo);
            if (!GeoSurveyUi.HasCrust(geo))
            {
                Kit.PushInherited();
                IntelDisplay.OfferLine(_system, e.Id, IntelKind.Geo, "geo chart", _uiState);
                Kit.PopInherited();
            }

            // The colony's own functions are one click on: its tile above opens its card.
            ColoniesOnBody(e);

            bool surveyed = GeoSurveyUi.HasRecon(geo);
            Kit.PushInherited();
            if (surveyed && !ownColony && e.GetView<AtmosphereView>() is { } atmosphere && ImGui.CollapsingHeader("Atmosphere##card-atmo"))
                atmosphere.Display();
            if (surveyed && e.GetView<MineralDepositsView>() is { } deposits && ImGui.CollapsingHeader("Minerals##card-minerals"))
                deposits.Display(e.Id, geo);
            DisplaySurveyInfo();
            Kit.PopInherited();
        }

        private static string DayText(TimeSpan day)
            => day.TotalHours <= 0 ? "—" : day.TotalHours < 48 ? $"{day.TotalHours:0.#} hours" : $"{day.TotalDays:0.#} days";

        /// <summary>The colonies on this body, yours first, each a tile that selects it.</summary>
        private void ColoniesOnBody(EntitySnapshot e)
        {
            if (_system == null || e.Kind == BodyKind.Colony) return;
            var own = ForeignEntities.OwnedColoniesOn(_system.Entities, e.Id);
            var foreign = ForeignEntities.ForeignColoniesOn(_system.Entities, e.Id);
            if (own.Count + foreign.Count == 0) return;
            Kit.Eyebrow("Colonies here");
            float w = (ImGui.GetContentRegionAvail().X - 8) / 2;
            int i = 0;
            var galaxy = _uiState.GameClient?.Galaxy;
            foreach (var colony in own.Concat(foreign))
            {
                if (i++ % 2 == 1) ImGui.SameLine(0, 8);
                bool mine = colony.Relation == OwnerRelation.Owned;
                string name = colony.GetView<NameView>()?.Name ?? "Colony";
                long pop = colony.GetView<ColonyView>()?.Population ?? 0;
                string now = (mine ? "yours" : galaxy != null ? ForeignEntities.FactionName(galaxy.Stances, colony.FactionId) : "another faction")
                    + (pop > 0 ? " · " + Stringify.Quantity(pop) + " people" : "");
                if (FunctionTile("colony-" + colony.Id, Kit.Glyph.Grid, name, now, Kit.Muted, w) && SystemId != null)
                    Navigation.Select(colony, SystemId);
                if (mine)
                    TutorialHighlight.Item("card-colony", colony.Id);
            }
        }

        // ---- Colonies ----

        private void ColonyGlance(EntitySnapshot e)
        {
            var view = e.GetView<ColonyView>();
            bool own = e.Relation == OwnerRelation.Owned;
            var facts = new List<Fact>();
            if (view != null)
                facts.Add(new("People", Stringify.Quantity(view.Population), Kit.Text));
            if (own)
            {
                if (e.GetView<ColonyPowerView>() is { } power)
                {
                    double balance = power.Generation_kW - power.Demand_kW;
                    facts.Add(new("Power", (balance >= 0 ? "+" : "") + Stringify.Power(balance), balance < 0 ? Kit.Danger : Kit.Text,
                        $"Makes {Stringify.Power(power.Generation_kW)}, needs {Stringify.Power(power.Demand_kW)}."));
                }
                if (e.GetView<InfrastructureView>() is { HasInstalledInfrastructure: true } infra)
                    facts.Add(new("Output", $"{infra.Efficiency * 100:0}%", infra.CapacityAvailable < 0 ? Kit.Warning : Kit.Text,
                        $"Infrastructure: {infra.CapacityRequired:N0} needed of {infra.CapacityProvided:N0} built."
                        + (infra.CapacityAvailable < 0 ? " Over capacity: build more to bring output back." : "")));
                else
                    facts.Add(new("Output", "no infrastructure", Kit.Warning, "Build infrastructure for the colony to produce."));
                if (e.GetView<IndustryView>()?.LaunchLimit is { OnSurface: true } limit && (limit.HasGroundYard || limit.Pad_kg > 0))
                {
                    string tip = LaunchLimitUi.Tip(limit);
                    var cap = LaunchLimitUi.Limiting(limit);
                    bool slipCaps = cap == LaunchLimitUi.Cap.Slip, padsCap = cap == LaunchLimitUi.Cap.Pads;
                    facts.Add(new("Largest ship", LaunchLimitUi.Largest(limit), limit.Largest_kg > 0 ? Kit.Text : Kit.Warning, tip));
                    facts.Add(new(slipCaps ? "Slip (limit)" : "Slip", LaunchLimitUi.Slip(limit), slipCaps ? Kit.Warning : Kit.Text, tip));
                    facts.Add(new(padsCap ? "Pads (limit)" : "Pads", LaunchLimitUi.Pads(limit), padsCap ? Kit.Warning : Kit.Text, tip));
                }
            }

            // State: the colony's problems in words, from its functions.
            var problems = own ? Problems(e) : new List<string>();
            if (problems.Count > 0)
                State(problems.Count == 1 ? problems[0] : $"{problems.Count} things need you: " + string.Join(", ", problems), Kit.Warning);
            else
                State(own ? "Running: nothing needs you" : "Another faction's colony", Kit.Muted);
            Facts(facts);

            if (own && view != null && SystemId != null)
            {
                var p0 = ImGui.GetCursorPosY();
                Kit.Small("Administrator", Kit.Faint);
                ImGui.SameLine(0, 10);
                ImGui.SetCursorPosY(p0 - 3);
                Kit.PushInherited();
                AdministratorChooser.Button(view, e.Id, SystemId, _uiState);
                if (_uiState.GameClient?.Galaxy is { } galaxy)
                    AdministratorChooser.Draw(galaxy, _uiState);
                Kit.PopInherited();
            }
            if (own && SystemId != null && e.GetView<OfficerSeatsView>() is { } officerSeats)
            {
                Kit.Eyebrow("Officer seats");
                OfficerSeatsDisplay.Rooms(officerSeats, e.Id, SystemId, isColony: true);
                Kit.PushInherited();
                if (_uiState.GameClient?.Galaxy is { } seatGalaxy)
                {
                    OfficerSeatsDisplay.DrawChooser(seatGalaxy, _uiState);
                    IndustrySeatDisplay.DrawChooser(seatGalaxy, _uiState, ref _headSeatRefusal);
                    MarketSeatDisplay.DrawChooser(seatGalaxy, _uiState, ref _headSeatRefusal);
                }
                Kit.PopInherited();
                if (_headSeatRefusal is { Length: > 0 })
                    Kit.Small(_headSeatRefusal, Kit.Danger);
            }
            if (own)
            {
                ColonyFunctions(e);
                Kit.PushInherited();
                SalvageDisplay.DisplayOwn(_system, e, _uiState);
                Kit.PopInherited();
            }
        }

        /// <summary>Why the last market or industry head could not be seated from the officer seats here.</summary>
        private string? _headSeatRefusal;

        /// <summary>The colony's functions with a problem, in a few words each.</summary>
        private static List<string> Problems(EntitySnapshot colony)
        {
            var list = new List<string>();
            if (colony.GetView<IndustryView>() is { } industry)
            {
                int shortJobs = industry.ProductionLines.Sum(l => l.Jobs.Count(j => j.MissingResources || j.MissingInputs.Count > 0));
                if (shortJobs > 0) list.Add(shortJobs == 1 ? "a job is short" : $"{shortJobs} jobs short");
            }
            if (EmptyPosts(colony) is > 0 and var empty)
                list.Add(empty == 1 ? "a post is empty" : $"{empty} posts empty");
            if (colony.GetView<ColonyPowerView>() is { } power && power.Generation_kW < power.Demand_kW)
                list.Add("power short");
            if (colony.GetView<CargoStorageView>() is { Stores.Count: > 0 } cargo)
            {
                double max = cargo.Stores.Sum(s => s.MaxVolume), used = max - cargo.Stores.Sum(s => s.FreeVolume);
                if (max > 0 && used / max > 0.95) list.Add("stores full");
            }
            return list;
        }

        private static int EmptyPosts(EntitySnapshot colony)
        {
            if (colony.GetView<ColonyView>() is not { } view) return 0;
            int empty = 0;
            if (view.HasAdministrativePost && view.AdministratorId < 0) empty++;
            if (view.IndustrySeatRefusal == null && colony.GetView<IndustryView>() is { IndustryHeadId: < 0 }) empty++;
            if (view.MarketSeatRefusal == null && colony.GetView<MarketView>() != null && view.MarketHeadId < 0) empty++;
            return empty;
        }

        /// <summary>A tile per function of a colony of yours: how it stands, and a click to open it on this colony.</summary>
        private void ColonyFunctions(EntitySnapshot colony)
        {
            var tiles = new List<(string, Kit.Glyph, string, string, Vector4, Action)>();
            if (colony.GetView<IndustryView>() is { } industry)
            {
                int jobs = industry.ProductionLines.Sum(l => l.Jobs.Count);
                int shortJobs = industry.ProductionLines.Sum(l => l.Jobs.Count(j => j.MissingResources || j.MissingInputs.Count > 0));
                string now = jobs == 0 ? "idle" : jobs == 1 ? "1 job" : $"{jobs} jobs";
                if (shortJobs > 0) now += $", {shortJobs} short";
                tiles.Add(("fn-prod", Kit.Glyph.Wrench, "Production", now, shortJobs > 0 ? Kit.Warning : Kit.Muted,
                    () => ProductionPanel.GetInstance().Open(colony.Id, SystemId)));
            }
            if (colony.GetView<ColonyMiningView>() is { } mining)
                tiles.Add(("fn-mine", Kit.Glyph.Pick, "Mining & Survey", mining.NumberOfMines == 1 ? "1 mine" : $"{mining.NumberOfMines:N0} mines", Kit.Muted,
                    () => MiningPanel.GetInstance().Open(colony.GetView<ColonyView>()?.PlanetEntityId)));
            if (colony.GetView<CargoStorageView>() is { Stores.Count: > 0 } cargo)
            {
                double max = cargo.Stores.Sum(st => st.MaxVolume), used = max - cargo.Stores.Sum(st => st.FreeVolume);
                tiles.Add(("fn-stock", Kit.Glyph.Box, "Stock", max > 0 ? $"{used / max * 100:0}% full" : "no storage",
                    max > 0 && used / max > 0.95 ? Kit.Warning : Kit.Muted, () => StockPanel.GetInstance().Open(colony.Id)));
            }
            if (colony.GetView<MarketView>() is { } market)
                tiles.Add(("fn-market", Kit.Glyph.Coins, "Market", $"{MarketTabDisplay.OfficeSlots(market)} of {market.Capacity} listed", Kit.Muted,
                    () => MarketPanel.GetInstance().Open(colony.Id)));
            if (colony.GetView<ColonyView>() != null)
            {
                int empty = EmptyPosts(colony);
                tiles.Add(("fn-people", Kit.Glyph.Person, "People", empty == 0 ? "all posts held" : empty == 1 ? "1 post empty" : $"{empty} posts empty",
                    empty > 0 ? Kit.Warning : Kit.Muted, () => PeoplePanel.GetInstance().Open(workforce: false)));
            }
            if (colony.GetView<ColonyPowerView>() is { } power)
            {
                double balance = power.Generation_kW - power.Demand_kW;
                tiles.Add(("fn-power", Kit.Glyph.Bolt, "Power", (balance >= 0 ? "+" : "") + Stringify.Power(balance), balance < 0 ? Kit.Danger : Kit.Muted,
                    () => PowerPanel.GetInstance().Open(colony.Id)));
            }
            if (colony.GetView<IndustryView>() is { } launching && LaunchPanel.Launches(launching))
            {
                int waiting = LaunchPanel.HullsAt(launching).Count, held = launching.Pads.Count(LaunchPanel.Held);
                tiles.Add(("fn-launch", Kit.Glyph.Launch, "Launch", held > 0 ? $"{held} held" : waiting > 0 ? $"{waiting} waiting"
                        : launching.Pads.Count == 0 ? "no launch pad" : $"{launching.Pads.Count(p => p.Free)} of {launching.Pads.Count} pads free",
                    held > 0 || launching.Pads.Count == 0 ? Kit.Warning : Kit.Muted, () => LaunchPanel.GetInstance().Open(colony.Id)));
            }
            if (tiles.Count == 0) return;
            Kit.Eyebrow("At " + (colony.GetView<NameView>()?.Name ?? "this colony"));
            Tiles(tiles);
        }

        // ---- Anything else: debris, salvage, a jump point ----

        private void OtherGlance(EntitySnapshot e)
        {
            Kit.PushInherited();
            if (e.HasView<DebrisCloudView>())
                DoomAsteroidDisplay.Display(_system, e, _uiState.GameClient?.Galaxy?.Time.GameDateTime ?? DateTime.UtcNow);
            else if (SalvageUi.IsSalvage(e))
                SalvageDisplay.Display(_system, e, _uiState);
            Kit.PopInherited();
            var facts = new List<Fact>();
            if (!e.HasView<DebrisCloudView>() && e.GetView<MassVolumeView>() is { } mass)
            {
                facts.Add(new("Mass", Stringify.Mass(mass.MassKg), Kit.Text));
                facts.Add(new("Radius", Stringify.Distance(mass.RadiusMetres), Kit.Text));
            }
            if (GetParent() is { } parent)
                facts.Add(new("Orbits", parent.GetView<NameView>()?.Name ?? "?", Kit.Text, "Select it",
                    () => _uiState.EntityClicked(parent.Id, SystemId, MouseButtons.Primary)));
            Facts(facts);
            ColoniesOnBody(e);
            Kit.PushInherited();
            if (GeoSurveyUi.ShowMinerals(e.GetView<GeoSurveyView>()) && e.GetView<MineralDepositsView>() is { } deposits
                && ImGui.CollapsingHeader("Minerals##card-minerals"))
                deposits.Display(e.Id, e.GetView<GeoSurveyView>());
            DisplaySurveyInfo();
            Kit.PopInherited();
        }

        // ---- The verbs ----

        /// <summary>Whose log the Log button shows: a ship of yours, or your colony here.</summary>
        private EntitySnapshot? LogOwner()
        {
            if (_entity == null || _commander != null) return null;
            var owner = _entity is { Kind: BodyKind.Ship, Relation: OwnerRelation.Owned } ? _entity : GetColony();
            return owner?.GetView<ShipLogView>() != null ? owner : null;
        }

        /// <summary>The verb that opens the full window, then Layout and Log where they exist.</summary>
        private void Actions()
        {
            var e = _entity!;
            bool any = false;
            ImGui.Dummy(new Vector2(0, 0));
            if (_section == Section.Overview)
            {
                if (_commander == null && e.Kind == BodyKind.Ship)
                {
                    if (e.Relation == OwnerRelation.Owned)
                    {
                        if (Kit.Button("Give orders##card-fleet", Kit.Tone.Primary, Kit.Glyph.Play))
                            FleetWindow.GetInstance().OrderShip(EntityId);
                        TutorialHighlight.Item("card-fleet", EntityId);
                        Kit.Tip("Fleets & Orders on this ship: orders, captain, cargo and its design.");
                    }
                    else if (Kit.Button("Inspect##card-inspect", Kit.Tone.Secondary, Kit.Glyph.Search))
                        FleetWindow.GetInstance().InspectShip(EntityId, SystemId);
                    any = true;
                }
                var colony = GetColony();
                if (colony?.GetView<ColonyLayoutView>() != null && colony.Relation == OwnerRelation.Owned)
                {
                    if (any) ImGui.SameLine(0, 8);
                    if (Kit.Button("Site layout##card-layout", Kit.Tone.Secondary, Kit.Glyph.Grid))
                        ColonyLayoutWindow.GetInstance().Open(colony.Id, SystemId);
                    Kit.Tip("The colony's site in 3D, over the map (Esc to come back).");
                    any = true;
                }
                if (e.GetView<JumpPointView>() is { } jump)
                {
                    if (any) ImGui.SameLine(0, 8);
                    JumpDestinationButton(jump);
                    any = true;
                }
            }
            if (LogOwner() != null)
            {
                if (any) ImGui.SameLine(0, 8);
                bool log = _section == Section.Log;
                if (Kit.Button(log ? "Back to overview##card-log" : "Log##card-log", Kit.Tone.Ghost, log ? Kit.Glyph.ChevronLeft : Kit.Glyph.List))
                    _section = log ? Section.Overview : Section.Log;
                any = true;
            }
            if (!any)
            {
                // Nothing to open: the pad keeps the card's bottom edge off the last line.
                ImGui.Dummy(new Vector2(0, 0));
            }
        }

        /// <summary>Shows the system on the other side of the jump point, on the paired jump point when we know it. Disabled,
        /// and naming nothing, while we do not know where the point leads (no ship of ours has been through).</summary>
        private void JumpDestinationButton(JumpPointView jump)
        {
            var destination = jump.DestinationSystemId is { } id ? _uiState.GameClient?.Galaxy.GetSystem(id) : null;
            if (destination == null)
            {
                Kit.Button(JumpPointUi.Unexplored + "##card-jump", Kit.Tone.Secondary, Kit.Glyph.Galaxy, enabled: false);
                Kit.Tip("No ship of ours has been through yet. Send one with a jump drive to see where it leads.");
                return;
            }
            if (Kit.Button($"View {destination.Name}##card-jump", Kit.Tone.Primary, Kit.Glyph.Galaxy))
            {
                if (jump.DestinationJumpPointId is { } farSide)
                    Navigation.Focus(farSide, destination.SystemId);
                else
                    _uiState.SetActiveSystem(destination.SystemId);
            }
            Kit.Tip("Show the system on the other side of this jump point on the map.");
        }

        public static float MaxLaidOutHeight(float minHeight, float workHeight, float margin = 8f)
            => Math.Max(minHeight, Math.Max(0f, workHeight) - margin);

        /// <summary>Clamp the measured card height so it never throws when max &lt; min.</summary>
        public static float ClampLaidOutHeight(float actual, float minHeight, float workHeight, float margin = 8f)
        {
            float maxHeight = MaxLaidOutHeight(minHeight, workHeight, margin);
            if (actual < minHeight)
                return minHeight;
            if (actual > maxHeight)
                return maxHeight;
            return actual;
        }

        private EntitySnapshot? GetParent()
        {
            return _entity?.GetView<PositionView>()?.ParentId is { } parentId
                ? _system?.GetEntity(parentId)
                : null;
        }

        /// <summary>
        /// Resolves the colony associated with this body — either this entity itself, or the
        /// owned colony sitting on it.
        /// </summary>
        private EntitySnapshot? GetColony()
        {
            if (_entity == null || _system == null) return null;
            if (_entity.Kind == BodyKind.Colony) return _entity;

            return _system.Entities.FirstOrDefault(e => e.Kind == BodyKind.Colony
                && e.Relation == OwnerRelation.Owned
                && e.GetView<ColonyView>()?.PlanetEntityId == _entity.Id);
        }

        private CommanderSnapshot? FindCommander()
        {
            if (_entity == null)
                return null;
            var people = _uiState.GameClient?.Galaxy?.Commanders;
            if (people == null)
                return null;
            foreach (var person in people)
            {
                if (person.Id == _entity.Id)
                    return person;
            }
            return null;
        }

        private void DisplayLog()
        {
            var owner = _entity!.Kind == BodyKind.Ship ? _entity : GetColony();
            if (ImGui.BeginChild("##card-log", new Vector2(0, 320f)))
                ShipLogDisplay.Draw(owner, _uiState.GameSettings.ShipLogFilter, ref _logShownId, ref _logShownCount);
            ImGui.EndChild();
        }

        /// <summary>Forking survey tree for this body's ship stages, colony-infrastructure gate, and facility layers.</summary>
        private void DisplayLayerSurvey(GeoSurveyView? geo)
        {
            if (geo == null) return;
            Kit.Eyebrow("Survey");
            ImGui.Indent();
            var colony = GetColony();
            var infrastructure = colony?.GetView<InfrastructureView>();
            var treeColony = new SurveyTreeColony(
                IsColonizable: _entity?.HasView<ColonizableView>() == true,
                HasColony: colony != null,
                HasInstalledInfrastructure: infrastructure is { HasInstalledInfrastructure: true },
                GroundSurveyStationLayers: infrastructure?.GroundSurveyStationLayers);
            var treeModel = GeoSurveyUi.BuildTree(geo, treeColony);
            var treeOrigin = ImGui.GetCursorScreenPos();
            float treeAvail = ImGui.GetContentRegionAvail().X;
            bool showColonize = ColonizeAction.CanColonize(_entity, colony != null);
            // The Colonize node is part of the survey tree (Surface → Colonize → Infra). When the
            // player can found a colony here, the card's Colonize button takes the place of that
            // node's label, so the button adds no height to the card.
            SurveyProgressTree.Draw("##survey-tree", treeModel, _accentColor,
                showColonize ? SurveyTreeIds.Colonize : null);
            if (showColonize)
            {
                var afterTree = ImGui.GetCursorScreenPos();
                var layout = SurveyProgressTree.Arrange(treeModel, ImGui.CalcTextSize, treeAvail, ImGui.GetFontSize());
                var colonize = layout.Node(SurveyTreeIds.Colonize);
                bool placed = colonize is { };
                if (colonize is { } node)
                {
                    // SmallButton draws with zero vertical frame padding, so it is as tall as the label.
                    var textSize = ImGui.CalcTextSize("Colonize");
                    float buttonWidth = textSize.X + ImGui.GetStyle().FramePadding.X * 2f;
                    float labelCentreX = node.LabelPos.X + node.LabelSize.X * 0.5f;
                    ImGui.SetCursorScreenPos(new Vector2(
                        treeOrigin.X + labelCentreX - buttonWidth * 0.5f,
                        treeOrigin.Y + node.LabelPos.Y));
                }
                // Same action as the System window's Colonize button.
                // Primary call to action: solid accent blue, brighter on hover, light border,
                // white text. SmallButton keeps it as tall as the label it replaces.
                ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.16f, 0.45f, 0.85f, 1f));
                ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.28f, 0.58f, 1f, 1f));
                ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.10f, 0.36f, 0.72f, 1f));
                ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 1f, 1f, 1f));
                ImGui.PushStyleColor(ImGuiCol.Border, new Vector4(0.62f, 0.80f, 1f, 0.9f));
                ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1f);
                ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 3f);
                if (ImGui.SmallButton("Colonize##card-colonize"))
                    ColonizeAction.Submit(_uiState.GameClient, _entity!.Id);
                ImGui.PopStyleVar(2);
                ImGui.PopStyleColor(5);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Found a colony on this body");
                TutorialHighlight.Item("card-colonize", _entity!.Id);
                if (placed)
                    ImGui.SetCursorScreenPos(afterTree);
                else
                    ImGui.Spacing();
            }
            if (GeoSurveyUi.IsCappedBelowCrust(geo))
            {
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                ImGui.TextUnformatted("Ships are limited to the Surface survey until Crust Survey is researched and a Crust Surveyor is fitted.");
                ImGui.PopStyleColor();
            }
            ImGui.Unindent();
        }

        private void DisplaySurveyInfo()
        {
            if (_entity?.GetView<GravSurveyView>() is { } gravSurvey && _system != null)
            {
                Displays.GravitationalAnomlay(gravSurvey, _entity, _system, _uiState);
            }
        }
    }
}
