using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

// ==========================================
// 1. Entry Point / Hardware Configuration
// ==========================================
public static class Program {
    // Sourced from WDK <ks.h>: STATIC_KSCATEGORY_VIDEO
    static readonly Guid KSCATEGORY_VIDEO = new Guid(
        0x6994ad05, 0x93ef, 0x11d0, 0xa3, 0xcc, 0x00, 0xa0, 0xc9, 0x22, 0x31, 0x96
    );
    const string GC570_HARDWARE_ID = "VID_07CA&PID_1570";
    const int MAX_ATTEMPTS = 64;

    public static int Main(string[] args) {
        var map = new Dictionary<string, byte>(StringComparer.OrdinalIgnoreCase) {
            { "Off", 0x13 },
            { "25%", 0x14 },
            { "50%", 0x15 },
            { "75%", 0x16 },
            { "100%", 0x17 }
        };

        string choice = (args != null && args.Length > 0) ? args[0] : "Off";
        byte brightness;
        if (!map.TryGetValue(choice, out brightness)) {
            Log("Invalid argument: '" + choice + "'. Valid levels: Off, 25%, 50%, 75%, 100%");
            return 1;
        }

        // Retry up to 64 times (1 second at the default Windows system timer interrupt resolution) in case Windows is still waking/initializing the capture card
        for (int attempt = 1; attempt <= MAX_ATTEMPTS; attempt++) {
            try {
                string path = DeviceDiscovery.FindPath(KSCATEGORY_VIDEO, GC570_HARDWARE_ID);
                Gc570Device.SetLed(path, brightness);
                if (attempt > 1) Log("Set LED to '" + choice + "' on attempt " + attempt + "/" + MAX_ATTEMPTS + ".");
                return 0;
            }
            catch (Exception ex) {
				Log("Failed to set LED to '" + choice + "' on attempt " + attempt + "/" + MAX_ATTEMPTS + ": " + (ex != null ? ex.Message : "Unknown error."));
                if (attempt < MAX_ATTEMPTS) Thread.Sleep(1);
            }
        }
        return 1;
    }

    static void Log(string message) {
        try {
            string asmPath = System.Reflection.Assembly.GetExecutingAssembly().Location;
            string folder = !string.IsNullOrEmpty(asmPath)
                ? Path.GetDirectoryName(asmPath)
                : Environment.CurrentDirectory;
            string logPath = Path.Combine(folder, "SetGc570Led.log");
            File.AppendAllText(logPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " - " + message + Environment.NewLine);
        }
        catch { }
    }
}


// ==========================================
// 2. Generic Device Discovery (setupapi.dll)
// ==========================================
public static class DeviceDiscovery {
    // Sourced from Windows SDK <setupapi.h>
    const uint DIGCF_DEFAULT         = 0x00000001;
    const uint DIGCF_PRESENT         = 0x00000002;
    const uint DIGCF_ALLCLASSES      = 0x00000004;
    const uint DIGCF_PROFILE         = 0x00000008;
    const uint DIGCF_DEVICEINTERFACE = 0x00000010;

    sealed class SafeDeviceInfoHandle : SafeHandleZeroOrMinusOneIsInvalid {
        private SafeDeviceInfoHandle() : base(true) { }

        [DllImport("setupapi.dll", SetLastError = true)]
        static extern bool SetupDiDestroyDeviceInfoList(IntPtr DeviceInfoSet);

