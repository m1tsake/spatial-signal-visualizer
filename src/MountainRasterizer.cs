using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace SpaceSignal
{
    internal sealed class MountainRasterizer : IDisposable
    {
        private const int MaximumPixels = 1600000;
        private const int SupersamplingPixels = 240000;
        private const double PlaybackRasterScale = 0.75;
        private const int PaletteSteps = 1024;
        private const int ParallelPixels = 320000;
        private static readonly int WorkerCount = Math.Max(1, Math.Min(4, Environment.ProcessorCount - 1));
        // On dense, steep surfaces many triangles cover the same pixels. Reserve
        // extra workers for those frames, leaving capacity for the UI and other apps.
        private static readonly int DenseWorkerCount = Math.Max(WorkerCount, Math.Min(10, Environment.ProcessorCount / 2));
        private readonly int[] colorTable = new int[PaletteSteps + 1];
        private readonly int[] sideColorTable = new int[PaletteSteps + 1];
        private readonly int[] contourColors = new int[ContourLines.Divisions];
        private readonly ParallelOptions parallelOptions = new ParallelOptions { MaxDegreeOfParallelism = WorkerCount };
        private readonly List<int>[] bands = new List<int>[Math.Max(WorkerCount * 4, DenseWorkerCount * 2)];
        private Triangle[] triangles;
        private int triangleCount;
        private bool batchTriangles;
        private bool reverseOrder;
        private int bandHeight;
        private int firstRow;
        private int lastRow;
        private long candidatePixels;
        private bool showContours;
        private bool playbackPerformance;
        private ColorPreset currentPalette;
        private Rectangle bounds;
        private Bitmap image;
        private int[] pixels;
        private float[] depth;
        private int width;
        private int height;
        private float scaleX;
        private float scaleY;

        public void Begin(Rectangle bounds, ColorPreset palette, bool showContours, bool playbackPerformance)
        {
            this.bounds = bounds;
            this.showContours = showContours;
            this.playbackPerformance = playbackPerformance;
            long viewportPixels = (long)bounds.Width * bounds.Height;
            double resolution = Math.Min(1.0, Math.Sqrt(MaximumPixels / (double)viewportPixels));
            if (playbackPerformance)
                resolution *= PlaybackRasterScale;
            else if (viewportPixels <= SupersamplingPixels)
                resolution = 2;
            int targetWidth = Math.Max(1, (int)(bounds.Width * resolution));
            int targetHeight = Math.Max(1, (int)(bounds.Height * resolution));
            if (image == null || width != targetWidth || height != targetHeight)
            {
                var replacement = new Bitmap(targetWidth, targetHeight, PixelFormat.Format32bppPArgb);
                DisposeImage();
                image = replacement;
                width = targetWidth;
                height = targetHeight;
            }
            scaleX = width / (float)bounds.Width;
            scaleY = height / (float)bounds.Height;

            int count = width * height;
            batchTriangles = WorkerCount > 1 && count >= ParallelPixels;
            reverseOrder = false;
            ClearTriangles();
            if (pixels == null || pixels.Length < count)
            {
                var newPixels = new int[count];
                var newDepth = new float[count];
                pixels = newPixels;
                depth = newDepth;
            }
            else
            {
                Array.Clear(pixels, 0, count);
            }

            if (currentPalette != palette)
            {
                for (int index = 0; index < colorTable.Length; index++)
                {
                    Color color = palette.At(index / (double)PaletteSteps);
                    colorTable[index] = color.ToArgb();
                    sideColorTable[index] = Theme.Mix(color, Color.Black, 0.25).ToArgb();
                }
                for (int i = 1; i < contourColors.Length; i++)
                    contourColors[i] = ContourLines.Ink(palette.At(i / (double)ContourLines.Divisions)).ToArgb();
                currentPalette = palette;
            }
        }

        public Vertex Project(PointF point, double depth, double value, bool border)
        {
            return new Vertex((point.X - bounds.X) * scaleX, (point.Y - bounds.Y) * scaleY, (float)depth, value, border);
        }

        public void Fill(Vertex a, Vertex b, Vertex c, bool side)
        {
            double bx = b.X - a.X;
            double by = b.Y - a.Y;
            double cx = c.X - a.X;
            double cy = c.Y - a.Y;
            double area = bx * cy - by * cx;
            if (Math.Abs(area) < 0.00001)
                return;

            int left = Math.Max(0, (int)Math.Ceiling(Math.Min(a.X, Math.Min(b.X, c.X)) - 0.5));
            int right = Math.Min(width - 1, (int)Math.Floor(Math.Max(a.X, Math.Max(b.X, c.X)) - 0.5));
            int top = Math.Max(0, (int)Math.Ceiling(Math.Min(a.Y, Math.Min(b.Y, c.Y)) - 0.5));
            int bottom = Math.Min(height - 1, (int)Math.Floor(Math.Max(a.Y, Math.Max(b.Y, c.Y)) - 0.5));
            if (left > right || top > bottom)
                return;

            if (!batchTriangles)
            {
                FillRows(a, b, c, bx, by, cx, cy, area, left, right, top, bottom, side);
                return;
            }

            if (triangles == null)
                triangles = new Triangle[256];
            else if (triangleCount == triangles.Length)
                Array.Resize(ref triangles, triangles.Length * 2);

            triangles[triangleCount++] = new Triangle(a, b, c, area, left, right, top, bottom, side);
            candidatePixels += (long)(right - left + 1) * (bottom - top + 1);
            firstRow = Math.Min(firstRow, top);
            lastRow = Math.Max(lastRow, bottom);
        }

        private void ClearTriangles()
        {
            triangleCount = 0;
            candidatePixels = 0;
            firstRow = height;
            lastRow = -1;
        }

        private void RasterizeTriangles(bool nearRowsLast)
        {
            int rowCount = lastRow - firstRow + 1;
            if (candidatePixels < ParallelPixels || rowCount < WorkerCount)
            {
                for (int index = 0; index < triangleCount; index++)
                    FillRows(ref triangles[index], firstRow, lastRow);
                return;
            }

            bool dense = candidatePixels >= 4000000;
            parallelOptions.MaxDegreeOfParallelism = dense ? DenseWorkerCount : WorkerCount;
            int bandLimit = dense ? bands.Length : WorkerCount * 4;
            bandHeight = (rowCount + bandLimit - 1) / bandLimit;
            int bandCount = (rowCount + bandHeight - 1) / bandHeight;
            for (int band = 0; band < bandCount; band++)
            {
                if (bands[band] == null)
                    bands[band] = new List<int>();
                else
                    bands[band].Clear();
            }
            // Cells are submitted in increasing row order. Visit near rows first
            // so the depth test can reject hidden samples before shading them.
            reverseOrder = nearRowsLast;
            for (int i = 0; i < triangleCount; i++)
            {
                int index = reverseOrder ? triangleCount - 1 - i : i;
                int first = (triangles[index].Top - firstRow) / bandHeight;
                int last = (triangles[index].Bottom - firstRow) / bandHeight;
                for (int band = first; band <= last; band++)
                    bands[band].Add(index);
            }

            // Each worker owns whole rows and sees the same triangle order.
            Parallel.For(0, bandCount, parallelOptions, DrawBand);
        }

        private void DrawBand(int band)
        {
            int top = firstRow + band * bandHeight;
            int bottom = top + bandHeight - 1;
            List<int> indices = bands[band];
            for (int index = 0; index < indices.Count; index++)
                FillRows(ref triangles[indices[index]], top, bottom);
        }

        private void FillRows(ref Triangle triangle, int top, int bottom)
        {
            Vertex a = triangle.A;
            Vertex b = triangle.B;
            Vertex c = triangle.C;
            FillRows(a, b, c, b.X - a.X, b.Y - a.Y, c.X - a.X, c.Y - a.Y, triangle.Area,
                triangle.Left, triangle.Right, Math.Max(top, triangle.Top), Math.Min(bottom, triangle.Bottom), triangle.Side);
        }

        private void FillRows(Vertex a, Vertex b, Vertex c, double bx, double by, double cx, double cy,
            double area, int left, int right, int top, int bottom, bool side)
        {
            int[] paintColors = side ? sideColorTable : colorTable;
            double uStep = cy / area;
            double vStep = -by / area;
            double uRow = -cx / area;
            double vRow = bx / area;
            double xOffset = left + 0.5 - a.X;
            double depthU = b.Depth - a.Depth;
            double depthV = c.Depth - a.Depth;
            double valueU = b.Value - a.Value;
            double valueV = c.Value - a.Value;
            double contourHalfWidth = 0;
            int firstLevel = 1;
            int lastLevel = ContourLines.Divisions - 1;
            if (showContours)
            {
                double low = Math.Min(a.Value, Math.Min(b.Value, c.Value));
                double high = Math.Max(a.Value, Math.Max(b.Value, c.Value));
                // A contour stroke has thickness even where a triangle only touches the baseline at one vertex.
                double borderLevel = ContourLines.BorderLevel(a.Value, a.Border, b.Value, b.Border, c.Value, c.Border);
                ContourLines.Levels(low, high, borderLevel, out firstLevel, out lastLevel);
                // Convert a constant screen-space stroke width into voltage units on this triangle.
                double dx = (uStep * valueU + vStep * valueV) * scaleX;
                double dy = (uRow * valueU + vRow * valueV) * scaleY;
                contourHalfWidth = Math.Min(0.30, 0.72 * ContourLines.Divisions * Math.Sqrt(dx * dx + dy * dy));
            }
            // A small tolerance keeps shared edges covered; depth resolves any overlap.
            const double tolerance = 0.000001;
            for (int y = top; y <= bottom; y++)
            {
                double yOffset = y + 0.5 - a.Y;
                double u = xOffset * uStep + yOffset * uRow;
                double v = xOffset * vStep + yOffset * vRow;
                int pixel = y * width + left;
                for (int x = left; x <= right; x++, pixel++, u += uStep, v += vStep)
                {
                    if (u < -tolerance || v < -tolerance || u + v > 1 + tolerance)
                        continue;

                    float distance = (float)(a.Depth + u * depthU + v * depthV);
                    // At equal depth the earliest submitted triangle always wins.
                    if (pixels[pixel] != 0 && (reverseOrder ? distance < depth[pixel] : distance <= depth[pixel]))
                        continue;

                    double value = a.Value + u * valueU + v * valueV;
                    int color = (int)(value * PaletteSteps + 0.5);
                    pixels[pixel] = paintColors[Math.Max(0, Math.Min(PaletteSteps, color))];
                    if (contourHalfWidth > 0)
                    {
                        double level = value * ContourLines.Divisions;
                        int nearest = (int)(level + 0.5);
                        if (nearest >= firstLevel && nearest <= lastLevel && Math.Abs(level - nearest) <= contourHalfWidth)
                            pixels[pixel] = contourColors[nearest];
                    }
                    depth[pixel] = distance;
                }
            }
        }

        public void Draw(Graphics graphics, bool nearRowsLast)
        {
            if (triangleCount > 0)
            {
                RasterizeTriangles(nearRowsLast);
                ClearTriangles();
            }

            var raster = new Rectangle(0, 0, width, height);
            BitmapData data = image.LockBits(raster, ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            try
            {
                if (data.Stride == raster.Width * sizeof(int))
                {
                    Marshal.Copy(pixels, 0, data.Scan0, raster.Width * raster.Height);
                }
                else
                {
                    for (int y = 0; y < raster.Height; y++)
                        Marshal.Copy(pixels, y * raster.Width, IntPtr.Add(data.Scan0, y * data.Stride), raster.Width);
                }
            }
            finally
            {
                image.UnlockBits(data);
            }

            if (raster.Size == bounds.Size)
            {
                graphics.DrawImageUnscaled(image, bounds.Location);
                return;
            }

            GraphicsState state = graphics.Save();
            try
            {
                graphics.InterpolationMode = playbackPerformance
                    ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBilinear;
                graphics.PixelOffsetMode = PixelOffsetMode.Half;
                graphics.DrawImage(image, bounds, 0, 0, width, height, GraphicsUnit.Pixel);
            }
            finally
            {
                graphics.Restore(state);
            }
        }

        public void Dispose()
        {
            DisposeImage();
        }

        private void DisposeImage()
        {
            if (image == null)
                return;
            image.Dispose();
            image = null;
        }

        internal struct Vertex
        {
            public readonly float X;
            public readonly float Y;
            public readonly float Depth;
            public readonly double Value;
            public readonly bool Border;

            public Vertex(float x, float y, float depth, double value, bool border)
            {
                X = x;
                Y = y;
                Depth = depth;
                Value = value;
                Border = border;
            }
        }

        private struct Triangle
        {
            public readonly Vertex A;
            public readonly Vertex B;
            public readonly Vertex C;
            public readonly double Area;
            public readonly int Left;
            public readonly int Right;
            public readonly int Top;
            public readonly int Bottom;
            public readonly bool Side;

            public Triangle(Vertex a, Vertex b, Vertex c, double area, int left, int right, int top, int bottom, bool side)
            {
                A = a;
                B = b;
                C = c;
                Area = area;
                Left = left;
                Right = right;
                Top = top;
                Bottom = bottom;
                Side = side;
            }
        }
    }
}
