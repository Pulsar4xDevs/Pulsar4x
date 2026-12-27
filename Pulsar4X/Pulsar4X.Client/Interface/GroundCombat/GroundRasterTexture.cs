using System;
using System.Numerics;
using System.Runtime.InteropServices;
using ImGuiNET;
using Pulsar4X.Client.Interface.Widgets;
using Pulsar4X.Client.Rendering;
using SDL3;

namespace Pulsar4X.Client;

/// <summary>The picture of a <see cref="GroundRaster3D"/> as a texture, for a window to show.</summary>
internal sealed class GroundRasterTexture : IDisposable
{
    readonly string _name;
    IntPtr _texture;
    (int Width, int Height) _size;

    /// <param name="name">What it is called where textures are counted.</param>
    public GroundRasterTexture(string name) => _name = name;

    public void Upload(GroundRaster3D picture)
    {
        if (_size != (picture.Width, picture.Height))
        {
            Dispose();
            _texture = SDL.CreateTexture(SDL3Window.MainRenderer, SDL.PixelFormat.ABGR8888, SDL.TextureAccess.Streaming, picture.Width, picture.Height);
            if (_texture == IntPtr.Zero)
                return;
            SdlTextureTracker.TrackCreate(_texture, _name, picture.Width, picture.Height);
            SDL.SetTextureBlendMode(_texture, SDL.BlendMode.None);
            _size = (picture.Width, picture.Height);
        }
        var pixels = GCHandle.Alloc(picture.Pixels, GCHandleType.Pinned);
        try
        {
            Textures.UpdateTexture(_texture, pixels.AddrOfPinnedObject(), picture.Width * 4);
        }
        finally
        {
            pixels.Free();
        }
    }

    public void Draw(ImDrawListPtr dl, Vector2 origin)
    {
        if (_texture != IntPtr.Zero)
            dl.AddImage(_texture.ToTextureRef(), origin, origin + new Vector2(_size.Width, _size.Height));
    }

    public void Dispose()
    {
        if (_texture != IntPtr.Zero)
            Textures.DeleteTexture(_texture);
        _texture = IntPtr.Zero;
        _size = default;
    }
}
