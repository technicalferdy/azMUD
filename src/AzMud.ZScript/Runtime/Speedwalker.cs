using System.Text;
using AzMud.Core.Model;

namespace AzMud.ZScript.Runtime;

/// <summary>
/// Speedwalking (<c>.3n2e</c>), stored paths (<c>.name</c>, <c>..name</c>), path recording (<c>#MARK</c>,
/// <c>#PATH</c>, <c>#BACKUP</c>) and slow walking (<c>#SLOW</c>, <c>#OK</c>, <c>#STEP</c>, <c>#PAUSE</c>, <c>#STOP</c>).
/// </summary>
internal sealed class Speedwalker
{
    private readonly ZScriptEngine _engine;
    private readonly List<string> _slowQueue = new();

    public Speedwalker(ZScriptEngine engine) => _engine = engine;

    /// <summary>The path being recorded since #MARK, as commands (null when not recording).</summary>
    public List<string>? Recording { get; private set; }

    /// <summary>The step sent by the slow walk and not yet confirmed with #OK.</summary>
    public string? PendingStep { get; private set; }

    public bool SlowWalking => _slowQueue.Count > 0 || PendingStep is not null || WaitingForPrompt;

    public bool Paused { get; private set; }

    public bool Confirmed { get; private set; } = true;

    public string? NextStep => _slowQueue.Count > 0 ? _slowQueue[0] : null;

