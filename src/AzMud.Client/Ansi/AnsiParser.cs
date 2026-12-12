using System.Text;
using AzMud.Client.Mxp;
using AzMud.Core.Text;

namespace AzMud.Client.Ansi;

/// <summary>How a carriage return that is not part of a CR LF / LF CR pair is treated.</summary>
public enum CarriageReturnMode
{
    /// <summary>Ignore CR entirely; only LF ends a line (most robust for MUDs).</summary>
    Ignore,
    /// <summary>A lone CR also ends a line.</summary>
    NewLine,
}

public sealed class AnsiParserOptions
{
    public AnsiPalette Palette { get; set; } = AnsiPalette.ZMud;

    /// <summary>Bold (SGR 1) turns the basic colours 30–37 into their bright variants, as zMUD does.</summary>
    public bool BoldAsBright { get; set; } = true;

    /// <summary>
    /// The 8 background colours (SGR 40–47; cMUD's <c>BackCol0</c>…<c>BackCol7</c>), when they differ from the
    /// foreground palette's first 8; null = <see cref="Palette"/>.
    /// </summary>
    public AnsiPalette? BackgroundPalette { get; set; }

    /// <summary>Ignore the background colours the MUD sends (cMUD's Lock Background, <c>LockBack</c>).</summary>
    public bool IgnoreBackground { get; set; }

    /// <summary>
    /// cMUD's ANSI attribute mapping (<c>ANSIBold</c>, <c>ANSIUnderline</c>, <c>ANSIBlink</c>, <c>ANSIReverse</c>,
    /// <c>ANSIStrike</c>): what each attribute the MUD sends does. Null, or <see cref="AnsiAttributeMap.Identity"/>, keeps
    /// every attribute as it is (bold then follows <see cref="BoldAsBright"/>).
    /// </summary>
    public AnsiAttributeMap? AttributeMap { get; set; }

    /// <summary>Tab stops every N columns; 0 keeps tab characters in the text.</summary>
    public int TabWidth { get; set; } = 8;

    public CarriageReturnMode CarriageReturn { get; set; } = CarriageReturnMode.Ignore;

    /// <summary>Escape sequences longer than this are abandoned (protects against garbage input).</summary>
    public int MaxSequenceLength { get; set; } = 4096;

    /// <summary>Lines longer than this are force-broken.</summary>
    public int MaxLineLength { get; set; } = 32 * 1024;

    /// <summary>
    /// cMUD's "VT102 emulation" (<c>DoVT100</c>, on by default): cursor movement, erase, scroll regions, insert and
    /// delete, the character sets and the keyboard modes drive the parser's <see cref="AnsiParser.Screen"/>; the text
    /// that lands in the scroll region still becomes lines, and the rows outside it (a status bar) are the screen's.
    /// Off, those sequences are dropped.
    /// </summary>
    public bool Vt100 { get; set; } = true;
}

/// <summary>
/// Incremental ANSI/VT parser: turns decoded text into <see cref="StyledLine"/>s. Understands SGR
/// (16/256/true colour, attributes), OSC 8 hyperlinks and the control characters used by MUDs, and with
/// <see cref="AnsiParserOptions.Vt100"/> the VT100's cursor, erase, scroll region and mode sequences (see
/// <see cref="Screen"/>); other escape sequences are consumed and ignored. Sequences split across
/// <see cref="Feed(ReadOnlySpan{char})"/> calls are handled, and the style carries across lines as on a terminal.
/// </summary>
/// <remarks>
/// <para>When <see cref="Mxp"/> is set, printable text and <c>ESC [ n z</c> line-mode escapes are routed through
/// the MXP processor before line assembly. Not thread-safe.</para>
/// <para><b>VT100.</b> Every character also goes to <see cref="Screen"/>. What lands inside the scroll region becomes
/// lines as before (triggers see them, the scrollback keeps them); what lands on a row outside it (a MUD's status bar
/// under <c>ESC [ 1;22 r</c>) and everything on the alternate screen stays on the screen only, and
/// <see cref="ScreenChanged"/> tells the host to show it. In the scroll region, text written on another row than the
/// line being assembled starts a new line; a move to the right (CUF, CHA, CUP) pads the line with spaces; a move to
/// the left and the erase sequences do not change text already in the line (the scrollback keeps what was sent).</para>
/// </remarks>
public sealed class AnsiParser
{
    private enum State : byte { Ground, Escape, EscapeIntermediate, Csi, Osc, OscEscape, IgnoredString, IgnoredStringEscape }

