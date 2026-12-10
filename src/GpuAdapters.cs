using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;

namespace SpaceSignal
{
    internal sealed class GpuAdapter
    {
        public string Id { get; private set; }
        public string Name { get; private set; }

        public GpuAdapter(string id, string name)
        {
            Id = id;
            Name = name;
        }
    }

    internal static class GpuAdapters
    {
        private static readonly Guid Factory1Id = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
        private static readonly Guid Factory6Id = new Guid("c1b6694f-ff09-44a9-b03c-77900a0a1d17");
        private static readonly Guid Adapter1Id = new Guid("29038f61-3839-4626-91fd-086879011a05");

        // COM method indices include the inherited IUnknown and DXGI methods.
        private const int EnumAdapters1Slot = 12;
        private const int EnumAdapterByGpuPreferenceSlot = 29;
        private const int GetDesc1Slot = 10;
        private const uint HighPerformance = 2;

        private const uint DxgiRemoteOrSoftware = (1u << 0) | (1u << 1);
        private const uint RenderSupported = 1u << 0;
        private const uint SoftwareDevice = 1u << 2;
        private const uint IndirectDisplayDevice = 1u << 6;
        private const uint ParavirtualizedDevice = 1u << 7;
        private const uint ComputeOnlyDevice = 1u << 11;
        private const int QueryAdapterType = 15;
        private const int QueryAdapterAddress = 6;
        private const int QueryPhysicalAdapterPnpKey = 41;
        private const uint HardwarePnpKey = 1;
        private const int DescriptionLength = 128;

        private static readonly string[] VirtualNames =
        {
            "virtual", "remote display", "vmware", "hyper-v", "parallels", "virtio",
            "qxl", "displaylink", "oray", "todesk", "mumu", "basic render",
            "basic display", "software adapter"
        };

        public static GpuAdapter[] Discover()
        {
            var adapters = new List<GpuAdapter>();
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var candidate in Enumerate())
            {
                if (ids.Add(candidate.Adapter.Id))
                    adapters.Add(candidate.Adapter);
            }
            return LabelDuplicateNames(adapters);
        }

        // The caller owns the returned IDXGIAdapter1 reference.
        public static IntPtr Open(GpuAdapter adapter)
        {
            if (adapter == null || string.IsNullOrEmpty(adapter.Id))
                return IntPtr.Zero;

            foreach (var candidate in Enumerate())
            {
                if (string.Equals(candidate.Adapter.Id, adapter.Id, StringComparison.OrdinalIgnoreCase))
                {
                    Marshal.AddRef(candidate.Pointer);
                    return candidate.Pointer;
                }
            }
            return IntPtr.Zero;
        }

        private static GpuAdapter[] LabelDuplicateNames(List<GpuAdapter> adapters)
        {
            GpuAdapter[] result = adapters.ToArray();
            for (int index = 0; index < result.Length; index++)
            {
                GpuAdapter adapter = result[index];
                int count = 0;
                int number = 1;
                foreach (GpuAdapter other in adapters)
                {
                    if (!string.Equals(other.Name, adapter.Name, StringComparison.OrdinalIgnoreCase))
                        continue;
                    count++;
                    if (string.CompareOrdinal(other.Id, adapter.Id) < 0)
                        number++;
                }
                if (count > 1)
                    result[index] = new GpuAdapter(adapter.Id,
                        adapter.Name + " (" + number.ToString(CultureInfo.InvariantCulture) + ")");
            }
            return result;
        }

