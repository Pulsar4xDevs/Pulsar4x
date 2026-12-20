using System;
using SDL3;

namespace Pulsar4X.Client.Feedback;

/// <summary>
/// Capture the current SDL renderer backbuffer as PNG bytes, using SDL's own PNG writer.
/// Call after the frame has been drawn and before <c>RenderPresent</c>.
/// </summary>
public static class FeedbackWindowCapture
{
    public static unsafe byte[]? CapturePng(IntPtr renderer, out IntPtr thumbnail, out int width, out int height)
    {
        thumbnail = IntPtr.Zero;
        width = 0;
        height = 0;
        if (renderer == IntPtr.Zero)
            return null;
        IntPtr surface = SDL.RenderReadPixels(renderer, null);
        if (surface == IntPtr.Zero)
            return null;
        Rendering.SdlTextureTracker.TrackSurfaceCreate(surface, "FeedbackCapture");
        IntPtr io = IntPtr.Zero;
        bool ok = false;
        try
        {
            thumbnail = SDL.CreateTextureFromSurface(renderer, surface);
            Rendering.SdlTextureTracker.TrackCreate(thumbnail, "FeedbackCapture");
            if (thumbnail != IntPtr.Zero && SDL.GetTextureSize(thumbnail, out float tw, out float th))
            {
                width = (int)tw;
                height = (int)th;
            }

            io = SDL.IOFromDynamicMem();
            if (io == IntPtr.Zero)
                return null;
            if (!SDL.SavePNGIO(surface, io, closeio: false))
                return null;
            long size = SDL.GetIOSize(io);
            if (size <= 0 || size > int.MaxValue)
                return null;
            if (SDL.SeekIO(io, 0, SDL.IOWhence.Set) < 0)
                return null;
            var bytes = new byte[size];
            fixed (byte* p = bytes)
            {
                ulong read = SDL.ReadIO(io, (IntPtr)p, (UIntPtr)size);
                if (read != (ulong)size)
                    return null;
            }
            ok = true;
            return bytes;
        }
        finally
        {
            // On any failure (an early return or an exception) the thumbnail is freed too: the caller gets no PNG, so a
            // preview would show a screenshot that will not be sent, and the texture would leak.
            if (!ok)
            {
                DestroyThumbnail(ref thumbnail);
                width = 0;
                height = 0;
            }
            if (io != IntPtr.Zero)
                SDL.CloseIO(io);
            Rendering.SdlTextureTracker.TrackSurfaceDestroy(surface);
            SDL.DestroySurface(surface);
        }
    }

    public static void DestroyThumbnail(ref IntPtr thumbnail)
    {
        if (thumbnail == IntPtr.Zero)
            return;
        Rendering.SdlTextureTracker.TrackDestroy(thumbnail);
        SDL.DestroyTexture(thumbnail);
        thumbnail = IntPtr.Zero;
    }
}
