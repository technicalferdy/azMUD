using AzMud.Client.Ansi;
using AzMud.Core.Text;

namespace AzMud.Client.Tests.Ansi;

public class AnsiParserTests
{
    private static readonly AnsiPalette P = AnsiPalette.ZMud;

    private sealed class Probe
    {
        public Probe(AnsiParserOptions? options = null)
        {
            Parser = new AnsiParser(options);
            Parser.LineCompleted += Lines.Add;
            Parser.Bell += () => Bells++;
        }

        public AnsiParser Parser { get; }
        public List<StyledLine> Lines { get; } = new();
        public int Bells { get; private set; }

        public Probe Feed(params string[] chunks)
        {
            foreach (var c in chunks) Parser.Feed(c);
            return this;
        }

        public StyledLine Line(int i = 0) => Lines[i];
    }

    private static StyledLine One(string text, AnsiParserOptions? options = null)
    {
        var p = new Probe(options).Feed(text + "\n");
        return Assert.Single(p.Lines);
    }

    [Fact]
    public void Plain_text_is_one_default_run()
    {
        var line = One("Hello world");
        Assert.Equal("Hello world", line.Text);
        Assert.Equal(TextStyle.Default, Assert.Single(line.Runs).Style);
    }

    [Fact]
    public void Basic_colours_use_the_palette()
    {
        var line = One("\x1B[31mred\x1B[42mgreen-bg\x1B[0m plain");
        Assert.Equal(["red", "green-bg", " plain"], line.Runs.Select(r => r.Text));
        Assert.Equal(P[1], line.Runs[0].Style.Foreground);
        Assert.True(line.Runs[0].Style.Background.IsDefault);
        Assert.Equal(P[2], line.Runs[1].Style.Background);
        Assert.Equal(TextStyle.Default, line.Runs[2].Style);
    }

    [Fact]
    public void Bold_makes_basic_colours_bright_in_either_order()
    {
        var line = One("\x1B[1;31ma\x1B[0m\x1B[31;1mb\x1B[0m\x1B[31mc\x1B[1md");
        Assert.Equal(P[9], line.StyleAt(0).Foreground);
        Assert.True(line.StyleAt(0).Has(TextAttributes.Bold));
        Assert.Equal(P[9], line.StyleAt(1).Foreground);
        Assert.Equal(P[1], line.StyleAt(2).Foreground);
        Assert.Equal(P[9], line.StyleAt(3).Foreground);
    }

    [Fact]
    public void Bold_as_bright_can_be_disabled()
    {
        var line = One("\x1B[1;31mx", new AnsiParserOptions { BoldAsBright = false });
        Assert.Equal(P[1], line.Runs[0].Style.Foreground);
        Assert.True(line.Runs[0].Style.Has(TextAttributes.Bold));
    }

    [Fact]
    public void Bright_codes_and_defaults()
    {
        var line = One("\x1B[91;104ma\x1B[39mb\x1B[49mc");
        Assert.Equal(P[9], line.Runs[0].Style.Foreground);
        Assert.Equal(P[12], line.Runs[0].Style.Background);
        Assert.True(line.Runs[1].Style.Foreground.IsDefault);
        Assert.Equal(P[12], line.Runs[1].Style.Background);
        Assert.Equal(TextStyle.Default, line.Runs[2].Style);
    }

    [Theory]
    [InlineData("\x1B[38;5;196mx", 255, 0, 0)]
    [InlineData("\x1B[38;5;21mx", 0, 0, 255)]
    [InlineData("\x1B[38;5;232mx", 8, 8, 8)]
    [InlineData("\x1B[38;5;255mx", 238, 238, 238)]
    [InlineData("\x1B[38;5;67mx", 95, 135, 175)]
    [InlineData("\x1B[38:5:208mx", 255, 135, 0)]
    [InlineData("\x1B[38;2;10;20;30mx", 10, 20, 30)]
    [InlineData("\x1B[38:2:10:20:30mx", 10, 20, 30)]
    [InlineData("\x1B[38:2::10:20:30mx", 10, 20, 30)]
    [InlineData("\x1B[38:2:0:10:20:30mx", 10, 20, 30)]
    public void Extended_foreground_colours(string input, int r, int g, int b)
    {
        var s = One(input).Runs[0].Style;
        Assert.Equal(new RgbColor((byte)r, (byte)g, (byte)b), s.Foreground);
    }