        private static IEnumerable<Candidate> Enumerate()
        {
            IntPtr factory = CreateFactory();
            if (factory == IntPtr.Zero)
                yield break;

            IntPtr preferenceFactory = IntPtr.Zero;
            try
            {
                Guid preferenceId = Factory6Id;
                Guid adapterId = Adapter1Id;
                var enumAdapters = (EnumAdapters1)Method(factory, EnumAdapters1Slot, typeof(EnumAdapters1));
                EnumAdapterByGpuPreference enumPreferred = null;
                if (Marshal.QueryInterface(factory, ref preferenceId, out preferenceFactory) >= 0 &&
                    preferenceFactory != IntPtr.Zero)
                {
                    enumPreferred = (EnumAdapterByGpuPreference)Method(preferenceFactory,
                        EnumAdapterByGpuPreferenceSlot, typeof(EnumAdapterByGpuPreference));
                }

                for (uint index = 0; ; index++)
                {
                    IntPtr pointer = IntPtr.Zero;
                    try
                    {
                        if (enumPreferred != null &&
                            enumPreferred(preferenceFactory, index, HighPerformance, ref adapterId, out pointer) < 0)
                        {
                            if (index != 0)
                                yield break;
                            Release(pointer);
                            pointer = IntPtr.Zero;
                            enumPreferred = null;
                        }
                        if (enumPreferred == null && enumAdapters(factory, index, out pointer) < 0)
                            yield break;
                        if (pointer == IntPtr.Zero)
                            yield break;

                        GpuAdapter adapter = Describe(pointer);
                        if (adapter != null)
                            yield return new Candidate(adapter, pointer);
                    }
                    finally
                    {
                        Release(pointer);
                    }
                }
            }
            finally
            {
                Release(preferenceFactory);
                Release(factory);
            }
        }

