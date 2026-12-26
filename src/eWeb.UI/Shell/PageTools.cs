using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eWeb.Core;
using eWeb.UI.Controls;
using eWeb.UI.Pages;
using QRCoder;

namespace eWeb.UI.Shell;

/// <summary>What can be done with the page in front and the text chosen in it.</summary>
public sealed partial class BrowserWindowViewModel
{
    /// <summary>The site of the active page that can have a look of its own, or null.</summary>
    public string? LookHost => !IsPrivate && ActiveTab.Content == TabContent.Page && ActiveTab.Address.Scheme is "http" or "https" ? ActiveTab.Address.IdnHost.ToLowerInvariant() : null;

    public ShareViewModel Share => field ??= new ShareViewModel(this);

    /// <summary>Darkens the site of the active page, or shows it as it was made.</summary>
    public async Task ToggleDarkAsync()
    {
        if (LookHost is not { } host) return;
        var look = Context.SiteLooks.Find(host) ?? new SiteLook(host, SiteDarkness.General, "");
        var isGeneral = Context.Settings.Get(BrowserSettings.DarkenWebsites);
        var isDark = look.Darkness == SiteDarkness.Darkened || look.Darkness == SiteDarkness.General && isGeneral;
        await Context.SiteLooks.SetAsync(look with { Darkness = isDark == isGeneral ? isDark ? SiteDarkness.Original : SiteDarkness.Darkened : SiteDarkness.General });
        ActiveTab.Notice = isDark ? $"{host} is shown in its own colors." : $"{host} is darkened. Sites with a dark look of their own stay as they are.";
    }

    /// <summary>Opens the rules of the active site for editing.</summary>
    public void EditLook()
    {
        var host = LookHost;
        OpenInternal("looks");
        if (host is not null) (ActiveTab.Element as LooksViewModel)?.Edit(host);
    }

    public async Task TogglePictureInPictureAsync()
    {
        var tab = ActiveTab;
        if (tab.View is { } view && !await view.TogglePictureInPictureAsync()) tab.Notice = "No video that can be moved into a small window was found. Videos inside an embedded page have their own menu: click them twice with the right mouse button.";
    }

    // ---- Translation ----

    private bool ChooseTranslator()
    {
        if (Context.Settings.Get(BrowserSettings.Translator) != TranslationProvider.None) return true;
        if (!Shell.Dialogs.Confirm("Translate with Google?", "Google receives the address of the page or the text you selected, and shows the translation on its own website. You can choose a server of your own in the settings instead.", "Use Google Translate")) return false;
        Context.Settings.Set(BrowserSettings.Translator, TranslationProvider.Google);
        return true;
    }

    /// <summary>Translates the active page with the chosen provider, or shows the original again.</summary>
    public async Task TranslateAsync()
    {
        var (tab, address) = (ActiveTab, ActiveTab.Address);
        if (tab.View is not { } view) return;
        if (view.IsTranslated)
        {
            await view.RestoreTextsAsync();
            tab.Notice = "This is the original text.";
            return;
        }
        if (!ChooseTranslator()) return;
        var language = Context.Settings.Get(BrowserSettings.TranslationLanguage);
        if (Context.Settings.Get(BrowserSettings.Translator) == TranslationProvider.Google) { OpenLink(tab, Translation.GooglePage(address, language), activate: true); return; }
        if (GetServer(tab) is not { } server) return;

        tab.Notice = "Translating…";
        var texts = await view.GetTextsAsync();
        try
        {
            foreach (var (first, count) in Translation.Split(texts))
            {
                var answer = await Context.Translations.TranslateAsync(server, language, [.. texts.Skip(first).Take(count)], CancellationToken.None);
                // The answers belong to a page that is no longer there.
                if (tab.View != view || tab.Address != address) return;
                await view.ReplaceTextsAsync(first, answer);
            }
            tab.Notice = texts.Count == 0 ? "This page has no text to translate." : "Translated. Use the same command again to see the original.";
        }
        catch (TranslationException ex) { tab.Notice = ex.Message; }
    }

