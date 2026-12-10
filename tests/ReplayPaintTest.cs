using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static class ReplayPaintTest
{
    private const BindingFlags PrivateInstance = BindingFlags.NonPublic | BindingFlags.Instance;
    private const uint PaintEntireWindow = 0x0001 | 0x0004 | 0x0080 | 0x0100;
    // A second paint can slightly darken the antialiased button corners.
    private const int ColorTolerance = 20;

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Assembly app = Assembly.LoadFrom(args[0]);
            MethodInfo load = app.GetType("SpaceSignal.Recording").GetMethod("LoadFile");
            object recording = load.Invoke(null, new object[] { args[1], null });
            int result = 0;
            using (var window = (Form)Activator.CreateInstance(app.GetType("SpaceSignal.Dashboard"), recording))
            {
                Rectangle desktop = Screen.PrimaryScreen.WorkingArea;
                window.StartPosition = FormStartPosition.Manual;
                window.Bounds = new Rectangle(desktop.Left + 12, desktop.Top + 12,
                    Math.Min(desktop.Width - 28, 1260), Math.Min(desktop.Height - 40, 810));
                window.ShowInTaskbar = false;
                window.TopMost = true;
                window.Shown += async (sender, eventArgs) =>
                {
                    try { await CheckDuringPlayback(window, args[2] == "1"); }
                    catch (Exception ex)
                    {
                        Console.Error.WriteLine(ex.Message);
                        result = 1;
                    }
                    finally { window.Close(); }
                };
                Application.Run(window);
            }
            return result;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.GetBaseException().Message);
            return 1;
        }
    }

    private static async Task CheckDuringPlayback(Form window, bool requestedGpu)
    {
        Control heat = ReadField<Control>(window, "heat");
        Control surface = ReadField<Control>(window, "surface");
        Control metadata = ReadField<Control>(window, "metadata");
        Control settings = ReadField<Control>(window, "settingsButton");
        Control rotate = ReadField<Control>(window, "heatRotateButton");
        var toggle = ReadField<Button>(window, "topBarButton");
        object clock = ReadField<object>(window, "clock");
        Rectangle settingsBounds = settings.Bounds;

        await Task.Delay(100);
        CheckHit(heat);
        ReadField<Button>(window, "playButton").PerformClick();
        await Task.Delay(120);
        double offset = ReadProperty<double>(clock, "Offset");
        int previousTop = heat.Top;
        for (int step = 0; step < 16; step++)
        {
            toggle.PerformClick();
            if (previousTop == heat.Top || heat.Top != surface.Top ||
                metadata.Visible == ReadField<bool>(window, "topBarCollapsed") ||
                !settings.Visible || settings.Bounds != settingsBounds || !ReadProperty<bool>(clock, "IsPlaying"))
                throw new InvalidOperationException("Incorrect layout or playback after top-bar toggle " + (step + 1));
            CheckHit(heat);
            CheckHit(surface);
            previousTop = heat.Top;

            int regionTop = metadata.Top - 10;
            var region = new Rectangle(0, regionTop, window.ClientSize.Width, heat.Top + 35 - regionTop);
            // Only the heatmap readout changes during a frame. Keep the rest of both headers in the comparison.
            var readout = Rectangle.FromLTRB(heat.Left + 104, heat.Top - regionTop,
                heat.Left + rotate.Left, heat.Top - regionTop + 35);
            using (Bitmap immediate = Capture(window, region))
            {
                await Task.Delay(14 + step % 4 * 7);
                using (Bitmap delayed = Capture(window, region))
                {
                    if (!RedrawWindow(window.Handle, IntPtr.Zero, IntPtr.Zero, PaintEntireWindow))
                        throw new InvalidOperationException("Could not repaint the comparison window.");
                    using (Bitmap fresh = Capture(window, region))
                    {
                        int earlyPixels = DifferentPixels(immediate, fresh, readout);
                        int latePixels = DifferentPixels(delayed, fresh, readout);
                        if (earlyPixels != 0 || latePixels != 0)
                            throw new InvalidOperationException(string.Format(
                                "Toggle {0}: {1} stale pixels immediately, {2} after waiting.",
                                step + 1, earlyPixels, latePixels));
                    }
                }
            }
        }

        if (ReadProperty<double>(clock, "Offset") == offset)
            throw new InvalidOperationException("The playback position did not advance.");
        bool gpu = ReadField<object>(surface, "gpuRenderer") != null;
        Console.WriteLine("16 playback toggles passed. Renderer: " +
            (gpu ? "GPU" : requestedGpu ? "CPU fallback because GPU is unavailable" : "CPU") + ".");
    }

    private static void CheckHit(Control chart)
    {
        if (WindowFromPoint(chart.PointToScreen(new Point(25, 17))) != chart.Handle)
            throw new InvalidOperationException("The test chart is obscured or its native hit bounds are incorrect.");
    }

    private static Bitmap Capture(Form window, Rectangle region)
    {
        if (DwmFlush() < 0)
            throw new InvalidOperationException("Desktop composition is unavailable.");
        var image = new Bitmap(region.Width, region.Height);
        using (Graphics g = Graphics.FromImage(image))
            g.CopyFromScreen(window.PointToScreen(region.Location), Point.Empty, region.Size);
        return image;
    }

    private static unsafe int DifferentPixels(Bitmap left, Bitmap right, Rectangle ignored)
    {
        var bounds = new Rectangle(Point.Empty, left.Size);
        BitmapData first = left.LockBits(bounds, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        BitmapData second = right.LockBits(bounds, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            int different = 0;
            for (int y = 0; y < bounds.Height; y++)
            {
                byte* a = (byte*)first.Scan0 + y * first.Stride;
                byte* b = (byte*)second.Scan0 + y * second.Stride;
                for (int x = 0; x < bounds.Width; x++, a += 4, b += 4)
                {
                    if (!ignored.Contains(x, y) &&
                        (Math.Abs(a[0] - b[0]) > ColorTolerance || Math.Abs(a[1] - b[1]) > ColorTolerance ||
                        Math.Abs(a[2] - b[2]) > ColorTolerance))
                        different++;
                }
            }
            return different;
        }
        finally
        {
            right.UnlockBits(second);
            left.UnlockBits(first);
        }
    }

    private static T ReadField<T>(object instance, string name)
    {
        return (T)instance.GetType().GetField(name, PrivateInstance).GetValue(instance);
    }

    private static T ReadProperty<T>(object instance, string name)
    {
        return (T)instance.GetType().GetProperty(name).GetValue(instance, null);
    }

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmFlush();

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RedrawWindow(IntPtr window, IntPtr rectangle, IntPtr region, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr WindowFromPoint(Point point);
}