        private static IntPtr CreateFactory()
        {
            try
            {
                Guid id = Factory1Id;
                IntPtr factory;
                if (CreateDXGIFactory1(ref id, out factory) >= 0)
                    return factory;
                Release(factory);
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
            return IntPtr.Zero;
        }

        private static unsafe GpuAdapter Describe(IntPtr pointer)
        {
            var getDescription = (GetDesc1)Method(pointer, GetDesc1Slot, typeof(GetDesc1));
            AdapterDescription description;
            if (getDescription(pointer, out description) < 0 ||
                (description.Flags & DxgiRemoteOrSoftware) != 0)
                return null;

            int length = 0;
            while (length < DescriptionLength && description.Name[length] != 0)
                length++;
            string name = new string((char*)description.Name, 0, length).Trim();
            if (name.Length == 0)
                return null;
            foreach (string virtualName in VirtualNames)
            {
                if (name.IndexOf(virtualName, StringComparison.OrdinalIgnoreCase) >= 0)
                    return null;
            }

            string id = HardwareId(description);
            return id == null ? null : new GpuAdapter(id, name);
        }

        private static unsafe string HardwareId(AdapterDescription description)
        {
            // A LUID identifies the DXGI adapter only for the current boot.
            var opened = new OpenAdapter { Luid = description.Luid };
            try
            {
                if (D3DKMTOpenAdapterFromLuid(ref opened) < 0 || opened.Handle == 0)
                    return null;
            }
            catch (DllNotFoundException) { return null; }
            catch (EntryPointNotFoundException) { return null; }

            try
            {
                uint type = 0;
                const uint excluded = SoftwareDevice | IndirectDisplayDevice | ParavirtualizedDevice | ComputeOnlyDevice;
                if (Query(opened.Handle, QueryAdapterType, &type, sizeof(uint)) < 0 ||
                    (type & RenderSupported) == 0 || (type & excluded) != 0)
                    return null;

                string instance = ReadPnpInstance(opened.Handle);
                if (instance != null)
                {
                    // PCI includes external PCIe GPUs, while ACPI also covers integrated SoC graphics.
                    if (instance.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase) ||
                        instance.StartsWith(@"ACPI\", StringComparison.OrdinalIgnoreCase))
                        return "pnp:" + instance.ToUpperInvariant();
                    return null;
                }

                // Before WDDM 2.2 the physical PnP key may be unavailable. In that case, keep
                // separate cards of the same model distinct using their PCI bus address.
                var address = new AdapterAddress();
                if (Query(opened.Handle, QueryAdapterAddress, &address, sizeof(AdapterAddress)) < 0 ||
                    address.Bus > 255 || address.Device > 31 || address.Function > 7)
                    return null;
                return string.Format(CultureInfo.InvariantCulture,
                    "pci:{0:X4}:{1:X4}:{2:X8}:{3:X2}@{4:X2}:{5:X2}.{6}",
                    description.VendorId, description.DeviceId, description.SubSystemId, description.Revision,
                    address.Bus, address.Device, address.Function);
            }
            finally
            {
                D3DKMTCloseAdapter(ref opened.Handle);
            }
        }

        private static unsafe string ReadPnpInstance(uint adapter)
        {
            const int capacity = 512;
            char* buffer = stackalloc char[capacity];
            uint size = capacity;
            var key = new PhysicalPnpKey
            {
                Type = HardwarePnpKey,
                Destination = ((UIntPtr)buffer).ToUInt64(),
                Capacity = ((UIntPtr)(&size)).ToUInt64()
            };
            if (Query(adapter, QueryPhysicalAdapterPnpKey, &key, sizeof(PhysicalPnpKey)) < 0 ||
                size == 0 || size > capacity)
                return null;

            // The hardware key is an NT registry path under Enum\<bus>\<device>\<instance>.
            string path = new string(buffer, 0, (int)size).TrimEnd('\0');
            const string enumKey = @"\Enum\";
            int start = path.IndexOf(enumKey, StringComparison.OrdinalIgnoreCase);
            if (start < 0)
                return null;
            string[] parts = path.Substring(start + enumKey.Length).Split('\\');
            if (parts.Length < 3 || parts[0].Length == 0 || parts[1].Length == 0 || parts[2].Length == 0)
                return null;
            return parts[0] + "\\" + parts[1] + "\\" + parts[2];
        }

        private static unsafe int Query(uint adapter, int type, void* data, int size)
        {
            var request = new AdapterQuery { Handle = adapter, Type = type, Data = data, Size = (uint)size };
            return D3DKMTQueryAdapterInfo(ref request);
        }

        private static Delegate Method(IntPtr pointer, int slot, Type delegateType)
        {
            IntPtr vtable = Marshal.ReadIntPtr(pointer);
            return Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(vtable, slot * IntPtr.Size), delegateType);
        }

        private static void Release(IntPtr pointer)
        {
            if (pointer != IntPtr.Zero)
                Marshal.Release(pointer);
        }

        [DllImport("dxgi.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int CreateDXGIFactory1(ref Guid id, out IntPtr factory);

        [DllImport("gdi32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int D3DKMTOpenAdapterFromLuid(ref OpenAdapter adapter);

        [DllImport("gdi32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int D3DKMTCloseAdapter(ref uint adapter);

        [DllImport("gdi32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int D3DKMTQueryAdapterInfo(ref AdapterQuery request);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int EnumAdapters1(IntPtr factory, uint index, out IntPtr adapter);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int EnumAdapterByGpuPreference(IntPtr factory, uint index, uint preference,
            ref Guid interfaceId, out IntPtr adapter);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetDesc1(IntPtr adapter, out AdapterDescription description);

        [StructLayout(LayoutKind.Sequential)]
        private struct Luid
        {
            public uint LowPart;
            public int HighPart;
        }

        [StructLayout(LayoutKind.Sequential)]
        private unsafe struct AdapterDescription
        {
            public fixed ushort Name[DescriptionLength];
            public uint VendorId;
            public uint DeviceId;
            public uint SubSystemId;
            public uint Revision;
            public UIntPtr DedicatedVideoMemory;
            public UIntPtr DedicatedSystemMemory;
            public UIntPtr SharedSystemMemory;
            public Luid Luid;
            public uint Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct OpenAdapter
        {
            public Luid Luid;
            public uint Handle;
        }

        [StructLayout(LayoutKind.Sequential)]
        private unsafe struct AdapterQuery
        {
            public uint Handle;
            public int Type;
            public void* Data;
            public uint Size;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PhysicalPnpKey
        {
            public uint PhysicalAdapterIndex;
            public uint Type;
            // The driver query uses 64-bit pointer slots, including in a WOW64 process.
            public ulong Destination;
            public ulong Capacity;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct AdapterAddress
        {
            public uint Bus;
            public uint Device;
            public uint Function;
        }

        private struct Candidate
        {
            public readonly GpuAdapter Adapter;
            public readonly IntPtr Pointer;

            public Candidate(GpuAdapter adapter, IntPtr pointer)
            {
                Adapter = adapter;
                Pointer = pointer;
            }
        }
    }
}
