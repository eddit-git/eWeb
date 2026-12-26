using eWeb.Core;
using eWeb.Privacy;
using Xunit;

namespace eWeb.Tests;

public class NetworkFilterTests
{
    private static FilterEngine Engine(params string[] rules) =>
        new([new("Test list", BlockCategory.Advertising, string.Join('\n', rules))], PublicSuffixes.BuiltIn);

    private static bool Blocks(string rule, string address, ResourceKind kind = ResourceKind.Script, string page = "news.example") =>
        Engine(rule).Check(new Uri(address), kind, page) is not null;

    [Theory]
    // Host anchors match whole labels of the host name only.
    [InlineData("||ads.example^", "https://ads.example/x.js", true)]
    [InlineData("||ads.example^", "https://cdn.ads.example/x.js", true)]
    [InlineData("||ads.example^", "https://ads.example:8443/x.js", true)]
    [InlineData("||ads.example^", "https://ads.example", true)]
    [InlineData("||ads.example^", "https://badads.example/x.js", false)]
    [InlineData("||ads.example^", "https://ads.example.org/x.js", false)]
    [InlineData("||ads.example^", "https://site.example/?u=ads.example/", false)]
    [InlineData("||ads.example/banner*.js", "https://ads.example/banner-300x250.js?v=2", true)]
    [InlineData("||ads.example/banner*.js", "https://ads.example/other.js", false)]
    [InlineData("||ads.", "https://static.ads.example/x.js", true)]
    // Anchors at the start and end.
    [InlineData("|https://ads.", "https://ads.example/", true)]
    [InlineData("|https://ads.", "https://x.example/?u=https://ads.example", false)]
    [InlineData("/pixel.gif|", "https://x.example/pixel.gif", true)]
    [InlineData("/pixel.gif|", "https://x.example/pixel.gif?a=1", false)]
    [InlineData("|https://x.example/a.js|", "https://x.example/a.js", true)]
    [InlineData("|https://x.example/a.js|", "https://x.example/a.jsx", false)]
    [InlineData("/track^|", "https://x.example/track", true)]
    // Plain text, wildcards and separators.
    [InlineData("/adserver/*", "https://x.example/adserver/1.js", true)]
    [InlineData("/adserver/*", "https://x.example/myadserver/1.js", false)]
    [InlineData("-ad-300.", "https://x.example/top-ad-300.png", true)]
    [InlineData("banner", "https://x.example/mybanners/1.png", true)]
    [InlineData("&ad_id=", "https://x.example/?a=1&AD_ID=2", true)]
    [InlineData("^utm_source^", "https://x.example/?utm_source=a", true)]
    [InlineData("^utm_source^", "https://x.example/?my_utm_source=a", false)]
    [InlineData("a*b*c.js", "https://x.example/a/b/c.js", true)]
    [InlineData("a*c*b.js", "https://x.example/a1/b2/c3/d.js", false)]
    // Regular expressions.
    [InlineData(@"/^https?:\/\/[a-z]{5}\.example\/[0-9]+\.js$/", "https://abcde.example/123.js", true)]
    [InlineData(@"/^https?:\/\/[a-z]{5}\.example\/[0-9]+\.js$/", "https://abcde.example/x.js", false)]
    [InlineData(@"/ad[0-9]+\.js$/$script", "https://x.example/ad12.js", true)]
    // By convention, slashes on both sides always mean an expression.
    [InlineData("/adserver/", "https://x.example/myadserver/1.js", true)]
    [InlineData("/ad(/", "https://x.example/ad(.js", false)]
    // Case.
    [InlineData("/BannerAd.", "https://x.example/bannerad.js", true)]
    [InlineData("/BannerAd.$match-case", "https://x.example/bannerad.js", false)]
    [InlineData("/BannerAd.$match-case", "https://x.example/BannerAd.js", true)]
    [InlineData("ads.example", "https://sub.ads.example/x", true)]
    [InlineData("ads.example", "https://x.example/?u=ads.example/", false)]
    [InlineData("1.2.3.4", "http://1.2.3.4/x", true)]
    [InlineData("1.2.3.4", "http://11.2.3.45/x", false)]
    [InlineData("popunder.js", "https://x.example/popunder.js", true)]
    // Files in hosts format.
    [InlineData("0.0.0.0 ads.example", "https://ads.example/x", true)]
    [InlineData("127.0.0.1 ads.example # comment", "https://sub.ads.example/x", true)]
    [InlineData("127.0.0.1 localhost", "http://localhost/x", false)]
    // The fragment is never sent, so it never matches.
    [InlineData("/secret", "https://x.example/#/secret", false)]
    public void Patterns(string rule, string address, bool expected) => Assert.Equal(expected, Blocks(rule, address));

