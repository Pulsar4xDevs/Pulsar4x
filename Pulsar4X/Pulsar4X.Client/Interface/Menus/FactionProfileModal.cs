using System;
using System.IO;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;
using Pulsar4X.Client.Rendering;

namespace Pulsar4X.Client;

/// <summary>
/// Kit-styled modal window for creating or editing a user-space faction profile (identity,
/// livery with live hull/pattern/emblem/specular previews, ship design rules, and design library toggle).
/// Opened from Quick Start's profile dropdown, New Game's "New" button, or automatically on first-run Quick Start.
/// </summary>
public sealed class FactionProfileModal : UniquePulsarGuiWindow<FactionProfileModal>
{
    private const int NameBufferSize = 64;
    private const int AbbrBufferSize = 12;
    private const int PrefixBufferSize = 8;

    private static readonly string[] PatternNames = { "Default", "Collars", "Spine", "Chevrons", "Nose", "Slashes", "Flanks" };
    private static readonly string[] CrossSectionLabels = { "Default", "Oval", "Chamfered", "Blocky" };
    private static readonly string[] EndShapeLabels = { "Default", "Cut45", "Rounded", "Blunt", "Taper" };

    // Default preview hull colour (neutral steel armour) when Primary is left on Default.
    private static readonly Vector4 DefaultHullColour = new(0.56f, 0.60f, 0.66f, 1f);

    private bool _quickstartMode;
    private string? _editingFolderName;
    private FactionProfileData? _editingExisting;
    private Action<string, FactionProfileData>? _onSaved;
    private Action? _onSkipped;
    private string _error = "";

    private byte[] _nameBuffer = Utils.BytesFromString("Terran Corporation", NameBufferSize);
    private byte[] _abbrBuffer = Utils.BytesFromString("TC", AbbrBufferSize);
    private bool _libraryEnabled = true;

    // Livery options
    private bool _usePrimary;
    private Vector3 _primaryColor = new(0.62f, 0.67f, 0.74f);
    private float _primarySpecular;
    private bool _useAccent;
    private Vector3 _accentColor = new(0.18f, 0.48f, 0.86f);
    private float _accentSpecular;
    private bool _useSecondary;
    private Vector3 _secondaryColor = new(0.92f, 0.93f, 0.95f);
    private float _secondarySpecular;
    private int _patternIndex; // 0 = Default, 1..6 = (LiveryPattern)(idx - 1)
    private int _emblemIndex;  // 0 = Default, 1..8 = idx - 1
    private byte[] _codePrefixBuffer = Utils.BytesFromString("", PrefixBufferSize);

    // Ship design rules (layout rules)
    private bool _customizeShipRules;
    private int _crossSectionIndex;
    private int _noseShapeIndex;
    private int _sternShapeIndex;
    private bool _symmetric = true;
    private bool _spacedArmor;
    private bool _enginesSideBySide;
    private float _sideSlopeDeg = 45f;
    private float _targetAspect = 3.0f;

    private FactionProfileModal()
    {
        _flags = ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings;
    }

    internal static FactionProfileModal GetInstance()
    {
        if (_uiState.WindowManager.TryGetUniqueWindow<FactionProfileModal>(out var existing))
            return existing;
        return _uiState.WindowManager.AddUniqueWindow(new FactionProfileModal());
    }

    public static string GetProfilesRootPath()
    {
        string baseDir = PulsarMainWindow.GetAppDataPath() ?? AppContext.BaseDirectory;
        return Path.Combine(baseDir, FactionProfileStore.DefaultProfilesFolderName);
    }

    public void OpenForNewProfile(string? suggestedName, string? suggestedAbbr, Action<string, FactionProfileData> onCreated)
    {
        ResetDefaults(suggestedName, suggestedAbbr);
        _quickstartMode = false;
        _editingFolderName = null;
        _editingExisting = null;
        _onSaved = onCreated;
        _onSkipped = null;
        SetActive(true);
    }

    public void OpenForFirstRunQuickstart(string? suggestedName, string? suggestedAbbr,
        Action<string, FactionProfileData> onCreated, Action onSkipped)
    {
        ResetDefaults(suggestedName, suggestedAbbr);
        _quickstartMode = true;
        _editingFolderName = null;
        _editingExisting = null;
        _onSaved = onCreated;
        _onSkipped = onSkipped;
        SetActive(true);
    }

    public void OpenForEditProfile(string folderName, FactionProfileData existing, Action<string, FactionProfileData> onSaved)
    {
        ResetDefaults(existing.Name, existing.Abbreviation);
        _quickstartMode = false;
        _editingFolderName = folderName;
        _editingExisting = existing;
        _onSaved = onSaved;
        _onSkipped = null;

        _libraryEnabled = existing.LibraryEnabled;

        if (existing.ShipLivery is { } liv)
        {
            if (ShipLiverySpec.ColourOf(liv.Primary) is { } p)
            {
                _usePrimary = true;
                _primaryColor = new Vector3(p.r / 255f, p.g / 255f, p.b / 255f);
            }
            if (ShipLiverySpec.ColourOf(liv.Accent) is { } a)
            {
                _useAccent = true;
                _accentColor = new Vector3(a.r / 255f, a.g / 255f, a.b / 255f);
            }
            if (ShipLiverySpec.ColourOf(liv.Secondary) is { } s)
            {
                _useSecondary = true;
                _secondaryColor = new Vector3(s.r / 255f, s.g / 255f, s.b / 255f);
            }
            _primarySpecular = ShipLiverySpec.SpecularOf(liv.PrimarySpecular);
            _accentSpecular = ShipLiverySpec.SpecularOf(liv.AccentSpecular);
            _secondarySpecular = ShipLiverySpec.SpecularOf(liv.SecondarySpecular);
            _patternIndex = liv.Pattern is { } pat ? (int)pat + 1 : 0;
            _emblemIndex = liv.Emblem is >= 0 and < ShipLiverySpec.Emblems ? liv.Emblem.Value + 1 : 0;
            _codePrefixBuffer = Utils.BytesFromString(liv.CodePrefix ?? "", PrefixBufferSize);
        }

        if (existing.DefaultShipLayoutRules is { } rules)
        {
            _customizeShipRules = true;
            _crossSectionIndex = FindLabelIndex(CrossSectionLabels, rules.CrossSection);
            _noseShapeIndex = FindLabelIndex(EndShapeLabels, rules.NoseShape);
            _sternShapeIndex = FindLabelIndex(EndShapeLabels, rules.SternShape);
            _symmetric = rules.Symmetric ?? true;
            _spacedArmor = rules.SpacedArmor ?? false;
            _enginesSideBySide = rules.EnginesSideBySide ?? false;
            _sideSlopeDeg = (float)(rules.SideSlopeDeg ?? 45.0);
            _targetAspect = (float)(rules.TargetAspect ?? 3.0);
        }

        SetActive(true);
    }

