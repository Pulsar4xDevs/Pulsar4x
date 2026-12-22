using ImGuiNET;
using Pulsar4X.Client;
using SDL3;

namespace Pulsar4X.Input;

public class SystemMapHotKeys : IHotKeyHandler
{
    public void HandleEvent(SDL.Event e)
    {
        if (!ImGui.IsAnyItemActive() && e.Type == (uint)SDL.EventType.KeyUp)
        {
            if (e.Key.Key == SDL.Keycode.Space)
            {
                var tc = TimeControl.GetInstance();
                if((e.Key.Mod & SDL.Keymod.Ctrl) != 0)
                {
                    // Ctrl + Space for single step.
                    tc.OneStepPressed();
                }
                else
                {
                    tc.PausePlayPressed();
                }
            }
            else if (e.Key.Key == SDL.Keycode.Escape)
            {
                // Camera follow 1222: Escape lets go of a followed drop pod, launch or shuttle first; the menu on the next press.
                var follow = UniquePulsarGuiWindow._uiState.TrafficFollow;
                if (follow.Active)
                    follow.Release();
                else
                    MainMenuItems.GetInstance().ToggleActive();
            }
            else if(e.Key.Key == SDL.Keycode.F1)
            {
                UniquePulsarGuiWindow._uiState.ToggleDevTool("debug-window");
            }
            else if(e.Key.Key == SDL.Keycode.F2)
            {
                UniquePulsarGuiWindow._uiState.ToggleDevTool("performance-window");
            }
            else if(e.Key.Key == SDL.Keycode.F3)
            {
                GameLogWindow.GetInstance().ToggleActive();
            }
            else if(e.Key.Key == SDL.Keycode.F4)
            {
                UniquePulsarGuiWindow._uiState.ToggleDevTool("blueprints-window");
            }
            else if(e.Key.Key == SDL.Keycode.F5)
            {
                UniquePulsarGuiWindow._uiState.ToggleDevTool("components-window");
            }
            else if(e.Key.Key == SDL.Keycode.Alpha1)
            {
                UniquePulsarGuiWindow._uiState.ToggleDevTool("component-design");
            }
            else if(e.Key.Key == SDL.Keycode.Alpha2)
            {
                UniquePulsarGuiWindow._uiState.ToggleDevTool("ship-design");
            }
            else if(e.Key.Key == SDL.Keycode.Alpha3)
            {
                ColonyManagementWindow.GetInstance().ToggleActive();
            }
            else if(e.Key.Key == SDL.Keycode.Alpha4)
            {
                ResearchWindow.GetInstance().ToggleActive();
            }
            else if(e.Key.Key == SDL.Keycode.Alpha5)
            {
                FleetWindow.GetInstance().ToggleActive();
            }
            else if(e.Key.Key == SDL.Keycode.Alpha6)
            {
                CommanderWindow.GetInstance().ToggleActive();
            }
        }
    }
}