    public PathSetting? FindPath(string name) =>
        _engine.Profile.All<PathSetting>().FirstOrDefault(p => p.IsEffectivelyEnabled && string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Resolves a stored path name to its speedwalk string, or returns the text itself.</summary>
    public string Resolve(string pathOrName)
    {
        var p = FindPath(pathOrName.Trim());
        if (p is null) return pathOrName;
        var s = p.Speedwalk.Trim();
        return s.Length > 0 && s[0] == _engine.Profile.Syntax.SpeedwalkChar ? s[1..] : s;
    }

    /// <summary>Runs a speedwalk statement.</summary>
    public void Run(string path, bool reverse, ExecutionFrame f)
    {
        foreach (var cmd in Steps(path, reverse)) _engine.SendCommand(cmd, f);
    }

    /// <summary>
    /// <c>#RUN path</c>: sends the speedwalk with the MUD's run command (<see cref="RunCommand"/>), else a line per step
    /// as a speedwalk does.
    /// </summary>
    public void RunWithCommand(string path, ExecutionFrame f) => RunWithCommand(Steps(path, reverse: false), f);

    /// <summary><c>#RUN room</c>: sends a map path's steps with the run command, else a line per step.</summary>
    public void RunWithCommand(IEnumerable<string> steps, ExecutionFrame f)
    {
        var list = steps.ToList();
        if (RunCommand is not null) SendRuns(list, f);
        else foreach (var cmd in list) _engine.SendCommand(cmd, f);
    }

    /// <summary>Profile option of azMUD's speedwalk run command (Aardwolf's <c>run</c>).</summary>
    public const string RunCommandOption = "pref.SpeedwalkRun";

    /// <summary>
    /// The MUD's own speedwalk command (<c>run</c>: <c>run 2n3s6e</c>), azMUD's, used by <c>#RUN</c>: its directions go as
    /// one command instead of a line per step. <c>%1</c> marks where the path goes, else it follows a space. Null: not
    /// set (<c>#RUN</c> then walks as <c>#WALK</c> does). Speedwalks and <c>#WALK</c> never use it.
    /// </summary>
    public string? RunCommand => _engine.Profile.Options.GetValueOrDefault(RunCommandOption)?.Trim() is { Length: > 0 } v ? v : null;

    /// <summary>
    /// Sends the steps with the run command: two or more directions in a row go as one run (<c>run 2n3s</c>), anything
    /// else (a door, a single step) as itself. The mapper and #MARK still get every step.
    /// </summary>
    private void SendRuns(List<string> steps, ExecutionFrame f)
    {
        var run = RunCommand!;
        var group = new List<string>();
        void Flush()
        {
            if (group.Count == 1) _engine.SendCommand(group[0], f);
            else if (group.Count > 1)
            {
                var path = _engine.Directions.Compress(group);
                _engine.SendRaw(run.Contains("%1", StringComparison.Ordinal) ? run.Replace("%1", path, StringComparison.Ordinal) : run + " " + path, group, f);
            }
            group.Clear();
        }
        foreach (var step in steps)
        {
            if (_engine.Directions.FindByCommand(step) is not null) group.Add(step);
            else
            {
                Flush();
                _engine.SendCommand(step, f);
            }
        }
        Flush();
    }

    /// <summary>
    /// Runs a speedwalk statement with <see cref="ZScriptEngine.SendDelay"/> between the steps (at once without one).
    /// False when the script was aborted (#ABORT ALL) during the walk; the steps left are not sent.
    /// </summary>
    public async ValueTask<bool> RunAsync(string path, bool reverse, ExecutionFrame f)
    {
        var steps = Steps(path, reverse);
        var delay = _engine.SendDelay;
        if (delay <= 0 || steps.Count < 2 || _engine.Host is not { } host)
        {
            foreach (var cmd in steps) _engine.SendCommand(cmd, f);
            return true;
        }
        var token = _engine.AbortToken;
        for (var i = 0; i < steps.Count; i++)
        {
            if (i > 0)
            {
                var tcs = new TaskCompletionSource<bool>();
                using (host.Schedule(TimeSpan.FromMilliseconds(delay), () => tcs.TrySetResult(true)))
                using (token.Register(() => tcs.TrySetResult(false)))
                    if (!await tcs.Task) return false;
            }
            _engine.SendCommand(steps[i], f);
        }
        return true;
    }

    private List<string> Steps(string path, bool reverse)
    {
        var walk = Resolve(path);
        if (reverse) walk = _engine.Directions.Reverse(walk);
        return _engine.Directions.ExpandPath(walk);
    }

    // ------------------------------------------------------------------ recording

    public void StartRecording() => Recording = new List<string>();

    /// <summary>Ends path recording (the recorded directions are dropped).</summary>
    public void StopRecording() => Recording = null;

    private bool _suppressRecording;

    public void OnCommandSent(string command)
    {
        if (!_suppressRecording && Recording is not null && _engine.Directions.IsMovement(command)) Recording.Add(command);
    }

    /// <summary>Sends a command without adding it to the recorded path (#BACKUP's move back).</summary>
    public void SendUnrecorded(string command, ExecutionFrame f)
    {
        _suppressRecording = true;
        try
        {
            _engine.SendCommand(command, f);
        }
        finally
        {
            _suppressRecording = false;
        }
    }

    public string RecordedPath => Recording is null ? "" : _engine.Directions.Compress(Recording);

    /// <summary>#BACKUP: drops the last recorded step and returns the command that moves back.</summary>
    public string? Backup()
    {
        if (Recording is not { Count: > 0 }) return null;
        var last = Recording[^1];
        Recording.RemoveAt(Recording.Count - 1);
        var d = _engine.Directions.FindByCommand(last);
        if (d?.Reverse is { } r && _engine.Directions.Get(r) is { Commands.Count: > 0 } rev) return rev.Commands[0];
        return null;
    }

    // ------------------------------------------------------------------ slow walk

    /// <summary>The internal prompt trigger that sends the next slow-walk step when the mapper is used.</summary>
    internal const string PromptTrigger = "__slowwalk";

    /// <summary>True while a confirmed step waits for the MUD prompt before the next step is sent.</summary>
    public bool WaitingForPrompt { get; private set; }

    /// <summary>The walk is driven by the mapper (<c>#WALK</c> in slow mode): the mapper raises onWalkEnd.</summary>
    private bool _mapperWalk;

    public void StartSlow(string path, ExecutionFrame? f) => StartSlow(_engine.Directions.ExpandPath(Resolve(path)), f);

    /// <summary>Starts a slow walk over the given commands (#SLOW, or <c>#WALK</c> in slow walk mode).</summary>
    public void StartSlow(IEnumerable<string> commands, ExecutionFrame? f, bool mapperWalk = false)
    {
        CancelPromptWait();
        _slowQueue.Clear();
        _slowQueue.AddRange(commands);
        _mapperWalk = mapperWalk;
        PendingStep = null;
        Paused = false;
        SendNext(f);
    }

    private void SendNext(ExecutionFrame? f)
    {
        CancelPromptWait();
        if (_slowQueue.Count == 0)
        {
            PendingStep = null;
            Confirmed = true;
            if (_mapperWalk) MapperState.For(_engine).EndWalk(raise: true);
            else _engine.Host?.RaiseEvent("onWalkEnd");
            _mapperWalk = false;
            return;
        }
        PendingStep = _slowQueue[0];
        _slowQueue.RemoveAt(0);
        Confirmed = false;
        _engine.SendCommand(PendingStep, f);
    }

    /// <summary>
    /// #OK: confirms the pending step. Without the mapper the next step is sent at once; with a map loaded it is sent
    /// when the MUD prompt arrives, unless <paramref name="now"/> (<c>#OK 1</c>, which also resumes a paused or stopped
    /// walk).
    /// </summary>
    public void Ok(bool now, ExecutionFrame? f)
    {
        if (PendingStep is null && _slowQueue.Count == 0 && !WaitingForPrompt) return;
        Confirmed = true;
        PendingStep = null;
        if (now) Paused = false;
        if (Paused) return;
        if (now || _engine.Host?.Map is null)
        {
            SendNext(f);
            return;
        }
        WaitForPrompt();
    }

    /// <summary>The mapper saw the room the pending step leads to (a slow <c>#WALK</c>): confirms it like #OK.</summary>
    public void ConfirmFromMapper()
    {
        if (PendingStep is not null) Ok(now: false, null);
    }

    /// <summary>The walk reached its destination on the map: nothing more to send.</summary>
    public void Finish()
    {
        CancelPromptWait();
        _slowQueue.Clear();
        PendingStep = null;
        Confirmed = true;
        _mapperWalk = false;
    }

    private void WaitForPrompt()
    {
        if (WaitingForPrompt) return;
        WaitingForPrompt = true;
        var root = _engine.Profile.Root;
        var trigger = root.Children.OfType<Trigger>().FirstOrDefault(t => t.Name == PromptTrigger) ?? root.Add(new Trigger { Name = PromptTrigger });
        trigger.Transient = true;
        trigger.Pattern = "*";
        trigger.PatternType = TriggerPatternType.ZMud;
        trigger.Script = "#RESUME " + PromptTrigger;
        trigger.Flags = TriggerFlags.OnPrompt;
        trigger.Priority = int.MinValue / 2;
        _engine.Waiters[PromptTrigger] = _ => OnPrompt();
        _engine.OnSettingsChanged(trigger);
    }

    private void CancelPromptWait()
    {
        if (!WaitingForPrompt) return;
        WaitingForPrompt = false;
        _engine.Waiters.Remove(PromptTrigger);
        var root = _engine.Profile.Root;
        foreach (var t in root.Children.OfType<Trigger>().Where(t => t.Name == PromptTrigger).ToList())
        {
            root.Remove(t);
            _engine.OnSettingsChanged(t);
        }
    }

    /// <summary>The MUD prompt arrived after a confirmed step: the next step is sent.</summary>
    private void OnPrompt()
    {
        CancelPromptWait();
        if (!Paused) SendNext(null);
    }

    /// <summary>#PAUSE: confirms the step but stops walking until #STEP.</summary>
    public void Pause()
    {
        CancelPromptWait();
        Confirmed = true;
        PendingStep = null;
        Paused = true;
    }

    /// <summary><c>%walkactive(0)</c> pauses the walk, <c>%walkactive(1)</c> lets it continue.</summary>
    public void SetActive(bool active, ExecutionFrame? f)
    {
        if (!active)
        {
            CancelPromptWait();
            Paused = true;
            return;
        }
        if (!Paused) return;
        Paused = false;
        if (PendingStep is null && _slowQueue.Count > 0 && Confirmed) SendNext(f);
    }

    /// <summary><c>%walkconfirm(value)</c>: sets whether the pending step is confirmed (without sending anything).</summary>
    public void SetConfirmed(bool confirmed) => Confirmed = confirmed;

    /// <summary>#STOP (no thread id): stops without confirming; #STEP repeats the step.</summary>
    public void Stop()
    {
        CancelPromptWait();
        if (PendingStep is not null) _slowQueue.Insert(0, PendingStep);
        PendingStep = null;
        Paused = true;
    }

    /// <summary>#STEP [path]: resumes (or starts) the slow walk with the next step.</summary>
    public void Step(string? path, ExecutionFrame? f)
    {
        CancelPromptWait();
        if (!string.IsNullOrWhiteSpace(path))
        {
            _slowQueue.Clear();
            _slowQueue.AddRange(_engine.Directions.ExpandPath(Resolve(path)));
            PendingStep = null;
            _mapperWalk = false;
        }
        Paused = false;
        if (PendingStep is not null)
        {
            _slowQueue.Insert(0, PendingStep);
            PendingStep = null;
        }
        SendNext(f);
    }

    public string Describe()
    {
        var sb = new StringBuilder();
        if (PendingStep is not null) sb.Append('[').Append(PendingStep).Append("] ");
        sb.Append(_engine.Directions.Compress(_slowQueue));
        return sb.ToString();
    }
}