    private static int FindLabelIndex(string[] labels, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return 0;
        for (int i = 1; i < labels.Length; i++)
            if (string.Equals(labels[i], value, StringComparison.OrdinalIgnoreCase))
                return i;
        return 0;
    }

    private void ResetDefaults(string? suggestedName, string? suggestedAbbr)
    {
        _error = "";
        string name = string.IsNullOrWhiteSpace(suggestedName) ? "Terran Corporation" : suggestedName.Trim();
        string abbr = string.IsNullOrWhiteSpace(suggestedAbbr) ? "TC" : suggestedAbbr.Trim();
        _nameBuffer = Utils.BytesFromString(name, NameBufferSize);
        _abbrBuffer = Utils.BytesFromString(abbr, AbbrBufferSize);
        _libraryEnabled = true;

        _usePrimary = false;
        _primaryColor = new Vector3(0.62f, 0.67f, 0.74f);
        _primarySpecular = 0f;
        _useAccent = false;
        _accentColor = new Vector3(0.18f, 0.48f, 0.86f);
        _accentSpecular = 0f;
        _useSecondary = false;
        _secondaryColor = new Vector3(0.92f, 0.93f, 0.95f);
        _secondarySpecular = 0f;
        _patternIndex = 0;
        _emblemIndex = 0;
        _codePrefixBuffer = Utils.BytesFromString("", PrefixBufferSize);

        _customizeShipRules = false;
        _crossSectionIndex = 0;
        _noseShapeIndex = 0;
        _sternShapeIndex = 0;
        _symmetric = true;
        _spacedArmor = false;
        _enginesSideBySide = false;
        _sideSlopeDeg = 45f;
        _targetAspect = 3.0f;
    }

