using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input.TextInput;
using Avalonia.Layout;
using Avalonia.Media;
using AzMud.Core.Model;
using AzMud.Mobile.LevelUp;
using Button = Avalonia.Controls.Button;

namespace AzMud.Mobile.Views;

/// <summary>
/// Level Up: one page to pick an area, see how the run is going, and set how it rests, flees, keeps buffs up and laps,
/// with Start, Pause and Stop along the bottom. The areas are the session's levelling scripts (read from them each time
/// the page opens) and routes made here. Settings are saved with the session as they change.
/// </summary>
internal sealed class LevelUpView : UserControl
{
    private readonly LevelUpEngine _engine;
    private readonly RoomTracker _room;
    /// <summary>The map's way from where the character is to an area's start (null: no map, or no way).</summary>
    private readonly Func<LevelUpArea, LevelUpWalk?> _mapPath;
    private readonly Profile _profile;
    private readonly Action _save;
    private readonly LevelUpSettings _settings;
    private readonly WrapPanel _speeds = new();
    private readonly Avalonia.Threading.DispatcherTimer _apply = new() { Interval = TimeSpan.FromSeconds(1) };
    private List<LevelUpArea> _areas;
    private LevelUpArea? _selected;
    private bool _loading;

    private readonly TextBlock _state = new() { FontSize = 20, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _summary = new() { FontSize = 14, Foreground = AppTheme.Muted, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _stats = new() { FontSize = 14, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _where = new() { FontSize = 14, TextWrapping = TextWrapping.Wrap };
    private readonly Button _setStart;
    /// <summary>Asks before starting away from the area's start room.</summary>
    private readonly StackPanel _confirm = new() { Spacing = 8, IsVisible = false };
    private readonly StackPanel _areaRows = new() { Spacing = 6 };
    private readonly TextBox _search = Field();
    private readonly NumericUpDown _myLevel = Number(0, 200);
    private readonly TextBlock _shown = new() { FontSize = 12, Foreground = AppTheme.Muted };
    private readonly Control _levelRow;
    private readonly StackPanel _areaDetail = new() { Spacing = 10 };
    private readonly Button _start, _pause, _stop, _done;
    private readonly NumericUpDown _restHp, _restMana, _restUntil, _fleeHp, _laps, _lapWait;
    private readonly TextBox _restCommand, _wakeCommand, _fleeCommand, _buffs, _classes, _betweenLaps;
    private readonly DispatcherTimerHolder _clock = new();
    private readonly Button _download;
    private readonly TextBlock _downloadStatus = new() { FontSize = 13, Foreground = AppTheme.Muted, TextWrapping = TextWrapping.Wrap, IsVisible = false };

    /// <param name="save">Settings changed: save the session (a moment later).</param>
    /// <param name="close">Done.</param>
    public LevelUpView(LevelUpEngine engine, RoomTracker room, Func<LevelUpArea, LevelUpWalk?> mapPath, Profile profile, Action save, Action close)
    {
        _engine = engine;
        _room = room;
        _mapPath = mapPath;
        _profile = profile;
        _save = save;
        _apply.Tick += (_, _) => Apply();
        _settings = LevelUpSettings.Load(profile);
        _areas = _settings.Areas(profile);
        _selected = _areas.FirstOrDefault(a => a.Id == _settings.AreaId) ?? _areas.FirstOrDefault();

        _restHp = Number(0, 99);
        _restMana = Number(0, 99);
        _restUntil = Number(10, 100);
        _fleeHp = Number(0, 99);
        _laps = Number(0, 999);
        _lapWait = Number(0, 3600);
        _restCommand = Field();
        _wakeCommand = Field();
        _fleeCommand = Field();
        _buffs = Field(multiline: true);
        _buffs.PlaceholderText = "sanctuary = q sanc\nhaste = q yello";
        _classes = Field(multiline: true);
        _classes.PlaceholderText = "e.g. AutoSanc";
        _betweenLaps = Field();
        _betweenLaps.PlaceholderText = "e.g. recall";

        _download = SmallButton("Update mapped areas", Download);
        _levelRow = Row("For my level (0: every area)", _myLevel);
        _search.PlaceholderText = "Search areas";
        _search.TextChanged += (_, _) => ShowAreas();
        _myLevel.Value = _settings.MyLevel;
        _myLevel.ValueChanged += (_, _) =>
        {
            _settings.MyLevel = (int)(_myLevel.Value ?? 0);
            Save();
            ShowAreas();
        };

        _start = BigButton("Start", main: true, () =>
        {
            if (_engine.State == LevelUpState.Paused) _engine.Resume();
            else TryStart();
        });
        _setStart = SmallButton("Make this room the start", () =>
        {
            if (_selected is not { } area || _room.Room is not { } here) return;
            area.StartRoom = here;
            _settings.StartRooms[area.Id] = here;
            Save();
            ShowStatus();
        });
        _pause = BigButton("Pause", main: false, () => _engine.Pause());
        _stop = BigButton("Stop", main: false, () => _engine.Stop(_engine.State == LevelUpState.Done ? "" : "stopped by you."));

        var page = new StackPanel { Spacing = 18, Margin = new Thickness(16, 14, 16, 24) };
        page.Children.Add(Card(new StackPanel { Spacing = 4, Children = { _state, _summary, _stats, _where, _setStart, _confirm } }));
        page.Children.Add(Section("AREA",
            _search,
            _levelRow,
            _shown,
            _areaRows,
            _download,
            _downloadStatus,
            _areaDetail));
        foreach (var speed in LevelUpSettings.Speeds)
        {
            var button = Spaced(SmallButton(LevelUpSettings.SpeedText(speed), () => SetSpeed(speed)));
            Avalonia.Automation.AutomationProperties.SetName(button, $"Speed {LevelUpSettings.SpeedText(speed)}");
            _speeds.Children.Add(button);
        }
        ShowSpeed();
        page.Children.Add(Section("SPEED",
            _speeds,
            Note("How soon it takes the next step or fights the next monster. It never walks on before the room has arrived. Too fast for your connection, or for the game's own rounds: go down one.")));
        page.Children.Add(Section("REST",
            Row("Rest when HP is below (%)", _restHp),
            Row("…or mana below (%)", _restMana),
            Row("Get up at (%)", _restUntil),
            Row("Rest with", _restCommand),
            Row("Get up with", _wakeCommand),
            Note("Only out of a fight. 0 turns that one off.")));
        page.Children.Add(Section("SAFETY",
            Row("Flee and stop when HP is below (%)", _fleeHp),
            Row("Flee with", _fleeCommand),
            Note("0: never. Level Up also stops when you are transferred or the connection closes.")));
        page.Children.Add(Section("BUFFS",
            Row("Cast again as soon as one wears off (one per line: spell = command)", _buffs),
            Note("The spell's name as the game reports it (sanctuary, haste…). While resting, they are cast on waking. Changes on this page count right away, also for a run that is going.")));
        page.Children.Add(Section("CLASS FOLDERS",
            Row("Turn on while Level Up runs (one per line)", _classes),
            Note("Each folder goes on when you press Start and off when the run finishes, stops or flees. If a folder already requaffs a spell, leave that spell out of Buffs, or it is done twice.")));
        page.Children.Add(Section("LAPS",
            Row("Times round the route (0: until stopped)", _laps),
            Row("Wait between laps (seconds)", _lapWait),
            Row("Between laps, send", _betweenLaps)));

        var bottom = new Border
        {
            Background = AppTheme.Bar, BorderBrush = AppTheme.Line, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(12, 8),
            Child = new UniformGrid { Columns = 3, Children = { _start, _pause, _stop } },
        };
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        _done = PhoneSettingsEditorView.TextButton("Done", close);
        var bar = PhoneSettingsEditorView.Bar(new Border { Width = 8 }, PhoneSettingsEditorView.Title("Level Up"), _done);
        var scroll = new ScrollViewer { Content = page, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetRow(bar, 0);
        Grid.SetRow(scroll, 1);
        Grid.SetRow(bottom, 2);
        grid.Children.Add(bar);
        grid.Children.Add(scroll);
        grid.Children.Add(bottom);
        Content = new Panel { Background = AppTheme.Background, Children = { grid } };

        foreach (var box in new[] { _restCommand, _wakeCommand, _fleeCommand, _buffs, _classes, _betweenLaps }) box.TextChanged += (_, _) => Changed();
        _classes.LostFocus += (_, _) => _engine.UseClasses(_settings);
        foreach (var number in new[] { _restHp, _restMana, _restUntil, _fleeHp, _laps, _lapWait }) number.ValueChanged += (_, _) => Changed();

        Load();
        ShowAreas();
        ShowStatus();
        // Follows the run while the page is up; the time ticks every second.
        AttachedToVisualTree += (_, _) =>
        {
            _engine.Changed += ShowStatus;
            _room.Changed += ShowStatus;
            _clock.Start(ShowStatus);
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _engine.Changed -= ShowStatus;
            _room.Changed -= ShowStatus;
            _clock.Stop();
            if ((_classes.Text ?? "") != _settings.ClassesText || (_buffs.Text ?? "") != _settings.BuffsText) Changed(); // typed just now
            if (_apply.IsEnabled) Apply();
            _engine.UseClasses(_settings);
        };
    }

    /// <summary>Done is hidden in a floating window (it has its own close button).</summary>
    public void SetDoneVisible(bool visible) => _done.IsVisible = visible;

    private void SetSpeed(double speed)
    {
        _settings.Speed = speed;
        if (_engine.IsActive) _engine.SetSpeed(speed);
        Save();
        ShowSpeed();
    }

    private void ShowSpeed()
    {
        for (var i = 0; i < _speeds.Children.Count; i++)
        {
            if (_speeds.Children[i] is not Button button) continue;
            var on = Math.Abs(LevelUpSettings.Speeds[i] - _settings.Speed) < 0.01;
            button.Background = on ? AppTheme.Accent : AppTheme.Key;
            button.Foreground = on ? AppTheme.OnAccent : AppTheme.Text;
        }
    }

    // ------------------------------------------------------------------ status

    private void ShowStatus()
    {
        // Changed on the bar over the output.
        if (_engine.IsActive && Math.Abs(_engine.Speed - _settings.Speed) > 0.01)
        {
            _settings.Speed = _engine.Speed;
            ShowSpeed();
        }
        _state.Text = _engine.State switch
        {
            LevelUpState.Running => _engine.Fighting ? "Fighting" : "Running",
            LevelUpState.Resting => "Resting",
            LevelUpState.Walking => "Walking to the start",
            LevelUpState.Paused => "Paused",
            LevelUpState.Waiting => "Waiting for the next lap",
            LevelUpState.Done => "Done",
            _ => "Ready",
        };
        _state.Foreground = _engine.State is LevelUpState.Running or LevelUpState.Walking ? AppTheme.AccentText : AppTheme.Text;
        _summary.Text = _engine.State == LevelUpState.Idle
            ? _selected is null ? "No area yet: add a route, or levelling scripts to the session." : $"{_selected.Name}: {_selected.Rooms.Count} rooms. Press Start."
            : _engine.Summary;
        if (_engine.State == LevelUpState.Idle) _stats.Text = "";
        else
        {
            var time = DateTime.UtcNow - _engine.StartedAt;
            var perHour = time.TotalMinutes >= 1 ? $" · {_engine.Experience / time.TotalHours:N0} xp/h" : "";
            _stats.Text = $"Lap {_engine.Lap} · {_engine.Kills} kills · {_engine.Experience:N0} xp{perHour} · {(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}";
        }
        ShowWhere();
        var active = _engine.IsActive;
        _start.Content = _engine.State == LevelUpState.Paused ? "Resume" : "Start";
        _start.IsEnabled = _engine.State == LevelUpState.Paused || !active && _selected is { Rooms.Count: > 0 };
        _pause.IsEnabled = _engine.State is LevelUpState.Running or LevelUpState.Resting or LevelUpState.Walking;
        _stop.IsEnabled = active || _engine.State == LevelUpState.Done;
        _stop.Content = _engine.State == LevelUpState.Done ? "Clear" : "Stop";
    }

    // ------------------------------------------------------------------ where to start

    /// <summary>Where the character is, where the area starts, and whether that is the same room.</summary>
    private void ShowWhere()
    {
        var here = _room.Room;
        var area = _selected;
        var start = StartName(area);
        var lines = new List<string> { here is null ? "Where you are: not seen yet (type look)." : $"You are in: {here}" };
        if (area is not null && !_engine.IsActive)
        {
            if (start is null)
                lines.Add(area.Kind == LevelUpKind.Catalog
                    ? "Start: the area's first room."
                    : "Start: not known yet. Stand where the route begins and start (or set it): Level Up remembers it.");
            else if (here is null) lines.Add($"Starts in: {start}");
            else lines.Add(RoomTracker.Same(here, start) ? $"✓ You are at the start." : $"⚠ This area starts in: {start}");
        }
        _where.Text = string.Join('\n', lines);
        _where.Foreground = start is not null && here is not null && !RoomTracker.Same(here, start) && !_engine.IsActive ? AppTheme.Warning : AppTheme.Text;
        _setStart.IsVisible = area is not null && area.Kind != LevelUpKind.Catalog && here is not null && !_engine.IsActive && !RoomTracker.Same(here, start);
        if (_engine.IsActive) _confirm.IsVisible = false;
    }

    /// <summary>The room an area starts in: the list's own, else what the map makes of the route.</summary>
    private static string? StartName(LevelUpArea? area)
    {
        if (area is null) return null;
        if (area.StartRoom.Length > 0) return area.StartRoom;
        return area.Kind == LevelUpKind.Catalog && Maps.WorldMap.Current is { } world && LevelUpStarts.Find(world, area) is { } room
            ? world.Database.GetRoom(room)?.Name : null;
    }

    /// <summary>Start, if the character is where the area starts (or say where that is, and ask).</summary>
    private void TryStart()
    {
        if (_selected is not { } area) return;
        var here = _room.Room;
        var start = StartName(area);
        var walk = area.Kind == LevelUpKind.Catalog ? _mapPath(area) : null;
        // The map knows better than the name: a town has many a "City street".
        var there = walk is not null ? walk.Steps == 0 || !area.WalkToStart && RoomTracker.Same(here, start) : start is not null && here is not null && RoomTracker.Same(here, start);
        if (there || start is null && area.Kind != LevelUpKind.Catalog && here is not null)
        {
            // At the start (or the first run of an area: this room becomes its start).
            if (start is null)
            {
                area.StartRoom = here!;
                _settings.StartRooms[area.Id] = here!;
                Save();
            }
            Begin(area, null);
            return;
        }
        if (area.Kind == LevelUpKind.Catalog && area.WalkToStart && walk is not null)
        {
            Begin(area, walk);
            return;
        }
        if (start is null && area.Kind == LevelUpKind.Catalog && !area.WalkToStart)
        {
            Begin(area, null);
            return;
        }
        _confirm.Children.Clear();
        _confirm.Children.Add(new TextBlock
        {
            Text = start is null ? $"The map can't tell where {area.Name} starts, so it can't walk you there. Go to its first room yourself, then start."
                : here is null
                ? "Level Up hasn't seen which room you are in. Type look first, or start anyway."
                : $"You are in {here}, but {area.Name} starts in {start}.",
            FontSize = 14, Foreground = AppTheme.Warning, TextWrapping = TextWrapping.Wrap,
        });
        var buttons = new WrapPanel();
        if (walk is not null)
            buttons.Children.Add(Spaced(SmallButton($"Walk there with the map{(walk.Steps is { } steps ? $" ({steps} steps)" : "")}, then start", () => Begin(area, walk))));
        else if (area.Kind == LevelUpKind.Catalog && area.StartPath.Length > 0)
            buttons.Children.Add(Spaced(SmallButton("Walk the area list's own path, then start", () => Begin(area, OwnPath(area)))));
        buttons.Children.Add(Spaced(SmallButton("Start anyway", () => Begin(area, null))));
        buttons.Children.Add(Spaced(SmallButton("Cancel", () => _confirm.IsVisible = false)));
        _confirm.Children.Add(buttons);
        _confirm.IsVisible = true;
    }

    /// <summary>The area list's path to the start, where the map has none: it only works from where the list's makers set out.</summary>
    private LevelUpWalk OwnPath(LevelUpArea area)
    {
        var commands = SplitCommands(area.StartPath);
        return new LevelUpWalk
        {
            Steps = commands.Count, To = StartName(area) ?? "", Rooms = commands.Count(c => LevelUpStarts.Way(c) is not null),
            Go = () => _engine.Send(commands), Halt = () => _engine.Send(["~"]),
        };
    }

    private void Begin(LevelUpArea area, LevelUpWalk? walk)
    {
        _confirm.IsVisible = false;
        _engine.Start(area, _settings, walk);
    }

    private static List<string> SplitCommands(string text) =>
        text.Replace("\r", "").Split('\n', ';').Select(c => c.Trim()).Where(c => c.Length > 0).ToList();

    private static Button Spaced(Button button)
    {
        button.Margin = new Thickness(0, 0, 8, 8);
        return button;
    }

    // ------------------------------------------------------------------ areas

    /// <summary>The areas the search and the level let through (the chosen one always shows).</summary>
    private IEnumerable<LevelUpArea> Filtered()
    {
        var text = _search.Text?.Trim() ?? "";
        var level = (int)(_myLevel.Value ?? 0);
        return _areas.Where(a => ReferenceEquals(a, _selected)
            || (text.Length == 0 || a.Name.Contains(text, StringComparison.OrdinalIgnoreCase))
            && (level <= 0 || a.LevelMax <= 0 || level >= a.LevelMin && level <= a.LevelMax));
    }

    private void ShowAreas()
    {
        // Picking an area: the search, the level and the list. An area chosen: just its card (Change goes back to the list).
        var picking = _picking || _selected is null;
        foreach (var control in new Control[] { _search, _levelRow, _shown, _areaRows, _download, _downloadStatus })
            control.IsVisible = picking && (control != _downloadStatus || _downloadStatus.Text is { Length: > 0 });
        _areaDetail.IsVisible = !picking;
        _areaRows.Children.Clear();
        _areaDetail.Children.Clear();
        if (!picking)
        {
            ShowAreaCard(_selected!);
            return;
        }
        var shown = Filtered().ToList();
        _shown.Text = _areas.Count == 0
            ? "No areas yet: tap Update mapped areas."
            : shown.Count == _areas.Count ? $"{_areas.Count} areas" : $"{shown.Count} of {_areas.Count} areas";
        foreach (var area in shown)
        {
            var target = area;
            var chosen = ReferenceEquals(area, _selected);
            var levels = Chip(area.Levels.Length > 0 ? area.Levels : "?");
            DockPanel.SetDock(levels, Avalonia.Controls.Dock.Right);
            var row = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                MinHeight = 50, Padding = new Thickness(14, 6), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1),
                BorderBrush = chosen ? AppTheme.Accent : AppTheme.Line, Background = chosen ? AppTheme.KeyMain : Brushes.Transparent,
                Content = new DockPanel
                {
                    Children =
                    {
                        levels,
                        new StackPanel
                        {
                            VerticalAlignment = VerticalAlignment.Center,
                            Children =
                            {
                                new TextBlock { Text = area.Name, FontSize = 16, FontWeight = chosen ? FontWeight.SemiBold : FontWeight.Normal, TextTrimming = TextTrimming.CharacterEllipsis },
                                new TextBlock { Text = $"{area.Rooms.Count} steps · {area.Targets.Count} monsters", FontSize = 12, Foreground = AppTheme.Muted },
                            },
                        },
                    },
                },
            };
            row.Click += (_, _) =>
            {
                _selected = target;
                _settings.AreaId = target.Id;
                _picking = false;
                _monstersOpen = false;
                Save();
                ShowAreas();
                ShowStatus();
            };
            _areaRows.Children.Add(row);
        }
    }

    private bool _picking;
    private bool _monstersOpen;

    /// <summary>The chosen area: what it is, its two options, and its monsters (folded until opened).</summary>
    private void ShowAreaCard(LevelUpArea area)
    {
        // ---- what it is
        var change = PhoneSettingsEditorView.TextButton("Change", () =>
        {
            _picking = true;
            ShowAreas();
        });
        DockPanel.SetDock(change, Avalonia.Controls.Dock.Right);
        var facts = new List<string>();
        if (area.Levels.Length > 0) facts.Add($"Levels {area.Levels}");
        facts.Add($"{area.Rooms.Count} steps");
        var head = new DockPanel
        {
            Children =
            {
                change,
                new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock { Text = area.Name, FontSize = 19, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap },
                        new TextBlock { Text = string.Join(" · ", facts), FontSize = 13, Foreground = AppTheme.Muted },
                    },
                },
            },
        };
        var card = new StackPanel { Spacing = 12 };
        card.Children.Add(head);
        if (StartName(area) is { } starts)
            card.Children.Add(new TextBlock { Text = $"📍 Starts in {starts}", FontSize = 14, TextWrapping = TextWrapping.Wrap });
        card.Children.Add(Divider());

        // ---- its options
        if (area.Kind == LevelUpKind.Catalog)
        {
            Button? walk = null;
            walk = PhoneSettingsEditorView.Switch(area.WalkToStart, () =>
            {
                area.WalkToStart = !area.WalkToStart;
                PhoneSettingsEditorView.SetSwitch(walk!, area.WalkToStart);
                Remember(area);
            });
            card.Children.Add(Option("Walk to the start first", "With the map. The run begins once you are there.", walk));
        }
        var attack = Field();
        attack.Text = area.Attack;
        attack.PlaceholderText = "kill {target}";
        attack.TextChanged += (_, _) => { area.Attack = attack.Text is { Length: > 0 } a ? a : "kill {target}"; Remember(area); };
        card.Children.Add(new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new TextBlock { Text = "Attack with", FontSize = 15 },
                attack,
                new TextBlock { Text = "{target} becomes the monster's name, e.g. @scriptact {target}", FontSize = 12, Foreground = AppTheme.Muted, TextWrapping = TextWrapping.Wrap },
            },
        });

        // ---- its monsters
        if (area.Targets.Count > 0)
        {
            card.Children.Add(Divider());
            var on = area.Targets.Count(t => !area.TargetsOff.Contains(t.Look));
            var count = new TextBlock { Text = $"{on} of {area.Targets.Count}  {(_monstersOpen ? "▴" : "▾")}", FontSize = 14, Foreground = AppTheme.Muted, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(count, Avalonia.Controls.Dock.Right);
            var fold = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0, 6), MinHeight = 40,
                Content = new DockPanel { Children = { count, new TextBlock { Text = "Monsters to fight", FontSize = 15, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center } } },
            };
            fold.Click += (_, _) =>
            {
                _monstersOpen = !_monstersOpen;
                ShowAreas();
            };
            card.Children.Add(fold);
            if (_monstersOpen)
            {
                card.Children.Add(new WrapPanel
                {
                    Children =
                    {
                        Spaced(SmallButton("All", () => { area.TargetsOff.Clear(); Remember(area); ShowAreas(); })),
                        Spaced(SmallButton("None", () => { foreach (var t in area.Targets) area.TargetsOff.Add(t.Look); Remember(area); ShowAreas(); })),
                    },
                });
                foreach (var target in area.Targets.OrderBy(t => t.Level).ThenBy(t => t.Engage, StringComparer.OrdinalIgnoreCase))
                    card.Children.Add(MonsterRow(area, target, count));
            }
        }
        _areaDetail.Children.Add(Card(card));
    }

    /// <summary>A monster: its name, how it shows in the room, its level, and a switch to fight it or not.</summary>
    private Control MonsterRow(LevelUpArea area, LevelUpTarget target, TextBlock count)
    {
        Button? toggle = null;
        toggle = PhoneSettingsEditorView.Switch(!area.TargetsOff.Contains(target.Look), () =>
        {
            if (!area.TargetsOff.Remove(target.Look)) area.TargetsOff.Add(target.Look);
            PhoneSettingsEditorView.SetSwitch(toggle!, !area.TargetsOff.Contains(target.Look));
            Remember(area);
            var on = area.Targets.Count(t => !area.TargetsOff.Contains(t.Look));
            count.Text = $"{on} of {area.Targets.Count}  ▴";
        });
        var level = Chip($"Lv {target.Level}");
        level.Margin = new Thickness(8, 0, 4, 0);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), MinHeight = 48 };
        var text = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = target.Engage, FontSize = 15, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = target.Look, FontSize = 12, Foreground = AppTheme.Muted, TextTrimming = TextTrimming.CharacterEllipsis },
            },
        };
        Grid.SetColumn(level, 1);
        Grid.SetColumn(toggle, 2);
        row.Children.Add(text);
        row.Children.Add(level);
        row.Children.Add(toggle);
        return row;
    }

    /// <summary>A setting with a switch: its name, a line under it, and the switch on the right.</summary>
    private static Control Option(string title, string detail, Control control)
    {
        DockPanel.SetDock(control, Avalonia.Controls.Dock.Right);
        return new DockPanel
        {
            MinHeight = 48,
            Children =
            {
                control,
                new StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new TextBlock { Text = title, FontSize = 15 },
                        new TextBlock { Text = detail, FontSize = 12, Foreground = AppTheme.Muted, TextWrapping = TextWrapping.Wrap },
                    },
                },
            },
        };
    }

    private static Border Chip(string text) => new()
    {
        Child = new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeight.SemiBold },
        Padding = new Thickness(8, 3), CornerRadius = new CornerRadius(10), Background = AppTheme.Key,
        BorderBrush = AppTheme.Border, BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center,
    };

    private static Control Divider() => new Border { Height = 1, Background = AppTheme.Line };

    private void Remember(LevelUpArea area)
    {
        _settings.Remember(area);
        Save();
    }

    /// <summary>Downloads Shattered Archive's areas (and keeps them on the device).</summary>
    private async void Download()
    {
        _download.IsEnabled = false;
        _downloadStatus.IsVisible = true;
        try
        {
            var count = await LevelUpCatalog.DownloadAsync(new Progress<string>(text => _downloadStatus.Text = text));
            _downloadStatus.Text = $"{count} mapped areas.";
            var chosen = _selected?.Id;
            _areas = _settings.Areas(_profile);
            _selected = _areas.FirstOrDefault(a => a.Id == chosen) ?? _areas.FirstOrDefault();
            ShowAreas();
            ShowStatus();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            _downloadStatus.Text = "The mapped areas could not be updated: " + ex.Message;
        }
        finally
        {
            _download.IsEnabled = true;
        }
    }

    private void NewRoute()
    {
        var area = new LevelUpArea { Id = "route:" + Guid.NewGuid().ToString("N"), Kind = LevelUpKind.Route, Name = "New route" };
        _settings.Routes.Add(area);
        _areas.Add(area);
        _selected = area;
        _settings.AreaId = area.Id;
        Save();
        ShowAreas();
        ShowStatus();
    }

    // ------------------------------------------------------------------ settings

    private void Load()
    {
        _loading = true;
        _restHp.Value = _settings.RestBelowHp;
        _restMana.Value = _settings.RestBelowMana;
        _restUntil.Value = _settings.RestUntil;
        _restCommand.Text = _settings.RestCommand;
        _wakeCommand.Text = _settings.WakeCommand;
        _fleeHp.Value = _settings.FleeBelowHp;
        _fleeCommand.Text = _settings.FleeCommand;
        _buffs.Text = _settings.BuffsText;
        _classes.Text = _settings.ClassesText;
        _laps.Value = _settings.Laps;
        _lapWait.Value = _settings.LapWait;
        _betweenLaps.Text = _settings.BetweenLaps;
        _loading = false;
    }

    private void Changed()
    {
        if (_loading) return;
        _settings.RestBelowHp = (int)(_restHp.Value ?? 0);
        _settings.RestBelowMana = (int)(_restMana.Value ?? 0);
        _settings.RestUntil = (int)(_restUntil.Value ?? 95);
        _settings.RestCommand = _restCommand.Text?.Trim() is { Length: > 0 } rest ? rest : "sleep";
        _settings.WakeCommand = _wakeCommand.Text?.Trim() is { Length: > 0 } wake ? wake : "wake";
        _settings.FleeBelowHp = (int)(_fleeHp.Value ?? 0);
        _settings.FleeCommand = _fleeCommand.Text?.Trim() is { Length: > 0 } flee ? flee : "flee";
        _settings.BuffsText = _buffs.Text ?? "";
        _settings.ClassesText = _classes.Text ?? "";
        _settings.Laps = (int)(_laps.Value ?? 1);
        _settings.LapWait = (int)(_lapWait.Value ?? 0);
        _settings.BetweenLaps = _betweenLaps.Text ?? "";
        Save();
    }

    private void Save()
    {
        _settings.Save(_profile);
        _save();
        // A run that is going uses it too, once the typing pauses (not half a command).
        _apply.Stop();
        if (_engine.IsActive) _apply.Start();
    }

    private void Apply()
    {
        _apply.Stop();
        _engine.Use(_settings, _areas.FirstOrDefault(a => a.Id == _engine.Area?.Id));
        // A folder's name is used once it is all there: when the box is left, or the page is put away.
        if (_classes.IsFocused && IsEffectivelyVisible) _apply.Start();
        else _engine.UseClasses(_settings);
    }

    // ------------------------------------------------------------------ building blocks

    private static Control Card(Control content) => new Border
    {
        Child = content, Padding = new Thickness(14, 12), CornerRadius = new CornerRadius(14),
        Background = AppTheme.Panel, BorderBrush = AppTheme.Line, BorderThickness = new Thickness(1),
    };

    private static Control Section(string caption, params Control[] children)
    {
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(PhoneSettingsEditorView.Caption(caption));
        foreach (var child in children) panel.Children.Add(child);
        return panel;
    }

    private static TextBlock Note(string text) => new() { Text = text, FontSize = 13, Foreground = AppTheme.Muted, TextWrapping = TextWrapping.Wrap };

    private static Control Row(string label, Control editor)
    {
        var text = new TextBlock { Text = label, FontSize = 15, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0), TextWrapping = TextWrapping.Wrap };
        if (editor is TextBox) return new StackPanel { Spacing = 6, Children = { text, editor } };
        var row = new DockPanel { MinHeight = 44 };
        DockPanel.SetDock(editor, Avalonia.Controls.Dock.Right);
        row.Children.Add(editor);
        row.Children.Add(text);
        return row;
    }

    private static NumericUpDown Number(int min, int max) => new()
    {
        Minimum = min, Maximum = max, Increment = 1, FormatString = "0", Width = 130, MinHeight = 44,
        VerticalAlignment = VerticalAlignment.Center, ParsingNumberStyle = System.Globalization.NumberStyles.Integer,
    };

    private static TextBox Field(bool multiline = false)
    {
        var box = new TextBox
        {
            MinHeight = multiline ? 90 : 44, CornerRadius = new CornerRadius(10), Background = AppTheme.InputBackground, BorderBrush = AppTheme.Border,
            VerticalContentAlignment = multiline ? VerticalAlignment.Top : VerticalAlignment.Center, FontSize = 15,
            AcceptsReturn = multiline, TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
        };
        TextInputOptions.SetAutoCapitalization(box, false);
        TextInputOptions.SetShowSuggestions(box, false);
        return box;
    }

    private static Button SmallButton(string text, Action act)
    {
        var button = PhoneSettingsEditorView.TextButton(text, act);
        button.HorizontalAlignment = HorizontalAlignment.Left;
        return button;
    }

    private static Button BigButton(string text, bool main, Action act)
    {
        var button = new Button
        {
            Content = text, Height = 48, Margin = new Thickness(4, 0), CornerRadius = new CornerRadius(12), FontSize = 16,
            FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = main ? AppTheme.Accent : AppTheme.Key, Foreground = main ? AppTheme.OnAccent : AppTheme.Text,
            BorderBrush = AppTheme.Border, BorderThickness = new Thickness(main ? 0 : 1),
        };
        button.Click += (_, _) => act();
        return button;
    }

    /// <summary>A one-second timer that runs only while the page is shown.</summary>
    private sealed class DispatcherTimerHolder
    {
        private Avalonia.Threading.DispatcherTimer? _timer;

        public void Start(Action tick)
        {
            Stop();
            _timer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += (_, _) => tick();
            _timer.Start();
        }

        public void Stop()
        {
            _timer?.Stop();
            _timer = null;
        }
    }
}
