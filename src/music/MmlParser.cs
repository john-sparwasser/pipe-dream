using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PipeDream.Music;

/// <summary>
/// AddmusicK's MML to a syntax tree (reference/AMK_PORT.md, phase 2). Written from the documentation and
/// from probing AddmusicK as a black box, not from its source. The preprocessor (<c>#define #if ...</c>) runs
/// first and keeps every line where it was; replacements (<c>"a=b"</c>) are applied to the text after them as
/// the parser reaches it. Errors carry the line and column; a bad token is skipped so one pass finds more
/// than the first.
/// </summary>
public static class MmlParser
{
    public static MmlSong Parse(string text)
    {
        var song = new MmlSong { Source = text };
        // Expand macros with the same rules as the native compiler, including nested
        // definitions. Keep the original source for compilation and diagnostic fallback.
        var expanded = text.Contains('"') && text.Contains('=') ? PulsarCompiler.TryExpand(text) : null;
        var src = expanded ?? Preprocess(text, song.Diagnostics);
        string unquoted = Regex.Replace(src, "\"[^\"\r\n]*\"", "\"\"");           // a #SPC comment may name a version too
        if (Regex.IsMatch(unquoted, @"(?im)^[ \t]*#amk[ \t]*=?[ \t]*4\b")) song.AmkVersion = 4;
        else if (Regex.IsMatch(unquoted, @"(?im)^[^;\r\n]*#amk[ \t]*=?[ \t]*1\b")) song.AmkVersion = 1;       // as late as a song's last line
        new Parser(src, song).Run();
        return song;
    }

    // ---- the preprocessor ----

    /// <summary>#define #undef #error alone on their line; #ifdef #ifndef #if #endif there or inside one ("#if PANNING == 1 y12
    /// #endif", as newer AddmusicK reads them; 1.0.5 refuses). Directives and untaken text become blanks so line numbers are
    /// unchanged.</summary>
    internal static string Preprocess(string text, List<MmlDiagnostic> problems)
    {
        var defines = new Dictionary<string, int?>(StringComparer.OrdinalIgnoreCase);
        var taken = new Stack<bool>();                // whether each open #if is being taken
        bool Active() => taken.All(t => t);
        var sb = new StringBuilder();
        int n = 0;
        foreach (string raw in text.Split('\n'))
        {
            n++;
            string line = raw.Trim();
            string body = line;
            int semi = body.IndexOf(';');
            if (semi >= 0) body = body[..semi].Trim();
            string lower = body.ToLowerInvariant();
            bool handled = true;
            if (lower.StartsWith("#define ") || lower == "#define")
            {
                if (Active())
                {
                    var parts = body.Split([' ', '\t'], 3, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length < 2) problems.Add(new(n, 1, "Error parsing #define directive."));
                    else defines[parts[1]] = parts.Length > 2 && int.TryParse(parts[2].Trim(), out int v) ? v : null;
                }
            }
            else if (lower.StartsWith("#undef "))
            {
                if (Active()) defines.Remove(body[7..].Trim());
            }
            else if (Conditional.IsMatch(body))
            {
                sb.Append(Conditionals(body, n));
                sb.Append('\n');
                continue;
            }
            else if (lower.StartsWith("#error"))
            {
                if (Active()) problems.Add(new(n, 1, "#error: " + body[6..].Trim()));
            }
            else handled = false;

            sb.Append(handled || !Active() ? "" : raw.TrimEnd('\r'));
            sb.Append('\n');
        }
        if (taken.Count > 0) problems.Add(new(n, 1, "Missing #endif."));
        sb.Length--;
        return sb.ToString();

        // A line with conditionals in it: each takes its operands, and the text between them stays while its branch is taken.
        string Conditionals(string body, int n)
        {
            var kept = new StringBuilder();
            string rest = body;
            string Next()
            {
                rest = rest.TrimStart();
                int end = rest.IndexOfAny([' ', '\t']);
                string token = end < 0 ? rest : rest[..end];
                rest = end < 0 ? "" : rest[end..];
                return token;
            }
            while (true)
            {
                var m = Conditional.Match(rest);
                if (Active()) kept.Append(m.Success ? rest[..m.Index] : rest).Append(' ');
                if (!m.Success) break;
                rest = rest[(m.Index + m.Length)..];
                switch (m.Value.ToLowerInvariant())
                {
                    case "#ifdef": taken.Push(Active() && defines.ContainsKey(Next())); break;
                    case "#ifndef": taken.Push(Active() && !defines.ContainsKey(Next())); break;
                    case "#if":
                        {
                            string a = Next(), op = Next(), b = Next();
                            bool yes = false;
                            if (b.Length == 0) problems.Add(new(n, 1, "Error parsing #if directive."));
                            else if (int.TryParse(b, out int rhs) && defines.TryGetValue(a, out var lhs) && lhs is { } l)
                                yes = op switch { "==" => l == rhs, "!=" => l != rhs, "<" => l < rhs, ">" => l > rhs, "<=" => l <= rhs, ">=" => l >= rhs, _ => false };
                            taken.Push(Active() && yes);
                            break;
                        }
                    default:
                        if (taken.Count == 0) problems.Add(new(n, 1, "#endif found without a matching #if."));
                        else taken.Pop();
                        break;
                }
            }
            return kept.ToString().TrimEnd();
        }
    }

