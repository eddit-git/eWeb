using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Data;

namespace eWeb.UI.Controls;

internal static partial class NativeWindow
{
    private const uint MonitorNearest = 2;
    private const uint FrameChanged = 0x20;
    private const uint NoZOrder = 0x4;

    /// <summary>Stretches a window over its whole monitor, including the taskbar.</summary>
    public static void CoverScreen(IntPtr window)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(window, MonitorNearest), ref info)) return;
        var area = info.Monitor;
        SetWindowPos(window, IntPtr.Zero, area.Left, area.Top, area.Right - area.Left, area.Bottom - area.Top, FrameChanged | NoZOrder);
    }

    /// <summary>Lets Windows draw a material behind the window, and its own frame dark or light.</summary>
    public static void SetMaterial(IntPtr window, eWeb.Core.WindowMaterial material, bool isDark)
    {
        Set(UseDarkFrame, isDark ? 1 : 0);
        // Windows 10 does not know this attribute and ignores it.
        Set(BackdropType, material switch { eWeb.Core.WindowMaterial.Mica => 2, eWeb.Core.WindowMaterial.Acrylic => 3, _ => 1 });

        void Set(int attribute, int value) => _ = DwmSetWindowAttribute(window, attribute, in value, sizeof(int));
    }

    private const int UseDarkFrame = 20;
    private const int BackdropType = 38;

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(IntPtr window, int attribute, in int value, int size);

    /// <summary>Flashes the taskbar button until the user looks at the window.</summary>
    public static void Flash(IntPtr window)
    {
        var info = new FlashInfo { Size = Marshal.SizeOf<FlashInfo>(), Window = window, Flags = FlashTray | FlashUntilActive, Count = 3 };
        FlashWindowEx(in info);
    }

    private const uint FlashTray = 2;
    private const uint FlashUntilActive = 12;

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FlashWindowEx(in FlashInfo info);

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo
    {
        public int Size;
        public IntPtr Window;
        public uint Flags, Count, Timeout;
    }

    [LibraryImport("user32.dll")]
    private static partial IntPtr MonitorFromWindow(IntPtr window, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor, Work;
        public uint Flags;
    }
}

/// <summary>The first letter of a name.</summary>
public sealed class Initial : IValueConverter
{
    public static Initial Instance { get; } = new();
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is string { Length: > 0 } text ? text[..1].ToUpper(culture) : "";
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Booleans for XAML command parameters, which would otherwise be strings.</summary>
public static class Boxed
{
    public static object True { get; } = true;
    public static object False { get; } = false;
}
