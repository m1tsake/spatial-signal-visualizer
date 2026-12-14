using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.CompilerServices;

namespace SpaceSignal
{
    internal sealed class MountainSurface : IDisposable
    {
        private const int MaximumSubdivisions = 24;
        private const int SubdivisionBudget = 10000;
        private const int PlaybackSubdivisionBudget = 3000;
        private const double CoarsePlaybackGridSpacing = 10;
        private readonly Recording recording;
        private readonly SurfaceGrid grid;
        private readonly int columns;
        private readonly int rows;
        private readonly int[] channels;
        private readonly Cell[] cells;
        private readonly double[] values;
        private readonly double[] slopesX;
        private readonly double[] slopesY;
        private readonly MountainRasterizer rasterizer = new MountainRasterizer();
        private readonly MountainRasterizer.Vertex[] rasterVertices =
            new MountainRasterizer.Vertex[(MaximumSubdivisions + 1) * (MaximumSubdivisions + 1)];
        private GpuSurfaceRenderer.HeightVertex[] gpuVertices;
        private CubicWeights[] weights;

        public MountainSurface(Recording recording, SurfaceGrid grid)
        {
            this.recording = recording;
            this.grid = grid;
            columns = grid.Columns;
            rows = grid.Rows;
            channels = grid.Channels;
            values = new double[channels.Length];
            slopesX = new double[channels.Length];
            slopesY = new double[channels.Length];
            var activeCells = new List<Cell>();
            for (int row = 0; row < rows - 1; row++)
            {
                for (int column = 0; column < columns - 1; column++)
                {
                    int a = row * columns + column;
                    int b = a + 1;
                    int c = a + columns;
                    int d = c + 1;
                    if (channels[a] < 0 && channels[b] < 0 && channels[c] < 0 && channels[d] < 0)
                        continue;

                    int missing = (channels[a] == SurfaceGrid.Missing ? 1 : 0) +
                        (channels[b] == SurfaceGrid.Missing ? 1 : 0) +
                        (channels[c] == SurfaceGrid.Missing ? 1 : 0) +
                        (channels[d] == SurfaceGrid.Missing ? 1 : 0);
                    if (missing <= 1)
                        activeCells.Add(new Cell(column, row, missing != 0));
                }
            }
            cells = activeCells.ToArray();
        }

        public void Draw(Graphics graphics, SamplePosition position, ColorPreset palette,
            SurfaceView.Projection camera, Rectangle bounds, SurfaceDisplayOptions options)
        {
            if (cells.Length == 0)
                return;

            int subdivisions = PrepareFrame(position, camera, options);
            rasterizer.Begin(bounds, palette, options.ShowContours, options.PlaybackPerformance);
            SubmitSurface(camera, subdivisions, rasterVertices, new RasterTarget(rasterizer));
            rasterizer.Draw(graphics, camera.FrontY > 0);
        }

        public bool QueueGpu(GpuSurfaceRenderer gpu, SamplePosition position, ColorPreset palette,
            SurfaceView.Projection camera, Rectangle bounds, SurfaceDisplayOptions options)
        {
            if (cells.Length == 0)
                return gpu.Begin(bounds);

            if (!gpu.BeginMountain(bounds, palette, options.ShowContours, options.PlaybackPerformance,
                0.22 / Math.Max(recording.Rows, recording.Columns)))
                return false;

            int subdivisions = PrepareFrame(position, camera, options);
            if (gpuVertices == null)
                gpuVertices = new GpuSurfaceRenderer.HeightVertex[rasterVertices.Length];
            SubmitSurface(camera, subdivisions, gpuVertices, new GpuTarget(gpu));
            return true;
        }