    private static readonly Regex Conditional = new(@"#(?:ifdef|ifndef|if|endif)(?=\s|$)", RegexOptions.IgnoreCase);

    // ---- hex commands: the byte after $ and how many parameter bytes follow ----

    private static readonly Dictionary<int, int> HexParams = new()
    {
        [0xDA] = 1, [0xDB] = 1, [0xDC] = 2, [0xDD] = 3, [0xDE] = 3, [0xDF] = 0, [0xE0] = 1, [0xE1] = 2, [0xE2] = 1,
        [0xE3] = 2, [0xE4] = 1, [0xE5] = 3, [0xE6] = 1, [0xE7] = 1, [0xE8] = 2, [0xE9] = 3, [0xEA] = 1, [0xEB] = 3,
        [0xEC] = 3, [0xED] = 2, [0xEE] = 1, [0xEF] = 3, [0xF0] = 0, [0xF1] = 3, [0xF2] = 3, [0xF3] = 2, [0xF4] = 1,
        [0xF5] = 8, [0xF6] = 2, [0xF8] = 1, [0xF9] = 2, [0xFA] = 2, [0xFB] = -1, [0xFC] = 4, [0xFD] = 0, [0xFE] = 0,
    };

    private sealed class Parser(string src, MmlSong song)
    {
        private int pos, line = 1, lineStart;
        private readonly Dictionary<string, string> replacements = new();
        /// <summary>An Addmusic 4.05 or AddmusicM song, which AddmusicK converts as it reads (the readme's -c): #am4 and #amm win
        /// wherever they are in the file.</summary>
        private readonly bool legacy = Regex.IsMatch(src, @"(?im)^[ \t]*#(am4|amm)\b");
        private readonly bool am4 = Regex.IsMatch(src, @"(?im)^[ \t]*#am4\b");
        private int col => pos - lineStart + 1;
        private bool Eof => pos >= src.Length;
        private char Peek(int ahead = 0) => pos + ahead < src.Length ? src[pos + ahead] : '\0';

        private void Error(string message, int atLine = 0, int atCol = 0)
        {
            if (song.Diagnostics.Count < 200) song.Diagnostics.Add(new(atLine == 0 ? line : atLine, atCol == 0 ? col : atCol, message));
        }

        private void Advance()
        {
            if (Peek() == '\n') { line++; lineStart = pos + 1; }
            pos++;
        }

        private void SkipTrivia()
        {
            while (!Eof)
            {
                char c = Peek();
                if (c is ' ' or '\t' or '\r' or '\n' or '|') Advance();
                else if (c == ';') while (!Eof && Peek() != '\n') Advance();
                else break;
            }
        }

        /// <summary>The text at the cursor starts a defined replacement: swap it for its value, as often as it takes.</summary>
        private void Replace()
        {
            if (replacements.Count == 0) return;
            for (int guard = 0; guard < 1000; guard++)
            {
                string? best = null;
                foreach (string key in replacements.Keys)
                    if (string.CompareOrdinal(src, pos, key, 0, key.Length) == 0 && (best is null || key.Length > best.Length)) best = key;
                if (best is null) return;
                src = src[..pos] + replacements[best] + src[(pos + best.Length)..];
            }
            Error("Replacement loop: a replacement keeps producing itself.");
        }

        public void Run()
        {
            int channel = -1;
            while (true)
            {
                SkipTrivia();
                if (Eof) break;
                if (Peek() == '#') { ParseDirective(ref channel); continue; }
                if (channel < 0 && Peek() == '(' && Peek(1) == '!')
                {
                    var defs = new List<Cmd>();
                    ParseItem(defs, End.Channel);
                    // (The AddmusicK 1.0.5 build the oracle uses refuses every remote call, even the readme's own examples, so remote
                    // code follows the readme here, not the oracle: defined before the first channel.)
                    foreach (var d in defs)
                    {
                        if (d is RemoteDefCmd r) song.RemoteDefs.Add(r);
                        else Error("Remote code must be defined before any channel's text.", d.Line, d.Column);
                    }
                    continue;
                }
                if (channel < 0)
                {
                    // Before the first #n the text is channel 0's (AddmusicK's, measured: an Addmusic 4 song's header goes there),
                    // but for AddmusicK's own songs notes are not.
                    Replace();
                    var zero = song.Channels[0] ??= [];
                    int had = zero.Count;
                    ParseItem(zero, End.Channel);
                    if (!legacy && zero.Skip(had).FirstOrDefault(c => c is NoteCmd or RestCmd or TieCmd) is { } note)
                    {
                        zero.RemoveRange(had, zero.Count - had);
                        Error("Note data must be inside a channel!", note.Line, note.Column);
                        while (!Eof && Peek() != '#') Advance();
                    }
                    continue;
                }
                var list = song.Channels[channel] ??= new List<Cmd>();
                if (carry) list.AddRange([new OctaveCmd(line, col, octave), new DefaultLengthCmd(line, col, defaultTicks)]);
                carry = false;
                ParseSequence(list, End.Channel);
            }
            if (song.AmkVersion < 4 && song.OptionOrder.Contains("amk109hotpatch"))
                Error("amk109hotpatch requires #amk 4 or later.", 1, 1);
            if (song.Channels.All(c => c is null or { Count: 0 }) && song.Diagnostics.Count == 0)
                Error("This song doesn't seem to have any data.", 1, 1);
            if (song.AmkVersion == 0 && !song.Am4 && !song.Amm && song.Diagnostics.Count == 0)
                Error("Song did not specify target program with #amk, #am4, or #amm.", 1, 1);
        }

