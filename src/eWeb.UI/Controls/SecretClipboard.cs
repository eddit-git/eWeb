using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;

namespace eWeb.UI.Controls;

/// <summary>Copies passwords so that Windows keeps them out of clipboard history and other PCs, and removes them after a while.</summary>
internal static class SecretClipboard
{
    private static DispatcherTimer? _timer;
    private static string _secret = "";

    /// <param name="seconds">Zero keeps the text.</param>
    /// <returns>False when another program is holding the clipboard.</returns>
    public static bool Copy(string text, int seconds)
    {
        var data = new DataObject(DataFormats.UnicodeText, text);
        data.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream(new byte[4]));
        data.SetData("CanIncludeInClipboardHistory", new MemoryStream(new byte[4]));
        data.SetData("CanUploadToCloudClipboard", new MemoryStream(new byte[4]));
        try { Clipboard.SetDataObject(data, copy: true); }
        catch (ExternalException) { return false; }

        _timer?.Stop();
        if (seconds <= 0) return true;
        if (_timer is null)
        {
            _timer = new DispatcherTimer();
            _timer.Tick += (_, _) => Clear();
            Application.Current.Exit += (_, _) => Clear();
        }
        _secret = text;
        _timer.Interval = TimeSpan.FromSeconds(seconds);
        _timer.Start();
        return true;
    }

    private static void Clear()
    {
        _timer!.Stop();
        if (_secret.Length == 0) return;
        try
        {
            // Something the user copied since then is none of our business.
            if (Clipboard.GetText() == _secret) Clipboard.Clear();
            _secret = "";
        }
        // Another program is using the clipboard right now.
        catch (ExternalException)
        {
            _timer.Interval = TimeSpan.FromSeconds(1);
            _timer.Start();
        }
    }
}
