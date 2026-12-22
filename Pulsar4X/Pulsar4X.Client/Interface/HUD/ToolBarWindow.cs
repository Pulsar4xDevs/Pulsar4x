using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Client.Interface.Widgets;

namespace Pulsar4X.Client
{
    public class ToolBarWindow : UniquePulsarGuiWindow<ToolBarWindow>
    {
        public Vector2 ButtonSize = new Vector2(32, 32);
        private uint UnClickedColour;
        private uint ClickedColour;
        private List<ToolBarOption> ToolButtons = new ();      //Stores the data for each button
        private List<ToolBarOption> SMToolButtons = new ();    //Stores the data for each button

        public class ToolBarOption
        //data for a toolbar button, requires an SDL image(for Picture)
        {
            public IntPtr Picture;          //Requires an SDL image(for Picture)
            public string? TooltipText;      //Tooltip text for the button
            public Action? OnClick;          //A PulsarGuiWindow`s SetActive function to opens window (or similar function)

            //Checks if window is open
            //Does not need to be intialized
            public Func<bool>? GetActive;
            public bool SmButton = false;
            /// <summary>The id a tutorial step names to outline this button (<see cref="TutorialHighlight"/>), or null.</summary>
            public string? TutorialId;
        }

        //constructs the toolbar with the given buttons
        private ToolBarWindow()
        {
            _flags = ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.AlwaysAutoResize;

            unsafe
            {
                Vector4* unclickedcolorv = ImGui.GetStyleColorVec4(ImGuiCol.Button);
                Vector4* clickedcolorv = ImGui.GetStyleColorVec4(ImGuiCol.ButtonActive);
                UnClickedColour = ImGui.ColorConvertFloat4ToU32(*unclickedcolorv);
                ClickedColour = ImGui.ColorConvertFloat4ToU32(*clickedcolorv);
            }

            var orderedButtons = new List<(int order, ToolBarOption button)>();

            ToolBarOption btn = new ToolBarOption()
            {
                Picture = _uiState.Img_Industry(),
                TooltipText = "Colony Management",
                OnClick = new Action(ColonyManagementWindow.GetInstance().ToggleActive),
                GetActive = new Func<bool>(ColonyManagementWindow.GetInstance().GetActive),
                TutorialId = "toolbar:colony",
                //Opens up the colony management menu
            };
            orderedButtons.Add((130, btn));

            btn =  new ToolBarOption()
            {
                Picture = _uiState.Img_Research(),
                TooltipText = "Research",
                OnClick = new Action(ResearchWindow.GetInstance().ToggleActive),
                GetActive = new Func<bool>(ResearchWindow.GetInstance().GetActive)
                //Opens up the research menu
            };
            orderedButtons.Add((140, btn));

            btn =  new ToolBarOption()
            {
                Picture = _uiState.Img_FleetShips(),
                TooltipText = "Fleet & Ship Management",
                OnClick = new Action(FleetWindow.GetInstance().ToggleActive),
                GetActive = new Func<bool>(FleetWindow.GetInstance().GetActive),
                TutorialId = "toolbar:fleet",
                //Opens up the fleet menu
            };
            orderedButtons.Add((150, btn));

            btn =  new ToolBarOption()
            {
                Picture = _uiState.Img_Commanders(),
                TooltipText = "Commanders",
                OnClick = new Action(CommanderWindow.GetInstance().ToggleActive),
                GetActive = new Func<bool>(CommanderWindow.GetInstance().GetActive)
            };
            orderedButtons.Add((160, btn));

            btn = new ToolBarOption()
            {
                Picture = _uiState.Img_Factions(),
                TooltipText = "Factions",
                OnClick = new Action(FactionStanceWindow.GetInstance().ToggleActive),
                GetActive = new Func<bool>(FactionStanceWindow.GetInstance().GetActive)
            };
            orderedButtons.Add((165, btn));

            btn = new ToolBarOption()
            {
                Picture = _uiState.Img_Commanders(),
                TooltipText = "Officer Comms: briefings and reports from your administrators and captains",
                OnClick = new Action(OfficerCommsWindow.GetInstance().ToggleActive),
                GetActive = new Func<bool>(OfficerCommsWindow.GetInstance().GetActive)
            };
            orderedButtons.Add((167, btn));

            btn = new ToolBarOption()
            {
                Picture = _uiState.Img_GalaxyMap(),
                TooltipText = "Galaxy Browser",
                OnClick = new Action(GalaxyWindow.GetInstance().ToggleActive),
                GetActive = new Func<bool>(GalaxyWindow.GetInstance().GetActive)

            };
            orderedButtons.Add((170, btn));

            btn = new ToolBarOption()
            {
                Picture = _uiState.Img_Ruler(),
                TooltipText = "Measure distance",
                OnClick = new Action(DistanceRuler.GetInstance().ToggleActive),
                GetActive = new Func<bool>(DistanceRuler.GetInstance().GetActive)
                //Opens the ruler menu
            };
            orderedButtons.Add((180, btn));

            btn = new ToolBarOption()
            {
                Picture = _uiState.Img_Tree(),
                TooltipText = "View objects in the system",
                OnClick = new Action(SystemWindow.GetInstance().ToggleActive),
                GetActive = new Func<bool>(SystemWindow.GetInstance().GetActive)
                //Display a tree with all objects in the system
            };
            orderedButtons.Add((190, btn));

            // ADA-284: the system's delta-v map.
            btn = new ToolBarOption()
            {
                Picture = _uiState.Img_Up(),
                TooltipText = "Delta-v map of this system",
                OnClick = new Action(DeltaVMapWindow.GetInstance().ToggleActive),
                GetActive = new Func<bool>(DeltaVMapWindow.GetInstance().GetActive)
            };
            orderedButtons.Add((195, btn));

            // Host-registered tools that asked for a toolbar button (designer/SM/debug windows
            // live in the host executable, not this library), merged by Order.
            foreach (var tool in _uiState.DevTools)
            {
                if (tool.Placement != DevToolPlacement.Toolbar && tool.Placement != DevToolPlacement.SMToolbar)
                    continue;
                btn = new ToolBarOption()
                {
                    Picture = tool.ToolbarIcon?.Invoke() ?? _uiState.Img_Tree(),
                    TooltipText = tool.Label,
                    OnClick = new Action(tool.Toggle),
                    GetActive = new Func<bool>(tool.IsActive),
                    TutorialId = "toolbar:" + tool.Key,
                };
                if (tool.Placement == DevToolPlacement.SMToolbar)
                    SMToolButtons.Add(btn);
                else
                    orderedButtons.Add((tool.Order, btn));
            }

            foreach (var (_, button) in orderedButtons.OrderBy(b => b.order))
                ToolButtons.Add(button);
        }