        private int PrepareFrame(SamplePosition position, SurfaceView.Projection camera, SurfaceDisplayOptions options)
        {
            double baseline = camera.Unit(0);
            for (int index = 0; index < values.Length; index++)
            {
                int channel = channels[index];
                values[index] = channel >= 0 ? camera.Unit(recording.VoltageAt(position, channel)) :
                    channel == SurfaceGrid.Border ? baseline : double.NaN;
            }
            int subdivisions = SubdivisionsFor(camera, options.ShowContours, options.PlaybackPerformance);
            if (subdivisions > 1)
            {
                for (int row = 0; row < rows; row++)
                    FillSlopes(row * columns, columns, 1, slopesX);
                for (int column = 0; column < columns; column++)
                    FillSlopes(column, rows, columns, slopesY);
            }
            if (weights == null || weights.Length != subdivisions + 1)
            {
                weights = new CubicWeights[subdivisions + 1];
                for (int step = 0; step <= subdivisions; step++)
                    weights[step] = new CubicWeights(step / (double)subdivisions);
            }

            return subdivisions;
        }

        private void SubmitSurface<TVertex, TTarget>(SurfaceView.Projection camera, int subdivisions,
            TVertex[] vertices, TTarget target) where TTarget : struct, ITriangleTarget<TVertex>
        {
            foreach (Cell cell in cells)
                SubmitCell(camera, cell, subdivisions, vertices, target);
        }

        private int SubdivisionsFor(SurfaceView.Projection camera, bool showContours, bool playbackPerformance)
        {
            // Keep curved edges where they are visible at the current scale or traced by contours.
            bool useCoarseCells = playbackPerformance && !showContours && camera.GridSpacing < CoarsePlaybackGridSpacing;
            int minimum = useCoarseCells ? 1 : 2;
            int budget = playbackPerformance ? PlaybackSubdivisionBudget : SubdivisionBudget;
            double spacing = playbackPerformance ? 6 : 3;
            int detail = Math.Max(minimum, (int)Math.Min(MaximumSubdivisions, Math.Ceiling(camera.GridSpacing / spacing)));
            if (cells.Length * detail * detail <= budget || detail == minimum)
                return detail;

            int varyingCells = 0;
            foreach (Cell cell in cells)
            {
                if (!IsFlatCell(cell.Row * columns + cell.Column))
                    varyingCells++;
            }
            int budgetedDetail = (int)Math.Sqrt(budget / (double)Math.Max(1, varyingCells));
            return Math.Min(detail, Math.Max(minimum, budgetedDetail));
        }

        private bool IsFlatCell(int topLeft)
        {
            double value = values[topLeft];
            return value == values[topLeft + 1] && value == values[topLeft + columns] &&
                value == values[topLeft + columns + 1];
        }

        private void FillSlopes(int start, int count, int stride, double[] slopes)
        {
            for (int axis = 0, index = start; axis < count; axis++, index += stride)
            {
                double left = axis > 0 ? (values[index] - values[index - stride]) /
                    SurfaceGrid.PaddedSpacing(axis - 1, count) : double.NaN;
                double right = axis + 1 < count ? (values[index + stride] - values[index]) /
                    SurfaceGrid.PaddedSpacing(axis, count) : double.NaN;
                if (double.IsNaN(left))
                {
                    slopes[index] = double.IsNaN(right) ? 0 : right;
                    continue;
                }
                if (double.IsNaN(right))
                {
                    slopes[index] = left;
                    continue;
                }
                // Limiting each shared slope to both secants also bounds the bicubic cell's control points.
                if (left > 0 && right > 0)
                    slopes[index] = Math.Min(left, right);
                else if (left < 0 && right < 0)
                    slopes[index] = Math.Max(left, right);
                else
                    slopes[index] = 0;
            }
        }