        // ---- directives ----

        private string ReadWord(bool group = false)
        {
            int start = pos;
            while (char.IsLetterOrDigit(Peek()) || Peek() == '_' || (group && Peek() == '-')) Advance();
            return src[start..pos];
        }

        private string? ReadQuoted()
        {
            if (Peek() != '"') return null;
            Advance();
            int start = pos;
            while (!Eof && Peek() != '"' && Peek() != '\n') Advance();
            if (Peek() != '"') { Error("Missing closing quote."); return null; }
            string s = src[start..pos];
            Advance();
            return s;
        }

        // The octave and default length go on from channel to channel, in the order of the text. AddmusicK 1.0.5 starts each channel
        // afresh, but the versions since do not, and #amk songs count on it (measured on their authors' .spcs).
        private int octave = 4;
        private double defaultTicks = 24;
        private bool carry;                                // a channel has started, and the next thing in it needs them

        private void ParseDirective(ref int channel)
        {
            int dLine = line, dCol = col;
            Advance();                                     // '#'
            if (char.IsDigit(Peek()))
            {
                int n = Peek() - '0';
                Advance();
                if (char.IsDigit(Peek()) || n > 7) { Error("Error parsing '#' directive.", dLine, dCol); return; }
                channel = oldGainChannel = n;
                bool resumed = song.Channels[n] is { Count: > 0 };         // one that has set its own keeps them unless told
                if (resumed) song.Channels[n]!.Add(new ResumeCmd(dLine, dCol));
                song.Channels[n] ??= new List<Cmd>();
                carry = !legacy && (resumed || octave != 4 || defaultTicks != 24);
                return;
            }
            string word = ReadWord().ToLowerInvariant();
            switch (word)
            {
                case "amk":
                    SkipSpaces();
                    if (Peek() == '=') { Advance(); SkipSpaces(); }
                    song.AmkVersion = ReadInt() ?? 0;
                    if (song.AmkVersion is not (1 or 2 or 4)) Error("Expected #amk 1, 2 or 4.", dLine, dCol);
                    break;
                case "am4": song.Am4 = true; break;
                case "amm": song.Amm = true; break;
                case "nspcvtable": song.OptionOrder.Add(word); break;
                case "louder": song.Louder = true; break;
                case "tempoimmunity":
                    if (channel < 0) { song.TempoImmunity = true; song.OptionOrder.Add(word); }
                    else song.Channels[channel]!.Add(new HexCmd(dLine, dCol, [0xF4, 7]));
                    break;
                case "halvetempo":
                    if (channel >= 0 || song.TempoDivisor > 127) Error("Invalid #halvetempo.", dLine, dCol);
                    else { song.HalveTempo = true; song.TempoDivisor *= 2; }
                    break;
                case "path": { SkipSpaces(); var p = ReadQuoted(); if (p is null) Error("Error parsing #path directive.", dLine, dCol); else song.Path = p; break; }
                case "pad": { SkipSpaces(); int? v = ReadHex(); if (v is null) Error("Error parsing #pad directive.", dLine, dCol); else song.Pad = v; break; }
                case "option":
                    if (channel >= 0) Error("#option must precede channel data.", dLine, dCol);
                    ParseOption(dLine, dCol);
                    break;
                case "samples": ParseSamples(dLine, dCol); break;
                case "instruments": ParseInstruments(dLine, dCol); break;
                case "spc": ParseSpc(dLine, dCol); break;
                case "define" or "undef" or "ifdef" or "ifndef" or "if" or "endif" or "error": break;     // the preprocessor took these
                default:
                    Error("Error parsing '#' directive.", dLine, dCol);
                    break;
            }
            if (word is not ("samples" or "instruments" or "spc")) while (!Eof && Peek() is ' ' or '\t' or '\r') Advance();
        }

        private void SkipSpaces() { while (Peek() is ' ' or '\t') Advance(); }

        private int? ReadInt()
        {
            int start = pos;
            if (Peek() is '-' or '+') Advance();
            while (char.IsDigit(Peek())) Advance();
            return int.TryParse(src.AsSpan(start, pos - start), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int v) ? v : null;
        }

        private int? ReadHex()
        {
            if (Peek() == '$') Advance();
            int start = pos;
            while (Uri.IsHexDigit(Peek())) Advance();
            return pos > start && int.TryParse(src.AsSpan(start, pos - start), NumberStyles.HexNumber, null, out int v) ? v : null;
        }

