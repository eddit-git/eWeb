using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

namespace eWeb.Setup;

/// <summary>One copy of eWeb for one user. The program is in "app", the version before it in "app.old".</summary>
internal sealed class Installation(string folder)
{
    private const string Uninstall = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\eWeb";
    private const string Client = @"Software\Clients\StartMenuInternet\eWeb";
    private const string FileClass = @"Software\Classes\eWebURL";
    private const string HtmlClass = @"Software\Classes\eWebHTML";

    public static string DefaultFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "eWeb");
    public static string DataFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "eWeb");
    private static string StartMenuLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "eWeb.lnk");
    private static string DesktopLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "eWeb.lnk");

    public string Folder { get; } = Path.GetFullPath(folder);
    private string App => Path.Combine(Folder, "app");
    private string Old => Path.Combine(Folder, "app.old");
    private string New => Path.Combine(Folder, "app.new");
    public string Program => Path.Combine(App, "eWeb.exe");

    public string? Version => ReadVersion(App);
    public string? PreviousVersion => ReadVersion(Old);

    /// <summary>What Windows knows about, or null.</summary>
    public static Installation? Find()
    {
        using var key = Registry.CurrentUser.OpenSubKey(Uninstall);
        return key?.GetValue("InstallLocation") is string { Length: > 0 } place && File.Exists(Path.Combine(place, "app", "eWeb.exe")) ? new Installation(place) : null;
    }

    public static bool HasPayload => Assembly.GetExecutingAssembly().GetManifestResourceInfo("payload.zip") is not null;

    /// <summary>Waits until no eWeb from this folder runs, because its files cannot be replaced before.</summary>
    public bool WaitUntilClosed(TimeSpan patience)
    {
        for (var clock = Stopwatch.StartNew(); ; Thread.Sleep(250))
        {
            if (!IsRunning()) return true;
            if (clock.Elapsed >= patience) return false;
        }
    }

    private bool IsRunning()
    {
        foreach (var process in Process.GetProcessesByName("eWeb"))
            using (process)
                try { if (process.MainModule?.FileName.StartsWith(App + "\\", StringComparison.OrdinalIgnoreCase) == true) return true; }
                // It ended meanwhile, or belongs to another user.
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        return false;
    }

    /// <summary>Unpacks beside the present version and swaps them at the end, so a failure leaves what was there.</summary>
    public void Install(bool inStartMenu, bool onDesktop, Action<int> progress)
    {
        Directory.CreateDirectory(Folder);
        Remove(New);
        Unpack(progress);
        if (ReadVersion(New) is null) throw new InvalidDataException("The installer is damaged. Download it again.");
        Remove(Old);
        if (Directory.Exists(App)) Move(App, Old);
        try { Move(New, App); }
        catch
        {
            if (Directory.Exists(Old)) Move(Old, App);
            throw;
        }
        if (inStartMenu) CreateLink(StartMenuLink);
        if (onDesktop) CreateLink(DesktopLink);
        Register();
    }

    /// <summary>Exchanges this version and the one before. Doing it again undoes it.</summary>
    public void GoBack()
    {
        if (PreviousVersion is null) throw new InvalidOperationException("There is no previous version.");
        Remove(New);
        Move(App, New);
        try { Move(Old, App); }
        catch { Move(New, App); throw; }
        Move(New, Old);
        Register();
    }

    public void Delete(bool withData)
    {
        Registry.CurrentUser.DeleteSubKeyTree(Uninstall, false);
        Registry.CurrentUser.DeleteSubKeyTree(Client, false);
        Registry.CurrentUser.DeleteSubKeyTree(FileClass, false);
        Registry.CurrentUser.DeleteSubKeyTree(HtmlClass, false);
        using (var programs = Registry.CurrentUser.OpenSubKey(@"Software\RegisteredApplications", true)) programs?.DeleteValue("eWeb", false);
        File.Delete(StartMenuLink);
        File.Delete(DesktopLink);
        Remove(App);
        Remove(Old);
        Remove(New);
        // Anything else in there is not from eWeb.
        if (Directory.Exists(Folder) && !Directory.EnumerateFileSystemEntries(Folder).Any()) Directory.Delete(Folder);
        if (withData) Remove(DataFolder);
        SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
    }

    private void Unpack(Action<int> progress)
    {
        using var payload = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip") ?? throw new InvalidOperationException("This program contains no version of eWeb.");
        using var archive = new ZipArchive(payload, ZipArchiveMode.Read);
        var root = New + "\\";
        for (var i = 0; i < archive.Entries.Count; i++)
        {
            var entry = archive.Entries[i];
            var target = Path.GetFullPath(Path.Combine(New, entry.FullName));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The installer is damaged. Download it again.");
            if (entry.Name.Length == 0) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using (var source = entry.Open())
            using (var file = File.Create(target)) source.CopyTo(file);
            progress((i + 1) * 100 / archive.Entries.Count);
        }
    }

    private void Register()
    {
        var version = Version ?? "";
        var remover = "\"" + Path.Combine(App, "Uninstall.exe") + "\"";
        Set(Uninstall, ("DisplayName", "eWeb"), ("DisplayVersion", version), ("Publisher", "eWeb"), ("DisplayIcon", Program), ("InstallLocation", Folder),
            ("UninstallString", remover + " /uninstall"), ("QuietUninstallString", remover + " /uninstall /quiet"), ("NoModify", 1), ("NoRepair", 1),
            ("EstimatedSize", (int)(new DirectoryInfo(App).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) / 1024)));

        // Lets the user choose eWeb as the default browser. Windows allows no program to choose itself.
        var open = "\"" + Program + "\" --open \"%1\"";
        Set(FileClass, ("", "eWeb address"), ("URL Protocol", ""));
        Set(FileClass + @"\DefaultIcon", ("", Program + ",0"));
        Set(FileClass + @"\shell\open\command", ("", open));
        Set(HtmlClass, ("", "eWeb HTML Document"));
        Set(HtmlClass + @"\DefaultIcon", ("", Program + ",0"));
        Set(HtmlClass + @"\shell\open\command", ("", open));
        Set(Client, ("", "eWeb"));
        Set(Client + @"\DefaultIcon", ("", Program + ",0"));
        Set(Client + @"\shell\open\command", ("", "\"" + Program + "\""));
        Set(Client + @"\Capabilities", ("ApplicationName", "eWeb"), ("ApplicationDescription", "A Chromium browser. Your Web. Your Rules."), ("ApplicationIcon", Program + ",0"));
        Set(Client + @"\Capabilities\URLAssociations", ("http", "eWebURL"), ("https", "eWebURL"));
        Set(Client + @"\Capabilities\FileAssociations", (".htm", "eWebHTML"), (".html", "eWebHTML"), (".shtml", "eWebHTML"), (".xht", "eWebHTML"), (".xhtml", "eWebHTML"), (".svg", "eWebHTML"), (".webp", "eWebHTML"), (".pdf", "eWebHTML"));
        Set(Client + @"\Capabilities\StartMenu", ("StartMenuInternet", "eWeb"));
        Set(@"Software\RegisteredApplications", ("eWeb", Client + @"\Capabilities"));
        SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
    }

    private static void Set(string path, params (string Name, object Value)[] values)
    {
        using var key = Registry.CurrentUser.CreateSubKey(path);
        foreach (var (name, value) in values) key.SetValue(name, value);
    }

    private void CreateLink(string path)
    {
        var type = Type.GetTypeFromProgID("WScript.Shell", true);
        var shell = Activator.CreateInstance(type);
        var link = type.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, [path]);
        foreach (var (name, value) in new[] { ("TargetPath", Program), ("WorkingDirectory", App), ("Description", "Your Web. Your Rules.") })
            link.GetType().InvokeMember(name, BindingFlags.SetProperty, null, link, [value]);
        link.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
    }

    private static string? ReadVersion(string place)
    {
        var program = Path.Combine(place, "eWeb.exe");
        return File.Exists(program) ? FileVersionInfo.GetVersionInfo(program).ProductVersion?.Split('+')[0] : null;
    }

    // A virus scanner may still be looking at new files.
    private static void Move(string from, string to) => Retry(() => Directory.Move(from, to));
    private static void Remove(string place) => Retry(() => { if (Directory.Exists(place)) Directory.Delete(place, true); });

    private static void Retry(Action action)
    {
        for (var attempt = 1; ; attempt++)
            try { action(); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 15) { Thread.Sleep(300); }
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int what, uint flags, IntPtr first, IntPtr second);
}