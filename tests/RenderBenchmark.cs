using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Windows.Forms;

namespace SpaceSignal
{
    // Compile alongside the production sources. No visible window or settings file is needed.
    internal static class RenderBenchmark
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly ColorPreset Palette = Array.Find(ColorPreset.All, p => p.Name == "Inferno");
        private static int iterations;

        [STAThread]
        private static void Main(string[] args)
        {
            Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Recording data = Recording.LoadFile(args[0]);
            if (data.Count < 2 || data.Channels.Length < 2)
                throw new ArgumentException("Select a multichannel recording with at least two frames.");
            iterations = int.Parse(args[1]);
            Console.WriteLine("{0}x{1} channels, {2} timed frames after warmup", data.Columns, data.Rows, iterations);
            using (GpuSurfaceRenderer gpu = GpuSurfaceRenderer.TryCreate(""))
            {
                Console.WriteLine("Device: " + (gpu == null ? "CPU only" : gpu.AdapterName));
                foreach (Size size in new[] { new Size(760, 600), new Size(1600, 900) })
                {
                    Console.WriteLine(size);
                    Paint(data, size, new HeatView(), false);
                    Paint(data, new Size(size.Width, 180), new WaveformView(), false);
                    if (gpu != null)
                    {
                        var projection = new SurfaceView.Projection(new Rectangle(60, 60, size.Width - 120,
                            size.Height - 120), data, data.Scale, 35, 29, 1, 0, 0);
                        var options = new SurfaceDisplayOptions(false, false, true, true, false, true);
                        using (var mesh = new SurfaceMesh(data))
                            Measure("GPU mesh submission", data, p => {
                                if (!mesh.QueueGpu(gpu, p, 0, Palette, projection, SurfaceStyle.Mountain,
                                    projection.MeshBounds(new Rectangle(Point.Empty, size)), options))
                                    throw new Exception("GPU submission failed");
                            });
                        Paint(data, size, new SurfaceView(), true);
                    }
                    Paint(data, size, new SurfaceView(), false);
                }
            }
        }

        private static void Paint(Recording data, Size size, SignalCanvas canvas, bool gpu)
        {
            using (canvas)
            using (var image = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb))
            using (var graphics = Graphics.FromImage(image))
            using (var e = new PaintEventArgs(graphics, new Rectangle(Point.Empty, size)))
            {
                canvas.Size = size;
                canvas.SetPalette(Palette);
                var surface = canvas as SurfaceView;
                if (surface != null)
                {
                    surface.SetRenderStyle(SurfaceStyle.Mountain);
                    surface.SetDisplayOptions(false, false, true, true, true);
                    surface.SetPlaybackQuality(false, 400);
                    surface.SetGpuOptions(gpu, "");
                    surface.ResetPlaybackRendering(true);
                }
                else if (canvas is HeatView)
                {
                    ((HeatView)canvas).SetCompactTiles(true);
                    ((HeatView)canvas).SetSkipEmptyChannels(true);
                }
                canvas.CreateControl();
                var paint = (Action<PaintEventArgs>)Delegate.CreateDelegate(typeof(Action<PaintEventArgs>),
                    canvas, canvas.GetType().GetMethod("OnPaint", Private));
                canvas.ShowFrame(data, 0, 0);
                paint(e);
                bool complete = false;
                Action<SamplePosition> present = p => {
                    canvas.ShowFrame(data, p, 0);
                    complete = true;
                };
                string label = surface != null ? (gpu ? "GPU mountain" : "CPU mountain") :
                    canvas is HeatView ? "Heat" : "Waveform (180 px)";
                Measure(label, data, p => {
                    if (surface == null)
                        canvas.ShowFrame(data, p, 0);
                    else
                    {
                        complete = false;
                        if (!surface.TryQueuePlaybackFrame(p, 0, present))
                            throw new Exception("Background frame not queued");
                        long start = Stopwatch.GetTimestamp();
                        while (!complete)
                        {
                            Application.DoEvents();
                            Thread.Yield();
                            if (Stopwatch.GetTimestamp() - start > Stopwatch.Frequency * 10)
                                throw new TimeoutException();
                        }
                    }
                    paint(e);
                });
                if (gpu)
                {
                    object worker = typeof(SurfaceView).GetField("backgroundRenderer", Private).GetValue(canvas);
                    if (worker.GetType().GetField("gpu", Private).GetValue(worker) == null)
                        throw new Exception("GPU fell back to CPU");
                }
                graphics.Flush();
                var pixels = image.LockBits(e.ClipRectangle, ImageLockMode.ReadOnly, image.PixelFormat);
                try
                {
                    byte[] bytes = new byte[pixels.Stride * size.Height];
                    System.Runtime.InteropServices.Marshal.Copy(pixels.Scan0, bytes, 0, bytes.Length);
                    using (SHA256 sha = SHA256.Create())
                        Console.WriteLine("  last frame " + BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", ""));
                }
                finally { image.UnlockBits(pixels); }
            }
        }

        private static void Measure(string name, Recording data, Action<SamplePosition> draw)
        {
            double[] times = new double[iterations];
            for (int i = -12; i < iterations; i++)
            {
                var p = new SamplePosition((i + 12) % (data.Count - 1), 0.375);
                long start = Stopwatch.GetTimestamp();
                draw(p);
                if (i >= 0)
                    times[i] = (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
            }
            Array.Sort(times);
            Console.WriteLine("{0,-20} median {1,7:F3} ms   p95 {2,7:F3} ms", name,
                times[times.Length / 2], times[(int)Math.Ceiling(times.Length * 0.95) - 1]);
        }
    }
}
