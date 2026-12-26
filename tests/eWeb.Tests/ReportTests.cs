using System.IO;
using System.IO.Compression;
using eWeb.Core;
using eWeb.Diagnostics;
using eWeb.Security;
using eWeb.UI.Pages;
using Xunit;

namespace eWeb.Tests;

public sealed class ReportTests : ShellTest
{
    [Theory]
    [InlineData("Failed for https://bank.example/account?id=5 now", "Failed for https://(removed) now")]
    [InlineData(@"{""Path"":""C:\\Users\\ann\\AppData\\x.db""}", @"{""Path"":""%USERPROFILE%\\AppData\\x.db""}")]
    [InlineData(@"Could not find C:\Users\ANN\file", @"Could not find %USERPROFILE%\file")]
    [InlineData("No such host is known. (bank.example:443)", "No such host is known. ((host))")]
    [InlineData("Mail to ann.lee@mail.example failed on ANN-PC for ann", "Mail to (mail address) failed on (computer) for (user)")]
    [InlineData("planning 12:30:45 at eWeb.Core.Find", "planning 12:30:45 at eWeb.Core.Find")]
    public void Personal_parts_are_taken_out(string text, string expected) => Assert.Equal(expected, LogRedactor.Redact(text, @"C:\Users\ann", "ann", "ANN-PC"));

    [Fact]
    public async Task A_report_has_names_of_settings_but_no_values()
    {
        Context.Settings.Set(BrowserSettings.HomePage, "https://private.example/");
        Window.OpenInternal("about");
        var summary = Assert.IsType<AboutViewModel>(Window.ActiveTab.Element).Summarize();
        Assert.Contains("general.homePage", summary);
        Assert.DoesNotContain("private.example", summary);

        Directory.CreateDirectory(Paths.Logs);
        await File.WriteAllTextAsync(Path.Combine(Paths.Logs, "eweb-1.json"), "GET https://private.example/x", TestContext.Current.CancellationToken);
        var path = Path.Combine(Paths.Root, "report.zip");
        await new DiagnosticsService(Paths.Logs).SaveReportAsync(path, summary);
        using var archive = ZipFile.OpenRead(path);
        Assert.Equal(["logs/eweb-1.json", "summary.txt"], archive.Entries.Select(e => e.FullName).Order());
        using var reader = new StreamReader(archive.GetEntry("logs/eweb-1.json")!.Open());
        Assert.Equal("GET https://(removed)", await reader.ReadToEndAsync(TestContext.Current.CancellationToken));
    }
}