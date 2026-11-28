using Microsoft.Win32.SafeHandles;
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;

// ==========================================
// 1. Entry Point / Logging
// ==========================================
public static class Program {
    const uint MaxAttempts = 64; // 64 attempts corresponds to 1 second at the default Windows system timer interrupt resolution.

    public static int Main(string[] args) {
		DeviceProfile deviceProfile;
		
		try {
			deviceProfile = DeviceProfiles.GetProfile(args);
		}
		catch (ArgumentException arEx) {
			Log("ArgumentException: " + (arEx != null ? arEx.Message : "Unknown error."));
			return 1;
		}

        // Retry up to MaxAttempts times in case Windows is still waking/initializing the capture card.
        for (uint attempt = 1; attempt <= MaxAttempts; attempt++) {
            try {
                string devicePath = DeviceDiscoverer.FindPath(deviceProfile.ClassGuid, deviceProfile.DeviceId);
                string outBuffer = DeviceController.SendCommand(devicePath, deviceProfile);
                Log("Succeeded on attempt " + attempt + "/" + MaxAttempts +". Received: " + outBuffer);
                return 0;
            }
            catch (Exception ex) {
				Log("Failed on attempt " + attempt + "/" + MaxAttempts + ". Received: " + (ex != null ? ex.Message : "Unknown error."));
                if (attempt >= MaxAttempts || ex is ArgumentException) return 1;
				Thread.Sleep(1);
            }
        }
		return 1; // Required by the compiler even though the loop above handles it.
    }

    static void Log(string message) {
        try {
            string asmPath = System.Reflection.Assembly.GetExecutingAssembly().Location;
            string folder = !string.IsNullOrEmpty(asmPath) ? Path.GetDirectoryName(asmPath) : Environment.CurrentDirectory;
            string logPath = Path.Combine(folder, "UvcXuCtl.log");
            File.AppendAllText(logPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " - " + message + Environment.NewLine);
        }
        catch { }
    }
}


// ==========================================
// 2. Generic Device Discoverer (setupapi.dll)
// ==========================================
public static class DeviceDiscoverer {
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

    public static string FindPath(Guid categoryGuid, string devicePathPattern) {
        using (SafeDeviceInfoHandle devInfo = SetupDiGetClassDevs(ref categoryGuid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE)) {
            if (devInfo.IsInvalid) throw new Exception("SetupDiGetClassDevs failed (Error " + Marshal.GetLastWin32Error() + ").");

            var ifData = new SP_DEVICE_INTERFACE_DATA { cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA)) };
            var detail = new SP_DEVICE_INTERFACE_DETAIL_DATA { cbSize = (uint)(IntPtr.Size == 8 ? 8 : 6) };

            for (uint i = 0; SetupDiEnumDeviceInterfaces(devInfo, IntPtr.Zero, ref categoryGuid, i, ref ifData); i++) {
                uint reqSize;
                if (SetupDiGetDeviceInterfaceDetail(devInfo, ref ifData, ref detail, (uint)Marshal.SizeOf(detail), out reqSize, IntPtr.Zero) &&
                    Regex.IsMatch(detail.DevicePath, devicePathPattern, RegexOptions.IgnoreCase)) {
                    return detail.DevicePath;
                }
            }
        }
        throw new Exception("Device matching '" + devicePathPattern + "' not found.");
    }
}

// ==========================================
// 3. Generic Device Controller (kernel32.dll)
// ==========================================
public static class DeviceController {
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

    const uint FILE_DEVICE_KS                   = 0x0000002f;

    // Sourced from WDK <ks.h>
    static readonly uint IOCTL_KS_PROPERTY      = CTL_CODE(FILE_DEVICE_KS, 0x000, METHOD_NEITHER, FILE_ANY_ACCESS);
    static readonly uint IOCTL_KS_ENABLE_EVENT  = CTL_CODE(FILE_DEVICE_KS, 0x001, METHOD_NEITHER, FILE_ANY_ACCESS);
    static readonly uint IOCTL_KS_DISABLE_EVENT = CTL_CODE(FILE_DEVICE_KS, 0x002, METHOD_NEITHER, FILE_ANY_ACCESS);
    static readonly uint IOCTL_KS_METHOD        = CTL_CODE(FILE_DEVICE_KS, 0x003, METHOD_NEITHER, FILE_ANY_ACCESS);
	static readonly uint IOCTL_KS_WRITE_STREAM  = CTL_CODE(FILE_DEVICE_KS, 0x004, METHOD_NEITHER, FILE_WRITE_ACCESS);
	static readonly uint IOCTL_KS_READ_STREAM   = CTL_CODE(FILE_DEVICE_KS, 0x005, METHOD_NEITHER, FILE_READ_ACCESS);
	static readonly uint IOCTL_KS_RESET_STATE   = CTL_CODE(FILE_DEVICE_KS, 0x006, METHOD_NEITHER, FILE_ANY_ACCESS);

