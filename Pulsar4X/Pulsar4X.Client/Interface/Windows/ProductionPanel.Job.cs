using System;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client
{
    /// <summary>One job: how far along, when it is done, what it is still short of and how to fix it, and its place in the queue.</summary>
    public partial class ProductionPanel
    {
        private void JobPage(Place place)
        {
            int entityId = place.Entity.Id;
            var line = place.Lines.First(l => l.Id == _lineId);
            var job = line.Jobs.First(j => j.JobId == _jobId);
            int index = line.Jobs.ToList().FindIndex(j => j.JobId == job.JobId);
            var slot = Schedule(line)[index];
            var (word, stateColour) = JobState(job);
            var (colour, _) = LineLook(line);

            // Hero: the ring, the name, the state.
            if (Kit.BeginCard("job-hero", stateColour, padding: 20))
            {
                float fraction = (float)Math.Clamp(job.PercentComplete / 100.0, 0, 1);
                Kit.Ring(fraction, 46, 8, word == "Working" ? Kit.Success : word == "In line" ? Kit.Faint : Kit.Danger, $"{job.PercentComplete:0}%", Kit.TitlePx);
                ImGui.SameLine(0, 20);
                ImGui.BeginGroup();
                Kit.Pill(word, stateColour);
                Kit.Title(JobName(job), Kit.HeroPx);
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 6);
                Kit.Small($"Job {index + 1} of {line.Jobs.Count} on {line.Name} at {place.Name}");
                ImGui.EndGroup();

                ImGui.Dummy(new Vector2(0, 2));
                float w = (ImGui.GetContentRegionAvail().X - 20) / 3;
                string made = job.IsRefit || job.IsRecycle ? "1 item" : job.Repeat ? "repeating" : $"{job.NumberCompleted} of {job.NumberOrdered}";
                Fact("Made", made, w, Kit.Glyph.Box);
                ImGui.SameLine(0, 10);
                Fact("Done", Eta(slot), w, Kit.Glyph.Clock);
                ImGui.SameLine(0, 10);
                Fact("Work left on this item", $"{job.ProductionPointsLeft:N0} pts", w, Kit.Glyph.Bolt);
                if (job.CrewWarning.Length > 0)
                    Kit.Label(job.CrewWarning, Kit.Warning, Kit.SmallPx);
            }
            Kit.EndCard();

            if (job.FundsReason.Length > 0)
                Kit.Callout("job-funds", Kit.Glyph.Pause, Kit.Danger, "Paused: funds are negative", job.FundsReason, null);
            else if (Waiting(job))
                Kit.Callout("job-wait", Kit.Glyph.Warning, Kit.Danger, "Waiting", WaitText(job) + ". The line's points go on to the jobs after this one meanwhile.", null);
            else if (word == "In line")
                Kit.Callout("job-line", Kit.Glyph.Clock, Kit.Accent, "In line",
                    "The line puts its points into the jobs ahead of this one first; this one starts when they leave some over.", null);

            // What it still needs.
            if (job.Refit is { } refit)
            {
                if (Kit.BeginCard("job-refit"))
                {
                    Kit.Eyebrow("Parts");
                    foreach (var part in refit.Removing)
                        PartLine(part, Kit.Glyph.Minus, Kit.Danger, "comes off");
                    foreach (var part in refit.Mounting)
                    {
                        bool awaited = refit.WaitingFor.Contains(part);
                        PartLine(part, Kit.Glyph.Plus, awaited ? Kit.Warning : Kit.Success, awaited ? "goes on, not here yet" : "goes on");
                    }
                    if (refit.Removing.Count + refit.Mounting.Count == 0)
                        Kit.Small("No parts change.");
                    Kit.Small($"Refits run at {refit.PointsPerDay:N0} refit pts/day, beside the yard's other jobs.", Kit.Faint);
                }
                Kit.EndCard();
            }
            else if (job.Recycle is { } recycle)
            {
                if (Kit.BeginCard("job-recycle"))
                {
                    Kit.Eyebrow("Each one returns");
                    foreach (var r in recycle.Returns)
                        PartLine(r.Name, Kit.Glyph.Plus, Kit.Success, r.Amount.ToString("N0"));
                    if (recycle.Returns.Count == 0)
                        Kit.Small("Nothing.");
                }
                Kit.EndCard();
            }
            else if (job.RemainingRequirements.Count > 0)
            {
                if (Kit.BeginCard("job-needs"))
                {
                    Kit.Eyebrow("Still needed for the current item");
                    float width = ImGui.GetContentRegionAvail().X;
                    foreach (var r in job.RemainingRequirements)
                    {
                        var missing = job.MissingInputs.FirstOrDefault(m => m.Name == r.Name);
                        long have = missing?.InStock ?? r.Amount;
                        NeedRow(r.Name, r.Amount, have, width * 0.6f, null,
                            missing == null ? "Enough is here." : $"{missing.InStock:N0} free here"
                                + (missing.Stored > missing.InStock ? $" ({missing.Stored:N0} stored, the rest kept for jobs ahead)." : "."), r.ItemId, entityId);
                        if (missing != null)
                        {
                            ImGui.SameLine(width * 0.64f);
                            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 6);
                            Fix(place, missing, "detail-" + missing.ItemId, 0, true);
                            // The shortage and every route to it: making it here, spare stock elsewhere, the best offer.
                            if (missing.Bottleneck.Length > 0)
                                Kit.Wrapped(missing.Bottleneck, Kit.Muted, Kit.SmallPx);
                        }
                    }
                }
                Kit.EndCard();
            }
            JobQueueRefusal.DrawRefusal(ref _fixRefusal);

            // Its place in the queue.
            if (Kit.BeginCard("job-actions"))
            {
                Kit.Eyebrow("Place in the queue");
                if (Kit.Button("To the top##top", Kit.Tone.Secondary, Kit.Glyph.Top, enabled: index > 0))
                    _uiState.GameClient?.SubmitCommandAsync(new ChangeIndustryJobPriorityCommand(entityId, line.Id, job.JobId, -index));
                ImGui.SameLine(0, 8);
                if (Kit.Button("Up##up", Kit.Tone.Secondary, Kit.Glyph.Up, enabled: index > 0))
                    _uiState.GameClient?.SubmitCommandAsync(new ChangeIndustryJobPriorityCommand(entityId, line.Id, job.JobId, -1));
                ImGui.SameLine(0, 8);
                if (Kit.Button("Down##down", Kit.Tone.Secondary, Kit.Glyph.Down, enabled: index < line.Jobs.Count - 1))
                    _uiState.GameClient?.SubmitCommandAsync(new ChangeIndustryJobPriorityCommand(entityId, line.Id, job.JobId, 1));
                float cancelW = Kit.Measure("Cancel job", Kit.BodyPx).X + Kit.BodyPx + 32;
                ImGui.SameLine(ImGui.GetWindowWidth() - cancelW - 16);
                if (Kit.Button("Cancel job##cancel", Kit.Tone.Danger, Kit.Glyph.Cross))
                    AskCancel(entityId, line, job);
                Kit.Small("The line works on the top job first; points a job can't use pass down the queue.", Kit.Faint);
            }
            Kit.EndCard();
        }

        /// <summary>A labelled fact on a sunken plate, in the job hero.</summary>
        static void Fact(string label, string value, float width, Kit.Glyph glyph)
        {
            var p = ImGui.GetCursorScreenPos();
            var size = new Vector2(width, 58);
            var dl = ImGui.GetWindowDrawList();
            dl.AddRectFilled(p, p + size, Kit.U32(Kit.Sunken), 10f);
            Kit.DrawGlyph(dl, glyph, p + new Vector2(18, 20), 13, Kit.U32(Kit.Faint));
            Kit.TextAt(p + new Vector2(32, 12), label.ToUpperInvariant(), Kit.Faint, Kit.SmallPx);
            Kit.TextFit(p + new Vector2(14, 31), value, width - 24, Kit.Text, Kit.BodyPx + 1);
            ImGui.Dummy(size);
        }

        /// <summary>A part or material as a line with a +/- mark and a note on the right.</summary>
        static void PartLine(string name, Kit.Glyph glyph, Vector4 colour, string note)
        {
            var p = ImGui.GetCursorScreenPos();
            float w = ImGui.GetContentRegionAvail().X;
            var dl = ImGui.GetWindowDrawList();
            dl.AddRectFilled(p, p + new Vector2(w, 26), Kit.U32(Kit.Alpha(colour, 0.07f)), 6f);
            Kit.DrawGlyph(dl, glyph, p + new Vector2(14, 13), 11, Kit.U32(colour));
            Kit.TextFit(p + new Vector2(30, 5), name, w * 0.6f, Kit.Text, Kit.SmallPx + 1);
            var ns = Kit.Measure(note, Kit.SmallPx);
            Kit.TextAt(p + new Vector2(w - ns.X - 12, 6), note, colour, Kit.SmallPx);
            ImGui.Dummy(new Vector2(w, 26));
        }
    }
}