        protected override bool ReleaseHandle() {
            return SetupDiDestroyDeviceInfoList(handle);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SP_DEVICE_INTERFACE_DATA {
        public uint cbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SP_DEVICE_INTERFACE_DETAIL_DATA {
        public uint cbSize;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string DevicePath;
    }

    [DllImport("setupapi.dll", SetLastError = true)]
    static extern SafeDeviceInfoHandle SetupDiGetClassDevs(ref Guid ClassGuid, IntPtr Enumerator, IntPtr hwndParent, uint Flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiEnumDeviceInterfaces(SafeDeviceInfoHandle DeviceInfoSet, IntPtr DeviceInfoData, ref Guid InterfaceClassGuid, uint MemberIndex, ref SP_DEVICE_INTERFACE_DATA DeviceInterfaceData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SetupDiGetDeviceInterfaceDetail(SafeDeviceInfoHandle DeviceInfoSet, ref SP_DEVICE_INTERFACE_DATA DeviceInterfaceData, ref SP_DEVICE_INTERFACE_DETAIL_DATA DetailData, uint DetailDataSize, out uint RequiredSize, IntPtr DeviceInfoData);

    public static string FindPath(Guid categoryGuid, string hardwareId) {
        using (SafeDeviceInfoHandle devInfo = SetupDiGetClassDevs(ref categoryGuid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE)) {
            if (devInfo.IsInvalid) throw new Exception("SetupDiGetClassDevs failed (Error " + Marshal.GetLastWin32Error() + ").");

            var ifData = new SP_DEVICE_INTERFACE_DATA { cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA)) };
            var detail = new SP_DEVICE_INTERFACE_DETAIL_DATA { cbSize = (uint)(IntPtr.Size == 8 ? 8 : 6) };

            for (uint i = 0; SetupDiEnumDeviceInterfaces(devInfo, IntPtr.Zero, ref categoryGuid, i, ref ifData); i++) {
                uint reqSize;
                if (SetupDiGetDeviceInterfaceDetail(devInfo, ref ifData, ref detail, (uint)Marshal.SizeOf(detail), out reqSize, IntPtr.Zero) &&
                    detail.DevicePath.IndexOf(hardwareId, StringComparison.OrdinalIgnoreCase) >= 0) {
                    return detail.DevicePath;
                }
            }
        }
        throw new Exception("Device matching '" + hardwareId + "' not found.");
    }
}

// ==========================================
// 3. Hardware Control (kernel32.dll)
// ==========================================
public static class Gc570Device {
    // Sourced from Windows SDK <winnt.h> & <fileapi.h>
    const uint GENERIC_READ      = 0x80000000;
    const uint GENERIC_WRITE     = 0x40000000;
    const uint FILE_SHARE_READ   = 0x00000001;
    const uint FILE_SHARE_WRITE  = 0x00000002;
    const uint OPEN_EXISTING     = 3;

    // Sourced from Windows SDK <winioctl.h>
    const uint METHOD_BUFFERED   = 0;
    const uint METHOD_IN_DIRECT  = 1;
    const uint METHOD_OUT_DIRECT = 2;
    const uint METHOD_NEITHER    = 3;

    const uint FILE_ANY_ACCESS   = 0;
    const uint FILE_READ_ACCESS  = 0x0001;
    const uint FILE_WRITE_ACCESS = 0x0002;

    static uint CTL_CODE(uint DeviceType, uint Function, uint Method, uint Access) {
        return (DeviceType << 16) | (Access << 14) | (Function << 2) | Method;
    }

    // Sourced from WDK <ks.h>
    const uint FILE_DEVICE_KS                   = 0x0000002f;

    static readonly uint IOCTL_KS_PROPERTY      = CTL_CODE(FILE_DEVICE_KS, 0x000, METHOD_NEITHER, FILE_ANY_ACCESS);
    static readonly uint IOCTL_KS_ENABLE_EVENT  = CTL_CODE(FILE_DEVICE_KS, 0x001, METHOD_NEITHER, FILE_ANY_ACCESS);
    static readonly uint IOCTL_KS_DISABLE_EVENT = CTL_CODE(FILE_DEVICE_KS, 0x002, METHOD_NEITHER, FILE_ANY_ACCESS);
    static readonly uint IOCTL_KS_METHOD        = CTL_CODE(FILE_DEVICE_KS, 0x003, METHOD_NEITHER, FILE_ANY_ACCESS);

    const uint KSPROPERTY_TYPE_GET              = 0x00000001;
    const uint KSPROPERTY_TYPE_SET              = 0x00000002;
    const uint KSPROPERTY_TYPE_SETSUPPORT       = 0x00000100;
    const uint KSPROPERTY_TYPE_BASICSUPPORT     = 0x00000200;
    const uint KSPROPERTY_TYPE_RELATIONS        = 0x00000400;
    const uint KSPROPERTY_TYPE_SERIALIZESET     = 0x00000800;
    const uint KSPROPERTY_TYPE_UNSERIALIZESET   = 0x00001000;
    const uint KSPROPERTY_TYPE_SERIALIZERAW     = 0x00002000;
    const uint KSPROPERTY_TYPE_UNSERIALIZERAW   = 0x00004000;
    const uint KSPROPERTY_TYPE_SERIALIZESIZE    = 0x00008000;
    const uint KSPROPERTY_TYPE_DEFAULTVALUES    = 0x00010000;
    const uint KSPROPERTY_TYPE_TOPOLOGY         = 0x10000000;
    const uint KSPROPERTY_TYPE_HIGHPRIORITY     = 0x20000000;
    const uint KSPROPERTY_TYPE_FSPECIFIC_MASK   = 0xF0000000;

    [StructLayout(LayoutKind.Sequential)]
    struct KSP_NODE {
        public Guid Set;
        public uint Id;
        public uint Flags;
        public uint NodeId;
        public uint Reserved;
    }

    // AVerMedia Technologies UVC Extension Unit (XU) constants (reverse-engineered; no public SDK)
    static readonly Guid AVERMEDIA_UVC_XU_GUID = new Guid(
        0xc66d125b, 0x0480, 0x0844, 0x8c, 0x26, 0xb8, 0x36, 0x3a, 0x84, 0xde, 0x63
    );
    const uint AVERMEDIA_UVC_XU_LED_SET = 11; // bControlSelector 0x0B (set LED brightness; 0x0A / 10 is get)
    const uint GC570_UVC_XU_NODE_ID = 3;      // KSP_NODE.NodeId for the XU node in the GC570's KS filter topology

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle hDevice, uint dwIoControlCode, ref KSP_NODE lpInBuffer, uint nInBufferSize, byte[] lpOutBuffer, uint nOutBufferSize, out uint lpBytesReturned, IntPtr lpOverlapped);

    public static void SetLed(string devicePath, byte brightness) {
        using (SafeFileHandle h = CreateFile(devicePath, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero)) {
            if (h.IsInvalid) throw new Exception("CreateFile failed (Error " + Marshal.GetLastWin32Error() + ").");

            var prop = new KSP_NODE {
                Set    = AVERMEDIA_UVC_XU_GUID,
                Id     = AVERMEDIA_UVC_XU_LED_SET,
                Flags  = KSPROPERTY_TYPE_SET | KSPROPERTY_TYPE_TOPOLOGY,
                NodeId = GC570_UVC_XU_NODE_ID
            };

            // 13-byte AVerMedia LED command payload (reverse-engineered; no public SDK)
            byte[] outBuf = new byte[13] { 0xFF, brightness, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x01, 0xFF, 0xFF, 0x31 };

            uint returned;
            if (!DeviceIoControl(h, IOCTL_KS_PROPERTY, ref prop, (uint)Marshal.SizeOf(prop), outBuf, (uint)outBuf.Length, out returned, IntPtr.Zero)) {
                throw new Exception("DeviceIoControl failed (Error " + Marshal.GetLastWin32Error() + ").");
            }
        }
    }
}