        private void ParseOption(int dLine, int dCol)
        {
            SkipSpaces();
            string name = ReadWord().ToLowerInvariant();
            switch (name)
            {
                case "tempoimmunity": song.TempoImmunity = true; song.OptionOrder.Add(name); break;
                case "noloop": song.NoLoop = true; break;
                case "smwvtable" or "nspcvtable" or "amk109hotpatch": song.OptionOrder.Add(name); break;
                case "dividetempo": { SkipSpaces(); int? v = ReadInt(); if (v is null or < 1 or > 255) Error("Error parsing #option dividetempo.", dLine, dCol); else song.DivideTempo = song.TempoDivisor = v.Value; break; }
                default: Error("Unknown #option.", dLine, dCol); break;
            }
        }

        private bool OpenBrace(string what)
        {
            SkipTrivia();
            if (Peek() != '{') { Error($"Error parsing {what}: expected '{{'."); return false; }
            Advance();
            return true;
        }

        private void ParseSamples(int dLine, int dCol)
        {
            song.SamplesDeclared = true;
            if (!OpenBrace("#samples")) return;
            while (true)
            {
                SkipTrivia();
                if (Eof) { Error("Missing '}' in #samples.", dLine, dCol); return; }
                if (Peek() == '}') { Advance(); return; }
                if (Peek() == '#') { Advance(); song.SampleGroups.Add(ReadWord(group: true)); continue; }
                if (Peek() == '"') { var s = ReadQuoted(); if (s is not null) song.Samples.Add(s); continue; }
                Error($"Unexpected character \"{Peek()}\" in #samples."); Advance();
            }
        }

        private void ParseInstruments(int dLine, int dCol)
        {
            if (!OpenBrace("#instruments")) return;
            while (true)
            {
                SkipTrivia();
                if (Eof) { Error("Missing '}' in #instruments.", dLine, dCol); return; }
                if (Peek() == '}') { Advance(); return; }
                string? sample = null; int? from = null, noise = null;
                int eLine = line, eCol = col;
                if (Peek() == '"') sample = ReadQuoted();
                else if (Peek() == '@') { Advance(); from = ReadInt(); }
                else if (Peek() is 'n' or 'N') { Advance(); noise = ReadHex(); }
                else { Error($"Unexpected character \"{Peek()}\" in #instruments."); Advance(); continue; }
                var bytes = new List<byte>();
                for (int i = 0; i < 5; i++)
                {
                    SkipTrivia();
                    if (Peek() != '$') break;
                    int? v = ReadHex();
                    if (v is null or > 0xFF) { Error("Error parsing an instrument's bytes.", eLine, eCol); break; }
                    bytes.Add((byte)v);
                }
                if (bytes.Count != 5) { Error("An instrument needs five bytes.", eLine, eCol); continue; }
                song.Instruments.Add(new InstrumentDecl(sample, from, noise, bytes.ToArray()));
            }
        }

        private void ParseSpc(int dLine, int dCol)
        {
            if (!OpenBrace("#spc")) return;
            while (true)
            {
                SkipTrivia();
                if (Eof) { Error("Missing '}' in #spc.", dLine, dCol); return; }
                if (Peek() == '}') { Advance(); return; }
                if (Peek() != '#') { Error($"Unexpected character \"{Peek()}\" in #spc."); Advance(); continue; }
                Advance();
                string key = ReadWord().ToLowerInvariant();
                SkipSpaces();
                var value = ReadQuoted();
                if (value is null) { Error($"Error parsing #{key} in #spc."); continue; }
                if (key == "length") song.Length = value; else song.Spc[key] = value;
            }
        }

        // ---- channel text ----

        private enum End { Channel, Loop, SuperLoop, Triplet, Remote }

        private static bool IsNoteLetter(char c) => c is >= 'a' and <= 'g';
        private static readonly int[] Semitone = [9, 11, 0, 2, 4, 5, 7];       // a b c d e f g, counted from c

        /// <summary>Commands until the end that <paramref name="end"/> names. A channel ends at the next '#'.</summary>
        private void ParseSequence(List<Cmd> into, End end)
        {
            while (true)
            {
                SkipTrivia();
                Replace();
                SkipTrivia();
                if (Eof)
                {
                    if (end != End.Channel) Error("Missing the end of a loop, triplet or remote code.");
                    return;
                }
                char c = Peek();
                if (end == End.Channel && c == '#') return;
                if (end == End.Loop && c == ']') return;
                if (end == End.SuperLoop && c == ']' && Peek(1) == ']') return;
                if (end == End.Triplet && c == '}') return;
                if (end == End.Remote && c == ']') return;
                ParseItem(into, end);
            }
        }

        private MmlLength ParseLength()
        {
            if (Peek() == '=')
            {
                Advance();
                int? t = ReadInt();
                if (t is null or < 0) { Error("Error parsing a note length."); return MmlLength.None; }
                return new MmlLength(null, 0, song.AmkVersion >= 4 ? DottedTicks(t.Value) : t);
            }
            int? d = char.IsDigit(Peek()) ? ReadInt() : null;
            int dots = 0;
            while (Peek() == '.') { Advance(); dots++; }
            return new MmlLength(d is 0 ? null : d, dots, null);
        }

        private int DottedTicks(int ticks)
        {
            int total = ticks;
            while (Peek() == '.') { Advance(); total += ticks /= 2; }
            return total;
        }