    [StructLayout(LayoutKind.Sequential)]
    struct KSPROPERTY
    {
        public Guid Set;
        public uint Id;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct KSP_NODE
    {
        public KSPROPERTY Property;
        public uint NodeId;
        public uint Reserved;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle hDevice, uint dwIoControlCode, ref KSP_NODE lpInBuffer, uint nInBufferSize, byte[] lpOutBuffer, uint nOutBufferSize, out uint lpBytesReturned, IntPtr lpOverlapped);

    public static string SendCommand(string devicePath, DeviceProfile deviceProfile) {
        using (SafeFileHandle h = CreateFile(devicePath, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero)) {
            if (h.IsInvalid) throw new Exception("CreateFile failed (Error " + Marshal.GetLastWin32Error() + ").");

			KSP_NODE inBuffer = new KSP_NODE
			{
				Property = new KSPROPERTY
				{
					Set    = deviceProfile.KsPropertySet,
					Id     = deviceProfile.KsPropertyId(),
					Flags  = deviceProfile.KsPropertyFlags()
				},
				NodeId = deviceProfile.KspNodeNodeId,
				Reserved = deviceProfile.KspNodeReserved
			};
			
			byte[] outBuffer = deviceProfile.OutBuffer();
			
			uint bytesReturned;
            if (!DeviceIoControl(h, IOCTL_KS_PROPERTY, ref inBuffer, (uint)Marshal.SizeOf(inBuffer), outBuffer, (uint)outBuffer.Length, out bytesReturned, IntPtr.Zero)) throw new Exception("DeviceIoControl failed (Error " + Marshal.GetLastWin32Error() + ").");
			return "Sent: " + BitConverter.ToString(deviceProfile.OutBuffer()) + ". Received: " + BitConverter.ToString(outBuffer, 0, (int)bytesReturned) + ".";
        }
    }
}

// ==========================================
// 4. Device Profile sealed class
// ==========================================

public sealed class DeviceProfile {
	public readonly Guid ClassGuid;
	public readonly string DeviceId;
	public readonly Guid KsPropertySet;
	public readonly Func<uint> KsPropertyId;
	public readonly Func<uint> KsPropertyFlags;
	public readonly uint KspNodeNodeId;
	public readonly uint KspNodeReserved;
	public readonly Func<byte[]> OutBuffer;
	
	public DeviceProfile(Guid classGuid, string deviceId, Guid ksPropertySet, Func<uint> ksPropertyId, Func<uint> ksPropertyFlags, uint kspNodeNodeId, uint kspNodeReserved, Func<byte[]> outBuffer) {
		ClassGuid = classGuid;
		DeviceId = deviceId;
		KsPropertySet = ksPropertySet;
		KsPropertyId = ksPropertyId;
		KsPropertyFlags = ksPropertyFlags;
		KspNodeNodeId = kspNodeNodeId;
		KspNodeReserved = kspNodeReserved;
		OutBuffer = outBuffer;
	}
}

// ==========================================
// 5. Device Profiles - (Add new profiles to
//               support additional devices.)
// ==========================================
	
public static class DeviceProfiles {
	// Sourced from WDK <ks.h>
    const uint KSPROPERTY_TYPE_GET           = 0x00000001;
    const uint KSPROPERTY_TYPE_SET           = 0x00000002;
    const uint KSPROPERTY_TYPE_IRPSTORAGE    = 0x00000040;
    const uint KSPROPERTY_TYPE_SETSUPPORT    = 0x00000100;
    const uint KSPROPERTY_TYPE_BASICSUPPORT  = 0x00000200;
    const uint KSPROPERTY_TYPE_RELATIONS     = 0x00000400;
    const uint KSPROPERTY_TYPE_SERIALIZESET  = 0x00000800;
    const uint KSPROPERTY_TYPE_UNSERIALIZESET= 0x00001000;
    const uint KSPROPERTY_TYPE_SERIALIZERAW  = 0x00002000;
    const uint KSPROPERTY_TYPE_UNSERIALIZERAW= 0x00004000;
    const uint KSPROPERTY_TYPE_SERIALIZESIZE = 0x00008000;
    const uint KSPROPERTY_TYPE_DEFAULTVALUES = 0x00010000;

