using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using eWeb.Core;

namespace eWeb.UI.Shell;

/// <param name="Device">Null for the size the page really has.</param>
public sealed record DeviceChoice(string Label, TestDevice? Device);

public sealed record SlowdownChoice(string Label, int Times);

/// <summary>The bar above a page that simulates other devices, slow networks and slow processors in the active tab.</summary>
public sealed partial class TestBarViewModel(BrowserWindowViewModel window) : ObservableObject
{
    private static readonly DeviceChoice Own = new("This window", null), Custom = new("Own size", null);

    public static IReadOnlyList<DeviceChoice> Devices { get; } = [Own, .. TestDevice.All.Select(d => new DeviceChoice($"{d.Name}  {d.Width} × {d.Height}", d)), Custom];
    public static IReadOnlyList<SlowdownChoice> Slowdowns { get; } = [new("Full processor", 1), new("2 times slower", 2), new("4 times slower", 4), new("6 times slower", 6), new("20 times slower", 20)];

    public static IReadOnlyList<NetworkSpeed> Speeds => NetworkSpeed.All;

    private bool _isReading;

    [ObservableProperty] public partial bool IsOpen { get; private set; }
    [ObservableProperty] public partial DeviceChoice Device { get; set; } = Own;
    [ObservableProperty] public partial string Width { get; set; } = "";
    [ObservableProperty] public partial string Height { get; set; } = "";
    [ObservableProperty] public partial bool IsMobile { get; set; }
    [ObservableProperty] public partial NetworkSpeed Speed { get; set; } = NetworkSpeed.Full;
    [ObservableProperty] public partial SlowdownChoice Slowdown { get; set; } = Slowdowns[0];
    [ObservableProperty] public partial bool SkipsCache { get; set; }
    [ObservableProperty] public partial string Blocked { get; set; } = "";
    [ObservableProperty] public partial string BlockedText { get; private set; } = "";
    [ObservableProperty] public partial string Scale { get; private set; } = "";
    [ObservableProperty] public partial bool HasSize { get; private set; }

    private PageTest Test { get => window.ActiveTab?.Test ?? PageTest.None; set { if (window.ActiveTab is { } tab) tab.Test = value; } }

    /// <summary>Closing the bar ends every simulation, so that none is forgotten.</summary>
    [RelayCommand]
    public void Toggle()
    {
        IsOpen = !IsOpen;
        if (!IsOpen) foreach (var tab in window.AllTabs.Where(t => t.Test != PageTest.None).ToList()) Change(tab, PageTest.None);
        Follow();
    }

    [RelayCommand]
    private void Reset()
    {
        if (window.ActiveTab is { } tab) Change(tab, PageTest.None);
        Follow();
    }

    [RelayCommand]
    private void Rotate()
    {
        if (!HasSize) return;
        Test = Test.Rotate();
        Follow();
    }

    /// <summary>Reads the numbers the user typed.</summary>
    [RelayCommand]
    private void UseSize()
    {
        if (Read(Width) is { } width && Read(Height) is { } height) Test = Test with { Width = width, Height = height, PixelRatio = Test.PixelRatio > 0 ? Test.PixelRatio : 1 };
        Follow();

        static int? Read(string text) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number is >= PageTest.SmallestSide and <= PageTest.LargestSide ? number : null;
    }

    [RelayCommand]
    private void UseBlocked()
    {
        Test = Test with { Blocked = Blocked.Trim() };
        ShowNotes();
    }

    internal void Follow()
    {
        var test = Test;
        _isReading = true;
        HasSize = test.HasSize;
        Device = !test.HasSize ? Own : Devices.FirstOrDefault(d => d.Device is { } known && test.On(known) == test) ?? Custom;
        (Width, Height) = test.HasSize ? (test.Width.ToString(CultureInfo.InvariantCulture), test.Height.ToString(CultureInfo.InvariantCulture)) : ("", "");
        (IsMobile, Speed, SkipsCache, Blocked) = (test.IsMobile, test.Speed, test.SkipsCache, test.Blocked);
        Slowdown = Slowdowns.First(s => s.Times == test.Slowdown);
        _isReading = false;
        ShowNotes();
    }

    partial void OnDeviceChanged(DeviceChoice value)
    {
        if (_isReading || value is null || window.ActiveTab is not { } tab) return;
        Change(tab, value == Custom ? tab.Test.HasSize ? tab.Test : tab.Test with { Width = 800, Height = 600, PixelRatio = 1 } : tab.Test.On(value.Device));
        Follow();
    }

    partial void OnIsMobileChanged(bool value)
    {
        if (_isReading || window.ActiveTab is not { } tab) return;
        Change(tab, tab.Test with { IsMobile = value });
        Follow();
    }

    partial void OnSpeedChanged(NetworkSpeed value) { if (!_isReading && value is not null) Test = Test with { Speed = value }; }

    partial void OnSlowdownChanged(SlowdownChoice value) { if (!_isReading && value is not null) Test = Test with { Slowdown = value.Times }; }

    partial void OnSkipsCacheChanged(bool value) { if (!_isReading) Test = Test with { SkipsCache = value }; }

    internal void ShowNotes()
    {
        Scale = HasSize && window.ActiveTab is { TestScale: < 1 } tab ? $"{tab.TestScale:P0}" : "";
        BlockedText = Test.BlockedPatterns.Count is > 0 and var count ? $"{count} blocked" : "Block";
    }

    /// <summary>Sites decide once, while they load, whether they are on a phone.</summary>
    private static void Change(TabViewModel tab, PageTest test)
    {
        var reloads = tab.Test.IsMobile != test.IsMobile;
        tab.Test = test;
        if (reloads && tab.Content == TabContent.Page) tab.Reload(ignoreCache: false);
    }
}