    [Theory]
    [InlineData("||x.example^$script", ResourceKind.Script, true)]
    [InlineData("||x.example^$script", ResourceKind.Image, false)]
    [InlineData("||x.example^$~script", ResourceKind.Script, false)]
    [InlineData("||x.example^$~script", ResourceKind.Image, true)]
    [InlineData("||x.example^$image,xhr", ResourceKind.Fetch, true)]
    [InlineData("||x.example^$subdocument", ResourceKind.Frame, true)]
    [InlineData("||x.example^$websocket", ResourceKind.WebSocket, true)]
    // Opening a page or a popup is only affected by rules that say so.
    [InlineData("||x.example^", ResourceKind.Document, false)]
    [InlineData("||x.example^", ResourceKind.Popup, false)]
    [InlineData("||x.example^$document", ResourceKind.Document, true)]
    [InlineData("||x.example^$popup", ResourceKind.Popup, true)]
    [InlineData("||x.example^$popup", ResourceKind.Script, false)]
    [InlineData("||x.example^$all", ResourceKind.Document, true)]
    public void Resource_kinds(string rule, ResourceKind kind, bool expected) => Assert.Equal(expected, Blocks(rule, "https://x.example/a", kind));

    [Theory]
    [InlineData("/ad.js$third-party", "https://cdn.example/ad.js", "news.example", true)]
    [InlineData("/ad.js$third-party", "https://static.news.example/ad.js", "www.news.example", false)]
    [InlineData("/ad.js$~third-party", "https://static.news.example/ad.js", "www.news.example", true)]
    [InlineData("/ad.js$1p", "https://cdn.example/ad.js", "news.example", false)]
    // Two sites below a public suffix are strangers to each other.
    [InlineData("/ad.js$3p", "https://b.co.uk/ad.js", "a.co.uk", true)]
    [InlineData("/ad.js$domain=news.example", "https://cdn.example/ad.js", "www.news.example", true)]
    [InlineData("/ad.js$domain=news.example", "https://cdn.example/ad.js", "othernews.example", false)]
    [InlineData("/ad.js$domain=news.example|~shop.news.example", "https://cdn.example/ad.js", "shop.news.example", false)]
    [InlineData("/ad.js$domain=~news.example", "https://cdn.example/ad.js", "news.example", false)]
    [InlineData("/ad.js$domain=~news.example", "https://cdn.example/ad.js", "other.example", true)]
    [InlineData("/ad.js$domain=news.*", "https://cdn.example/ad.js", "www.news.co.uk", true)]
    [InlineData("*$script,third-party,domain=news.example,denyallow=cdn.example", "https://cdn.example/x.js", "news.example", false)]
    [InlineData("*$script,third-party,domain=news.example,denyallow=cdn.example", "https://evil.example/x.js", "news.example", true)]
    public void Page_conditions(string rule, string address, string page, bool expected) => Assert.Equal(expected, Blocks(rule, address, page: page));

    [Fact]
    public void Exceptions_win_over_blocks_but_not_over_important_rules()
    {
        Uri address = new("https://ads.example/needed/x.js");
        Assert.Null(Engine("||ads.example^", "@@||ads.example/needed/$script").Check(address, ResourceKind.Script, "a.example"));
        Assert.NotNull(Engine("||ads.example^", "@@||ads.example/needed/$script").Check(address, ResourceKind.Image, "a.example"));
        Assert.NotNull(Engine("||ads.example^$important", "@@||ads.example/needed/").Check(address, ResourceKind.Script, "a.example"));
        Assert.Null(Engine("||ads.example^$script", "||ads.example^$script,badfilter").Check(address, ResourceKind.Script, "a.example"));
    }

    [Fact]
    public void Page_exemptions_are_kept_apart_from_request_exceptions()
    {
        var engine = Engine("||ads.example^", "@@||quiet.example^$document", "@@||plain.example^$generichide", "@@||odd.example^$elemhide,script");
        Assert.Equal(PageExemption.Requests | PageExemption.Hiding, engine.GetExemptions(new("https://www.quiet.example/a")));
        Assert.Equal(PageExemption.GenericHiding, engine.GetExemptions(new("https://plain.example/")));
        Assert.Equal(PageExemption.Hiding, engine.GetExemptions(new("https://odd.example/")));
        Assert.Equal(PageExemption.None, engine.GetExemptions(new("https://other.example/")));
        Assert.NotNull(engine.Check(new("https://ads.example/plain.example/x.js"), ResourceKind.Script, "other.example"));
    }

