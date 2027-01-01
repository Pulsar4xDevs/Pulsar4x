using System;
using System.IO;
using System.Linq;
using System.Numerics;
using ImGuiNET;

namespace Pulsar4X.Client.Interface.Widgets;

/// <summary>
/// A generic ImGui save/load file dialog. Callers pass sidebar locations and an
/// optional filter extension; the widget has no game-specific paths.
/// </summary>
public static class FileDialog
{
    public enum SaveOrLoad
    {
        Save,
        Load
    }

    const float SidebarWidth = 132f;
    const string DeletePopup = "Delete file?";
    const string OverwritePopup = "Overwrite file?";

    static readonly Vector4 FolderColor = new(0.70f, 0.85f, 1f, 1f);
    // Soft green, distinct from the error colour.
    static readonly Vector4 SuccessColor = new(0.60f, 0.78f, 0.60f, 1f);
    static readonly Vector4 ErrorColor = new(1f, 0.35f, 0.35f, 1f);
    const ImGuiTableFlags TableFlags = ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp;

    static string _pathString = Directory.GetCurrentDirectory();
    static string _curDir = Directory.GetCurrentDirectory();
    static readonly FileDialogSelection _selection = new();
    static bool _showAllFiles;
    static FileDialogLogic.SortColumn _sortColumn = FileDialogLogic.SortColumn.Name;
    static FileDialogLogic.SortOrder _sortOrder = FileDialogLogic.SortOrder.Ascending;
    static FileDialogStatus? _inlineStatus;
    static readonly FileDialogConfirmState _confirm = new();
    static bool _wasOpen;
    static SaveOrLoad _dialogType = SaveOrLoad.Save;
    static FileDialogOptions _options;

    public static bool DisplaySave(ref string path, ref string fileName, ref bool isActive, FileDialogOptions options, string? error = null)
    {
        _dialogType = SaveOrLoad.Save;
        _options = options;
        return Display(ref path, ref fileName, ref isActive, error);
    }

    public static bool DisplayLoad(ref string path, ref string fileName, ref bool isActive, FileDialogOptions options, string? error = null)
    {
        _dialogType = SaveOrLoad.Load;
        _options = options;
        return Display(ref path, ref fileName, ref isActive, error);
    }

    static bool Display(ref string path, ref string fileName, ref bool IsActive, string? error)
    {
        bool accepted = false;
        if (string.IsNullOrEmpty(path))
            _pathString = _curDir;
        else
            _pathString = path;

        TryNormalizePath();

        if (!_wasOpen)
        {
            _confirm.Reset();
            _selection.Clear();
            _inlineStatus = null;
            _wasOpen = true;
        }

        string title = !string.IsNullOrWhiteSpace(_options.Title)
            ? _options.Title!
            : (_dialogType == SaveOrLoad.Save ? "Save" : "Load");
        ImGui.SetNextWindowSize(new Vector2(760, 480), ImGuiCond.FirstUseEver);
        Window.Begin(title, ref IsActive);

        var listed = LoadListing(out var listError);
        var visibleFiles = listed.Where(e => !e.IsDirectory).Select(e => e.Name).ToList();
        FileDialogStatus? status = _inlineStatus;
        if (status == null && listError != null)
            status = FileDialogStatus.Error(listError);
        else if (status == null && error != null)
            status = FileDialogStatus.Error(error);

        float bottom = BottomReserve(status);
        var avail = ImGui.GetContentRegionAvail();
        float bodyHeight = Math.Max(80f, avail.Y - bottom);

        var locations = _options.Locations ?? System.Array.Empty<FileDialogLocation>();
        bool showSidebar = locations.Count > 0;
        if (showSidebar)
        {
            if (ImGui.BeginChild("##file-dialog-sidebar", new Vector2(SidebarWidth, bodyHeight), ImGuiChildFlags.Borders))
                DrawSidebar(locations);
            ImGui.EndChild();
            ImGui.SameLine();
        }
        if (ImGui.BeginChild("##file-dialog-main", new Vector2(0, bodyHeight), ImGuiChildFlags.Borders))
        {
            DrawPathBar();
            accepted |= DrawTable(listed, ref fileName);
        }
        ImGui.EndChild();

        DrawFooter(visibleFiles, status, ref fileName, ref IsActive, ref accepted);

        bool deleteOpened = _confirm.TakeOpenDelete();
        if (deleteOpened)
            ImGui.OpenPopup(DeletePopup);
        bool overwriteOpened = _confirm.TakeOpenOverwrite();
        if (overwriteOpened)
            ImGui.OpenPopup(OverwritePopup);

        DrawDeletePopup(visibleFiles, ref fileName, deleteOpened);
        accepted |= DrawOverwritePopup(ref IsActive, overwriteOpened);

        Window.End();

        // Any close path (Cancel, title-bar X via p_open, confirm) drops confirm state.
        if (!IsActive)
        {
            _confirm.Reset();
            _selection.Clear();
            _wasOpen = false;
        }
        path = _pathString;
        return accepted && !IsActive;
    }