    [Fact]
    public void Extended_background_colours_and_low_256_indices_use_palette()
    {
        var line = One("\x1B[48;2;1;2;3ma\x1B[48;5;4mb\x1B[38;5;9mc");
        Assert.Equal(new RgbColor(1, 2, 3), line.Runs[0].Style.Background);
        Assert.Equal(P[4], line.Runs[1].Style.Background);
        Assert.Equal(P[9], line.Runs[2].Style.Foreground);
    }

    [Fact]
    public void Extended_colour_is_not_brightened_by_bold()
    {
        var s = One("\x1B[1;38;5;1mx").Runs[0].Style;
        Assert.Equal(P[1], s.Foreground);
    }

    [Fact]
    public void Combined_sgr_with_extended_colour_in_the_middle()
    {
        var s = One("\x1B[1;38;2;100;150;200;4;48;5;16mx").Runs[0].Style;
        Assert.Equal(new RgbColor(100, 150, 200), s.Foreground);
        Assert.Equal(new RgbColor(0, 0, 0), s.Background);
        Assert.True(s.Has(TextAttributes.Bold | TextAttributes.Underline));
    }

    [Fact]
    public void Attributes_set_and_reset()
    {
        var line = One("\x1B[1;2;3;4;5;7;9mA\x1B[22;23;24;25;27;29mB\x1B[4:3mC\x1B[4:0mD");
        Assert.Equal(TextAttributes.Bold | TextAttributes.Faint | TextAttributes.Italic | TextAttributes.Underline |
                     TextAttributes.Blink | TextAttributes.Reverse | TextAttributes.Strikethrough, line.Runs[0].Style.Attributes);
        Assert.Equal(TextAttributes.None, line.Runs[1].Style.Attributes);
        Assert.Equal(TextAttributes.Underline, line.Runs[2].Style.Attributes);
        Assert.Equal(TextAttributes.None, line.Runs[3].Style.Attributes);
    }

    [Theory]
    [InlineData("\x1B[mx")]
    [InlineData("\x1B[0mx")]
    [InlineData("\x1B[;mx")]
    public void Reset_forms(string reset)
    {
        var line = One("\x1B[1;31;44m" + "a" + reset);
        Assert.Equal(TextStyle.Default, line.Runs[^1].Style);
    }

    [Fact]
    public void Escape_sequence_split_across_chunks()
    {
        var p = new Probe().Feed("before\x1B", "[", "3", "1;", "1", "mred\x1B[0", "m after\n");
        var line = p.Line();
        Assert.Equal("beforered after", line.Text);
        Assert.Equal(P[9], line.Runs[1].Style.Foreground);
        Assert.Equal(TextStyle.Default, line.Runs[2].Style);
    }

    [Fact]
    public void Style_carries_across_lines()
    {
        var p = new Probe().Feed("\x1B[32mone\r\ntwo\r\n\x1B[0mthree\n");
        Assert.Equal(P[2], p.Line(0).Runs[0].Style.Foreground);
        Assert.Equal(P[2], p.Line(1).Runs[0].Style.Foreground);
        Assert.Equal(TextStyle.Default, p.Line(2).Runs[0].Style);
    }

    [Fact]
    public void Line_endings()
    {
        var p = new Probe().Feed("crlf\r\nlf\nlfcr\n\rcr only\rstill same\n\n");
        Assert.Equal(["crlf", "lf", "lfcr", "cr onlystill same", ""], p.Lines.Select(l => l.Text));
    }

    [Fact]
    public void Lone_cr_can_end_lines()
    {
        var p = new Probe(new AnsiParserOptions { CarriageReturn = CarriageReturnMode.NewLine })
            .Feed("a\rb\r\nc\n\rd\r", "\ne");
        Assert.Equal(["a", "b", "c", "d"], p.Lines.Select(l => l.Text));
        Assert.Equal("e", p.Parser.PeekPartialLine().Text);
    }

