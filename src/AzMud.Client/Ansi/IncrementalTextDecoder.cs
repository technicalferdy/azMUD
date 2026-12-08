using System.Text;

namespace AzMud.Client.Ansi;

/// <summary>
/// Decodes bytes to text incrementally, so multi-byte characters split across network packets decode
/// correctly. Bytes that are invalid in the selected encoding can be decoded as Latin-1 instead of
/// U+FFFD, which copes with MUDs that mix UTF-8 and 8-bit text.
/// </summary>
public sealed class IncrementalTextDecoder
{
    private Decoder _decoder;
    private char[] _chars = new char[4096];

    public IncrementalTextDecoder(Encoding? encoding = null, bool latin1Fallback = true)
    {
        Latin1Fallback = latin1Fallback;
        Encoding = encoding ?? Encoding.UTF8;
        _decoder = CreateDecoder();
    }

    /// <summary>The encoding in use. Changing it resets any partially received character.</summary>
    public Encoding Encoding
    {
        get;
        set
        {
            field = value;
            _decoder = CreateDecoder();
        }
    }

    public bool Latin1Fallback { get; }

    /// <summary>Decodes <paramref name="bytes"/>, holding back an incomplete trailing character until the next call.</summary>
    public string Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty) return "";
        var max = _decoder.GetCharCount(bytes, flush: false);
        if (_chars.Length < max) _chars = new char[Math.Max(max, _chars.Length * 2)];
        var n = _decoder.GetChars(bytes, _chars, flush: false);
        return new string(_chars, 0, n);
    }

    /// <summary>Flushes any incomplete character (e.g. at disconnect).</summary>
    public string Flush()
    {
        var n = _decoder.GetChars(ReadOnlySpan<byte>.Empty, _chars, flush: true);
        return new string(_chars, 0, n);
    }

    public void Reset() => _decoder.Reset();

    private Decoder CreateDecoder()
    {
        if (!Latin1Fallback || Encoding is not UTF8Encoding) return Encoding.GetDecoder();
        var enc = (Encoding)Encoding.Clone();
        enc.DecoderFallback = Latin1DecoderFallback.Instance;
        return enc.GetDecoder();
    }

    /// <summary>Decodes each invalid byte as the Latin-1 character with the same value.</summary>
    private sealed class Latin1DecoderFallback : DecoderFallback
    {
        public static readonly Latin1DecoderFallback Instance = new();

        public override int MaxCharCount => 4;

        public override DecoderFallbackBuffer CreateFallbackBuffer() => new Buffer();

        private sealed class Buffer : DecoderFallbackBuffer
        {
            private byte[] _bytes = [];
            private int _index;

            public override int Remaining => _bytes.Length - _index;

            public override bool Fallback(byte[] bytesUnknown, int index)
            {
                _bytes = bytesUnknown;
                _index = 0;
                return _bytes.Length > 0;
            }

            public override char GetNextChar() => _index < _bytes.Length ? (char)_bytes[_index++] : '\0';

            public override bool MovePrevious()
            {
                if (_index == 0) return false;
                _index--;
                return true;
            }

            public override void Reset()
            {
                _bytes = [];
                _index = 0;
            }
        }
    }
}

/// <summary>Resolves encoding names used in profiles ("utf-8", "latin1", "cp1252", "cp437", ...).</summary>
public static class TextEncodings
{
    static TextEncodings() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>Returns the named encoding, or UTF-8 (without BOM) if the name is unknown or empty.</summary>
    public static Encoding Resolve(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return Utf8;
        var n = name.Trim().ToLowerInvariant();
        switch (n)
        {
            case "utf8" or "utf-8": return Utf8;
            case "gb18030" or "gbk": return TryCodePage(54936);
            case "latin1" or "latin-1" or "iso-8859-1" or "iso8859-1": return Encoding.Latin1;
            // 7-bit ASCII would turn every byte above 127 into "?" (a room called -=]·Sn00bie HQ·[=- showed -=]?Sn00bie HQ?[=-).
            // cMUD's "ASCII" was the Windows ANSI code page: Windows-1252, ASCII for the bytes below 128.
            case "ascii" or "us-ascii": return TryCodePage(1252);
        }
        if (n.StartsWith("cp", StringComparison.Ordinal) && int.TryParse(n.AsSpan(2), out var cp)) return TryCodePage(cp);
        try
        {
            return Encoding.GetEncoding(name.Trim());
        }
        catch (ArgumentException)
        {
            return Utf8;
        }
    }

    public static Encoding Utf8 { get; } = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private static Encoding TryCodePage(int cp)
    {
        try
        {
            return Encoding.GetEncoding(cp);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException)
        {
            return Utf8;
        }
    }
}
