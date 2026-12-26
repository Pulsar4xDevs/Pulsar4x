using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client;

/// <summary>The post a chooser fills: it says which of a person's skills count for it, and how to rank the candidates.</summary>
public enum PersonJob { Any, Captain, FlagOfficer, Administrator, IndustryHead, MarketHead, Scientist, Sensors, Weapons, Engineering }

/// <summary>
/// Shared person-assignment chooser (docs/design/ui-person-chooser.md). The post and who holds it now; the candidates on
/// the left, the person seated now first and then the rest best fit for the post first, each row showing the skills the post
/// uses; the chosen person's card on the right
/// with those skills first and what they do; Seat, Empty the seat and Cancel along the bottom. Double-click seats at once.
/// </summary>
public sealed class PersonAssignmentWindow : UniquePulsarGuiWindow<PersonAssignmentWindow>
{
    public const string ChildId = "##person-assignment-list";

    string _title = "Assign";
    string _post = "";
    PersonJob _job = PersonJob.Any;
    Func<IReadOnlyList<CommanderSnapshot>> _candidates = () => Array.Empty<CommanderSnapshot>();
    Func<CommanderSnapshot, string>? _rowLabel;
    int _currentId = -1;
    int _selectedId = -1;
    bool _byName;
    string _filter = "";
    Action<int>? _onAssign;
    Action? _onUnseat;
    Action? _onClose;
    Action? _footer;
    bool _sessionOpen;

    PersonAssignmentWindow()
    {
    }

    internal static PersonAssignmentWindow GetInstance()
    {
        if (_uiState.WindowManager.TryGetUniqueWindow<PersonAssignmentWindow>(out var window))
            return window;
        return _uiState.WindowManager.AddUniqueWindow(new PersonAssignmentWindow());
    }

    /// <summary>Open or refresh the chooser. Call each frame while the post should stay open, or once when opening.</summary>
    public void Present(
        string title,
        string post,
        Func<IReadOnlyList<CommanderSnapshot>> candidates,
        int currentId,
        Action<int> onAssign,
        Action? onUnseat,
        Action? onClose,
        Func<CommanderSnapshot, string>? rowLabel = null,
        Action? footer = null,
        PersonJob job = PersonJob.Any)
    {
        bool newly = !_sessionOpen;
        _title = title;
        _post = post ?? "";
        _job = job != PersonJob.Any ? job : JobFromTitle(title);
        _candidates = candidates ?? (() => Array.Empty<CommanderSnapshot>());
        _currentId = currentId;
        _onAssign = onAssign;
        _onUnseat = onUnseat;
        _onClose = onClose;
        _rowLabel = rowLabel;
        _footer = footer;
        if (newly)
        {
            _filter = "";
            // Open on the person seated now, so clicking a seated officer shows that officer.
            _selectedId = currentId >= 0 ? currentId : -1;
            _byName = false;
            _sessionOpen = true;
            IsActive = true;
        }
    }

    /// <summary>The job from the chooser's title, for callers that do not name it.</summary>
    static PersonJob JobFromTitle(string title)
    {
        string t = title.ToLowerInvariant();
        return t.Contains("captain") ? PersonJob.Captain
            : t.Contains("flag") ? PersonJob.FlagOfficer
            : t.Contains("administrator") ? PersonJob.Administrator
            : t.Contains("industry") ? PersonJob.IndustryHead
            : t.Contains("market") ? PersonJob.MarketHead
            : t.Contains("scientist") ? PersonJob.Scientist
            : PersonJob.Any;
    }