    private readonly LineAssembler _assembler;
    private char[] _sgrBuffer = new char[32];
    private readonly StringBuilder _sequence = new();
    private SgrState _sgr = new();
    private TextStyle _style = TextStyle.Default;
    private State _state;
    private bool _lastWasCr, _lastWasLf;
    private MxpProcessor? _mxp;
    private ITextSink _sink;

    // VT100 (Options.Vt100): the screen, the row and column where the line being assembled ends, the character sets.
    private readonly VtScreen _screen = new() { LineFeedIsNewLine = true };
    private bool _vtActive;
    private int _lineRow, _lineColumn;
    private long _reportedDisplay;
    private SgrState _savedSgr = new();
    private char _g0 = 'B', _g1 = 'B';
    private bool _shiftOut;

    /// <param name="options">Parser options (palette, bold-as-bright, tabs...).</param>
    /// <param name="localLines">Mark produced lines as <see cref="StyledLine.IsLocal"/>.</param>
    /// <param name="time">Clock for line timestamps.</param>
    public AnsiParser(AnsiParserOptions? options = null, bool localLines = false, TimeProvider? time = null)
    {
        Options = options ?? new AnsiParserOptions();
        _assembler = new LineAssembler(localLines, time ?? TimeProvider.System, Options.MaxLineLength);
        _assembler.LineCompleted += l => LineCompleted?.Invoke(l);
        _sink = _assembler;
        _screen.Reply += reply => Reply?.Invoke(reply);
        _vtActive = Options.Vt100;
        _reportedDisplay = _screen.DisplayVersion;
    }

    /// <summary>
    /// False keeps this parser out of VT100 emulation whatever <see cref="AnsiParserOptions.Vt100"/> says: for text that
    /// is not a terminal's (local #ECHO text, a log being read), where cursor sequences mean nothing.
    /// </summary>
    public bool EmulateVt100
    {
        get => _emulateVt100;
        init
        {
            _emulateVt100 = value;
            _vtActive = value && Options.Vt100;
        }
    }

    private readonly bool _emulateVt100 = true;

    private bool Vt100Wanted => _emulateVt100 && Options.Vt100;

    public AnsiParserOptions Options { get; }

    /// <summary>A line was terminated (by a newline, or a forced break).</summary>
    public event Action<StyledLine>? LineCompleted;

    /// <summary>A BEL character was received.</summary>
    public event Action? Bell;

    /// <summary>
    /// The VT100 screen (<see cref="AnsiParserOptions.Vt100"/>): its size should be the window size reported by NAWS
    /// (<see cref="VtScreen.Resize"/>).
    /// </summary>
    public VtScreen Screen => _screen;

    /// <summary>
    /// What the output shows of <see cref="Screen"/> changed (the rows outside the scroll region, the alternate screen,
    /// the keyboard modes): raised at the end of <see cref="Feed(ReadOnlySpan{char})"/>; <see cref="VtScreen.Snapshot"/>
    /// has the new state.
    /// </summary>
    public event Action? ScreenChanged;

    /// <summary>An answer the MUD asked for (VT100 cursor position and status reports, device attributes): send it back.</summary>
    public event Action<string>? Reply;

