using System;
using System.Collections.Generic;
using System.Numerics;
using ImGuiNET;
using SDL3;

namespace Pulsar4X.Client;

/// <summary>
/// Implementation of ImGui for SDL3 Renderer backend.
/// https://github.com/ocornut/imgui/blob/master/backends/imgui_impl_sdlrenderer3.h
/// </summary>
public class ImGuiSDL3Renderer : IDisposable
{
    struct BackupSDLRendererState
    {
        public SDL.Rect Viewport;
        public bool ViewportEnabled;
        public bool ClipEnabled;
        public SDL.Rect ClipRect;
    }

    public SDL.Rect DefaultClipRect = new();
    public readonly nint Renderer;
    private nint _fontTexture = IntPtr.Zero;
    readonly HashSet<nint> _textures = new();

    public ImGuiSDL3Renderer(nint renderer)
    {
        Renderer = renderer;

        ImGuiIOPtr io = ImGui.GetIO();
        io.BackendFlags |= ImGuiBackendFlags.RendererHasVtxOffset;
        io.BackendFlags |= ImGuiBackendFlags.RendererHasTextures;

        // Mark that we support the new texture system
        io.Fonts.RendererHasTextures = true;
    }

    public void Dispose()
    {
        DestroyDeviceObjects();
    }

    public unsafe void NewFrame()
    {
        // The atlas is sampled with nearest filtering, but ImGui's textured anti-aliased lines need bilinear filtering:
        // with nearest they come out with a dotted fringe under every thin border. Draw them as geometry instead. Set
        // each frame because the UI scaler restores a saved copy of the style.
        ImGui.GetStyle().AntiAliasedLinesUseTex = false;

        // Apply any texture requests left over from the previous frame. New requests also appear during a frame
        // (ImGui bakes glyphs when text is first drawn, and may grow or replace the atlas), so RenderDrawData
        // processes the draw data's texture list again before drawing.
        var texList = ImGui.GetIO().Fonts.TexList;
        for (int i = 0; i < texList.Size; i++)
            UpdateTexture(texList[i], i == 0);
    }

    /// <summary>
    /// Handles one ImGui 1.92 texture request (create, update, destroy), like ImGui_ImplSDLRenderer3_UpdateTexture.
    /// A texture whose status is not OK must be handled before any draw command that uses it is rendered, or ImGui
    /// asserts ("ImDrawCmd is referring to ImTextureData that wasn't uploaded") and the process dies.
    /// </summary>
    private unsafe void UpdateTexture(ImTextureDataPtr texData, bool isMainFontTexture)
    {
        var status = texData.Status;

        if (status == ImTextureStatus.WantCreate || status == ImTextureStatus.WantUpdates)
        {
            int width = texData.Width;
            int height = texData.Height;
            byte* pixels = (byte*)texData.Pixels;
            nint existing = texData.TexID;

            if (width > 0 && height > 0 && pixels != null)
            {
                // WantUpdates: refresh the existing texture in place. Recreating it every time
                // (the previous path) leaked the old SDL texture.
                if (status == ImTextureStatus.WantUpdates && existing != IntPtr.Zero)
                {
                    SDL.UpdateTexture(existing, IntPtr.Zero, (IntPtr)pixels, width * 4);
                    texData.SetStatus(ImTextureStatus.OK);
                }
                else
                {
                    var surface = SDL.CreateSurfaceFrom(width, height, SDL.PixelFormat.RGBA8888, (IntPtr)pixels, width * 4);
                    Rendering.SdlTextureTracker.TrackSurfaceCreate(surface, "ImGui", width, height);
                    if (surface != IntPtr.Zero)
                    {
                        var texture = SDL.CreateTextureFromSurface(Renderer, surface);
                        Rendering.SdlTextureTracker.TrackCreate(texture, "ImGui", width, height);
                        if (texture != IntPtr.Zero)
                        {
                            SDL.UpdateTexture(texture, IntPtr.Zero, (IntPtr)pixels, width * 4);
                            SDL.SetTextureBlendMode(texture, SDL.BlendMode.Blend);
                            SDL.SetTextureScaleMode(texture, SDL.ScaleMode.Nearest);

                            DestroyTrackedTexture(existing);
                            _textures.Add(texture);
                            texData.SetTexID(texture);
                            texData.SetStatus(ImTextureStatus.OK);
                            if (isMainFontTexture)
                                _fontTexture = texture;
                        }
                        else
                        {
                            Console.WriteLine($"ImGuiSDL3Renderer: could not create a {width}x{height} texture: {SDL.GetError()}");
                        }
                        Rendering.SdlTextureTracker.TrackSurfaceDestroy(surface);
                        SDL.DestroySurface(surface);
                    }
                }
            }
        }
        else if (status == ImTextureStatus.WantDestroy && texData.UnusedFrames > 0)
        {
            var texId = texData.TexID;
            DestroyTrackedTexture(texId);
            texData.SetTexID(IntPtr.Zero);
            texData.SetStatus(ImTextureStatus.Destroyed);
        }
    }

