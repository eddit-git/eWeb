using System.Windows.Input;
using eWeb.Core;
using eWeb.UI.Controls;
using eWeb.UI.Pages;
using eWeb.UI.Shell;
using Xunit;

namespace eWeb.Tests;

public sealed class InputTests : ShellTest
{
    private KeyMap Keys => Context.Keys;
    private static Shortcut Of(string text) => Shortcut.Parse(text);

    [Fact]
    public void Commands_have_their_default_keys()
    {
        foreach (var command in BrowserCommands.All) Assert.Equal(command.Shortcuts, Keys.Get(command.Id));
        Assert.Equal("tab.new", Keys.Find(Of("Ctrl+T"))!.Id);
        Assert.All(BrowserCommands.All.SelectMany(c => c.Shortcuts), s => Assert.Null(KeyMap.GetProblem(s)));
    }

    [Fact]
    public void A_combination_moves_from_one_command_to_another()
    {
        Keys.Add("app.history", Of("Ctrl+T"));
        Assert.Equal("app.history", Keys.Find(Of("Ctrl+T"))!.Id);
        Assert.Equal(["Ctrl+H", "Ctrl+T"], Keys.Get("app.history").Select(s => s.ToString()));
        Assert.Empty(Keys.Get("tab.new"));
        Assert.Equal("", Keys.GetText("tab.new"));

        // The same after a restart.
        var copy = new KeyMap(Context.Settings);
        Assert.Equal("app.history", copy.Find(Of("Ctrl+T"))!.Id);
        Assert.Empty(copy.Get("tab.new"));

        Keys.Reset("tab.new");
        Assert.Equal("tab.new", Keys.Find(Of("Ctrl+T"))!.Id);
        Assert.Equal(["Ctrl+H"], Keys.Get("app.history").Select(s => s.ToString()));
        Assert.False(Context.Settings.IsModified(BrowserSettings.Shortcuts));

        Keys.Remove("tab.new", Of("Ctrl+T"));
        Assert.Null(Keys.Find(Of("Ctrl+T")));
        Keys.ResetAll();
        Assert.NotNull(Keys.Find(Of("Ctrl+T")));
    }

    [Theory]
    [InlineData("A", true)]
    [InlineData("Shift+A", true)]
    [InlineData("Ctrl+C", true)]
    [InlineData("Esc", true)]
    [InlineData("Ctrl+Shift+C", false)]
    [InlineData("Alt+Q", false)]
    [InlineData("F8", false)]
    public void Keys_for_typing_are_refused(string text, bool isRefused) => Assert.Equal(isRefused, KeyMap.GetProblem(Of(text)) is not null);

    [Fact]
    public void Unknown_commands_and_keys_do_no_harm()
    {
        Context.Settings.Set(BrowserSettings.Shortcuts, """{"tab.fly":["Ctrl+Q"],"tab.new":["Ctrl+Wumpus","Ctrl+Q"]}""");
        Assert.Equal("tab.new", Keys.Find(Of("Ctrl+Q"))!.Id);
        Assert.Null(Keys.Find(Of("Ctrl+T")));
        Assert.Throws<ArgumentException>(() => Context.Settings.Set(BrowserSettings.Shortcuts, """{"tab.new":null}"""));
    }

    [Fact]
    public void The_page_records_keys_and_asks_about_conflicts()
    {
        Window.OpenInternal("shortcuts");
        var page = Assert.IsType<ShortcutsViewModel>(Window.ActiveTab.Element);
        page.Query = "new tab";
        var row = page.Rows.Single(r => r.Command.Id == "tab.new");
        page.ListenCommand.Execute(row);
        Assert.True(row.IsListening);
        Keys.Listener!(Of("X"));
        Assert.Contains("Ctrl or Alt", page.Error);
        Assert.Null(Keys.Listener);

        Dialogs.Confirmations.Enqueue(false);
        page.ListenCommand.Execute(row);
        Keys.Listener!(Of("Ctrl+H"));
        Assert.Equal("app.history", Keys.Find(Of("Ctrl+H"))!.Id);
        Dialogs.Confirmations.Enqueue(true);
        page.ListenCommand.Execute(row);
        Keys.Listener!(Of("Ctrl+H"));
        Assert.Equal(["Ctrl+T", "Ctrl+H"], row.Keys.Select(k => k.Text));
        Assert.True(page.HasChanges);

        page.Query = "ctrl+h";
        Assert.Contains(page.Rows, r => r.Command.Id == "tab.new");
        page.RemoveCommand.Execute(row.Keys[1]);
        Assert.Equal(["Ctrl+T"], row.Keys.Select(k => k.Text));
        page.ListenCommand.Execute(row);
        page.Dispose();
        Assert.Null(Keys.Listener);
    }