    /// <summary>Resets the VT100 screen to its power-on state (a new connection), keeping its size.</summary>
    public void ResetScreen()
    {
        _screen.Reset();
        _g0 = _g1 = 'B';
        _shiftOut = false;
        _lineRow = _lineColumn = 0;
        ReportScreen();
    }

    /// <summary>Resizes the VT100 screen (the window size reported by NAWS), and reports the change.</summary>
    public void ResizeScreen(int columns, int rows)
    {
        _screen.Resize(columns, rows);
        _lineRow = Math.Min(_lineRow, _screen.Rows - 1);
        ReportScreen();
    }

    /// <summary>The MXP processor text is routed through, or null for plain ANSI.</summary>
    public MxpProcessor? Mxp
    {
        get => _mxp;
        set
        {
            _mxp?.Detach();
            _mxp = value;
            _mxp?.Attach(_assembler);
            _sink = (ITextSink?)_mxp ?? _assembler;
        }
    }

    /// <summary>The style that will be applied to the next printable character.</summary>
    public TextStyle CurrentStyle => _style;

    public bool HasPartialLine => !_assembler.IsEmpty;

    /// <summary>Incremented whenever the partial line changes; lets callers tell whether a prompt was extended.</summary>
    public long PartialLineVersion => _assembler.Version;

    /// <summary>A snapshot copy of the text received since the last line break.</summary>
    public StyledLine PeekPartialLine() => _assembler.Snapshot();

    /// <summary>Removes the partial line and returns it (without raising <see cref="LineCompleted"/>).</summary>
    public StyledLine TakePartialLine() => _assembler.Take();

    /// <summary>Terminates the partial line (if non-empty) as though a newline had been received.</summary>
    public void CompletePartialLine()
    {
        if (!_assembler.IsEmpty) _sink.LineBreak();
    }

    /// <summary>The next line break is dropped if no text precedes it (used after a prompt is committed with the user's command).</summary>
    public void SuppressNextLineBreak() => _assembler.SuppressNextLineBreak();

    /// <summary>Resets the colour/attribute state to the default.</summary>
    public void ResetStyle()
    {
        _sgr = new SgrState();
        _style = TextStyle.Default;
    }

    public void Feed(string text) => Feed(text.AsSpan());

    public void Feed(ReadOnlySpan<char> text)
    {
        if (Vt100Wanted != _vtActive)
        {
            _vtActive = Vt100Wanted;
            if (!_vtActive) ResetScreen(); // the status rows go
        }
        try
        {
            FeedCore(text);
        }
        finally
        {
            if (_vtActive) ReportScreen();
        }
    }

    private void ReportScreen()
    {
        if (_screen.DisplayVersion == _reportedDisplay) return;
        _reportedDisplay = _screen.DisplayVersion;
        ScreenChanged?.Invoke();
    }