        internal static ToolBarWindow GetInstance()
        {
            if(_uiState.TryGetUniqueWindow<ToolBarWindow>(out var window))
            {
                return window;
            }

            return _uiState.AddUniqueWindow(new ToolBarWindow());
        }

        internal void SetButtons(List<ToolBarOption> buttons)
        {
            ToolButtons = buttons;
        }

        internal override void Display()
        {
            DisplayButtons("##Toolbar", ToolButtons);
            if (_uiState.SMenabled)
            {
                DisplayButtons("##SMToolbar", SMToolButtons);
            }
        }

        void DisplayButtons(string name, List<ToolBarOption> DisplayToolButtons)
        {
            using (var w = Window.Scope(name, _flags))
            {
                if (w.Visible)
                {
                    ImGuiCol buttonidx = ImGuiCol.Button;

                    uint iterations = 0;
                    //displays the default toolbar menu icons
                    foreach (var button in DisplayToolButtons)//For each button
                    {
                        ImGui.PushID(iterations.ToString());

                        if (button.GetActive != null)//If the windows state can be checked
                        {
                            if (button.GetActive())//If the window is open
                            {
                                ImGui.PushStyleColor(buttonidx, ClickedColour);//Have the button be "pressed"
                            }
                            else//If closed
                            {
                                ImGui.PushStyleColor(buttonidx, UnClickedColour);//Have the button be colored normally
                            }
                        }

                        if (button.OnClick != null && ImGui.ImageButton($"###{name}-nonblank", button.Picture.ToTextureRef(), ButtonSize))//Make the button
                        {
                            button.OnClick();
                        }
                        if (button.TutorialId != null)
                            TutorialHighlight.Item(button.TutorialId);

                        if (ImGui.IsItemHovered())
                            PlainText.Tooltip(button.TooltipText);

                        if (button.GetActive != null)//If the windows state can be checked
                        {
                            ImGui.PopStyleColor();
                        }

                        ImGui.PopID();
                        iterations++;
                    }

                }
            }
        }
    }
}