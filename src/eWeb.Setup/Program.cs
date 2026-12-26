using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

namespace eWeb.Setup;

internal static class Program
{
    /// <returns>0 when it worked, 1 when it failed, 2 when eWeb is still running.</returns>
    [STAThread]
    private static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        bool Has(string name) => args.Contains(name, StringComparer.OrdinalIgnoreCase);
        var isQuiet = Has("/quiet") || Has("/update");
        try
        {
            var folder = Array.FindIndex(args, a => a.Equals("/dir", StringComparison.OrdinalIgnoreCase)) is >= 0 and var at && at + 1 < args.Length ? args[at + 1] : null;
            if (Has("/uninstall")) return Uninstall(args, isQuiet);
            var installation = folder is null ? Installation.Find() ?? new Installation(Installation.DefaultFolder) : new Installation(folder);
            if (!isQuiet)
            {
                if (!Installation.HasPayload) return Uninstall(args, false);
                Application.Run(new SetupWindow(installation));
                return 0;
            }
            if (!installation.WaitUntilClosed(TimeSpan.FromSeconds(60))) return 2;
            try { installation.Install(inStartMenu: !Has("/update"), onDesktop: false, _ => { }); }
            finally { if (Has("/update") && File.Exists(installation.Program)) Start(installation.Program, "--restore"); }
            return 0;
        }
        catch (Exception ex)
        {
            if (!Has("/quiet")) MessageBox.Show(ex.Message, "eWeb Setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    private static int Uninstall(string[] args, bool isQuiet)
    {
        if (Installation.Find() is not { } installation)
        {
            if (!isQuiet) MessageBox.Show("eWeb is not installed for your Windows account.", "eWeb Setup");
            return 1;
        }
        var self = Assembly.GetExecutingAssembly().Location;
        // A program cannot delete the folder it runs from.
        if (self.StartsWith(installation.Folder + "\\", StringComparison.OrdinalIgnoreCase))
        {
            var place = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "eweb-setup-" + Guid.NewGuid().ToString("N")));
            var copy = Path.Combine(place.FullName, "Uninstall.exe");
            File.Copy(self, copy);
            Start(copy, string.Join(" ", args.Where(a => a is "/uninstall" or "/quiet").DefaultIfEmpty("/uninstall")));
            return 0;
        }
        if (isQuiet)
        {
            if (!installation.WaitUntilClosed(TimeSpan.FromSeconds(60))) return 2;
            installation.Delete(withData: false);
            return 0;
        }
        Application.Run(new RemoveWindow(installation));
        return 0;
    }

    public static void Start(string program, string arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(program, arguments) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(program) });
    }
}