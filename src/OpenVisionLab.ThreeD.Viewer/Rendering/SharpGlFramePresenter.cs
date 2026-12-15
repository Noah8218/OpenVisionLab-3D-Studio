using System.Buffers;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SharpGL.RenderContextProviders;
using SharpGL.WPF;

namespace OpenVisionLab.ThreeD.Viewer.Rendering;

/// <summary>Present the Viewer FBO without converting a new HBITMAP for every redraw.</summary>
internal static class SharpGlFramePresenter
{
    private static readonly RoutedEvent? DrawEvent = EventManager.GetRoutedEventsForOwner(typeof(OpenGLControl))
        ?.FirstOrDefault(e => e.Name == nameof(OpenGLControl.OpenGLDraw));

    public static void Render(OpenGLControl viewport, Action<string, long, long>? record = null)
    {
        long Timestamp() => record is null ? 0 : Stopwatch.GetTimestamp();

        var gl = viewport.OpenGL;
        if (DrawEvent is null || viewport.DrawFPS || viewport.Content is not Image image
            || gl.RenderContextProvider is not FBORenderContextProvider { BitDepth: 32 } provider
            || provider.RenderContextHandle == IntPtr.Zero || provider.InternalDIBSection is not { } dib
            || dib.Bits == IntPtr.Zero || dib.HBitmap == IntPtr.Zero
            || dib.Width <= 0 || dib.Height <= 0 || dib.Width != provider.Width || dib.Height != provider.Height)
        {
            long fallbackStarted = Timestamp();
            viewport.DoRender();
            record?.Invoke("fallback", fallbackStarted, Timestamp());
            return;
        }

        long drawStarted = Timestamp();
        gl.MakeCurrent();
        viewport.RaiseEvent(new OpenGLRoutedEventArgs(DrawEvent, gl));
        long blitStarted = Timestamp();
        if (!ReferenceEquals(gl.RenderContextProvider, provider) || provider.RenderContextHandle == IntPtr.Zero)
        {
            record?.Invoke("draw", drawStarted, blitStarted);
            return;
        }
        gl.MakeCurrent();
        gl.Blit(IntPtr.Zero);
        long prepareStarted = Timestamp();

        // The draw event can re-enter layout. Do not reuse a pointer captured before it.
        if (!ReferenceEquals(dib, provider.InternalDIBSection) || dib.Bits == IntPtr.Zero
            || dib.Width != provider.Width || dib.Height != provider.Height)
        {
            record?.Invoke("draw", drawStarted, blitStarted);
            record?.Invoke("blit", blitStarted, prepareStarted);
            return;
        }
        int width = dib.Width, height = dib.Height;
        int stride = checked(width * 4);
        int lastRow = checked((height - 1) * stride);
        if (image.Source is not WriteableBitmap { IsFrozen: false } target || target.Format != PixelFormats.Bgr32
            || target.PixelWidth != width || target.PixelHeight != height)
            target = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr32, null);

        // SharpGL's 32-bit DIB is bottom-up. Preserve the native grid and ignore the unused alpha byte.
        var row = ArrayPool<byte>.Shared.Rent(stride);
        long lockStarted = Timestamp();
        long copyStarted;
        long publishStarted;
        try
        {
            target.Lock();
            try
            {
                copyStarted = Timestamp();
                var first = dib.Bits + lastRow;
                var destination = target.BackBuffer;
                for (int y = 0; y < height; y++)
                {
                    Marshal.Copy(first - y * stride, row, 0, stride);
                    Marshal.Copy(row, 0, destination + y * target.BackBufferStride, stride);
                }
                target.AddDirtyRect(new Int32Rect(0, 0, width, height));
                publishStarted = Timestamp();
            }
            finally { target.Unlock(); }
        }
        finally { ArrayPool<byte>.Shared.Return(row); }
        if (!ReferenceEquals(image.Source, target)) image.Source = target;
        if (record is null) return;

        long published = Timestamp();
        record("draw", drawStarted, blitStarted);
        record("blit", blitStarted, prepareStarted);
        record("prepare", prepareStarted, lockStarted);
        record("lock", lockStarted, copyStarted);
        record("copy", copyStarted, publishStarted);
        record("publish", publishStarted, published);
    }
}
