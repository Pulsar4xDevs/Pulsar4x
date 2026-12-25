using System;
using System.Linq;
using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client
{
    /// <summary>
    /// The officer seats of a ship, station or colony, room by room (docs/design/officer-seats.md): each seat's role, whether it is
    /// active or a backup, and a button for its officer that opens the chooser. Drawn by the fleet window and the entity card; the
    /// chooser draws once a frame whoever asks.
    /// </summary>
    public static class OfficerSeatsDisplay
    {
        private static int? _holderId;
        private static string? _systemId;
        private static int _seatId;
        private static int _drawnFrame = -1;

        public static void Rooms(OfficerSeatsView view, int holderId, string systemId, bool isColony)
        {
            foreach (var room in view.Seats.GroupBy(s => s.RoomId))
            {
                bool working = room.First().RoomWorking;
                Kit.Small(working ? room.First().RoomName : room.First().RoomName + " (disabled)", working ? Kit.Muted : Kit.Warning);
                foreach (var seat in room)
                    Seat(seat, holderId, systemId, isColony);
            }
        }

        private static void Seat(OfficerSeatView seat, int holderId, string systemId, bool isColony)
        {
            Kit.Pill(StateText(seat), seat.Active ? Kit.Success : seat.RoomWorking ? Kit.Muted : Kit.Warning);
            Kit.Tip(seat.Active ? $"The {seat.Role} seat in use: its officer is the one who counts."
                : seat.RoomWorking ? $"A spare {seat.Role} seat. It gives nothing until the one in use is lost, then takes over."
                : "This room is disabled, so its seats give nothing until it is repaired.");
            ImGui.SameLine(0, 8);
            Kit.Label(seat.Role);
            ImGui.SameLine(0, 10);
            // Colonies have no captain, ships no market or industry head; the engine refuses the seat (CommandTranslator).
            bool head = seat.Role is "Market" or "Industry";
            string? refusal = head ? !isColony ? $"The {seat.Role} head sits a colony."
                    : seat.Active ? null : $"The {seat.Role} head sits the seat in use, and moves here if it is lost."
                : isColony && seat.Role == "Captain" ? "A captain sits a ship." : null;
            string officer = seat.OfficerId == null ? "Empty seat" : string.IsNullOrEmpty(seat.OfficerName) ? "Unknown" : seat.OfficerName!;
            if (Kit.Button(officer + "###officer-seat-" + holderId + "-" + seat.SeatId, Kit.Tone.Secondary, Kit.Glyph.Person,
                    height: 26, enabled: refusal == null, px: Kit.SmallPx + 1))
            {
                if (seat.Role == "Market")
                    MarketSeatDisplay.OpenChooser(holderId);
                else if (seat.Role == "Industry")
                    IndustrySeatDisplay.OpenChooser(holderId);
                else
                {
                    _holderId = holderId;
                    _systemId = systemId;
                    _seatId = seat.SeatId;
                }
            }
            Kit.Tip(refusal != null ? refusal
                : seat.OfficerId == null ? head ? $"Seat a civilian as the colony's {seat.Role.ToLowerInvariant()} head." : $"Seat a navy officer in this {seat.Role} seat."
                : $"{officer}: {SkillName(seat.Role)} {seat.SkillPoints}. Click to replace them or empty the seat.");
        }

        /// <summary>A seat's state in a word or two.</summary>
        internal static string StateText(OfficerSeatView seat) => seat.Active ? "active" : seat.RoomWorking ? "backup" : "room disabled";

        private static string SkillName(string role) => role switch
        {
            "Captain" => "Command",
            "Market" => "Trade",
            _ => role,
        };

        /// <summary>The open seat's chooser. Closes itself when the seat's room is gone.</summary>
        public static void DrawChooser(IClientGalaxy galaxy, GlobalUIState uiState)
        {
            if (_drawnFrame == ImGui.GetFrameCount())
                return;
            _drawnFrame = ImGui.GetFrameCount();
            if (_holderId is not int holderId)
                return;

            int seatId = _seatId;
            var holder = _systemId == null ? null : galaxy.GetSystem(_systemId)?.GetEntity(holderId);
            var seat = holder?.GetView<OfficerSeatsView>()?.Seats.FirstOrDefault(s => s.SeatId == seatId);
            if (seat == null)
            {
                _holderId = null;
                return;
            }

            var navy = galaxy.Commanders
                .Where(commander => commander.Kind == CommanderKind.Navy)
                .OrderBy(commander => commander.Name, StringComparer.Ordinal)
                .ToList();
            PersonAssignmentWindow.GetInstance().Present(
                "Assign " + seat.Role + " Officer",
                seat.Role + ", " + seat.RoomName + (seat.Active ? "" : " (" + StateText(seat) + ")"),
                () => navy,
                seat.OfficerId ?? -1,
                selected => uiState.GameClient?.SubmitCommandAsync(new AssignOfficerSeatCommand(holderId, seatId, selected)),
                () => uiState.GameClient?.SubmitCommandAsync(new AssignOfficerSeatCommand(holderId, seatId, -1)),
                () => _holderId = null,
                job: Enum.TryParse<PersonJob>(seat.Role, out var job) ? job : PersonJob.Any);
        }
    }
}