    static void TryNormalizePath()
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(_pathString))
                _pathString = Path.GetFullPath(_pathString);
        }
        catch (Exception ex) when (ex is ArgumentException or PathTooLongException or NotSupportedException)
        {
            // Keep the raw string; listing will report the error.
        }
    }

    static float BottomReserve(FileDialogStatus? status)
    {
        float row = ImGui.GetFrameHeightWithSpacing();
        float h = row * 2 + 6;
        if (status != null)
            h += ImGui.GetTextLineHeightWithSpacing() * 2;
        return h;
    }

    static System.Collections.Generic.List<FileDialogLogic.Entry> LoadListing(out string? listError)
    {
        if (!FileDialogLogic.TryListFolder(_pathString, _showAllFiles, out var entries, out listError, _options.FilterExtension))
            entries = new System.Collections.Generic.List<FileDialogLogic.Entry>();
        if (_options.ExtraEntries != null && !string.IsNullOrWhiteSpace(_pathString))
        {
            var extras = _options.ExtraEntries(_pathString) ?? System.Array.Empty<FileDialogLogic.ExtraEntry>();
            entries = FileDialogLogic.MergeExtras(entries, extras);
        }
        return FileDialogLogic.SortEntries(entries, _sortColumn, _sortOrder);
    }

    static void DrawSidebar(System.Collections.Generic.IReadOnlyList<FileDialogLocation> locations)
    {
        ImGui.PushItemWidth(SidebarWidth - 16);
        foreach (var location in locations)
        {
            bool ok = FileDialogLogic.IsLocationAvailable(location, out var unavailable);
            ImGui.BeginDisabled(!ok);
            if (ImGui.Button(location.Label, new Vector2(-1, 0)) && ok && location.Path != null)
                SetFolder(location.Path);
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            {
                string? tip = ok ? location.Tooltip : unavailable;
                if (!string.IsNullOrEmpty(tip))
                    PlainText.Tooltip(tip);
            }
        }
        ImGui.PopItemWidth();
    }

    static void SetFolder(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
            return;
        _pathString = folder;
        TryNormalizePath();
        _selection.Clear();
        _inlineStatus = null;
    }

    static void DrawPathBar()
    {
        string? parent = FileDialogLogic.ParentPath(_pathString);
        ImGui.BeginDisabled(parent == null);
        if (ImGui.Button("Up"))
            SetFolder(parent!);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Go to the parent folder");
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(_pathString);
    }

    static bool DrawTable(System.Collections.Generic.List<FileDialogLogic.Entry> listed, ref string fileName)
    {
        bool accepted = false;
        var flags = TableFlags
            | ImGuiTableFlags.Sortable
            | ImGuiTableFlags.ScrollY
            | ImGuiTableFlags.Resizable
            | ImGuiTableFlags.PadOuterX;
        var tableSize = new Vector2(-1, -1);
        if (!ImGui.BeginTable("##file-dialog-table", 3, flags, tableSize))
            return false;

        ImGui.TableSetupColumn("Name", ImGuiTableColumnFlags.DefaultSort | ImGuiTableColumnFlags.WidthStretch, 0.55f, 0);
        ImGui.TableSetupColumn("Modified", ImGuiTableColumnFlags.WidthFixed, 150f, 1);
        ImGui.TableSetupColumn("Size", ImGuiTableColumnFlags.WidthFixed, 80f, 2);
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableHeadersRow();
        ApplySortSpecs();

        foreach (var entry in listed)
        {
            bool selected = _selection.Contains(entry.Name)
                || (entry.IsDirectory && string.Equals(_selection.LastClickedName, entry.Name, StringComparison.Ordinal));
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            if (entry.IsDirectory)
                ImGui.PushStyleColor(ImGuiCol.Text, FolderColor);
            string label = FileDialogLogic.DisplayName(entry) + "##" + entry.Name;
            if (ImGui.Selectable(label, selected, ImGuiSelectableFlags.SpanAllColumns | ImGuiSelectableFlags.AllowDoubleClick | ImGuiSelectableFlags.AllowOverlap))
            {
                var io = ImGui.GetIO();
                var kind = io.KeyShift ? FileDialogClickKind.Range
                    : io.KeyCtrl ? FileDialogClickKind.Toggle
                    : FileDialogClickKind.Plain;
                _selection.Click(entry.Name, entry.IsDirectory, listed, kind);
                if (_selection.SingleFileName != null)
                    fileName = _selection.SingleFileName;
                if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
                {
                    if (entry.IsDirectory)
                        SetFolder(Path.Combine(_pathString, entry.Name));
                    else
                    {
                        fileName = entry.Name;
                        accepted = RequestAccept(ref fileName);
                    }
                }
            }
            if (entry.IsDirectory)
                ImGui.PopStyleColor();

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(FileDialogLogic.FormatModified(entry.Modified));
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(entry.IsDirectory ? "" : FileDialogLogic.FormatSize(entry.SizeBytes));
        }

        ImGui.EndTable();

        if (ImGui.IsWindowFocused(ImGuiFocusedFlags.ChildWindows) && !ImGui.GetIO().WantTextInput
            && ImGui.IsKeyPressed(ImGuiKey.Enter, false))
        {
            accepted |= RequestEnter(ref fileName);
        }

        return accepted;
    }

    static unsafe void ApplySortSpecs()
    {
        var specs = ImGui.TableGetSortSpecs();
        if (specs.NativePtr == null || !specs.SpecsDirty)
            return;
        if (specs.SpecsCount > 0)
        {
            var spec = specs.Specs;
            _sortColumn = spec.ColumnIndex switch
            {
                1 => FileDialogLogic.SortColumn.Modified,
                2 => FileDialogLogic.SortColumn.Size,
                _ => FileDialogLogic.SortColumn.Name,
            };
            _sortOrder = spec.SortDirection == ImGuiSortDirection.Descending
                ? FileDialogLogic.SortOrder.Descending
                : FileDialogLogic.SortOrder.Ascending;
        }
        specs.SpecsDirty = false;
    }

    static void DrawFooter(
        System.Collections.Generic.List<string> visibleFiles,
        FileDialogStatus? status,
        ref string fileName,
        ref bool IsActive,
        ref bool accepted)
    {
        if (!string.IsNullOrEmpty(_options.FilterExtension))
        {
            ImGui.Checkbox("Show all files", ref _showAllFiles);
            ImGui.SameLine();
        }
        bool canDelete = _selection.CanDelete;
        ImGui.BeginDisabled(!canDelete);
        if (ImGui.Button("Delete"))
            _confirm.RequestDelete(_selection.SelectedNames);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            PlainText.Tooltip(canDelete
                ? (_selection.Count == 1
                    ? "Delete the selected file from this folder"
                    : "Delete the " + _selection.Count + " selected files")
                : "Select one or more files in this folder to delete them");

        if (status != null)
        {
            var color = status.Value.Kind == FileDialogStatusKind.Success
                ? SuccessColor
                : ErrorColor;
            ImGui.PushStyleColor(ImGuiCol.Text, color);
            ImGui.PushTextWrapPos(0);
            ImGui.TextUnformatted(status.Value.Message);
            ImGui.PopTextWrapPos();
            ImGui.PopStyleColor();
        }

        string action = _dialogType == SaveOrLoad.Save ? "Save" : "Load";
        var style = ImGui.GetStyle();
        float avail = ImGui.GetContentRegionAvail().X;
        float saveW = ImGui.CalcTextSize(action).X + style.FramePadding.X * 2 + 8;
        float cancelW = ImGui.CalcTextSize("Cancel").X + style.FramePadding.X * 2 + 8;
        float spacing = style.ItemSpacing.X;
        ImGui.SetNextItemWidth(Math.Max(80f, avail - saveW - cancelW - spacing * 2));
        if (ImGui.InputText("##filename", ref fileName, 255, ImGuiInputTextFlags.EnterReturnsTrue))
            accepted |= RequestAccept(ref fileName);
        ImGui.SameLine();
        if (ImGui.Button(action))
            accepted |= RequestAccept(ref fileName);
        ImGui.SameLine();
        if (ImGui.Button("Cancel"))
        {
            IsActive = false;
            accepted = false;
        }

        if (accepted && !_confirm.HoldsDialogOpen)
            IsActive = false;
    }

    static bool RequestEnter(ref string fileName)
    {
        if (_selection.LastClickedIsDirectory && _selection.LastClickedName != null)
        {
            SetFolder(Path.Combine(_pathString, _selection.LastClickedName));
            return false;
        }

        if (_selection.SingleFileName != null)
            fileName = _selection.SingleFileName;
        return RequestAccept(ref fileName);
    }

    static bool RequestAccept(ref string fileName)
    {
        if (_dialogType == SaveOrLoad.Save)
            fileName = FileDialogLogic.NormalizeSaveName(fileName, _options.FilterExtension);

        if (!FileDialogLogic.TryResolveInFolder(_pathString, fileName, out var full))
        {
            _inlineStatus = FileDialogStatus.Error(string.IsNullOrWhiteSpace(fileName)
                ? "Enter a file name."
                : "That file name is not valid in this folder.");
            return false;
        }

        if (Directory.Exists(full))
        {
            SetFolder(full);
            return false;
        }

        if (_dialogType == SaveOrLoad.Save && FileDialogLogic.WouldOverwrite(_pathString, fileName))
        {
            _confirm.RequestOverwrite(fileName);
            return false;
        }

        if (_dialogType == SaveOrLoad.Load && !File.Exists(full))
        {
            _inlineStatus = FileDialogStatus.Error("That file does not exist.");
            return false;
        }

        _inlineStatus = null;
        return true;
    }

    static bool EnterHeld()
        => ImGui.IsKeyDown(ImGuiKey.Enter) || ImGui.IsKeyDown(ImGuiKey.KeypadEnter);

    static void DrawDeletePopup(System.Collections.Generic.List<string> visibleFiles, ref string fileName, bool openedThisFrame)
    {
        bool open = true;
        if (!ImGui.BeginPopupModal(DeletePopup, ref open, ImGuiWindowFlags.AlwaysAutoResize))
            return;
        var names = _confirm.PendingDeleteNames;
        ImGui.TextUnformatted(FileDialogLogic.DeleteConfirmHeader(names));
        if (names.Count > 1)
        {
            float line = ImGui.GetTextLineHeightWithSpacing();
            float height = Math.Min(line * 10 + 8, line * names.Count + 8);
            if (ImGui.BeginChild("##delete-list", new Vector2(360, height), ImGuiChildFlags.Borders))
            {
                foreach (var n in names)
                    ImGui.TextUnformatted(n);
            }
            ImGui.EndChild();
        }
        bool allow = _confirm.AllowDestructive(openedThisFrame, EnterHeld());

        if (ImGui.Button("Cancel"))
        {
            _confirm.ClearDelete();
            ImGui.CloseCurrentPopup();
        }
        ImGui.SetItemDefaultFocus();
        ImGui.SameLine();
        ImGui.BeginDisabled(!allow);
        if (ImGui.Button("Delete") && allow)
        {
            var results = FileDialogLogic.DeleteFiles(_pathString, names, visibleFiles);
            _inlineStatus = FileDialogLogic.FormatDeleteSummary(results);
            if (fileName.Length > 0)
            {
                foreach (var r in results)
                {
                    if (r.Ok && string.Equals(fileName, r.Name, StringComparison.Ordinal))
                    {
                        fileName = "";
                        break;
                    }
                }
            }
            _selection.Clear();
            _confirm.ClearDelete();
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndDisabled();
        ImGui.EndPopup();
        if (!open)
            _confirm.ClearDelete();
    }

    static bool DrawOverwritePopup(ref bool IsActive, bool openedThisFrame)
    {
        bool open = true;
        if (!ImGui.BeginPopupModal(OverwritePopup, ref open, ImGuiWindowFlags.AlwaysAutoResize))
            return false;
        string name = _confirm.PendingOverwriteName ?? "";
        ImGui.TextUnformatted(FileDialogLogic.OverwriteConfirmMessage(name));
        bool allow = _confirm.AllowDestructive(openedThisFrame, EnterHeld());
        bool accepted = false;

        if (ImGui.Button("Cancel"))
        {
            _confirm.ClearOverwrite();
            ImGui.CloseCurrentPopup();
        }
        ImGui.SetItemDefaultFocus();
        ImGui.SameLine();
        ImGui.BeginDisabled(!allow);
        if (ImGui.Button("Overwrite") && allow)
        {
            accepted = true;
            IsActive = false;
            _confirm.ClearOverwrite();
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndDisabled();
        ImGui.EndPopup();
        if (!open)
            _confirm.ClearOverwrite();
        return accepted;
    }
}
