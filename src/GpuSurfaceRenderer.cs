using System;
using System.Drawing;
using System.Runtime.CompilerServices;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

namespace SpaceSignal
{
    // Direct3D draws into a reusable transparent bitmap for composition by the WinForms canvas.
    internal sealed unsafe partial class GpuSurfaceRenderer : IDisposable
    {
        private const long MultisamplePixelLimit = 2100000;
        private const int PaletteSteps = 1024;
        private const string Shader = @"
cbuffer HeightColors : register(b0)
{
    float4 Palette[1025];
    float4 Contours[10];
};

struct PixelInput
{
    float4 Position : SV_POSITION;
    float4 Color : COLOR0;
    float2 Coordinates : TEXCOORD0;
    float InnerRadius : TEXCOORD1;
};

PixelInput Project(float3 position : POSITION, float4 color : COLOR0, float2 coordinates : TEXCOORD0)
{
    PixelInput output;
    output.Position = float4(position, 1);
    output.Color = color;
    output.Coordinates = coordinates;
    output.InnerRadius = position.z;
    return output;
}

float4 Paint(PixelInput input) : SV_TARGET
{
    float distance = dot(input.Coordinates, input.Coordinates);
    float edge = max(fwidth(distance), 0.00001);
    float coverage = saturate((1 - distance) / edge + 0.5);
    if (input.InnerRadius > 0)
        coverage *= saturate((distance - input.InnerRadius * input.InnerRadius) / edge + 0.5);
    float alpha = coverage * input.Color.a;
    return float4(input.Color.rgb * alpha, alpha);
}

float4 PaintMountain(PixelInput input) : SV_TARGET
{
    float value = saturate(input.Coordinates.x);
    float4 color = Palette[(int)(value * 1024 + 0.5)];
    float level = value * 10;
    float2 gradient = float2(ddx(level), ddy(level));
    float halfWidth = min(0.30, 0.72 * length(gradient) * input.Coordinates.y);
    int first = (int)(input.Color.r * 255 + 0.5);
    int last = (int)(input.Color.g * 255 + 0.5);
    int nearest = (int)(level + 0.5);
    if (first > 0 && nearest >= first && nearest <= last && halfWidth > 0 && abs(level - nearest) <= halfWidth)
        return Contours[nearest];
    return float4(color.rgb * (1 - input.Color.b * 0.25), color.a);
}";

        private IntPtr device;
        private IntPtr context;
        private IntPtr pixelShader;
        private IntPtr mountainShader;
        private IntPtr paletteBuffer;
        private IntPtr vertexBuffer;
        private IntPtr targetView;
        private IntPtr targetTexture;
        private IntPtr depthView;
        private IntPtr resolvedTexture;
        private IntPtr readbackTexture;
        private Bitmap image;
        private Size targetSize;
        private int maxTextureSize;
        private int samples = 1;
        private Vertex[] vertices = new Vertex[1024];
        private int vertexCount;
        private int bufferCapacity;
        private Rectangle bounds;
        private float scaleX;
        private float scaleY;
        private float resolution;
        private float depthScale;
        private ColorPreset heightPalette;
        private ColorPreset uploadedPalette;
        private bool heightContours;

        private MapFn map;
        private UnmapFn unmap;
        private DrawFn draw;
        private ClearRenderTargetFn clearTarget;
        private ClearDepthFn clearDepth;
        private SetShaderFn setPixelShader;
        private CopyResourceFn copyResource;
        private ResolveFn resolve;

        private GpuSurfaceRenderer(string adapterName)
        {
            AdapterName = adapterName;
        }

        public string AdapterName { get; private set; }

