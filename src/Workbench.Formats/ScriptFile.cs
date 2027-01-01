using System.Text;
using System.Text.RegularExpressions;

namespace Workbench.Formats;

/// <param name="Rule">Finding と同じ。</param>
public sealed record ScriptProblem(int Line, string Rule, params object[] Values);

/// <summary>
/// IKEMENのZSS。[StateDef]・コントローラー・条件を CnsBlock にするので、ステートの一覧や変数の検索はCNSと同じように使える。
/// 決まりは本体の compiler.go (stateCompileZSS) に合わせた。本体は最初の間違いで読み込みをやめるが、ここでは次の見出しから読み直す。
/// </summary>
public sealed class ScriptFile
{
    /// <summary>条件を入れる項目の名前。CNSのトリガーと同じに扱われる。</summary>
    private const string Condition = "trigger1";
    private static readonly HashSet<string> Words = new(StringComparer.OrdinalIgnoreCase) { "if", "else", "switch", "case", "default", "for", "while", "break", "continue", "let", "call", "ignorehitpause", "persistent" };

    private sealed class Broken : Exception;

    private readonly string _text;
    private readonly string[] _lines;
    private readonly int[] _starts;
    private readonly HashSet<string> _locals = [];
    private int _at, _tokenAt, _line, _depth, _loops;
    private string _token = "";
    private int? _state;
    private bool _isFunction;

    public List<CnsBlock> Blocks { get; } = [];
    public List<ScriptProblem> Problems { get; } = [];

    public static bool Is(string? name) => name?.EndsWith(".zss", StringComparison.OrdinalIgnoreCase) == true;

    public static bool IsWord(string name) => Words.Contains(name);

    /// <summary>行から注釈 (# から後ろ) を除いたもの。</summary>
    public static string Code(string line)
    {
        var inside = false;
        for (var i = 0; i < line.Length; i++)
            if (line[i] == '"') inside = !inside;
            else if (line[i] == '#' && !inside) return line[..i];
        return line;
    }

    public ScriptFile(string[] lines)
    {
        (_lines, _starts) = (lines, new int[lines.Length]);
        var text = new StringBuilder();
        for (var i = 0; i < lines.Length; i++)
        {
            _starts[i] = text.Length;
            text.Append(lines[i]).Append('\n');
        }
        _text = text.ToString();
        HashSet<int> states = [];
        HashSet<string> functions = [];
        Next();
        while (_token.Length > 0)
        {
            try { Section(states, functions); }
            catch (Broken) { Resume(); }
        }
    }

    // ---- 語 ----

    private int LineAt(int at)
    {
        var i = Array.BinarySearch(_starts, at);
        return i >= 0 ? i + 1 : ~i;
    }

    private string Next()
    {
        while (_at < _text.Length)
            if (_text[_at] == '#') _at = _text.IndexOf('\n', _at);
            else if (char.IsWhiteSpace(_text[_at])) _at++;
            else break;
        (_tokenAt, _line) = (_at, LineAt(_at));
        if (_at >= _text.Length) return _token = "";
        var end = _at + 1;
        if (IsName(_text[_at])) while (end < _text.Length && (IsName(_text[end]) || _text[end] == '.')) end++;
        else if (_text[_at] == ':' && _text[end] == '=') end++;
        _token = _text[_at..end].ToLowerInvariant();
        _at = end;
        return _token;
    }

