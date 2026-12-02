using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace SpaceSignal
{
    internal enum SurfaceStyle { Faceted, Mountain, Wireframe, Columns, Points }

    internal struct SurfaceDisplayOptions
    {
        public readonly bool ShowGrid;
        public readonly bool ShowVertices;
        public readonly bool MarkMissingVertices;
        public readonly bool ShowContours;
        public readonly bool PlaybackPerformance;

        public SurfaceDisplayOptions(bool showGrid, bool showVertices, bool markMissingVertices,
            bool showContours = false, bool playbackPerformance = false)
        {
            ShowGrid = showGrid;
            ShowVertices = showVertices;
            MarkMissingVertices = markMissingVertices;
            ShowContours = showContours;
            PlaybackPerformance = playbackPerformance;
        }
    }

    internal sealed class SurfaceMesh : IDisposable
    {
        private static readonly PointF[] UnitTriangle = { PointF.Empty, new PointF(1, 0), new PointF(0, 1) };
        private readonly Recording recording;
        private readonly Patch[,] patches;
        private readonly bool[,] openHorizontal;
        private readonly bool[,] openVertical;
        private readonly bool smoothFill;
        private readonly double[] sampleX;
        private readonly double[] sampleY;
        private readonly PointF[] positions;
        private readonly double[] units;
        private readonly Color[] colors;
        private readonly PointF[] triangle = new PointF[3];
        private readonly Color[] vertexColors = new Color[3];
        private readonly PointF[] wirePath = new PointF[6];
        private MountainSurface mountain;

        public SurfaceMesh(Recording recording)
        {
            this.recording = recording;
            int rows = recording.Rows;
            int columns = recording.Columns;
            patches = new Patch[rows - 1, columns - 1];
            openHorizontal = new bool[rows, columns - 1];
            openVertical = new bool[rows - 1, columns];
            sampleX = new double[recording.Channels.Length];
            sampleY = new double[recording.Channels.Length];
            positions = new PointF[recording.Channels.Length];
            units = new double[positions.Length];
            colors = new Color[recording.Channels.Length];
            for (int index = 0; index < sampleX.Length; index++)
            {
                sampleX[index] = recording.Channels[index].Column + 0.5 - columns / 2.0;
                sampleY[index] = recording.Channels[index].Row + 0.5 - rows / 2.0;
            }

            var corners = new int[4];
            int patchCount = 0;
            for (int row = 0; row < rows - 1; row++)
            {
                for (int column = 0; column < columns - 1; column++)
                {
                    int count = 0;
                    AddCorner(corners, ref count, recording.ChannelAt(column, row));
                    AddCorner(corners, ref count, recording.ChannelAt(column + 1, row));
                    AddCorner(corners, ref count, recording.ChannelAt(column + 1, row + 1));
                    AddCorner(corners, ref count, recording.ChannelAt(column, row + 1));
                    if (count < 3)
                        continue;

                    patches[row, column] = count == 4
                        ? new Patch(corners[0], corners[1], corners[2], corners[3])
                        : CreatePartialPatch(corners);
                    patchCount++;
                }
            }

            for (int row = 0; row < rows; row++)
            {
                for (int column = 0; column < columns; column++)
                {
                    if (recording.ChannelAt(column, row) < 0)
                        continue;
                    if (column + 1 < columns && recording.ChannelAt(column + 1, row) >= 0)
                        openHorizontal[row, column] = !HasPatch(row - 1, column) && !HasPatch(row, column);
                    if (row + 1 < rows && recording.ChannelAt(column, row + 1) >= 0)
                        openVertical[row, column] = !HasPatch(row, column - 1) && !HasPatch(row, column);
                }
            }

            smoothFill = patchCount <= 300;
        }

        private Patch CreatePartialPatch(int[] corners)
        {
            for (int index = 0; index < 3; index++)
            {
                int a = corners[index];
                int b = corners[(index + 1) % 3];
                int c = corners[(index + 2) % 3];
                SensorPosition origin = recording.Channels[a];
                if (origin.Row == recording.Channels[b].Row && origin.Column == recording.Channels[c].Column)
                    return new Patch(a, b, c, -1);
                if (origin.Row == recording.Channels[c].Row && origin.Column == recording.Channels[b].Column)
                    return new Patch(a, c, b, -1);
            }
            throw new InvalidOperationException("Expected three corners of a grid cell.");
        }

        public void Draw(Graphics g, SamplePosition position, int selectedChannel, ColorPreset palette,
            SurfaceView.Projection camera, SurfaceStyle style, Rectangle bounds, SurfaceDisplayOptions options)
        {
            if (style == SurfaceStyle.Mountain)
            {
                if (mountain == null)
                    mountain = new MountainSurface(recording);
                mountain.Draw(g, position, palette, camera, bounds, options.ShowContours, options.PlaybackPerformance);
            }

            if (style == SurfaceStyle.Mountain || (style == SurfaceStyle.Points && !options.ShowContours))
            {
                DrawVertices(g, position, selectedChannel, palette, camera, style, options);
                return;
            }

            ProjectVertices(position, palette, camera);
            double east = camera.Depth(1, 0, 0);
            double south = camera.Depth(0, 1, 0);
            int columnStep = east >= 0 ? 1 : -1;
            int rowStep = south >= 0 ? 1 : -1;
            bool wireframe = style == SurfaceStyle.Wireframe;
            bool pointsOnly = style == SurfaceStyle.Points;
            using (var paint = new SolidBrush(Theme.SceneText))
            using (var seam = new Pen(Color.FromArgb(86, Theme.SceneText), wireframe ? 1.15f : 0.8f))
            using (var lineBase = new Pen(Color.FromArgb(135, Theme.SceneText), 3f))
            using (var line = new Pen(Theme.SceneText, 1.6f))
            using (var contour = options.ShowContours ? new Pen(Theme.SceneText, 1.4f) : null)
            using (var gradient = smoothFill && !wireframe && !pointsOnly ? CreateTriangleGradient() : null)
            {
                // Follow the viewing direction through the grid so a nearer cell covers a farther cell.
                for (int rowIndex = 0; rowIndex < recording.Rows; rowIndex++)
                {
                    int row = rowStep > 0 ? rowIndex : recording.Rows - 1 - rowIndex;
                    int patchRow = Math.Min(row, row - rowStep);
                    for (int columnIndex = 0; columnIndex < recording.Columns; columnIndex++)
                    {
                        int column = columnStep > 0 ? columnIndex : recording.Columns - 1 - columnIndex;
                        int patchColumn = Math.Min(column, column - columnStep);
                        if (rowIndex > 0 && columnIndex > 0)
                        {
                            Patch patch = patches[patchRow, patchColumn];
                            if (patch != null)
                            {
                                if (!pointsOnly && !wireframe)
                                    DrawPatch(g, paint, seam, gradient, patch, east >= south, options.ShowGrid, contour, palette);
                                else
                                {
                                    if (wireframe && options.ShowGrid)
                                    {
                                        if (patch.D >= 0)
                                            DrawWirePatch(g, seam, patch);
                                        else
                                            DrawTriangle(g, paint, seam, null, patch.A, patch.B, patch.C, true, true);
                                    }
                                    if (contour != null)
                                    {
                                        DrawContourTriangle(g, contour, patch.A, patch.B, patch.C, null);
                                        if (patch.D >= 0)
                                            DrawContourTriangle(g, contour, patch.A, patch.C, patch.D, null);
                                    }
                                }
                            }
                        }

                        int channel = recording.ChannelAt(column, row);
                        if (channel < 0)
                            continue;
                        bool showSegment = !pointsOnly && (options.ShowGrid || !wireframe);
                        if (columnIndex > 0 && openHorizontal[row, patchColumn])
                            DrawSegment(g, lineBase, line, channel, recording.ChannelAt(column - columnStep, row), showSegment, contour);
                        if (rowIndex > 0 && openVertical[patchRow, column])
                            DrawSegment(g, lineBase, line, channel, recording.ChannelAt(column, row - rowStep), showSegment, contour);
                    }
                }

                if (options.ShowVertices)
                    DrawProjectedVertices(g, paint, selectedChannel, style, options.MarkMissingVertices);
            }
        }

        private void ProjectVertices(SamplePosition position, ColorPreset palette, SurfaceView.Projection camera)
        {
            for (int index = 0; index < positions.Length; index++)
            {
                double unit = camera.Unit(recording.VoltageAt(position, index));
                units[index] = unit;
                positions[index] = camera.Point(sampleX[index], sampleY[index], camera.HeightAt(unit));
                colors[index] = palette.At(unit);
            }
        }

        public void DrawVertices(Graphics graphics, SamplePosition position, int selectedChannel, ColorPreset palette,
            SurfaceView.Projection camera, SurfaceStyle style, SurfaceDisplayOptions options)
        {
            if (!options.ShowVertices)
                return;
            ProjectVertices(position, palette, camera);
            using (var paint = new SolidBrush(Theme.SceneText))
                DrawProjectedVertices(graphics, paint, selectedChannel, style, options.MarkMissingVertices);
        }

        private static readonly Color MissingVertexColor = Color.FromArgb(238, 88, 181);

        private void DrawProjectedVertices(Graphics graphics, SolidBrush paint, int selectedChannel,
            SurfaceStyle style, bool markMissing)
        {
            int count = markMissing ? positions.Length : recording.InputChannelCount;
            float radius = style == SurfaceStyle.Points && count <= 196 ? 4.4f : 2.4f;
            for (int channel = 0; channel < count; channel++)
            {
                PointF point = positions[channel];
                bool missing = channel >= recording.InputChannelCount;
                if (channel == selectedChannel)
                    continue;
                DrawDot(graphics, paint, point, missing ? Theme.Scene : Theme.SceneMuted, radius);
                DrawDot(graphics, paint, point, missing ? MissingVertexColor : colors[channel], radius - 0.8f);
            }
            if (selectedChannel >= 0 && selectedChannel < count)
                DrawSelection(graphics, paint, positions[selectedChannel],
                    selectedChannel >= recording.InputChannelCount ? MissingVertexColor : colors[selectedChannel]);
        }

        private static void AddCorner(int[] corners, ref int count, int channel)
        {
            if (channel >= 0)
                corners[count++] = channel;
        }

        private bool HasPatch(int row, int column)
        {
            return row >= 0 && column >= 0 && row < patches.GetLength(0) &&
                column < patches.GetLength(1) && patches[row, column] != null;
        }

        private void DrawPatch(Graphics g, SolidBrush paint, Pen seam, PathGradientBrush gradient,
            Patch patch, bool eastNearer, bool showGrid, Pen contour, ColorPreset palette)
        {
            if (patch.D < 0)
            {
                DrawTriangle(g, paint, seam, gradient, patch.A, patch.B, patch.C, false, showGrid);
                if (contour != null)
                    DrawContourTriangle(g, contour, patch.A, patch.B, patch.C, palette);
                return;
            }

            int firstCorner = eastNearer ? patch.D : patch.B;
            int nextCorner = eastNearer ? patch.B : patch.D;
            DrawTriangle(g, paint, seam, gradient, patch.A, patch.C, firstCorner, false, showGrid);
            if (contour != null)
                DrawContourTriangle(g, contour, patch.A, patch.C, firstCorner, palette);
            DrawTriangle(g, paint, seam, gradient, patch.A, patch.C, nextCorner, false, showGrid);
            if (contour != null)
                DrawContourTriangle(g, contour, patch.A, patch.C, nextCorner, palette);
        }

        private void DrawWirePatch(Graphics g, Pen pen, Patch patch)
        {
            Color a = colors[patch.A];
            Color b = colors[patch.B];
            Color c = colors[patch.C];
            Color d = colors[patch.D];
            Color center = Color.FromArgb((a.R + b.R + c.R + d.R + 2) / 4,
                (a.G + b.G + c.G + d.G + 2) / 4, (a.B + b.B + c.B + d.B + 2) / 4);
            pen.Color = Theme.Mix(center, Theme.SceneText, 0.26);
            // Trace the original perimeter and diagonal in one native drawing call.
            wirePath[0] = wirePath[4] = positions[patch.A];
            wirePath[1] = positions[patch.B];
            wirePath[2] = wirePath[5] = positions[patch.C];
            wirePath[3] = positions[patch.D];
            g.DrawLines(pen, wirePath);
        }

        private void DrawTriangle(Graphics g, SolidBrush paint, Pen seam, PathGradientBrush gradient,
            int a, int b, int c, bool wireframe, bool showGrid)
        {
            SetTriangle(positions, colors, a, b, c);
            Color center = CenterColor();
            if (wireframe)
                seam.Color = Theme.Mix(center, Theme.SceneText, 0.26);
            else
                FillTriangle(g, paint, gradient, center);
            if (showGrid)
                g.DrawPolygon(seam, triangle);
        }

        private void SetTriangle(PointF[] points, Color[] fills, int a, int b, int c)
        {
            triangle[0] = points[a];
            triangle[1] = points[b];
            triangle[2] = points[c];
            vertexColors[0] = fills[a];
            vertexColors[1] = fills[b];
            vertexColors[2] = fills[c];
        }

        private Color CenterColor()
        {
            Color a = vertexColors[0];
            Color b = vertexColors[1];
            Color c = vertexColors[2];
            return Color.FromArgb((a.R + b.R + c.R + 1) / 3,
                (a.G + b.G + c.G + 1) / 3, (a.B + b.B + c.B + 1) / 3);
        }

        private static PathGradientBrush CreateTriangleGradient()
        {
            var brush = new PathGradientBrush(UnitTriangle);
            brush.CenterPoint = new PointF(1f / 3, 1f / 3);
            return brush;
        }

        private void FillTriangle(Graphics g, SolidBrush paint, PathGradientBrush gradient, Color center)
        {
            PointF first = triangle[0];
            PointF second = triangle[1];
            PointF third = triangle[2];
            double area = Math.Abs((second.X - first.X) * (third.Y - first.Y) -
                (second.Y - first.Y) * (third.X - first.X));
            if (area <= 0.8)
                return;
            if (gradient != null && area > 8 && !NearFlat(center))
            {
                using (var transform = new Matrix(second.X - first.X, second.Y - first.Y,
                    third.X - first.X, third.Y - first.Y, first.X, first.Y))
                {
                    gradient.Transform = transform;
                    gradient.CenterColor = center;
                    gradient.SurroundColors = vertexColors;
                    g.FillPolygon(gradient, triangle);
                }
            }
            else
            {
                paint.Color = center;
                g.FillPolygon(paint, triangle);
            }
        }

        private bool NearFlat(Color center)
        {
            for (int index = 0; index < vertexColors.Length; index++)
            {
                Color vertex = vertexColors[index];
                if (Math.Abs(center.R - vertex.R) > 2 || Math.Abs(center.G - vertex.G) > 2 ||
                    Math.Abs(center.B - vertex.B) > 2)
                    return false;
            }
            return true;
        }

        private void DrawContourTriangle(Graphics g, Pen pen, int a, int b, int c, ColorPreset palette)
        {
            ContourLines.Triangle(g, pen, positions[a], positions[b], positions[c], units[a], units[b], units[c], palette);
        }

        private void DrawSegment(Graphics g, Pen lineBase, Pen line, int a, int b, bool showSegment, Pen contour)
        {
            PointF first = positions[a];
            PointF second = positions[b];
            if (Math.Abs(first.X - second.X) + Math.Abs(first.Y - second.Y) < 0.5f)
                return;
            if (showSegment)
            {
                g.DrawLine(lineBase, first, second);
                using (var shading = new LinearGradientBrush(first, second, colors[a], colors[b]))
                {
                    line.Brush = shading;
                    g.DrawLine(line, first, second);
                }
            }
            if (contour != null)
                ContourLines.Profile(g, contour, first, second, units[a], units[b]);
        }

        public static void DrawSelection(Graphics g, SolidBrush paint, PointF point, Color color)
        {
            DrawDot(g, paint, point, Theme.Text, 7f);
            DrawDot(g, paint, point, Theme.SceneText, 5.7f);
            DrawDot(g, paint, point, color, 3.9f);
        }

        private static void DrawDot(Graphics g, SolidBrush paint, PointF point, Color color, float radius)
        {
            paint.Color = color;
            g.FillEllipse(paint, point.X - radius, point.Y - radius, radius * 2, radius * 2);
        }

        public void Dispose()
        {
            if (mountain != null)
            {
                mountain.Dispose();
                mountain = null;
            }
        }

        private sealed class Patch
        {
            public readonly int A;
            public readonly int B;
            public readonly int C;
            public readonly int D;

            public Patch(int a, int b, int c, int d)
            {
                A = a;
                B = b;
                C = c;
                D = d;
            }
        }
    }
}