    [Fact]
    public void Crlf_split_across_chunks()
    {
        var p = new Probe(new AnsiParserOptions { CarriageReturn = CarriageReturnMode.NewLine }).Feed("x\r", "\ny\n");
        Assert.Equal(["x", "y"], p.Lines.Select(l => l.Text));
    }

    [Fact]
    public void Backspace_removes_characters_across_runs()
    {
        var p = new Probe().Feed("ab\x1B[31mc\b\b", "d\b\bX\n");
        Assert.Equal("X", p.Line().Text);
        Assert.Equal(P[1], p.Line().Runs[0].Style.Foreground);
    }

    [Fact]
    public void Cursor_left_overwrites_like_a_spinner()
    {
        // DSL's copyover: "STATUS: Loading Areas. " then a spinner drawn with cursor-left, then "Done.".
        var p = new Probe().Feed("STATUS: Loading Areas. -\x1B[D\\\x1B[D|\x1B[D/\x1B[D", " Done.\n");
        Assert.Equal("STATUS: Loading Areas.  Done.", p.Line().Text);
    }

    [Fact]
    public void Cursor_left_overwrites_without_vt100_too()
    {
        var p = new Probe(new AnsiParserOptions { Vt100 = false }).Feed("Wait -\x1B[D\\\x1B[1D|\x1B[Dok\n");
        Assert.Equal("Wait ok", p.Line().Text);
    }

    [Fact]
    public void Backspace_at_line_start_is_ignored()
    {
        var p = new Probe().Feed("\bok\n");
        Assert.Equal("ok", p.Line().Text);
    }

    [Fact]
    public void Tabs_expand_to_stops()
    {
        Assert.Equal("a       b", One("a\tb").Text);
        Assert.Equal("abcdefgh        x", One("abcdefgh\tx").Text);
        Assert.Equal("a\tb", One("a\tb", new AnsiParserOptions { TabWidth = 0 }).Text);
    }

    [Fact]
    public void Bell_raises_event_and_is_not_displayed()
    {
        var p = new Probe().Feed("ding\a\a!\n");
        Assert.Equal(2, p.Bells);
        Assert.Equal("ding!", p.Line().Text);
    }

    [Fact]
    public void Other_escape_sequences_are_stripped()
    {
        // Without VT100 emulation (cMUD's DoVT100 off) the cursor sequences are dropped.
        var line = One("\x1B[2J\x1B[H\x1B[?25l\x1B[5;10Hpos\x1B(B\x1B)0\u001B7\u001B8\x1B]0;window title\a\x1BPdcs data\x1B\\ end\x1B[K",
            new AnsiParserOptions { Vt100 = false });
        Assert.Equal("pos end", line.Text);
        Assert.Equal(TextStyle.Default, line.Runs[0].Style);
    }

    [Fact]
    public void Vt100_cursor_sequences_are_not_shown()
    {
        // With it, they move the cursor: the line starts at column 10 of its row.
        var line = One("\x1B[2J\x1B[H\x1B[?25l\x1B[5;10Hpos\x1B(B\x1B)0\u001B7\u001B8\x1B]0;window title\a\x1BPdcs data\x1B\\ end\x1B[K");
        Assert.Equal("         pos end", line.Text);
    }

    [Fact]
    public void Private_sgr_is_ignored()
    {
        var line = One("\x1B[?1mplain");
        Assert.Equal(TextStyle.Default, line.Runs[0].Style);
    }

    [Fact]
    public void Osc8_hyperlinks_set_link()
    {
        var line = One("see \x1B]8;;https://example.com\x1B\\here\x1B]8;;\x1B\\ done");
        Assert.Equal(["see ", "here", " done"], line.Runs.Select(r => r.Text));
        Assert.Null(line.Runs[0].Style.Link);
        Assert.Equal("https://example.com", line.Runs[1].Style.Link);
        Assert.Null(line.Runs[2].Style.Link);
    }

    [Fact]
    public void Osc_terminated_by_bel()
    {
        var line = One("\x1B]8;id=1;http://a.b\ax\x1B]8;;\a");
        Assert.Equal("http://a.b", line.Runs[0].Style.Link);
    }

