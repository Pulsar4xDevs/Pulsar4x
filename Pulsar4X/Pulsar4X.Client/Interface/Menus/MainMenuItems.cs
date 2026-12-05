using System;
using ImGuiNET;
using System.IO;
using Pulsar4X.Client.Interface.Menus;
using System.Numerics;
using Pulsar4X.Client.Interface.Widgets;
using Pulsar4X.Client.Feedback;
using System.Diagnostics;

namespace Pulsar4X.Client
{
    public class MainMenuItems : UniquePulsarGuiWindow<MainMenuItems>
    {

        bool _saveGame = false;
        string _quickstartError = "";
        System.Numerics.Vector2 _buttonSize = new System.Numerics.Vector2(400, 24);
        new ImGuiWindowFlags _flags = ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar;
        private MainMenuItems(){}
        internal static MainMenuItems GetInstance()
        {
            if(_uiState.TryGetUniqueWindow<MainMenuItems>(out var window))
            {
                return window;
            }

            return _uiState.AddUniqueWindow(new MainMenuItems());
        }


        internal override void Display()
        {
            if(!IsActive) return;

            // A hosted server an earlier run left going: say so once, and offer reattach / stop / leave it.
            if (Hosting.HostingUi.TakeStartupExisting(_uiState) is { } existingServer)
                ExistingServerWindow.GetInstance().Show(existingServer, ExistingServerWindow.StartupMessage(existingServer));

            System.Numerics.Vector2 size = new System.Numerics.Vector2(412, 300);
            System.Numerics.Vector2 pos = new System.Numerics.Vector2(
                    _uiState.ViewPort.Size.Width / 2 - size.X / 2,
                    _uiState.ViewPort.Size.Height / 2 - size.Y / 2);

            ImGui.SetNextWindowSize(size, ImGuiCond.FirstUseEver);
            ImGui.SetNextWindowPos(pos, ImGuiCond.Always);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new System.Numerics.Vector2(10, 10));
            using (var w = Window.Scope("Pulsar4X Main Menu", ref IsActive, _flags))
            {
                if (w.Visible)
                {
                    ImGui.Image(_uiState.Img_MainMenuLogo().ToTextureRef(), new System.Numerics.Vector2(400, 200));

                    if (ImGui.Button("New Game...", _buttonSize) || _uiState.debugnewgame)
                    {
                        _quickstartError = "";
                        //_uiState.NewGameOptions.IsActive = true;
                        var newgameoptions = NewGameMenu.GetInstance();
                        newgameoptions.SetActive(true);
                        this.IsActive = false;
                    }
                    if (ImGui.Button("Quickstart", _buttonSize))
                    {
                        _quickstartError = "";
                        var error = NewGameMenu.QuickstartGame();
                        if (error == null)
                            this.IsActive = false;
                        else
                            _quickstartError = error;
                    }
                    if (_uiState.IsGameLoaded)
                    {
                        if (ImGui.Button("Save Game...", _buttonSize))
                        {
                            _saveGame = !_saveGame;

                            // Set the save name equal to the corporation name by default (player can change it in the dialog)
                            string corpName = _uiState.GameClient?.Galaxy.Faction?.Name ?? "Unknown";
                            string dateTime = _uiState.SelectedSystemTime.ToString("yyyy-MM-dd_HH-mm-ss");
                            string unsanitizedName = $"{corpName} - {dateTime}";

                            // Remove any invalid filename characters
                            char[] invalidChars = Path.GetInvalidFileNameChars();
                            string saveName = string.Join("_", unsanitizedName.Split(invalidChars, StringSplitOptions.RemoveEmptyEntries));

                            SaveGame.GetInstance().UpdateSaveName(saveName);
                            SaveGame.GetInstance().ToggleActive();
                            SetActive(false);
                        }

                        if (ImGui.Button("Settings", _buttonSize))
                        {
                            SettingsWindow.GetInstance().ToggleActive();
                            this.SetActive(false);
                        }

                        // Host-registered dev tools that asked for a main-menu button (e.g. SM Mode).
                        foreach (var tool in _uiState.DevTools)
                        {
                            if (tool.Placement != DevToolPlacement.MainMenu)
                                continue;
                            if (ImGui.Button(tool.Label, _buttonSize))
                            {
                                tool.Toggle();
                                this.IsActive = false;
                            }
                        }
                    }

                    var disabled = !DoAnySavesExist();
                    if(disabled)
                        ImGui.BeginDisabled();
                    if (ImGui.Button("Resume Last Save", _buttonSize))
                    {
                        var load = LoadGame.GetInstance();
                        if (load.LoadLatest())
                            SetActive(false);
                        else
                            load.SetActive(true);
                    }
                    if(disabled)
                        ImGui.EndDisabled();
                    if (ImGui.Button("Load Game...", _buttonSize))
                    {
                        LoadGame.GetInstance().ToggleActive();
                        SetActive(false);
                    }
                    if (ImGui.Button("Host a Save...", _buttonSize))
                    {
                        // Starts a multiplayer server on a save without opening it here.
                        HostSaveWindow.GetInstance().Open();
                        SetActive(false);
                    }
                    if (ImGui.Button("Join Server...", _buttonSize))
                    {
                        JoinServer.GetInstance().ToggleActive();
                        SetActive(false);
                    }
                    if (Hosting.HostingUi.HasServer(_uiState) && ImGui.Button("Host Console...", _buttonSize))
                    {
                        // The server this client started, even from an earlier run (it outlives the client).
                        if (Hosting.HostingUi.EnsureAttached(_uiState))
                        {
                            HostConsole.GetInstance().SetActive(true);
                            SetActive(false);
                        }
                    }
                

                    if(ImageButton.Begin(_uiState.Img_Discord(), "Discord", new Vector2(16, 12), _buttonSize))
                    {
                        try
                        {
                            ProcessStartInfo psi = new ProcessStartInfo
                            {
                                FileName = "https://discord.gg/3uwCQSn",
                                UseShellExecute = true
                            };
                            Process.Start(psi);
                        }
                        catch (Exception ex)
                        {
                            // Handle any errors
                            Console.WriteLine($"Error opening URL: {ex.Message}");
                        }
                    }

                    if (ImGui.Button("Send Feedback... (F8)", _buttonSize))
                    {
                        FeedbackWindow.GetInstance().RequestOpenInGame();
                        SetActive(false);
                    }

                    if(ImGui.Button("Exit to Desktop", _buttonSize))
                    {
                        SetActive(false);
                        if (!FeedbackWindow.TryHoldQuit())
                            _uiState.ViewPort.IsAlive = false;
                    }

                    if (!string.IsNullOrEmpty(_quickstartError))
                    {
                        ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 0.35f, 0.35f, 1f));
                        ImGui.TextWrapped(_quickstartError);
                        ImGui.PopStyleColor();
                    }
            
                }
            }
            ImGui.PopStyleVar();
        }

        private bool DoAnySavesExist()
        {
            var appDataDirectory = PulsarMainWindow.GetAppDataPath();

            if(string.IsNullOrEmpty(appDataDirectory))
            {
                return false;
            }

            var path = Path.Combine(appDataDirectory, PulsarMainWindow.SavesPath);
            var saveFiles = Directory.GetFiles(path, "*.sav");

            return saveFiles.Length > 0;
        }
    }
}