    [Fact]
    public void Lists_of_malicious_sites_also_stop_the_site_itself()
    {
        var engine = new FilterEngine([new("M", BlockCategory.Malware, "||evil.example^\n0.0.0.0 bad.example\n||some.example^$script")], PublicSuffixes.BuiltIn);
        Assert.NotNull(engine.Check(new("https://evil.example/"), ResourceKind.Document, "evil.example"));
        Assert.NotNull(engine.Check(new("https://bad.example/"), ResourceKind.Document, "bad.example"));
        Assert.Null(engine.Check(new("https://some.example/"), ResourceKind.Document, "some.example"));
    }

    [Fact]
    public void A_match_names_the_rule_and_its_list()
    {
        var engine = new FilterEngine([new("A", BlockCategory.Advertising, "||ads.example^"), new("B", BlockCategory.Tracking, "||spy.example^$image")], PublicSuffixes.BuiltIn);
        var match = engine.Check(new("https://spy.example/p.gif"), ResourceKind.Image, "news.example");
        Assert.NotNull(match);
        Assert.Equal(("||spy.example^$image", "B", BlockCategory.Tracking), (match.Rule, match.ListName, match.Category));
    }

    [Theory]
    // Anything not understood is skipped rather than half applied.
    [InlineData("||x.example^$csp=script-src 'none'")]
    [InlineData("||x.example^$removeparam=utm_source")]
    [InlineData("||x.example^$replace=/a/b/")]
    [InlineData("||x.example^$script,unknown-option")]
    [InlineData("x.example##+js(abort-on-property-read, ads)")]
    [InlineData("x.example##^script")]
    [InlineData("x.example#$#body { color: red }")]
    [InlineData("x.example#%#alert(1)")]
    [InlineData("x.example##:xpath(//div)")]
    [InlineData("##div:has-text(Ad)")]
    [InlineData("***")]
    [InlineData("||*^")]
    public void Unsupported_rules_are_counted_and_have_no_effect(string rule)
    {
        var engine = Engine(rule);
        Assert.Equal(new ListSummary(0, 1), engine.Summaries[0]);
        Assert.Null(engine.Check(new("https://x.example/a"), ResourceKind.Script, "x.example"));
        Assert.Equal(HidingRules.Empty, engine.GetHidingRules("x.example", [], true, PageExemption.None));
    }

    [Fact]
    public void Comments_and_headers_are_not_rules() =>
        Assert.Equal(new ListSummary(1, 0), Engine("[Adblock Plus 2.0]", "! Title: x", "", "# hosts comment", "##########", "||ads.example^").Summaries[0]);

    [Fact]
    public void A_slow_expression_cannot_hold_up_pages()
    {
        var engine = Engine(@"/(a+)+$/");
        Uri address = new("https://x.example/" + new string('a', 60) + "!");
        var started = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 100; i++) engine.Check(address, ResourceKind.Script, "x.example");
        Assert.True(started.ElapsedMilliseconds < 1000, $"{started.ElapsedMilliseconds} ms");
    }
}

public class HidingFilterTests
{
    private static HidingRules Get(string host, string[] names, bool isFirst, params string[] rules) =>
        new FilterEngine([new("Test", BlockCategory.Advertising, string.Join('\n', rules))], PublicSuffixes.BuiltIn).GetHidingRules(host, names, isFirst, PageExemption.None);

    [Fact]
    public void Rules_for_a_name_wait_until_the_page_uses_it()
    {
        string[] rules = ["##.ad-box", "##a[href^=\"https://ads.\"]"];
        Assert.Equal("a[href^=\"https://ads.\"]{display:none!important}\n", Get("x.example", [], true, rules).Css);
        Assert.Equal(".ad-box{display:none!important}\n", Get("x.example", [".ad-box"], false, rules).Css);
        Assert.Equal(HidingRules.Empty, Get("x.example", [".advice"], false, rules));
    }

    [Fact]
    public void Rules_with_sites_apply_only_there()
    {
        string[] rules = ["news.example,~shop.news.example##.promo", "~quiet.example##.box", "google.*##.sponsored"];
        Assert.Contains(".promo", Get("www.news.example", [], true, rules).Css);
        Assert.DoesNotContain(".promo", Get("shop.news.example", [], true, rules).Css);
        Assert.DoesNotContain(".promo", Get("other.example", [], true, rules).Css);
        Assert.Contains(".box", Get("other.example", [".box"], false, rules).Css);
        Assert.Equal("", Get("quiet.example", [".box"], false, rules).Css);
        Assert.Contains(".sponsored", Get("www.google.co.uk", [], true, rules).Css);
    }

