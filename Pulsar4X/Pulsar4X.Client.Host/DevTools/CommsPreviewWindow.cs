using ImGuiNET;
using Pulsar4X.Api;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client
{
    /// <summary>
    /// Dev tools: post a sample officer comms message (an administrator briefing, a captain's transmission, an asteroid
    /// alert) through <see cref="PostCommsPreviewCommand"/>, to check how the Officer Comms window shows it.
    /// </summary>
    public class CommsPreviewWindow : UniquePulsarGuiWindow<CommsPreviewWindow>
    {
        private CommsPreviewWindow()
        {
            _flags = ImGuiWindowFlags.AlwaysAutoResize;
        }

        internal static CommsPreviewWindow GetInstance()
        {
            if (_uiState.WindowManager.TryGetUniqueWindow<CommsPreviewWindow>(out var window))
                return window;

            return _uiState.WindowManager.AddUniqueWindow(new CommsPreviewWindow());
        }

        internal override void Display()
        {
            if (!IsActive)
                return;

            using (var w = Window.Scope("Comms Preview", ref IsActive, _flags))
            {
                if (!w.Visible)
                    return;

                var client = _uiState.GameClient;
                if (client == null || !client.IsConnected)
                {
                    ImGui.TextColored(Styles.DescriptiveColor, "No game running.");
                    return;
                }

                if (ImGui.Button("Administrator briefing"))
                    client.SubmitCommandAsync(new PostCommsPreviewCommand(_uiState.FactionId, CommsPreviewKind.AdministratorBriefing));
                if (ImGui.Button("Captain transmission"))
                    client.SubmitCommandAsync(new PostCommsPreviewCommand(_uiState.FactionId, CommsPreviewKind.CaptainTransmission));
                if (ImGui.Button("Asteroid alert"))
                    client.SubmitCommandAsync(new PostCommsPreviewCommand(_uiState.FactionId, CommsPreviewKind.AsteroidAlert));

                var comms = client.Galaxy.Comms;
                ImGui.Separator();
                ImGui.Text($"Tutorial: {comms.TutorialState}" + (comms.TutorialStepId != null ? $" (step {comms.TutorialStepNumber} of {comms.TutorialStepCount}: {comms.TutorialStepId})" : ""));
                ImGui.Text($"Messages: {comms.Messages.Count}, unread {comms.UnreadCount}");
                if (ImGui.Button("Open Officer Comms"))
                    OfficerCommsWindow.GetInstance().SetActive(true);
            }
        }
    }
}
