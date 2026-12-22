using System;
using System.Numerics;
using System.Runtime.InteropServices;
using ImGuiNET;
using SDL3;

namespace Pulsar4X.Client
{
    /// <summary>
    /// Renders Hit Replay video frames offscreen: the viewer's own drawing code paints into a draw list of its own (not one of
    /// ImGui's windows), which goes to a target texture of the export size on the window's renderer, and is read back as RGBA
    /// bytes, top row first. Works mid-frame: the renderer's target is put back afterwards.
    /// </summary>
    public sealed unsafe class ReplayFrameRenderer : IDisposable
    {
        readonly IntPtr _renderer;
        readonly ImGuiSDL3Renderer _imgui;
        readonly ImDrawListPtr _list;
        IntPtr _target;

        public int Width { get; }
        public int Height { get; }

        /// <summary>Why the target could not be made; null when it was.</summary>
        public string? Error { get; private set; }

        /// <param name="renderer">The SDL renderer ImGui draws with (its textures, such as keyframe grids and the font, are usable).</param>
        public ReplayFrameRenderer(IntPtr renderer, ImGuiSDL3Renderer imgui, int width, int height)
        {
            _renderer = renderer;
            _imgui = imgui;
            Width = width;
            Height = height;
            _list = new ImDrawListPtr(ImGuiNative.ImDrawList_ImDrawList(ImGuiNative.igGetDrawListSharedData()));
            _target = SDL.CreateTexture(renderer, SDL.PixelFormat.ABGR8888, SDL.TextureAccess.Target, width, height);
            Rendering.SdlTextureTracker.TrackCreate(_target, "ReplayFrame", width, height);
            if (_target == IntPtr.Zero)
                Error = $"SDL could not make a {width} x {height} target texture: {SDL.GetError()}";
        }

        /// <summary>
        /// One frame: <paramref name="paint"/> draws into a fresh draw list whose (0, 0) is the frame's top-left corner, on
        /// <paramref name="background"/>. Returns Width × Height × 4 RGBA bytes, or null (and <see cref="Error"/>) on failure. Call
        /// between ImGui's NewFrame and Render, as a window's Display does.
        /// </summary>
        public byte[]? Render(Action<ImDrawListPtr, Vector2> paint, Vector4 background)
        {
            if (_target == IntPtr.Zero)
                return null;
            var size = new Vector2(Width, Height);
            _list._ResetForNewFrame();
            _list.Flags = ImDrawListFlags.AntiAliasedLines | ImDrawListFlags.AntiAliasedLinesUseTex | ImDrawListFlags.AntiAliasedFill
                          | ImDrawListFlags.AllowVtxOffset;
            _list.PushTexture(ImGui.GetIO().Fonts.TexRef);
            _list.PushClipRect(Vector2.Zero, size, false);
            _list.AddRectFilled(Vector2.Zero, size, ImGui.ColorConvertFloat4ToU32(background));
            paint(_list, size);
            _list.PopClipRect();

            // The draw colour is the renderer's, not the target's: the main loop clears the window with it, so it is put back.
            var previous = SDL.GetRenderTarget(_renderer);
            SDL.GetRenderDrawColor(_renderer, out byte r, out byte g, out byte b, out byte a);
            if (!SDL.SetRenderTarget(_renderer, _target))
            {
                Error = $"SDL could not draw to the target texture: {SDL.GetError()}";
                return null;
            }
            try
            {
                SDL.SetRenderDrawColor(_renderer, 0, 0, 0, 255);
                SDL.RenderClear(_renderer);
                _imgui.RenderDrawList(_list, Width, Height);
                return ReadBack();
            }
            finally
            {
                SDL.SetRenderTarget(_renderer, previous);
                SDL.SetRenderDrawColor(_renderer, r, g, b, a);
            }
        }

        byte[]? ReadBack()
        {
            var surface = SDL.RenderReadPixels(_renderer, null);
            if (surface == IntPtr.Zero)
            {
                Error = $"SDL could not read the frame back: {SDL.GetError()}";
                return null;
            }
            var rgba = SDL.ConvertSurface(surface, SDL.PixelFormat.ABGR8888);
            SDL.DestroySurface(surface);
            if (rgba == IntPtr.Zero)
            {
                Error = $"SDL could not convert the frame to RGBA: {SDL.GetError()}";
                return null;
            }
            try
            {
                var s = Marshal.PtrToStructure<SDL.Surface>(rgba);
                if (s.Width != Width || s.Height != Height)
                {
                    Error = $"The frame read back is {s.Width} x {s.Height}, not {Width} x {Height}.";
                    return null;
                }
                var bytes = new byte[Width * Height * 4];
                int row = Width * 4;
                for (int y = 0; y < Height; y++)
                    Marshal.Copy(s.Pixels + y * s.Pitch, bytes, y * row, row);
                return bytes;
            }
            finally
            {
                SDL.DestroySurface(rgba);
            }
        }

        public void Dispose()
        {
            if (_target != IntPtr.Zero)
            {
                Rendering.SdlTextureTracker.TrackDestroy(_target);
                SDL.DestroyTexture(_target);
                _target = IntPtr.Zero;
            }
            ImGuiNative.ImDrawList_destroy(_list.NativePtr);
        }
    }
}