    /// <summary>The skill domains the post uses, most important first, and a line on why they count.</summary>
    internal static (string[] Domains, bool Bonuses, string Why) Needs(PersonJob job) => job switch
    {
        PersonJob.Captain => (new[] { "Nav", "Survey", "Command" }, false,
            "Nav leads warp drops onto the target, Survey finishes surveys faster, Command passes fleet orders down faster."),
        PersonJob.FlagOfficer => (new[] { "Command", "Nav" }, false,
            "Command passes fleet orders down faster. Rank sets the reach: a well from rank 6, the system from rank 8."),
        PersonJob.Administrator => (new[] { "Industry", "Trade" }, true,
            "An administrator's bonuses apply to the whole colony."),
        PersonJob.IndustryHead => (new[] { "Industry" }, false,
            "Industry splits large factory jobs across lines once Factory split is known. Points grow with each job run."),
        PersonJob.MarketHead => (new[] { "Trade" }, false,
            "Trade compares partners' prices once Price intel is known. Points grow with each sale."),
        PersonJob.Scientist => (Array.Empty<string>(), true,
            "A scientist's bonuses speed research in their field."),
        PersonJob.Sensors => (new[] { "Sensors" }, false, "Sensors points grow with each new contact this ship finds."),
        PersonJob.Weapons => (new[] { "Weapons" }, false, "Weapons points grow as this ship's weapons fire."),
        PersonJob.Engineering => (new[] { "Engineering" }, false, "Engineering points grow with each hit the ship survives."),
        _ => (new[] { "Command", "Nav", "Survey", "Industry", "Trade", "Sensors", "Weapons", "Engineering" }, true, ""),
    };

    /// <summary>How well the person fits the post: the post's domain points, its bonuses, rank for a flag officer, then experience.</summary>
    internal static double Fit(CommanderSnapshot person, PersonJob job)
    {
        var (domains, bonuses, _) = Needs(job);
        double score = 0;
        for (int i = 0; i < domains.Length; i++)
            if (Domain(person, domains[i]) is { } d)
                score += d.Points * (domains.Length - i);
        if (bonuses)
            score += person.Bonuses.Sum(b => Math.Abs(b.Value) * (b.IsPercentage ? 100 : 1)) * 2;
        if (job == PersonJob.FlagOfficer)
            score += person.Rank * 25;
        return score + person.Experience * 0.01;
    }