    [Fact]
    public void Nul_c1_and_del_are_dropped()
    {
        Assert.Equal("abc", One("a\0b\x7F\u0085c").Text);
    }

    [Fact]
    public void Control_character_aborts_a_broken_csi()
    {
        var p = new Probe().Feed("\x1B[31\nnext\n");
        Assert.Equal(["", "next"], p.Lines.Select(l => l.Text));
    }

    [Fact]
    public void Garbage_overlong_sequence_is_abandoned()
    {
        var p = new Probe(new AnsiParserOptions { MaxSequenceLength = 8 }).Feed("\x1B[" + new string('1', 20) + "mX\n");
        Assert.EndsWith("X", p.Line().Text);
    }

    [Fact]
    public void Ris_resets_style()
    {
        Assert.Equal(TextStyle.Default, One("\x1B[31m\u001Bcx").Runs[0].Style);
    }

    [Fact]
    public void Partial_line_can_be_peeked_taken_and_completed()
    {
        var p = new Probe().Feed("\x1B[33mPrompt> ");
        Assert.True(p.Parser.HasPartialLine);
        var v = p.Parser.PartialLineVersion;
        var peek = p.Parser.PeekPartialLine();
        Assert.Equal("Prompt> ", peek.Text);
        Assert.Equal(P[3], peek.Runs[0].Style.Foreground);

        p.Feed("more");
        Assert.NotEqual(v, p.Parser.PartialLineVersion);
        Assert.Equal("Prompt> more", p.Parser.TakePartialLine().Text);
        Assert.False(p.Parser.HasPartialLine);
        Assert.Empty(p.Lines);

        p.Feed("x");
        p.Parser.CompletePartialLine();
        Assert.Equal("x", p.Line().Text);
        p.Parser.CompletePartialLine(); // nothing pending: no empty line
        Assert.Single(p.Lines);
    }

    [Fact]
    public void Suppressed_line_break_is_dropped_only_if_nothing_precedes_it()
    {
        var p = new Probe();
        p.Parser.SuppressNextLineBreak();
        p.Feed("\x1B[0m\r\nreal\n");
        Assert.Equal(["real"], p.Lines.Select(l => l.Text));

        p.Parser.SuppressNextLineBreak();
        p.Feed("text\n");
        Assert.Equal("text", p.Lines[^1].Text);
    }

    [Fact]
    public void Surrogate_pairs_survive_and_backspace_removes_whole_pair()
    {
        Assert.Equal("a\U0001F600b", One("a\U0001F600b").Text);
        Assert.Equal("a", One("a\U0001F600\b").Text);
    }

    [Fact]
    public void Parse_lines_helper_includes_trailing_partial()
    {
        var lines = AnsiParser.ParseLines("one\n\x1B[31mtwo", localLines: true);
        Assert.Equal(["one", "two"], lines.Select(l => l.Text));
        Assert.All(lines, l => Assert.True(l.IsLocal));
        Assert.Equal(P[1], lines[1].Runs[0].Style.Foreground);
    }

    [Fact]
    public void Long_lines_are_force_broken()
    {
        var p = new Probe(new AnsiParserOptions { MaxLineLength = 10 }).Feed(new string('x', 25));
        Assert.Equal(2, p.Lines.Count);
        Assert.Equal(20, p.Lines.Sum(l => l.Length));
    }

    [Fact]
    public void Palette_resolves_256_cube_and_grey()
    {
        Assert.Equal(new RgbColor(0, 0, 0), P.Get256(16));
        Assert.Equal(new RgbColor(255, 255, 255), P.Get256(231));
        Assert.Equal(new RgbColor(128, 128, 128), P.Get256(244));
        Assert.Equal(P[12], P.Get256(12));
        Assert.Equal(196, AnsiPalette.IndexOf256(new RgbColor(255, 0, 0)));
        Assert.Equal(244, AnsiPalette.IndexOf256(new RgbColor(128, 128, 128)));
        Assert.Equal(-1, AnsiPalette.IndexOf256(new RgbColor(1, 2, 3)));
        Assert.Equal(9, P.IndexOf(new RgbColor(255, 0, 0)));
        var custom = P.With(1, RgbColor.FromHex("#AA0000"));
        Assert.Equal(RgbColor.FromHex("#AA0000"), custom[1]);
        Assert.Throws<ArgumentException>(() => new AnsiPalette([RgbColor.Default]));
    }

