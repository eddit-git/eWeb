using eWeb.Core;
using eWeb.Privacy;
using Xunit;

namespace eWeb.Tests;

public sealed class PopupRulesTests
{
    private static readonly Uri Page = new("https://www.films.example/watch");

    [Theory]
    // Nothing was clicked that leads there.
    [InlineData("https://ads.example/land", null, false, PopupVerdict.Block)]
    [InlineData("https://ads.example/land", "https://www.films.example/next", false, PopupVerdict.Block)]
    [InlineData("https://ads.example/land", null, true, PopupVerdict.Block)]
    // The clicked link leads there.
    [InlineData("https://news.example/a", "https://news.example/a#top", false, PopupVerdict.Open)]
    [InlineData("https://news.example/a?from=films", "https://www.news.example/a", false, PopupVerdict.Open)]
    [InlineData("https://www.films.example/next", "https://www.films.example/next", false, PopupVerdict.Open)]
    // The own site may still lead elsewhere, unless it is a sign-in window.
    [InlineData("https://films.example/go", null, false, PopupVerdict.Watch)]
    [InlineData("https://login.films.example/", null, true, PopupVerdict.Open)]
    [InlineData("about:blank", null, true, PopupVerdict.Watch)]
    [InlineData(null, null, false, PopupVerdict.Watch)]
    // Sign-in and payment.
    [InlineData("https://accounts.google.com/o/oauth2", null, true, PopupVerdict.Open)]
    [InlineData("https://www.facebook.com/sharer.php", null, false, PopupVerdict.Open)]
    [InlineData("http://accounts.google.com/", null, false, PopupVerdict.Block)]
    [InlineData("https://notfacebook.com/", null, false, PopupVerdict.Block)]
    [InlineData("https://facebook.com.ads.example/", null, false, PopupVerdict.Block)]
    public void A_click_opens_only_what_it_was_meant_for(string? address, string? link, bool isDialog, PopupVerdict expected) =>
        Assert.Equal(expected, PopupRules.Judge(address is null ? null : new Uri(address), Page, link is null ? null : new Uri(link), isDialog, PublicSuffixes.BuiltIn.GetSite));
}