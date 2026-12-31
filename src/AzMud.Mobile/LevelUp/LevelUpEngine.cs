using System.Text.RegularExpressions;
using Avalonia.Threading;

namespace AzMud.Mobile.LevelUp;

/// <summary>What the engine needs from the session (the session screen supplies it).</summary>
public interface ILevelUpHost
{
    /// <summary>A command as if typed (aliases and variables expand: "asylumbegin", "@scriptact elf").</summary>
    void Send(string command);

    /// <summary>zScript run quietly (#T+ / #T- of a class).</summary>
    void Run(string zscript);

    /// <summary>A variable's value, read on the script thread and handed back on the UI thread.</summary>
    void Read(string variable, Action<string?> value);

    /// <summary>A line in the output from Level Up itself (not sent to the game).</summary>
    void Note(string text);
}

/// <summary><c>Walking</c>: on the way to the area's start, before the first lap.</summary>
public enum LevelUpState { Idle, Running, Resting, Paused, Waiting, Done, Walking }

/// <summary>
/// Level Up: walks an area's route, fights what is in each room, rests when HP or mana run low, recasts buffs as they
/// drop (GMCP remove_affect), goes round again for as many laps as asked, and stops on a transfer, a flee or a lost
/// connection. For an area from the scripts, the area's own class does the walking and fighting (its triggers move on
/// and attack again) and Level Up turns it on and off around that, reads where it is from its step counter, and rests
/// and recasts in between; for a route made in Level Up, the engine does it all. UI thread.
/// </summary>
public sealed class LevelUpEngine
{
    private static readonly Regex ExperienceLine = new(@"^You (?:receive (\d+) experience points|gain no experience \(noexp is on\))\.",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex NotHere = new(@"^They aren't here\.", RegexOptions.CultureInvariant);
    private static readonly Regex Blocked = new(@"^(Kill stealing is not permitted\.|The shopkeeper wouldn't like that\.|There are too many people in the way for you to engage\.)",
        RegexOptions.CultureInvariant);
    private static readonly Regex Transferred = new(@"\bhas transferred you\.", RegexOptions.CultureInvariant);

    private readonly ILevelUpHost _host;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private LevelUpSettings _settings = new();
    private readonly Queue<string> _targets = new();
    private readonly List<string> _buffsWhileResting = new();
    /// <summary>
    /// How long after casting a buff its "dropped" messages are ignored. DSL sends one for each thing the spell changed
    /// (frenzy: hit roll, damage roll and dexterity), and again when a new one replaces it.
    /// </summary>
    private static readonly TimeSpan BuffSettles = TimeSpan.FromSeconds(15);

    /// <summary>A buff cast in this run: when, whether it is on now, and whether that cast ever took.</summary>
    private sealed class BuffCast
    {
        public DateTime At;
        public bool On, Took;
    }

    private readonly Dictionary<string, BuffCast> _cast = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The class folders this run turned on, to turn off when it ends.</summary>
    private IReadOnlyList<string> _classesOn = [];
    private int _attackNumber = 1;
    /// <summary>A Shattered Archive area: just arrived in a room, reading which of the targets are in it.</summary>
    private bool _looking;
    private DateTime _lookingSince;
    private DateTime? _roomShown;
    /// <summary>This look waits for a room (the step went somewhere), and the game shows its rooms' exits (seen in this run).</summary>
    private bool _awaitRoom, _exitsShown;
    private static readonly Regex ExitsLine = new(@"^\s*\[\s*Exits:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex GoesSomewhere = new(@"^(n|s|e|w|u|d|ne|nw|se|sw|north(east|west)?|south(east|west)?|east|west|up|down|look|l|enter .+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    /// <summary>The walk to the start, until the character is there.</summary>
    private LevelUpWalk? _walk;
    private int _walkRooms;
    private DateTime _walkMoved;
    private DispatcherTimer? _later;
    private DateTime _waitUntil;

    public LevelUpEngine(ILevelUpHost host)
    {
        _host = host;
        _timer.Tick += (_, _) => Tick();
    }

    public LevelUpState State { get; private set; } = LevelUpState.Idle;
    public LevelUpArea? Area { get; private set; }
    /// <summary>The room (1-based) of the route.</summary>
    public int Room { get; private set; }
    public int Lap { get; private set; }
    public int Kills { get; private set; }
    public long Experience { get; private set; }
    public DateTime StartedAt { get; private set; }
    /// <summary>What is being fought, or why it stopped.</summary>
    public string Detail { get; private set; } = "";

    public bool Fighting { get; private set; }
    private int _hp = 100, _mana = 100;

    /// <summary>Raised whenever what is shown should change.</summary>
    public event Action? Changed;

    /// <summary>
    /// Something worth a tap on the wrist (title, text): a run fled, was stopped by the game (a transfer, a lost
    /// connection), or finished. Not when the player stops it.
    /// </summary>
    public event Action<string, string>? Alert;

    public bool IsActive => State is LevelUpState.Running or LevelUpState.Resting or LevelUpState.Paused or LevelUpState.Waiting or LevelUpState.Walking;

    /// <summary>"Asylum · room 4/39 · elf", for the status line and the watch.</summary>
    public string Summary => Area is null || State == LevelUpState.Idle ? "" : State switch
    {
        LevelUpState.Done => $"{Area.Name} · done{(Detail.Length > 0 ? " · " + Detail : "")}",
        LevelUpState.Walking => $"{Area.Name} · walking to the start",
        LevelUpState.Paused when _walk is not null => $"{Area.Name} · paused on the way to the start",
        LevelUpState.Paused => $"{Area.Name} · paused · room {Room}/{Area.Rooms.Count}",
        LevelUpState.Resting => $"{Area.Name} · resting · room {Room}/{Area.Rooms.Count}",
        LevelUpState.Waiting => $"{Area.Name} · lap {Lap} in {Math.Max(0, (int)(_waitUntil - DateTime.UtcNow).TotalSeconds)}s",
        _ => $"{Area.Name} · room {Room}/{Area.Rooms.Count}{(Detail.Length > 0 ? " · " + Detail : "")}",
    };

    // ------------------------------------------------------------------ controls

    /// <param name="walk">The way to the area's start, walked before the first lap (null: start where you are).</param>
    public void Start(LevelUpArea area, LevelUpSettings settings, LevelUpWalk? walk = null)
    {
        if (IsActive) Stop("");
        _walk = walk is { Steps: 0 } ? null : walk;
        _settings = settings.Copy();
        _cast.Clear();
        _exitsShown = false;
        Area = area;
        Lap = 1;
        Kills = 0;
        Experience = 0;
        StartedAt = DateTime.UtcNow;
        Detail = "";
        _buffsWhileResting.Clear();
        _host.Note($"Level Up: {area.Name}, {area.Rooms.Count} rooms{(settings.Laps == 1 ? "" : settings.Laps == 0 ? ", until stopped" : $", {settings.Laps} laps")}.");
        State = LevelUpState.Running;
        _timer.Start();
        _classesOn = settings.Classes;
        foreach (var name in _classesOn) _host.Run($"#T+ {{{name}}}");
        if (_walk is null) BeginLap();
        else SetOff();
    }

    private void SetOff()
    {
        State = LevelUpState.Walking;
        Room = 1;
        _walkRooms = 0;
        _roomShown = null;
        _walkMoved = DateTime.UtcNow;
        _host.Note($"Level Up: walking to the start{(_walk!.To.Length > 0 ? ", " + _walk.To : "")}{(_walk.Steps is { } steps ? $" ({steps} steps)" : "")}.");
        _walk.Go();
        Raise();
    }

    /// <summary>Every second on the way: there, and the last room has been still for a moment; or stuck.</summary>
    private void OnTheWay()
    {
        var walk = _walk!;
        var now = DateTime.UtcNow;
        if (Fighting) _walkMoved = now;
        var still = now - (_roomShown ?? _walkMoved);
        if (_roomShown is not null && !Fighting
            && (walk.Arrived is { } arrived ? arrived() && still.TotalSeconds >= 1 || walk.Alike?.Invoke() == true && still.TotalSeconds >= 6
                : _walkRooms >= walk.Rooms && still.TotalSeconds >= 1))
        {
            _walk = null;
            State = LevelUpState.Running;
            BeginLap();
            return;
        }
        if (now - _walkMoved > TimeSpan.FromSeconds(25))
            Stop($"it couldn't get to the start{(walk.To.Length > 0 ? ", " + walk.To : "")}.");
    }

    /// <summary>
    /// The settings were changed while a run is going (Level Up's page, whether or not it started the run): used from now
    /// on. The class folders are apart (<see cref="UseClasses"/>).
    /// </summary>
    public void Use(LevelUpSettings settings, LevelUpArea? area)
    {
        if (!IsActive || Area is null) return;
        _settings = settings.Copy();
        if (area is null || area.Id != Area.Id || ReferenceEquals(area, Area)) return;
        Area.Attack = area.Attack;
        Area.TargetsOff.Clear();
        Area.TargetsOff.UnionWith(area.TargetsOff);
    }

    public double Speed => _settings.Speed;

    /// <summary>The speed, from the next step on.</summary>
    public void SetSpeed(double speed)
    {
        _settings.Speed = speed;
        Raise();
    }

    /// <summary>Commands as if typed (a walk's).</summary>
    internal void Send(IEnumerable<string> commands)
    {
        foreach (var command in commands) _host.Send(command);
    }

    /// <summary>The class folders were changed while a run is going: the new ones go on, the ones taken out go off.</summary>
    public void UseClasses(LevelUpSettings settings)
    {
        if (!IsActive) return;
        var now = settings.Classes;
        foreach (var name in _classesOn.Except(now, StringComparer.OrdinalIgnoreCase)) _host.Run($"#T- {{{name}}}");
        foreach (var name in now.Except(_classesOn, StringComparer.OrdinalIgnoreCase)) _host.Run($"#T+ {{{name}}}");
        _classesOn = now;
    }

    public void Pause()
    {
        if (State is not (LevelUpState.Running or LevelUpState.Resting or LevelUpState.Walking)) return;
        if (State == LevelUpState.Walking) _walk?.Halt();
        Halt();
        State = LevelUpState.Paused;
        Raise();
    }

    public void Resume()
    {
        if (State != LevelUpState.Paused) return;
        if (_walk is not null)
        {
            SetOff();
            return;
        }
        State = LevelUpState.Running;
        Continue();
        Raise();
    }

    public void Stop(string why)
    {
        if (!IsActive && State != LevelUpState.Done) return;
        if (State == LevelUpState.Walking) _walk?.Halt();
        _walk = null;
        Halt();
        ClassesOff();
        _timer.Stop();
        if (why.Length > 0)
        {
            _host.Note("Level Up stopped: " + why);
            if (Area is { } stopped && !why.StartsWith("stopped by you", StringComparison.Ordinal))
                Alert?.Invoke(why.Contains("fled", StringComparison.Ordinal) ? "Level Up fled" : "Level Up stopped",
                    $"{stopped.Name}: {why} {Lap} lap{(Lap == 1 ? "" : "s")}, {Kills} kills.");
        }
        State = LevelUpState.Idle;
        Area = null;
        Detail = "";
        Raise();
    }

    // ------------------------------------------------------------------ what the game says

    /// <summary>A line from the game.</summary>
    public void OnLine(string text)
    {
        if (!IsActive || Area is null) return;
        text = text.Trim();
        if (ExitsLine.IsMatch(text))
        {
            _exitsShown = true;
            _roomShown = DateTime.UtcNow;
            if (State == LevelUpState.Walking)
            {
                _walkRooms++;
                _walkMoved = DateTime.UtcNow;
            }
        }
        if (_looking && Area.Kind == LevelUpKind.Catalog)
        {
            // Each target seen in the room is fought (twice if there are two).
            foreach (var target in Area.Targets)
                if (!Area.TargetsOff.Contains(target.Look) && text.Contains(target.Look.Trim().TrimEnd('.'), StringComparison.OrdinalIgnoreCase))
                {
                    _targets.Enqueue(target.Engage);
                    break;
                }
            return;
        }
        if (Transferred.IsMatch(text))
        {
            Stop("you were transferred.");
            return;
        }
        if (ExperienceLine.Match(text) is { Success: true } xp)
        {
            Kills++;
            if (xp.Groups[1].Success && long.TryParse(xp.Groups[1].Value, out var points)) Experience += points;
            Raise();
            // A route of our own: the next of the same, after a moment (the scripts' areas do this in their triggers).
            if (State == LevelUpState.Running && Area.Kind != LevelUpKind.Scripts)
            {
                _attackNumber = 1;
                After(Pace(1.5), AttackNext);
            }
            return;
        }
        if (State != LevelUpState.Running || Area.Kind == LevelUpKind.Scripts) return;
        if (NotHere.IsMatch(text))
        {
            if (_targets.Count > 0) _targets.Dequeue();
            _attackNumber = 1;
            AttackNext();
        }
        else if (Blocked.IsMatch(text) && _targets.Count > 0)
        {
            // Someone else's fight: the next one of the same name.
            _attackNumber++;
            if (_attackNumber > 4)
            {
                _targets.Dequeue();
                _attackNumber = 1;
                AttackNext();
            }
            else Attack(_targets.Peek());
        }
    }

    /// <summary>The character's vitals (GMCP char_data), as percentages, and whether it is fighting.</summary>
    public void OnVitals(int hpPercent, int manaPercent, bool fighting)
    {
        _hp = hpPercent;
        _mana = manaPercent;
        var wasFighting = Fighting;
        Fighting = fighting;
        if (!IsActive) return;
        if (fighting && _settings.FleeBelowHp > 0 && hpPercent < _settings.FleeBelowHp && State == LevelUpState.Running)
        {
            _host.Send(_settings.FleeCommand);
            Stop($"HP fell to {hpPercent}%: fled.");
            return;
        }
        if (State == LevelUpState.Resting && fighting)
        {
            // Attacked while resting: fight it out (the game wakes the character).
            State = LevelUpState.Running;
            Continue();
        }
        else if (State == LevelUpState.Running && !fighting && NeedsRest()) Rest();
        else if (State == LevelUpState.Resting && Rested()) Wake();
        if (wasFighting != fighting) Raise();
    }

    /// <summary>A spell wore off (GMCP remove_affect): cast it again if it is one of the buffs.</summary>
    public void OnSpellDropped(string spell)
    {
        if (!IsActive || BuffFor(spell) is not { } buff) return;
        if (_cast.TryGetValue(buff.Spell, out var cast))
        {
            cast.On = false;
            if (DateTime.UtcNow - cast.At < BuffSettles) return; // the same drop again, or the old one replaced: see RecastBuffs
        }
        Cast(buff);
    }

    /// <summary>A spell took hold (GMCP add_affect).</summary>
    public void OnSpellAdded(string spell)
    {
        if (!IsActive || BuffFor(spell) is not { } buff || !_cast.TryGetValue(buff.Spell, out var cast)) return;
        cast.On = cast.Took = true;
    }

    private LevelUpBuff? BuffFor(string spell) =>
        _settings.Buffs.FirstOrDefault(b => spell.Contains(b.Spell, StringComparison.OrdinalIgnoreCase)
                                            || b.Spell.Contains(spell, StringComparison.OrdinalIgnoreCase));

    private void Cast(LevelUpBuff buff)
    {
        _cast[buff.Spell] = new BuffCast { At = DateTime.UtcNow };
        // Asleep, a spell can't be cast: after waking.
        if (State != LevelUpState.Resting) _host.Send(buff.Command);
        else if (!_buffsWhileResting.Contains(buff.Spell, StringComparer.OrdinalIgnoreCase)) _buffsWhileResting.Add(buff.Spell);
    }

    /// <summary>Every second: a buff that took hold and dropped again while its messages were being ignored (dispelled) is cast again.</summary>
    private void RecastBuffs()
    {
        foreach (var buff in _settings.Buffs)
            if (_cast.TryGetValue(buff.Spell, out var cast) && cast is { Took: true, On: false } && DateTime.UtcNow - cast.At >= BuffSettles)
                Cast(buff);
    }

    public void OnDisconnected()
    {
        if (IsActive) Stop("the connection closed.");
    }

    // ------------------------------------------------------------------ the route

    private void BeginLap()
    {
        var area = Area!;
        Room = 1;
        if (area.Kind == LevelUpKind.Scripts)
        {
            _host.Run($"#T+ {{{area.ClassPath}}}");
            _host.Send(area.BeginAlias);
            _host.Send(area.StartAlias);
            Detail = TargetOf(area.Rooms[0]);
        }
        else
        {
            foreach (var command in Commands(area.Setup)) _host.Send(command);
            Arrive();
        }
        Raise();
    }

    /// <summary>A route of our own: walk to the room, then fight what is in it.</summary>
    private void Arrive()
    {
        var area = Area!;
        if (Room > area.Rooms.Count)
        {
            LapDone();
            return;
        }
        var room = area.Rooms[Room - 1];
        foreach (var move in room.Moves) _host.Send(move);
        _targets.Clear();
        _attackNumber = 1;
        if (area.Kind == LevelUpKind.Catalog)
        {
            // Read the room as it comes, then fight what was seen (or walk on).
            Detail = "looking";
            Look(room.Moves.Any(m => GoesSomewhere.IsMatch(m.Trim())));
            Raise();
            return;
        }
        foreach (var target in room.Attacks) _targets.Enqueue(target);
        AttackNext();
    }

    /// <summary>Reads the room for a while, as long as the speed says, but never on before it has arrived (a slow connection).</summary>
    private void Look(bool room)
    {
        _looking = true;
        _lookingSince = DateTime.UtcNow;
        _roomShown = null;
        _awaitRoom = room && _exitsShown;
        After(Pace(1.5), Looked);
    }

    private void Looked()
    {
        var now = DateTime.UtcNow;
        // What is in the room comes right after its exits. No room after four seconds: the way was shut, or it is dark.
        if (_awaitRoom && (_roomShown is { } shown ? now - shown < TimeSpan.FromSeconds(0.3) : now - _lookingSince < TimeSpan.FromSeconds(4)))
        {
            After(TimeSpan.FromSeconds(0.2), Looked);
            return;
        }
        _looking = false;
        AttackNext();
    }

    private TimeSpan Pace(double seconds) => TimeSpan.FromSeconds(seconds / Math.Clamp(_settings.Speed, 0.25, 5));

    private void AttackNext()
    {
        if (State != LevelUpState.Running || Area is null) return;
        if (_targets.Count == 0)
        {
            Room++;
            Raise();
            Arrive();
            return;
        }
        Attack(_targets.Peek());
    }

    private void Attack(string target)
    {
        Detail = target;
        var name = _attackNumber > 1 ? $"{_attackNumber}.{target}" : target;
        _host.Send(Area!.Attack.Replace("{target}", name, StringComparison.OrdinalIgnoreCase));
        Raise();
    }

    private void LapDone()
    {
        var area = Area!;
        if (area.Kind == LevelUpKind.Scripts) _host.Run($"#T- {{{area.ClassPath}}}");
        if (_settings.Laps != 0 && Lap >= _settings.Laps)
        {
            _timer.Stop();
            ClassesOff();
            State = LevelUpState.Done;
            Detail = $"{Kills} kills, {Experience:N0} xp";
            _host.Note($"Level Up: {area.Name} done: {Detail}.");
            Alert?.Invoke("Level Up finished", $"{area.Name}: {Lap} lap{(Lap == 1 ? "" : "s")}, {Detail}.");
            Raise();
            return;
        }
        foreach (var command in Commands(_settings.BetweenLaps)) _host.Send(command);
        Lap++;
        if (_settings.LapWait > 0)
        {
            State = LevelUpState.Waiting;
            _waitUntil = DateTime.UtcNow.AddSeconds(_settings.LapWait);
            Raise();
            return;
        }
        BeginLap();
    }

    /// <summary>Every second: where a scripts' area has got to, and the wait between laps.</summary>
    private void Tick()
    {
        RecastBuffs();
        if (State == LevelUpState.Walking)
        {
            OnTheWay();
            return;
        }
        if (State == LevelUpState.Waiting)
        {
            if (DateTime.UtcNow < _waitUntil)
            {
                Raise();
                return;
            }
            State = LevelUpState.Running;
            BeginLap();
            return;
        }
        if (State != LevelUpState.Running || Area is not { Kind: LevelUpKind.Scripts } area) return;
        _host.Read(area.StepVariable, value =>
        {
            if (State != LevelUpState.Running || !ReferenceEquals(Area, area) || !int.TryParse(value?.Trim(), out var step)) return;
            if (step > area.Rooms.Count)
            {
                LapDone();
                return;
            }
            if (step != Room && step >= 1)
            {
                Room = step;
                Detail = TargetOf(area.Rooms[step - 1]);
                Raise();
            }
        });
    }

    // ------------------------------------------------------------------ resting

    private bool NeedsRest() =>
        _settings.RestBelowHp > 0 && _hp < _settings.RestBelowHp || _settings.RestBelowMana > 0 && _mana < _settings.RestBelowMana;

    private bool Rested() =>
        (_settings.RestBelowHp <= 0 || _hp >= _settings.RestUntil) && (_settings.RestBelowMana <= 0 || _mana >= _settings.RestUntil);

    private void Rest()
    {
        Halt();
        _host.Send(_settings.RestCommand);
        State = LevelUpState.Resting;
        Raise();
    }

    private void Wake()
    {
        _host.Send(_settings.WakeCommand);
        State = LevelUpState.Running;
        foreach (var spell in _buffsWhileResting)
            if (_settings.Buffs.FirstOrDefault(b => string.Equals(b.Spell, spell, StringComparison.OrdinalIgnoreCase)) is { } buff) Cast(buff);
        _buffsWhileResting.Clear();
        Continue();
        Raise();
    }

    /// <summary>Stops the area's own triggers (a scripts' area) and anything waiting to be sent.</summary>
    private void Halt()
    {
        _later?.Stop();
        _later = null;
        _looking = false;
        if (Area is { Kind: LevelUpKind.Scripts } area) _host.Run($"#T- {{{area.ClassPath}}}");
    }

    /// <summary>The run is over (done, stopped or fled): the class folders it turned on go off, once.</summary>
    private void ClassesOff()
    {
        foreach (var name in _classesOn) _host.Run($"#T- {{{name}}}");
        _classesOn = [];
    }

    /// <summary>After a pause or a rest: fight on in the same room (without walking there again).</summary>
    private void Continue()
    {
        if (Area is not { } area) return;
        if (area.Kind == LevelUpKind.Scripts)
        {
            _host.Run($"#T+ {{{area.ClassPath}}}");
            if (Room >= 1 && Room <= area.Rooms.Count)
                foreach (var attack in area.Rooms[Room - 1].Attacks) _host.Send(attack);
        }
        else if (area.Kind == LevelUpKind.Catalog)
        {
            // Look again: what is in the room may have changed.
            _targets.Clear();
            _attackNumber = 1;
            _host.Send("look");
            Look(true);
        }
        else
        {
            _attackNumber = 1;
            AttackNext();
        }
    }

    // ------------------------------------------------------------------ helpers

    private void After(TimeSpan delay, Action act)
    {
        _later?.Stop();
        var timer = _later = new DispatcherTimer { Interval = delay };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (ReferenceEquals(_later, timer)) _later = null;
            act();
        };
        timer.Start();
    }

    private static IEnumerable<string> Commands(string text) =>
        text.Replace("\r", "").Split('\n', ';').Select(c => c.Trim()).Where(c => c.Length > 0);

    /// <summary>What a room's attack is aimed at, for showing: "@scriptact elf" → "elf", "k y" → "y".</summary>
    private static string TargetOf(LevelUpRoom room)
    {
        var attack = room.Attacks.LastOrDefault() ?? "";
        var parts = attack.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 2 ? parts[1] : attack;
    }

    private void Raise() => Changed?.Invoke();
}

/// <summary>An <see cref="ILevelUpHost"/> from the session screen's own ways of sending, running and reading.</summary>
public sealed class LevelUpHost(Action<string> send, Action<string> run, Action<string, Action<string?>> read, Action<string> note) : ILevelUpHost
{
    public void Send(string command) => send(command);
    public void Run(string zscript) => run(zscript);
    public void Read(string variable, Action<string?> value) => read(variable, value);
    public void Note(string text) => note(text);
}