        private void SubmitCell<TVertex, TTarget>(SurfaceView.Projection camera, Cell cell, int subdivisions,
            TVertex[] vertices, TTarget target) where TTarget : struct, ITriangleTarget<TVertex>
        {
            int a = cell.Row * columns + cell.Column;
            int b = a + 1;
            int c = a + columns;
            int d = c + 1;
            if (cell.Partial)
            {
                int first = channels[a] != SurfaceGrid.Missing ? a : b;
                int second = channels[a] != SurfaceGrid.Missing && channels[b] != SurfaceGrid.Missing ? b : c;
                int third = channels[d] != SurfaceGrid.Missing ? d : c;
                SubmitPartialCell<TVertex, TTarget>(camera, first, second, third, target);
                return;
            }

            double left = grid.X(cell.Column);
            double top = grid.Y(cell.Row);
            double dx = SurfaceGrid.PaddedSpacing(cell.Column, columns);
            double dy = SurfaceGrid.PaddedSpacing(cell.Row, rows);
            if (subdivisions == 1 || IsFlatCell(a))
            {
                // These cells can be drawn directly from their four samples.
                TVertex upperLeft = Project<TVertex, TTarget>(camera, left, top, values[a], target);
                TVertex upperRight = Project<TVertex, TTarget>(camera, left + dx, top, values[b], target);
                TVertex lowerLeft = Project<TVertex, TTarget>(camera, left, top + dy, values[c], target);
                TVertex lowerRight = Project<TVertex, TTarget>(camera, left + dx, top + dy, values[d], target);
                if (channels[b] == SurfaceGrid.Border && channels[c] == SurfaceGrid.Border)
                {
                    target.Triangle(upperLeft, upperRight, lowerRight);
                    target.Triangle(upperLeft, lowerRight, lowerLeft);
                }
                else
                {
                    target.Triangle(upperLeft, upperRight, lowerLeft);
                    target.Triangle(upperRight, lowerRight, lowerLeft);
                }
                return;
            }

            int width = weights.Length;
            for (int x = 0; x < width; x++)
            {
                CubicWeights across = weights[x];
                double topHeight;
                double bottomHeight;
                double topSlope;
                double bottomSlope;
                if (x == 0)
                {
                    topHeight = values[a];
                    bottomHeight = values[c];
                    topSlope = dy * slopesY[a];
                    bottomSlope = dy * slopesY[c];
                }
                else if (x == subdivisions)
                {
                    topHeight = values[b];
                    bottomHeight = values[d];
                    topSlope = dy * slopesY[b];
                    bottomSlope = dy * slopesY[d];
                }
                else
                {
                    topHeight = across.Hermite(values[a], values[b], dx * slopesX[a], dx * slopesX[b]);
                    bottomHeight = across.Hermite(values[c], values[d], dx * slopesX[c], dx * slopesX[d]);
                    topSlope = dy * across.Blend(slopesY[a], slopesY[b]);
                    bottomSlope = dy * across.Blend(slopesY[c], slopesY[d]);
                }
                // Cross derivatives are zero; the shared cardinal slopes keep normals continuous.
                for (int y = 0; y < width; y++)
                {
                    CubicWeights down = weights[y];
                    double value = y == 0 ? topHeight : y == subdivisions ? bottomHeight :
                        down.Hermite(topHeight, bottomHeight, topSlope, bottomSlope);
                    vertices[y * width + x] =
                        Project<TVertex, TTarget>(camera, left + dx * across.Position, top + dy * down.Position, value, target);
                }
            }
            for (int y = 0; y < subdivisions; y++)
            {
                for (int x = 0; x < subdivisions; x++)
                {
                    int index = y * width + x;
                    target.Triangle(vertices[index], vertices[index + 1], vertices[index + width]);
                    target.Triangle(vertices[index + 1], vertices[index + width + 1], vertices[index + width]);
                }
            }
        }

        private void SubmitPartialCell<TVertex, TTarget>(SurfaceView.Projection camera, int a, int b, int c, TTarget target)
            where TTarget : struct, ITriangleTarget<TVertex>
        {
            // Keep the holes blank and use the same edge heights as any adjoining complete cells.
            double x = (grid.X(a % columns) + grid.X(b % columns) + grid.X(c % columns)) / 3;
            double y = (grid.Y(a / columns) + grid.Y(b / columns) + grid.Y(c / columns)) / 3;
            TVertex center = Project<TVertex, TTarget>(camera, x, y, (values[a] + values[b] + values[c]) / 3, target);
            SubmitPartialEdge(camera, a, b, center, target);
            SubmitPartialEdge(camera, b, c, center, target);
            SubmitPartialEdge(camera, c, a, center, target);
        }

