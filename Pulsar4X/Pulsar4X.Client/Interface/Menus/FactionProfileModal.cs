using System;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client;

/// <summary>
/// Lightweight modal window for creating a new user-space faction profile (identity, livery,
/// ship design rules, and design library toggle). Opened from New Game's "New" button or
/// automatically on first-run Quick Start when no profiles exist yet.
/// </summary>
public sealed class FactionProfileModal : UniquePulsarGuiWindow<FactionProfileModal>
{
    private const int NameBufferSize = 64;
    private const int AbbrBufferSize = 12;
    private const int PrefixBufferSize = 8;

    private static readonly string[] PatternLabels = { "Default", "Collars", "Spine", "Chevrons", "Nose", "Slashes", "Flanks" };
    private static readonly string[] EmblemLabels = { "Default", "Emblem 1", "Emblem 2", "Emblem 3", "Emblem 4", "Emblem 5", "Emblem 6", "Emblem 7", "Emblem 8" };
    private static readonly string[] CrossSectionLabels = { "Default", "Oval", "Chamfered", "Blocky" };
    private static readonly string[] EndShapeLabels = { "Default", "Cut45", "Rounded", "Blunt", "Taper" };

    private bool _quickstartMode;
    private Action<string, FactionProfileData>? _onCreated;
    private Action? _onSkipped;
    private string _error = "";

    private byte[] _nameBuffer = Utils.BytesFromString("Terran Corporation", NameBufferSize);
    private byte[] _abbrBuffer = Utils.BytesFromString("TC", AbbrBufferSize);
    private bool _libraryEnabled = true;

    // Livery options
    private bool _usePrimary;
    private Vector3 _primaryColor = new(0.75f, 0.78f, 0.82f);
    private bool _useAccent;
    private Vector3 _accentColor = new(0.18f, 0.48f, 0.86f);
    private bool _useSecondary;
    private Vector3 _secondaryColor = new(0.88f, 0.72f, 0.24f);
    private int _patternIndex;
    private int _emblemIndex;
    private byte[] _codePrefixBuffer = Utils.BytesFromString("", PrefixBufferSize);

