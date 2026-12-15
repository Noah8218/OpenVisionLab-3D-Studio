using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenVisionLab.ThreeD.Viewer.Rendering;
using SharpGL;
using SharpGL.WPF;

namespace OpenVisionLab.ThreeD.Verification.Viewer;

/// <summary>Compare the actual WPF pixels produced from a manual FBO, without displaying a window.</summary>
internal static class FramePresenterVerification
{
    public static bool Verify(string reportPath, out string summary)
    {
        var log = new List<string>();
        var lifetime = new SharpGlRenderContextLifetime();
        void Check(string name, bool ok) => log.Add($"{(ok ? "PASS" : "FAIL")} | {name}");
        try
        {
            var result = VerificationStaOperation.Run(
                () => new OpenGLControl { RenderTrigger = RenderTrigger.Manual, RenderContextType = RenderContextType.FBO, DrawFPS = false },
                (viewport, token) =>
                {
                    VerifyFrames(viewport, Check, token);
                    return Task.CompletedTask;
                },
                lifetime.Dispose, CancellationToken.None, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(10));
            Check("FBO cleanup", lifetime.DisposeSucceeded && lifetime.DisposeAttempts == 1 && lifetime.DisposeFailures == 0);
            Check("STA cleanup", result.CleanupCompleted && result.ThreadExited && result.PendingBodyTasks == 0);
        }
        catch (Exception ex) { log.Add($"FAIL | {ex}"); }
        int passed = log.Count(line => line.StartsWith("PASS", StringComparison.Ordinal));
        summary = $"FramePresenter | {passed}/{log.Count} passed";
        var path = Path.GetFullPath(reportPath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllLines(path, log.Append(summary));
        return passed > 0 && passed == log.Count;
    }

    private static void VerifyFrames(OpenGLControl viewport, Action<string, bool> check, CancellationToken token)
    {
        viewport.ApplyTemplate();
        viewport.Measure(new Size(301, 203));
        viewport.Arrange(new Rect(0, 0, 301, 203));
        viewport.UpdateLayout();
        var image = (Image)viewport.Content;
        int draws = 0, phase = 0;
        int width = 0, height = 0;
        void Draw(object sender, OpenGLRoutedEventArgs args)
        {
            draws++;
            var gl = args.OpenGL;
            gl.ClearColor(1f, 0f, 0f, 1f);
            gl.Clear(OpenGL.GL_COLOR_BUFFER_BIT);
            gl.Enable(OpenGL.GL_SCISSOR_TEST);
            gl.Scissor(0, 0, width - 1, height / 3);
            gl.ClearColor(0f, phase == 0 ? 1f : 0f, phase == 0 ? 0f : 1f, 1f);
            gl.Clear(OpenGL.GL_COLOR_BUFFER_BIT);
            gl.Disable(OpenGL.GL_SCISSOR_TEST);
        }

        byte[] Read()
        {
            var bitmap = (BitmapSource)image.Source;
            if (bitmap.PixelWidth != width || bitmap.PixelHeight != height)
                throw new InvalidDataException($"Expected {width}x{height}, got {bitmap.PixelWidth}x{bitmap.PixelHeight}.");
            var rgb = new FormatConvertedBitmap(bitmap, PixelFormats.Rgb24, null, 0);
            var pixels = new byte[width * height * 3];
            rgb.CopyPixels(pixels, width * 3, 0);
            return pixels;
        }

        viewport.OpenGLDraw += Draw;
        try
        {
            string[] expectedPhases = ["draw", "blit", "prepare", "lock", "copy", "publish"];
            var phases = new List<(string Phase, long Started, long Finished)>();
            void Record(string name, long started, long finished) => phases.Add((name, started, finished));

            foreach (var size in new[] { (301, 203), (640, 360), (117, 239), (301, 203) })
            {
                token.ThrowIfCancellationRequested();
                (width, height) = size;
                viewport.OpenGL.MakeCurrent();
                viewport.OpenGL.SetDimensions(width, height);
                phase = 0;
                viewport.DoRender();
                var original = Read();
                phase = 1;
                viewport.DoRender();
                var changed = Read();
                check($"{size} asymmetric baseline", original[0] == 255 && original[^5] == 255
                    && original[^3] == 255 && !original.SequenceEqual(changed));

                int prior = draws;
                phase = 0;
                SharpGlFramePresenter.Render(viewport);
                check($"{size} RGB and orientation", original.SequenceEqual(Read()));
                var firstImage = image.Source;
                phase = 1;
                SharpGlFramePresenter.Render(viewport);
                var withoutTiming = Read();
                check($"{size} redraw changes pixels", changed.SequenceEqual(withoutTiming));
                check($"{size} buffer reused", ReferenceEquals(firstImage, image.Source));
                check($"{size} one routed draw per render with timing disabled", draws == prior + 2);

                prior = draws;
                phases.Clear();
                SharpGlFramePresenter.Render(viewport, Record);
                check($"{size} timing preserves pixels and buffer", withoutTiming.SequenceEqual(Read())
                    && ReferenceEquals(firstImage, image.Source));
                check($"{size} one routed draw per render with timing enabled", draws == prior + 1);
                check($"{size} contiguous monotonic timing phases", phases.Select(entry => entry.Phase).SequenceEqual(expectedPhases)
                    && phases.All(entry => entry.Started > 0 && entry.Started <= entry.Finished)
                    && phases.Skip(1).Select(entry => entry.Started).SequenceEqual(phases.SkipLast(1).Select(entry => entry.Finished)));
            }
        }
        finally { viewport.OpenGLDraw -= Draw; }
    }
}
