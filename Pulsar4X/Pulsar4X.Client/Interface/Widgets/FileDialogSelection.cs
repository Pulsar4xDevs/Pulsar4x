using System;
using System.Collections.Generic;

namespace Pulsar4X.Client.Interface.Widgets;

public enum FileDialogClickKind
{
    Plain,
    Toggle,
    Range,
}

/// <summary>
/// Multi-select for the file dialog listing. Folders and ".." cannot be selected
/// for delete. No ImGui.
/// </summary>
public sealed class FileDialogSelection
{
    readonly List<string> _selected = new();
    string? _anchorName;
    string? _lastClickedName;
    bool _lastClickedIsDirectory;

    public IReadOnlyList<string> SelectedNames => _selected;
    public int Count => _selected.Count;

    /// <summary>The file name to show in the box when exactly one file is selected.</summary>
    public string? SingleFileName => _selected.Count == 1 ? _selected[0] : null;

    public bool CanDelete => _selected.Count > 0;

    public string? LastClickedName => _lastClickedName;
    public bool LastClickedIsDirectory => _lastClickedIsDirectory;
    public string? AnchorName => _anchorName;

    public bool Contains(string name)
    {
        foreach (var n in _selected)
        {
            if (NamesEqual(n, name))
                return true;
        }
        return false;
    }

    public void Clear()
    {
        _selected.Clear();
        _anchorName = null;
        _lastClickedName = null;
        _lastClickedIsDirectory = false;
    }

    public static bool CanSelectForDelete(string name, bool isDirectory)
        => !isDirectory && name is not "." and not "..";

    public void Click(
        string name,
        bool isDirectory,
        IReadOnlyList<FileDialogLogic.Entry> displayOrder,
        FileDialogClickKind kind)
    {
        _lastClickedName = name;
        _lastClickedIsDirectory = isDirectory;

        switch (kind)
        {
            case FileDialogClickKind.Toggle:
                if (!CanSelectForDelete(name, isDirectory))
                    return;
                if (Contains(name))
                    Remove(name);
                else
                    _selected.Add(name);
                _anchorName = name;
                break;

            case FileDialogClickKind.Range:
                SelectRange(name, displayOrder);
                _anchorName ??= name;
                break;

            default:
                _selected.Clear();
                if (CanSelectForDelete(name, isDirectory))
                    _selected.Add(name);
                _anchorName = name;
                break;
        }
    }

    void SelectRange(string name, IReadOnlyList<FileDialogLogic.Entry> displayOrder)
    {
        int target = IndexOf(displayOrder, name);
        int anchor = _anchorName != null ? IndexOf(displayOrder, _anchorName) : target;
        if (target < 0)
            return;
        if (anchor < 0)
            anchor = target;

        int from = Math.Min(anchor, target);
        int to = Math.Max(anchor, target);
        _selected.Clear();
        for (int i = from; i <= to; i++)
        {
            var entry = displayOrder[i];
            if (CanSelectForDelete(entry.Name, entry.IsDirectory) && !Contains(entry.Name))
                _selected.Add(entry.Name);
        }
    }

    void Remove(string name)
    {
        for (int i = _selected.Count - 1; i >= 0; i--)
        {
            if (NamesEqual(_selected[i], name))
                _selected.RemoveAt(i);
        }
    }

    static int IndexOf(IReadOnlyList<FileDialogLogic.Entry> order, string name)
    {
        for (int i = 0; i < order.Count; i++)
        {
            if (NamesEqual(order[i].Name, name))
                return i;
        }
        return -1;
    }

    static bool NamesEqual(string a, string b)
        => string.Equals(a, b,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