    static CommanderDomainSnapshot? Domain(CommanderSnapshot person, string name)
        => person.Domains.FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase));

    internal override void Display()
    {
        if (!IsActive)
        {
            CloseSession();
            return;
        }

        var viewport = ImGui.GetMainViewport().WorkSize;
        ImGui.SetNextWindowSize(PersonAssignmentUi.DefaultSize, ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSizeConstraints(PersonAssignmentUi.MinSize, PersonAssignmentUi.MaxSize(viewport));

        ImGui.PushStyleColor(ImGuiCol.WindowBg, Kit.Canvas);
        using (var w = Window.Scope(_title + "###person-assignment", ref IsActive, _flags))
        {
            ImGui.PopStyleColor();
            if (!w.Visible)
                return;
            Kit.PushBody();
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(10, 10));
            ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, 10f);
            Contents();
            ImGui.PopStyleVar(2);
            Kit.PopFont();
        }

        if (!IsActive)
            CloseSession();
    }

    void Contents()
    {
        var all = _candidates();
        var current = all.FirstOrDefault(p => p.Id == _currentId);
        var (_, _, why) = Needs(_job);

        // Header: the post, and who holds it now.
        Kit.Title(string.IsNullOrEmpty(_post) ? _title : _post, Kit.TitlePx + 3);
        ImGui.SameLine();
        string now = current != null ? "Now: " + current.Name : _currentId >= 0 ? "Now: someone" : "Empty seat";
        Kit.RightAlign(Kit.Measure(now, Kit.SmallPx).X + 34);
        Kit.Pill(now, current != null || _currentId >= 0 ? Kit.Muted : Kit.Warning, glyph: Kit.Glyph.Person);
        if (why.Length > 0)
        {
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 8);
            Kit.Small(why, Kit.Muted);
        }

        // The person seated now stays in the list (marked as seated here), so their card can be read and they can be replaced.
        var people = PersonAssignmentUi.FilterByName(all, FilterText()).ToList();
        people = _byName
            ? people.OrderByDescending(p => p.Id == _currentId).ThenBy(p => p.Name, StringComparer.CurrentCulture).ToList()
            : people.OrderByDescending(p => p.Id == _currentId).ThenByDescending(p => Fit(p, _job)).ThenBy(p => p.IsAssigned).ThenBy(p => p.Name, StringComparer.CurrentCulture).ToList();
        // An empty seat opens on the best fit, so Seat is one click. A seated person who is not among the candidates falls back too.
        if ((_selectedId < 0 || all.All(p => p.Id != _selectedId)) && people.Count > 0 && FilterText().Length == 0)
            _selectedId = people[0].Id;
        // "Best fit" only when someone actually stands out: a tie (a new game's all-zero skills) names nobody.
        var ranked = people.Where(p => p.Id != _currentId).OrderByDescending(p => Fit(p, _job)).ToList();
        int bestId = ranked.Count > 0 && !_byName && (ranked.Count == 1 ? Fit(ranked[0], _job) >= 1
            : Fit(ranked[0], _job) >= Fit(ranked[1], _job) + 1) ? ranked[0].Id : -1;
        var picked = people.FirstOrDefault(p => p.Id == _selectedId);

        var avail = ImGui.GetContentRegionAvail();
        const float footerH = 44f;
        float bodyH = MathF.Max(160, avail.Y - footerH - 10);
        float listW = Math.Clamp(avail.X * 0.5f, 300f, 480f);

        ImGui.PushStyleColor(ImGuiCol.ChildBg, Kit.Surface);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 10f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(8, 8));
        if (ImGui.BeginChild("##pa-left", new Vector2(listW, bodyH), ImGuiChildFlags.AlwaysUseWindowPadding))
            List(people, picked, bestId);
        ImGui.EndChild();
        ImGui.SameLine(0, 10);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(16, 14));
        if (ImGui.BeginChild("##pa-card", new Vector2(0, bodyH), ImGuiChildFlags.AlwaysUseWindowPadding))
        {
            if (picked != null)
                Card(picked, picked.Id == bestId);
            else
                Kit.Empty("pa-none", Kit.Glyph.Person, people.Count == 0 ? "Nobody can take this post" : "Pick someone",
                    people.Count == 0 ? "Hire a candidate at a colony (People › Crew & training), then come back." : "Their skills for this post show here.");
        }
        ImGui.EndChild();
        ImGui.PopStyleVar(3);
        ImGui.PopStyleColor();

        Footer(picked);
    }

    /// <summary>Search, sort, then a row per person: portrait, name, rank and post, and the post's skills as small bars.</summary>
    void List(List<CommanderSnapshot> people, CommanderSnapshot? picked, int bestId)
    {
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X - 150);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, Kit.Sunken);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(8, 5));
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 6f);
        ImGui.InputTextWithHint("##person-assignment-filter", "Search by name", ref _filter, 64);
        ImGui.PopStyleVar(2);
        ImGui.PopStyleColor();
        ImGui.SameLine(0, 6);
        if (Kit.Chip("Best fit##pa-fit", !_byName)) _byName = false;
        ImGui.SameLine(0, 4);
        if (Kit.Chip("Name##pa-name", _byName)) _byName = true;

        float footerH = _footer == null ? 0 : MathF.Min(200, ImGui.GetContentRegionAvail().Y * 0.4f);
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(0, 4));
        if (ImGui.BeginChild(ChildId, new Vector2(0, ImGui.GetContentRegionAvail().Y - footerH)))
        {
            if (people.Count == 0)
                Kit.Small(FilterText().Length > 0 ? "Nobody matches." : "Nobody free can take this post.", Kit.Faint);
            var (domains, bonuses, _) = Needs(_job);
            foreach (var person in people)
            {
                ImGui.PushID(person.Id);
                var size = new Vector2(ImGui.GetContentRegionAvail().X, 58);
                bool on = person.Id == _selectedId;
                bool clicked = Kit.BeginTile("row", size, out var min, out bool hovered, on, on ? Kit.Accent : null, on ? Kit.SurfaceHover : Kit.Surface);
                TutorialHighlight.Item("assign-person");
                bool twice = hovered && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left);
                if (clicked)
                    _selectedId = person.Id;
                var dl = ImGui.GetWindowDrawList();

                // Skills for the post, right: a small bar each (or the first bonus).
                float right = size.X - 10;
                float statsW = 0;
                if (domains.Length > 0 && _job != PersonJob.Any)
                {
                    foreach (var name in domains.Take(3).Reverse())
                    {
                        var d = Domain(person, name);
                        int pts = d?.Points ?? 0, cap = d?.Cap > 0 ? d.Cap : 100;
                        const float bw = 52;
                        float x = right - bw;
                        Kit.TextAt(min + new Vector2(x, 9), name, Kit.Faint, Kit.SmallPx - 1);
                        string v = pts.ToString();
                        Kit.TextAt(min + new Vector2(right - Kit.Measure(v, Kit.SmallPx).X, 8), v, pts > 0 ? Kit.Text : Kit.Faint, Kit.SmallPx);
                        dl.AddRectFilled(min + new Vector2(x, 30), min + new Vector2(right, 34), Kit.U32(Kit.Line), 2f);
                        dl.AddRectFilled(min + new Vector2(x, 30), min + new Vector2(x + bw * Math.Clamp(pts / (float)cap, 0, 1), 34),
                            Kit.U32(pts > 0 ? Kit.Accent : Kit.Faint), 2f);
                        right = x - 12;
                        statsW += bw + 12;
                    }
                }
                if (_job == PersonJob.FlagOfficer)
                {
                    string rank = $"rank {person.Rank}";
                    float rw = Kit.Measure(rank, Kit.SmallPx).X;
                    Kit.TextAt(min + new Vector2(right - rw, 20), rank, person.Rank >= 6 ? Kit.Text : Kit.Muted, Kit.SmallPx);
                    statsW += rw + 12;
                }
                else if (bonuses && person.Bonuses.Count > 0 && domains.Length == 0)
                {
                    var b = person.Bonuses[0];
                    string text = BonusText(b) + (person.Bonuses.Count > 1 ? $" +{person.Bonuses.Count - 1}" : "");
                    float tw = MathF.Min(Kit.Measure(text, Kit.SmallPx).X, size.X * 0.4f);
                    Kit.TextFit(min + new Vector2(right - tw, 20), text, tw, Kit.Success, Kit.SmallPx);
                    statsW += tw + 12;
                }

                ImGui.SetCursorScreenPos(min + new Vector2(8, 7));
                PortraitRenderer.For(_uiState).DrawPerson(person, 44);
                float textW = size.X - 64 - statsW;
                string name0 = _rowLabel != null ? person.Name : person.Name;
                Kit.TextFit(min + new Vector2(62, 8), name0, textW, Kit.Text, Kit.BodyPx);
                bool seatedHere = person.Id == _currentId;
                string sub = (person.RankName ?? $"Rank {person.Rank}") + " · "
                    + (seatedHere ? "seated here now"
                    : person.IsAssigned && !string.IsNullOrEmpty(person.AssignmentName) ? "now " + person.AssignmentName : "free");
                if (seatedHere)
                    Kit.Tip("Seated here now. Pick someone else to replace them, or use Empty the seat.");
                Kit.TextFit(min + new Vector2(62, 30), sub, textW, seatedHere ? Kit.Success : person.IsAssigned ? Kit.Muted : Kit.Accent, Kit.SmallPx);
                if (person.Id == bestId)
                    Kit.TextAt(min + new Vector2(62 + MathF.Min(Kit.Measure(name0, Kit.BodyPx).X, textW) + 8, 10), "best fit", Kit.Success, Kit.SmallPx - 1);
                Kit.EndTile(min, size);
                if (person.IsAssigned && !string.IsNullOrEmpty(person.AssignmentName))
                    Kit.Tip($"Now {person.AssignmentName}. Choosing them moves them here.");
                ImGui.PopID();
                if (twice && person.Id != _currentId)
                {
                    _selectedId = person.Id;
                    ConfirmAssign();
                    break;
                }
            }
        }
        ImGui.EndChild();
        ImGui.PopStyleVar();
        ImGui.PopStyleColor();

        if (_footer != null)
        {
            Kit.PushInherited();
            if (ImGui.BeginChild("##person-assignment-hire", new Vector2(0, 0)))
                _footer.Invoke();
            ImGui.EndChild();
            Kit.PopInherited();
        }
    }

    /// <summary>The chosen person: who they are, then the post's skills first with what each does, then the rest.</summary>
    void Card(CommanderSnapshot person, bool best)
    {
        var (domains, bonuses, _) = Needs(_job);
        PortraitRenderer.For(_uiState).DrawPerson(person, 80);
        ImGui.SameLine(0, 14);
        ImGui.BeginGroup();
        Kit.Title(person.Name, Kit.TitlePx + 4);
        ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 6);
        Kit.Small((person.RankName ?? $"Rank {person.Rank}") + " · " + KindWord(person.Kind), Kit.Muted);
        if (person.Id == _currentId)
            Kit.Pill("Seated here now", Kit.Success, glyph: Kit.Glyph.Flag);
        else if (person.IsAssigned && !string.IsNullOrEmpty(person.AssignmentName))
            Kit.Pill("Now " + person.AssignmentName, Kit.Muted, glyph: Kit.Glyph.Flag);
        else
            Kit.Pill("Free", Kit.Accent, glyph: Kit.Glyph.Check);
        if (best)
        {
            ImGui.SameLine(0, 6);
            Kit.Pill("Best fit", Kit.Success, glyph: Kit.Glyph.Up);
        }
        ImGui.EndGroup();

        if (person.Id != _currentId && person.IsAssigned && !string.IsNullOrEmpty(person.AssignmentName))
            Kit.Small($"Seating them here leaves {person.AssignmentName} empty.", Kit.Warning);
        if (person.Id == _currentId)
            Kit.Small("Holds this post now. Pick someone else on the left to replace them, or empty the seat.", Kit.Muted);

        if (domains.Length > 0)
        {
            Kit.Small("FOR THIS POST", Kit.Faint);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 4);
            foreach (var name in domains)
                DomainRow(person, name, true);
        }
        if (_job == PersonJob.FlagOfficer)
        {
            string reach = person.Rank >= 8 ? "the whole system" : person.Rank >= 6 ? "a gravity well" : "their own ship only";
            Kit.Label($"Rank {person.Rank}: fleet orders reach {reach}", person.Rank >= 6 ? Kit.Text : Kit.Warning, Kit.SmallPx + 1);
        }
        if (bonuses || person.Bonuses.Count > 0)
        {
            Kit.Small("BONUSES", Kit.Faint);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 4);
            if (person.Bonuses.Count == 0)
                Kit.Small("None yet.", Kit.Faint);
            foreach (var bonus in person.Bonuses)
            {
                Kit.Label(BonusText(bonus), bonus.Value >= 0 ? Kit.Success : Kit.Danger, Kit.SmallPx + 1);
            }
        }

        var others = person.Domains.Where(d => !domains.Contains(d.Name, StringComparer.OrdinalIgnoreCase)).ToList();
        if (others.Count > 0)
        {
            Kit.Small("OTHER SKILLS", Kit.Faint);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 4);
            foreach (var d in others)
                DomainRow(person, d.Name, false);
        }
        if (person.Doctrine.Count > 0)
        {
            Kit.Small("DOCTRINE", Kit.Faint);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 4);
            foreach (var axis in person.Doctrine)
            {
                Kit.Label(axis.Axis, Kit.Text, Kit.SmallPx + 1);
                ImGui.SameLine(0, 8);
                Kit.Small(axis.Label, Kit.Accent);
                if (!string.IsNullOrEmpty(axis.Line))
                    Kit.Tip(axis.Line);
            }
        }
        if (person.Skills.Count > 0)
        {
            Kit.Small("KNOWS", Kit.Faint);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 4);
            foreach (var skill in person.Skills)
            {
                Kit.Label(skill.Name, Kit.Text, Kit.SmallPx + 1);
                if (!string.IsNullOrEmpty(skill.Line))
                    Kit.Tip(skill.Line);
            }
        }
        Kit.Small($"Experience {person.Experience}" + (person.ExperienceCap > 0 ? $" of {person.ExperienceCap}" : "")
            + ". Points grow with the work of a post.", Kit.Faint);
    }

    static void DomainRow(CommanderSnapshot person, string name, bool forPost)
    {
        var d = Domain(person, name);
        int pts = d?.Points ?? 0, cap = d?.Cap > 0 ? d.Cap : 100;
        float w = ImGui.GetContentRegionAvail().X;
        var p = ImGui.GetCursorScreenPos();
        Kit.TextAt(p, name, forPost ? Kit.Text : Kit.Muted, Kit.SmallPx + 1);
        string value = $"{pts} of {cap}" + (d != null ? $" · ×{d.Quality:0.00}" : "");
        Kit.TextAt(p + new Vector2(w - Kit.Measure(value, Kit.SmallPx).X, 1), value, Kit.Faint, Kit.SmallPx);
        var dl = ImGui.GetWindowDrawList();
        var bar = p + new Vector2(0, Kit.SmallPx + 6);
        dl.AddRectFilled(bar, bar + new Vector2(w, 4), Kit.U32(Kit.Line), 2f);
        dl.AddRectFilled(bar, bar + new Vector2(w * Math.Clamp(pts / (float)cap, 0, 1), 4), Kit.U32(pts > 0 ? (forPost ? Kit.Accent : Kit.Muted) : Kit.Faint), 2f);
        float h = Kit.SmallPx + 12;
        string effect = d?.Line is { Length: > 0 } line ? line : "";
        if (forPost && effect.Length > 0)
        {
            Kit.TextAt(p + new Vector2(0, h), effect, Kit.Faint, Kit.SmallPx);
            h += Kit.SmallPx + 4;
        }
        ImGui.Dummy(new Vector2(w, h));
        if (!forPost && effect.Length > 0)
            Kit.Tip(effect);
    }

    static string BonusText(CommanderBonusSnapshot bonus)
        => (bonus.IsPercentage ? $"{bonus.Value * 100:+0.#;-0.#}%" : $"{bonus.Value:+0.#;-0.#}") + " " + bonus.Name
            + (string.IsNullOrEmpty(bonus.FilterName) ? "" : $" ({bonus.FilterName})");

    static string KindWord(CommanderKind kind) => kind switch
    {
        CommanderKind.Navy => "Officer",
        CommanderKind.Ground => "Ground officer",
        CommanderKind.Scientist => "Scientist",
        _ => "Civilian",
    };

    /// <summary>Seat the chosen person, empty the seat, or close.</summary>
    void Footer(CommanderSnapshot? picked)
    {
        bool pickedCurrent = picked != null && picked.Id == _currentId;
        bool canAssign = picked != null && !pickedCurrent;
        string seatLabel = picked == null ? "Seat"
            : pickedCurrent ? $"{picked.Name} is seated"
            : _currentId >= 0 ? $"Replace with {picked.Name}"
            : $"Seat {picked.Name}";
        if (Kit.Button(seatLabel + "##pa-seat", Kit.Tone.Primary, Kit.Glyph.Check, enabled: canAssign))
            ConfirmAssign();
        if (pickedCurrent)
            Kit.Tip("Already seated here. Pick someone else on the left to replace them.");
        TutorialHighlight.Item("assign-confirm");
        bool canUnseat = _currentId >= 0 && _onUnseat != null;
        if (canUnseat)
        {
            ImGui.SameLine(0, 8);
            if (Kit.Button("Empty the seat##pa-unseat", Kit.Tone.Ghost, Kit.Glyph.Cross))
            {
                _onUnseat?.Invoke();
                CloseAndDeactivate();
            }
            Kit.Tip("Unseat whoever holds the post now. They become free.");
        }
        ImGui.SameLine();
        Kit.RightAlign(Kit.Measure("Cancel", Kit.BodyPx).X + 32);
        if (Kit.Button("Cancel##pa-cancel", Kit.Tone.Ghost))
            CloseAndDeactivate();
    }

    string FilterText() => _filter;

    void ConfirmAssign()
    {
        if (_selectedId < 0)
            return;
        int assigned = _selectedId;
        _onAssign?.Invoke(assigned);
        CloseAndDeactivate();
    }

    public void Dismiss() => CloseAndDeactivate();

    void CloseAndDeactivate()
    {
        IsActive = false;
        CloseSession();
    }

    void CloseSession()
    {
        if (!_sessionOpen)
            return;
        _sessionOpen = false;
        var close = _onClose;
        _onAssign = null;
        _onUnseat = null;
        _onClose = null;
        _footer = null;
        close?.Invoke();
    }
}
