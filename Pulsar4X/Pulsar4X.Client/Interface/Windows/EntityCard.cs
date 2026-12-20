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

        // Re-resolved each frame: system snapshots are replaced wholesale by server pushes.
        private EntitySnapshot? _entity;
        private IClientSystem? _system;
        private UserOrbitSettings.OrbitBodyType _bodyType;
        private CommanderSnapshot? _commander;

        private Vector4 _accentColor;

        // Animation constants
        private const float AnimationDuration = 0.2f; // seconds
        private const float RightMargin = 4f;

        enum Section { Overview, Log }
        private Section _section = Section.Overview;
        private int _logShownId = -1;
        private int _logShownCount;
        private const float DetailWidth = 420f;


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

        private Vector4 GetAccentColor()
        {
            return _bodyType switch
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

            // Don't render if fully closed. Wide mode covers the pane's place, so the card waits under it.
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

            // The card is the detail pane: it hugs its summary and hangs from under the map's filter bar, left of the
            // Navigator, sliding out from the Navigator's edge.
            float width = DetailWidth;
            var work = ImGui.GetMainViewport();
            float top = Math.Max(work.WorkPos.Y, StatusStrip.Bottom) + DockLayout.DetailTopOffset;
            float workHeight = Math.Max(0f, DockLayout.Bottom - top);
            float maxHeight = MaxLaidOutHeight(48f, workHeight);
            float paneRight = work.WorkPos.X + work.WorkSize.X - Navigator.Width;
            float finalX = paneRight - width - RightMargin;
            float currentX = paneRight + (finalX - paneRight) * _animationProgress;
            float y = top;
            _flags = ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.AlwaysAutoResize;
            ImGui.SetNextWindowSizeConstraints(new Vector2(width, 48f), new Vector2(width, maxHeight));
            ImGui.SetNextWindowPos(new Vector2(currentX, y), ImGuiCond.Always);
            ImGui.SetNextWindowBgAlpha(0.85f);

            var accentColor = GetAccentColor();

            // Remove window border
            ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);

            // Accent-colored collapsing headers
            ImGui.PushStyleColor(ImGuiCol.Header,
                new Vector4(accentColor.X * 0.15f, accentColor.Y * 0.15f, accentColor.Z * 0.15f, 0.5f));
            ImGui.PushStyleColor(ImGuiCol.HeaderHovered,
                new Vector4(accentColor.X * 0.25f, accentColor.Y * 0.25f, accentColor.Z * 0.25f, 0.7f));
            ImGui.PushStyleColor(ImGuiCol.HeaderActive,
                new Vector4(accentColor.X * 0.2f, accentColor.Y * 0.2f, accentColor.Z * 0.2f, 0.8f));

            // Track if window is closed via the X button
            bool windowOpen = true;
            string kindLabel = _commander != null ? _commander.Kind.ToString() : _bodyType.ToDescription();
            using (var w = Window.Scope(Title + " (" + kindLabel + ")" + "###" + EntityId, ref windowOpen, _flags))
            {
                if (w.Visible)
                {
                    _accentColor = accentColor;
                    DrawWindowAccents(accentColor);
                    DisplayHeader(accentColor);
                    if (DisplaySectionRow() == Section.Log)
                        DisplayLog();
                    else
                        DisplayContent();
                }
            }

            ImGui.PopStyleColor(3);
            ImGui.PopStyleVar();

            // Handle close button click
            if (!windowOpen && _animationState != AnimationState.Closing)
            {
                SetActive(false);
            }
        }

        /// <summary>
        /// Upper bound for the card height: at least <paramref name="minHeight"/>, even when the
        /// work area is missing or shorter than that (WorkSize.Y can be 0, which used to make
        /// Math.Clamp throw because max &lt; min).
        /// </summary>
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

        private void DrawWindowAccents(Vector4 accentColor)
        {
            var drawList = ImGui.GetWindowDrawList();
            var winPos = ImGui.GetWindowPos();
            var winSize = ImGui.GetWindowSize();

            // Top accent strip
            drawList.AddRectFilled(
                winPos,
                new Vector2(winPos.X + winSize.X, winPos.Y + 3f),
                ImGui.ColorConvertFloat4ToU32(accentColor));
        }

        private void DisplayHeader(Vector4 accentColor)
        {
            var drawList = ImGui.GetWindowDrawList();
            var winPos = ImGui.GetWindowPos();
            var winSize = ImGui.GetWindowSize();
            var contentStart = ImGui.GetCursorScreenPos();
            float startLocalY = ImGui.GetCursorPosY();
            float pinBtnSize = 16f;

            // Measure title line height with the header font
            ImGui.PushFont(Styles.MediumFont, 16f);
            float titleLineHeight = ImGui.GetTextLineHeight();
            ImGui.PopFont();

            // Entity subtitle (ship class, spectral type, body sub-type)
            string subtitle = GetEntitySubtitle();
            bool hasSubtitle = subtitle.Length > 0;

            // Second row always reserved for subtitle text + action buttons
            float textLineHeight = ImGui.GetTextLineHeight();
            float btnTotalHeight = pinBtnSize + ImGui.GetStyle().FramePadding.Y * 2;
            float secondRowHeight = Math.Max(textLineHeight, btnTotalHeight) + 4f;

            // Header dimensions
            float headerPad = 8f;
            float headerContentHeight = titleLineHeight + secondRowHeight;
            float headerTop = contentStart.Y - headerPad;
            float headerBottom = contentStart.Y + headerContentHeight + headerPad;

            // Header background (dark tinted with entity accent color)
            drawList.AddRectFilled(
                new Vector2(winPos.X, headerTop),
                new Vector2(winPos.X + winSize.X, headerBottom),
                ImGui.ColorConvertFloat4ToU32(
                    new Vector4(accentColor.X * 0.12f, accentColor.Y * 0.12f, accentColor.Z * 0.12f, 0.6f)));

            // Left accent bar
            drawList.AddRectFilled(
                new Vector2(winPos.X, headerTop),
                new Vector2(winPos.X + 3f, headerBottom),
                ImGui.ColorConvertFloat4ToU32(accentColor));

            // Bottom accent line
            drawList.AddLine(
                new Vector2(winPos.X, headerBottom),
                new Vector2(winPos.X + winSize.X, headerBottom),
                ImGui.ColorConvertFloat4ToU32(
                    new Vector4(accentColor.X, accentColor.Y, accentColor.Z, 0.4f)),
                1f);

            // Row 1: Title (left) + action buttons (right)
            float framePadX = ImGui.GetStyle().FramePadding.X * 2;
            float btnSpacing = 4f;
            float closeBtnWidth = pinBtnSize + framePadX;
            float pinBtnWidth = pinBtnSize + framePadX;
            float zoomBtnWidth = pinBtnSize + framePadX;
            string keepLabel = Kept ? "Kept" : "Keep";
            float keepBtnWidth = ImGui.CalcTextSize("Kept").X + framePadX;
            float totalBtnsWidth = keepBtnWidth + btnSpacing + zoomBtnWidth + btnSpacing + pinBtnWidth + btnSpacing + closeBtnWidth;
            float btnX = winSize.X - ImGui.GetStyle().WindowPadding.X - totalBtnsWidth;
            float btnY = startLocalY + (titleLineHeight - btnTotalHeight) * 0.5f;

            ImGui.PushFont(Styles.MediumFont, 16f);
            ImGui.Text(Title.ToUpper());
            ImGui.PopFont();

            // Keep, zoom-to-this, then pin, then close (right-aligned on row 1)
            ImGui.SetCursorPos(new Vector2(btnX, btnY + (btnTotalHeight - ImGui.GetFrameHeight()) * 0.5f));
            ImGui.PushID(EntityId);
            bool wasKept = Kept;
            if (wasKept)
                ImGui.PushStyleColor(ImGuiCol.Button, ImGui.GetStyle().Colors[(int)ImGuiCol.ButtonActive]);
            if (ImGui.Button(keepLabel + "##headerkeep", new Vector2(keepBtnWidth, 0)))
                Kept = !Kept;
            if (wasKept)
                ImGui.PopStyleColor();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(Kept
                    ? "This pane stays on this entity while you select others. Click to let it follow the selection again."
                    : "Keep this pane on this entity while you select others on the map or in the Navigator.");
            ImGui.SameLine(0, btnSpacing);
            ImGui.SetCursorPosY(btnY);
            ImGui.PushStyleColor(ImGuiCol.Button, Styles.InvisibleColor);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered,
                new Vector4(accentColor.X * 0.3f, accentColor.Y * 0.3f, accentColor.Z * 0.3f, 0.5f));
            ImGui.PushStyleColor(ImGuiCol.ButtonActive,
                new Vector4(accentColor.X * 0.4f, accentColor.Y * 0.4f, accentColor.Z * 0.4f, 0.7f));
            if (ImGui.ImageButton("##headerzoom", _uiState.Img_ZoomToThis().ToTextureRef(), new Vector2(pinBtnSize, pinBtnSize)))
            {
                if (_entity != null)
                    MapZoomTo.ZoomAndPin(_uiState, new EntityState(_entity, SystemId));
            }
            TutorialHighlight.Item("card-zoom", EntityId);
            ImGui.PopStyleColor(3);
            if (ImGui.IsItemHovered())
                DisplayHelpers.SetTooltipUnformatted(GlobalUIState.NamesForMenus[typeof(ZoomToThisBlankMenuHelper)]);

            ImGui.SameLine(0, btnSpacing);
            ImGui.PushStyleColor(ImGuiCol.Button, Styles.InvisibleColor);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered,
                new Vector4(accentColor.X * 0.3f, accentColor.Y * 0.3f, accentColor.Z * 0.3f, 0.5f));
            ImGui.PushStyleColor(ImGuiCol.ButtonActive,
                new Vector4(accentColor.X * 0.4f, accentColor.Y * 0.4f, accentColor.Z * 0.4f, 0.7f));
            if (ImGui.ImageButton("##headerpin", _uiState.Img_Pin().ToTextureRef(), new Vector2(pinBtnSize, pinBtnSize)))
            {
                _uiState.Camera.PinToEntity(EntityId, SystemId, _uiState);
            }
            TutorialHighlight.Item("card-pin", EntityId);
            ImGui.PopStyleColor(3);
            if (ImGui.IsItemHovered())
                DisplayHelpers.SetTooltipUnformatted(GlobalUIState.NamesForMenus[typeof(PinCameraBlankMenuHelper)]);

            // Close button
            ImGui.SameLine(0, btnSpacing);
            ImGui.PushStyleColor(ImGuiCol.Button, Styles.InvisibleColor);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered,
                new Vector4(0.8f, 0.2f, 0.2f, 0.5f));
            ImGui.PushStyleColor(ImGuiCol.ButtonActive,
                new Vector4(0.9f, 0.1f, 0.1f, 0.7f));
            if (ImGui.Button("X##headerclose", new Vector2(pinBtnSize + framePadX, pinBtnSize + ImGui.GetStyle().FramePadding.Y * 2)))
            {
                SetActive(false);
                Kept = false;
            }
            ImGui.PopStyleColor(3);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Close");
            ImGui.PopID();

            // Row 2: Subtitle (left) + type label (right)
            float secondRowY = startLocalY + titleLineHeight;
            ImGui.SetCursorPosY(secondRowY);

            if (hasSubtitle)
            {
                ImGui.PushStyleColor(ImGuiCol.Text,
                    new Vector4(accentColor.X * 0.8f, accentColor.Y * 0.8f, accentColor.Z * 0.8f, 0.6f));
                ImGui.Text(subtitle);
                ImGui.PopStyleColor();
            }


            // Ensure cursor is past the header background. SetCursorPos past the last
            // submitted item asserts unless a later item grows the window. A person, or
            // any other sparse entity, may submit nothing after this header.
            float headerLocalBottom = startLocalY + headerContentHeight + headerPad * 2;
            if (ImGui.GetCursorPosY() < headerLocalBottom)
                ImGui.SetCursorPosY(headerLocalBottom);
            ImGui.Dummy(Vector2.Zero);
        }

        private string GetEntitySubtitle()
        {
            if (_entity == null) return "";

            if (_commander != null)
            {
                string rank = _commander.RankName ?? "Rank " + _commander.Rank;
                return rank;
            }
            if (_entity.GetView<ShipView>() is { } ship)
                return ship.DesignName;
            if (_entity.GetView<StarView>() is { } star)
                return star.SpectralClass;
            if (_entity.GetView<BodyView>() is { } body)
            {
                if (GetParent() is { } parent)
                    return "Orbiting: " + (parent.GetView<NameView>()?.Name ?? "Unknown");
                return body.BodyType;
            }
            return "";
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

        private void DisplayCommander(CommanderSnapshot person)
        {
            var now = _uiState.GameClient?.Galaxy?.Time.GameDateTime ?? DateTime.UtcNow;
            DisplayHelpers.PersonCard(_uiState, person, now);
            DisplayOrders();
        }

        /// <summary>
        /// Overview, Layout and Log for a colony or ship of yours (or a body with your colony on it). Layout opens the colony's
        /// 3D site wide over the map. Returns the section to draw.
        /// </summary>
        private Section DisplaySectionRow()
        {
            if (_entity == null || _commander != null)
                return Section.Overview;
            var colony = GetColony();
            bool ownShip = _entity.Kind == BodyKind.Ship && _entity.Relation == OwnerRelation.Owned;
            bool hasLog = (ownShip ? _entity : colony)?.GetView<ShipLogView>() != null;
            bool hasLayout = colony?.GetView<ColonyLayoutView>() != null;
            if (!hasLog && !hasLayout)
                return Section.Overview;

            SectionButton(Section.Overview, "Overview");
            if (hasLayout)
            {
                ImGui.SameLine(0, 3);
                if (ImGui.SmallButton("Layout##card-section"))
                {
                    if (SystemId != null)
                        ColonyLayoutWindow.GetInstance().Open(colony!.Id, SystemId);
                }
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("The colony's site in 3D, over the map (Esc to come back)");
            }
            if (hasLog)
            {
                ImGui.SameLine(0, 3);
                SectionButton(Section.Log, "Log");
            }
            ImGui.Spacing();
            return _section;
        }

        private void SectionButton(Section section, string label)
        {
            bool on = _section == section;
            if (on)
                ImGui.PushStyleColor(ImGuiCol.Button, ImGui.GetStyle().Colors[(int)ImGuiCol.ButtonActive]);
            if (ImGui.SmallButton(label + "##card-section"))
                _section = section;
            if (on)
                ImGui.PopStyleColor();
        }

        private void DisplayLog()
        {
            var owner = _entity!.Kind == BodyKind.Ship ? _entity : GetColony();
            if (ImGui.BeginChild("##card-log", new Vector2(0, 320f)))
                ShipLogDisplay.Draw(owner, _uiState.GameSettings.ShipLogFilter, ref _logShownId, ref _logShownCount);
            ImGui.EndChild();
        }

        /// <summary>One row per function for a colony of yours: what it holds there now, and a click to open it on this colony.</summary>
        private void DisplayColonyFunctionLinks(EntitySnapshot colony)
        {
            SectionLabel("At " + (colony.GetView<NameView>()?.Name ?? "this colony"));
            if (!ImGui.BeginTable("##card-links", 2, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
                return;
            ImGui.TableSetupColumn("Function", ImGuiTableColumnFlags.None, 0.4f);
            ImGui.TableSetupColumn("Now", ImGuiTableColumnFlags.None, 0.6f);

            if (colony.GetView<IndustryView>() is { } industry)
            {
                int jobs = industry.ProductionLines.Sum(l => l.Jobs.Count);
                int shortJobs = industry.ProductionLines.Sum(l => l.Jobs.Count(j => j.MissingResources || j.MissingInputs.Count > 0));
                string now = jobs == 0 ? "idle" : jobs == 1 ? "1 job" : $"{jobs} jobs";
                if (shortJobs > 0)
                    now += $", {shortJobs} short";
                if (LinkRow("Production", now, shortJobs > 0))
                    ProductionPanel.GetInstance().Open(colony.Id, SystemId);
            }
            if (colony.GetView<ColonyMiningView>() is { } mining)
            {
                if (LinkRow("Mining & Survey", mining.NumberOfMines == 1 ? "1 mine" : $"{mining.NumberOfMines:N0} mines", false))
                    MiningPanel.GetInstance().Open(colony.GetView<ColonyView>()?.PlanetEntityId);
            }
            if (colony.GetView<CargoStorageView>() is { } cargo && cargo.Stores.Count > 0)
            {
                double max = cargo.Stores.Sum(st => st.MaxVolume);
                double used = max - cargo.Stores.Sum(st => st.FreeVolume);
                string fill = max > 0 ? $"{used / max * 100:0}% full" : "no storage";
                if (LinkRow("Stock & Logistics", fill, max > 0 && used / max > 0.95))
                    StockPanel.GetInstance().Open(colony.Id);
            }
            if (colony.GetView<MarketView>() is { } market)
            {
                if (LinkRow("Market", $"{MarketTabDisplay.OfficeSlots(market)} / {market.Capacity} listed", false))
                    MarketPanel.GetInstance().Open(colony.Id);
            }
            if (colony.GetView<ColonyView>() is { } colonyView)
            {
                int empty = 0;
                if (colonyView.HasAdministrativePost && colonyView.AdministratorId < 0) empty++;
                if (colony.GetView<IndustryView>() is { IndustryHeadId: < 0 }) empty++;
                if (colony.GetView<MarketView>() != null && colonyView.MarketHeadId < 0) empty++;
                string people = empty == 0 ? "all posts held" : empty == 1 ? "1 post empty" : $"{empty} posts empty";
                if (LinkRow("People", people, empty > 0))
                    PeoplePanel.GetInstance().Open(workforce: false);
            }
            if (colony.GetView<ColonyPowerView>() is { } power)
            {
                double balance = power.Generation_kW - power.Demand_kW;
                if (LinkRow("Power", (balance >= 0 ? "+" : "") + Stringify.Power(balance), balance < 0))
                    PowerPanel.GetInstance().Open(colony.Id);
            }
            ImGui.EndTable();
        }

        /// <summary>For a ship of yours: its orders, and its fire control and production when it has them.</summary>
        private void DisplayShipFunctionLinks(EntitySnapshot ship)
        {
            if (!ImGui.BeginTable("##card-links", 2, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
                return;
            ImGui.TableSetupColumn("Function", ImGuiTableColumnFlags.None, 0.4f);
            ImGui.TableSetupColumn("Now", ImGuiTableColumnFlags.None, 0.6f);
            int orders = ship.GetView<OrdersView>()?.Orders.Count ?? 0;
            if (LinkRow("Fleets & Orders", orders == 0 ? "no orders" : orders == 1 ? "1 order" : $"{orders} orders", false))
                FleetWindow.GetInstance().ShowOrders(ship.Id);
            if (ship.GetView<FireControlView>() is { FireControls.Count: > 0 } fire)
            {
                if (LinkRow("Defence", fire.FireControls.Count == 1 ? "1 fire control" : $"{fire.FireControls.Count} fire controls", false))
                    DefencePanel.GetInstance().Open(ship.Id);
            }
            if (ship.GetView<IndustryView>() is { ProductionLines.Count: > 0 } || ship.GetView<ConstructionView>() != null)
            {
                if (LinkRow("Production", "lines and construction", false))
                    ProductionPanel.GetInstance().Open(ship.Id, SystemId);
            }
            ImGui.EndTable();
        }

        private static bool LinkRow(string label, string now, bool warn)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            bool clicked = ImGui.Selectable(label + "##link", false, ImGuiSelectableFlags.SpanAllColumns);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Open " + label + " here");
            ImGui.TableNextColumn();
            if (warn)
                Finances.ColouredText(Styles.BadColor, now);
            else
                Finances.ColouredText(ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled], now);
            return clicked;
        }

        private void DisplayContent()
        {
            if (_entity == null) return;

            if (_commander != null)
            {
                DisplayCommander(_commander);
                return;
            }

            // A foreign contact: what our sensors make of it (identification ladder, estimates, its spectrum).
            if (_entity.GetView<ContactView>() is { } contact)
                SensorContactPanel.Display(contact);

            switch (_bodyType)
            {
                case UserOrbitSettings.OrbitBodyType.Ship:
                    DisplayShipContent();
                    break;
                case UserOrbitSettings.OrbitBodyType.Star:
                    DisplayStarContent();
                    break;
                case UserOrbitSettings.OrbitBodyType.Planet:
                case UserOrbitSettings.OrbitBodyType.DwarfPlanet:
                case UserOrbitSettings.OrbitBodyType.Moon:
                    DisplaySystemBodyContent();
                    break;
                case UserOrbitSettings.OrbitBodyType.Asteroid:
                case UserOrbitSettings.OrbitBodyType.Comet:
                    DisplaySmallBodyContent();
                    break;
                case UserOrbitSettings.OrbitBodyType.Colony:
                    DisplayColonyContent();
                    break;
                default:
                    DisplayGenericContent();
                    break;
            }

            if (GetColony() is { Relation: OwnerRelation.Owned } colony)
                DisplayColonyFunctionLinks(colony);
            else if (_entity is { Kind: BodyKind.Ship, Relation: OwnerRelation.Owned } ship)
                DisplayShipFunctionLinks(ship);
        }

        /// <summary>The colonies on this body, yours and other factions', each a link that selects it.</summary>
        private void DisplayColonyManagementLinks()
        {
            if (_entity == null || _system == null || _entity.Kind == BodyKind.Colony) return;

            var ownedOnBody = ForeignEntities.OwnedColoniesOn(_system.Entities, _entity.Id);
            var foreignOnBody = ForeignEntities.ForeignColoniesOn(_system.Entities, _entity.Id);
            if (ownedOnBody.Count > 0)
            {
                ImGui.TextUnformatted("Your colonies");
                foreach (var colony in ownedOnBody)
                {
                    string name = colony.GetView<NameView>()?.Name ?? "Colony";
                    if (ImGui.Button(name + "##colony-link-" + colony.Id, new Vector2(ImGui.GetContentRegionAvail().X, 0)) && SystemId != null)
                        Navigation.Select(colony, SystemId);
                    TutorialHighlight.Item("card-colony", colony.Id);
                }
            }

            if (foreignOnBody.Count > 0)
            {
                ImGui.TextUnformatted("Other factions");
                foreach (var colony in foreignOnBody)
                {
                    string name = colony.GetView<NameView>()?.Name ?? "Colony";
                    if (ImGui.Button(name + "##foreign-colony-link-" + colony.Id, new Vector2(ImGui.GetContentRegionAvail().X, 0)) && SystemId != null)
                        Navigation.Select(colony, SystemId);
                }
            }
        }

        // --- Shared Helpers ---

        private void DisplayOrbitInfo()
        {
            var parent = GetParent();
            if (parent == null) return;

            ImGui.Columns(2, "##orbit-info", true);
            if (_entity!.GetView<WarpMovingView>() is { } warping)
            {
                DisplayHelpers.PrintRow("Warping", Stringify.Velocity(warping.SpeedMps));
            }
            else
            {
                DisplayHelpers.PrintFormattedCell("Orbiting");
                if (ImGui.SmallButton(parent.GetView<NameView>()?.Name ?? "Unknown"))
                {
                    _uiState.EntityClicked(parent.Id, _uiState.SelectedStarSystemId, MouseButtons.Primary);
                }
                ImGui.NextColumn();
                ImGui.Separator();
            }
            ImGui.Columns(1);
        }

        private void DisplayOrders()
        {
            var orders = _entity?.GetView<OrdersView>()?.Orders;
            if (orders == null || orders.Count == 0) return;

            if (ImGui.CollapsingHeader("Actions", ImGuiTreeNodeFlags.DefaultOpen))
            {
                if (ImGui.BeginTable("OrdersTable", 3, Styles.TableFlags))
                {
                    ImGui.TableSetupColumn("#", ImGuiTableColumnFlags.WidthStretch, 0.1f);
                    ImGui.TableSetupColumn("Order", ImGuiTableColumnFlags.WidthStretch, 0.3f);
                    ImGui.TableSetupColumn("Details", ImGuiTableColumnFlags.WidthStretch, 0.6f);
                    ImGui.TableHeadersRow();

                    for (int i = 0; i < orders.Count; i++)
                    {
                        ImGui.TableNextColumn();
                        ImGui.Text((i + 1).ToString());
                        ImGui.TableNextColumn();
                        ImGui.Text(orders[i].Name);
                        if (ImGui.IsItemHovered())
                        {
                            ImGui.BeginTooltip();
                            ImGui.Text("IsRunning: " + orders[i].IsRunning);
                            ImGui.Text("IsFinished: " + orders[i].IsFinished);
                            ImGui.EndTooltip();
                        }
                        ImGui.TableNextColumn();
                        ImGui.Text(orders[i].Details);
                    }

                    ImGui.EndTable();
                }
            }
        }

        /// <summary>Forking survey tree for this body's ship stages, colony-infrastructure gate, and facility layers.</summary>
        private void DisplayLayerSurvey(GeoSurveyView? geo)
        {
            if (geo == null) return;
            SectionLabel("SURVEY");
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

        private void DisplayProgressIndicator()
        {
            if (_entity == null) return;

            var colony = GetColony();

            // The survey tree lives in DisplayLayerSurvey and stays visible after a colony is
            // established, because mantle and seabed surveys happen on an installed colony.
            // This method only shows the live infrastructure overview once the colony is online.
            var infrastructure = colony?.GetView<InfrastructureView>();
            if (colony != null && infrastructure is { HasInstalledInfrastructure: true })
                DisplayInfrastructureOverview(colony, infrastructure);
        }

        private void DisplayInfrastructureOverview(EntitySnapshot colony, InfrastructureView infrastructure)
        {
            bool overCapacity = infrastructure.CapacityAvailable < 0;

            string colonyName = colony.GetView<NameView>()?.Name ?? "";
            SectionLabel(string.IsNullOrWhiteSpace(colonyName) ? "COLONY" : colonyName.ToUpperInvariant());

            // Single-line overview: capacity used vs provided, and the resulting output.
            // TextUnformatted: the literal '%' would be read as a printf specifier by ImGui.Text.
            string summary = $"{infrastructure.CapacityRequired:N0} / {infrastructure.CapacityProvided:N0} capacity"
                + $" · {infrastructure.Efficiency * 100:0}% output";

            const float cardPadding = 8f;
            float cardHeight = cardPadding * 2f + ImGui.GetTextLineHeightWithSpacing() * 2f;

            ImGui.PushStyleColor(ImGuiCol.ChildBg,
                new Vector4(_accentColor.X, _accentColor.Y, _accentColor.Z, 0.06f));
            ImGui.PushStyleColor(ImGuiCol.Border,
                new Vector4(_accentColor.X, _accentColor.Y, _accentColor.Z, 0.35f));
            ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 4f);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(cardPadding, cardPadding));

            if (ImGui.BeginChild("##infra-card", new Vector2(0f, cardHeight),
                ImGuiChildFlags.Borders, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
            {
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                ImGui.TextUnformatted("Infrastructure");
                ImGui.PopStyleColor();

                ImGui.PushStyleColor(ImGuiCol.Text, overCapacity ? Styles.BadColor : Styles.DescriptiveColor);
                ImGui.TextUnformatted(summary);
                ImGui.PopStyleColor();
            }
            ImGui.EndChild();

            ImGui.PopStyleVar(2);
            ImGui.PopStyleColor(2);
        }

        // --- Layout Helpers ---

        private void SectionLabel(string label)
        {
            ImGui.Spacing();
            var drawList = ImGui.GetWindowDrawList();
            var pos = ImGui.GetCursorScreenPos();
            float availWidth = ImGui.GetContentRegionAvail().X;
            var labelSize = ImGui.CalcTextSize(label);
            float lineY = pos.Y + labelSize.Y * 0.5f;

            ImGui.PushStyleColor(ImGuiCol.Text,
                new Vector4(_accentColor.X * 0.7f, _accentColor.Y * 0.7f, _accentColor.Z * 0.7f, 0.8f));
            ImGui.TextUnformatted(label);
            ImGui.PopStyleColor();

            drawList.AddLine(
                new Vector2(pos.X + labelSize.X + 8f, lineY),
                new Vector2(pos.X + availWidth, lineY),
                ImGui.ColorConvertFloat4ToU32(
                    new Vector4(_accentColor.X, _accentColor.Y, _accentColor.Z, 0.15f)));
        }

        private Vector4 GetHealthColor(float value)
        {
            if (value >= 0.75f) return Styles.GoodColor;
            if (value >= 0.50f) return Styles.OkColor;
            if (value >= 0.25f) return Styles.MediocreColor;
            return Styles.BadColor;
        }

        private void DrawRadialIndicator(
            ImDrawListPtr drawList, Vector2 center, float radius, float ringThickness,
            float value, string label, string centerText, bool isPlaceholder,
            string? extraTooltip = null)
        {
            RadialIndicator.Draw(drawList, center, radius, ringThickness, value, label, centerText,
                isPlaceholder, _accentColor, GetHealthColor(value), extraTooltip);
        }

        private void DisplayShipStatusRow()
        {
            float radius = 22f;
            float ringThickness = 4f;
            float indicatorSpacing = 16f;
            float indicatorWidth = radius * 2f + indicatorSpacing;
            float availWidth = ImGui.GetContentRegionAvail().X;

            var cursorPos = ImGui.GetCursorScreenPos();
            float centerY = cursorPos.Y + radius + 4f;
            var drawList = ImGui.GetWindowDrawList();

            var ship = _entity!.GetView<ShipView>();
            var thrust = _entity.GetView<ThrustView>();

            float htkValue = 0f;
            string htkText = "-";
            float compValue = 0f;
            string compText = "-";
            float armorValue = 0f;
            string armorText = "N/A";
            bool armorPlaceholder = true;

            if (ship != null && ship.TotalComponents > 0)
            {
                htkValue = (float)ship.AverageComponentHealth;
                htkText = (htkValue * 100f).ToString("0") + "%";
                compValue = (float)ship.OperationalComponents / ship.TotalComponents;
                compText = ship.OperationalComponents + "/" + ship.TotalComponents;
            }

            if (ship != null && ship.ArmorThicknessMm > 0)
            {
                armorPlaceholder = false;
                armorValue = 1.0f;
                armorText = ship.ArmorThicknessMm.ToString("0.#") + "mm";
            }

            // Owner-only: the projector sends ShipPowerView only to the ship's owner.
            var power = _entity.GetView<ShipPowerView>();
            int rings = power != null ? 6 : 5;
            float span = indicatorWidth * (rings - 1) + radius * 2f;
            if (power != null && PowerStorage.HasStorage(power))
                span += PowerStorage.ExtraWidth(true);
            float x0 = cursorPos.X + Math.Max(0f, (availWidth - span) * 0.5f) + radius;

            DeltaVRing.DrawAt(drawList, new Vector2(x0, centerY), radius, ringThickness, thrust, _accentColor);
            DrawRadialIndicator(drawList, new Vector2(x0 + indicatorWidth, centerY),
                radius, ringThickness, htkValue, "HTK", htkText, false);
            DrawRadialIndicator(drawList, new Vector2(x0 + indicatorWidth * 2f, centerY),
                radius, ringThickness, compValue, "COMP", compText, false);
            DrawRadialIndicator(drawList, new Vector2(x0 + indicatorWidth * 3f, centerY),
                radius, ringThickness, armorValue, "ARMOR", armorText, armorPlaceholder);
            DrawRadialIndicator(drawList, new Vector2(x0 + indicatorWidth * 4f, centerY),
                radius, ringThickness, 0f, "SHIELD", "N/A", true);
            if (power != null)
                PowerRing.DrawAt(drawList, new Vector2(x0 + indicatorWidth * 5f, centerY), radius, ringThickness,
                    power, _accentColor);

            ImGui.InvisibleButton("##statusRow", new Vector2(availWidth, radius * 2f + 24f));
        }

        // --- Type-Specific Content ---

        private void DisplayShipContent()
        {
            var ship = _entity!.GetView<ShipView>();

            DisplayShipStatusRow();

            string captain = ship?.Automated == true
                ? CrewRules.AutomatedLabel
                : string.IsNullOrEmpty(ship?.CommanderName) ? "No captain" : ship!.CommanderName!;
            ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
            ImGui.TextUnformatted(ship?.Automated == true ? "Crew" : "Captain");
            ImGui.PopStyleColor();
            ImGui.SameLine();
            ImGui.TextUnformatted(captain);

            DisplayOwnerRow();

            if (_entity.GetView<OrdersView>() is { } ordersView)
            {
                string line = "Idle";
                string detail = "";
                string message = "";
                if (ordersView.goal.Name.Length > 0)
                {
                    line = ordersView.goal.Name;
                    detail = ordersView.goal.Status;
                    message = ordersView.goal.Message;
                }
                else if (ordersView.Orders.Count > 0)
                {
                    line = ordersView.Orders[0].Name;
                    if (ordersView.Orders.Count > 1)
                        detail = "+" + (ordersView.Orders.Count - 1);
                }

                ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                ImGui.TextUnformatted("Now");
                ImGui.PopStyleColor();
                ImGui.SameLine();
                ImGui.TextUnformatted(line);
                bool hoverLine = ImGui.IsItemHovered();
                if (detail.Length > 0)
                {
                    ImGui.SameLine();
                    ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                    ImGui.TextUnformatted(detail);
                    ImGui.PopStyleColor();
                }
                if (hoverLine && message.Length > 0)
                    ImGui.SetTooltip(message);
            }

            var parent = GetParent();
            if (parent != null)
            {
                if (_entity.GetView<WarpMovingView>() is { } warping)
                {
                    ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                    ImGui.TextUnformatted("Warping");
                    ImGui.PopStyleColor();
                    ImGui.SameLine();
                    ImGui.TextUnformatted(Stringify.Velocity(warping.SpeedMps));
                }
                else
                {
                    ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                    ImGui.TextUnformatted("Orbiting");
                    ImGui.PopStyleColor();
                    ImGui.SameLine();
                    if (ImGui.SmallButton(parent.GetView<NameView>()?.Name ?? "Unknown"))
                        _uiState.EntityClicked(parent.Id, _uiState.SelectedStarSystemId, MouseButtons.Primary);
                }
            }

            if (_entity.GetView<ShipRefitView>() is { } refit)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                ImGui.TextUnformatted("Refit");
                ImGui.PopStyleColor();
                ImGui.SameLine();
                ImGui.TextUnformatted(refit.YardName + "  " + refit.PointsAccumulated + " / " + refit.PointCost);
                if (ImGui.IsItemHovered())
                {
                    var info = new RefitJobInfo(0, "", "", "")
                    {
                        Removing = refit.Removing,
                        Mounting = refit.Mounting,
                    };
                    ImGui.SetTooltip(RefitJobDisplay.PartsText(info));
                }
            }
            else if (RecycleUi.FindShipLock(_entity.Id, _uiState.GameClient?.Galaxy) is { } recycling)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                ImGui.TextUnformatted("Recycling");
                ImGui.PopStyleColor();
                ImGui.SameLine();
                ImGui.TextUnformatted(recycling.YardName + "  " + recycling.JobName);
                if (ImGui.IsItemHovered())
                {
                    var tip = RecycleUi.ReturnsText(recycling.Returns);
                    if (!string.IsNullOrEmpty(recycling.WaitReason))
                        tip = tip + "\n" + RecycleUi.WaitReasonText(recycling.WaitReason);
                    ImGui.SetTooltip(tip);
                }
            }

            if (_entity.Relation == OwnerRelation.Owned)
            {
                SalvageDisplay.DisplayOwn(_entity, _uiState);
                ImGui.Spacing();
                if (ImGui.Button("Fleet & Ship Management", new Vector2(ImGui.GetContentRegionAvail().X, 0)))
                    FleetWindow.GetInstance().OrderShip(EntityId);
                TutorialHighlight.Item("card-fleet", EntityId);
            }
            else
            {
                ImGui.Spacing();
                if (ImGui.Button("Fleet & Ship Management", new Vector2(ImGui.GetContentRegionAvail().X, 0)))
                    FleetWindow.GetInstance().InspectShip(EntityId, SystemId);
            }
        }

        private void DisplayOwnerRow()
        {
            if (_entity == null || _entity.Relation == OwnerRelation.Owned)
                return;
            var galaxy = _uiState.GameClient?.Galaxy;
            if (galaxy == null)
                return;

            ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
            ImGui.TextUnformatted("Owner");
            ImGui.PopStyleColor();
            ImGui.SameLine();
            ImGui.TextUnformatted(ForeignEntities.FactionName(galaxy.Stances, _entity.FactionId));
        }

        private void DisplayStarContent()
        {
            var star = _entity!.GetView<StarView>();
            var massVolume = _entity.GetView<MassVolumeView>();

            ImGui.Columns(2, "##star-info", true);

            if (star != null)
            {
                DisplayHelpers.PrintRow("Spectral Type", star.SpectralType + star.SpectralSubDivision);
                DisplayHelpers.PrintRow("Class", star.SpectralClass);
                DisplayHelpers.PrintRow("Temperature", star.SurfaceTemperatureC.ToString("#,##0") + " °C");
                if (star.PeakWavelengthNm > 0)
                {
                    DisplayHelpers.PrintRow(
                        "Ideal Solar Wavelength",
                        star.PeakWavelengthNm.ToString("0") + " nm",
                        "Peak emission wavelength (Wien's law). Tune solar panels near this wavelength for best output.");
                }
                DisplayHelpers.PrintRow("Luminosity", star.Luminosity + " " + star.LuminosityClass + " (" + star.LuminosityClassDescription + ")");
                DisplayHelpers.PrintRow("Age", Stringify.Quantity(star.AgeYears));
            }

            if (massVolume != null)
            {
                DisplayHelpers.PrintRow("Mass", Stringify.CelestialMass(massVolume.MassKg));
                DisplayHelpers.PrintRow("Radius", Stringify.Distance(massVolume.RadiusMetres));
                DisplayHelpers.PrintRow("Density", massVolume.DensityGramsPerCm3.ToString("##0.000") + " g/cm³");
            }

            if (star != null)
            {
                DisplayHelpers.PrintRow("Habitable Zone", star.MinHabitableRadiusAu.ToString("0.##") + " - " + star.MaxHabitableRadiusAu.ToString("0.##") + " AU");
            }

            ImGui.Columns(1);

            DisplayOrbitInfo();
            DisplaySurveyInfo();
        }

        private void DisplaySystemBodyContent()
        {
            var geoView = _entity!.GetView<GeoSurveyView>();
            // Basics and minerals show from recon on; the geo chart is only worth buying while crust is unknown.
            bool isGeoSurveyed = GeoSurveyUi.HasRecon(geoView);

            DisplayProgressIndicator();
            DisplayLayerSurvey(geoView);
            if (!GeoSurveyUi.HasCrust(geoView))
                IntelDisplay.OfferLine(_system, _entity.Id, IntelKind.Geo, "geo chart", _uiState);

            if (_entity.GetView<BodyView>() is { } body)
            {
                ImGui.TextUnformatted(body.GravityMetresPerSec2.ToString("0.##") + " m/s²  ·  "
                    + body.SurfaceTemperatureC.ToString("0.#") + " °C");
            }
            if (_entity.GetView<MassVolumeView>() is { } massVolume)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                ImGui.TextUnformatted(Stringify.CelestialMass(massVolume.MassKg)
                    + "  ·  " + Stringify.Distance(massVolume.RadiusMetres));
                ImGui.PopStyleColor();
            }

            bool ownedColony = GetColony()?.Relation == OwnerRelation.Owned;
            // Atmosphere and the rest of the body live on the colony summary once someone is there.
            if (isGeoSurveyed && !ownedColony && _entity.GetView<AtmosphereView>() is { } atmosphereView)
                atmosphereView.Display();

            DisplayColonyManagementLinks();

            if (isGeoSurveyed && _entity.GetView<MineralDepositsView>() is { } deposits
                && ImGui.CollapsingHeader("Minerals"))
            {
                deposits.Display(_entity.Id, _entity.GetView<GeoSurveyView>());
            }

            DisplaySurveyInfo();
        }

        private void DisplaySmallBodyContent()
        {
            var geoView = _entity!.GetView<GeoSurveyView>();
            // Basics and minerals show from recon on; the geo chart is only worth buying while crust is unknown.
            bool isGeoSurveyed = GeoSurveyUi.HasRecon(geoView);

            DisplayProgressIndicator();
            DisplayLayerSurvey(geoView);
            if (!GeoSurveyUi.HasCrust(geoView))
                IntelDisplay.OfferLine(_system, _entity.Id, IntelKind.Geo, "geo chart", _uiState);

            if (_entity.GetView<BodyView>() is { } body)
                ImGui.TextUnformatted(body.BodyType);

            if (_entity.GetView<MassVolumeView>() is { } massVolume)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                ImGui.TextUnformatted(Stringify.CelestialMass(massVolume.MassKg)
                    + "  ·  " + Stringify.Distance(massVolume.RadiusMetres));
                ImGui.PopStyleColor();
            }

            DoomAsteroidDisplay.Display(_system, _entity, _uiState.GameClient?.Galaxy?.Time.GameDateTime ?? DateTime.UtcNow);

            DisplayColonyManagementLinks();

            if (isGeoSurveyed && _entity.GetView<MineralDepositsView>() is { } deposits
                && ImGui.CollapsingHeader("Minerals"))
            {
                deposits.Display(_entity.Id, _entity.GetView<GeoSurveyView>());
            }

            DisplaySurveyInfo();
        }

        private void DisplayColonyContent()
        {
            if (_entity!.GetView<ColonyView>() is { } colonyView)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                ImGui.TextUnformatted("Population");
                ImGui.PopStyleColor();
                ImGui.SameLine();
                ImGui.TextUnformatted(Stringify.Quantity(colonyView.Population));
                DisplayOwnerRow();
                if (_entity.Relation == OwnerRelation.Owned && SystemId != null)
                {
                    ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                    ImGui.TextUnformatted("Administrator");
                    ImGui.PopStyleColor();
                    ImGui.SameLine();
                    AdministratorChooser.Button(colonyView, _entity.Id, SystemId, _uiState);
                    if (_uiState.GameClient?.Galaxy is { } galaxy)
                        AdministratorChooser.Draw(galaxy, _uiState);
                }
            }

            if (_entity.Relation == OwnerRelation.Owned)
            {
                if (_entity.GetView<InfrastructureView>() is { HasInstalledInfrastructure: true } infrastructure)
                {
                    bool overCapacity = infrastructure.CapacityAvailable < 0;
                    string summary = $"{infrastructure.CapacityRequired:N0} / {infrastructure.CapacityProvided:N0}"
                        + $"  ·  {infrastructure.Efficiency * 100:0}% output";
                    ImGui.PushStyleColor(ImGuiCol.Text, overCapacity ? Styles.BadColor : Styles.DescriptiveColor);
                    ImGui.TextUnformatted(summary);
                    ImGui.PopStyleColor();
                }
                else
                {
                    ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                    ImGui.TextUnformatted("No infrastructure");
                    ImGui.PopStyleColor();
                }

                if (_entity.GetView<ColonyPowerView>() is { } power)
                    PowerRing.Draw("##colonyPowerRing", power, _accentColor);
                SalvageDisplay.DisplayOwn(_entity, _uiState);
            }

            DisplayOrbitInfo();
            DisplayColonyManagementLinks();
        }

        private void DisplayGenericContent()
        {
            // A debris cloud is no body: its own lines stand in for mass and radius.
            if (_entity!.HasView<DebrisCloudView>())
            {
                DoomAsteroidDisplay.Display(_system, _entity, _uiState.GameClient?.Galaxy?.Time.GameDateTime ?? DateTime.UtcNow);
                DisplayOrbitInfo();
                return;
            }
            if (_entity!.GetView<MassVolumeView>() is { } massVolume)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
                ImGui.TextUnformatted(Stringify.Mass(massVolume.MassKg)
                    + "  ·  " + Stringify.Distance(massVolume.RadiusMetres));
                ImGui.PopStyleColor();
            }
            if (SalvageUi.IsSalvage(_entity))
                SalvageDisplay.Display(_system, _entity, _uiState);

            DisplayOrbitInfo();
            DisplayOrders();
            DisplayColonyManagementLinks();

            if (GeoSurveyUi.ShowMinerals(_entity.GetView<GeoSurveyView>())
                && _entity.GetView<MineralDepositsView>() is { } deposits
                && ImGui.CollapsingHeader("Minerals"))
            {
                deposits.Display(_entity.Id, _entity.GetView<GeoSurveyView>());
            }

            DisplaySurveyInfo();
        }
    }
}
