using System.Text.Json;
using eWeb.Core;
using eWeb.Network;
using eWeb.UI.Pages;
using Xunit;

namespace eWeb.Tests;

public sealed class DashboardTests : ShellTest
{
    private NewTabViewModel Page => Assert.IsType<NewTabViewModel>(Window.ActiveTab.Element);

    private static void AssertTidy(IReadOnlyList<Widget> widgets)
    {
        Assert.All(widgets, w => Assert.True(w.X >= 0 && w.Y >= 0 && w.X + w.Width <= Dashboard.Columns && w.Width >= w.Info.MinWidth && w.Height >= w.Info.MinHeight, w.ToString()));
        for (var i = 0; i < widgets.Count; i++) for (var j = i + 1; j < widgets.Count; j++) Assert.False(widgets[i].Overlaps(widgets[j]), $"{widgets[i].Kind} and {widgets[j].Kind}");
    }

    [Fact]
    public void Widgets_never_overlap()
    {
        AssertTidy(Dashboard.Default);
        AssertTidy(Dashboard.Minimal);
        var widgets = Dashboard.Default;
        foreach (var info in Dashboard.Kinds) AssertTidy(widgets = Dashboard.Add(widgets, info.Kind));
        var random = new Random(7);
        for (var i = 0; i < 300; i++)
        {
            var widget = widgets[random.Next(widgets.Count)];
            AssertTidy(widgets = Dashboard.Place(widgets, widget with { X = random.Next(-3, 15), Y = random.Next(-3, 20), Width = random.Next(0, 16), Height = random.Next(0, 9) }));
        }
        Assert.Equal(Dashboard.Default.Count + Dashboard.Kinds.Count, widgets.Count);
        Assert.Equal(widgets.Select(w => (w.Id, w.X, w.Y)), Dashboard.Read(Dashboard.Write(widgets))!.Select(w => (w.Id, w.X, w.Y)));
    }

    [Theory]
    [InlineData("oops")]
    [InlineData("[null]")]
    [InlineData("""[{"Id":"a","Kind":"Bitcoin","X":0,"Y":0,"Width":1,"Height":1}]""")]
    [InlineData("""[{"Id":"a","Kind":"Clock","X":0,"Y":0,"Width":1,"Height":1},{"Id":"a","Kind":"Clock","X":0,"Y":0,"Width":1,"Height":1}]""")]
    public void Broken_arrangements_are_refused(string text) => Assert.Null(Dashboard.Read(text));

    [Fact]
    public void The_page_can_be_arranged()
    {
        var page = Page;
        page.EditCommand.Execute(null);
        page.AddCommand.Execute(Dashboard.Kinds.First(k => k.Kind == WidgetKind.Clock));
        var clock = page.Widgets.Single(w => w.Widget.Kind == WidgetKind.Clock);
        Assert.Contains(':', clock.Title);
        page.Change(clock.Widget with { X = 8, Y = 0 });
        Assert.Equal((8, 0), (clock.Widget.X, clock.Widget.Y));
        page.Selected = clock;
        clock.Options.First(o => o.Title.StartsWith("Time zone", StringComparison.Ordinal)).Value = "Asia/Tokyo";
        Assert.EndsWith("Tokyo", clock.Text);
        clock.Options.First(o => o.Title.StartsWith("Time zone", StringComparison.Ordinal)).Value = "Mars/Base";
        Assert.Contains("not known", clock.Text);
        page.Remove(clock);
        Assert.Null(page.Selected);
        Assert.DoesNotContain(page.Widgets, w => w.Widget.Kind == WidgetKind.Clock);

        Context.Settings.Set(BrowserSettings.MinimalNewTab, true);
        Assert.Equal([WidgetKind.Clock, WidgetKind.Search], page.Widgets.Select(w => w.Widget.Kind));
        Context.Settings.Set(BrowserSettings.MinimalNewTab, false);
        Assert.Equal(Dashboard.Default.Count, page.Widgets.Count);
    }