        public static GpuSurfaceRenderer TryCreate(string adapterId)
        {
            bool automatic = string.IsNullOrEmpty(adapterId);
            foreach (GpuAdapter adapter in GpuAdapters.Discover())
            {
                if (!automatic && !string.Equals(adapter.Id, adapterId, StringComparison.OrdinalIgnoreCase))
                    continue;

                var renderer = new GpuSurfaceRenderer(adapter.Name);
                IntPtr native = IntPtr.Zero;
                bool ready = false;
                try
                {
                    native = GpuAdapters.Open(adapter);
                    if (native != IntPtr.Zero)
                    {
                        renderer.Initialize(native);
                        ready = true;
                        return renderer;
                    }
                }
                catch (ExternalException) { }
                catch (DllNotFoundException) { }
                catch (EntryPointNotFoundException) { }
                catch (BadImageFormatException) { }
                catch (OutOfMemoryException) { }
                finally
                {
                    Release(ref native);
                    if (!ready)
                        renderer.Dispose();
                }
            }
            return null;
        }

        public bool Begin(Rectangle region)
        {
            if (region.Width <= 0 || region.Height <= 0 || region.Width > maxTextureSize || region.Height > maxTextureSize)
                return false;

            bounds = region;
            scaleX = 2f / region.Width;
            scaleY = 2f / region.Height;
            resolution = 1;
            heightPalette = null;
            vertexCount = 0;
            return true;
        }