        private void ParseVolumeOrTempo(List<Cmd> into, char command, int l, int cc)
        {
            Advance();
            int? value = ReadInt();
            if (value is null or < 0 or > 255) { Error($"Invalid {command} value.", l, cc); return; }
            if (song.AmkVersion >= 3) SkipTrivia();
            if (song.AmkVersion >= 3 && Peek() == ',')
            {
                Advance();
                SkipTrivia();
                int? target = ReadInt();
                if (target is null or < 0 or > 255 || (command == 't' && target == 0)) { Error("Invalid fade target.", l, cc); return; }
                byte op = command switch { 'v' => 0xE8, 'w' => 0xE1, _ => 0xE3 };
                into.Add(new HexCmd(l, cc, [op, (byte)value, (byte)target]));
                return;
            }
            if (command == 't' && value == 0) { Error("Invalid tempo.", l, cc); return; }
            into.Add(command switch
            {
                'v' => new VolumeCmd(l, cc, value.Value),
                'w' => new GlobalVolumeCmd(l, cc, value.Value),
                _ => new TempoCmd(l, cc, value.Value)
            });
        }

        private void ParseItem(List<Cmd> into, End end)
        {
            int l = line, cc = col;
            char c = song.AmkVersion >= 4 ? char.ToLowerInvariant(Peek()) : Peek();
            if (IsNoteLetter(c))
            {
                Advance();
                int acc = 0;
                if (Peek() == '+') { Advance(); acc = 1; }
                else if (Peek() == '-') { Advance(); acc = -1; }
                var len = ParseLength();
                into.Add(new NoteCmd(l, cc, Semitone[c - 'a'], acc, len));
                return;
            }
            switch (c)
            {
                case 'r': Advance(); into.Add(new RestCmd(l, cc, ParseLength())); return;
                case '^':
                    {
                        Advance();
                        var length = ParseLength();
                        into.Add(new TieCmd(l, cc, length, Peek() == '$' && char.ToUpperInvariant(Peek(1)) == 'D' && char.ToUpperInvariant(Peek(2)) == 'D'));
                        return;
                    }
                case 'l':
                    {
                        Advance();
                        bool ticks = song.AmkVersion >= 4 && Peek() == '=';
                        if (ticks) Advance();
                        int? d = char.IsDigit(Peek()) ? ReadInt() : null;
                        if (d is null or < 1 || d > (ticks ? 65535 : 192)) { Error("Invalid default note length.", l, cc); return; }
                        double length = ticks ? d.Value : 192.0 / d.Value;
                        if (song.AmkVersion >= 4) length = DottedTicks((int)length);
                        into.Add(new DefaultLengthCmd(l, cc, defaultTicks = length));
                        return;
                    }
                case 'o':
                    {
                        Advance();
                        int? o = ReadInt();
                        if (o is null or < 1 or > 6) { Error("Illegal value for octave (\"o\") directive.", l, cc); return; }
                        into.Add(new OctaveCmd(l, cc, octave = o.Value));
                        return;
                    }
                case '<': Advance(); octave--; into.Add(new OctaveShiftCmd(l, cc, -1)); return;
                case '>': Advance(); octave++; into.Add(new OctaveShiftCmd(l, cc, +1)); return;
                case 'h':
                    {
                        Advance();
                        int? h = ReadInt();
                        if (h is null or < -127 or > 127) { Error("Illegal value for transpose (\"h\") directive.", l, cc); return; }
                        into.Add(new TuneCmd(l, cc, h.Value));
                        return;
                    }
                case '@':
                    {
                        Advance();
                        int? n = ReadInt();
                        if (n is null or < 0 or > 255) { Error("Error parsing instrument (\"@\") command.", l, cc); return; }
                        into.Add(new InstrumentCmd(l, cc, n.Value));
                        return;
                    }
                case 'v' or 'w' or 't': ParseVolumeOrTempo(into, c, l, cc); return;
                case 'y':
                    {
                        Advance();
                        int? v = ReadInt();
                        int sl = 0, sr = 0;
                        if (v is null or < 0 or > 20) { Error("Illegal value for pan (\"y\") command.", l, cc); return; }
                        if (Peek() == ',')
                        {
                            Advance(); sl = ReadInt() ?? -1;
                            if (Peek() != ',') { Error("Error parsing pan (\"y\") command.", l, cc); return; }
                            Advance(); sr = ReadInt() ?? -1;
                            int max = song.AmkVersion >= 4 ? 2 : 1;
                            if (sl < 0 || sr < 0 || sl > max || sr > max) { Error("Error parsing pan (\"y\") command.", l, cc); return; }
                        }
                        into.Add(new PanCmd(l, cc, v.Value, sl, sr));
                        return;
                    }
                case 'q':
                    {
                        Advance();
                        int start = pos;
                        while (pos - start < 2 && Uri.IsHexDigit(Peek())) Advance();
                        if (pos - start != 2 || src[start] > '7') { Error("Error parsing quantization (\"q\") command.", l, cc); return; }
                        int qv = Convert.ToInt32(src.Substring(start, 2), 16);
                        if (qv == 0) { Error("Illegal value for quantization (\"q\") command.", l, cc); return; }
                        into.Add(new QuantCmd(l, cc, qv));
                        return;
                    }
                case 'n':
                    {
                        Advance();
                        int start = pos;
                        while (pos - start < 2 && Uri.IsHexDigit(Peek())) Advance();
                        int v = pos > start ? Convert.ToInt32(src[start..pos], 16) : -1;
                        if (v is < 0 or > 0x1F) { Error("Error parsing noise (\"n\") command.", l, cc); return; }
                        into.Add(new NoiseCmd(l, cc, v));
                        return;
                    }
                case 'p':
                    {
                        Advance();
                        var args = new List<int>();
                        int? a = ReadInt();
                        while (a is not null) { args.Add(a.Value); if (Peek() != ',') break; Advance(); a = ReadInt(); }
                        if (args.Count is not (2 or 3) || args.Any(x => x is < 0 or > 255)) { Error("Error parsing vibrato (\"p\") command.", l, cc); return; }
                        into.Add(args.Count == 2 ? new VibratoCmd(l, cc, 0, args[0], args[1]) : new VibratoCmd(l, cc, args[0], args[1], args[2]));
                        return;
                    }
                case '&':
                    Advance();
                    // AddmusicK reads a slide only straight after a note, rest or tie.
                    if (into.Count == 0 || into[^1] is not (NoteCmd or RestCmd or TieCmd)) { Error("Unexpected character \"&\" found.", l, cc); return; }
                    into.Add(new PitchSlideCmd(l, cc));
                    return;
                case '?':                       // ?0 is ?; another number is read and does nothing (AddmusicK's, measured)
                    Advance();
                    int digits = pos;
                    while (char.IsDigit(Peek())) Advance();
                    if (pos == digits || src[digits..pos].All(ch => ch == '0')) into.Add(new NoLoopCmd(l, cc));
                    return;
                case '/': Advance(); into.Add(new IntroCmd(l, cc)); return;
                case '$': ParseHex(into); return;
                case '"': ParseReplacementDefinition(); return;
                case '{':
                    {
                        Advance();
                        var body = new List<Cmd>();
                        ParseSequence(body, End.Triplet);
                        if (Peek() == '}') Advance();
                        into.Add(new TripletCmd(l, cc, body));
                        return;
                    }
                case '[': ParseLoop(into, l, cc); return;
                case '(': ParseParenthesis(into, l, cc); return;
                case '*':
                    {
                        Advance();
                        int? n = char.IsDigit(Peek()) ? ReadInt() : 1;
                        if (n is null or < 1 or > 255) { Error("Invalid loop count.", l, cc); return; }
                        into.Add(new RecallCmd(l, cc, n.Value));
                        return;
                    }
                case ']' or '}' or ')':
                    Error(c == ']' ? "Loop end found outside of a loop." : $"Unexpected character \"{c}\" found.");
                    Advance();
                    return;
                default:
                    // A stray accent or the like is nothing in the language. AddmusicK 1.0.5 stops at one; ports made since have them.
                    if (c < 0x80 || song.AmkVersion < 4) Error($"Unexpected character \"{c}\" found.");
                    Advance();
                    return;
            }
        }

