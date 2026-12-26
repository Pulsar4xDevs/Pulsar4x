using System;
using System.Collections.Generic;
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

            // Game-master tools only; the player's functions are on FunctionBar and the map tools on StatusStrip.
            foreach (var tool in _uiState.DevTools)
            {
                if (tool.Placement != DevToolPlacement.SMToolbar)
                    continue;
                SMToolButtons.Add(new ToolBarOption()
                {
                    Picture = tool.ToolbarIcon?.Invoke() ?? _uiState.Img_Tree(),
                    TooltipText = tool.Label,
                    OnClick = new Action(tool.Toggle),
                    GetActive = new Func<bool>(tool.IsActive),
                    TutorialId = "toolbar:" + tool.Key,
                });
            }
        }

        internal static ToolBarWindow GetInstance()
        {
            if(_uiState.WindowManager.TryGetUniqueWindow<ToolBarWindow>(out var window))
            {
                return window;
            }

            return _uiState.WindowManager.AddUniqueWindow(new ToolBarWindow());
        }

        internal override void Display()
        {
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