        public bool BeginMountain(Rectangle region, ColorPreset palette, bool showContours, bool playbackPerformance,
            double depthNormalization)
        {
            if (!Begin(region))
                return false;

            heightPalette = palette;
            heightContours = showContours;
            resolution = playbackPerformance ? 0.75f : 1f;
            depthScale = (float)depthNormalization;
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AddMountainTriangle(HeightVertex a, HeightVertex b, HeightVertex c, bool side)
        {
            uint paint = side ? 0x00FF0000u : 0u;
            if (heightContours)
            {
                double low = Math.Min(a.Value, Math.Min(b.Value, c.Value));
                double high = Math.Max(a.Value, Math.Max(b.Value, c.Value));
                double borderLevel = ContourLines.BorderLevel(a.Value, a.Border, b.Value, b.Border, c.Value, c.Border);
                int first, last;
                ContourLines.Levels(low, high, borderLevel, out first, out last);
                if (first <= last)
                    paint |= (uint)(first | (last << 8));
            }
            // Write straight into the upload array. Shared points have already been
            // projected into clip space, but contour limits belong to the triangle.
            if (vertexCount + 3 > vertices.Length)
                Array.Resize(ref vertices, vertices.Length * 2);
            int start = vertexCount;
            vertices[start] = new Vertex(a.X, a.Y, a.Z, paint, (float)a.Value, resolution);
            vertices[start + 1] = new Vertex(b.X, b.Y, b.Z, paint, (float)b.Value, resolution);
            vertices[start + 2] = new Vertex(c.X, c.Y, c.Z, paint, (float)c.Value, resolution);
            vertexCount = start + 3;
        }

        public void AddTriangle(PointF a, PointF b, PointF c, Color color)
        {
            uint rgba = PackColor(color);
            AppendTriangle(Project(a, rgba), Project(b, rgba), Project(c, rgba));
        }

        public void AddTriangle(PointF a, PointF b, PointF c, Color first, Color second, Color third)
        {
            AppendTriangle(Project(a, PackColor(first)), Project(b, PackColor(second)), Project(c, PackColor(third)));
        }

        public void AddQuad(PointF a, PointF b, PointF c, PointF d, Color color)
        {
            uint rgba = PackColor(color);
            AppendQuad(Project(a, rgba), Project(b, rgba), Project(c, rgba), Project(d, rgba));
        }

        public void AddStroke(PointF a, PointF b, float width, Color color)
        {
            AddStroke(a, b, width, color, color);
        }

        public void AddStroke(PointF a, PointF b, float width, Color first, Color second)
        {
            float dx = b.X - a.X;
            float dy = b.Y - a.Y;
            double length = Math.Sqrt(dx * dx + dy * dy);
            if (length < 0.001)
                return;

            float halfWidth = (float)(width / (2 * length));
            float x = -dy * halfWidth;
            float y = dx * halfWidth;
            uint firstColor = PackColor(first);
            uint secondColor = PackColor(second);
            AppendQuad(Project(new PointF(a.X + x, a.Y + y), firstColor), Project(new PointF(b.X + x, b.Y + y), secondColor),
                Project(new PointF(b.X - x, b.Y - y), secondColor), Project(new PointF(a.X - x, a.Y - y), firstColor));
        }

        public void AddCircle(PointF center, float radius, Color color)
        {
            AddRoundMark(center, radius, 0, color);
        }

        public void AddRing(PointF center, float radius, float width, Color color)
        {
            float outerRadius = radius + width / 2;
            AddRoundMark(center, outerRadius, Math.Max(0, radius - width / 2) / outerRadius, color);
        }

        private void AddRoundMark(PointF center, float radius, float innerRatio, Color color)
        {
            float extent = radius + 0.75f;
            float edge = extent / radius;
            uint rgba = PackColor(color);
            AppendQuad(Project(new PointF(center.X - extent, center.Y - extent), rgba, innerRatio, -edge, -edge),
                Project(new PointF(center.X + extent, center.Y - extent), rgba, innerRatio, edge, -edge),
                Project(new PointF(center.X + extent, center.Y + extent), rgba, innerRatio, edge, edge),
                Project(new PointF(center.X - extent, center.Y + extent), rgba, innerRatio, -edge, edge));
        }

        private void AppendTriangle(Vertex a, Vertex b, Vertex c)
        {
            if (vertexCount + 3 > vertices.Length)
                Array.Resize(ref vertices, vertices.Length * 2);
            vertices[vertexCount++] = a;
            vertices[vertexCount++] = b;
            vertices[vertexCount++] = c;
        }

        private void AppendQuad(Vertex a, Vertex b, Vertex c, Vertex d)
        {
            if (vertexCount + 6 > vertices.Length)
                Array.Resize(ref vertices, vertices.Length * 2);
            vertices[vertexCount++] = a;
            vertices[vertexCount++] = b;
            vertices[vertexCount++] = c;
            vertices[vertexCount++] = a;
            vertices[vertexCount++] = c;
            vertices[vertexCount++] = d;
        }

        // A worker owns the entire transparent frame. Read full-size output directly
        // into it before creating a Graphics, avoiding a clear and an extra alpha blend.
        public bool TryDrawFrame(Bitmap frame)
        {
            if (vertexCount > 0 && resolution == 1 && frame.Size == bounds.Size)
                return TryRender(frame);

            using (Graphics graphics = Graphics.FromImage(frame))
            {
                graphics.Clear(Color.Transparent);
                Theme.Prepare(graphics);
                graphics.TranslateTransform(-bounds.X, -bounds.Y);
                return TryDraw(graphics);
            }
        }

        public bool TryDraw(Graphics graphics)
        {
            if (vertexCount == 0)
                return true;

            if (!TryRender(null))
                return false;
            if (image.Size == bounds.Size)
                graphics.DrawImageUnscaled(image, bounds.Location);
            else
            {
                GraphicsState state = graphics.Save();
                try
                {
                    graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
                    graphics.PixelOffsetMode = PixelOffsetMode.Half;
                    graphics.DrawImage(image, bounds, 0, 0, image.Width, image.Height, GraphicsUnit.Pixel);
                }
                finally
                {
                    graphics.Restore(state);
                }
            }
            return true;
        }

        private bool TryRender(Bitmap destination)
        {
            try
            {
                PrepareTarget();
                if (destination == null && image == null)
                    image = new Bitmap(targetSize.Width, targetSize.Height, PixelFormat.Format32bppPArgb);
                UploadVertices();
                if (heightPalette != null)
                {
                    UploadPalette();
                    clearDepth(context, depthView, ClearDepthBuffer, 1, 0);
                }
                setPixelShader(context, heightPalette == null ? pixelShader : mountainShader, IntPtr.Zero, 0);

                float* transparent = stackalloc float[4];
                transparent[0] = transparent[1] = transparent[2] = transparent[3] = 0;
                clearTarget(context, targetView, transparent);
                draw(context, (uint)vertexCount, 0);
                IntPtr output = targetTexture;
                if (resolvedTexture != IntPtr.Zero)
                {
                    resolve(context, resolvedTexture, 0, targetTexture, 0, FormatBgra8);
                    output = resolvedTexture;
                }
                copyResource(context, readbackTexture, output);
                ReadPixels(destination ?? image);
            }
            catch (ExternalException) { return false; }
            catch (OutOfMemoryException) { return false; }
            catch (ArgumentException) { return false; }

            return true;
        }

        public void Dispose()
        {
            Release(ref context);
            ReleaseTarget();
            Release(ref vertexBuffer);
            Release(ref paletteBuffer);
            Release(ref pixelShader);
            Release(ref mountainShader);
            Release(ref device);
            maxTextureSize = 0;
        }

        private static uint PackColor(Color color)
        {
            return (uint)color.R | ((uint)color.G << 8) | ((uint)color.B << 16) | ((uint)color.A << 24);
        }

        private Vertex Project(PointF point, uint rgba, float depth = 0, float u = 0, float v = 0)
        {
            return new Vertex((point.X - bounds.X) * scaleX - 1f, 1f - (point.Y - bounds.Y) * scaleY, depth, rgba, u, v);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public HeightVertex ProjectHeight(PointF point, double depth, double value, bool border)
        {
            return new HeightVertex((point.X - bounds.X) * scaleX - 1f, 1f - (point.Y - bounds.Y) * scaleY,
                0.5f - (float)depth * depthScale, value, border);
        }

        private void Initialize(IntPtr adapter)
        {
            int featureLevel;
            // An explicit DXGI adapter requires D3D_DRIVER_TYPE_UNKNOWN (0).
            Check(D3D11CreateDevice(adapter, 0, IntPtr.Zero, CreateBgraSupport, IntPtr.Zero, 0, 7,
                out device, out featureLevel, out context));
            if (featureLevel < 0xA000)
                throw new ExternalException("Direct3D feature level 10.0 is required.");
            maxTextureSize = featureLevel >= 0xB000 ? 16384 : 8192;

            uint qualityLevels;
            var checkSamples = Entry<CheckSamplesFn>(device, DeviceCheckSamples);
            if (checkSamples(device, FormatBgra8, 4, out qualityLevels) >= 0 && qualityLevels > 0 &&
                checkSamples(device, FormatDepth, 4, out qualityLevels) >= 0 && qualityLevels > 0)
                samples = 4;

            byte[] source = Encoding.ASCII.GetBytes(Shader);
            CreateShaders(source);
            SetStates();

            map = Entry<MapFn>(context, ContextMap);
            unmap = Entry<UnmapFn>(context, ContextUnmap);
            draw = Entry<DrawFn>(context, ContextDraw);
            clearTarget = Entry<ClearRenderTargetFn>(context, ContextClearRenderTarget);
            clearDepth = Entry<ClearDepthFn>(context, ContextClearDepth);
            setPixelShader = Entry<SetShaderFn>(context, ContextSetPixelShader);
            copyResource = Entry<CopyResourceFn>(context, ContextCopyResource);
            resolve = Entry<ResolveFn>(context, ContextResolve);
        }

        private void CreateShaders(byte[] source)
        {
            IntPtr vertex = IntPtr.Zero;
            IntPtr layout = IntPtr.Zero;
            IntPtr vertexCode = IntPtr.Zero;
            IntPtr pixelCode = IntPtr.Zero;
            IntPtr mountainCode = IntPtr.Zero;
            IntPtr positionName = IntPtr.Zero;
            IntPtr colorName = IntPtr.Zero;
            IntPtr coordinateName = IntPtr.Zero;
            try
            {
                vertexCode = Compile(source, "Project", "vs_4_0");
                pixelCode = Compile(source, "Paint", "ps_4_0");
                mountainCode = Compile(source, "PaintMountain", "ps_4_0");
                IntPtr vertexBytes = Entry<BlobPointerFn>(vertexCode, 3)(vertexCode);
                UIntPtr vertexLength = Entry<BlobSizeFn>(vertexCode, 4)(vertexCode);
                Check(Entry<CreateShaderFn>(device, DeviceCreateVertexShader)(device, vertexBytes, vertexLength,
                    IntPtr.Zero, out vertex));
                var createPixel = Entry<CreateShaderFn>(device, DeviceCreatePixelShader);
                CreatePixelShader(createPixel, pixelCode, out pixelShader);
                CreatePixelShader(createPixel, mountainCode, out mountainShader);

                positionName = Marshal.StringToHGlobalAnsi("POSITION");
                colorName = Marshal.StringToHGlobalAnsi("COLOR");
                coordinateName = Marshal.StringToHGlobalAnsi("TEXCOORD");
                InputElement* elements = stackalloc InputElement[3];
                elements[0] = new InputElement { Semantic = positionName, Format = FormatFloat3 };
                elements[1] = new InputElement { Semantic = colorName, Format = FormatRgba8, ByteOffset = 12 };
                elements[2] = new InputElement { Semantic = coordinateName, Format = FormatFloat2, ByteOffset = 16 };
                Check(Entry<CreateInputLayoutFn>(device, DeviceCreateInputLayout)(device, elements, 3,
                    vertexBytes, vertexLength, out layout));

                Entry<SetShaderFn>(context, ContextSetVertexShader)(context, vertex, IntPtr.Zero, 0);
                Entry<SetObjectFn>(context, ContextSetLayout)(context, layout);
                Entry<SetTopologyFn>(context, ContextSetTopology)(context, TriangleList);
            }
            finally
            {
                if (positionName != IntPtr.Zero)
                    Marshal.FreeHGlobal(positionName);
                if (colorName != IntPtr.Zero)
                    Marshal.FreeHGlobal(colorName);
                if (coordinateName != IntPtr.Zero)
                    Marshal.FreeHGlobal(coordinateName);
                Release(ref vertex);
                Release(ref layout);
                Release(ref vertexCode);
                Release(ref pixelCode);
                Release(ref mountainCode);
            }
        }

        private void CreatePixelShader(CreateShaderFn create, IntPtr code, out IntPtr shader)
        {
            IntPtr bytes = Entry<BlobPointerFn>(code, 3)(code);
            UIntPtr length = Entry<BlobSizeFn>(code, 4)(code);
            Check(create(device, bytes, length, IntPtr.Zero, out shader));
        }

        private void SetStates()
        {
            IntPtr rasterState = IntPtr.Zero;
            IntPtr blendState = IntPtr.Zero;
            try
            {
                var raster = new RasterizerDescription { Fill = FillSolid, Cull = CullNone, DepthClip = 1, Multisample = 1 };
                Check(Entry<CreateRasterizerFn>(device, DeviceCreateRasterizer)(device, ref raster, out rasterState));
                Entry<SetObjectFn>(context, ContextSetRasterizer)(context, rasterState);

                var blend = new BlendDescription
                {
                    Target0 = new TargetBlend
                    {
                        Enabled = 1, Source = BlendOne, Destination = BlendInverseSourceAlpha, Operation = BlendAdd,
                        SourceAlpha = BlendOne, DestinationAlpha = BlendInverseSourceAlpha, AlphaOperation = BlendAdd,
                        WriteMask = 15
                    }
                };
                Check(Entry<CreateBlendFn>(device, DeviceCreateBlend)(device, ref blend, out blendState));
                Entry<SetBlendFn>(context, ContextSetBlend)(context, blendState, IntPtr.Zero, uint.MaxValue);
            }
            finally
            {
                Release(ref rasterState);
                Release(ref blendState);
            }
        }

        private void PrepareTarget()
        {
            Size size = new Size(Math.Max(1, (int)(bounds.Width * resolution)), Math.Max(1, (int)(bounds.Height * resolution)));
            bool needsDepth = heightPalette != null;
            if (targetSize == size && (depthView != IntPtr.Zero) == needsDepth)
                return;

            var setTargets = Entry<SetTargetsFn>(context, ContextSetTargets);
            setTargets(context, 0, null, IntPtr.Zero);
            ReleaseTarget();

            // Full-screen 4K should not require a multisampled texture four times its size.
            int sampleCount = (long)size.Width * size.Height <= MultisamplePixelLimit && resolution == 1 ? samples : 1;
            targetTexture = CreateTexture(size, FormatBgra8, sampleCount, UsageDefault, BindRenderTarget, 0);
            if (sampleCount > 1)
                resolvedTexture = CreateTexture(size, FormatBgra8, 1, UsageDefault, 0, 0);
            readbackTexture = CreateTexture(size, FormatBgra8, 1, UsageStaging, 0, CpuAccessRead);
            Check(Entry<CreateViewFn>(device, DeviceCreateRenderTarget)(device, targetTexture, IntPtr.Zero, out targetView));
            if (needsDepth)
            {
                IntPtr depthTexture = CreateTexture(size, FormatDepth, sampleCount, UsageDefault, BindDepthStencil, 0);
                try
                {
                    Check(Entry<CreateViewFn>(device, DeviceCreateDepthStencil)(device, depthTexture, IntPtr.Zero, out depthView));
                }
                finally
                {
                    Release(ref depthTexture);
                }
            }
            IntPtr view = targetView;
            setTargets(context, 1, &view, depthView);

            // GDI+ draws colored shapes around integer pixel centers. The software height raster uses half-pixel centers.
            float origin = needsDepth ? 0 : 0.5f;
            var viewport = new Viewport { Left = origin, Top = origin, Width = size.Width, Height = size.Height, MaxDepth = 1 };
            Entry<SetViewportsFn>(context, ContextSetViewports)(context, 1, ref viewport);
            targetSize = size;
        }

        private IntPtr CreateTexture(Size size, uint format, int sampleCount, uint usage, uint bind, uint access)
        {
            var description = new TextureDescription
            {
                Width = (uint)size.Width, Height = (uint)size.Height, MipLevels = 1, ArraySize = 1,
                Format = format, SampleCount = (uint)sampleCount, Usage = usage, Bind = bind, Access = access
            };
            IntPtr texture;
            Check(Entry<CreateTextureFn>(device, DeviceCreateTexture)(device, ref description, IntPtr.Zero, out texture));
            return texture;
        }

        private void UploadVertices()
        {
            if (bufferCapacity < vertexCount)
                ResizeBuffers();

            MappedResource mapped;
            Check(map(context, vertexBuffer, 0, MapWriteDiscard, 0, out mapped));
            try
            {
                fixed (Vertex* data = vertices)
                    Buffer.MemoryCopy(data, mapped.Data.ToPointer(), bufferCapacity * sizeof(Vertex), vertexCount * sizeof(Vertex));
            }
            finally
            {
                unmap(context, vertexBuffer, 0);
            }
        }

        private void ResizeBuffers()
        {
            Release(ref vertexBuffer);
            var vertexDescription = new BufferDescription
            {
                ByteWidth = (uint)(vertices.Length * sizeof(Vertex)), Usage = UsageDynamic, Bind = BindVertexBuffer,
                Access = CpuAccessWrite
            };
            Check(Entry<CreateBufferFn>(device, DeviceCreateBuffer)(device, ref vertexDescription, IntPtr.Zero, out vertexBuffer));

            IntPtr buffer = vertexBuffer;
            uint stride = (uint)sizeof(Vertex);
            uint offset = 0;
            Entry<SetVertexBuffersFn>(context, ContextSetVertexBuffers)(context, 0, 1, &buffer, &stride, &offset);
            bufferCapacity = vertices.Length;
        }

        private void UploadPalette()
        {
            if (uploadedPalette == heightPalette)
                return;

            // HLSL stores a palette entry in one 16-byte register.
            var values = new float[(PaletteSteps + 1 + ContourLines.Divisions) * 4];
            if (paletteBuffer == IntPtr.Zero)
            {
                var description = new BufferDescription { ByteWidth = (uint)(values.Length * sizeof(float)), Bind = BindConstants };
                Check(Entry<CreateBufferFn>(device, DeviceCreateBuffer)(device, ref description, IntPtr.Zero, out paletteBuffer));
                IntPtr buffer = paletteBuffer;
                Entry<SetConstantsFn>(context, ContextSetPixelConstants)(context, 0, 1, &buffer);
            }

            for (int index = 0; index <= PaletteSteps; index++)
                StoreColor(values, index, heightPalette.At(index / (double)PaletteSteps));
            for (int level = 1; level < ContourLines.Divisions; level++)
                StoreColor(values, PaletteSteps + 1 + level, ContourLines.Ink(heightPalette.At(level / (double)ContourLines.Divisions)));

            fixed (float* data = values)
                Entry<UpdateResourceFn>(context, ContextUpdateResource)(context, paletteBuffer, 0, IntPtr.Zero, (IntPtr)data, 0, 0);
            uploadedPalette = heightPalette;
        }

        private static void StoreColor(float[] values, int index, Color color)
        {
            int offset = index * 4;
            float alpha = color.A / 255f;
            values[offset] = color.R / 255f * alpha;
            values[offset + 1] = color.G / 255f * alpha;
            values[offset + 2] = color.B / 255f * alpha;
            values[offset + 3] = alpha;
        }

        private void ReadPixels(Bitmap destinationImage)
        {
            MappedResource mapped;
            Check(map(context, readbackTexture, 0, MapRead, 0, out mapped));
            try
            {
                var area = new Rectangle(Point.Empty, targetSize);
                BitmapData pixels = destinationImage.LockBits(area, ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                try
                {
                    int rowBytes = area.Width * 4;
                    byte* source = (byte*)mapped.Data;
                    byte* destination = (byte*)pixels.Scan0;
                    if (mapped.RowPitch == rowBytes && pixels.Stride == rowBytes)
                    {
                        long size = (long)rowBytes * area.Height;
                        Buffer.MemoryCopy(source, destination, size, size);
                    }
                    else
                    {
                        for (int row = 0; row < area.Height; row++)
                            Buffer.MemoryCopy(source + row * (long)mapped.RowPitch, destination + row * (long)pixels.Stride,
                                Math.Abs(pixels.Stride), rowBytes);
                    }
                }
                finally
                {
                    destinationImage.UnlockBits(pixels);
                }
            }
            finally
            {
                unmap(context, readbackTexture, 0);
            }
        }

        private void ReleaseTarget()
        {
            targetSize = Size.Empty;
            Release(ref targetView);
            Release(ref depthView);
            Release(ref targetTexture);
            Release(ref resolvedTexture);
            Release(ref readbackTexture);
            if (image != null)
            {
                image.Dispose();
                image = null;
            }
        }

        private static IntPtr Compile(byte[] source, string entry, string target)
        {
            IntPtr code = IntPtr.Zero;
            IntPtr error = IntPtr.Zero;
            try
            {
                int result = D3DCompile(source, (UIntPtr)source.Length, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                    entry, target, 0, 0, out code, out error);
                if (result < 0)
                {
                    string message = error == IntPtr.Zero ? "Cannot compile the drawing shaders." :
                        Marshal.PtrToStringAnsi(Entry<BlobPointerFn>(error, 3)(error));
                    throw new ExternalException(message, result);
                }
                IntPtr compiled = code;
                code = IntPtr.Zero;
                return compiled;
            }
            finally
            {
                Release(ref code);
                Release(ref error);
            }
        }

        public struct HeightVertex
        {
            public readonly float X, Y, Z;
            public readonly double Value;
            public readonly bool Border;

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public HeightVertex(float x, float y, float z, double value, bool border)
            {
                X = x;
                Y = y;
                Z = z;
                Value = value;
                Border = border;
            }
        }
    }
}
