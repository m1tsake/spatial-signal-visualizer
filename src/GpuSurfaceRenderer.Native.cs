using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace SpaceSignal
{
    internal sealed unsafe partial class GpuSurfaceRenderer
    {
        private const uint FormatFloat3 = 6;
        private const uint FormatFloat2 = 16;
        private const uint FormatRgba8 = 28;
        private const uint FormatDepth = 40;
        private const uint FormatBgra8 = 87;
        private const uint CreateBgraSupport = 0x20;
        private const uint UsageDefault = 0;
        private const uint UsageDynamic = 2;
        private const uint UsageStaging = 3;
        private const uint BindVertexBuffer = 1;
        private const uint BindConstants = 4;
        private const uint BindRenderTarget = 0x20;
        private const uint BindDepthStencil = 0x40;
        private const uint ClearDepthBuffer = 1;
        private const uint CpuAccessWrite = 0x10000;
        private const uint CpuAccessRead = 0x20000;
        private const uint MapRead = 1;
        private const uint MapWriteDiscard = 4;
        private const uint FillSolid = 3;
        private const uint CullNone = 1;
        private const uint BlendOne = 2;
        private const uint BlendInverseSourceAlpha = 6;
        private const uint BlendAdd = 1;
        private const uint TriangleList = 4;

        // Slot numbers include the inherited IUnknown and ID3D11DeviceChild methods in d3d11.h.
        private const int DeviceCreateBuffer = 3;
        private const int DeviceCreateTexture = 5;
        private const int DeviceCreateRenderTarget = 9;
        private const int DeviceCreateDepthStencil = 10;
        private const int DeviceCreateInputLayout = 11;
        private const int DeviceCreateVertexShader = 12;
        private const int DeviceCreatePixelShader = 15;
        private const int DeviceCreateBlend = 20;
        private const int DeviceCreateRasterizer = 22;
        private const int DeviceCheckSamples = 30;

        private const int ContextSetPixelShader = 9;
        private const int ContextSetVertexShader = 11;
        private const int ContextDraw = 13;
        private const int ContextMap = 14;
        private const int ContextUnmap = 15;
        private const int ContextSetPixelConstants = 16;
        private const int ContextSetLayout = 17;
        private const int ContextSetVertexBuffers = 18;
        private const int ContextSetTopology = 24;
        private const int ContextSetTargets = 33;
        private const int ContextSetBlend = 35;
        private const int ContextSetRasterizer = 43;
        private const int ContextSetViewports = 44;
        private const int ContextCopyResource = 47;
        private const int ContextUpdateResource = 48;
        private const int ContextClearRenderTarget = 50;
        private const int ContextClearDepth = 53;
        private const int ContextResolve = 57;

        [DllImport("d3d11.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int D3D11CreateDevice(IntPtr adapter, uint driverType, IntPtr software, uint flags,
            IntPtr featureLevels, uint featureLevelCount, uint sdkVersion, out IntPtr device, out int featureLevel,
            out IntPtr context);

        [DllImport("d3dcompiler_47.dll", ExactSpelling = true, CharSet = CharSet.Ansi)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int D3DCompile(byte[] source, UIntPtr length, IntPtr name, IntPtr defines,
            IntPtr include, string entry, string target, uint flags, uint effectFlags, out IntPtr code, out IntPtr errors);

        private static T Entry<T>(IntPtr instance, int slot) where T : class
        {
            IntPtr address = Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), slot * IntPtr.Size);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(address, typeof(T));
        }

        private static void Check(int result)
        {
            if (result < 0)
                throw new ExternalException("Direct3D 11 failed.", result);
        }

        private static void Release(ref IntPtr instance)
        {
            if (instance != IntPtr.Zero)
            {
                Marshal.Release(instance);
                instance = IntPtr.Zero;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Vertex
        {
            public readonly float X, Y, Z;
            public readonly uint Color;
            public readonly float U, V;

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public Vertex(float x, float y, float z, uint color, float u, float v)
            {
                X = x;
                Y = y;
                Z = z;
                Color = color;
                U = u;
                V = v;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct InputElement
        {
            public IntPtr Semantic;
            public uint SemanticIndex, Format, Slot, ByteOffset, Classification, InstanceStepRate;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RasterizerDescription
        {
            public uint Fill, Cull;
            public int FrontCounterClockwise, DepthBias;
            public float DepthBiasClamp, SlopeScaledDepthBias;
            public int DepthClip, Scissor, Multisample, AntialiasedLine;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TargetBlend
        {
            public int Enabled;
            public uint Source, Destination, Operation, SourceAlpha, DestinationAlpha, AlphaOperation;
            public byte WriteMask;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BlendDescription
        {
            public int AlphaToCoverage, IndependentBlend;
            public TargetBlend Target0, Target1, Target2, Target3, Target4, Target5, Target6, Target7;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Viewport
        {
            public float Left, Top, Width, Height, MinDepth, MaxDepth;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TextureDescription
        {
            public uint Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality, Usage, Bind, Access, Miscellaneous;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BufferDescription
        {
            public uint ByteWidth, Usage, Bind, Access, Miscellaneous, StructureStride;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MappedResource
        {
            public IntPtr Data;
            public uint RowPitch, DepthPitch;
        }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr BlobPointerFn(IntPtr blob);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate UIntPtr BlobSizeFn(IntPtr blob);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int CheckSamplesFn(IntPtr device, uint format, uint count, out uint levels);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int CreateShaderFn(IntPtr device, IntPtr code, UIntPtr length, IntPtr classes, out IntPtr shader);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int CreateInputLayoutFn(IntPtr device, InputElement* elements, uint count, IntPtr vertexCode,
            UIntPtr length, out IntPtr layout);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int CreateRasterizerFn(IntPtr device, ref RasterizerDescription state, out IntPtr rasterizer);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int CreateBlendFn(IntPtr device, ref BlendDescription description, out IntPtr blend);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int CreateTextureFn(IntPtr device, ref TextureDescription description, IntPtr initial, out IntPtr texture);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int CreateViewFn(IntPtr device, IntPtr texture, IntPtr description, out IntPtr view);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int CreateBufferFn(IntPtr device, ref BufferDescription description, IntPtr initial,
            out IntPtr buffer);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void SetShaderFn(IntPtr context, IntPtr shader, IntPtr classes, uint classCount);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void SetObjectFn(IntPtr context, IntPtr state);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void SetTopologyFn(IntPtr context, uint topology);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void SetTargetsFn(IntPtr context, uint count, IntPtr* views, IntPtr depth);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void SetBlendFn(IntPtr context, IntPtr blend, IntPtr blendFactor, uint mask);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void SetViewportsFn(IntPtr context, uint count, ref Viewport viewport);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void SetVertexBuffersFn(IntPtr context, uint start, uint count, IntPtr* buffers, uint* strides,
            uint* offsets);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void SetConstantsFn(IntPtr context, uint start, uint count, IntPtr* buffers);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int MapFn(IntPtr context, IntPtr resource, uint subresource, uint type, uint flags,
            out MappedResource mapped);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void UnmapFn(IntPtr context, IntPtr resource, uint subresource);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void DrawFn(IntPtr context, uint count, uint start);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void ClearRenderTargetFn(IntPtr context, IntPtr view, float* color);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void ClearDepthFn(IntPtr context, IntPtr view, uint flags, float depth, byte stencil);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void CopyResourceFn(IntPtr context, IntPtr destination, IntPtr source);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void UpdateResourceFn(IntPtr context, IntPtr destination, uint subresource, IntPtr area,
            IntPtr data, uint rowPitch, uint depthPitch);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void ResolveFn(IntPtr context, IntPtr destination, uint destinationIndex, IntPtr source,
            uint sourceIndex, uint format);
    }
}
