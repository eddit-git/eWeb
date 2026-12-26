namespace eWeb.Core;

/// <summary>Stored by number, so existing values must keep theirs.</summary>
public enum SitePermission
{
    Camera = 0, Microphone = 1, Location = 2, Notifications = 3, Clipboard = 4, Popups = 5, AutomaticDownloads = 6, JavaScript = 7, Images = 8, Sound = 9,
    Autoplay = 10, Fullscreen = 11, ScreenSharing = 12, ExternalPrograms = 13, Midi = 14, PersistentStorage = 15, FileEditing = 16, LocalFonts = 17, WindowPlacement = 18, MotionSensors = 19,
    Autofill = 20,
}

public enum PermissionDecision { Ask, Allow, Block }

/// <param name="Request">Completes "example.com wants to ...". Empty when the permission is only a switch.</param>
public sealed record PermissionInfo(SitePermission Kind, string Title, string Description, string Glyph, PermissionDecision Default, string Request = "")
{
    /// <summary>False for things a page simply does, where a question would come too late.</summary>
    public bool CanAsk => Request.Length > 0;

    /// <summary>False when one answer would cover very different things, such as any program on this PC.</summary>
    public bool CanAlwaysAllow => Kind != SitePermission.ExternalPrograms;

    public static IReadOnlyList<PermissionInfo> All { get; } =
    [
        new(SitePermission.Camera, "Camera", "See through your camera", "\uE722", PermissionDecision.Ask, "use your camera"),
        new(SitePermission.Microphone, "Microphone", "Listen through your microphone", "\uE720", PermissionDecision.Ask, "use your microphone"),
        new(SitePermission.Location, "Location", "Know where you are", "\uE81D", PermissionDecision.Ask, "know your location"),
        new(SitePermission.Notifications, "Notifications", "Show messages in Windows", "\uEA8F", PermissionDecision.Ask, "show notifications"),
        new(SitePermission.ScreenSharing, "Screen sharing", "Record a window or screen that you pick", "\uE7F4", PermissionDecision.Ask, "record your screen"),
        new(SitePermission.Clipboard, "Clipboard", "Read text and images you copied", "\uE77F", PermissionDecision.Ask, "read what you copied"),
        new(SitePermission.ExternalPrograms, "Other programs", "Open links in programs on this PC", "\uE8A7", PermissionDecision.Ask, "open another program"),
        new(SitePermission.FileEditing, "File editing", "Change files and folders that you pick", "\uE8A5", PermissionDecision.Ask, "change files on this PC"),
        new(SitePermission.AutomaticDownloads, "Several downloads", "Download files one after another", "\uE896", PermissionDecision.Ask, "download several files"),
        new(SitePermission.PersistentStorage, "Permanent storage", "Keep data even when disk space runs low", "\uEDA2", PermissionDecision.Ask, "store data permanently"),
        new(SitePermission.Midi, "MIDI devices", "Use connected music devices", "\uE8D6", PermissionDecision.Ask, "use your MIDI devices"),
        new(SitePermission.LocalFonts, "Installed fonts", "List the fonts on this PC, which helps to recognise you", "\uE8D2", PermissionDecision.Ask, "see your installed fonts"),
        new(SitePermission.WindowPlacement, "Several screens", "Learn about your screens and place windows on them", "\uE7F4", PermissionDecision.Ask, "manage windows on all your screens"),
        new(SitePermission.MotionSensors, "Motion sensors", "Read tilt and light sensors", "\uE957", PermissionDecision.Ask, "use motion sensors"),
        new(SitePermission.Popups, "Popups", "Open new tabs you did not ask for", "\uE78B", PermissionDecision.Block),
        new(SitePermission.JavaScript, "JavaScript", "Run scripts. Most sites do not work without them", "\uE943", PermissionDecision.Allow),
        new(SitePermission.Images, "Images", "Load pictures", "\uEB9F", PermissionDecision.Allow),
        new(SitePermission.Sound, "Sound", "Play sound", "\uE767", PermissionDecision.Allow),
        new(SitePermission.Autoplay, "Autoplay with sound", "Start sound before you click anything on the page", "\uE768", PermissionDecision.Block),
        new(SitePermission.Fullscreen, "Full screen", "Cover the whole screen", "\uE740", PermissionDecision.Allow),
        new(SitePermission.Autofill, "Autofill", "Get suggestions from your saved addresses and cards", "\uE8AC", PermissionDecision.Allow),
    ];

    public static PermissionInfo Of(SitePermission kind) => All.First(p => p.Kind == kind);
}

/// <param name="IsTemporary">Forgotten when eWeb closes.</param>
public sealed record PermissionEntry(string Origin, SitePermission Kind, PermissionDecision Decision, DateTimeOffset ChangedAt, DateTimeOffset LastUsed, bool IsTemporary);

/// <summary>What sites of one profile may do. Decisions made in private windows are never stored.</summary>
public interface IPermissionService
{
    IReadOnlyList<PermissionEntry> Entries { get; }

    /// <summary>May be raised on any thread.</summary>
    event EventHandler? Changed;

    Task StartAsync();

    /// <param name="origin">Of the page or frame that asks, such as https://example.com.</param>
    PermissionDecision Check(SitePermission kind, string origin, bool isPrivate);

    /// <summary>The decision made for this site itself, or null when the general one applies.</summary>
    PermissionDecision? GetOwn(SitePermission kind, string origin, bool isPrivate);

    PermissionDecision GetDefault(SitePermission kind);
    Task SetDefaultAsync(SitePermission kind, PermissionDecision decision);

    /// <param name="decision">Null returns the site to the general decision.</param>
    Task SetAsync(SitePermission kind, string origin, PermissionDecision? decision, bool isTemporary, bool isPrivate);

    /// <summary>An allowed site made use of its permission, which keeps it from expiring.</summary>
    void RecordUse(SitePermission kind, string origin);

    Task ResetSiteAsync(string origin);

    /// <summary>The last private window closed.</summary>
    void ForgetPrivate();
}

/// <summary>A question from a page. <see cref="Answer"/> must be called exactly once, and is called for you when the page goes away.</summary>
public sealed class PermissionRequest(SitePermission kind, string origin, string detail, Action<bool> answer)
{
    private bool _answered;

    public SitePermission Kind { get; } = kind;

    /// <summary>The site that really asks, which can be a frame inside another page.</summary>
    public string Origin { get; } = origin;

    /// <summary>What exactly is wanted, such as the address for another program. Comes from the page.</summary>
    public string Detail { get; } = detail;

    public bool IsAnswered => _answered;

    public event EventHandler? Answered;

    public void Answer(bool isAllowed)
    {
        if (_answered) return;
        _answered = true;
        answer(isAllowed);
        Answered?.Invoke(this, EventArgs.Empty);
    }
}