        private int? ReadCount(int l, int cc, int dflt)
        {
            Replace();                                  // a named count: "]INTRO_LOOP" (AddmusicK's own Special World)
            if (!char.IsDigit(Peek())) return dflt;
            int? n = ReadInt();
            if (n is null or < 1 or > 255) { Error("Invalid loop count.", l, cc); return null; }
            return n;
        }

        private void ParseLoop(List<Cmd> into, int l, int cc)
        {
            Advance();                                  // '['
            bool super = Peek() == '[';
            if (super) Advance();
            var body = new List<Cmd>();
            ParseSequence(body, super ? End.SuperLoop : End.Loop);
            if (Eof) return;
            Advance();                                  // ']'
            if (super) Advance();                       // the second ']'
            if (!super && body.Any(x => x is LoopCmd or LabelLoopCmd)) Error("Loops may not be nested; use [[ ]] around them.", l, cc);
            if (super && !char.IsDigit(Peek())) { Error("Error parsing subloop (\"[[ ]]\") command: it needs a count.", l, cc); return; }
            int? count = ReadCount(l, cc, 1);
            if (count is null) return;
            into.Add(super ? new SuperLoopCmd(l, cc, body, count.Value) : new LoopCmd(l, cc, body, count.Value));
        }

        private void ParseParenthesis(List<Cmd> into, int l, int cc)
        {
            Advance();                                  // '('
            if (Peek() == '"')
            {
                var name = ReadQuoted();
                SkipTrivia();
                if (Peek() != ',') { Error("Error parsing sample load.", l, cc); return; }
                Advance(); SkipTrivia();
                int? tune = ReadHex();
                SkipTrivia();
                if (name is null || tune is null or > 0xFF || Peek() != ')') { Error("Error parsing sample load.", l, cc); return; }
                Advance();
                into.Add(new SampleLoadCmd(l, cc, name, tune.Value));
                return;
            }
            bool remote = Peek() == '!';
            if (remote) Advance();
            if (remote && song.AmkVersion >= 3 && Peek() == '!')
            {
                Advance(); SkipTrivia();
                int? reset = ReadInt();
                SkipTrivia();
                if (reset is null or < -1 or > 4 || Peek() != ')') { Error("Invalid remote reset.", l, cc); return; }
                Advance();
                byte kind = reset switch { 0 => 0, -1 => 8, _ => 7 };
                into.Add(new HexCmd(l, cc, [0xFC, 0, 0, kind, 0]));
                return;
            }
            int? id = char.IsDigit(Peek()) ? ReadInt() : null;
            SkipTrivia();
            if (id is null) { Error("Error parsing a loop label.", l, cc); return; }
            if (remote && Peek() == ',')
            {
                Advance(); SkipTrivia();
                int? type = ReadInt();
                SkipTrivia();
                MmlLength? len = null; int? argByte = null;
                if (Peek() == ',')
                {
                    Advance(); SkipTrivia();
                    if (Peek() == '$') argByte = ReadHex();
                    else len = ParseLength();             // a note length, or "=12" ticks
                    SkipTrivia();
                }
                if (type is null || Peek() != ')') { Error("Error parsing a remote code call.", l, cc); return; }
                Advance();
                into.Add(new RemoteCallCmd(l, cc, id.Value, type.Value, len, argByte));
                return;
            }
            if (Peek() != ')') { Error("Error parsing a loop label.", l, cc); return; }
            Advance();
            // "(1)[" with nothing between is a definition; "(1) [" is a call followed by an ordinary loop.
            if (Peek() == '[' && Peek(1) != '[')
            {
                Advance();
                var body = new List<Cmd>();
                ParseSequence(body, remote ? End.Remote : End.Loop);
                if (Eof) return;
                Advance();                              // ']'
                if (remote)
                {
                    foreach (var b in body)
                        if (b is NoteCmd or RestCmd or TieCmd) { Error("Remote definitions cannot contain note data!", b.Line, b.Column); return; }
                    into.Add(new RemoteDefCmd(l, cc, id.Value, body));
                    return;
                }
                int? count = ReadCount(l, cc, 1);
                if (count is null) return;
                into.Add(new LabelLoopCmd(l, cc, id.Value, body, count.Value));
                return;
            }
            if (remote) { Error("Error parsing a remote code definition.", l, cc); return; }
            int? calls = ReadCount(l, cc, 1);
            if (calls is not null) into.Add(new LabelCallCmd(l, cc, id.Value, calls.Value));
        }