    [Fact]
    public async Task The_weather_asks_before_anything_leaves_the_pc()
    {
        var weather = Dashboard.Kinds.First(k => k.Kind == WidgetKind.Weather);
        Dialogs.Confirmations.Enqueue(false);
        Page.AddCommand.Execute(weather);
        Assert.DoesNotContain(Page.Widgets, w => w.Widget.Kind == WidgetKind.Weather);
        Assert.Empty(Weather.Asked);

        Dialogs.Confirmations.Enqueue(true);
        Dialogs.Texts.Enqueue("Testtown");
        Page.AddCommand.Execute(weather);
        var widget = Page.Widgets.Single(w => w.Widget.Kind == WidgetKind.Weather);
        await widget.Loaded;
        Assert.Equal("7°", widget.Title);
        Assert.Equal("Rain in Testtown", widget.Text);
        Assert.Equal(["Testtown"], Weather.Asked);
        widget.Options[0].Value = "Nowhere";
        await widget.Loaded;
        Assert.Contains("No place", widget.Text);
    }

    [Fact]
    public void Private_pages_show_only_the_search_and_the_time()
    {
        var window = new UI.Shell.BrowserWindowViewModel(Context, Shell, isPrivate: true);
        window.NewTab();
        var page = Assert.IsType<NewTabViewModel>(window.ActiveTab.Element);
        Assert.Equal([WidgetKind.Clock, WidgetKind.Search], page.Widgets.Select(w => w.Widget.Kind));
        Assert.False(page.CanEdit);
    }

    [Fact]
    public void Tiles_can_be_sorted_into_folders()
    {
        IReadOnlyList<DialTile> tiles = [new("a", "A", "https://a.example/"), new("b", "B", "https://b.example/"), new("f", "F")];
        tiles = SpeedDial.Place(tiles, tiles[1], "a", null);
        Assert.Equal(["b", "a", "f"], tiles.Select(t => t.Id));
        tiles = SpeedDial.Place(tiles, tiles[0], null, "f");
        Assert.Equal(["a", "f"], tiles.Select(t => t.Id));
        Assert.Equal("b", Assert.Single(tiles[1].Children).Id);
        Assert.Same(tiles, SpeedDial.Place(tiles, tiles[1], null, "f"));
        tiles = SpeedDial.Replace(tiles, SpeedDial.Find(tiles, "b")! with { Title = "New" });
        var copy = SpeedDial.Read(SpeedDial.Write(tiles))!;
        Assert.Equal("New", copy[1].Children[0].Title);
        Assert.Empty(SpeedDial.Remove(tiles, "b")[1].Children);
        Assert.Null(SpeedDial.Read("""[{"Id":"a","Title":"A","Address":"javascript:alert(1)"}]"""));
        Assert.Null(SpeedDial.Read("""[{"Id":"f","Title":"F","Address":"","Children":[{"Id":"g","Title":"G","Address":""}]}]"""));
    }

    [Fact]
    public void Answers_of_the_weather_service_are_understood()
    {
        using var place = JsonDocument.Parse("""{"results":[{"name":"Warsaw","latitude":52.2298,"longitude":21.0118,"country":"Poland"}]}""");
        Assert.Equal(new WeatherPlace("Warsaw, Poland", 52.2298, 21.0118), WeatherClient.ParsePlace(place.RootElement));
        using var none = JsonDocument.Parse("{}");
        Assert.Null(WeatherClient.ParsePlace(none.RootElement));
        using var weather = JsonDocument.Parse("""{"current":{"temperature_2m":1.2,"apparent_temperature":-2,"relative_humidity_2m":90,"wind_speed_10m":10.5,"weather_code":71,"is_day":0},"daily":{"time":["2026-12-12"],"weather_code":[71],"temperature_2m_max":[2],"temperature_2m_min":[-4.5]}}""");
        var read = WeatherClient.ParseWeather(weather.RootElement);
        Assert.Equal((1.2, 71, false), (read.Temperature, read.Code, read.IsDay));
        Assert.Equal(new WeatherDay(new(2026, 12, 12), 71, 2, -4.5), Assert.Single(read.Days));
    }
}