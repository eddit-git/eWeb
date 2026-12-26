using System.Globalization;
using System.IO;
using eWeb.Core;
using eWeb.Diagnostics;
using eWeb.Security;
using Xunit;

namespace eWeb.Tests;

public class AddressParserTests
{
    private static readonly SearchEngine DuckDuckGo = SearchEngine.BuiltIn[0];

    private static Uri? Resolve(string? text) => AddressParser.Resolve(text, SearchEngine.BuiltIn, DuckDuckGo);

    [Theory]
    [InlineData("example.com", "https://example.com/")]
    [InlineData("  example.com/a?b=c#d  ", "https://example.com/a?b=c#d")]
    [InlineData("example.com:8443/x", "https://example.com:8443/x")]
    [InlineData("http://example.com", "http://example.com/")]
    [InlineData("localhost:3000", "http://localhost:3000/")]
    [InlineData("127.0.0.1:8080", "http://127.0.0.1:8080/")]
    [InlineData("[::1]:8080", "http://[::1]:8080/")]
    [InlineData("192.168.1.1", "https://192.168.1.1/")]
    [InlineData("żółw.pl", "https://żółw.pl/")]
    [InlineData("about:blank", "about:blank")]
    [InlineData("eweb://settings", "eweb://settings")]
    public void Addresses_open_directly(string input, string expected) => Assert.Equal(new Uri(expected), Resolve(input));

    [Theory]
    [InlineData("weather in warsaw")]
    [InlineData("eweb")]
    [InlineData("1.5")]
    [InlineData("what is example.com")]
    [InlineData("someone@example.com")]
    [InlineData("javascript:alert(1)")]
    [InlineData("C# & .NET?")]
    public void Everything_else_is_searched_with_the_text_intact(string input)
    {
        var uri = Resolve(input)!;
        Assert.Equal("duckduckgo.com", uri.Host);
        Assert.Equal("?q=" + Uri.EscapeDataString(input), uri.Query);
    }

    [Fact]
    public void A_keyword_searches_with_its_own_engine()
    {
        Assert.Equal("https://www.google.com/search?q=two%20words", Resolve("g two words")!.AbsoluteUri);
        Assert.Equal("duckduckgo.com", Resolve("g ")!.Host);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public void Empty_input_does_nothing(string? input) => Assert.Null(Resolve(input));
}

public class CalculatorTests
{
    [Theory]
    [InlineData("2+2", "4")]
    [InlineData("2 + 3 * 4", "14")]
    [InlineData("(2+3)*4 =", "20")]
    [InlineData("-2^2", "-4")]
    [InlineData("2^3^2", "512")]
    [InlineData("10 % 4", "2")]
    [InlineData("0,1+0.2", "0.3")]
    [InlineData("3--2", "5")]
    public void Calculations_are_evaluated(string input, string expected) =>
        Assert.Equal(expected, Calculator.TryEvaluate(input)?.Replace(CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator, "."));

    [Theory]
    [InlineData("2024")]
    [InlineData("-5")]
    [InlineData("2+")]
    [InlineData("(2+3")]
    [InlineData("1/0")]
    [InlineData("c++ 2+2")]
    [InlineData("2024-01-02")]
    [InlineData("a-b")]
    public void Anything_else_is_not_a_calculation(string input) => Assert.Null(Calculator.TryEvaluate(input));
}

public class NavigationPolicyTests
{
    [Theory]
    [InlineData("https://example.com", true, true)]
    [InlineData("http://example.com", true, true)]
    [InlineData("about:blank", true, true)]
    [InlineData("data:text/html,x", true, false)]
    [InlineData("data:text/html,x", false, true)]
    [InlineData("blob:https://example.com/1", false, true)]
    [InlineData("file:///C:/Windows/win.ini", true, false)]
    [InlineData("file:///C:/Windows/win.ini", false, false)]
    [InlineData("javascript:alert(1)", true, false)]
    [InlineData("edge://settings", true, false)]
    [InlineData("eweb://settings", true, false)]
    [InlineData("about:version", true, false)]
    [InlineData("mailto:someone@example.com", true, false)]
    [InlineData("not an address", true, false)]
    [InlineData(null, true, false)]
    public void Only_web_content_is_allowed(string? address, bool isMainFrame, bool expected) =>
        Assert.Equal(expected, NavigationPolicy.IsAllowed(address, isMainFrame));
}

public class HostInspectorTests
{
    [Theory]
    [InlineData("https://example.com/", false)]
    [InlineData("https://żółw.pl/", false)]
    [InlineData("https://пример.рф/", false)]
    [InlineData("https://аpple.com/", true)]      // Cyrillic а
    [InlineData("https://gооgle.com/", true)]     // Cyrillic о
    [InlineData("https://раура.com/", true)]      // Entirely Cyrillic look-alikes under a Latin ending
    public void Look_alike_hosts_are_flagged(string address, bool suspicious) =>
        Assert.Equal(suspicious, HostInspector.Inspect(new Uri(address)).IsSuspicious);

    [Fact]
    public void Suspicious_hosts_are_shown_in_punycode() =>
        Assert.StartsWith("xn--", HostInspector.Inspect(new Uri("https://аpple.com/")).DisplayHost);
}

public class LogRedactorTests
{
    [Fact]
    public void Logged_addresses_reveal_nothing_about_the_site()
    {
        Assert.Equal("https:", LogRedactor.Address(new Uri("https://user:secret@private.example/path?token=abc#frag")));
        Assert.Equal("(none)", LogRedactor.Address(null));
    }
}

public class AppPathsTests
{
    [Fact]
    public void Data_dir_argument_redirects_every_location()
    {
        var root = Path.Combine(Path.GetTempPath(), "eweb-paths");
        var paths = AppPaths.FromArguments(["--data-dir", root + Path.DirectorySeparatorChar]);
        Assert.Equal(root, paths.Root);
        Assert.All([paths.Logs, paths.ProfileList, paths.ForProfile("x").Engine], p => Assert.StartsWith(root, p));
    }

    [Fact]
    public void Data_dir_without_a_path_is_an_error() =>
        Assert.Throws<ArgumentException>(() => AppPaths.FromArguments(["--data-dir"]));
}

public class SandboxEvaluationTests
{
    private static EngineProcess Process(string type, int? integrity) => new(1, type, "", integrity);

    [Fact]
    public void Status_reflects_the_weakest_renderer()
    {
        Assert.Equal(SandboxStatus.Active, DiagnosticsService.Evaluate([Process("browser", 0x2000), Process("renderer", 0)]));
        Assert.Equal(SandboxStatus.Inactive, DiagnosticsService.Evaluate([Process("renderer", 0), Process("renderer", 0x2000)]));
        Assert.Equal(SandboxStatus.Unknown, DiagnosticsService.Evaluate([Process("renderer", 0), Process("renderer", null)]));
        Assert.Equal(SandboxStatus.Unknown, DiagnosticsService.Evaluate([Process("browser", 0x2000)]));
    }

    [Theory]
    [InlineData("\"x.exe\" --type=renderer --lang=pl", "renderer")]
    [InlineData("\"x.exe\" --type=gpu-process", "gpu-process")]
    [InlineData("\"x.exe\" --embedded", "browser")]
    public void Process_type_is_read_from_the_command_line(string commandLine, string expected) =>
        Assert.Equal(expected, DiagnosticsService.GetProcessType(commandLine));
}
