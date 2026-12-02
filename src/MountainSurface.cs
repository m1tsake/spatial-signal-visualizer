using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace SpaceSignal
{
    internal sealed class MountainSurface : IDisposable
    {
        private const int MaximumSubdivisions = 24;
        private const int SubdivisionBudget = 10000;
        private const int PlaybackSubdivisionBudget = 3000;
        private const double CoarsePlaybackGridSpacing = 10;
        private readonly Recording recording;
        private readonly int columns;
        private readonly int rows;
        private readonly int[] channels;
        private readonly double[] values;
        private readonly double[] slopesX;
        private readonly double[] slopesY;
        private readonly MountainRasterizer rasterizer = new MountainRasterizer();
        private readonly MountainRasterizer.Vertex[] vertices =
            new MountainRasterizer.Vertex[(MaximumSubdivisions + 1) * (MaximumSubdivisions + 1)];
        private CubicWeights[] weights;
        private PointF[] profile;
        private double[] profileValues;

        public MountainSurface(Recording recording)
        {
            this.recording = recording;
            columns = recording.Columns;
            rows = recording.Rows;
            channels = new int[rows * columns];
            values = new double[channels.Length];
            slopesX = new double[channels.Length];
            slopesY = new double[channels.Length];
            for (int row = 0; row < rows; row++)
            {
                for (int column = 0; column < columns; column++)
                    channels[row * columns + column] = recording.ChannelAt(column, row);
            }
        }

        public void Draw(Graphics graphics, SamplePosition position, ColorPreset palette,
            SurfaceView.Projection camera, Rectangle bounds, bool showContours, bool playbackPerformance)
        {
            for (int index = 0; index < values.Length; index++)
                values[index] = camera.Unit(recording.VoltageAt(position, channels[index]));
            int subdivisions = SubdivisionsFor(camera, showContours, playbackPerformance);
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

            if (rows > 1 && columns > 1)
            {
                rasterizer.Begin(bounds, palette, showContours, playbackPerformance);
                for (int row = 0; row < rows - 1; row++)
                {
                    for (int column = 0; column < columns - 1; column++)
                        DrawCell(camera, column, row, subdivisions);
                }
                rasterizer.Draw(graphics);
            }
            else if (values.Length > 1)
            {
                DrawProfile(graphics, camera, palette, subdivisions, showContours);
            }
        }

        private int SubdivisionsFor(SurfaceView.Projection camera, bool showContours, bool playbackPerformance)
        {
            // Keep curved edges where they are visible at the current scale or traced by contours.
            bool useCoarseCells = playbackPerformance && !showContours && camera.GridSpacing < CoarsePlaybackGridSpacing;
            int minimum = useCoarseCells ? 1 : 2;
            int budget = playbackPerformance ? PlaybackSubdivisionBudget : SubdivisionBudget;
            double spacing = playbackPerformance ? 6 : 3;
            int detail = Math.Max(minimum, (int)Math.Min(MaximumSubdivisions, Math.Ceiling(camera.GridSpacing / spacing)));
            int cells = (rows - 1) * (columns - 1);
            if (cells * detail * detail <= budget || detail == minimum)
                return detail;

            int varyingCells = 0;
            for (int row = 0; row < rows - 1; row++)
            {
                for (int column = 0; column < columns - 1; column++)
                {
                    if (!IsFlatCell(row * columns + column))
                        varyingCells++;
                }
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
            if (count < 2)
                return;

            int last = start + (count - 1) * stride;
            slopes[start] = values[start + stride] - values[start];
            slopes[last] = values[last] - values[last - stride];
            for (int index = start + stride; index < last; index += stride)
            {
                double left = values[index] - values[index - stride];
                double right = values[index + stride] - values[index];
                // Limiting each shared slope to both secants also bounds the bicubic cell's control points.
                if (left > 0 && right > 0)
                    slopes[index] = Math.Min(left, right);
                else if (left < 0 && right < 0)
                    slopes[index] = Math.Max(left, right);
                else
                    slopes[index] = 0;
            }
        }

        private void DrawCell(SurfaceView.Projection camera, int column, int row, int subdivisions)
        {
            int a = row * columns + column;
            int b = a + 1;
            int c = a + columns;
            int d = c + 1;
            double left = column + 0.5 - camera.HalfX;
            double top = row + 0.5 - camera.HalfY;

            if (subdivisions == 1 || IsFlatCell(a))
            {
                // These cells can be drawn directly from their four samples.
                MountainRasterizer.Vertex upperLeft = Project(camera, left, top, values[a]);
                MountainRasterizer.Vertex upperRight = Project(camera, left + 1, top, values[b]);
                MountainRasterizer.Vertex lowerLeft = Project(camera, left, top + 1, values[c]);
                MountainRasterizer.Vertex lowerRight = Project(camera, left + 1, top + 1, values[d]);
                rasterizer.Fill(upperLeft, upperRight, lowerLeft);
                rasterizer.Fill(upperRight, lowerRight, lowerLeft);
                return;
            }

            int width = weights.Length;
            for (int x = 0; x < width; x++)
            {
                CubicWeights across = weights[x];
                double topHeight = across.Hermite(values[a], values[b], slopesX[a], slopesX[b]);
                double bottomHeight = across.Hermite(values[c], values[d], slopesX[c], slopesX[d]);
                // Cross derivatives are zero; the shared cardinal slopes keep normals continuous.
                double topSlope = across.Blend(slopesY[a], slopesY[b]);
                double bottomSlope = across.Blend(slopesY[c], slopesY[d]);
                for (int y = 0; y < width; y++)
                {
                    CubicWeights down = weights[y];
                    double value = down.Hermite(topHeight, bottomHeight, topSlope, bottomSlope);
                    vertices[y * width + x] = Project(camera, left + across.Position, top + down.Position, value);
                }
            }
            for (int y = 0; y < subdivisions; y++)
            {
                for (int x = 0; x < subdivisions; x++)
                {
                    int index = y * width + x;
                    rasterizer.Fill(vertices[index], vertices[index + 1], vertices[index + width]);
                    rasterizer.Fill(vertices[index + 1], vertices[index + width + 1], vertices[index + width]);
                }
            }
        }

        private MountainRasterizer.Vertex Project(SurfaceView.Projection camera, double x, double y, double value)
        {
            double height = camera.HeightAt(value);
            return rasterizer.Project(camera.Point(x, y, height), camera.Depth(x, y, height), value);
        }

        private void DrawProfile(Graphics graphics, SurfaceView.Projection camera, ColorPreset palette, int subdivisions, bool showContours)
        {
            int count = (values.Length - 1) * subdivisions + 1;
            if (profile == null || profile.Length != count)
            {
                profile = new PointF[count];
                profileValues = new double[count];
            }
            bool horizontal = rows == 1;
            double[] slopes = horizontal ? slopesX : slopesY;
            for (int segment = 0; segment < values.Length - 1; segment++)
            {
                for (int step = 0; step < weights.Length; step++)
                {
                    CubicWeights curve = weights[step];
                    double position = segment + curve.Position;
                    double x = 0.5 - camera.HalfX + (horizontal ? position : 0);
                    double y = 0.5 - camera.HalfY + (horizontal ? 0 : position);
                    double value = curve.Hermite(values[segment], values[segment + 1], slopes[segment], slopes[segment + 1]);
                    int index = segment * subdivisions + step;
                    profile[index] = camera.Point(x, y, camera.HeightAt(value));
                    profileValues[index] = value;
                }
            }

            using (var outline = new Pen(Color.FromArgb(135, Theme.SceneText), 3.2f) { LineJoin = LineJoin.Round })
            using (var stroke = new Pen(Theme.SceneText, 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (var contour = showContours ? new Pen(Theme.SceneText, 1.4f) : null)
            {
                graphics.DrawLines(outline, profile);
                for (int index = 1; index < profile.Length; index++)
                {
                    stroke.Color = palette.At((profileValues[index - 1] + profileValues[index]) * 0.5);
                    graphics.DrawLine(stroke, profile[index - 1], profile[index]);
                }
                if (contour != null)
                    for (int index = 1; index < profile.Length; index++)
                        ContourLines.Profile(graphics, contour, profile[index - 1], profile[index], profileValues[index - 1], profileValues[index]);
            }
        }

        public void Dispose()
        {
            rasterizer.Dispose();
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

            public double Blend(double from, double to)
            {
                return from * (1 - end) + to * end;
            }

            public double Hermite(double from, double to, double fromSlope, double toSlope)
            {
                return Blend(from, to) + fromSlope * startSlope + toSlope * endSlope;
            }
        }
    }
}