    /// <summary>Translates a text the user selected.</summary>
    public async Task TranslateTextAsync(string text)
    {
        const int Most = 3000;
        var tab = ActiveTab;
        if (!ChooseTranslator()) return;
        if (text.Length > Most) text = text[..Most];
        var language = Context.Settings.Get(BrowserSettings.TranslationLanguage);
        if (Context.Settings.Get(BrowserSettings.Translator) == TranslationProvider.Google) { OpenLink(tab, Translation.GoogleText(text, language), activate: true); return; }
        if (GetServer(tab) is not { } server) return;
        try { tab.Notice = (await Context.Translations.TranslateAsync(server, language, [text], CancellationToken.None))[0]; }
        catch (TranslationException ex) { tab.Notice = ex.Message; }
    }

    private Uri? GetServer(TabViewModel tab)
    {
        var server = Translation.ToServer(Context.Settings.Get(BrowserSettings.TranslationServer));
        if (server is null) tab.Notice = "Enter the address of your LibreTranslate server in the settings under Translation first.";
        return server;
    }

    // ---- Selected text ----

    public void CopyWithSource(string text) => Clipboard.SetText($"“{text}”\n{ActiveTab.Title}, {Context.Shield.RemoveTrackingParameters(ActiveTab.Address).AbsoluteUri}");

    public async Task KeepTextAsync(string text)
    {
        var tab = ActiveTab;
        await Context.Notes.AddAsync($"{text}\n\n{tab.Title}\n{tab.Address.AbsoluteUri}");
        tab.Notice = "Saved to your notes in the side panel.";
    }
}

/// <summary>Passes the address of a page on: to the clipboard, into an email or to a phone.</summary>
public sealed partial class ShareViewModel(BrowserWindowViewModel window) : ObservableObject
{
    private Uri _address = new("about:blank");
    private string _title = "";

    [ObservableProperty] public partial string Address { get; private set; } = "";
    [ObservableProperty] public partial ImageSource? Code { get; private set; }
    [ObservableProperty] public partial bool HasTracking { get; private set; }
    [ObservableProperty] public partial bool LeavesOutTracking { get; set; } = true;

    public event EventHandler? Opened;
    public event EventHandler? Closed;

    public static bool CanShare(TabViewModel tab) => tab.Content == TabContent.Page && tab.Address.Scheme is "http" or "https";

    public void Open()
    {
        if (!CanShare(window.ActiveTab)) return;
        (_address, _title) = (window.ActiveTab.Address, window.ActiveTab.Title);
        HasTracking = window.Context.Shield.RemoveTrackingParameters(_address) != _address;
        Update();
        Opened?.Invoke(this, EventArgs.Empty);
    }

    partial void OnLeavesOutTrackingChanged(bool value) => Update();

    private void Update()
    {
        Address = (LeavesOutTracking ? window.Context.Shield.RemoveTrackingParameters(_address) : _address).AbsoluteUri;
        Code = Pictures.Decode(CreateCode(Address, 4), width: 0);
    }

    /// <returns>A PNG picture, or null if the text does not fit into a QR code.</returns>
    internal static byte[]? CreateCode(string text, int pixelsPerModule)
    {
        try
        {
            using var data = QRCodeGenerator.GenerateQrCode(text, QRCodeGenerator.ECCLevel.M);
            using var code = new PngByteQRCode(data);
            return code.GetGraphic(pixelsPerModule);
        }
        catch (QRCoder.Exceptions.DataTooLongException) { return null; }
    }

    [RelayCommand]
    private void Copy()
    {
        Clipboard.SetText(Address);
        Closed?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void Email()
    {
        Closed?.Invoke(this, EventArgs.Empty);
        try { using var _ = Process.Start(new ProcessStartInfo(ToMail(_title, Address)) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { window.ActiveTab.Notice = "Windows has no program for emails."; }
    }

    /// <summary>A draft without a receiver. Windows cuts off very long ones, so the title gives way to the address.</summary>
    internal static string ToMail(string title, string address) => $"mailto:?subject={Uri.EscapeDataString(title.Length > 200 ? title[..200] : title)}&body={Uri.EscapeDataString(address)}";

    [RelayCommand]
    private void SaveCode()
    {
        if (CreateCode(Address, 16) is not { } picture) return;
        Closed?.Invoke(this, EventArgs.Empty);
        if (window.Shell.Dialogs.SaveFile("Save the QR code", "QR code.png", "PNG pictures|*.png") is not { } path) return;
        try { File.WriteAllBytes(path, picture); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { window.ActiveTab.Notice = ex.Message; }
    }
}