    internal override void Display()
    {
        if (!IsActive)
            return;

        var viewport = new Vector2(_uiState.ViewPort.Size.Width, _uiState.ViewPort.Size.Height);
        var openSize = new Vector2(Math.Min(680f, viewport.X - 40f), Math.Min(760f, viewport.Y - 40f));
        ImGui.SetNextWindowSize(openSize, ImGuiCond.Appearing);
        ImGui.SetNextWindowPos((viewport - openSize) / 2f, ImGuiCond.Appearing);

        bool isEditing = _editingFolderName != null;
        string windowTitle = _quickstartMode
            ? "Create Your Faction Profile"
            : isEditing ? "Edit Faction Profile" : "New Faction Profile";

        ImGui.PushStyleColor(ImGuiCol.WindowBg, Kit.Canvas);
        ImGui.PushStyleColor(ImGuiCol.Border, Kit.Line);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(20, 16));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, Kit.WindowRounding);
        using var w = Window.Scope(windowTitle + "###faction-profile-modal", ref IsActive, _flags);
        ImGui.PopStyleVar(2);
        ImGui.PopStyleColor(2);
        if (!w.Visible)
            return;

        Kit.PushBody();
        Kit.PushInherited();
        ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, 10f);

        // Header
        Kit.Eyebrow(_quickstartMode ? "FIRST-RUN SETUP" : isEditing ? "EDIT PROFILE" : "NEW PROFILE");
        Kit.Title(windowTitle, Kit.HeroPx);
        if (_quickstartMode)
            Kit.Wrapped("Keep your faction livery, ship layout rules, and saved designs across campaigns.", Kit.Muted, Kit.SmallPx);
        else if (isEditing && _editingExisting != null)
            Kit.Small($"{_editingExisting.TotalDesignCount} saved design{(_editingExisting.TotalDesignCount == 1 ? "" : "s")} in library", Kit.Muted);

        if (!string.IsNullOrEmpty(_error))
        {
            ImGui.Dummy(new Vector2(0, 4));
            if (Kit.BeginCard("##profile-error", accent: Kit.Danger, padding: 10f, fill: Kit.Alpha(Kit.Danger, 0.12f)))
                Kit.Wrapped(_error, Kit.Danger, Kit.SmallPx);
            Kit.EndCard();
        }

        ImGui.Dummy(new Vector2(0, 6));

        // Scrollable content area, reserving room for the footer bar
        float footerH = 48f;
        float scrollH = MathF.Max(160f, ImGui.GetContentRegionAvail().Y - footerH);
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
        if (ImGui.BeginChild("##profile-scroll", new Vector2(0, scrollH), ImGuiChildFlags.None))
        {
            DrawIdentityCard();
            ImGui.Dummy(new Vector2(0, 8));
            DrawLiveryCard();
            ImGui.Dummy(new Vector2(0, 8));
            DrawShipRulesCard();
            ImGui.Dummy(new Vector2(0, 6));
        }
        ImGui.EndChild();
        ImGui.PopStyleColor();

        // Footer bar
        Kit.Rule(6f);
        DrawFooter(isEditing);

        ImGui.PopStyleVar();
        Kit.PopInherited();
        Kit.PopFont();
    }

    private void DrawIdentityCard()
    {
        if (Kit.BeginCard("##profile-identity", accent: Kit.Accent, padding: 14f))
        {
            Kit.Eyebrow("IDENTITY & DESIGN LIBRARY");
            ImGui.Dummy(new Vector2(0, 2));

            float avail = ImGui.GetContentRegionAvail().X;
            float abbrW = 110f;
            float nameW = MathF.Max(160f, avail - abbrW - 12f);

            ImGui.BeginGroup();
            Kit.Small("Profile Name", Kit.Muted);
            ImGui.SetNextItemWidth(nameW);
            ImGui.InputText("##profile-name", _nameBuffer, NameBufferSize);
            ImGui.EndGroup();

            ImGui.SameLine(0, 12f);
            ImGui.BeginGroup();
            Kit.Small("Abbreviation", Kit.Muted);
            ImGui.SetNextItemWidth(abbrW);
            ImGui.InputText("##profile-abbr", _abbrBuffer, AbbrBufferSize);
            ImGui.EndGroup();

            ImGui.Dummy(new Vector2(0, 4));
            Kit.Toggle("profile-lib-toggle", "Load & auto-save profile designs across campaigns", ref _libraryEnabled);
            if (ImGui.IsItemHovered())
                Kit.Tip("Saved designs unlock automatically once their prerequisite techs are researched. Same-name edits update the profile.");
        }
        Kit.EndCard();
    }

    private void DrawLiveryCard()
    {
        var previewLivery = ResolvePreviewLivery(out var primaryCol, out var accentCol, out var secondCol, out var pattern, out int emblem, out string code);

        if (Kit.BeginCard("##profile-livery", accent: accentCol, padding: 14f))
        {
            Kit.Eyebrow("FACTION LIVERY");
            ImGui.Dummy(new Vector2(0, 2));

            // 1. Live mini hull preview
            float previewW = ImGui.GetContentRegionAvail().X;
            DrawHullPreview(previewW, 108f, primaryCol, accentCol, secondCol, pattern, emblem, code,
                _primarySpecular, _accentSpecular, _secondarySpecular);

            ImGui.Dummy(new Vector2(0, 8));

            // 2. Per-colour pickers + Specular reflectivity sliders
            DrawColourSpecularRow("Hull (Primary)", "hull", ref _usePrimary, ref _primaryColor, ref _primarySpecular, primaryCol);
            DrawColourSpecularRow("Accent", "accent", ref _useAccent, ref _accentColor, ref _accentSpecular, accentCol);
            DrawColourSpecularRow("Secondary", "secondary", ref _useSecondary, ref _secondaryColor, ref _secondarySpecular, secondCol);

            ImGui.Dummy(new Vector2(0, 6));

            // 3. Visual Pattern Swatches
            Kit.Small($"Pattern  ·  {PatternNames[_patternIndex]}", Kit.Muted);
            ImGui.Dummy(new Vector2(0, 2));
            DrawPatternSwatches(primaryCol, accentCol, secondCol, previewLivery.Pattern);

            ImGui.Dummy(new Vector2(0, 6));

            // 4. Visual Emblem Swatches
            string emblemLabel = _emblemIndex == 0 ? "Default" : ShipLivery.EmblemNames[_emblemIndex - 1];
            Kit.Small($"Emblem  ·  {emblemLabel}", Kit.Muted);
            ImGui.Dummy(new Vector2(0, 2));
            DrawEmblemSwatches(accentCol, previewLivery.Emblem);

            ImGui.Dummy(new Vector2(0, 6));

            // 5. Hull Code Prefix
            Kit.Small("Hull Code Prefix (optional, 1-4 chars: A-Z, 0-9, -)", Kit.Muted);
            ImGui.SetNextItemWidth(160f);
            string prefixStr = Utils.StringFromBytes(_codePrefixBuffer);
            if (ImGui.InputTextWithHint("##profile-prefix", previewLivery.Code, ref prefixStr, PrefixBufferSize, ImGuiInputTextFlags.CharsUppercase))
            {
                prefixStr = new string(prefixStr.ToUpperInvariant().Where(ShipLiverySpec.IsCodeCharacter).Take(ShipLiverySpec.MaxPrefix).ToArray());
                _codePrefixBuffer = Utils.BytesFromString(prefixStr, PrefixBufferSize);
            }
            if (ImGui.IsItemHovered())
                Kit.Tip("Shown on ship hulls ahead of the ship's numbers. Leave blank for the faction default.");
        }
        Kit.EndCard();
    }

    private void DrawColourSpecularRow(string label, string key, ref bool useCustom, ref Vector3 colour, ref float specular, Vector4 previewCol)
    {
        float avail = ImGui.GetContentRegionAvail().X;
        float labelW = 122f;
        float customW = 86f;
        float swatchW = 34f;
        float specLabelW = 62f;
        float sliderW = MathF.Max(90f, avail - labelW - customW - swatchW - specLabelW - 32f);

        ImGui.AlignTextToFramePadding();
        ImGui.PushStyleColor(ImGuiCol.Text, Kit.Text);
        ImGui.TextUnformatted(label);
        ImGui.PopStyleColor();

        ImGui.SameLine(labelW);
        if (Kit.Chip(useCustom ? "Custom" : "Default", useCustom, colour: Kit.Accent))
        {
            useCustom = !useCustom;
            if (useCustom)
                colour = new Vector3(previewCol.X, previewCol.Y, previewCol.Z);
        }

        ImGui.SameLine(labelW + customW);
        ImGui.BeginDisabled(!useCustom);
        var displayCol = useCustom ? colour : new Vector3(previewCol.X, previewCol.Y, previewCol.Z);
        if (ImGui.ColorEdit3("##livery-col-" + key, ref displayCol, ImGuiColorEditFlags.NoInputs) && useCustom)
            colour = displayCol;
        ImGui.EndDisabled();

        ImGui.SameLine(labelW + customW + swatchW + 6f);
        ImGui.AlignTextToFramePadding();
        Kit.Small("Specular", Kit.Muted);

        ImGui.SameLine(labelW + customW + swatchW + specLabelW + 8f);
        float pct = specular * 100f;
        ImGui.SetNextItemWidth(sliderW);
        if (DotSlider.SliderFloat("##livery-spec-" + key, ref pct, 0f, 100f, "%.0f%%"))
            specular = MathF.Round(Math.Clamp(pct, 0f, 100f)) / 100f;
        if (ImGui.IsItemHovered())
            Kit.Tip("Paint reflectivity on 3D ship hulls (0% matte to 100% glossy metallic sheen).");
    }

    private void DrawPatternSwatches(Vector4 primary, Vector4 accent, Vector4 second, LiveryPattern defaultPattern)
    {
        float avail = ImGui.GetContentRegionAvail().X;
        const int count = 7; // Default + 6 patterns
        float gap = 6f;
        float tileW = MathF.Floor((avail - gap * (count - 1)) / count);
        float tileH = 50f;
        var dl = ImGui.GetWindowDrawList();

        for (int i = 0; i < count; i++)
        {
            if (i > 0) ImGui.SameLine(0, gap);
            bool selected = _patternIndex == i;
            var pos = ImGui.GetCursorScreenPos();
            var size = new Vector2(tileW, tileH);

            if (ImGui.InvisibleButton($"##pat-swatch-{i}", size))
                _patternIndex = i;
            bool hover = ImGui.IsItemHovered();

            var bg = selected ? Kit.Alpha(Kit.Accent, 0.16f) : hover ? Kit.SurfaceHover : Kit.Sunken;
            var border = selected ? Kit.Accent : hover ? Vector4.Lerp(Kit.Line, Kit.Text, 0.35f) : Kit.Line;
            dl.AddRectFilled(pos, pos + size, Kit.U32(bg), 8f);
            dl.AddRect(pos, pos + size, Kit.U32(border), 8f, ImDrawFlags.None, selected ? 1.6f : 1f);

            // Mini hull silhouette inside the swatch
            var pat = i == 0 ? defaultPattern : (LiveryPattern)(i - 1);
            var hullRectMin = pos + new Vector2(7f, 7f);
            var hullRectMax = pos + new Vector2(tileW - 7f, tileH - 18f);
            DrawMiniHullSilhouette(dl, hullRectMin, hullRectMax, primary, accent, second, pat,
                emblem: -1, code: null, primarySpec: _primarySpecular, accentSpec: _accentSpecular, secondSpec: _secondarySpecular, detailed: false);

            // Caption below thumbnail
            string cap = PatternNames[i];
            var capSize = Kit.Measure(cap, 10.5f);
            Kit.TextAt(new Vector2(pos.X + (tileW - capSize.X) * 0.5f, pos.Y + tileH - 15f),
                cap, selected ? Kit.Text : Kit.Muted, 10.5f);

            if (hover)
                Kit.Tip(i == 0 ? $"Default faction pattern ({defaultPattern})" : PatternNames[i]);
        }
    }

    private void DrawEmblemSwatches(Vector4 accent, int defaultEmblem)
    {
        float avail = ImGui.GetContentRegionAvail().X;
        const int count = ShipLiverySpec.Emblems + 1; // Default + 8 emblems
        float gap = 6f;
        float tileW = MathF.Floor((avail - gap * (count - 1)) / count);
        float tileH = 48f;
        var dl = ImGui.GetWindowDrawList();

        // Ground disc contrast matches ShipLivery.Ground
        float lum = 0.3f * accent.X + 0.59f * accent.Y + 0.11f * accent.Z;
        var ground = lum > 0.46f ? new Vector4(34 / 255f, 36 / 255f, 42 / 255f, 1f) : new Vector4(236 / 255f, 238 / 255f, 240 / 255f, 1f);

        for (int i = 0; i < count; i++)
        {
            if (i > 0) ImGui.SameLine(0, gap);
            bool selected = _emblemIndex == i;
            var pos = ImGui.GetCursorScreenPos();
            var size = new Vector2(tileW, tileH);

            if (ImGui.InvisibleButton($"##emb-swatch-{i}", size))
                _emblemIndex = i;
            bool hover = ImGui.IsItemHovered();

            var bg = selected ? Kit.Alpha(Kit.Accent, 0.16f) : hover ? Kit.SurfaceHover : Kit.Sunken;
            var border = selected ? Kit.Accent : hover ? Vector4.Lerp(Kit.Line, Kit.Text, 0.35f) : Kit.Line;
            dl.AddRectFilled(pos, pos + size, Kit.U32(bg), 8f);
            dl.AddRect(pos, pos + size, Kit.U32(border), 8f, ImDrawFlags.None, selected ? 1.6f : 1f);

            int embId = i == 0 ? defaultEmblem : i - 1;
            var centre = pos + new Vector2(tileW * 0.5f, i == 0 ? tileH * 0.38f : tileH * 0.5f);
            float radius = MathF.Min(tileW, tileH) * (i == 0 ? 0.27f : 0.34f);
            DrawEmblemDisc(dl, centre, radius, accent, ground, embId);

            if (i == 0)
            {
                var capSize = Kit.Measure("Auto", 10f);
                Kit.TextAt(new Vector2(pos.X + (tileW - capSize.X) * 0.5f, pos.Y + tileH - 14f),
                    "Auto", selected ? Kit.Text : Kit.Muted, 10f);
            }

            if (hover)
                Kit.Tip(i == 0 ? $"Default emblem ({ShipLivery.EmblemNames[defaultEmblem]})" : ShipLivery.EmblemNames[i - 1]);
        }
    }

    private void DrawShipRulesCard()
    {
        if (Kit.BeginCard("##profile-ship-rules", accent: _customizeShipRules ? Kit.Teal : null, padding: 14f))
        {
            Kit.Eyebrow("SHIP DESIGN RULES");
            ImGui.Dummy(new Vector2(0, 2));
            Kit.Toggle("profile-rules-toggle", "Customize default ship layout rules", ref _customizeShipRules);

            if (_customizeShipRules)
            {
                ImGui.Dummy(new Vector2(0, 6));

                Kit.Small("Hull Cross-Section", Kit.Muted);
                Kit.Segmented("profile-xsec", ref _crossSectionIndex, CrossSectionLabels);

                ImGui.Dummy(new Vector2(0, 4));
                float halfW = (ImGui.GetContentRegionAvail().X - 12f) * 0.5f;

                ImGui.BeginGroup();
                Kit.Small("Nose Shape", Kit.Muted);
                ImGui.SetNextItemWidth(halfW);
                ImGui.Combo("##profile-nose", ref _noseShapeIndex, EndShapeLabels, EndShapeLabels.Length);
                ImGui.EndGroup();

                ImGui.SameLine(0, 12f);
                ImGui.BeginGroup();
                Kit.Small("Stern Shape", Kit.Muted);
                ImGui.SetNextItemWidth(halfW);
                ImGui.Combo("##profile-stern", ref _sternShapeIndex, EndShapeLabels, EndShapeLabels.Length);
                ImGui.EndGroup();

                ImGui.Dummy(new Vector2(0, 4));
                ImGui.BeginGroup();
                Kit.Small("Side Slope (deg)", Kit.Muted);
                ImGui.SetNextItemWidth(halfW);
                DotSlider.SliderFloat("##profile-slope", ref _sideSlopeDeg, 10f, 80f, "%.0f°");
                ImGui.EndGroup();

                ImGui.SameLine(0, 12f);
                ImGui.BeginGroup();
                Kit.Small("Target Aspect Ratio", Kit.Muted);
                ImGui.SetNextItemWidth(halfW);
                DotSlider.SliderFloat("##profile-aspect", ref _targetAspect, 1.5f, 8.0f, "%.1f");
                ImGui.EndGroup();

                ImGui.Dummy(new Vector2(0, 4));
                Kit.Toggle("profile-sym", "Symmetric Hull", ref _symmetric);
                ImGui.SameLine(0, 18f);
                Kit.Toggle("profile-spaced", "Spaced Armor", ref _spacedArmor);
                ImGui.SameLine(0, 18f);
                Kit.Toggle("profile-engines", "Engines Side-by-Side", ref _enginesSideBySide);
            }
        }
        Kit.EndCard();
    }

    private void DrawFooter(bool isEditing)
    {
        float avail = ImGui.GetContentRegionAvail().X;
        string secondaryLabel = _quickstartMode ? "Skip" : "Cancel";
        string primaryLabel = _quickstartMode
            ? "Create & Start"
            : isEditing ? "Save Changes" : "Create Profile";

        float secW = 104f;
        float priW = 156f;
        float totalW = secW + 10f + priW;

        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0, avail - totalW));
        if (Kit.Button(secondaryLabel, Kit.Tone.Ghost, width: secW, height: 34f))
        {
            if (_quickstartMode)
            {
                var skipped = _onSkipped;
                IsActive = false;
                skipped?.Invoke();
            }
            else
            {
                IsActive = false;
            }
        }

        ImGui.SameLine(0, 10f);
        if (Kit.Button(primaryLabel, Kit.Tone.Primary, glyph: Kit.Glyph.Check, width: priW, height: 34f))
            TrySave();
    }

    private ShipLivery ResolvePreviewLivery(out Vector4 primary, out Vector4 accent, out Vector4 second,
        out LiveryPattern pattern, out int emblem, out string code)
    {
        var baseLivery = ShipLivery.Of(1);
        primary = _usePrimary ? new Vector4(_primaryColor, 1f) : DefaultHullColour;
        accent = _useAccent
            ? new Vector4(_accentColor, 1f)
            : new Vector4(baseLivery.AccentColour.r / 255f, baseLivery.AccentColour.g / 255f, baseLivery.AccentColour.b / 255f, 1f);
        second = _useSecondary
            ? new Vector4(_secondaryColor, 1f)
            : new Vector4(baseLivery.SecondColour.r / 255f, baseLivery.SecondColour.g / 255f, baseLivery.SecondColour.b / 255f, 1f);
        pattern = _patternIndex > 0 ? (LiveryPattern)(_patternIndex - 1) : baseLivery.Pattern;
        emblem = _emblemIndex > 0 ? _emblemIndex - 1 : baseLivery.Emblem;
        string prefix = Utils.StringFromBytes(_codePrefixBuffer).Trim().ToUpperInvariant();
        prefix = new string(prefix.Where(ShipLiverySpec.IsCodeCharacter).Take(ShipLiverySpec.MaxPrefix).ToArray());
        code = prefix.Length > 0 ? prefix + baseLivery.Code[1..] : baseLivery.Code;
        return baseLivery;
    }

    private static void DrawHullPreview(float width, float height, Vector4 primary, Vector4 accent, Vector4 second,
        LiveryPattern pattern, int emblem, string code, float primarySpec, float accentSpec, float secondSpec)
    {
        var pos = ImGui.GetCursorScreenPos();
        var size = new Vector2(width, height);
        ImGui.Dummy(size);
        var dl = ImGui.GetWindowDrawList();

        // Dark space viewport backdrop
        dl.AddRectFilled(pos, pos + size, Kit.U32(Kit.Sunken), 10f);
        dl.AddRect(pos, pos + size, Kit.U32(Kit.Line), 10f, ImDrawFlags.None, 1f);

        // Subtle technical grid & stars
        uint gridCol = Kit.U32(Kit.Alpha(Kit.Line, 0.25f));
        for (float gx = pos.X + 36f; gx < pos.X + width - 10f; gx += 36f)
            dl.AddLine(new Vector2(gx, pos.Y + 4f), new Vector2(gx, pos.Y + height - 4f), gridCol, 1f);
        for (float gy = pos.Y + 27f; gy < pos.Y + height - 4f; gy += 27f)
            dl.AddLine(new Vector2(pos.X + 4f, gy), new Vector2(pos.X + width - 4f, gy), gridCol, 1f);

        // Tiny ambient stars
        uint starCol = Kit.U32(Kit.Alpha(Kit.Text, 0.28f));
        dl.AddCircleFilled(pos + new Vector2(width * 0.08f, height * 0.22f), 1.2f, starCol);
        dl.AddCircleFilled(pos + new Vector2(width * 0.16f, height * 0.78f), 1.0f, starCol);
        dl.AddCircleFilled(pos + new Vector2(width * 0.88f, height * 0.20f), 1.3f, starCol);
        dl.AddCircleFilled(pos + new Vector2(width * 0.92f, height * 0.72f), 1.1f, starCol);

        // Draw the mini hull centred in the viewport
        float padX = MathF.Max(34f, width * 0.12f);
        float padY = 18f;
        DrawMiniHullSilhouette(dl, pos + new Vector2(padX, padY), pos + new Vector2(width - padX, height - padY),
            primary, accent, second, pattern, emblem, code, primarySpec, accentSpec, secondSpec, detailed: true);

        // Subtle corner label
        Kit.TextAt(pos + new Vector2(10f, 7f), "LIVE LIVERY PREVIEW", Kit.Faint, 10f);
    }

    /// <summary>
    /// Draws a top-down ship hull silhouette (nose to +X) with the chosen primary/accent/secondary colours,
    /// pattern layout, optional emblem + hull code, and directional specular sheen bands.
    /// </summary>
    internal static void DrawMiniHullSilhouette(ImDrawListPtr dl, Vector2 min, Vector2 max,
        Vector4 primary, Vector4 accent, Vector4 second, LiveryPattern pattern,
        int emblem, string? code, float primarySpec, float accentSpec, float secondSpec, bool detailed)
    {
        float w = max.X - min.X;
        float h = max.Y - min.Y;
        float cy = (min.Y + max.Y) * 0.5f;
        float halfH = h * 0.5f;

        // Tapered warship hull polygon (8 points, clockwise)
        float X(float u) => min.X + u * w;
        float Y(float v) => cy + v * halfH; // v in [-1, 1]

        // Engine glow at stern when detailed
        if (detailed)
        {
            var engA = new Vector2(X(0.01f), Y(-0.34f));
            var engB = new Vector2(X(0.01f), Y(0.34f));
            dl.AddCircleFilled(engA, halfH * 0.20f, Kit.U32(new Vector4(0.35f, 0.72f, 1f, 0.35f)), 16);
            dl.AddCircleFilled(engB, halfH * 0.20f, Kit.U32(new Vector4(0.35f, 0.72f, 1f, 0.35f)), 16);
            dl.AddRectFilled(new Vector2(X(-0.02f), Y(-0.44f)), new Vector2(X(0.05f), Y(-0.22f)), Kit.U32(new Vector4(0.28f, 0.31f, 0.36f, 1f)), 2f);
            dl.AddRectFilled(new Vector2(X(-0.02f), Y(0.22f)), new Vector2(X(0.05f), Y(0.44f)), Kit.U32(new Vector4(0.28f, 0.31f, 0.36f, 1f)), 2f);
        }

        Vector2[] hullPoly =
        {
            new(X(0.03f), Y(-0.62f)),
            new(X(0.18f), Y(-0.88f)),
            new(X(0.72f), Y(-0.88f)),
            new(X(0.91f), Y(-0.46f)),
            new(X(1.00f), Y(0.00f)),
            new(X(0.91f), Y(0.46f)),
            new(X(0.72f), Y(0.88f)),
            new(X(0.18f), Y(0.88f)),
            new(X(0.03f), Y(0.62f)),
        };

        // Helper for hull half-width at normalized u in [0, 1]
        float HullHalfV(float u)
        {
            if (u <= 0.03f) return 0.62f;
            if (u < 0.18f) return 0.62f + (0.88f - 0.62f) * ((u - 0.03f) / 0.15f);
            if (u <= 0.72f) return 0.88f;
            if (u < 0.91f) return 0.88f - (0.88f - 0.46f) * ((u - 0.72f) / 0.19f);
            return MathF.Max(0f, 0.46f * (1f - (u - 0.91f) / 0.09f));
        }

        // Base hull fill with slight top-to-bottom shading
        dl.AddConvexPolyFilled(ref hullPoly[0], hullPoly.Length, Kit.U32(primary));

        // Subtle hull shading gradient (starlit upper half, slightly darker lower half)
        Vector2[] shadowHalf =
        {
            new(X(0.03f), Y(0.06f)),
            new(X(0.98f), Y(0.06f)),
            new(X(0.91f), Y(0.46f)),
            new(X(0.72f), Y(0.88f)),
            new(X(0.18f), Y(0.88f)),
            new(X(0.03f), Y(0.62f)),
        };
        dl.AddConvexPolyFilled(ref shadowHalf[0], shadowHalf.Length, Kit.U32(new Vector4(0f, 0f, 0f, 0.18f)));

        // Primary hull specular sheen band along the upper lit bevel
        if (primarySpec > 0.01f)
            DrawSpecularSheen(dl, X(0.14f), X(0.86f), Y(-0.74f), Y(-0.22f), primary, primarySpec);

        // Helper to draw a clipped band across the hull between u0 and u1, v0 and v1
        void DrawHullBand(float u0, float u1, float v0, float v1, Vector4 col, float spec)
        {
            float hv0 = HullHalfV(u0), hv1 = HullHalfV(u1);
            float tv0 = Math.Clamp(v0, -hv0, hv0), bv0 = Math.Clamp(v1, -hv0, hv0);
            float tv1 = Math.Clamp(v0, -hv1, hv1), bv1 = Math.Clamp(v1, -hv1, hv1);
            Vector2[] quad =
            {
                new(X(u0), Y(tv0)),
                new(X(u1), Y(tv1)),
                new(X(u1), Y(bv1)),
                new(X(u0), Y(bv0)),
            };
            dl.AddConvexPolyFilled(ref quad[0], 4, Kit.U32(col));
            if (spec > 0.01f)
            {
                // Highlight upper portion of the band
                float midV0 = tv0 + (bv0 - tv0) * 0.45f;
                float midV1 = tv1 + (bv1 - tv1) * 0.45f;
                DrawSpecularSheenQuad(dl,
                    new Vector2(X(u0), Y(tv0)), new Vector2(X(u1), Y(tv1)),
                    new Vector2(X(u1), Y(midV1)), new Vector2(X(u0), Y(midV0)), col, spec);
            }
        }

        // Paint pattern matching ShipLivery.Regions
        switch (pattern)
        {
            case LiveryPattern.Collars:
                DrawHullBand(0.70f, 0.78f, -1f, 1f, accent, accentSpec);
                DrawHullBand(0.788f, 0.805f, -1f, 1f, second, secondSpec);
                DrawHullBand(0.65f, 0.68f, -1f, 1f, accent, accentSpec);
                DrawHullBand(0.06f, 0.095f, -1f, 1f, accent, accentSpec);
                break;
            case LiveryPattern.Spine:
                DrawHullBand(0.04f, 0.96f, -0.14f, 0.14f, accent, accentSpec);
                DrawHullBand(0.04f, 0.94f, -0.24f, -0.18f, second, secondSpec);
                DrawHullBand(0.04f, 0.94f, 0.18f, 0.24f, second, secondSpec);
                DrawHullBand(0.04f, 0.075f, -1f, 1f, accent, accentSpec);
                break;
            case LiveryPattern.Chevrons:
                for (int i = 0; i < 3; i++)
                {
                    float tip = 0.84f - i * 0.12f;
                    float thick = 0.055f;
                    float sweep = 0.14f;
                    var col = i == 1 ? second : accent;
                    float sp = i == 1 ? secondSpec : accentSpec;
                    foreach (int side in new[] { -1, 1 })
                    {
                        float wingV = side * 0.72f;
                        Vector2[] q =
                        {
                            new(X(tip), Y(0f)),
                            new(X(tip - thick), Y(0f)),
                            new(X(tip - thick - sweep), Y(wingV)),
                            new(X(tip - sweep), Y(wingV)),
                        };
                        dl.AddConvexPolyFilled(ref q[0], 4, Kit.U32(col));
                        if (sp > 0.01f && side == -1)
                            DrawSpecularSheenQuad(dl, q[0], q[1], q[2], q[3], col, sp * 0.9f);
                    }
                }
                break;
            case LiveryPattern.Nose:
                // Nose tip polygon
                Vector2[] nosePoly =
                {
                    new(X(0.84f), Y(-HullHalfV(0.84f))),
                    new(X(0.91f), Y(-0.46f)),
                    new(X(1.00f), Y(0.00f)),
                    new(X(0.91f), Y(0.46f)),
                    new(X(0.84f), Y(HullHalfV(0.84f))),
                };
                dl.AddConvexPolyFilled(ref nosePoly[0], nosePoly.Length, Kit.U32(accent));
                if (accentSpec > 0.01f)
                    DrawSpecularSheen(dl, X(0.84f), X(0.97f), Y(-0.55f), Y(-0.08f), accent, accentSpec);
                DrawHullBand(0.81f, 0.832f, -1f, 1f, second, secondSpec);
                DrawHullBand(0.04f, 0.10f, -1f, 1f, accent, accentSpec);
                break;
            case LiveryPattern.Slashes:
                for (int i = 0; i < 3; i++)
                {
                    float from = 0.76f - 0.10f * i;
                    float wide = 0.06f - 0.012f * i;
                    float lean = 0.10f;
                    var col = i == 1 ? second : accent;
                    float sp = i == 1 ? secondSpec : accentSpec;
                    Vector2[] q =
                    {
                        new(X(from - lean), Y(-0.76f)),
                        new(X(from - lean + wide), Y(-0.76f)),
                        new(X(from + lean + wide), Y(0.76f)),
                        new(X(from + lean), Y(0.76f)),
                    };
                    dl.AddConvexPolyFilled(ref q[0], 4, Kit.U32(col));
                    if (sp > 0.01f)
                        DrawSpecularSheenQuad(dl, q[0], q[1], Vector2.Lerp(q[1], q[2], 0.45f), Vector2.Lerp(q[0], q[3], 0.45f), col, sp);
                }
                break;
            case LiveryPattern.Flanks:
                DrawHullBand(0.06f, 0.90f, -0.78f, -0.50f, accent, accentSpec);
                DrawHullBand(0.06f, 0.90f, -0.46f, -0.39f, second, secondSpec);
                DrawHullBand(0.06f, 0.90f, 0.50f, 0.78f, accent, accentSpec);
                DrawHullBand(0.06f, 0.90f, 0.39f, 0.46f, second, secondSpec);
                break;
        }

        // Emblem + code on detailed preview
        if (detailed && emblem >= 0)
        {
            float lum = 0.3f * accent.X + 0.59f * accent.Y + 0.11f * accent.Z;
            var ground = lum > 0.46f ? new Vector4(34 / 255f, 36 / 255f, 42 / 255f, 1f) : new Vector4(236 / 255f, 238 / 255f, 240 / 255f, 1f);
            float embR = MathF.Min(halfH * 0.44f, 15f);
            var embCentre = new Vector2(X(0.56f), cy);
            DrawEmblemDisc(dl, embCentre, embR, accent, ground, emblem);

            if (!string.IsNullOrEmpty(code))
            {
                var cs = Kit.Measure(code, 11f);
                var plateMin = new Vector2(embCentre.X - embR - cs.X - 14f, cy - cs.Y * 0.5f - 2f);
                var plateMax = new Vector2(embCentre.X - embR - 6f, cy + cs.Y * 0.5f + 2f);
                dl.AddRectFilled(plateMin, plateMax, Kit.U32(ground), 3f);
                Kit.TextAt(plateMin + new Vector2(4f, 2f), code, accent, 11f);
            }
        }

        // Crisp hull outline
        dl.AddPolyline(ref hullPoly[0], hullPoly.Length, Kit.U32(Kit.Alpha(Kit.Text, detailed ? 0.32f : 0.25f)), ImDrawFlags.Closed, detailed ? 1.4f : 1f);
    }

    private static void DrawSpecularSheen(ImDrawListPtr dl, float x0, float x1, float y0, float y1, Vector4 baseCol, float spec)
    {
        float alpha = Math.Clamp(spec * 0.52f, 0f, 0.58f);
        var sheenCol = new Vector4(
            0.72f + 0.28f * baseCol.X,
            0.72f + 0.28f * baseCol.Y,
            0.72f + 0.28f * baseCol.Z,
            alpha);
        // Tighter, brighter core band as specular increases
        float shrink = 0.25f * spec * (y1 - y0);
        float cy0 = y0 + shrink;
        float cy1 = y1 - shrink;
        uint clear = Kit.U32(Kit.Alpha(sheenCol, 0f));
        uint bright = Kit.U32(sheenCol);
        float midY = (cy0 + cy1) * 0.5f;
        dl.AddRectFilledMultiColor(new Vector2(x0, cy0), new Vector2(x1, midY), clear, clear, bright, bright);
        dl.AddRectFilledMultiColor(new Vector2(x0, midY), new Vector2(x1, cy1), bright, bright, clear, clear);
    }

    private static void DrawSpecularSheenQuad(ImDrawListPtr dl, Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3, Vector4 baseCol, float spec)
    {
        float alpha = Math.Clamp(spec * 0.45f, 0f, 0.52f);
        var sheenCol = new Vector4(
            0.75f + 0.25f * baseCol.X,
            0.75f + 0.25f * baseCol.Y,
            0.75f + 0.25f * baseCol.Z,
            alpha);
        dl.AddQuadFilled(p0, p1, p2, p3, Kit.U32(sheenCol));
    }

    internal static void DrawEmblemDisc(ImDrawListPtr dl, Vector2 centre, float radius, Vector4 accent, Vector4 ground, int emblem)
    {
        dl.AddCircleFilled(centre, radius, Kit.U32(accent), 28);
        dl.AddCircleFilled(centre, radius * 0.88f, Kit.U32(ground), 28);

        var shapes = ShipLivery.EmblemShapes(emblem);
        uint col = Kit.U32(accent);
        float scale = radius * 0.74f;
        foreach (var poly in shapes)
        {
            if (poly.Length < 3) continue;
            var pts = new Vector2[poly.Length];
            for (int i = 0; i < poly.Length; i++)
                pts[i] = new Vector2(centre.X + poly[i].X * scale, centre.Y - poly[i].Y * scale);
            dl.AddConvexPolyFilled(ref pts[0], pts.Length, col);
        }
    }

    private void TrySave()
    {
        string name = Utils.StringFromBytes(_nameBuffer).Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            _error = "Please enter a profile name.";
            return;
        }

        string abbr = Utils.StringFromBytes(_abbrBuffer).Trim();
        string prefix = Utils.StringFromBytes(_codePrefixBuffer).Trim().ToUpperInvariant();

        var livery = new ShipLiverySpec(
            Primary: _usePrimary ? ToHex(_primaryColor) : null,
            Accent: _useAccent ? ToHex(_accentColor) : null,
            Secondary: _useSecondary ? ToHex(_secondaryColor) : null,
            Pattern: _patternIndex > 0 ? (LiveryPattern)(_patternIndex - 1) : null,
            Emblem: _emblemIndex > 0 ? _emblemIndex - 1 : null,
            CodePrefix: string.IsNullOrEmpty(prefix) ? null : prefix,
            PrimarySpecular: _primarySpecular > 0f ? _primarySpecular : null,
            AccentSpecular: _accentSpecular > 0f ? _accentSpecular : null,
            SecondarySpecular: _secondarySpecular > 0f ? _secondarySpecular : null);

        var liveryProblems = livery.Problems();
        if (liveryProblems.Count > 0)
        {
            _error = string.Join(" ", liveryProblems);
            return;
        }

        ShipLayoutRules? rules = null;
        if (_customizeShipRules)
        {
            rules = new ShipLayoutRules(
                TargetAspect: Math.Round(_targetAspect, 2),
                SpacedArmor: _spacedArmor,
                Symmetric: _symmetric,
                NoseShape: _noseShapeIndex > 0 ? EndShapeLabels[_noseShapeIndex] : null,
                SternShape: _sternShapeIndex > 0 ? EndShapeLabels[_sternShapeIndex] : null,
                SideSlopeDeg: Math.Round(_sideSlopeDeg, 1),
                EnginesSideBySide: _enginesSideBySide,
                CrossSection: _crossSectionIndex > 0 ? CrossSectionLabels[_crossSectionIndex] : null);
        }

        var profile = _editingExisting ?? new FactionProfileData();
        profile.Name = name;
        profile.Abbreviation = abbr;
        profile.LibraryEnabled = _libraryEnabled;
        profile.ShipLivery = livery.IsEmpty() ? null : livery;
        profile.DefaultShipLayoutRules = rules;

        try
        {
            string root = GetProfilesRootPath();
            string folder = _editingFolderName != null
                ? FactionProfileStore.Save(root, profile, _editingFolderName)
                : FactionProfileStore.CreateNew(root, profile);
            FactionProfileStore.SetLastPlayedProfileFolder(root, folder);
            var saved = _onSaved;
            IsActive = false;
            saved?.Invoke(folder, profile);
        }
        catch (Exception ex)
        {
            _error = $"Could not save profile: {ex.Message}";
        }
    }

    private static string ToHex(Vector3 c)
    {
        byte r = (byte)Math.Clamp((int)Math.Round(c.X * 255f), 0, 255);
        byte g = (byte)Math.Clamp((int)Math.Round(c.Y * 255f), 0, 255);
        byte b = (byte)Math.Clamp((int)Math.Round(c.Z * 255f), 0, 255);
        return ShipLiverySpec.Hex((r, g, b));
    }
}