    [Fact]
    public void Exceptions_remove_a_rule_on_one_site_or_everywhere()
    {
        string[] rules = ["##.ad", "##iframe[src*=\"ad\"]", "a.example#@#.ad", "a.example#@#iframe[src*=\"ad\"]", "##.gone", "#@#.gone"];
        Assert.Equal("", Get("www.a.example", [".ad", ".gone"], true, rules).Css);
        Assert.Contains(".ad{", Get("b.example", [".ad", ".gone"], true, rules).Css);
        Assert.DoesNotContain(".gone", Get("b.example", [".ad", ".gone"], true, rules).Css);
    }

    [Fact]
    public void Page_exemptions_switch_off_generic_or_specific_rules()
    {
        var engine = new FilterEngine([new("T", BlockCategory.Advertising, "##.a\nx.example##.b")], PublicSuffixes.BuiltIn);
        Assert.DoesNotContain(".a", engine.GetHidingRules("x.example", [".a"], true, PageExemption.GenericHiding).Css);
        Assert.Contains(".b", engine.GetHidingRules("x.example", [".a"], true, PageExemption.GenericHiding).Css);
        Assert.Equal(HidingRules.Empty, engine.GetHidingRules("x.example", [".a"], true, PageExemption.Hiding));
    }

    [Fact]
    public void Operators_become_steps()
    {
        var rules = Get("x.example", [], true, "x.example##div.post:has-text(Sponsored):upward(2)", "x.example#?#li > a:-abp-contains(Ad) + span", "x.example##p:has(> .ad)");
        Assert.Equal("p:has(> .ad){display:none!important}\n", rules.Css);
        Assert.Equal([new("css", "div.post"), new("has-text", "Sponsored"), new("upward", "2")], rules.Procedures[0]);
        Assert.Equal([new("css", "li > a"), new("has-text", "Ad"), new("css", " + span")], rules.Procedures[1]);
    }

    [Theory]
    [InlineData("##.x{} body{background:red")]
    [InlineData("##.x /* */")]
    [InlineData("##.x\\")]
    public void A_rule_cannot_smuggle_other_styles(string rule) => Assert.Equal("", Get("x.example", [".x"], true, rule).Css);
}

public class TrackingParameterTests
{
    [Theory]
    [InlineData("https://a.example/?utm_source=x&id=5&fbclid=abc#part", "https://a.example/?id=5#part")]
    [InlineData("https://a.example/p?UTM_Campaign=x", "https://a.example/p")]
    [InlineData("https://a.example/?q=a%20b+c&gclid=1&x=%C4%85&x=2", "https://a.example/?q=a%20b+c&x=%C4%85&x=2")]
    [InlineData("https://a.example/?mine_1=x&b=2", "https://a.example/?b=2")]
    [InlineData("https://a.example/?exact=x&exactly=2", "https://a.example/?exactly=2")]
    public void Removes_only_what_identifies_the_visitor(string address, string expected) =>
        Assert.Equal(expected, new TrackingParameters("mine_* exact").Remove(new Uri(address)).AbsoluteUri);

    [Theory]
    [InlineData("https://a.example/?id=5")]
    [InlineData("https://a.example/#utm_source=x")]
    // Sign-in, payment and signed addresses.
    [InlineData("https://id.example/authorize?client_id=1&redirect_uri=x&utm_source=y")]
    [InlineData("https://pay.example/return?payment_intent=1&gclid=2")]
    [InlineData("https://cdn.example/f?X-Amz-Signature=1&utm_source=2")]
    public void Leaves_other_addresses_alone(string address)
    {
        Uri uri = new(address);
        Assert.Same(uri, new TrackingParameters("").Remove(uri));
    }
}

public class PublicSuffixTests
{
    private const string List = """
        // comment
        com
        co.uk
        uk
        *.ck
        !www.ck
        pl
        com.pl
        """;

    [Theory]
    [InlineData("www.shop.example.com", "example.com")]
    [InlineData("a.b.co.uk", "b.co.uk")]
    [InlineData("x.y.z.ck", "y.z.ck")]
    [InlineData("a.www.ck", "www.ck")]
    [InlineData("www.allegro.com.pl", "allegro.com.pl")]
    [InlineData("co.uk", "co.uk")]
    [InlineData("localhost", "localhost")]
    [InlineData("192.168.1.10", "192.168.1.10")]
    public void Finds_the_registered_domain(string host, string expected) => Assert.Equal(expected, PublicSuffixes.Parse(List).GetSite(host));

    [Fact]
    public void Refuses_anything_else() => Assert.Throws<FormatException>(() => PublicSuffixes.Parse("<html>captive portal</html>"));
}