    private static bool IsName(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';

    private Broken Wrong(string wanted, string? got = null)
    {
        Problems.Add(new(_line, "zss.token", wanted, got ?? (_token.Length == 0 ? "-" : _token)));
        return new Broken();
    }

    private void Need(string token) { if (_token != token) throw Wrong(token); }

    private void Resume()
    {
        for (var i = Math.Max(LineAt(_tokenAt), _line); i < _lines.Length; i++)
        {
            if (CharacterFiles.SectionOf(_lines[i]) is not { } head || !head.TrimStart().StartsWith("statedef") && !head.TrimStart().StartsWith("function")) continue;
            _at = _starts[i];
            Next();
            return;
        }
        _token = "";
    }

    /// <summary>: ; { } のどれかまでを読む。_token は、止めた記号になる。</summary>
    /// <param name="stop">ここでも止める。見出しの ] に使う。</param>
    private (string Text, int Line, bool Assigns) Sentence(char stop = ';')
    {
        var (text, assigns) = (new StringBuilder(), false);
        while (_at < _text.Length && char.IsWhiteSpace(_text[_at])) _at++;
        var line = LineAt(_at);
        while (_at < _text.Length)
        {
            var c = _text[_at];
            if (c == '#') { _at = _text.IndexOf('\n', _at); continue; }
            if (c == '"')
            {
                var (end, last) = (_text.IndexOf('"', _at + 1), _text.IndexOf('\n', _at));
                if (end < 0 || end > last) { _line = LineAt(_at); throw Wrong("\"", "-"); }
                text.Append(_text, _at, end + 1 - _at);
                _at = end + 1;
                continue;
            }
            if (c == ':' && _text[_at + 1] == '=') { assigns = true; text.Append(":="); _at += 2; continue; }
            if (c is ':' or ';' or '{' or '}' || c == stop)
            {
                (_token, _tokenAt, _line) = (c.ToString(), _at, LineAt(_at));
                _at++;
                return (text.ToString().Trim(), line, assigns);
            }
            text.Append(c is '\n' or '\r' ? ' ' : c);
            _at++;
        }
        (_token, _line) = ("", LineAt(Math.Max(0, _text.TrimEnd().Length - 1)));
        return (text.ToString().Trim(), line, assigns);
    }

    /// <summary>いちばん外側の文の後ろには、同じ行に何も書けない。</summary>
    private void EndLine()
    {
        if (_depth > 0) { Next(); return; }
        var line = _line;
        Next();
        if (_token.Length > 0 && _line == line) throw Wrong("\u21B5");
    }

    // ---- 見出し ----

    private void Section(HashSet<int> states, HashSet<string> functions)
    {
        Need("[");
        var line = _line;
        (_depth, _loops, _state) = (0, 0, null);
        _locals.Clear();
        switch (Next())
        {
            case "statedef":
                _isFunction = false;
                Next();
                var number = _token;
                if (number is "-" or "+") number += Next();
                else if (number == "const") while (_token is not (")" or "")) Next();
                _state = int.TryParse(number, out var n) ? number == "+1" ? -10 : n : null;
                var head = new CnsBlock(line, _state is not null, _state, _lines[line - 1].Trim(), []);
                Blocks.Add(head);
                if (_state is { } known && !states.Add(known)) Problems.Add(new(line, "zss.state", number));
                Next();
                while (_token != "]")
                {
                    Need(";");
                    if (Next() == "]") break;
                    Pair(head, ']');
                }
                if (_state < 0 && head.Items.Count > 0) Problems.Add(new(line, "zss.negative", number));
                head.End = _line;
                break;
            case "function":
                _isFunction = true;
                var name = Next();
                var block = new CnsBlock(line, false, null, _lines[line - 1].Trim(), []);
                Blocks.Add(block);
                if (name.Length == 0 || !IsName(name[0])) throw Wrong("name");
                if (!functions.Add(name)) Problems.Add(new(line, "zss.function", name));
                Next();
                Need("(");
                Names(")");
                Names("]");
                block.End = _line;
                break;
            default: throw Wrong("StateDef / Function");
        }
        EndLine();
        Body();
        if (_token is not ("" or "[")) throw Wrong("[");
    }

    private void Names(string end)
    {
        if (Next() == end) return;
        while (true)
        {
            if (_token.Length == 0 || !char.IsAsciiLetter(_token[0]) && _token[0] != '_') throw Wrong("name");
            _locals.Add(_token);
            if (Next() == end) return;
            Need(",");
            Next();
        }
    }

    /// <summary>名前: 値。_token は名前から始まり、値を止めた記号で終わる。</summary>
    private void Pair(CnsBlock block, char stop)
    {
        var (name, line) = (_token, _line);
        if (!IsName(name.Length > 0 ? name[0] : ' ')) throw Wrong("name");
        Next();
        Need(":");
        if (block.Item(name) is not null) Problems.Add(new(line, "zss.twice", name));
        var (value, _, _) = Sentence(stop);
        Locals(value, line);
        block.Items.Add(new(line, name, value));
        if (_token == "]") throw Wrong(";");
    }

    // ---- 本文 ----

    private CnsBlock Condition1(string text, int line, bool isOpen)
    {
        var block = new CnsBlock(line, false, _state, _lines[line - 1].Trim(), []);
        if (text.Length > 0) block.Items.Add(new(line, Condition, text));
        Locals(text, line);
        if (isOpen) Blocks.Add(block);
        else { block.End = _line; Blocks.Add(block); }
        return block;
    }

    private void Locals(string text, int line)
    {
        var inside = false;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '"') inside = !inside;
            if (inside || text[i] != '$') continue;
            var end = i + 1;
            while (end < text.Length && IsName(text[end])) end++;
            if (text[(i + 1)..end].ToLowerInvariant() is var name && !_locals.Contains(name)) Problems.Add(new(line, "zss.local", "$" + name));
            i = end - 1;
        }
    }

    /// <summary>文を、閉じるか次の見出しまで読む。</summary>
    private void Body()
    {
        while (true)
        {
            var line = _line;
            switch (_token)
            {
                case "" or "[" or "}" or "case": return;
                case "default": return;
                case "if" or "switch" or "for" or "while" or "ignorehitpause" or "persistent": Nested(); continue;
                case "break" or "continue":
                    if (_loops == 0) Problems.Add(new(line, "zss.loop", _token));
                    Next();
                    Need(";");
                    EndLine();
                    continue;
                case "call": Call(); EndLine(); continue;
                case "let":
                    Let();
                    Need(";");
                    EndLine();
                    continue;
            }
            var (name, from) = (_text[_tokenAt.._at], _tokenAt);
            if (IsName(name[0]) && !char.IsAsciiDigit(name[0]) && Next() == "{")
            {
                Controller(name, line);
                EndLine();
                continue;
            }
            // コントローラーでなければ、代入の式。
            _at = from;
            var (text, at, assigns) = Sentence();
            if (_token != ";") throw Wrong(";");
            if (!assigns || text[0] == '$') Problems.Add(new(at, "zss.unused", text));
            Condition1(text, at, isOpen: false);
            EndLine();
        }
    }

    private void Controller(string name, int line)
    {
        var block = new CnsBlock(line, false, _state, _lines[line - 1].Trim(), [new(line, "type", name)]);
        Blocks.Add(block);
        try
        {
            while (Next() != "}")
            {
                Pair(block, '}');
                if (_token == "}") break;
                Need(";");
            }
        }
        finally { block.End = _line; }
    }

    private void Let()
    {
        Names("=");
        if (Next() == "call") { Call(); return; }
        _at = _tokenAt;
        var (text, line, _) = Sentence();
        Condition1(text, line, isOpen: false);
    }

    private void Call()
    {
        Next();
        var (text, line, _) = Sentence();
        Need(";");
        Condition1(text, line, isOpen: false);
    }

    /// <returns>else まで含めた、最後の行。</returns>
    private int Nested()
    {
        var start = _line;
        while (_token is "ignorehitpause" or "persistent")
        {
            if (_token == "persistent")
            {
                if (_isFunction || _state < 0) Problems.Add(new(_line, "zss.persistent"));
                Next();
                Need("(");
                if (Next() == "-") Next();
                Next();
                Need(")");
            }
            Next();
        }
        var (kind, block) = (_token, (CnsBlock?)null);
        switch (kind)
        {
            case "{": block = Condition1("", start, isOpen: true); break;
            case "if" or "while" or "switch":
                var (text, line, _) = Sentence();
                block = Condition1(text, line, isOpen: true);
                break;
            case "for":
                var from = _at;
                // for i = 0; $i < 3; 1 と、for 0; 10; 1 の2通り。
                if (Next() is { Length: > 0 } first && (char.IsAsciiLetter(first[0]) || first[0] == '_')) { _at = from; Let(); }
                else { _at = from; var (begin, at, _) = Sentence(); Condition1(begin, at, isOpen: false); }
                Need(";");
                for (var i = 0; i < 2 && _token == ";"; i++) { var (next, at, _) = Sentence(); block = Condition1(next, at, isOpen: true); }
                break;
            default: throw Wrong("if / switch / for / while / {");
        }
        Need("{");
        _depth++;
        if (kind is "for" or "while") _loops++;
        Next();
        if (kind == "switch") Cases(); else Body();
        if (kind is "for" or "while") _loops--;
        _depth--;
        Need("}");
        block!.End = _line;
        var end = _line;
        Next();
        if (kind == "if" && _token == "else") { Next(); return block.End = Nested(); }
        if (_depth == 0 && _token.Length > 0 && _line == end) throw Wrong("\u21B5");
        return end;
    }

    /// <summary>CNSで書かれた定型文を、ZSSの形にする。すでにZSSなら、そのまま返す。</summary>
    public static string FromCns(string text)
    {
        var lines = CharacterFiles.Split(text.TrimEnd());
        if (lines.Any(l => CharacterFiles.Code(l).Contains('{'))) return text;
        var (result, notes, items) = (new StringBuilder(), new List<string>(), new List<(string Key, string Value)>());
        string? head = null;
        foreach (var line in lines.Append("[end]"))
        {
            var code = CharacterFiles.Code(line).Trim();
            if (CharacterFiles.Code(line).Length is var cut && cut < line.Length) notes.Add("#" + line[cut..].TrimStart(';'));
            if (code.StartsWith('['))
            {
                // 次の見出しのすぐ上の注釈は、次のものの説明なので後ろに回す。
                Write();
                head = code;
            }
            else if (code.IndexOf('=') is > 0 and var at) items.Add((code[..at].Trim(), code[(at + 1)..].Trim()));
            else if (code.Length == 0 && line.Trim().Length == 0 && head is null) Notes("");
        }
        return result.ToString();

        void Notes(string tab) { foreach (var n in notes) result.Append(tab).Append(n).Append('\n'); notes.Clear(); }

        void Write()
        {
            Notes("");
            if (head is null) return;
            string? Take(string key) => items.Find(i => i.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Value;
            string Join(IEnumerable<(string Key, string Value)> pairs) => string.Concat(pairs.Select(i => $"{i.Key}: {i.Value}; ")).TrimEnd();
            // ZSSの項目の名前には、かっこを使えない。var(1) = 2 は v と value に分ける。
            for (var i = items.Count - 1; i >= 0; i--)
                if (Regex.Match(items[i].Key, @"^(sys)?(f)?var\s*\((.+)\)$|^map\s*\((.+)\)$", RegexOptions.IgnoreCase) is { Success: true } m)
                {
                    (string, string)[] both = m.Groups[4].Success ? [("map", $"\"{m.Groups[4].Value.Trim()}\""), ("value", items[i].Value)] : [($"{m.Groups[1].Value}{m.Groups[2].Value}v".ToLowerInvariant(), m.Groups[3].Value.Trim()), ("value", items[i].Value)];
                    items.RemoveAt(i);
                    items.InsertRange(i, both);
                }
            var parts = head.Trim('[', ']').Split(',', 2);
            if (parts[0].TrimStart().StartsWith("statedef", StringComparison.OrdinalIgnoreCase)) result.Append($"[StateDef {parts[0].Trim()[8..].Trim()}{(items.Count > 0 ? "; " : "")}{Join(items)}]{(parts.Length > 1 ? " # " + parts[1].Trim() : "")}\n");
            else if (Take("type") is { } type)
            {
                var when = items.Where(i => i.Key.StartsWith("trigger", StringComparison.OrdinalIgnoreCase)).GroupBy(i => i.Key.ToLowerInvariant()).ToList();
                string And(IEnumerable<string> all, bool inside) => string.Join(" && ", all.Select(v => inside && (v.Contains("||") || v.Contains(":=")) ? $"({v})" : v));
                var any = when.Where(g => g.Key != "triggerall").Select(g => And(g.Select(i => i.Value), g.Count() > 1)).ToList();
                var every = when.Find(g => g.Key == "triggerall")?.Select(i => i.Value) ?? [];
                if (any.Count > 0) every = every.Append(any.Count == 1 ? any[0] : string.Join(" || ", any.Select(a => $"({a})")));
                var condition = every.ToList() switch { [] => "1", [var one] => one, var all => And(all, true) };
                // 1 は毎回という意味で、書かない時と同じ。
                var often = Take("persistent") is { } p && p != "1" ? $"persistent({p}) " : "";
                var rest = items.Where(i => i.Key.ToLowerInvariant() is not ("type" or "persistent" or "ignorehitpause") && !i.Key.StartsWith("trigger", StringComparison.OrdinalIgnoreCase));
                result.Append($"{(Take("ignorehitpause") is not (null or "0") ? "ignoreHitPause " : "")}{often}if {condition} {{\n\t{type}{{{Join(rest).TrimEnd(';')}}}\n}}\n");
            }
            items.Clear();
        }
    }

    private void Cases()
    {
        if (_token is not ("case" or "default")) throw Wrong("case / default");
        while (_token is "case" or "default")
        {
            if (_token == "default") Next();
            else do { var (text, line, _) = Sentence(); Condition1(text, line, isOpen: false); } while (_token == ";");
            Need(":");
            Next();
            Body();
        }
    }
}