    public void RenderDrawData(ImDrawDataPtr drawData)
    {
        unsafe
        {
            if (drawData.NativePtr == null)
                return;
        }

        // Upload textures requested while this frame was being built, before any draw command refers to them.
        var textures = drawData.Textures;
        for (int t = 0; t < textures.Size; t++)
        {
            if (textures[t].Status != ImTextureStatus.OK)
                UpdateTexture(textures[t], false);
        }

        // Skip if no data to render
        if (drawData.CmdListsCount == 0)
            return;

        // Get display size & framebuffer scale
        Vector2 renderScale = new(
            drawData.FramebufferScale.X,
            drawData.FramebufferScale.Y
        );

        int fbWidth = (int)(drawData.DisplaySize.X * renderScale.X);
        int fbHeight = (int)(drawData.DisplaySize.Y * renderScale.Y);
        if (fbWidth <= 0 || fbHeight <= 0)
            return;

        // Backup SDL renderer state
        BackupSDLRendererState oldState = BackupRendererState();

        // Set up render state
        SetupRenderState();

        // Set render state in platform IO
        ImGuiPlatformIOPtr platformIo = ImGui.GetPlatformIO();
        platformIo.Renderer_RenderState = Renderer;

        Vector2 clipOffset = drawData.DisplayPos;

        // Render command lists
        for (int n = 0; n < drawData.CmdListsCount; n++)
        {
            ImDrawListPtr cmdList = drawData.CmdLists[n];

            for (int cmdIndex = 0; cmdIndex < cmdList.CmdBuffer.Size; cmdIndex++)
            {
                ImDrawCmdPtr cmd = cmdList.CmdBuffer[cmdIndex];

                if (cmd.UserCallback != IntPtr.Zero)
                {
                    // User callback not implemented
                    continue;
                }

                // Apply clipping rectangle
                Vector4 clipRect = cmd.ClipRect;
                SDL.Rect r = CalculateClipRect(clipRect, clipOffset, renderScale, fbWidth, fbHeight);
                SDL.SetRenderClipRect(Renderer, r);

                // Get texture
                nint texId = cmd.GetTexID();

                // Convert ImGui vertices to SDL vertices
                if (!RenderDrawCommand(cmdList, cmd, texId, renderScale))
                {
                    Console.WriteLine($"Failed to render ImGui draw command: {SDL.GetError()}");
                }
            }
        }

        // Reset render state
        platformIo.Renderer_RenderState = IntPtr.Zero;

        // Restore renderer state
        RestoreRendererState(oldState);
    }

    /// <summary>
    /// Draws one draw list made outside ImGui's own windows (an offscreen picture, such as a Hit Replay video frame) to the
    /// renderer's current target, <paramref name="width"/> × <paramref name="height"/>, its coordinates in target pixels. Font atlas
    /// changes asked for since the last frame are uploaded first, so text drawn into the list has its glyphs.
    /// </summary>
    public void RenderDrawList(ImDrawListPtr drawList, int width, int height)
    {
        var texList = ImGui.GetIO().Fonts.TexList;
        for (int i = 0; i < texList.Size; i++)
        {
            if (texList[i].Status != ImTextureStatus.OK)
                UpdateTexture(texList[i], i == 0);
        }
        BackupSDLRendererState oldState = BackupRendererState();
        SetupRenderState();
        for (int cmdIndex = 0; cmdIndex < drawList.CmdBuffer.Size; cmdIndex++)
        {
            ImDrawCmdPtr cmd = drawList.CmdBuffer[cmdIndex];
            if (cmd.UserCallback != IntPtr.Zero)
                continue;
            SDL.SetRenderClipRect(Renderer, CalculateClipRect(cmd.ClipRect, Vector2.Zero, Vector2.One, width, height));
            if (!RenderDrawCommand(drawList, cmd, cmd.GetTexID(), Vector2.One))
                Console.WriteLine($"Failed to render an offscreen ImGui draw command: {SDL.GetError()}");
        }
        RestoreRendererState(oldState);
    }

    // Reused across draw commands and frames (grow only); a fresh pair per command was steady garbage.
    SDL.Vertex[] _vertexScratch = new SDL.Vertex[1024];
    int[] _indexScratch = new int[2048];

