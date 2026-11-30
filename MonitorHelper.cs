using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;

public static class MonitorHelper
{
    public class MonitorInfo
    {
        public int Index { get; set; }
        public Rect Bounds { get; set; }

        /// <summary>GDI device name, e.g. \\.\DISPLAY1. Used to change settings.</summary>
        public string DeviceName { get; set; } = "";

        /// <summary>Stable-ish id of the physical monitor (falls back to DeviceName).</summary>
        public string Key { get; set; } = "";

        /// <summary>Windows DMDO value: 0 = landscape, 1 = portrait, 2 = landscape flipped, 3 = portrait flipped.</summary>
        public int Orientation { get; set; }

        public int Width { get; set; }
        public int Height { get; set; }

        public bool IsPrimary { get; set; }

        /// <summary>Top-left of the monitor on the desktop, in physical pixels (primary is at 0,0).</summary>
        public int PositionX { get; set; }
        public int PositionY { get; set; }
    }

    /// <summary>Where a monitor should go: desktop position (physical pixels) and DMDO orientation.</summary>
    public record LayoutTarget(string DeviceName, int X, int Y, int Orientation);

    public static List<MonitorInfo> GetAllMonitors()
    {
        var result = new List<MonitorInfo>();
        int index = 0;
        NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero,
            (IntPtr hMonitor, IntPtr hdcMonitor, ref NativeMethods.RECT lprcMonitor, IntPtr dwData) =>
            {
                var bounds = new Rect(lprcMonitor.Left, lprcMonitor.Top, lprcMonitor.Right - lprcMonitor.Left, lprcMonitor.Bottom - lprcMonitor.Top);
                var info = new MonitorInfo { Index = ++index, Bounds = bounds };

                var mi = new NativeMethods.MONITORINFOEX { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFOEX>() };
                if (NativeMethods.GetMonitorInfo(hMonitor, ref mi))
                {
                    info.DeviceName = mi.szDevice;
                    info.IsPrimary = (mi.dwFlags & 1) != 0; // MONITORINFOF_PRIMARY
                    info.Key = GetMonitorDeviceId(mi.szDevice) ?? mi.szDevice;

                    var dm = NewDevMode();
                    if (NativeMethods.EnumDisplaySettings(mi.szDevice, NativeMethods.ENUM_CURRENT_SETTINGS, ref dm))
                    {
                        info.Orientation = dm.dmDisplayOrientation;
                        info.Width = dm.dmPelsWidth;
                        info.Height = dm.dmPelsHeight;
                        info.PositionX = dm.dmPositionX;
                        info.PositionY = dm.dmPositionY;
                    }
                }

                result.Add(info);
                return true;
            }, IntPtr.Zero);
        return result;
    }

    /// <summary>
    /// Sets a display's orientation (DMDO 0-3), swapping width/height when switching
    /// between landscape and portrait. Returns null on success, or an error message.
    /// No admin rights needed.
    /// </summary>
    public static string? SetOrientation(string deviceName, int orientation)
    {
        var dm = NewDevMode();
        if (!NativeMethods.EnumDisplaySettings(deviceName, NativeMethods.ENUM_CURRENT_SETTINGS, ref dm))
            return $"Could not read current settings for {deviceName}.";

        orientation = ((orientation % 4) + 4) % 4;
        if (dm.dmDisplayOrientation == orientation)
            return null;

        bool wasPortrait = dm.dmDisplayOrientation % 2 == 1;
        bool willBePortrait = orientation % 2 == 1;
        if (wasPortrait != willBePortrait)
            (dm.dmPelsWidth, dm.dmPelsHeight) = (dm.dmPelsHeight, dm.dmPelsWidth);

        dm.dmDisplayOrientation = orientation;
        dm.dmFields = NativeMethods.DM_DISPLAYORIENTATION | NativeMethods.DM_PELSWIDTH | NativeMethods.DM_PELSHEIGHT;

        int rc = NativeMethods.ChangeDisplaySettingsEx(deviceName, ref dm, IntPtr.Zero, NativeMethods.CDS_UPDATEREGISTRY, IntPtr.Zero);
        return rc == NativeMethods.DISP_CHANGE_SUCCESSFUL ? null : $"ChangeDisplaySettingsEx returned {rc} for {deviceName}.";
    }

    /// <summary>
    /// Moves and rotates several monitors in one go: each change is staged with CDS_NORESET,
    /// then applied together (Windows needs all positions at once so displays stay touching).
    /// Returns null on success, or an error message. No admin rights needed.
    /// </summary>
    public static string? ApplyLayout(IEnumerable<LayoutTarget> targets)
    {
        var errors = new List<string>();
        foreach (var t in targets)
        {
            var dm = NewDevMode();
            if (!NativeMethods.EnumDisplaySettings(t.DeviceName, NativeMethods.ENUM_CURRENT_SETTINGS, ref dm))
            {
                errors.Add($"Could not read current settings for {t.DeviceName}.");
                continue;
            }

            int orientation = ((t.Orientation % 4) + 4) % 4;
            if ((dm.dmDisplayOrientation % 2) != (orientation % 2))
                (dm.dmPelsWidth, dm.dmPelsHeight) = (dm.dmPelsHeight, dm.dmPelsWidth);

            dm.dmDisplayOrientation = orientation;
            dm.dmPositionX = t.X;
            dm.dmPositionY = t.Y;
            dm.dmFields = NativeMethods.DM_POSITION | NativeMethods.DM_DISPLAYORIENTATION
                        | NativeMethods.DM_PELSWIDTH | NativeMethods.DM_PELSHEIGHT;

            int rc = NativeMethods.ChangeDisplaySettingsEx(t.DeviceName, ref dm, IntPtr.Zero,
                NativeMethods.CDS_UPDATEREGISTRY | NativeMethods.CDS_NORESET, IntPtr.Zero);
            if (rc != NativeMethods.DISP_CHANGE_SUCCESSFUL)
                errors.Add($"ChangeDisplaySettingsEx returned {rc} for {t.DeviceName}.");
        }

        // Apply everything that was staged.
        int final = NativeMethods.ChangeDisplaySettingsEx(null, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero);
        if (final != NativeMethods.DISP_CHANGE_SUCCESSFUL)
            errors.Add($"Applying the layout returned {final}.");

        return errors.Count == 0 ? null : string.Join(" ", errors);
    }

    // An output (\\.\DISPLAYn) lists every monitor that was ever attached to it, not only the current one,
    // so take the one flagged active; fall back to the first if none is.
    private static string? GetMonitorDeviceId(string adapterDeviceName)
    {
        string? first = null;
        for (uint i = 0; ; i++)
        {
            var dd = new NativeMethods.DISPLAY_DEVICE { cb = Marshal.SizeOf<NativeMethods.DISPLAY_DEVICE>() };
            if (!NativeMethods.EnumDisplayDevices(adapterDeviceName, i, ref dd, 0)) break;
            if (string.IsNullOrEmpty(dd.DeviceID)) continue;
            if ((dd.StateFlags & NativeMethods.DISPLAY_DEVICE_ACTIVE) != 0) return dd.DeviceID;
            first ??= dd.DeviceID;
        }
        return first;
    }

    private static NativeMethods.DEVMODE NewDevMode()
    {
        var dm = new NativeMethods.DEVMODE
        {
            dmDeviceName = new string('\0', 32),
            dmFormName = new string('\0', 32),
        };
        dm.dmSize = (short)Marshal.SizeOf<NativeMethods.DEVMODE>();
        return dm;
    }

    private static class NativeMethods
    {
        public const int ENUM_CURRENT_SETTINGS = -1;
        public const int DM_POSITION = 0x00000020;
        public const int DM_DISPLAYORIENTATION = 0x00000080;
        public const int DM_PELSWIDTH = 0x00080000;
        public const int DM_PELSHEIGHT = 0x00100000;
        public const uint CDS_UPDATEREGISTRY = 0x00000001;
        public const uint CDS_NORESET = 0x10000000;
        public const int DISP_CHANGE_SUCCESSFUL = 0;
        public const int DISPLAY_DEVICE_ACTIVE = 0x1;

        public delegate bool MonitorEnumDelegate(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

        [DllImport("user32.dll")]
        public static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumDelegate lpfnEnum, IntPtr dwData);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX lpmi);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern bool EnumDisplaySettings(string deviceName, int modeNum, ref DEVMODE devMode);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int ChangeDisplaySettingsEx(string lpszDeviceName, ref DEVMODE lpDevMode, IntPtr hwnd, uint dwflags, IntPtr lParam);

        // Overload used to apply changes staged with CDS_NORESET (null device, null DEVMODE).
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int ChangeDisplaySettingsEx(string? lpszDeviceName, IntPtr lpDevMode, IntPtr hwnd, uint dwflags, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern bool EnumDisplayDevices(string lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct MONITORINFOEX
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string szDevice;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct DISPLAY_DEVICE
        {
            public int cb;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
            public int StateFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct DEVMODE
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
            public short dmSpecVersion;
            public short dmDriverVersion;
            public short dmSize;
            public short dmDriverExtra;
            public int dmFields;
            public int dmPositionX;
            public int dmPositionY;
            public int dmDisplayOrientation;
            public int dmDisplayFixedOutput;
            public short dmColor;
            public short dmDuplex;
            public short dmYResolution;
            public short dmTTOption;
            public short dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
            public short dmLogPixels;
            public int dmBitsPerPel;
            public int dmPelsWidth;
            public int dmPelsHeight;
            public int dmDisplayFlags;
            public int dmDisplayFrequency;
            public int dmICMMethod;
            public int dmICMIntent;
            public int dmMediaType;
            public int dmDitherType;
            public int dmReserved1;
            public int dmReserved2;
            public int dmPanningWidth;
            public int dmPanningHeight;
        }
    }
}
