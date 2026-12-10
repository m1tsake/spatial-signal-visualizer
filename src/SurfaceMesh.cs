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
        public readonly bool SkipEmptyChannels;

        public SurfaceDisplayOptions(bool showGrid, bool showVertices, bool markMissingVertices,
            bool showContours = false, bool playbackPerformance = false, bool skipEmptyChannels = false)
        {
            ShowGrid = showGrid;
            ShowVertices = showVertices;
            MarkMissingVertices = markMissingVertices;
            ShowContours = showContours;
            PlaybackPerformance = playbackPerformance;
            SkipEmptyChannels = skipEmptyChannels;
        }
    }

    internal sealed class SurfaceMesh : IDisposable
    {
        private static readonly PointF[] UnitTriangle = { PointF.Empty, new PointF(1, 0), new PointF(0, 1) };
        private static readonly Color SeamColor = Color.FromArgb(86, Theme.SceneText);
        private static readonly Color SegmentBaseColor = Color.FromArgb(135, Theme.SceneText);
        private const float SeamWidth = 0.8f;
        private const float WireWidth = 1.15f;
        private const float SegmentBaseWidth = 3f;
        private const float SegmentWidth = 1.6f;
        private readonly Recording recording;
        private SurfaceGrid grid;
        private Patch[,] patches;
        private bool smoothFill;
        private PointF[] positions;
        private double[] units;
        private Color[] colors;
        private readonly PointF[] triangle = new PointF[3];
        private readonly Color[] vertexColors = new Color[3];
        private readonly PointF[] wirePath = new PointF[6];
        private MountainSurface mountain;
        private bool mountainSkipsEmpty;

        public SurfaceMesh(Recording recording)
        {
            this.recording = recording;
        }

        private void PrepareGrid(SurfaceStyle style, SurfaceDisplayOptions options)
        {
            bool padded = style == SurfaceStyle.Faceted || style == SurfaceStyle.Wireframe;
            if (grid != null && grid.Padded == padded && grid.SkipEmptyChannels == options.SkipEmptyChannels)
                return;

            grid = new SurfaceGrid(recording, padded, options.SkipEmptyChannels);
            int rows = grid.Rows;
            int columns = grid.Columns;
            patches = new Patch[rows - 1, columns - 1];
            positions = new PointF[grid.Channels.Length];
            units = new double[positions.Length];
            colors = new Color[positions.Length];
            var corners = new int[4];
            int patchCount = 0;
            for (int row = 0; row < rows - 1; row++)
            {
                for (int column = 0; column < columns - 1; column++)
                {
                    int count = 0;
                    int first = row * columns + column;
                    AddCorner(corners, ref count, first);
                    AddCorner(corners, ref count, first + 1);
                    AddCorner(corners, ref count, first + columns + 1);
                    AddCorner(corners, ref count, first + columns);
                    if (count < 3 || !HasChannel(corners[0], corners[1], corners[2]) &&
                        (count == 3 || IsBorder(corners[3])))
                        continue;

                    patches[row, column] = count == 4
                        ? new Patch(corners[0], corners[1], corners[2], corners[3])
                        : CreatePartialPatch(corners);
                    patchCount++;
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
                if (a / grid.Columns == b / grid.Columns && a % grid.Columns == c % grid.Columns)
                    return new Patch(a, b, c, -1);
                if (a / grid.Columns == c / grid.Columns && a % grid.Columns == b % grid.Columns)
                    return new Patch(a, c, b, -1);
            }
            throw new InvalidOperationException("Expected three corners of a grid cell.");
        }

        public void Draw(Graphics g, SamplePosition position, int selectedChannel, ColorPreset palette,
            SurfaceView.Projection camera, SurfaceStyle style, Rectangle bounds, SurfaceDisplayOptions options)
        {
            if (UsesMountainSurface(style))
            {
                GetMountain(options.SkipEmptyChannels).Draw(g, position, palette, camera, bounds, options);
                DrawVertices(g, position, selectedChannel, palette, camera, style, options);
                return;
            }

            DrawMesh(g, position, selectedChannel, palette, camera, style, options, null);
        }

        public bool QueueGpu(GpuSurfaceRenderer gpu, SamplePosition position, int selectedChannel, ColorPreset palette,
            SurfaceView.Projection camera, SurfaceStyle style, Rectangle bounds, SurfaceDisplayOptions options)
        {
            if (UsesMountainSurface(style))
                return GetMountain(options.SkipEmptyChannels).QueueGpu(gpu, position, palette, camera, bounds, options);

            if (style == SurfaceStyle.Columns || !gpu.Begin(bounds))
                return false;

            DrawMesh(null, position, selectedChannel, palette, camera, style, options, gpu);
            return true;
        }

        public bool UsesMountainSurface(SurfaceStyle style)
        {
            return style == SurfaceStyle.Mountain;
        }

        private MountainSurface GetMountain(bool skipEmptyChannels)
        {
            if (mountain == null || mountainSkipsEmpty != skipEmptyChannels)
            {
                if (mountain != null)
                    mountain.Dispose();
                mountain = new MountainSurface(recording, new SurfaceGrid(recording, true, skipEmptyChannels));
                mountainSkipsEmpty = skipEmptyChannels;
            }
            return mountain;
        }

        private void DrawMesh(Graphics g, SamplePosition position, int selectedChannel, ColorPreset palette,
            SurfaceView.Projection camera, SurfaceStyle style, SurfaceDisplayOptions options, GpuSurfaceRenderer gpu)
        {
            if (style == SurfaceStyle.Points && !options.ShowContours)
            {
                DrawVertices(g, position, selectedChannel, palette, camera, style, options, gpu);
                return;
            }

            PrepareGrid(style, options);
            ProjectVertices(position, palette, camera);
            double east = camera.Depth(1, 0, 0);
            double south = camera.Depth(0, 1, 0);
            int columnStep = east >= 0 ? 1 : -1;
            int rowStep = south >= 0 ? 1 : -1;
            bool wireframe = style == SurfaceStyle.Wireframe;
            bool pointsOnly = style == SurfaceStyle.Points;
            using (var paint = gpu == null ? new SolidBrush(Theme.SceneText) : null)
            using (var seam = gpu == null ? new Pen(SeamColor, wireframe ? WireWidth : SeamWidth) : null)
            using (var lineBase = gpu == null ? new Pen(SegmentBaseColor, SegmentBaseWidth) : null)
            using (var line = gpu == null ? new Pen(Theme.SceneText, SegmentWidth) : null)
            using (var contour = options.ShowContours ? new Pen(Theme.SceneText, 1.4f) : null)
            using (var gradient = gpu == null && smoothFill && !wireframe && !pointsOnly ? CreateTriangleGradient() : null)
            {
                // Follow the viewing direction through the grid so a nearer cell covers a farther cell.
                for (int rowIndex = 0; rowIndex < grid.Rows; rowIndex++)
                {
                    int row = rowStep > 0 ? rowIndex : grid.Rows - 1 - rowIndex;
                    int patchRow = Math.Min(row, row - rowStep);
                    for (int columnIndex = 0; columnIndex < grid.Columns; columnIndex++)
                    {
                        int column = columnStep > 0 ? columnIndex : grid.Columns - 1 - columnIndex;
                        int patchColumn = Math.Min(column, column - columnStep);
                        if (rowIndex > 0 && columnIndex > 0)
                        {
                            Patch patch = patches[patchRow, patchColumn];
                            if (patch != null)
                            {
                                if (!pointsOnly && !wireframe)
                                    DrawPatch(g, paint, seam, gradient, patch, east >= south, options.ShowGrid, contour, palette, gpu);
                                else
                                {
                                    if (wireframe)
                                    {
                                        if (patch.D >= 0)
                                            DrawWirePatch(g, seam, patch, gpu);
                                        else
                                            DrawTriangle(g, paint, seam, null, patch.A, patch.B, patch.C, true, true, gpu);
                                    }
                                    if (contour != null)
                                    {
                                        DrawContourTriangle(g, contour, patch.A, patch.B, patch.C, null, gpu);
                                        if (patch.D >= 0)
                                            DrawContourTriangle(g, contour, patch.A, patch.C, patch.D, null, gpu);
                                    }
                                }
                            }
                        }

                        int vertex = row * grid.Columns + column;
                        if (grid.Channels[vertex] == SurfaceGrid.Missing)
                            continue;
                        bool showSegment = !pointsOnly;
                        if (columnIndex > 0 && CanDrawEdge(vertex, vertex - columnStep) &&
                            !HasPatch(row - 1, patchColumn) && !HasPatch(row, patchColumn))
                            DrawSegment(g, lineBase, line, vertex, vertex - columnStep, showSegment, contour, gpu);
                        int previousRowVertex = vertex - rowStep * grid.Columns;
                        if (rowIndex > 0 && CanDrawEdge(vertex, previousRowVertex) &&
                            !HasPatch(patchRow, column - 1) && !HasPatch(patchRow, column))
                            DrawSegment(g, lineBase, line, vertex, previousRowVertex, showSegment, contour, gpu);
                    }
                }

                if (options.ShowVertices || pointsOnly)
                    DrawProjectedVertices(g, paint, selectedChannel, style, options, gpu);
            }
        }

        private void ProjectVertices(SamplePosition position, ColorPreset palette, SurfaceView.Projection camera)
        {
            for (int index = 0; index < positions.Length; index++)
            {
                int channel = grid.Channels[index];
                if (channel == SurfaceGrid.Missing)
                    continue;
                double unit = camera.Unit(channel == SurfaceGrid.Border ? 0 : recording.VoltageAt(position, channel));
                units[index] = unit;
                positions[index] = camera.Point(grid.X(index % grid.Columns), grid.Y(index / grid.Columns), camera.HeightAt(unit));
                colors[index] = palette.At(unit);
            }
        }

        public void DrawVertices(Graphics graphics, SamplePosition position, int selectedChannel, ColorPreset palette,
            SurfaceView.Projection camera, SurfaceStyle style, SurfaceDisplayOptions options, GpuSurfaceRenderer gpu = null)
        {
            if (!options.ShowVertices && style != SurfaceStyle.Points)
                return;
            PrepareGrid(style, options);
            ProjectVertices(position, palette, camera);
            using (var paint = gpu == null ? new SolidBrush(Theme.SceneText) : null)
                DrawProjectedVertices(graphics, paint, selectedChannel, style, options, gpu);
        }

        private static readonly Color MissingVertexColor = Color.FromArgb(238, 88, 181);

        private void DrawProjectedVertices(Graphics graphics, SolidBrush paint, int selectedChannel,
            SurfaceStyle style, SurfaceDisplayOptions options, GpuSurfaceRenderer gpu)
        {
            int count = options.MarkMissingVertices && !options.SkipEmptyChannels ?
                recording.Channels.Length : recording.InputChannelCount;
            float radius = style == SurfaceStyle.Points && count <= 196 ? 4.4f : 2.4f;
            bool drawBorder = options.ShowVertices;
            for (int channel = 0; channel < count; channel++)
            {
                int vertex = grid.VertexFor(recording.Channels[channel]);
                PointF point = positions[vertex];
                bool missing = channel >= recording.InputChannelCount;
                if (channel == selectedChannel)
                    continue;
                if (drawBorder)
                    DrawDot(graphics, paint, point, missing ? Theme.Scene : Theme.SceneMuted, radius, gpu);
                DrawDot(graphics, paint, point, missing ? MissingVertexColor : colors[vertex],
                    drawBorder ? radius - 0.8f : radius, gpu);
            }
            if (selectedChannel >= 0 && selectedChannel < count)
            {
                int vertex = grid.VertexFor(recording.Channels[selectedChannel]);
                PointF point = positions[vertex];
                Color color = selectedChannel >= recording.InputChannelCount ? MissingVertexColor : colors[vertex];
                if (drawBorder)
                    DrawSelection(graphics, paint, point, color, gpu);
                else
                    DrawDot(graphics, paint, point, color, radius + 1.6f, gpu);
            }
        }

        private void AddCorner(int[] corners, ref int count, int vertex)
        {
            if (grid.Channels[vertex] != SurfaceGrid.Missing)
                corners[count++] = vertex;
        }

        private bool IsBorder(int vertex) { return grid.Channels[vertex] == SurfaceGrid.Border; }

        private bool HasChannel(int a, int b, int c) { return !IsBorder(a) || !IsBorder(b) || !IsBorder(c); }

        private bool CanDrawEdge(int a, int b)
        {
            return grid.Channels[b] != SurfaceGrid.Missing && (!IsBorder(a) || !IsBorder(b));
        }

        private bool HasPatch(int row, int column)
        {
            return row >= 0 && column >= 0 && row < patches.GetLength(0) &&
                column < patches.GetLength(1) && patches[row, column] != null;
        }

        private void DrawPatch(Graphics g, SolidBrush paint, Pen seam, PathGradientBrush gradient,
            Patch patch, bool eastNearer, bool showGrid, Pen contour, ColorPreset palette, GpuSurfaceRenderer gpu)
        {
            if (patch.D < 0)
            {
                DrawTriangle(g, paint, seam, gradient, patch.A, patch.B, patch.C, false, showGrid, gpu);
                if (contour != null)
                    DrawContourTriangle(g, contour, patch.A, patch.B, patch.C, palette, gpu);
                return;
            }

            int a = patch.A;
            int b = patch.B;
            int c = patch.C;
            int d = patch.D;
            if (IsBorder(a) && IsBorder(c))
            {
                // Use the diagonal through the measured corner at the edge of the grid.
                a = patch.B;
                b = patch.C;
                c = patch.D;
                d = patch.A;
            }
            int firstCorner = eastNearer ? d : b;
            int nextCorner = eastNearer ? b : d;
            DrawTriangle(g, paint, seam, gradient, a, c, firstCorner, false, showGrid, gpu);
            if (contour != null)
                DrawContourTriangle(g, contour, a, c, firstCorner, palette, gpu);
            DrawTriangle(g, paint, seam, gradient, a, c, nextCorner, false, showGrid, gpu);
            if (contour != null)
                DrawContourTriangle(g, contour, a, c, nextCorner, palette, gpu);
        }

        private void DrawWirePatch(Graphics g, Pen pen, Patch patch, GpuSurfaceRenderer gpu)
        {
            Color a = colors[patch.A];
            Color b = colors[patch.B];
            Color c = colors[patch.C];
            Color d = colors[patch.D];
            Color center = Color.FromArgb((a.R + b.R + c.R + d.R + 2) / 4,
                (a.G + b.G + c.G + d.G + 2) / 4, (a.B + b.B + c.B + d.B + 2) / 4);
            Color color = Theme.Mix(center, Theme.SceneText, 0.26);
            if (IsBorder(patch.A) || IsBorder(patch.B) || IsBorder(patch.C) || IsBorder(patch.D))
            {
                DrawEdge(g, pen, patch.A, patch.B, true, color, gpu);
                DrawEdge(g, pen, patch.B, patch.C, true, color, gpu);
                DrawEdge(g, pen, patch.C, patch.D, true, color, gpu);
                DrawEdge(g, pen, patch.D, patch.A, true, color, gpu);
                return;
            }
            wirePath[0] = wirePath[4] = positions[patch.A];
            wirePath[1] = positions[patch.B];
            wirePath[2] = wirePath[5] = positions[patch.C];
            wirePath[3] = positions[patch.D];
            if (gpu == null)
            {
                pen.Color = color;
                g.DrawLines(pen, wirePath);
            }
            else
            {
                for (int index = 1; index < wirePath.Length; index++)
                    gpu.AddStroke(wirePath[index - 1], wirePath[index], WireWidth, color);
            }
        }

        private void DrawTriangle(Graphics g, SolidBrush paint, Pen seam, PathGradientBrush gradient,
            int a, int b, int c, bool wireframe, bool showGrid, GpuSurfaceRenderer gpu)
        {
            if (!HasChannel(a, b, c))
                return;
            SetTriangle(positions, colors, a, b, c);
            Color center = CenterColor();
            if (!wireframe)
                FillTriangle(g, paint, gradient, center, gpu);
            if (!showGrid)
                return;
            if (IsBorder(a) || IsBorder(b) || IsBorder(c))
            {
                Color color = wireframe ? Theme.Mix(center, Theme.SceneText, 0.26) : SeamColor;
                DrawEdge(g, seam, a, b, wireframe, color, gpu);
                DrawEdge(g, seam, b, c, wireframe, color, gpu);
                DrawEdge(g, seam, c, a, wireframe, color, gpu);
                return;
            }
            if (gpu == null)
            {
                if (wireframe)
                    seam.Color = Theme.Mix(center, Theme.SceneText, 0.26);
                g.DrawPolygon(seam, triangle);
            }
            else
            {
                Color color = wireframe ? Theme.Mix(center, Theme.SceneText, 0.26) : SeamColor;
                float width = wireframe ? WireWidth : SeamWidth;
                gpu.AddStroke(triangle[0], triangle[1], width, color);
                gpu.AddStroke(triangle[1], triangle[2], width, color);
                gpu.AddStroke(triangle[2], triangle[0], width, color);
            }
        }

        private void DrawEdge(Graphics g, Pen pen, int a, int b, bool wireframe, Color color, GpuSurfaceRenderer gpu)
        {
            if (!CanDrawEdge(a, b))
                return;
            if (wireframe && (IsBorder(a) || IsBorder(b)) &&
                a / grid.Columns != b / grid.Columns && a % grid.Columns != b % grid.Columns)
                return;
            if (gpu == null)
            {
                pen.Color = color;
                g.DrawLine(pen, positions[a], positions[b]);
            }
            else
                gpu.AddStroke(positions[a], positions[b], wireframe ? WireWidth : SeamWidth, color);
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

        private void FillTriangle(Graphics g, SolidBrush paint, PathGradientBrush gradient, Color center, GpuSurfaceRenderer gpu)
        {
            PointF first = triangle[0];
            PointF second = triangle[1];
            PointF third = triangle[2];
            double area = Math.Abs((second.X - first.X) * (third.Y - first.Y) -
                (second.Y - first.Y) * (third.X - first.X));
            if (area <= 0.8)
                return;
            bool shade = smoothFill && area > 8 && !NearFlat(center);
            if (gpu != null)
            {
                if (shade)
                    gpu.AddTriangle(first, second, third, vertexColors[0], vertexColors[1], vertexColors[2]);
                else
                    gpu.AddTriangle(first, second, third, center);
                return;
            }
            if (shade)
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

        private void DrawContourTriangle(Graphics g, Pen pen, int a, int b, int c, ColorPreset palette, GpuSurfaceRenderer gpu)
        {
            if (HasChannel(a, b, c))
            {
                double hiddenEdge = ContourLines.HiddenEdge(units[a], IsBorder(a), units[b], IsBorder(b), IsBorder(c));
                ContourLines.Triangle(g, pen, positions[a], positions[b], positions[c], units[a], units[b], units[c],
                    palette, gpu, hiddenEdge);
            }
        }

        private void DrawSegment(Graphics g, Pen lineBase, Pen line, int a, int b, bool showSegment, Pen contour,
            GpuSurfaceRenderer gpu)
        {
            PointF first = positions[a];
            PointF second = positions[b];
            if (Math.Abs(first.X - second.X) + Math.Abs(first.Y - second.Y) < 0.5f)
                return;
            if (showSegment)
            {
                if (gpu == null)
                {
                    g.DrawLine(lineBase, first, second);
                    using (var shading = new LinearGradientBrush(first, second, colors[a], colors[b]))
                    {
                        line.Brush = shading;
                        g.DrawLine(line, first, second);
                    }
                }
                else
                {
                    gpu.AddStroke(first, second, SegmentBaseWidth, SegmentBaseColor);
                    gpu.AddStroke(first, second, SegmentWidth, colors[a], colors[b]);
                }
            }
            if (contour != null)
                ContourLines.Profile(g, contour, first, second, units[a], units[b], gpu);
        }

        public static void DrawSelection(Graphics g, SolidBrush paint, PointF point, Color color, GpuSurfaceRenderer gpu = null)
        {
            DrawDot(g, paint, point, Theme.Text, 7f, gpu);
            DrawDot(g, paint, point, Theme.SceneText, 5.7f, gpu);
            DrawDot(g, paint, point, color, 3.9f, gpu);
        }

        private static void DrawDot(Graphics g, SolidBrush paint, PointF point, Color color, float radius, GpuSurfaceRenderer gpu)
        {
            if (gpu != null)
            {
                gpu.AddCircle(point, radius, color);
                return;
            }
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