    [Fact]
    public void Background_palette_and_locked_background()
    {
        var back = new AnsiPalette(Enumerable.Range(0, 16).Select(i => i == 4 ? RgbColor.FromHex("#112233") : P[i]).ToList());
        var options = new AnsiParserOptions { BackgroundPalette = back };
        var line = One("\x1b[34;44mblue", options);
        Assert.Equal(P[4], line.Runs[0].Style.Foreground); // the foreground keeps the main palette
        Assert.Equal(RgbColor.FromHex("#112233"), line.Runs[0].Style.Background);
        options.IgnoreBackground = true; // cMUD's Lock Background
        Assert.True(One("\x1b[44mblue", options).Runs[0].Style.Background.IsDefault);

        // The encoder (colour triggers, ANSI logs) maps the background colours back to 40-47.
        var encoder = new AnsiEncoder(P) { BackgroundPalette = back };
        Assert.Contains("44", encoder.Encode(One("\x1b[44mblue", new AnsiParserOptions { BackgroundPalette = back })));
    }

    [Fact]
    public void Attribute_mapping_follows_cMUDs_ANSI_attribute_preferences()
    {
        // Identity: nothing changes (bold stays brighter and bold).
        var plain = One("\x1b[1;31mx", new AnsiParserOptions { AttributeMap = AnsiAttributeMap.Identity });
        Assert.Equal(P[9], plain.Runs[0].Style.Foreground);
        Assert.True(plain.Runs[0].Style.Has(TextAttributes.Bold));

        // Bold as cMUD's "Highlight color": brighter, no bold font.
        var map = new AnsiAttributeMap(Bold: AnsiAttributeAction.Highlight);
        var bright = One("\x1b[1;31mx", new AnsiParserOptions { AttributeMap = map });
        Assert.Equal(P[9], bright.Runs[0].Style.Foreground);
        Assert.False(bright.Runs[0].Style.Has(TextAttributes.Bold));

        // Underline shown as italic, blink disabled, reverse as underline, strikeout as bold.
        map = new AnsiAttributeMap(Underline: AnsiAttributeAction.Italic, Blink: AnsiAttributeAction.Disable,
            Reverse: AnsiAttributeAction.Underline, Strike: AnsiAttributeAction.Bold);
        var options = new AnsiParserOptions { AttributeMap = map };
        Assert.Equal(TextAttributes.Italic, One("\x1b[4mx", options).Runs[0].Style.Attributes);
        Assert.Equal(TextAttributes.None, One("\x1b[5mx", options).Runs[0].Style.Attributes);
        Assert.Equal(TextAttributes.Underline, One("\x1b[7mx", options).Runs[0].Style.Attributes);
        Assert.Equal(TextAttributes.Bold, One("\x1b[9;32mx", options).Runs[0].Style.Attributes);
        Assert.Equal(P[2], One("\x1b[9;32mx", options).Runs[0].Style.Foreground); // a bold font, not a brighter colour

        // Toggle Bright/Dim: dim red becomes light red, light red becomes dim red.
        options = new AnsiParserOptions { AttributeMap = new AnsiAttributeMap(Underline: AnsiAttributeAction.ToggleBrightDim) };
        Assert.Equal(P[9], One("\x1b[4;31mx", options).Runs[0].Style.Foreground);
        Assert.Equal(P[1], One("\x1b[4;91mx", options).Runs[0].Style.Foreground);
        Assert.Equal(TextAttributes.None, One("\x1b[4;31mx", options).Runs[0].Style.Attributes);

        // Bold disabled: no bold font and no brighter colour.
        var off = One("\x1b[1;34mx", new AnsiParserOptions { AttributeMap = new AnsiAttributeMap(Bold: AnsiAttributeAction.Disable) });
        Assert.Equal(P[4], off.Runs[0].Style.Foreground);
        Assert.Equal(TextAttributes.None, off.Runs[0].Style.Attributes);
    }
}
