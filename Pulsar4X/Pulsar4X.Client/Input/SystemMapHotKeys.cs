using System.Linq;
using ImGuiNET;
using Pulsar4X.Client;
using SDL3;

namespace Pulsar4X.Input;

public class SystemMapHotKeys : IHotKeyHandler
{
    /// <summary>The function a key opens, by its place on the bar: 1 to 9, 0, -, = then [. Null for any other key.</summary>
    static int? FunctionKey(SDL.Keycode key) => key switch
    {
        SDL.Keycode.Alpha1 => 0,
        SDL.Keycode.Alpha2 => 1,
        SDL.Keycode.Alpha3 => 2,
        SDL.Keycode.Alpha4 => 3,
        SDL.Keycode.Alpha5 => 4,
        SDL.Keycode.Alpha6 => 5,
        SDL.Keycode.Alpha7 => 6,
        SDL.Keycode.Alpha8 => 7,
        SDL.Keycode.Alpha9 => 8,
        SDL.Keycode.Alpha0 => 9,
        SDL.Keycode.Minus => 10,
        SDL.Keycode.Equals => 11,
        SDL.Keycode.LeftBracket => 12,
        _ => null,
    };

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
            else if (e.Key.Key == SDL.Keycode.K && (e.Key.Mod & SDL.Keymod.Ctrl) != 0)
            {
                CommandPalette.GetInstance().Open();
            }
            else if (e.Key.Key == SDL.Keycode.N)
            {
                Navigator.ToggleSlide();
            }
            else if (e.Key.Key == SDL.Keycode.Escape)
            {
                // Escape steps back one thing at a time: the wide layout, then a followed drop pod, launch or shuttle
                // (camera follow 1222), then the menu.
                var follow = UniquePulsarGuiWindow._uiState.TrafficFollow;
                if (DockLayout.Wide)
                    DockLayout.Wide = false;
                else if (follow.Active)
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
            else if (e.Key.Key == SDL.Keycode.Grave)
            {
                GameLogWindow.GetInstance().ToggleActive();
            }
            else if (FunctionKey(e.Key.Key) is int index)
            {
                var (function, _, _) = FunctionBar.Functions().ElementAt(index);
                FunctionBar.GetInstance().Press(function, (e.Key.Mod & SDL.Keymod.Shift) != 0);
            }
        }
    }
}