    [Fact]
    public void Gestures_can_be_given_other_commands()
    {
        var settings = Context.Settings;
        Assert.Equal("page.back", GestureMap.Find(settings, "L")!.Id);
        Assert.Null(GestureMap.Find(settings, "RDLU"));
        Assert.All(GestureMap.Defaults.Values.Where(v => v.Length > 0), id => Assert.True(BrowserCommands.Contains(id)));
        GestureMap.Set(settings, "L", "app.history");
        Assert.Equal("app.history", GestureMap.Find(settings, "L")!.Id);
        GestureMap.Set(settings, "R", "");
        Assert.Null(GestureMap.Find(settings, "R"));
        GestureMap.Set(settings, "L", "page.back");
        GestureMap.Set(settings, "R", "page.forward");
        Assert.False(settings.IsModified(BrowserSettings.Gestures));
    }

    private readonly List<string> _seen = [];

    private GestureReader NewReader()
    {
        var reader = new GestureReader(20) { UsesMovements = true, UsesRocker = true };
        reader.Completed += m => _seen.Add(m);
        reader.Rocked += isBack => _seen.Add(isBack ? "back" : "forward");
        reader.Clicked += () => _seen.Add("click");
        return reader;
    }

    [Fact]
    public void Movements_become_directions()
    {
        var reader = NewReader();
        Assert.True(reader.Press(GestureReader.Button.Right, 100, 100));
        reader.Move(105, 110);
        reader.Move(105, 125);
        reader.Move(108, 150);
        reader.Move(140, 152);
        Assert.True(reader.Release(GestureReader.Button.Right));
        Assert.Equal(["DR"], _seen);

        // A hand that trembles still means a click.
        reader.Press(GestureReader.Button.Right, 100, 100);
        reader.Move(104, 97);
        Assert.True(reader.Release(GestureReader.Button.Right));
        Assert.Equal(["DR", "click"], _seen);

        reader.Press(GestureReader.Button.Right, 100, 100);
        reader.Move(200, 100);
        reader.Cancel();
        Assert.False(reader.Release(GestureReader.Button.Right));
        Assert.Equal(2, _seen.Count);
    }

    [Fact]
    public void Both_buttons_together_go_back_and_forward()
    {
        var reader = NewReader();
        reader.Press(GestureReader.Button.Right, 0, 0);
        Assert.True(reader.Press(GestureReader.Button.Left, 0, 0));
        Assert.True(reader.Release(GestureReader.Button.Left));
        Assert.True(reader.Press(GestureReader.Button.Left, 0, 0));
        Assert.True(reader.Release(GestureReader.Button.Left));
        Assert.True(reader.Release(GestureReader.Button.Right));
        Assert.Equal(["back", "back"], _seen);

        Assert.False(reader.Press(GestureReader.Button.Left, 0, 0));
        Assert.True(reader.Press(GestureReader.Button.Right, 0, 0));
        Assert.True(reader.Release(GestureReader.Button.Right));
        Assert.False(reader.Release(GestureReader.Button.Left));
        Assert.Equal(["back", "back", "forward"], _seen);

        reader.UsesRocker = false;
        Assert.False(reader.Press(GestureReader.Button.Left, 0, 0));
        Assert.False(reader.Release(GestureReader.Button.Left));
    }
}