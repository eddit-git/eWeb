namespace eWeb.Core;

/// <param name="Latency">Added to every request.</param>
/// <param name="Down">Kilobits per second, or 0 for no limit.</param>
public sealed record NetworkSpeed(string Name, TimeSpan Latency, int Down, int Up, bool IsOffline = false)
{
    public static NetworkSpeed Full { get; } = new("Full speed", default, 0, 0);

    public static IReadOnlyList<NetworkSpeed> All { get; } =
    [
        Full,
        new("Fast 4G", TimeSpan.FromMilliseconds(60), 9000, 1500),
        new("Slow 4G", TimeSpan.FromMilliseconds(150), 1600, 750),
        new("3G", TimeSpan.FromMilliseconds(400), 400, 400),
        new("Offline", default, 0, 0, IsOffline: true),
    ];
}

/// <param name="PixelRatio">Physical pixels for each pixel of the page.</param>
/// <param name="IsMobile">Touch instead of a mouse, and the page learns that it runs on a phone or tablet.</param>
public sealed record TestDevice(string Name, int Width, int Height, double PixelRatio, bool IsMobile)
{
    /// <summary>Sizes that are common today, without the name of any product.</summary>
    public static IReadOnlyList<TestDevice> All { get; } =
    [
        new("Small phone", 360, 640, 3, true), new("Phone", 390, 844, 3, true), new("Large phone", 430, 932, 3, true),
        new("Tablet", 820, 1180, 2, true), new("Large tablet", 1024, 1366, 2, true),
        new("Laptop", 1366, 768, 1, false), new("Desktop", 1920, 1080, 1, false),
    ];
}

/// <summary>What a developer lets one tab believe, to see how a page copes with it. It ends with the tab.</summary>
public sealed record PageTest
{
    public const int SmallestSide = 50, LargestSide = 5000;

    public static PageTest None { get; } = new();

    /// <summary>In pixels of the page, or 0 for the size the page really has.</summary>
    public int Width { get; init; }
    public int Height { get; init; }
    public double PixelRatio { get; init; }
    public bool IsMobile { get; init; }

    public NetworkSpeed Speed { get; init; } = NetworkSpeed.Full;

    /// <summary>How many times slower scripts and drawing are.</summary>
    public int Slowdown { get; init; } = 1;

    public bool SkipsCache { get; init; }

    /// <summary>Addresses that are not loaded, separated by commas or lines. A star stands for anything.</summary>
    public string Blocked { get; init; } = "";

    public bool HasSize => Width > 0 && Height > 0;

    public IReadOnlyList<string> BlockedPatterns => [.. Blocked.Split([',', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(p => p.Contains('*') ? p : $"*{p}*")];

    /// <summary>The same device, held the other way.</summary>
    public PageTest Rotate() => this with { Width = Height, Height = Width };

    public PageTest On(TestDevice? device) => device is null ? this with { Width = 0, Height = 0, PixelRatio = 0, IsMobile = false }
        : this with { Width = device.Width, Height = device.Height, PixelRatio = device.PixelRatio, IsMobile = device.IsMobile };

    /// <summary>How much a page of this size has to shrink to fit.</summary>
    public double GetScale(double width, double height) => HasSize && width > 0 && height > 0 ? Math.Min(1, Math.Min(width / Width, height / Height)) : 1;
}