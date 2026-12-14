using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace SpaceSignal
{
    internal sealed class BackgroundSurfaceRenderer : IDisposable
    {
        // Only the displayed surface and one working or completed buffer can coexist.
        private const int MaximumBufferPixels = 2000000;

        private readonly Control owner;
        private readonly object gate = new object();
        private Request pending;
        private RenderedFrame ready;
        private RenderedFrame displayed;
        private Bitmap spare;
        private Recording meshRecording;
        private SurfaceMesh mesh;
        private string requestedGpuAdapter;
        private int gpuOptionsVersion;
        private int appliedGpuOptionsVersion = -1;
        private GpuSurfaceRenderer gpu;
        private long generation;
        private bool working;
        private bool disposed;
        private bool disabled;

        public BackgroundSurfaceRenderer(Control owner)
        {
            this.owner = owner;
        }

        public bool TryQueue(Recording recording, SamplePosition position, int channel, ColorPreset palette,
            SurfaceView.Projection projection, SurfaceStyle style, Rectangle bounds, SurfaceDisplayOptions options,
            Action<SamplePosition> present)
        {
            if (!owner.IsHandleCreated || bounds.Width <= 0 || bounds.Height <= 0 ||
                (long)bounds.Width * bounds.Height > MaximumBufferPixels)
                return false;

            lock (gate)
            {
                if (disposed || disabled)
                    return false;

                pending = new Request(generation, recording, position, channel, palette, projection, style, bounds, options,
                    requestedGpuAdapter, gpuOptionsVersion, present);
                StartNext();
                return true;
            }
        }

        public void SetGpuOptions(bool enabled, string adapterId)
        {
            lock (gate)
            {
                requestedGpuAdapter = enabled ? adapterId : null;
                gpuOptionsVersion++;
                ClearFrames();
                if (!working)
                    ReleaseGpu();
            }
        }

        public bool TryDraw(Graphics graphics, SamplePosition position, int channel)
        {
            // Only the UI thread reads or replaces the displayed buffer.
            if (displayed == null || !displayed.Request.Position.Equals(position) || displayed.Request.Channel != channel)
                return false;

            graphics.DrawImageUnscaled(displayed.Image, displayed.Request.Bounds.Location);
            return true;
        }

        public void Cancel()
        {
            lock (gate)
                ClearFrames();
        }

        public void Dispose()
        {
            lock (gate)
            {
                disposed = true;
                ClearFrames();
                if (!working)
                    ReleaseGpu();
            }
        }

        private void ClearFrames()
        {
            generation++;
            pending = null;
            if (ready != null && ready.Image != null)
                ready.Image.Dispose();
            ready = null;
            if (displayed != null)
                displayed.Image.Dispose();
            displayed = null;
            if (spare != null)
                spare.Dispose();
            spare = null;
            if (!working)
                ReleaseMesh();
        }

        private void StartNext()
        {
            if (pending == null || working || ready != null)
                return;

            Request request = pending;
            pending = null;
            Bitmap buffer = spare;
            spare = null;
            working = true;
            ThreadPool.QueueUserWorkItem(state => Render(request, buffer));
        }

        private void Render(Request request, Bitmap buffer)
        {
            try
            {
                if (meshRecording != request.Recording)
                {
                    ReleaseMesh();
                    mesh = new SurfaceMesh(request.Recording);
                    meshRecording = request.Recording;
                }

                if (buffer != null && buffer.Size != request.Bounds.Size)
                {
                    buffer.Dispose();
                    buffer = null;
                }
                if (buffer == null)
                    buffer = new Bitmap(request.Bounds.Width, request.Bounds.Height, PixelFormat.Format32bppPArgb);

                DrawFrame(buffer, request);
            }
            catch (ExternalException)
            {
                DiscardBuffer(ref buffer);
            }
            catch (OutOfMemoryException)
            {
                DiscardBuffer(ref buffer);
            }
            catch (ArgumentException)
            {
                DiscardBuffer(ref buffer);
            }

            RenderedFrame result;
            lock (gate)
            {
                working = false;
                if (disposed || request.Generation != generation)
                {
                    if (pending == null)
                    {
                        DiscardBuffer(ref buffer);
                        ReleaseMesh();
                        if (disposed || appliedGpuOptionsVersion != gpuOptionsVersion)
                            ReleaseGpu();
                    }
                    else
                    {
                        spare = buffer;
                        StartNext();
                    }
                    return;
                }

                result = new RenderedFrame(request, buffer);
                ready = result;
            }

            try
            {
                owner.BeginInvoke((MethodInvoker)(() => Complete(result)));
            }
            catch (InvalidOperationException)
            {
                // The control handle can disappear between drawing and dispatch.
                lock (gate)
                {
                    if (ready == result)
                    {
                        if (ready.Image != null)
                            ready.Image.Dispose();
                        ready = null;
                        pending = null;
                        ReleaseMesh();
                    }
                }
            }
        }

        private void DrawFrame(Bitmap buffer, Request request)
        {
            // Only the worker uses this Direct3D context. Pixel readback can block on the GPU.
            if (appliedGpuOptionsVersion != request.GpuOptionsVersion)
            {
                ReleaseGpu();
                appliedGpuOptionsVersion = request.GpuOptionsVersion;
                if (request.GpuAdapter != null)
                    gpu = GpuSurfaceRenderer.TryCreate(request.GpuAdapter);
            }

            bool rendered = false;
            if (gpu != null)
            {
                try
                {
                    rendered = mesh.QueueGpu(gpu, request.Position, request.Channel, request.Palette, request.Projection,
                        request.Style, request.Bounds, request.Options) && gpu.TryDrawFrame(buffer);
                }
                catch (OutOfMemoryException) { }

                if (!rendered)
                    ReleaseGpu();
                else if (!mesh.UsesMountainSurface(request.Style) || !request.Options.ShowVertices)
                    return;
            }

            using (Graphics graphics = Graphics.FromImage(buffer))
            {
                Theme.Prepare(graphics);
                graphics.TranslateTransform(-request.Bounds.X, -request.Bounds.Y);
                if (rendered)
                    mesh.DrawVertices(graphics, request.Position, request.Channel, request.Palette, request.Projection,
                        request.Style, request.Options);
                else
                {
                    graphics.Clear(Color.Transparent);
                    mesh.Draw(graphics, request.Position, request.Channel, request.Palette, request.Projection,
                        request.Style, request.Bounds, request.Options);
                }
            }
        }

        private void Complete(RenderedFrame result)
        {
            lock (gate)
            {
                if (ready != result)
                    return;
                ready = null;

                if (result.Image == null)
                {
                    disabled = true;
                    ClearFrames();
                }
                else
                {
                    if (displayed != null)
                        spare = displayed.Image;
                    displayed = result;
                    StartNext();
                }
            }

            // A completed frame can be presented even if a newer request is pending. This keeps
            // playback progressing when drawing takes longer than one refresh interval.
            result.Request.Present(result.Request.Position);
        }

        private void ReleaseMesh()
        {
            if (mesh != null)
                mesh.Dispose();
            mesh = null;
            meshRecording = null;
        }

        private void ReleaseGpu()
        {
            if (gpu != null)
            {
                gpu.Dispose();
                gpu = null;
            }
        }

        private static void DiscardBuffer(ref Bitmap buffer)
        {
            if (buffer != null)
                buffer.Dispose();
            buffer = null;
        }

        private sealed class Request
        {
            public readonly long Generation;
            public readonly Recording Recording;
            public readonly SamplePosition Position;
            public readonly int Channel;
            public readonly ColorPreset Palette;
            public readonly SurfaceView.Projection Projection;
            public readonly SurfaceStyle Style;
            public readonly Rectangle Bounds;
            public readonly SurfaceDisplayOptions Options;
            public readonly string GpuAdapter;
            public readonly int GpuOptionsVersion;
            public readonly Action<SamplePosition> Present;

            public Request(long generation, Recording recording, SamplePosition position, int channel, ColorPreset palette,
                SurfaceView.Projection projection, SurfaceStyle style, Rectangle bounds, SurfaceDisplayOptions options,
                string gpuAdapter, int gpuOptionsVersion, Action<SamplePosition> present)
            {
                Generation = generation;
                Recording = recording;
                Position = position;
                Channel = channel;
                Palette = palette;
                Projection = projection;
                Style = style;
                Bounds = bounds;
                Options = options;
                GpuAdapter = gpuAdapter;
                GpuOptionsVersion = gpuOptionsVersion;
                Present = present;
            }
        }

        private sealed class RenderedFrame
        {
            public readonly Request Request;
            public readonly Bitmap Image;

            public RenderedFrame(Request request, Bitmap image)
            {
                Request = request;
                Image = image;
            }
        }
    }
}
