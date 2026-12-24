using System;
using System.IO;
using NUnit.Framework;
using Pulsar4X.Client.Interface.Menus;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Tests;

/// <summary>Pure file-dialog rules. No ImGui and no game.</summary>
[TestFixture]
public class FileDialogTests
{
    string _dir = "";

    [SetUp]
    public void SetUp()
    {
        _dir = Path.Combine(Path.GetTempPath(), "p4x-filedialog-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TearDown]
    public void TearDown()
    {
        if (string.IsNullOrEmpty(_dir) || !Directory.Exists(_dir))
            return;
        try
        {
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(_dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        catch (Exception)
        {
            // still try to delete
        }

        try { Directory.Delete(_dir, recursive: true); }
        catch (Exception) { }
    }

    [Test]
    public void SaveExtension_MatchesSaveGame()
    {
        Assert.That(FileDialogLocations.SaveExtension, Is.EqualTo(".sav"));
    }

    [Test]
    public void IsPlainEntryName_RejectsTraversalAndRootedPaths()
    {
        Assert.That(FileDialogLogic.IsPlainEntryName("savegame.sav"), Is.True);
        Assert.That(FileDialogLogic.IsPlainEntryName("my save.sav"), Is.True);
        Assert.That(FileDialogLogic.IsPlainEntryName(null), Is.False);
        Assert.That(FileDialogLogic.IsPlainEntryName(""), Is.False);
        Assert.That(FileDialogLogic.IsPlainEntryName("   "), Is.False);
        Assert.That(FileDialogLogic.IsPlainEntryName("."), Is.False);
        Assert.That(FileDialogLogic.IsPlainEntryName(".."), Is.False);
        Assert.That(FileDialogLogic.IsPlainEntryName("../secret.sav"), Is.False);
        Assert.That(FileDialogLogic.IsPlainEntryName("..\\secret.sav"), Is.False);
        Assert.That(FileDialogLogic.IsPlainEntryName("folder/file.sav"), Is.False);
        Assert.That(FileDialogLogic.IsPlainEntryName("folder\\file.sav"), Is.False);
        Assert.That(FileDialogLogic.IsPlainEntryName("/tmp/file.sav"), Is.False);
    }

    [Test]
    public void TryResolveInFolder_AcceptsAFileInTheFolder_AndRejectsTraversal()
    {
        Assert.That(FileDialogLogic.TryResolveInFolder(_dir, "a.sav", out var path), Is.True);
        Assert.That(FileDialogLogic.PathsEqual(Path.GetDirectoryName(path)!, _dir), Is.True);
        Assert.That(Path.GetFileName(path), Is.EqualTo("a.sav"));

        Assert.That(FileDialogLogic.TryResolveInFolder(_dir, "../escape.sav", out _), Is.False);
        Assert.That(FileDialogLogic.TryResolveInFolder(_dir, "..", out _), Is.False);
        Assert.That(FileDialogLogic.TryResolveInFolder(_dir, "sub/a.sav", out _), Is.False);
        Assert.That(FileDialogLogic.TryResolveInFolder(null, "a.sav", out _), Is.False);
    }

    [Test]
    public void TryGetDeletableFile_AllowsOnlyListedFilesInTheCurrentFolder()
    {
        string file = Path.Combine(_dir, "keep.sav");
        File.WriteAllText(file, "ok");
        Directory.CreateDirectory(Path.Combine(_dir, "subdir"));
        var listing = new[] { "keep.sav" };

        Assert.That(FileDialogLogic.TryGetDeletableFile(_dir, "keep.sav", listing, out var full, out var refusal), Is.True);
        Assert.That(FileDialogLogic.PathsEqual(full, file), Is.True);
        Assert.That(refusal, Is.Null);

        Assert.That(FileDialogLogic.TryGetDeletableFile(_dir, "subdir", listing, out _, out refusal), Is.False,
            "directories are never deletable");
        Assert.That(FileDialogLogic.TryGetDeletableFile(_dir, "subdir", new[] { "subdir" }, out _, out _), Is.False,
            "a directory in the listing is still refused");
        Assert.That(FileDialogLogic.TryGetDeletableFile(_dir, "keep.sav", Array.Empty<string>(), out _, out _), Is.False,
            "a file not in the current listing must be refused");
        Assert.That(FileDialogLogic.TryGetDeletableFile(_dir, "missing.sav", new[] { "missing.sav" }, out _, out _), Is.False,
            "listing cannot vouch for a file that is not on disk");
        Assert.That(FileDialogLogic.TryGetDeletableFile(_dir, "../keep.sav", listing, out _, out _), Is.False);
    }

    [Test]
    public void TryGetDeletableFile_RefusesADirectorySymlink()
    {
        string target = Path.Combine(_dir, "realdir");
        Directory.CreateDirectory(target);
        string link = Path.Combine(_dir, "linkdir");
        try
        {
            Directory.CreateSymbolicLink(link, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException or NotSupportedException)
        {
            Assert.Ignore("Symbolic links are not permitted in this environment: " + ex.Message);
        }

        if (!Directory.Exists(link) && !File.Exists(link))
            Assert.Ignore("The created symlink is not visible.");

        Assert.That(
            FileDialogLogic.TryGetDeletableFile(_dir, "linkdir", new[] { "linkdir" }, out _, out var refusal),
            Is.False);
        Assert.That(refusal, Does.Contain("Folder").IgnoreCase);
    }

    [Test]
    public void TryDeleteFile_RemovesAListedFile_AndReportsFailureAfterwards()
    {
        string name = "gone.sav";
        File.WriteAllText(Path.Combine(_dir, name), "bye");
        var listing = new[] { name };

        Assert.That(FileDialogLogic.TryDeleteFile(_dir, name, listing, out var error), Is.True);
        Assert.That(error, Is.Null);
        Assert.That(File.Exists(Path.Combine(_dir, name)), Is.False);

        Assert.That(FileDialogLogic.TryDeleteFile(_dir, name, listing, out error), Is.False);
        Assert.That(error, Is.Not.Null);
    }

    [Test]
    public void TryDeleteFile_ReportsAnErrorWhenTheDirectoryIsNotWritable()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Ignore("Unix permission bits are used for this case.");
            return;
        }

        string name = "locked.sav";
        File.WriteAllText(Path.Combine(_dir, name), "x");
        var listing = new[] { name };
        try
        {
            File.SetUnixFileMode(_dir, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }
        catch (Exception ex)
        {
            Assert.Ignore("Could not revoke directory write permission: " + ex.Message);
        }

        try
        {
            Assert.That(FileDialogLogic.TryDeleteFile(_dir, name, listing, out var error), Is.False);
            Assert.That(error, Does.Contain("Could not delete"));
            Assert.That(File.Exists(Path.Combine(_dir, name)), Is.True, "the file should still be there");
        }
        finally
        {
            File.SetUnixFileMode(_dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Test]
    public void WouldOverwrite_IsTrueOnlyForAnExistingFileInTheFolder()
    {
        File.WriteAllText(Path.Combine(_dir, "exists.sav"), "1");
        Directory.CreateDirectory(Path.Combine(_dir, "folder.sav"));
        Assert.That(FileDialogLogic.WouldOverwrite(_dir, "exists.sav"), Is.True);
        Assert.That(FileDialogLogic.WouldOverwrite(_dir, "missing.sav"), Is.False);
        Assert.That(FileDialogLogic.WouldOverwrite(_dir, "folder.sav"), Is.False, "a directory must not count as an overwrite");
        Assert.That(FileDialogLogic.WouldOverwrite(_dir, "../exists.sav"), Is.False);
        Assert.That(FileDialogLogic.WouldOverwrite(_dir, ""), Is.False);
    }

    [Test]
    public void MatchesSaveFilter_KeepsFolders_AndHidesNonSavFilesUntilShowAll()
    {
        Assert.That(FileDialogLogic.MatchesSaveFilter("saves", isDirectory: true, showAllFiles: false, ".sav"), Is.True);
        Assert.That(FileDialogLogic.MatchesSaveFilter("game.sav", isDirectory: false, showAllFiles: false, ".sav"), Is.True);
        Assert.That(FileDialogLogic.MatchesSaveFilter("GAME.SAV", isDirectory: false, showAllFiles: false, ".sav"), Is.True);
        Assert.That(FileDialogLogic.MatchesSaveFilter("notes.txt", isDirectory: false, showAllFiles: false, ".sav"), Is.False);
        Assert.That(FileDialogLogic.MatchesSaveFilter("notes.txt", isDirectory: false, showAllFiles: true, ".sav"), Is.True);
        Assert.That(FileDialogLogic.MatchesSaveFilter("notes.txt", isDirectory: false, showAllFiles: false, null), Is.True,
            "a null filter lists every file");
        Assert.That(FileDialogLogic.MatchesSaveFilter("item.json", isDirectory: false, showAllFiles: false, ".json"), Is.True);
        Assert.That(FileDialogLogic.MatchesSaveFilter("item.sav", isDirectory: false, showAllFiles: false, ".json"), Is.False);
    }

    [Test]
    public void TryListFolder_FiltersToSavByDefault_AndListsFoldersFirstAfterSort()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "zeta"));
        Directory.CreateDirectory(Path.Combine(_dir, "alpha"));
        File.WriteAllText(Path.Combine(_dir, "b.sav"), "bb");
        File.WriteAllText(Path.Combine(_dir, "a.sav"), "a");
        File.WriteAllText(Path.Combine(_dir, "readme.txt"), "no");

        Assert.That(FileDialogLogic.TryListFolder(_dir, showAllFiles: false, out var entries, out var error, ".sav"), Is.True);
        Assert.That(error, Is.Null);
        Assert.That(entries, Has.None.Matches<FileDialogLogic.Entry>(e => e.Name == "readme.txt"));
        Assert.That(entries, Has.Some.Matches<FileDialogLogic.Entry>(e => e.Name == "a.sav" && !e.IsDirectory));
        Assert.That(entries, Has.Some.Matches<FileDialogLogic.Entry>(e => e.Name == "alpha" && e.IsDirectory));

        var sorted = FileDialogLogic.SortEntries(entries, FileDialogLogic.SortColumn.Name, FileDialogLogic.SortOrder.Ascending);
        Assert.That(sorted[0].Name, Is.EqualTo("alpha"));
        Assert.That(sorted[1].Name, Is.EqualTo("zeta"));
        Assert.That(sorted[2].Name, Is.EqualTo("a.sav"));
        Assert.That(sorted[3].Name, Is.EqualTo("b.sav"));

        var bySizeDesc = FileDialogLogic.SortEntries(entries, FileDialogLogic.SortColumn.Size, FileDialogLogic.SortOrder.Descending);
        Assert.That(bySizeDesc[0].IsDirectory, Is.True, "folders stay above files when sorting by size");
        Assert.That(bySizeDesc[1].IsDirectory, Is.True);
        Assert.That(bySizeDesc[2].Name, Is.EqualTo("b.sav"), "larger file first");
        Assert.That(bySizeDesc[3].Name, Is.EqualTo("a.sav"));
    }

    [Test]
    public void SortEntries_ByModified_KeepsFoldersFirst()
    {
        var older = DateTime.Now.AddDays(-2);
        var newer = DateTime.Now;
        var entries = new[]
        {
            new FileDialogLogic.Entry("new.sav", false, newer, 1),
            new FileDialogLogic.Entry("old.sav", false, older, 1),
            new FileDialogLogic.Entry("dir", true, older, null),
        };
        var asc = FileDialogLogic.SortEntries(entries, FileDialogLogic.SortColumn.Modified, FileDialogLogic.SortOrder.Ascending);
        Assert.That(asc[0].Name, Is.EqualTo("dir"));
        Assert.That(asc[1].Name, Is.EqualTo("old.sav"));
        Assert.That(asc[2].Name, Is.EqualTo("new.sav"));
    }

    [Test]
    public void FormatSize_AndConfirmMessages()
    {
        Assert.That(FileDialogLogic.FormatSize(null), Is.EqualTo("-"));
        Assert.That(FileDialogLogic.FormatSize(0), Is.EqualTo("0 B"));
        Assert.That(FileDialogLogic.FormatSize(512), Is.EqualTo("512 B"));
        Assert.That(FileDialogLogic.FormatSize(2048), Is.EqualTo("2 KB"));
        Assert.That(FileDialogLogic.DeleteConfirmMessage("x.sav"), Is.EqualTo("Delete 'x.sav'? This cannot be undone."));
        Assert.That(FileDialogLogic.OverwriteConfirmMessage("x.sav"), Is.EqualTo("'x.sav' already exists. Overwrite it?"));
        Assert.That(FileDialogLogic.DisplayName(new FileDialogLogic.Entry("saves", true, default, null)),
            Is.EqualTo("[DIR] saves"));
        Assert.That(FileDialogLogic.DisplayName(new FileDialogLogic.Entry("x.sav", false, default, 1)),
            Is.EqualTo("x.sav"));
    }

    [Test]
    public void ParentPath_ReturnsTheParent_AndNullAtRoot()
    {
        var parent = FileDialogLogic.ParentPath(_dir);
        Assert.That(parent, Is.EqualTo(Directory.GetParent(_dir)!.FullName));
        var root = Path.GetPathRoot(_dir);
        Assert.That(FileDialogLogic.ParentPath(root), Is.Null);
    }
    [Test]
    public void NormalizeSaveName_AppendsSavWhenThereIsNoExtension()
    {
        Assert.That(FileDialogLogic.NormalizeSaveName("foo", ".sav"), Is.EqualTo("foo.sav"));
        Assert.That(FileDialogLogic.NormalizeSaveName("  foo  ", ".sav"), Is.EqualTo("foo.sav"));
        Assert.That(FileDialogLogic.NormalizeSaveName("foo.sav", ".sav"), Is.EqualTo("foo.sav"));
        Assert.That(FileDialogLogic.NormalizeSaveName("FOO.SAV", ".sav"), Is.EqualTo("FOO.SAV"));
        Assert.That(FileDialogLogic.NormalizeSaveName("foo.txt", ".sav"), Is.EqualTo("foo.txt"),
            "a name that already has another extension is kept as typed");
        Assert.That(FileDialogLogic.NormalizeSaveName("foo.", ".sav"), Is.EqualTo("foo.sav"));
        Assert.That(FileDialogLogic.NormalizeSaveName("", ".sav"), Is.EqualTo(""));
        Assert.That(FileDialogLogic.NormalizeSaveName(null, ".sav"), Is.EqualTo(""));
    }

    [Test]
    public void NormalizeSaveName_MakesWouldOverwriteSeeAnExistingSav()
    {
        File.WriteAllText(Path.Combine(_dir, "foo.sav"), "1");
        string name = FileDialogLogic.NormalizeSaveName("foo", ".sav");
        Assert.That(name, Is.EqualTo("foo.sav"));
        Assert.That(FileDialogLogic.WouldOverwrite(_dir, name), Is.True,
            "typing foo when foo.sav exists must go through the overwrite confirm");
        Assert.That(FileDialogLogic.WouldOverwrite(_dir, "foo"), Is.False,
            "the un-normalized name must not be used for the exists check");
    }

    [Test]
    public void ConfirmState_ResetClearsPendingAndOpenFlags()
    {
        var state = new FileDialogConfirmState();
        state.RequestOverwrite("a.sav");
        Assert.That(state.HoldsDialogOpen, Is.True);
        Assert.That(state.PendingOverwriteName, Is.EqualTo("a.sav"));
        Assert.That(state.TakeOpenOverwrite(), Is.True);
        Assert.That(state.TakeOpenOverwrite(), Is.False, "OpenPopup is requested only once");

        state.RequestDelete("b.sav");
        Assert.That(state.PendingDeleteName, Is.EqualTo("b.sav"));
        Assert.That(state.TakeOpenDelete(), Is.True);

        state.Reset();
        Assert.That(state.PendingOverwriteName, Is.Null);
        Assert.That(state.PendingDeleteName, Is.Null);
        Assert.That(state.HoldsDialogOpen, Is.False);
        Assert.That(state.OpenOverwriteRequested, Is.False);
        Assert.That(state.OpenDeleteRequested, Is.False);
        Assert.That(state.EnterLatched, Is.False);
        Assert.That(state.TakeOpenOverwrite(), Is.False);
        Assert.That(state.TakeOpenDelete(), Is.False);
    }

    [Test]
    public void ConfirmState_AllowDestructive_IgnoresEnterUntilItHasBeenReleased()
    {
        var state = new FileDialogConfirmState();
        state.RequestOverwrite("a.sav");
        Assert.That(state.AllowDestructive(openedThisFrame: true, enterHeld: true), Is.False);
        Assert.That(state.AllowDestructive(openedThisFrame: false, enterHeld: true), Is.False,
            "a held Enter from the opening press must not confirm");
        Assert.That(state.AllowDestructive(openedThisFrame: false, enterHeld: false), Is.True,
            "once Enter is released the button may be used");
        Assert.That(state.AllowDestructive(openedThisFrame: false, enterHeld: true), Is.True,
            "a later Enter press is allowed");
    }

    static FileDialogLogic.Entry FileRow(string name, DateTime? modified = null, long size = 1)
        => new(name, IsDirectory: false, modified ?? default, size);

    static FileDialogLogic.Entry DirRow(string name)
        => new(name, IsDirectory: true, default, null);

    [Test]
    public void Selection_PlainClick_SelectsOnlyThatFile_AndSetsTheFilename()
    {
        var rows = new[] { DirRow("alpha"), FileRow("a.sav"), FileRow("b.sav") };
        var sel = new FileDialogSelection();
        sel.Click("a.sav", isDirectory: false, rows, FileDialogClickKind.Plain);
        Assert.That(sel.SelectedNames, Is.EqualTo(new[] { "a.sav" }));
        Assert.That(sel.SingleFileName, Is.EqualTo("a.sav"));
        Assert.That(sel.CanDelete, Is.True);

        sel.Click("b.sav", isDirectory: false, rows, FileDialogClickKind.Plain);
        Assert.That(sel.SelectedNames, Is.EqualTo(new[] { "b.sav" }), "a plain click replaces the selection");
        Assert.That(sel.SingleFileName, Is.EqualTo("b.sav"));
    }

    [Test]
    public void Selection_CtrlClick_TogglesAFileWithoutClearingTheOthers()
    {
        var rows = new[] { FileRow("a.sav"), FileRow("b.sav"), FileRow("c.sav") };
        var sel = new FileDialogSelection();
        sel.Click("a.sav", false, rows, FileDialogClickKind.Plain);
        sel.Click("c.sav", false, rows, FileDialogClickKind.Toggle);
        Assert.That(sel.SelectedNames, Is.EqualTo(new[] { "a.sav", "c.sav" }));
        Assert.That(sel.SingleFileName, Is.Null, "more than one file: the box is not driven by the selection");

        sel.Click("a.sav", false, rows, FileDialogClickKind.Toggle);
        Assert.That(sel.SelectedNames, Is.EqualTo(new[] { "c.sav" }));
        Assert.That(sel.SingleFileName, Is.EqualTo("c.sav"));
    }

    [Test]
    public void Selection_ShiftClick_SelectsTheRangeInBothDirections_SkippingFolders()
    {
        var rows = new[] { DirRow("alpha"), FileRow("a.sav"), DirRow("mid"), FileRow("b.sav"), FileRow("c.sav") };
        var sel = new FileDialogSelection();
        sel.Click("a.sav", false, rows, FileDialogClickKind.Plain);
        sel.Click("c.sav", false, rows, FileDialogClickKind.Range);
        Assert.That(sel.SelectedNames, Is.EqualTo(new[] { "a.sav", "b.sav", "c.sav" }),
            "folders in the range are not selected");

        sel.Clear();
        sel.Click("c.sav", false, rows, FileDialogClickKind.Plain);
        sel.Click("a.sav", false, rows, FileDialogClickKind.Range);
        Assert.That(sel.SelectedNames, Is.EqualTo(new[] { "a.sav", "b.sav", "c.sav" }),
            "a range from c back to a is the same set");
    }

    [Test]
    public void Selection_ExcludesFoldersAndDotDot()
    {
        var rows = new[] { DirRow("alpha"), FileRow(".."), FileRow("a.sav") };
        var sel = new FileDialogSelection();
        sel.Click("alpha", true, rows, FileDialogClickKind.Plain);
        Assert.That(sel.SelectedNames, Is.Empty);
        Assert.That(sel.SingleFileName, Is.Null);
        Assert.That(sel.LastClickedIsDirectory, Is.True);
        Assert.That(sel.CanDelete, Is.False);

        sel.Click("..", false, rows, FileDialogClickKind.Plain);
        Assert.That(sel.SelectedNames, Is.Empty);
        Assert.That(FileDialogSelection.CanSelectForDelete("..", isDirectory: false), Is.False);

        sel.Click("a.sav", false, rows, FileDialogClickKind.Plain);
        sel.Click("alpha", true, rows, FileDialogClickKind.Toggle);
        Assert.That(sel.SelectedNames, Is.EqualTo(new[] { "a.sav" }), "Ctrl+click on a folder does not change the file set");
    }

    [Test]
    public void Selection_Clear_DropsTheSelectionOnRefresh()
    {
        var rows = new[] { FileRow("a.sav"), FileRow("b.sav") };
        var sel = new FileDialogSelection();
        sel.Click("a.sav", false, rows, FileDialogClickKind.Plain);
        sel.Click("b.sav", false, rows, FileDialogClickKind.Toggle);
        sel.Clear();
        Assert.That(sel.SelectedNames, Is.Empty);
        Assert.That(sel.SingleFileName, Is.Null);
        Assert.That(sel.CanDelete, Is.False);
        Assert.That(sel.AnchorName, Is.Null);
        Assert.That(sel.LastClickedName, Is.Null);
    }

    [Test]
    public void DeleteFiles_AndFormatDeleteSummary_ReportMixedSuccessAndFailure()
    {
        File.WriteAllText(Path.Combine(_dir, "ok.sav"), "1");
        File.WriteAllText(Path.Combine(_dir, "also.sav"), "2");
        Directory.CreateDirectory(Path.Combine(_dir, "folder"));
        var listing = new[] { "ok.sav", "also.sav", "folder", "ghost.sav" };
        var results = FileDialogLogic.DeleteFiles(_dir, new[] { "ok.sav", "folder", "ghost.sav" }, listing);

        Assert.That(results[0].Ok, Is.True);
        Assert.That(results[1].Ok, Is.False);
        Assert.That(results[2].Ok, Is.False);
        Assert.That(File.Exists(Path.Combine(_dir, "ok.sav")), Is.False);
        Assert.That(File.Exists(Path.Combine(_dir, "also.sav")), Is.True);

        var allOk = FileDialogLogic.FormatDeleteSummary(new[] { new FileDialogLogic.DeleteItemResult("a.sav", true, null) });
        Assert.That(allOk.Message, Is.EqualTo("1 deleted"));
        Assert.That(allOk.Kind, Is.EqualTo(FileDialogStatusKind.Success));

        var twoOk = FileDialogLogic.FormatDeleteSummary(new[]
        {
            new FileDialogLogic.DeleteItemResult("a.sav", true, null),
            new FileDialogLogic.DeleteItemResult("b.sav", true, null),
        });
        Assert.That(twoOk.Message, Is.EqualTo("2 deleted"));
        Assert.That(twoOk.Kind, Is.EqualTo(FileDialogStatusKind.Success),
            "an all-success summary is not an error");

        var mixed = FileDialogLogic.FormatDeleteSummary(results);
        Assert.That(mixed.Message, Is.EqualTo("1 deleted, 2 failed: folder (Folders cannot be deleted from this dialog.); ghost.sav (That file is no longer in this folder.)"));
        Assert.That(mixed.Kind, Is.EqualTo(FileDialogStatusKind.Error),
            "a mixed result with failures stays an error");
        Assert.That(FileDialogLogic.DeleteConfirmHeader(new[] { "a.sav" }),
            Is.EqualTo("Delete 'a.sav'? This cannot be undone."));
        Assert.That(FileDialogLogic.DeleteConfirmHeader(new[] { "a.sav", "b.sav" }),
            Is.EqualTo("Delete 2 files? This cannot be undone."));
    }

    [Test]
    public void NormalizeSaveName_UsesTheCallerExtension_AndLeavesNameWhenFilterIsNull()
    {
        Assert.That(FileDialogLogic.NormalizeSaveName("foo", ".json"), Is.EqualTo("foo.json"));
        Assert.That(FileDialogLogic.NormalizeSaveName("foo.json", ".json"), Is.EqualTo("foo.json"));
        Assert.That(FileDialogLogic.NormalizeSaveName("foo", "json"), Is.EqualTo("foo.json"));
        Assert.That(FileDialogLogic.NormalizeSaveName("foo", null), Is.EqualTo("foo"));
        Assert.That(FileDialogLogic.NormalizeSaveName("foo", ""), Is.EqualTo("foo"));
        Assert.That(FileDialogLogic.NormalizeSaveName("foo.txt", ".json"), Is.EqualTo("foo.txt"),
            "a name that already has another extension is kept as typed");
    }

    [Test]
    public void IsLocationAvailable_ReportsMissingAndEmptyPaths()
    {
        var ok = new FileDialogLocation("Temp", _dir, "A temp folder");
        Assert.That(FileDialogLogic.IsLocationAvailable(ok, out var reason), Is.True);
        Assert.That(reason, Is.Null);

        var missing = new FileDialogLocation("Missing", Path.Combine(_dir, "no-such-folder"), "The default saves folder");
        Assert.That(FileDialogLogic.IsLocationAvailable(missing, out reason), Is.False);
        Assert.That(reason, Is.EqualTo("The default saves folder is not available."));

        var empty = new FileDialogLocation("Empty", null);
        Assert.That(FileDialogLogic.IsLocationAvailable(empty, out reason), Is.False);
        Assert.That(reason, Is.EqualTo("That folder is not available."));
    }

    [Test]
    public void TryListFolder_WithNullFilter_IncludesEveryFile()
    {
        File.WriteAllText(Path.Combine(_dir, "readme.txt"), "no");
        File.WriteAllText(Path.Combine(_dir, "a.sav"), "a");
        Assert.That(FileDialogLogic.TryListFolder(_dir, showAllFiles: false, out var entries, out var error, null), Is.True);
        Assert.That(error, Is.Null);
        Assert.That(entries, Has.Some.Matches<FileDialogLogic.Entry>(e => e.Name == "readme.txt"));
        Assert.That(entries, Has.Some.Matches<FileDialogLogic.Entry>(e => e.Name == "a.sav"));
    }
}
