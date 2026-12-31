using AzMud.App.Controls;
using AzMud.App.Services;
using AzMud.App.Tests.Support;
using AzMud.App.ViewModels;
using AzMud.App.Views;
using AzMud.Core.Model;
using AzMud.Core.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;

namespace AzMud.App.Tests;

/// <summary>Command-line keys (Enter, Up/Down history, Escape), the dark default theme and preference migration.</summary>
public class CommandLineBehaviourTests
{
    private static (Window Window, CommandTextBox Box, CommandInputViewModel Input, List<string> Sent) CommandLine()
    {
        var sent = new List<string>();
        var input = new CommandInputViewModel(sent.Add);
        var box = new CommandTextBox { Controller = input };
        var window = new Window { Content = box, Width = 600, Height = 200 };
        window.Show();
        box.Focus();
        Ui.Drain();
        return (window, box, input, sent);
    }

    private static void Type(Window window, CommandTextBox box, string text)
    {
        box.Focus();
        window.KeyTextInput(text);
        Ui.Drain();
    }

    private static void Press(Window window, Key key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, PhysicalKey.None, null);
        Ui.Drain();
    }

    [AvaloniaFact]
    public void Enter_SendsAndClearsTheCommandLine()
    {
        var (window, box, _, sent) = CommandLine();
        Type(window, box, "look");
        Press(window, Key.Enter);
        Assert.Equal(["look"], sent);
        Assert.Equal("", box.Text);
        window.Close();
    }

    [AvaloniaFact]
    public void Enter_KeepsTheCommandSelected_WhenTheZmudOptionIsOn()
    {
        var (window, box, input, sent) = CommandLine();
        input.KeepSelected = true;
        Type(window, box, "look");
        Press(window, Key.Enter);
        Assert.Equal("look", box.Text);
        Assert.Equal("look", box.SelectedText);
        window.Close();
    }

    [AvaloniaFact]
    public void UpDown_WalkTheHistory_AndRestoreTheDraft()
    {
        var (window, box, input, _) = CommandLine();
        input.PrefixRecall = false; // walk the whole history even with text typed (see CommandLineParityTests for cMUD's prefix recall)
        foreach (var command in new[] { "north", "east", "look" })
        {
            Type(window, box, command);
            Press(window, Key.Enter);
        }
        Type(window, box, "sa");
        Press(window, Key.Up);
        Assert.Equal("look", box.Text);
        Press(window, Key.Up);
        Assert.Equal("east", box.Text);
        Press(window, Key.Up);
        Assert.Equal("north", box.Text);
        Press(window, Key.Up); // oldest: stays put
        Assert.Equal("north", box.Text);
        Press(window, Key.Down);
        Press(window, Key.Down);
        Assert.Equal("look", box.Text);
        Press(window, Key.Down); // past the newest: the unsent draft comes back
        Assert.Equal("sa", box.Text);
        Assert.Equal(2, box.CaretIndex);
        window.Close();
    }

    [AvaloniaFact]
    public void UpDown_MoveWithinMultiLineInput_BeforeTouchingHistory()
    {
        var (window, box, _, _) = CommandLine();
        Type(window, box, "older");
        Press(window, Key.Enter);

        box.Text = "first line\nsecond line";
        box.CaretIndex = box.Text.Length; // on the second line
        Ui.Drain();
        Press(window, Key.Up);
        Assert.Equal("first line\nsecond line", box.Text); // the caret moved up a line; history untouched

        box.CaretIndex = 3; // on the first line
        Press(window, Key.Down);
        Assert.Equal("first line\nsecond line", box.Text); // the caret moved down a line

        box.CaretIndex = 3;
        Press(window, Key.Up); // from the first line: history
        Assert.Equal("older", box.Text);
        Press(window, Key.Down); // and back to the multi-line draft
        Assert.Equal("first line\nsecond line", box.Text);
        window.Close();
    }

    [AvaloniaFact]
    public void ShiftEnter_AddsALine_WithoutSending()
    {
        var (window, box, _, sent) = CommandLine();
        Type(window, box, "one");
        Press(window, Key.Enter, RawInputModifiers.Shift);
        Type(window, box, "two");
        Assert.Empty(sent);
        Assert.Contains('\n', box.Text ?? "");
        window.Close();
    }

    [AvaloniaFact]
    public void Escape_WhileScrolledBack_ReturnsToTheLatestOutput_AndKeepsTheCommand()
    {
        var vm = Ui.CreateMainViewModel(new FakeSessionFactory(p => new FakeMudSession(p)));
        var s = vm.Active;
        for (var i = 0; i < 400; i++) s.Output.Append(new StyledLine($"line {i}"));
        var window = new MainWindow { DataContext = vm, Width = 900, Height = 600 };
        window.Show();
        Ui.Drain();
        var view = window.ActiveView!;
        view.Output.Main.ScrollRows(50);
        Ui.Drain();
        Assert.True(view.Output.Main.IsScrolledBack);
        view.CommandInput.Text = "half typed";
        view.CommandInput.Focus();
        Ui.Drain();

        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Ui.Drain();
        Assert.False(view.Output.Main.IsScrolledBack);
        Assert.Equal("half typed", view.CommandInput.Text); // the first Escape only resets the scrollback

        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Ui.Drain();
        Assert.Equal("", view.CommandInput.Text); // at the bottom, Escape clears the command line
        window.Close();
    }

    [AvaloniaFact]
    public void Ctrl_Up_and_Down_scroll_the_output_one_line_while_nothing_is_typed()
    {
        var vm = Ui.CreateMainViewModel(new FakeSessionFactory(p => new FakeMudSession(p)));
        for (var i = 0; i < 400; i++) vm.Active.Output.Append(new StyledLine($"line {i}"));
        var window = new MainWindow { DataContext = vm, Width = 900, Height = 600 };
        window.Show();
        Ui.Drain();
        var view = window.ActiveView!;
        view.CommandInput.Focus();
        Ui.Drain();

        window.KeyPress(Key.Up, RawInputModifiers.Control, PhysicalKey.ArrowUp, null);
        Ui.Drain();
        Assert.True(view.Output.Main.IsScrolledBack); // cMUD's Ctrl-Up: one line back
        window.KeyPress(Key.Down, RawInputModifiers.Control, PhysicalKey.ArrowDown, null);
        Ui.Drain();
        Assert.False(view.Output.Main.IsScrolledBack);

        // With text typed the keys search the history by it, and the output stays.
        view.CommandInput.Text = "lo";
        Ui.Drain();
        window.KeyPress(Key.Up, RawInputModifiers.Control, PhysicalKey.ArrowUp, null);
        Ui.Drain();
        Assert.False(view.Output.Main.IsScrolledBack);
        window.Close();
    }

    [Fact]
    public void Preferences_DefaultToDarkAndKeepingTheCommandSelected()
    {
        // cMUD's default (AutoClear off): the command stays, selected, so Enter repeats it and typing replaces it.
        var prefs = new AppPreferences();
        Assert.Equal("Dark", prefs.Theme);
        Assert.True(prefs.KeepInputSelected);
    }

    [Fact]
    public void Preferences_FromBeforeVersion5_NoLongerEndTheSplitOnACommand()
    {
        Assert.False(new AppPreferences().ScrollToEndOnInput); // cMUD: Ctrl+Z ends the split, a command does not
        using var dir = new TempDir();
        var path = dir.File("preferences.json");
        File.WriteAllText(path, """{ "Version": 4, "KeepInputSelected": false, "ScrollToEndOnInput": true }""");
        var loaded = new JsonPreferencesStore(path).Load();
        Assert.False(loaded.ScrollToEndOnInput);
        Assert.False(loaded.KeepInputSelected); // chosen in version 4: kept

        // Turned back on, it stays on.
        loaded.ScrollToEndOnInput = true;
        new JsonPreferencesStore(path).Save(loaded);
        Assert.True(new JsonPreferencesStore(path).Load().ScrollToEndOnInput);
    }

    [Fact]
    public void Preferences_FromBeforeVersion4_KeepTheCommandSelected()
    {
        using var dir = new TempDir();
        var path = dir.File("preferences.json");
        // Older files wrote every value, the old default (cleared) included.
        File.WriteAllText(path, """{ "Version": 3, "KeepInputSelected": false, "HistorySize": 99 }""");
        var loaded = new JsonPreferencesStore(path).Load();
        Assert.True(loaded.KeepInputSelected);
        Assert.Equal(99, loaded.HistorySize);
        Assert.Equal(AppPreferences.CurrentVersion, loaded.Version);

        // A current file keeps the user's explicit choice.
        loaded.KeepInputSelected = false;
        new JsonPreferencesStore(path).Save(loaded);
        Assert.False(new JsonPreferencesStore(path).Load().KeepInputSelected);
    }

    [AvaloniaFact]
    public void Theme_Preference_SetsTheApplicationThemeVariant()
    {
        var prefs = new MemoryPreferencesStore();
        prefs.Current.Theme = "Light";
        var vm = Ui.CreateMainViewModel(new FakeSessionFactory(p => new FakeMudSession(p)), preferences: prefs);
        Assert.Equal(Avalonia.Styling.ThemeVariant.Light, Avalonia.Application.Current!.RequestedThemeVariant);
        vm.Dispose();

        prefs.Current.Theme = "Dark";
        vm = Ui.CreateMainViewModel(new FakeSessionFactory(p => new FakeMudSession(p)), preferences: prefs);
        Assert.Equal(Avalonia.Styling.ThemeVariant.Dark, Avalonia.Application.Current!.RequestedThemeVariant);
        vm.Dispose();
    }
}
