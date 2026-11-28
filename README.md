# UvcXuCtl
C# program to communicate with UVC XU devices. Currently supports the AverMedia Live Gamer HD 2 (GC570), but is extensible to other devices too.

## Supported Devices
* **GC570**

### Supported Commands - GC570
* **Query**
* **GetLed**
* **SetLed**

#### Supported Values - GC570 SetLed
* **Off**
* **25%**
* **50%**
* **75%**
* **100%**

## Building

No Visual Studio or .NET SDK installation is required. You can compile the single `.cs` file directly using the built-in .NET Framework 4.x C# compiler (`csc.exe`) included with Windows 10 and Windows 11.

Run the following command in PowerShell:

```powershell
C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /target:winexe /out:UvcXuCtl.exe UvcXuCtl.cs
```

*(Note: `/target:winexe` builds the executable without a console window so it runs silently in the background.)*

## Usage

Running the executable with no arguments sets the LED to **Off** by default:

```powershell
Usage: .\UvcXuCtl.exe Device Command [Value]  # Sets LED to Off (default)
Examples:
       .\UvcXuCtl.exe GC570 Query             # Queries a particular unknown value from the GC570
       .\UvcXuCtl.exe GC570 GetLed            # Gets the current LED configuration value
       .\UvcXuCtl.exe GC570 SetLed 50%        # Sets the LED brightness to 50%
```

You may need to disable Smart App Control in the Windows Security app if it prevents you from running the executable. On the latest versions of Windows 11, you should be able to re-enable it later if you wish, but on older builds, it will be stuck "Disabled" until you update to a newer version of Windows 11.

## Automating with Windows Task Scheduler

Because the GC570 resets its LED brightness on power loss or sleep, this utility is designed to be run automatically via **Windows Task Scheduler** (compiled with `/target:winexe` so no console window flashes on screen).

* **Recommended Triggers:**
  * **At startup** (power-on)
  * **On an event** — Wake from sleep (`Log: System`, `Source: Power-Troubleshooter`, `Event ID: 1`)
* **Built-in Retry & Logging Behavior:**
  * When waking from sleep or booting up, the capture card's USB/PCIe interface may take a moment to initialize. The utility automatically retries for **up to 1 second** until the device responds.
  * The program writes a `.log` file alongside the executable for troubleshooting.

## Protocol & Reverse-Engineering Methodology

The GC570 exposes LED brightness control through a vendor-specific **UVC Extension Unit (XU)** node on its `KSCATEGORY_VIDEO` Kernel Streaming filter interface (`KSP_NODE` / `KSPROPERTY_TYPE_TOPOLOGY`).

* **[KsStudio (WDK)](https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/ksstudio-utility "KsStudio Utility documentation")** – Used to inspect the capture card's Kernel Streaming filter topology and verify the exact **Node ID** for the UVC Extension Unit (`KSP_NODE`).
* **[API Monitor](http://www.rohitab.com/apimonitor "API Monitor")** – Attached to AVerMedia RECentral4 v4.7.114.1 and filtered for `DeviceIoControl` (`IOCTL_KS_PROPERTY`) calls to capture the UVC Extension Unit property set GUID, property ID, and LED brightness payload constants.

### Tested Environment

* **Hardware:** AVerMedia Live Gamer HD 2 (GC570)
* **Firmware Version:** `v1.1.5.0 (latest)`
* **OS:** Windows 11 Pro Version 26H2 OS build 26300.10075

## Acknowledgments

* Win32 Kernel Streaming P/Invoke definitions, C# boilerplate, `csc.exe` build commands, and README.md were written with assistance from [Google AI Mode](https://www.google.com/ai "Google AI Mode").
* Protocol reverse engineering, constant discovery, and hardware testing on the AVerMedia GC570 were performed by the author, following suggestions from [Google AI Mode](https://www.google.com/ai "Google AI Mode").

## Prospective Contributors

All device-specific code is in the `DeviceProfiles` class. Please create a new method returning a `DeviceProfile` using the information you learned from following the Reverse-Engineering Methodology (can use Gc570 as an example/template); then update the `DeviceProfiles.GetProfile()` method to include a case for your device.

## License

This project is licensed under the MIT License—see the [LICENSE](LICENSE) file for details.
