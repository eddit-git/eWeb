namespace eWeb.Core;

public enum FlagRisk { Low, Medium, High }

/// <summary>One experimental part of Chromium. Nothing here belongs to the protection of pages.</summary>
/// <param name="Switch">A command line switch, or "js:" with an option of the script engine.</param>
public sealed record EngineFlag(string Id, string Category, string Name, string Description, FlagRisk Risk, string Switch)
{
    /// <summary>The main version of Chromium in which every flag below was found and tried.</summary>
    public const int CheckedVersion = 158;

    public static IReadOnlyList<EngineFlag> All { get; } =
    [
        new("srgb", "Rendering", "Draw all colors as sRGB", "Ignores the color profile of the monitor. Helps when colors look washed out, or differ from other programs.", FlagRisk.Low, "--force-color-profile=srgb"),
        new("gpu-blocklist", "Rendering", "Use the graphics card even if its driver has known faults", "Chromium keeps a list of drivers that draw wrongly or crash. This ignores the list.", FlagRisk.High, "--ignore-gpu-blocklist"),
        new("zero-copy", "Rendering", "Draw straight into graphics memory", "Saves copying the tiles of a page. Faster on some graphics chips, slower or faulty on others.", FlagRisk.Medium, "--enable-zero-copy"),
        new("webgpu", "Rendering", "WebGPU on every graphics card", "Also allows parts of WebGPU that are unfinished or were not checked for this card. A page could crash the driver.", FlagRisk.High, "--enable-unsafe-webgpu"),
        new("webgl-drafts", "Rendering", "Unfinished WebGL extensions", "For testing graphics code that needs them.", FlagRisk.Medium, "--enable-webgl-draft-extensions"),
        new("web-platform", "Web platform", "Experimental web platform features", "Turns on many unfinished parts of HTML, CSS and scripting at once. Some sites behave differently or stop working.", FlagRisk.High, "--enable-experimental-web-platform-features"),
        new("js-drafts", "JavaScript", "Unfinished JavaScript features", "Language features that are complete in the script engine, but not released yet.", FlagRisk.Medium, "js:--harmony"),
        new("js-gc", "JavaScript", "Let pages call the garbage collector", "Adds the function gc(), for looking for memory leaks. Every site can see it.", FlagRisk.Medium, "js:--expose-gc"),
        new("autoplay", "Media", "Media starts only after a click on the page", "Stricter than Chromium, which also counts clicks from earlier visits. Some players need a second click.", FlagRisk.Low, "--autoplay-policy=user-gesture-required"),
        new("no-speech", "Privacy", "No speech interface", "Pages can neither listen to speech nor read text aloud, and cannot list the voices of this PC.", FlagRisk.Low, "--disable-speech-api"),
        new("no-webgl", "Privacy", "No WebGL", "Pages cannot draw in 3D, and cannot use it to recognize this PC. Maps and games may stay empty.", FlagRisk.Medium, "--disable-webgl"),
        new("no-canvas", "Privacy", "Pages cannot read their drawings back", "Stops a common way to recognize a PC. Image editors and some sign-in checks on websites stop working.", FlagRisk.Medium, "--disable-reading-from-canvas"),
        new("small-memory", "Memory", "Behave as on a PC with little memory", "Smaller caches and fewer things prepared ahead. Uses less memory and is slower.", FlagRisk.Medium, "--enable-low-end-device-mode"),
        new("fps", "Debugging", "Show frames per second", "Draws a meter over every page.", FlagRisk.Low, "--show-fps-counter"),
        new("paint", "Debugging", "Show what is drawn again", "Frames every part of a page at the moment it changes. Flickers strongly.", FlagRisk.Low, "--show-paint-rects"),
        new("shifts", "Debugging", "Show what moves while loading", "Colors the parts of a page that jump to another place.", FlagRisk.Low, "--show-layout-shift-regions"),
        new("layers", "Debugging", "Show borders of layers", "Frames the parts of a page that the graphics card puts together.", FlagRisk.Low, "--show-composited-layer-borders"),
    ];

    public static IReadOnlyList<EngineFlag> Read(string text) => [.. All.Where(f => text.Split(',').Contains(f.Id))];

    public static string Write(IEnumerable<EngineFlag> flags) => string.Join(',', flags.Select(f => f.Id));

    /// <param name="options">Further options of the script engine. Chromium only listens to one switch with such options.</param>
    public static IEnumerable<string> ToSwitches(IReadOnlyList<EngineFlag> flags, IEnumerable<string> options)
    {
        foreach (var flag in flags.Where(f => !f.Switch.StartsWith("js:", StringComparison.Ordinal))) yield return flag.Switch;
        var script = options.Concat(flags.Where(f => f.Switch.StartsWith("js:", StringComparison.Ordinal)).Select(f => f.Switch[3..])).ToList();
        if (script.Count > 0) yield return $"--js-flags={string.Join(',', script)}";
    }
}

/// <summary>How eWeb was started this time.</summary>
/// <param name="IsSafeMode">Without experiments, add-ons and graphics card. Also resets the experiments.</param>
public sealed record StartOptions(bool IsSafeMode);