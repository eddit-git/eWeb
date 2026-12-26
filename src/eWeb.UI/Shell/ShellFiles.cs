using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.VisualBasic.FileIO;

namespace eWeb.UI.Shell;

/// <summary>Hands files over to Windows. Every method returns what went wrong, or null.</summary>
internal static partial class ShellFiles
{
    private static readonly Guid Downloads = new("374DE290-123F-4565-9164-39C4925E467B");

    /// <summary>The Downloads folder, wherever the user moved it.</summary>
    public static string DownloadFolder => SHGetKnownFolderPath(Downloads, 0, 0, out var path) == 0 ? Take(path) : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    /// <summary>Opens a file or folder as a double click would, including the checks of Windows for files from the internet.</summary>
    public static string? Open(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return "It was moved or deleted.";
        try { using var process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); return null; }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return null; } // Cancelled by the user.
        catch (Win32Exception) { return "Windows has no program for this kind of file."; }
    }

    /// <summary>Shows a file in its folder.</summary>
    public static string? Reveal(string path)
    {
        if (!File.Exists(path)) return Path.GetDirectoryName(path) is { } folder && Directory.Exists(folder) ? Open(folder) : "The folder was moved or deleted.";
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), $"/select,\"{path}\""));
        return null;
    }

    public static string? Recycle(string path)
    {
        if (!File.Exists(path)) return null;
        try { FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin); return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException) { return "The file could not be deleted. Another program may be using it."; }
    }

    private static string Take(nint text)
    {
        try { return Marshal.PtrToStringUni(text)!; }
        finally { Marshal.FreeCoTaskMem(text); }
    }

    [LibraryImport("shell32.dll")]
    private static partial int SHGetKnownFolderPath(in Guid folder, uint flags, nint token, out nint path);
}
