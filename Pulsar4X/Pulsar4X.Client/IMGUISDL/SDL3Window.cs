using ImGuiNET;
using SDL3;
using System;
using System.Diagnostics;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Pulsar4X.Client
{
    public partial class SDL3Window : IDisposable
    {
        private const string _defaultTitle = "SDL3 Window";
        public const string OrgName = "Pulsar4X";
        public const string AppName = "Pulsar4X";
        public readonly nint Window;
        public readonly nint Renderer;

        /// <summary>The renderer of the last window made (the game has one), for views that draw into their own texture.</summary>
        public static nint MainRenderer { get; private set; }
        public readonly nint ImGuiContext;
        public readonly ImGuiSDL3 PlatformBackend;
        public readonly ImGuiSDL3Renderer ImGuiRenderer;

        private SDL.Rect _screenClipRect;

        /// <summary>
        /// Window title
        /// </summary>
        public string Title {
            get {
                return SDL.GetWindowTitle(Window);
            }
            set {
                SDL.SetWindowTitle(Window, value);
            }
        }

        /// <summary>
        /// X coordinate of the window screen position
        /// </summary>
        public int X {
            get {
                SDL.GetWindowPosition(Window, out int x, out _);
                return x;
            }
            set {
                SDL.GetWindowPosition(Window, out _, out int y);
                SDL.SetWindowPosition(Window, value, y);
            }
        }

        /// <summary>
        /// Y coordinate of the window screen position
        /// </summary>
        public int Y {
            get {
                SDL.GetWindowPosition(Window, out _, out int y);
                return y;
            }
            set {
                SDL.GetWindowPosition(Window, out int x, out _);
                SDL.SetWindowPosition(Window, x, value);
            }
        }

        /// <summary>
        /// Width of the window
        /// </summary>
        public int Width {
            get => _cachedWidth;
            set {
                SDL.SetWindowSize(Window, value, _cachedHeight);
                RefreshCachedSize();
            }
        }

        /// <summary>
        /// Height of the window
        /// </summary>
        public int Height {
            get => _cachedHeight;
            set {
                SDL.SetWindowSize(Window, _cachedWidth, value);
                RefreshCachedSize();
            }
        }

        /// <summary>
        /// Window size in window coordinates. Cached: the map asks for it several times per
        /// line segment, and a native SDL_GetWindowSize call for each was a large share of the
        /// frame. Refreshed on WindowResized and whenever the size is set from here.
        /// </summary>
        public System.Drawing.Size Size
        {
            get => new(_cachedWidth, _cachedHeight);
            set
            {
                SDL.SetWindowSize(Window, value.Width, value.Height);
                RefreshCachedSize();
            }
        }

        private int _cachedWidth;
        private int _cachedHeight;

        private void RefreshCachedSize()
        {
            SDL.GetWindowSize(Window, out _cachedWidth, out _cachedHeight);
        }

        public SDL.WindowFlags Flags => (SDL.WindowFlags) SDL.GetWindowFlags(Window);
        public bool IsAlive { get; set; } = false;
        
        protected bool _ctrlPressed = false;
        public bool IsCtrlPressed => _ctrlPressed;

        public SDL3Window(
            string title = _defaultTitle,
            int width = 1280, int height = 720,
            SDL.WindowFlags flags = SDL.WindowFlags.Resizable | SDL.WindowFlags.Hidden
        )
        {
            // Initialize SDL
            if (!SDL.Init(SDL.InitFlags.Video))
                throw new Exception($"SDL_Init failed: {SDL.GetError()}");
            if (!SDL3.TTF.Init())
                throw new Exception("SDL TTF init failed");

            // Draw lines with the GPU's line primitive. SDL's default (method 1) rasterizes every
            // line on the CPU with Bresenham and submits it as points, which made the orbit-heavy
            // system map CPU-bound. Must be set before the renderer is created.
            SDL.SetHint("SDL_RENDER_LINE_METHOD", "2");

            // Create window & renderer
            if(!SDL.CreateWindowAndRenderer(title, width, height, flags, out Window, out Renderer))
                throw new Exception($"SDL_CreateWindowAndRenderer failed: {SDL.GetError()}");
            MainRenderer = Renderer;

            TrySetWindowIcon();

            // Create ImGui context
            ImGuiContext = ImGui.CreateContext();
            ImGui.SetCurrentContext(ImGuiContext);
            SetImGuiIniPath();

            // Init platform and imgui renderer
            PlatformBackend = new (Window, Renderer);
            ImGuiRenderer = new (Renderer);

            // Setup screen clip rect
            SetupScreenClipRect();

            // Set the background color
            SetRenderDrawColor(0, 0, 28, 255);
        }

        // ImGui keeps the raw pointer, so this must stay allocated for the lifetime of the context.
        private static nint _iniFilenamePtr;

        /// <summary>
        /// Stores imgui.ini next to preferences.ini in the app data folder instead of the
        /// current working directory, so window sizes/positions don't depend on where the game is launched from.
        /// </summary>
        private static unsafe void SetImGuiIniPath()
        {
            string? dir = GetAppDataPath();
            if (string.IsNullOrEmpty(dir))
                return; // keep ImGui's default (imgui.ini in the working directory)

            // Allocated once and never freed: any live ImGui context may still point at it.
            if (_iniFilenamePtr == 0)
                _iniFilenamePtr = Marshal.StringToHGlobalAnsi(Path.Combine(dir, "imgui.ini"));
            ImGui.GetIO().NativePtr->IniFilename = (byte*)_iniFilenamePtr;
        }

        /// <summary>
        /// Sets the window (and on Linux, often the taskbar) icon. ELF binaries cannot
        /// embed a Windows-style icon; the PNG is shipped in Resources/ next to the program.
        /// The surface can be freed immediately: SDL copies it.
        /// </summary>
        private void TrySetWindowIcon()
        {
            try
            {
                var path = Path.Combine(AppContext.BaseDirectory, "Resources", "pulsaricon.png");
                if (!File.Exists(path))
                    path = Path.Combine(AppContext.BaseDirectory, "Resources", "Pulsar4xSquare.png");
                if (!File.Exists(path))
                    return;

                var surface = SDL.LoadPNG(path);
                if (surface == IntPtr.Zero)
                {
                    Trace.WriteLine("SetWindowIcon: SDL_LoadPNG failed: " + SDL.GetError());
                    return;
                }
                try
                {
                    if (!SDL.SetWindowIcon(Window, surface))
                        Trace.WriteLine("SetWindowIcon failed: " + SDL.GetError());
                }
                finally
                {
                    SDL.DestroySurface(surface);
                }
            }
            catch (Exception e)
            {
                Trace.WriteLine("SetWindowIcon: " + e.Message);
            }
        }

        public bool IsVisible => (Flags & SDL.WindowFlags.Hidden) == 0;
        public void Show() => SDL.ShowWindow(Window);
        public void Hide() => SDL.HideWindow(Window);
        public void Maximize() => SDL.MaximizeWindow(Window);
        public void Minimize() => SDL.MinimizeWindow(Window);
        /// <summary>Back from minimised or maximised to the normal size.</summary>
        public void Restore() => SDL.RestoreWindow(Window);
        public bool IsMinimized => (Flags & SDL.WindowFlags.Minimized) != 0;
        public (float, float, SDL.MouseButtonFlags) GetMouseState()
        {
            var flags = SDL.GetMouseState(out float x, out float y);
            return (x, y, flags);
        }

        private readonly Stopwatch timer = Stopwatch.StartNew();
        private TimeSpan time = TimeSpan.Zero;

        public virtual void Run()
        {
            IsAlive = true;
            Show();
            ImGui.GetIO().ConfigErrorRecovery = true;
            ImGui.GetIO().ConfigErrorRecoveryEnableAssert = false;
            ImGui.GetIO().ConfigErrorRecoveryEnableTooltip = true;
            ImGui.GetIO().ConfigErrorRecoveryEnableDebugLog = true;
            
            while(IsAlive)
            {
                ImGui.GetIO().DeltaTime = (float)(timer.Elapsed - time).TotalSeconds;
                time = timer.Elapsed;

                PollEvents();

                // Is alive is set to false on poll events if the window closes or the user exits
                // so we should force exit here
                if(!IsAlive)
                    return;

                long stage = System.Diagnostics.Stopwatch.GetTimestamp();
                Update();
                Rendering.SdlTextureTracker.SampleMemory();
                FrameStages.Add("frame.update", stage);
                stage = System.Diagnostics.Stopwatch.GetTimestamp();
                BeginFrame();
                Render();
                FrameStages.Add("frame.ui", stage);
                stage = System.Diagnostics.Stopwatch.GetTimestamp();
                EndFrame();
                FrameStages.Add("frame.render+present", stage);
                PostFrameUpdate();
            }

            Exit();
        }

        public virtual void PollEvents()
        {
            if(ImGui.GetIO().WantTextInput && !SDL.TextInputActive(Window))
                SDL.StartTextInput(Window);
            else if(!ImGui.GetIO().WantTextInput && SDL.TextInputActive(Window))
                SDL.StopTextInput(Window);

            // Update Ctrl key state
            var keyMods = SDL.GetModState();
            _ctrlPressed = keyMods.HasFlag(SDL.Keymod.LCtrl) || keyMods.HasFlag(SDL.Keymod.RCtrl);

            while(SDL.PollEvent(out var ev))
            {
                PlatformBackend.ProcessEvent(ev);

                switch((SDL.EventType)ev.Type)
                {
                    case SDL.EventType.WindowCloseRequested:
                    case SDL.EventType.Quit:
                        IsAlive = false;
                        break;
                    case SDL.EventType.WindowResized:
                        SetupScreenClipRect();
                        break;
                }

                HandleEvent(ev);
            }
        }

        public virtual void HandleEvent(SDL.Event ev) {}

        public virtual void Update() {}

        public virtual void BeginFrame()
        {
            // Setup the new frame
            PlatformBackend.NewFrame();
            ImGuiRenderer.NewFrame();
            ImGui.NewFrame();

            // Clear the buffer
            SDL.RenderClear(Renderer);

            // Reset the clip rect to the screen size
            SDL.SetRenderClipRect(Renderer, _screenClipRect);
        }
        public virtual void Render() {}
        public virtual void EndFrame()
        {
            // Finish ImGui frame
            ImGui.EndFrame();

            // Render ImGui
            long stage = System.Diagnostics.Stopwatch.GetTimestamp();
            ImGui.Render();
            FrameStages.Add("frame.imgui-render", stage);
            stage = System.Diagnostics.Stopwatch.GetTimestamp();
            ImGuiRenderer.RenderDrawData(ImGui.GetDrawData());
            FrameStages.Add("frame.sdl-geometry", stage);

            // After the frame is drawn, before the swap — used to capture a screenshot
            // that does not include a window opened at the start of the next frame.
            OnBeforePresent();

            // Swap the buffer to screen
            SDL.RenderPresent(Renderer);
        }

        public virtual void PostFrameUpdate() {}

        /// <summary>Called after ImGui has been drawn to the renderer and before <c>RenderPresent</c>.</summary>
        protected virtual void OnBeforePresent() {}

        public virtual void Exit() {}

        public void SetRenderDrawColor(byte r, byte g, byte b, byte a)
        {
            SDL.SetRenderDrawColor(Renderer, r, g, b, a);
        }

        public virtual void Dispose()
        {
            GC.SuppressFinalize(this);
            IsAlive = false;
            ImGuiRenderer.Dispose();
            ImGui.DestroyContext();
            SDL.DestroyWindow(Window);
            SDL.DestroyRenderer(Renderer);
            SDL3.TTF.Quit();
            SDL.Quit();
        }

        ~SDL3Window()
        {
            Dispose();
        }

        private void SetupScreenClipRect()
        {
            RefreshCachedSize();
            _screenClipRect = new()
            {
                X = 0,
                Y = 0,
                W = _cachedWidth,
                H = _cachedHeight
            };
        }

        public static string? GetAppDataPath()
        {
            return SDL.GetPrefPath(OrgName, AppName);
        }

        public RenderState GetRenderState()
        {
            SDL.GetRenderDrawColor(Renderer, out byte r, out byte g, out byte b, out byte a);
            SDL.GetRenderDrawBlendMode(Renderer, out SDL.BlendMode blendMode);

            return new RenderState()
            {
                BlendMode = blendMode,
                Red = r,
                Green = g,
                Blue = b,
                Alpha = a,
            };
        }

        public void SetRenderState(RenderState renderState)
        {
            SDL.SetRenderDrawBlendMode(Renderer, renderState.BlendMode);
            SDL.SetRenderDrawColor(Renderer, renderState.Red, renderState.Green, renderState.Blue,  renderState.Alpha);
        }

        public void SetBlendMode(SDL.BlendMode mode) => SDL.SetRenderDrawBlendMode(Renderer, mode);
    }
}