    // Ship design rules (layout rules)
    private int _crossSectionIndex;
    private int _noseShapeIndex;
    private int _sternShapeIndex;
    private bool _symmetric = true;
    private bool _spacedArmor;
    private bool _enginesSideBySide;
    private float _sideSlopeDeg = 45f;
    private float _targetAspect = 3.0f;
    private bool _customizeShipRules;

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
        return System.IO.Path.Combine(baseDir, FactionProfileStore.DefaultProfilesFolderName);
    }

    public void OpenForNewProfile(string? suggestedName, string? suggestedAbbr, Action<string, FactionProfileData> onCreated)
    {
        ResetDefaults(suggestedName, suggestedAbbr);
        _quickstartMode = false;
        _onCreated = onCreated;
        _onSkipped = null;
        SetActive(true);
    }

    public void OpenForFirstRunQuickstart(string? suggestedName, string? suggestedAbbr,
        Action<string, FactionProfileData> onCreated, Action onSkipped)
    {
        ResetDefaults(suggestedName, suggestedAbbr);
        _quickstartMode = true;
        _onCreated = onCreated;
        _onSkipped = onSkipped;
        SetActive(true);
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
        _useAccent = false;
        _useSecondary = false;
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
        var openSize = new Vector2(Math.Min(540f, viewport.X - 40f), Math.Min(560f, viewport.Y - 40f));
        ImGui.SetNextWindowSize(openSize, ImGuiCond.Appearing);
        ImGui.SetNextWindowPos((viewport - openSize) / 2f, ImGuiCond.Appearing);

        string title = _quickstartMode ? "Create Your Faction Profile" : "New Faction Profile";
        using var w = Window.Scope(title + "###faction-profile-modal", ref IsActive, _flags);
        if (!w.Visible)
            return;

        if (_quickstartMode)
        {
            ImGui.TextWrapped("Create a reusable faction profile to keep your livery, ship design rules, and designs across campaigns.");
            ImGui.Spacing();
        }

        if (!string.IsNullOrEmpty(_error))
        {
            ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 0.35f, 0.35f, 1f));
            ImGui.TextWrapped(_error);
            ImGui.PopStyleColor();
            ImGui.Spacing();
        }

        DisplayHelpers.Header("IDENTITY");
        ImGui.InputText("Profile Name", _nameBuffer, NameBufferSize);
        ImGui.InputText("Abbreviation", _abbrBuffer, AbbrBufferSize);
        ImGui.Checkbox("Load & auto-save profile designs", ref _libraryEnabled);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Saved designs appear automatically as you research their prerequisite techs, and new/edited designs auto-save back to this profile.");

        ImGui.Spacing();
        if (ImGui.CollapsingHeader("Faction Livery (optional)", ImGuiTreeNodeFlags.DefaultOpen))
        {
            ImGui.Checkbox("Custom Hull Colour", ref _usePrimary);
            if (_usePrimary)
            {
                ImGui.SameLine();
                ImGui.ColorEdit3("##livery-primary", ref _primaryColor, ImGuiColorEditFlags.NoInputs);
            }

            ImGui.Checkbox("Custom Accent Colour", ref _useAccent);
            if (_useAccent)
            {
                ImGui.SameLine();
                ImGui.ColorEdit3("##livery-accent", ref _accentColor, ImGuiColorEditFlags.NoInputs);
            }

            ImGui.Checkbox("Custom Secondary Colour", ref _useSecondary);
            if (_useSecondary)
            {
                ImGui.SameLine();
                ImGui.ColorEdit3("##livery-secondary", ref _secondaryColor, ImGuiColorEditFlags.NoInputs);
            }

            ImGui.Combo("Pattern", ref _patternIndex, PatternLabels, PatternLabels.Length);
            ImGui.Combo("Emblem", ref _emblemIndex, EmblemLabels, EmblemLabels.Length);
            ImGui.InputText("Hull Code Prefix", _codePrefixBuffer, PrefixBufferSize);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Optional 1-4 characters (A-Z, 0-9, -) used on ship hulls.");
        }

        ImGui.Spacing();
        if (ImGui.CollapsingHeader("Ship Design Rules (optional)"))
        {
            ImGui.Checkbox("Customize default ship layout rules", ref _customizeShipRules);
            if (_customizeShipRules)
            {
                ImGui.Combo("Hull Cross-Section", ref _crossSectionIndex, CrossSectionLabels, CrossSectionLabels.Length);
                ImGui.Combo("Nose Shape", ref _noseShapeIndex, EndShapeLabels, EndShapeLabels.Length);
                ImGui.Combo("Stern Shape", ref _sternShapeIndex, EndShapeLabels, EndShapeLabels.Length);
                ImGui.Checkbox("Symmetric Hull", ref _symmetric);
                ImGui.Checkbox("Spaced Armor", ref _spacedArmor);
                ImGui.Checkbox("Engines Side-by-Side", ref _enginesSideBySide);
                ImGui.SliderFloat("Side Slope (deg)", ref _sideSlopeDeg, 10f, 80f, "%.0f");
                ImGui.SliderFloat("Target Aspect Ratio", ref _targetAspect, 1.5f, 8.0f, "%.1f");
            }
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        if (_quickstartMode)
        {
            if (ImGui.Button("Skip", new Vector2(110f, 0)))
            {
                var skipped = _onSkipped;
                IsActive = false;
                skipped?.Invoke();
            }
        }
        else
        {
            if (ImGui.Button("Cancel", new Vector2(110f, 0)))
                IsActive = false;
        }

        ImGui.SameLine();
        string primaryLabel = _quickstartMode ? "Create & Start" : "Create Profile";
        if (ImGui.Button(primaryLabel, new Vector2(150f, 0)))
            TryCreate();
    }

    private void TryCreate()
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
            CodePrefix: string.IsNullOrEmpty(prefix) ? null : prefix);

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

        var profile = new FactionProfileData
        {
            Name = name,
            Abbreviation = abbr,
            LibraryEnabled = _libraryEnabled,
            ShipLivery = livery.IsEmpty() ? null : livery,
            DefaultShipLayoutRules = rules,
        };

        try
        {
            string folder = FactionProfileStore.CreateNew(GetProfilesRootPath(), profile);
            var created = _onCreated;
            IsActive = false;
            created?.Invoke(folder, profile);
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
