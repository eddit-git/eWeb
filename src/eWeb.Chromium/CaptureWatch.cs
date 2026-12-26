using eWeb.Core;
using Microsoft.Win32;

namespace eWeb.Chromium;

/// <summary>
/// Whether Chromium is using the camera or microphone right now, as Windows records it for its own privacy indicator.
/// Windows only knows the program, so a page is named only if it was allowed to use the device.
/// </summary>
internal static class CaptureWatch
{
    private const string Store = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\";

    public static CaptureDevices GetActive() =>
        (IsActive("webcam") ? CaptureDevices.Camera : 0) | (IsActive("microphone") ? CaptureDevices.Microphone : 0);

    private static bool IsActive(string device)
    {
        try
        {
            using var programs = Registry.CurrentUser.OpenSubKey(Store + device + @"\NonPackaged");
            return programs is not null && programs.GetSubKeyNames().Where(n => n.EndsWith("#msedgewebview2.exe", StringComparison.OrdinalIgnoreCase)).Any(name =>
            {
                using var program = programs.OpenSubKey(name);
                return IsInUse(program?.GetValue("LastUsedTimeStart") as long?, program?.GetValue("LastUsedTimeStop") as long?);
            });
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException) { return false; }
    }

    /// <summary>Windows writes zero as the end while the device is in use.</summary>
    internal static bool IsInUse(long? start, long? stop) => start > 0 && stop == 0;
}