    const uint KSPROPERTY_TYPE_TOPOLOGY      = 0x10000000;
    const uint KSPROPERTY_TYPE_HIGHPRIORITY  = 0x08000000;
    const uint KSPROPERTY_TYPE_FSFILTERSCOPE = 0x40000000;
    const uint KSPROPERTY_TYPE_COPYPAYLOAD   = 0x80000000;
	
	public static DeviceProfile GetProfile(string[] args)
	{
		if (args.Length == 0) throw new ArgumentException("Usage: UvcXuCtl.exe <device> [command] [value]");
		
		string cliDevice = args[0];
		string cliCommand = args.Length > 1 ? args[1] : string.Empty;
		string cliValue = args.Length > 2 ? args[2] : string.Empty;
		
		switch (cliDevice)
		{
			case "GC570": return Gc570(cliCommand, cliValue); // AVerMedia Live Gamer HD 2
			default: throw new ArgumentException("Invalid option '" + cliDevice + "' : Expected: GC570");	
		};
	}
	
	public static DeviceProfile Gc570(string cliCommand, string cliValue) { 
		return new DeviceProfile(
			classGuid: new Guid(0x6994ad05, 0x93ef, 0x11d0, 0xa3, 0xcc, 0x00, 0xa0, 0xc9, 0x22, 0x31, 0x96), // Sourced from WDK <ks.h>: STATIC_KSCATEGORY_VIDEO
			deviceId: "VID_07CA&PID_.570&MI_00", // The . can be a 0 or a 1 depending on the hardware revision.
			ksPropertySet: new Guid(0xc66d125b, 0x0480, 0x0844, 0x8c, 0x26, 0xb8, 0x36, 0x3a, 0x84, 0xde, 0x63), // UVC XU guidExtensionCode
			ksPropertyId: () => // UVC XU bControlSelector
			{
				switch (cliCommand)
				{
					case "Query": return 10u; // Queries a value on the device. Meaning of the value (always 00-00-FF-03) unknown.
					case "GetLed":
					case "SetLed": return 11u; // LED control (both Get and Set)
					default: throw new ArgumentException("Invalid option '" + cliCommand + "' for GC570. Expected: Query, GetLed, SetLed");
				}
			},
			ksPropertyFlags: () => //sent as USB bRequest
			{
				switch (cliCommand) 
				{
					case "Query":
					case "GetLed": return KSPROPERTY_TYPE_GET | KSPROPERTY_TYPE_TOPOLOGY; // Translates to UVC GET_CUR (0x81)
					case "SetLed": return KSPROPERTY_TYPE_SET | KSPROPERTY_TYPE_TOPOLOGY; // Translates to UVC SET_CUR (0x01)
					default: throw new ArgumentException("Invalid option '"  + cliCommand + "' for GC570. Expected: Query, GetLed, SetLed");
				}
			},
			kspNodeNodeId: 3u, // NodeId for UVC XU in the GC570's KS filter topology
			kspNodeReserved: 0u, // UVC requires Reserved to be 0.
			outBuffer: () =>
			{
				switch(cliCommand)
				{
					case "Query": return new byte[4];
					case "GetLed": return new byte[13];
					case "SetLed":
					{
						byte brightness;
						switch (cliValue)
						{
							case "Off": brightness = 0x13; break;
							case "25%": brightness = 0x14; break;
							case "50%": brightness = 0x15; break;
							case "75%": brightness = 0x16; break;
							case "100%": brightness = 0x17; break;
							default: throw new ArgumentException("Invalid option '" + cliValue + "' for GC570. Expected: Off, 25%, 50%, 75%, 100%");
						}
						return new byte[13] { 0xFF, brightness, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x01, 0xFF, 0xFF, 0x31 };
					}
					default: throw new ArgumentException("Invalid option '" + cliCommand + "' for GC570. Expected: Query, GetLed, SetLed");
				}
			}
		);
	}
}