        private void SubmitPartialEdge<TVertex, TTarget>(SurfaceView.Projection camera, int a, int b, TVertex center, TTarget target)
            where TTarget : struct, ITriangleTarget<TVertex>
        {
            if (a > b)
            {
                int swap = a;
                a = b;
                b = swap;
            }
            double x = grid.X(a % columns);
            double y = grid.Y(a / columns);
            double dx = grid.X(b % columns) - x;
            double dy = grid.Y(b / columns) - y;
            double secant = values[b] - values[a];
            double firstSlope = dy == 0 ? dx * slopesX[a] : dx == 0 ? dy * slopesY[a] : secant;
            double secondSlope = dy == 0 ? dx * slopesX[b] : dx == 0 ? dy * slopesY[b] : secant;
            TVertex previous = Project<TVertex, TTarget>(camera, x, y, values[a], target);
            for (int step = 1; step < weights.Length; step++)
            {
                CubicWeights curve = weights[step];
                double value = curve.Hermite(values[a], values[b], firstSlope, secondSlope);
                TVertex vertex = Project<TVertex, TTarget>(camera, x + curve.Position * dx, y + curve.Position * dy, value, target);
                target.Triangle(center, previous, vertex);
                previous = vertex;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static TVertex Project<TVertex, TTarget>(SurfaceView.Projection camera, double x, double y, double value,
            TTarget target) where TTarget : struct, ITriangleTarget<TVertex>
        {
            double height = camera.HeightAt(value);
            bool border = Math.Abs(x) == camera.HalfX || Math.Abs(y) == camera.HalfY;
            return target.Project(camera.Point(x, y, height), camera.Depth(x, y, height), value, border);
        }

        public void Dispose()
        {
            rasterizer.Dispose();
        }

        private struct Cell
        {
            public readonly int Column;
            public readonly int Row;
            public readonly bool Partial;

            public Cell(int column, int row, bool partial)
            {
                Column = column;
                Row = row;
                Partial = partial;
            }
        }

        private interface ITriangleTarget<TVertex>
        {
            TVertex Project(PointF point, double depth, double value, bool border);
            void Triangle(TVertex a, TVertex b, TVertex c);
        }

        private struct RasterTarget : ITriangleTarget<MountainRasterizer.Vertex>
        {
            private readonly MountainRasterizer rasterizer;

            public RasterTarget(MountainRasterizer rasterizer)
            {
                this.rasterizer = rasterizer;
            }

            public MountainRasterizer.Vertex Project(PointF point, double depth, double value, bool border)
            {
                return rasterizer.Project(point, depth, value, border);
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public void Triangle(MountainRasterizer.Vertex a, MountainRasterizer.Vertex b, MountainRasterizer.Vertex c)
            {
                rasterizer.Fill(a, b, c, side: false);
            }
        }

        private struct GpuTarget : ITriangleTarget<GpuSurfaceRenderer.HeightVertex>
        {
            private readonly GpuSurfaceRenderer gpu;

            public GpuTarget(GpuSurfaceRenderer gpu)
            {
                this.gpu = gpu;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public GpuSurfaceRenderer.HeightVertex Project(PointF point, double depth, double value, bool border)
            {
                return gpu.ProjectHeight(point, depth, value, border);
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public void Triangle(GpuSurfaceRenderer.HeightVertex a, GpuSurfaceRenderer.HeightVertex b,
                GpuSurfaceRenderer.HeightVertex c)
            {
                gpu.AddMountainTriangle(a, b, c, side: false);
            }
        }

        private struct CubicWeights
        {
            public readonly double Position;
            private readonly double end;
            private readonly double startSlope;
            private readonly double endSlope;

            public CubicWeights(double position)
            {
                Position = position;
                double remaining = 1 - position;
                end = position * position * (3 - 2 * position);
                startSlope = position * remaining * remaining;
                endSlope = -position * position * remaining;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public double Blend(double from, double to)
            {
                return from * (1 - end) + to * end;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public double Hermite(double from, double to, double fromSlope, double toSlope)
            {
                return Blend(from, to) + fromSlope * startSlope + toSlope * endSlope;
            }
        }
    }
}