        private void ParseHex(List<Cmd> into)
        {
            int l = line, cc = col;
            int? first = ReadHexToken();
            if (legacy && first < 0x80) return;                  // a stray byte in an old song: dropped (measured)
            if (first is null || !HexParams.TryGetValue(first.Value, out int need)) { Error("Unknown hex command type.", l, cc); return; }
            if (song.AmkVersion == 1 && first == 0xFC) need = 2;                       // before remote code: see OldGain
            var bytes = new List<byte> { (byte)first.Value };
            for (int i = 0; i < need || need < 0; i++)
            {
                SkipTrivia();
                if (bytes[0] == 0xDD && i == 2 && Peek() != '$')
                {
                    while (Peek() is '<' or '>' or 'o' or 'O')
                    {
                        if (Peek() is 'o' or 'O')
                        {
                            Advance();
                            if (ReadInt() is not int o || o is < 1 or > 6) { Error("Invalid bend octave.", l, cc); return; }
                            into.Add(new OctaveCmd(line, col, octave = o));
                        }
                        else { int by = Peek() == '<' ? -1 : 1; octave += by; into.Add(new OctaveShiftCmd(line, col, by)); Advance(); }
                        SkipTrivia();
                    }
                    if (!IsNoteLetter(char.ToLowerInvariant(Peek()))) { Error("Invalid bend target.", l, cc); return; }
                    int nl = line, nc = col;
                    char letter = char.ToLowerInvariant(Peek());
                    Advance();
                    int acc = 0;
                    if (Peek() == '+') { Advance(); acc = 1; }
                    else if (Peek() == '-') { Advance(); acc = -1; }
                    ParseLength();                         // "$DD $00 $0D d4": read and not used, the bend has its own (measured)
                    into.Add(new BendToNoteCmd(l, cc, bytes[1], bytes[2], new NoteCmd(nl, nc, Semitone[letter - 'a'], acc, MmlLength.None)));
                    return;
                }
                if (Peek() != '$') { Error("Unknown hex command type.", l, cc); return; }
                int? v = ReadHexToken();
                if (v is null) { Error("Unknown hex command type.", l, cc); return; }
                bytes.Add((byte)v);
                if (bytes is [0xFA, 0xFE, >= 0x80]) need = 3;
                if (need < 0 && bytes.Count == 3)                // $FB: the count, the length, then that many notes
                    need = bytes[1] < 0x80 ? 2 + bytes[1] : 3;  // ($80 trill and $81 glissando: length, interval)
            }
            if (song.AmkVersion == 1 && bytes is [0xFC, _, _] or [0xFA, 5, _]) { OldGain(into, bytes, l, cc); return; }
            // The subcommands of $F4 and $FA that exist, and the echo delay $F1 can ask for before the buffer outgrows ARAM.
            if (bytes[0] == 0xF4 && bytes[1] is not (0 or 1 or 2 or 3 or 5 or 6 or 7 or 8 or 9)) { Error("Unknown $F4 hex command type.", l, cc); return; }
            if (bytes[0] == 0xFA && bytes[1] is not (0 or 1 or 2 or 3 or 4 or 6) && bytes is not [_, 0x7F, <= 7]
                and not [_, 0xFE, < 0x80] and not [_, 0xFE, >= 0x80, <= 1]) { Error("Unknown $FA hex command type.", l, cc); return; }
            if (bytes is [0xFC, _, _, 5 or 6 or (> 8 and < 255), _]) { Error("Invalid remote event.", l, cc); return; }
            if (bytes is [0xF1, > 15, ..] or [0xFA, 4, > 15 and not 0x80]) { Error("Echo buffer exceeded total space in ARAM.", l, cc); return; }
            if (am4 && bytes[0] == 0xED && bytes[1] >= 0x80) { Hfd(into, bytes, l, cc); return; }
            into.Add(new HexCmd(l, cc, bytes.ToArray()));
        }