    private unsafe bool RenderDrawCommand(ImDrawListPtr drawList, ImDrawCmdPtr cmd, nint texId, Vector2 scale)
    {
        // Get indices and vertices for this command
        int indexOffset = (int)cmd.IdxOffset;
        int vertexOffset = (int)cmd.VtxOffset;
        int elemCount = (int)cmd.ElemCount;
        if (elemCount <= 0)
            return true;

        ushort* idx = (ushort*)drawList.IdxBuffer.Data + indexOffset;
        ImDrawVert* vtx = (ImDrawVert*)drawList.VtxBuffer.Data + vertexOffset;

        // Only convert the vertex range this command's indices touch.
        int minVertexIdx = ushort.MaxValue;
        int maxVertexIdx = 0;
        for (int i = 0; i < elemCount; i++)
        {
            int v = idx[i];
            if (v < minVertexIdx) minVertexIdx = v;
            if (v > maxVertexIdx) maxVertexIdx = v;
        }

        int numVertices = maxVertexIdx - minVertexIdx + 1;
        if (_vertexScratch.Length < numVertices)
            _vertexScratch = new SDL.Vertex[Math.Max(numVertices, _vertexScratch.Length * 2)];
        if (_indexScratch.Length < elemCount)
            _indexScratch = new int[Math.Max(elemCount, _indexScratch.Length * 2)];

        const float inv255 = 1f / 255f;
        for (int i = 0; i < numVertices; i++)
        {
            ImDrawVert* src = vtx + minVertexIdx + i;

            // ImGui packs colour as ABGR (R in the low byte).
            uint col = src->col;
            _vertexScratch[i] = new SDL.Vertex
            {
                Position = new SDL.FPoint { X = src->pos.X, Y = src->pos.Y },
                Color = new SDL.FColor
                {
                    R = (col & 0xFF) * inv255,
                    G = ((col >> 8) & 0xFF) * inv255,
                    B = ((col >> 16) & 0xFF) * inv255,
                    A = ((col >> 24) & 0xFF) * inv255,
                },
                TexCoord = new SDL.FPoint { X = src->uv.X, Y = src->uv.Y }
            };
        }

        // Indices relative to the converted range
        for (int i = 0; i < elemCount; i++)
            _indexScratch[i] = idx[i] - minVertexIdx;

        return SDL.RenderGeometry(
            Renderer,
            texId,
            _vertexScratch,
            numVertices,
            _indexScratch,
            elemCount
        );
    }

    private void SetupRenderState()
    {
        SDL.SetRenderViewport(Renderer, 0);
        SDL.SetRenderClipRect(Renderer, IntPtr.Zero);
        SDL.SetRenderDrawBlendMode(Renderer, SDL.BlendMode.Blend);
    }

    private BackupSDLRendererState BackupRendererState()
    {
        BackupSDLRendererState state = new();
        state.ViewportEnabled = SDL.RenderViewportSet(Renderer);
        state.ClipEnabled = SDL.RenderClipEnabled(Renderer);
        SDL.GetRenderViewport(Renderer, out state.Viewport);
        SDL.GetRenderClipRect(Renderer, out state.ClipRect);
        return state;
    }

    private void RestoreRendererState(BackupSDLRendererState state)
    {
        if(state.ViewportEnabled)
            SDL.SetRenderViewport(Renderer, state.Viewport);
        else
            SDL.SetRenderViewport(Renderer, IntPtr.Zero);
        if(state.ClipEnabled)
            SDL.SetRenderClipRect(Renderer, state.ClipRect);
        else
            SDL.SetRenderClipRect(Renderer, IntPtr.Zero);
    }

    private SDL.Rect CalculateClipRect(Vector4 clipRect, Vector2 clipOffset, Vector2 scale, int fbWidth, int fbHeight)
    {
        Vector2 clipMin = new((clipRect.X - clipOffset.X) * scale.X, (clipRect.Y - clipOffset.Y) * scale.Y);
        Vector2 clipMax = new((clipRect.Z - clipOffset.X) * scale.X, (clipRect.W - clipOffset.Y) * scale.Y);

        // Clamp to framebuffer bounds
        clipMin.X = Math.Max(0, clipMin.X);
        clipMin.Y = Math.Max(0, clipMin.Y);
        clipMax.X = Math.Min(fbWidth, clipMax.X);
        clipMax.Y = Math.Min(fbHeight, clipMax.Y);

        SDL.Rect r = new()
        {
            X = (int)clipMin.X,
            Y = (int)clipMin.Y,
            W = (int)(clipMax.X - clipMin.X),
            H = (int)(clipMax.Y - clipMin.Y)
        };

        return r;
    }

    private bool CreateDeviceObjects()
    {
        //return CreateFontsTexture();
        return true;
    }

    private void DestroyDeviceObjects()
    {
        DestroyFontsTexture();
    }

    private void DestroyFontsTexture()
    {
        foreach (var texture in _textures)
        {
            if (texture != IntPtr.Zero)
            {
                Rendering.SdlTextureTracker.TrackDestroy(texture);
                SDL.DestroyTexture(texture);
            }
        }
        _textures.Clear();
        _fontTexture = IntPtr.Zero;
    }

    void DestroyTrackedTexture(nint texture)
    {
        if (texture == IntPtr.Zero)
            return;
        Rendering.SdlTextureTracker.TrackDestroy(texture);
        SDL.DestroyTexture(texture);
        _textures.Remove(texture);
        if (_fontTexture == texture)
            _fontTexture = IntPtr.Zero;
    }
}