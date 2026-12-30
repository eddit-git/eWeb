using eWeb.Chromium;
using eWeb.Core;
using eWeb.Storage;
using eWeb.UI.Controls;
using Microsoft.Extensions.Logging.Abstractions;
using System.Windows;
using Xunit;

namespace eWeb.Tests;

public class EngineArgumentTests : DatabaseTest
{
    private string[] GetArguments(ISettingsService settings) =>
        [.. new WebViewEngine(Profile, new FakeDiagnostics(), new FakeShield(), settings, new PermissionService(Database, settings, Time), new SiteLookStore(Database), new ProxySignIn(), new StartOptions(false), NullLogger<WebViewEngine>.Instance).GetArguments()];

    [Fact]
    public void Nothing_is_added_without_a_changed_setting()
    {
        var settings = NewSettings();
        settings.Set(BrowserSettings.LowMemoryMode, false);
        Assert.DoesNotContain(GetArguments(settings), a =>
            !a.StartsWith("--webrtc", StringComparison.Ordinal) &&
            a != "--test-third-party-cookie-phaseout" &&
            a != "--safebrowsing-disable-download-protection" &&
            a != "--disable-features=msSmartScreenProtection");
    }

    [Fact]
    public void Low_memory_mode_disables_heavy_features()
    {
        var arguments = GetArguments(NewSettings());
        Assert.Contains(arguments, a => a.StartsWith("--disable-features=", StringComparison.Ordinal) && a.Contains("BackForwardCache", StringComparison.Ordinal) && a.Contains("Prerender2", StringComparison.Ordinal));
    }

    [Fact]
    public void Each_engine_setting_becomes_its_switch()
    {
        var settings = NewSettings();
        settings.Set(BrowserSettings.HardwareAcceleration, false);
        settings.Set(BrowserSettings.VideoAcceleration, false);
        settings.Set(BrowserSettings.GraphicsBackend, GraphicsBackend.OpenGL);
        settings.Set(BrowserSettings.SmoothScrolling, false);
        settings.Set(BrowserSettings.LimitBackgroundPages, false);
        settings.Set(BrowserSettings.PageProcesses, 4);
        settings.Set(BrowserSettings.CacheMegabytes, 2000);
        settings.Set(BrowserSettings.ScriptCompiler, false);
        settings.Set(BrowserSettings.LowMemoryMode, false);
        settings.Set(BrowserSettings.UseQuic, false);
        settings.Set(BrowserSettings.ProxyMode, ProxyMode.None);
        var arguments = GetArguments(settings);
        Assert.All(["--disable-gpu", "--disable-accelerated-video-decode", "--use-angle=gl", "--disable-smooth-scrolling", "--disable-background-timer-throttling",
            "--disable-renderer-backgrounding", "--renderer-process-limit=4", "--disk-cache-size=2097152000", "--js-flags=--jitless", "--disable-quic", "--no-proxy-server"], a => Assert.Contains(a, arguments));
        Assert.DoesNotContain(arguments, a => a.Contains("sandbox", StringComparison.Ordinal) || a.Contains("web-security", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("socks5://127.0.0.1:1080", "--proxy-server=socks5://127.0.0.1:1080")]
    [InlineData("http://proxy.example.com:8080/", "--proxy-server=http://proxy.example.com:8080")]
    [InlineData("http://[::1]:8080", "--proxy-server=http://[::1]:8080")]
    public void A_proxy_is_passed_on(string address, string expected)
    {
        var settings = NewSettings();
        settings.Set(BrowserSettings.ProxyMode, ProxyMode.Custom);
        settings.Set(BrowserSettings.ProxyAddress, address);
        Assert.Contains(expected, GetArguments(settings));
    }

    [Theory]
    [InlineData("127.0.0.1:1080")]
    [InlineData("http://user:secret@proxy.example.com:8080")]
    [InlineData("http://a:80 --no-sandbox")]
    [InlineData("http://a:80/ --no-sandbox")]
    [InlineData("file:///c:/proxy.pac")]
    public void A_proxy_that_would_not_work_is_refused(string address) =>
        Assert.ThrowsAny<ArgumentException>(() => NewSettings().Set(BrowserSettings.ProxyAddress, address));
}

public class ParticleFieldTests
{
    [Fact]
    public void The_ring_follows_the_pointer_the_same_way_at_any_frame_rate()
    {
        Point slow = new(0, 0), fast = new(0, 0), target = new(400, 200);
        for (var i = 0; i < 30; i++) slow = ParticleField.Follow(slow, target, 1 / 30.0);
        for (var i = 0; i < 120; i++) fast = ParticleField.Follow(fast, target, 1 / 120.0);
        Assert.Equal(slow.X, fast.X, 6);
        Assert.InRange(slow.X, 380, 400);
        Assert.Equal(target, ParticleField.Follow(target, target, 1));
    }
}