        // ---- #amk 1's gain commands ----

        /// <summary>The <c>$FC</c> ticks <see cref="OldGain"/> has on in each channel, as the text is read.</summary>
        private readonly byte[] oldGain = new byte[8];
        /// <summary>And whether its <c>$FA $05</c> is on.</summary>
        private readonly bool[] oldRelease = new bool[8];
        private int oldGainChannel;

        /// <summary>#amk 1's <c>$FC ticks gain</c> (a gain so long before a note ends) and <c>$FA $05 gain</c> (a gain at its release),
        /// which AddmusicK turns into remote code (measured): the gain, and the instrument's own envelope back at the next key-on.
        /// With both on, the gain comes the ticks before the end and stays: what the SPC of a song that does it plays.</summary>
        private void OldGain(List<Cmd> into, List<byte> bytes, int l, int cc)
        {
            byte gain = bytes[2];
            ref byte before = ref oldGain[oldGainChannel];
            bool release = bytes[0] == 0xFA;
            ref bool atRelease = ref oldRelease[oldGainChannel];
            if (release) atRelease = gain != 0;
            else before = bytes[1];
            if (gain == 0 && (release || (before == 0 && !atRelease))) { before = 0; into.Add(new RemoteCallCmd(l, cc, 0, 0, null, 0)); return; }

            into.Add(new RemoteCallCmd(l, cc, Define(OldGainIds, [0xF4, 0x09]), -1, null, 0));
            int code = Define(OldGainIds + 1 + gain, [0xFA, 0x01, gain]);
            // With both on, the last gain given comes at the release (measured).
            into.Add(before > 0 && !atRelease ? new RemoteCallCmd(l, cc, code, 2, null, before) : new RemoteCallCmd(l, cc, code, 3, null, 0));

            int Define(int id, byte[] hex)
            {
                if (song.RemoteDefs.All(d => d.Id != id)) song.RemoteDefs.Add(new RemoteDefCmd(0, 0, id, [new HexCmd(l, cc, hex)]));
                return id;
            }
        }

        private const int OldGainIds = 0x100000;                  // past any a song can write

        /// <summary>Addmusic 4.05's own $ED $8X commands as AddmusicK converts them (measured): $80 r v writes DSP register r, but
        /// for the echo buffer's place and size ($6D, $7D), which the engine sets itself; $81 a b is $FA $02 a.</summary>
        private void Hfd(List<Cmd> into, List<byte> bytes, int l, int cc)
        {
            if (bytes[1] is not (0x80 or 0x81)) { Error(bytes[1] == 0x82 ? "$ED $82 (Addmusic 4's ARAM write) is not supported." : "Unknown HFD hex command type.", l, cc); return; }
            SkipTrivia();
            if (ReadHexToken() is not { } last) { Error("Error while parsing HFD hex command.", l, cc); return; }
            if (bytes[1] == 0x81) into.Add(new HexCmd(l, cc, [0xFA, 0x02, bytes[2]]));
            else if (bytes[2] is not (0x6D or 0x7D)) into.Add(new HexCmd(l, cc, [0xF6, bytes[2], (byte)last]));
        }

        private int? ReadHexToken()
        {
            if (Peek() != '$') return null;
            Advance();
            int start = pos;
            while (pos - start < 2 && Uri.IsHexDigit(Peek())) Advance();
            // A two-digit byte can touch the next note, as in $F4$01c8.
            if (pos == start || (Uri.IsHexDigit(Peek()) && !IsNoteLetter(song.AmkVersion >= 4 ? char.ToLowerInvariant(Peek()) : Peek()))) return null;
            return Convert.ToInt32(src.Substring(start, pos - start), 16);
        }

        /// <summary><c>"name=value"</c>: from here on, "name" in the text means "value".</summary>
        private void ParseReplacementDefinition()
        {
            int l = line, cc = col;
            var s = ReadQuoted();
            if (s is null) return;
            int eq = s.IndexOf('=');
            if (eq <= 0) { Error("Error parsing a replacement: it needs a name and an '='.", l, cc); return; }
            replacements[s[..eq]] = s[(eq + 1)..];
        }
    }
}