    private void FeedCore(ReadOnlySpan<char> text)
    {
        var runStart = -1;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (_state == State.Ground)
            {
                if (c >= ' ' && c != '\x7F' && c is < '\x80' or > '\x9F')
                {
                    if (runStart < 0) runStart = i;
                    continue;
                }
                FlushText(text, ref runStart, i);
                Control(c);
                continue;
            }
            Sequence(c);
        }
        FlushText(text, ref runStart, text.Length);
    }

    private void FlushText(ReadOnlySpan<char> text, ref int runStart, int end)
    {
        if (runStart < 0) return;
        _lastWasCr = _lastWasLf = false;
        if (_vtActive) WriteVt(text[runStart..end]);
        else _sink.Text(text[runStart..end], _style);
        runStart = -1;
    }

    // ------------------------------------------------------------------ VT100 routing

    /// <summary>The text goes to the screen; the part that lands in the scroll region also goes on to line assembly.</summary>
    private void WriteVt(ReadOnlySpan<char> text)
    {
        var charset = _shiftOut ? _g1 : _g0;
        if (charset != 'B') text = MapCharset(text, charset);
        var i = 0;
        while (i < text.Length)
        {
            if (!InFlow(_screen.NextPrintRow))
            {
                _screen.Print(text[i++]); // a status row, or the alternate screen
                continue;
            }
            BeginFlowText();
            var start = i;
            while (i < text.Length && InFlow(_screen.NextPrintRow)) _screen.Print(text[i++]);
            _sink.Text(text[start..i], _style);
            _lineRow = _screen.CursorRow;
            _lineColumn = _screen.PendingWrap ? _screen.Columns : _screen.CursorColumn;
        }
    }

    /// <summary>Text on <paramref name="row"/> becomes lines: the main screen's scroll region (all of it without a region).</summary>
    private bool InFlow(int row) => !_screen.IsAlternateScreen && _screen.IsInScrollRegion(row);

    /// <summary>
    /// Before text is written in the scroll region: text on another row than the line's starts a new line (the line so
    /// far is completed), a cursor to the right of the line's end pads the line with spaces, and a cursor moved back
    /// into the line (CSI D, as a MUD's spinner does: "-", left, "\\", left, "|"...) takes the line back to it, so what
    /// is written next replaces what was there, as on a terminal and in zMUD and cMUD.
    /// </summary>
    private void BeginFlowText()
    {
        int row, column;
        if (_screen.PendingWrap && _screen.AutoWrap)
        {
            if (_screen.CursorRow == _lineRow) return; // the line goes on past the right margin
            row = _screen.NextPrintRow;
            column = 0;
        }
        else
        {
            row = _screen.CursorRow;
            column = _screen.CursorColumn;
        }
        if (row != _lineRow)
        {
            if (!_assembler.IsEmpty) _sink.LineBreak();
            _lineRow = row;
            _lineColumn = 0;
        }
        if (column > _lineColumn)
        {
            _sink.Text(new string(' ', column - _lineColumn), TextStyle.Default);
            _lineColumn = column;
        }
        else if (column < _lineColumn)
        {
            // Overwriting: the characters from the cursor to the line's end go (anything after what is written next
            // too, which a spinner or a progress line never leaves behind).
            for (var n = _lineColumn - column; n > 0; n--) _sink.Backspace();
            _lineColumn = column;
        }
    }

    /// <summary>A line feed (LF, IND, NEL) in VT100 mode: the screen moves down; in the scroll region the line ends.</summary>
    private void VtLineFeed(bool nextLine, bool pairedWithCr)
    {
        var row = _screen.CursorRow;
        var flow = InFlow(row);
        if (nextLine) _screen.NextLine();
        else _screen.LineFeed();
        if (!flow) return;
        // A line feed on another row than the line's (the cursor moved) ends that line, but adds no empty one.
        if (!pairedWithCr && (row == _lineRow || !_assembler.IsEmpty)) _sink.LineBreak();
        _lineRow = _screen.CursorRow;
        _lineColumn = 0;
    }

    /// <summary>DECSC with the parser's graphic rendition.</summary>
    private void SaveCursor()
    {
        _savedSgr = _sgr;
        _screen.SaveCursor();
    }

    /// <summary>DECRC with the parser's graphic rendition.</summary>
    private void RestoreCursor()
    {
        _screen.RestoreCursor();
        RestoreStyle();
    }

    private void RestoreStyle()
    {
        _sgr = _savedSgr;
        _style = _sgr.Resolve(Options);
        _screen.Style = _style;
    }

    /// <summary>
    /// The DEC special graphics set (<c>ESC ( 0</c>, the VT100's line drawing: <c>lqqk</c> is ┌──┐) and the UK set
    /// (<c>ESC ( A</c>: # is £).
    /// </summary>
    private static ReadOnlySpan<char> MapCharset(ReadOnlySpan<char> text, char charset)
    {
        if (charset is not ('0' or 'A')) return text;
        var mapped = new char[text.Length];
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            mapped[i] = charset == 'A'
                ? c == '#' ? '£' : c
                : c is >= '_' and <= '~' ? DecGraphics[c - '_'] : c;
        }
        return mapped;
    }

    /// <summary>DEC special graphics for 0x5F–0x7E.</summary>
    private const string DecGraphics = " ◆▒␉␌␍␊°±␤␋┘┐┌└┼⎺⎻─⎼⎽├┤┴┬│≤≥π≠£·";

    /// <summary>The control characters in VT100 mode; false for the ones handled as without it (BEL, ESC...).</summary>
    private bool VtControl(char c)
    {
        var row = _screen.CursorRow;
        switch (c)
        {
            case '\n':
                var paired = _lastWasCr; // CR LF where the CR already ended the line (CarriageReturnMode.NewLine)
                _lastWasCr = false;
                VtLineFeed(nextLine: false, paired);
                if (!paired && InFlow(row)) _lastWasLf = true;
                return true;
            case '\v' or '\f':
                _screen.LineFeed(); // the next text, on the new row, starts a new line
                return true;
            case '\r':
                _screen.CarriageReturn();
                if (!InFlow(row) || Options.CarriageReturn == CarriageReturnMode.Ignore) return true;
                if (_lastWasLf) _lastWasLf = false; // LF CR
                else
                {
                    _sink.LineBreak();
                    _lastWasCr = true;
                }
                return true;
            case '\b':
                _screen.Backspace();
                if (InFlow(row) && row == _lineRow)
                {
                    _sink.Backspace();
                    _lineColumn = _screen.CursorColumn;
                }
                return true;
            case '\t':
                if (InFlow(row) && row == _lineRow && !(_screen.PendingWrap && _screen.AutoWrap))
                {
                    if (Options.TabWidth <= 0) _sink.Text("\t", _style);
                    else _sink.Text(new string(' ', Options.TabWidth - _assembler.Column % Options.TabWidth), _style);
                    _screen.Tab();
                    _lineColumn = _screen.CursorColumn;
                }
                else _screen.Tab(); // the next text pads to the tab stop
                return true;
            case '\x0E': // SO: the G1 character set
                _shiftOut = true;
                return true;
            case '\x0F': // SI: back to G0
                _shiftOut = false;
                return true;
            default:
                return false;
        }
    }

    /// <summary>The final character of <c>ESC x</c> in VT100 mode (ESC 7, ESC 8, ESC D...); false when not a VT100 one.</summary>
    private bool VtEscape(char c)
    {
        switch (c)
        {
            case '7': SaveCursor(); return true;
            case '8': RestoreCursor(); return true;
            case 'D': VtLineFeed(nextLine: false, pairedWithCr: false); return true;
            case 'E': VtLineFeed(nextLine: true, pairedWithCr: false); return true;
            case 'M': _screen.ReverseIndex(); return true;
            case 'H': _screen.SetTabStop(); return true;
            case '=': _screen.SetKeypadApplication(true); return true;
            case '>': _screen.SetKeypadApplication(false); return true;
            case 'c':
                ResetStyle();
                _savedSgr = new SgrState();
                ResetScreen();
                return true;
            default: return false;
        }
    }

    private void Control(char c)
    {
        if (_vtActive && VtControl(c)) return;
        switch (c)
        {
            case '\n':
                if (_lastWasCr) _lastWasCr = false; // CR LF
                else
                {
                    _sink.LineBreak();
                    _lastWasLf = true;
                }
                break;
            case '\r':
                if (Options.CarriageReturn == CarriageReturnMode.Ignore) break;
                if (_lastWasLf) _lastWasLf = false; // LF CR
                else
                {
                    _sink.LineBreak();
                    _lastWasCr = true;
                }
                break;
            case '\b':
                _sink.Backspace();
                break;
            case '\t':
                if (Options.TabWidth <= 0) _sink.Text("\t", _style);
                else _sink.Text(new string(' ', Options.TabWidth - _assembler.Column % Options.TabWidth), _style);
                break;
            case '\a':
                Bell?.Invoke();
                break;
            case '\x1B':
                _state = State.Escape;
                _sequence.Clear();
                break;
            // NUL, FF, VT, SO/SI, C1 controls and DEL are dropped.
        }
    }

    private void Sequence(char c)
    {
        switch (_state)
        {
            case State.Escape:
                switch (c)
                {
                    case '[': _state = State.Csi; break;
                    case ']': _state = State.Osc; break;
                    case 'P' or 'X' or '^' or '_': _state = State.IgnoredString; break; // DCS, SOS, PM, APC
                    case >= ' ' and <= '/': // e.g. ESC ( B
                        _state = State.EscapeIntermediate;
                        _sequence.Clear();
                        _sequence.Append(c);
                        break;
                    case '\x1B': break;
                    case < ' ':
                        _state = State.Ground;
                        Control(c);
                        break;
                    default:
                        _state = State.Ground;
                        if (_vtActive && VtEscape(c)) break;
                        if (c == 'c') ResetStyle(); // RIS
                        break;
                }
                break;

            case State.EscapeIntermediate:
                if (c < ' ')
                {
                    _state = State.Ground;
                    Control(c);
                }
                else if (c > '/')
                {
                    _state = State.Ground;
                    // SCS: ESC ( x designates G0 and ESC ) x G1 (0 = DEC line drawing, A = UK, B = ASCII).
                    if (_vtActive && _sequence.Length == 1 && c is '0' or 'A' or 'B' or '1' or '2')
                    {
                        var set = c is '1' or '2' ? 'B' : c;
                        if (_sequence[0] == '(') _g0 = set;
                        else if (_sequence[0] == ')') _g1 = set;
                    }
                }
                else if (_sequence.Length < 8)
                {
                    _sequence.Append(c);
                }
                break;

            case State.Csi:
                if (c is >= '@' and <= '~')
                {
                    _state = State.Ground;
                    DispatchCsi(c);
                }
                else if (c is >= ' ' and <= '?')
                {
                    if (_sequence.Length < Options.MaxSequenceLength) _sequence.Append(c);
                    else _state = State.Ground; // abandon
                }
                else
                {
                    // Control character or garbage inside CSI: abandon the sequence.
                    _state = State.Ground;
                    if (c < ' ') Control(c);
                }
                break;

            case State.Osc:
                if (c == '\a' || c == '\x9C')
                {
                    _state = State.Ground;
                    DispatchOsc();
                }
                else if (c == '\x1B')
                {
                    _state = State.OscEscape;
                }
                else if (_sequence.Length < Options.MaxSequenceLength)
                {
                    _sequence.Append(c);
                }
                else
                {
                    _state = State.IgnoredString;
                }
                break;

            case State.OscEscape:
                DispatchOsc();
                if (c == '\\') _state = State.Ground;
                else
                {
                    _state = State.Escape;
                    Sequence(c);
                }
                break;

            case State.IgnoredString:
                if (c == '\a' || c == '\x9C') _state = State.Ground;
                else if (c == '\x1B') _state = State.IgnoredStringEscape;
                break;

            case State.IgnoredStringEscape:
                if (c == '\\') _state = State.Ground;
                else
                {
                    _state = State.Escape;
                    Sequence(c);
                }
                break;
        }
    }

    private void DispatchCsi(char final)
    {
        if (final == 'm' && TrySgr()) return;
        var p = _sequence.ToString().AsSpan();
        var isPrivate = p.Length > 0 && p[0] is '?' or '<' or '=' or '>';
        var hasIntermediate = p.IndexOfAnyInRange(' ', '/') >= 0;
        if (isPrivate || hasIntermediate)
        {
            if (_vtActive) DispatchPrivateCsi(final, p);
            return;
        }

        switch (final)
        {
            case 'm':
                _sgr.Apply(p);
                _style = _sgr.Resolve(Options);
                _screen.Style = _style;
                break;
            case 'z':
                _sink.LineMode(int.TryParse(p, out var mode) ? mode : 0);
                break;
            case 's' when _vtActive && p.IsEmpty:
                SaveCursor();
                break;
            case 'u' when _vtActive && p.IsEmpty:
                RestoreCursor();
                break;
            case 'D' when !_vtActive:
                // Without VT100 emulation, cursor left still takes back the line's last characters (a spinner), as zMUD
                // does; the other cursor moves are dropped.
                for (var n = Math.Max(1, int.TryParse(p, out var left) ? left : 1); n > 0; n--) _sink.Backspace();
                break;
            default:
                // Cursor movement, erase, scroll regions... (without VT100 emulation they are dropped).
                if (_vtActive) _screen.DispatchCsi(final, p);
                break;
        }
    }

    /// <summary>
    /// A colour change (CSI … m), the sequence a MUD sends every few words: its parameters are read from a buffer kept
    /// for it rather than a string made of each. False for a private sequence or one with intermediates (handled as
    /// before).
    /// </summary>
    private bool TrySgr()
    {
        var length = _sequence.Length;
        if (_sgrBuffer.Length < length) _sgrBuffer = new char[Math.Max(length, _sgrBuffer.Length * 2)];
        _sequence.CopyTo(0, _sgrBuffer, 0, length);
        ReadOnlySpan<char> p = _sgrBuffer.AsSpan(0, length);
        if (p.Length > 0 && p[0] is '?' or '<' or '=' or '>' || p.IndexOfAnyInRange(' ', '/') >= 0) return false;
        _sgr.Apply(p);
        _style = _sgr.Resolve(Options);
        _screen.Style = _style;
        return true;
    }

    /// <summary>DECSET / DECRST (CSI ? n h / l) and the other private sequences, in VT100 mode.</summary>
    private void DispatchPrivateCsi(char final, ReadOnlySpan<char> p)
    {
        // ?1048 and ?1049 save and restore the cursor as DECSC and DECRC do, the graphic rendition with it.
        var modes = p.Length > 1 && p[0] == '?' && final is 'h' or 'l';
        var cursor = modes && HasMode(p[1..], 1048);
        var alternate = modes && HasMode(p[1..], 1049);
        var wasAlternate = _screen.IsAlternateScreen;
        if (final == 'h' && (cursor || alternate && !wasAlternate)) _savedSgr = _sgr;
        _screen.DispatchCsi(final, p);
        if (final == 'l' && (cursor || alternate && wasAlternate)) RestoreStyle();
    }

    private static bool HasMode(ReadOnlySpan<char> parameters, int mode)
    {
        foreach (var range in parameters.Split(';'))
            if (int.TryParse(parameters[range], out var n) && n == mode) return true;
        return false;
    }

    private void DispatchOsc()
    {
        var s = _sequence.ToString();
        _sequence.Clear();
        // OSC 8 ; params ; URI — hyperlink start (empty URI ends it).
        if (!s.StartsWith("8;", StringComparison.Ordinal)) return;
        var uriStart = s.IndexOf(';', 2);
        if (uriStart < 0) return;
        var uri = s[(uriStart + 1)..];
        _sgr.Link = uri.Length == 0 ? null : uri;
        _style = _sgr.Resolve(Options);
    }

    /// <summary>Parses a complete piece of text into lines (a trailing partial line is included).</summary>
    public static List<StyledLine> ParseLines(string text, AnsiParserOptions? options = null, bool localLines = false, TimeProvider? time = null)
    {
        var parser = new AnsiParser(options, localLines, time);
        var lines = new List<StyledLine>();
        parser.LineCompleted += lines.Add;
        parser.Feed(text);
        if (parser.HasPartialLine) lines.Add(parser.TakePartialLine());
        return lines;
    }
}
