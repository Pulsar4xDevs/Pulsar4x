using System;
using System.Collections.Generic;
using System.IO;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client.Interface.Menus;

/// <summary>
/// Pulsar-side locations and filters for <see cref="FileDialog"/>. The widget itself
/// has no game-specific paths or extensions.
/// </summary>
public static class FileDialogLocations
{
    public const string SaveExtension = ".sav";

    /// <summary>The folder SaveGame and LoadGame open in, created at client startup.</summary>
    public static string? DefaultSavesFolder()
    {
        string? app = PulsarMainWindow.GetAppDataPath();
        if (string.IsNullOrEmpty(app))
            return null;
        return Path.Combine(app, PulsarMainWindow.SavesPath);
    }

    /// <summary>Relative binary-output basemod folder used by the data editor.</summary>
    public static string DataBasemodPath() => "Data/basemod";

    /// <summary>Source-tree GameData/basemod, found by walking up to a Pulsar4X directory.</summary>
    public static string? SourceBasemodPath(string? startDirectory = null)
    {
        DirectoryInfo? dir;
        try
        {
            dir = new DirectoryInfo(startDirectory ?? Directory.GetCurrentDirectory());
        }
        catch (Exception ex) when (ex is ArgumentException or PathTooLongException or NotSupportedException)
        {
            return null;
        }

        while (dir != null)
        {
            if (dir.Name == "Pulsar4X")
                return Path.Combine(dir.FullName, "GameData", "basemod");
            dir = dir.Parent;
        }

        return null;
    }

    public static IReadOnlyList<FileDialogLocation> GameSaves() => new[]
    {
        new FileDialogLocation("Saves", DefaultSavesFolder(), "The default saves folder"),
        new FileDialogLocation("Docs", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
        new FileDialogLocation("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.Desktop)),
    };

    public static IReadOnlyList<FileDialogLocation> ModEditor() => new[]
    {
        new FileDialogLocation("Data/basemod", DataBasemodPath(), "Save to Binary location"),
        new FileDialogLocation("GameData/basemod", SourceBasemodPath(), "Save to Source location"),
        new FileDialogLocation("Docs", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
    };

    public static FileDialogOptions GameSave() => new()
    {
        Locations = GameSaves(),
        FilterExtension = SaveExtension,
        Title = "Save Game",
    };

    public static FileDialogOptions GameLoad() => new()
    {
        Locations = GameSaves(),
        FilterExtension = SaveExtension,
        Title = "Load Game",
    };

    /// <summary>
    /// The data/mod editor historically listed every file (no extension filter).
    /// </summary>
    public static FileDialogOptions ModEditorSave() => new()
    {
        Locations = ModEditor(),
        FilterExtension = null,
        Title = "Save",
    };

    public static FileDialogOptions ModEditorLoad() => new()
    {
        Locations = ModEditor(),
        FilterExtension = null,
        Title = "Load",
    };
}
