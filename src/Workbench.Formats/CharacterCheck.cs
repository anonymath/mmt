using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Workbench.Formats;

/// <summary>見つけた書き方。文は画面側で、Rule ごとに作る。</summary>
/// <param name="Line">そのファイルにないこと自体が問題の時は null。</param>
/// <param name="CanCrash">落ちる、または固まる原因になる。落ちた場所をたどれない時の候補に使う。</param>
public sealed record Finding(string File, int? Line, string Rule, bool CanCrash, params object[] Values);

/// <summary>
/// 既知の不具合一覧にある書き方と、対象のエンジンで使えない書き方を探す。落ちる書き方は、WinMUGEN と 1.1b1 で実測したもの (m0/records/survey.json、survey11.json)。
/// 正常に動くキャラにも多いため、見つかっただけでは間違いと言えない (ERROR_CHECK.md)。
/// </summary>
public sealed partial class CharacterCheck
{
    private static readonly Dictionary<string, string[]> Needed = Need();
    private static readonly HashSet<string> VarControllers = ["varset", "varadd", "parentvarset", "parentvaradd"];

    /// <summary>省略した項目の値を決めるために読み直される項目 → 一緒に書けば落ちなくなる項目。空は防ぐ項目なし。</summary>
    private static readonly Dictionary<string, string[]> HitCover = new()
    {
        ["damage"] = ["getpower", "givepower"], ["pausetime"] = ["guard.pausetime"], ["ground.slidetime"] = ["guard.slidetime"], ["guard.slidetime"] = ["guard.ctrltime"],
        ["ground.hittime"] = ["guard.hittime"], ["guard.ctrltime"] = ["airguard.ctrltime"], ["ground.velocity"] = ["guard.velocity"], ["guard.velocity"] = ["ground.cornerpush.veloff"],
        ["air.velocity"] = ["airguard.velocity", "down.velocity"], ["ground.cornerpush.veloff"] = ["air.cornerpush.veloff", "down.cornerpush.veloff", "guard.cornerpush.veloff"],
        ["guard.cornerpush.veloff"] = ["airguard.cornerpush.veloff"], ["fall"] = [],
    };
    private static readonly Dictionary<string, Dictionary<string, string[]>> Rereads = new()
    {
        ["hitdef"] = HitCover, ["reversaldef"] = HitCover,
        ["projectile"] = new(HitCover) { ["projhitanim"] = ["projremanim"], ["projremanim"] = ["projcancelanim"] },
        ["width"] = new() { ["value"] = [] },
    };

    private readonly CharacterFiles _files;
    private readonly List<Finding> _found = [];
    private readonly Dictionary<int, (string File, int Line)> _states = [];
    private readonly Dictionary<int, (int Line, int Pictures)> _anims = [];
    private readonly long _deadline;

    private readonly Words _words;
    /// <summary>_isMugen は WinMUGEN と 1.1。</summary>
    private readonly bool _isOld, _isMugen, _isIkemen;
    /// <summary>このエンジンにはないが、ほかのエンジンにはあるトリガー。</summary>
    private readonly HashSet<string> _foreign;
    private readonly Version _version;

    private CharacterCheck(CharacterFiles files, TimeSpan limit, EngineKind engine)
    {
        (_files, _deadline, _words) = (files, Stopwatch.GetTimestamp() + (long)(limit.TotalSeconds * Stopwatch.Frequency), Words.For(engine));
        (_isOld, _isMugen, _isIkemen) = (engine == EngineKind.WinMugen, engine != EngineKind.Ikemen, engine == EngineKind.Ikemen);
        _foreign = new(Enum.GetValues<EngineKind>().SelectMany(k => Words.For(k).Triggers.Keys).Where(t => !_words.Triggers.ContainsKey(t)), StringComparer.OrdinalIgnoreCase);
        // 1.0 より前は日付 (04,14,2002) で書く。
        _version = files.Items.GetValueOrDefault("mugenversion") is { } item && NewVersion().Match(item.Value) is { Success: true } m ? new(1, m.Groups[1].Value[0] - '0') : new(0, 0);
    }

    /// <param name="limit">大きなキャラで長くかかる時は、ここで打ち切り、それまでに見つけたものを返す。</param>
    public static List<Finding> Run(CharacterFiles files, TimeSpan limit, EngineKind engine)
    {
        var check = new CharacterCheck(files, limit, engine);
        check.Def();
        check.Air();
        foreach (var name in files.StateFiles().Where(f => files.Find(f) is not null))
            if (!ScriptFile.Is(name)) check.States(name);
            else if (engine == EngineKind.Ikemen) check.Script(name);
        return check._found;
    }

    private bool TimeIsUp => Stopwatch.GetTimestamp() > _deadline;

    private void Add(string file, int? line, string rule, bool canCrash, params object[] values) => _found.Add(new(file, line, rule, canCrash, values));

    /// <summary>ZSSは、1つでも間違いがあるとキャラを読み込めない。</summary>
    private void Script(string file)
    {
        // 負のステートの見出しの項目は、v1.0.0 では読み飛ばされ、その後のソースではエラーになる (本体で確認)。
        foreach (var p in _files.ScriptProblems(file)) Add(file, p.Line, p.Rule, p.Rule != "zss.negative", p.Values);
        foreach (var block in _files.Blocks(file))
        {
            if (TimeIsUp) return;
            if (block.Header.StartsWith("[statedef", StringComparison.OrdinalIgnoreCase)) 
            {
                MissingAnim(file, block.Item("anim"));
                if (block.State is not < 0) foreach (var i in block.Items.Where(i => !_words.StatedefKeys.ContainsKey(i.Key))) Add(file, i.Line, "zss.key", true, "StateDef", i.Key);
                continue;
            }
            foreach (var i in block.Items.Where(i => i.Key == "trigger1"))
                foreach (var m in Name().Matches(i.Value).Where(m => m.Groups["name"].Success && !_words.Triggers.ContainsKey(m.Value) && !_words.Triggers.ContainsKey(m.Value[..^1]) && !_foreign.Contains(m.Value) && !Compared().IsMatch(i.Value[..m.Index]) && Compares().IsMatch(i.Value[(m.Index + m.Length)..])))
                    Add(file, i.Line, "zss.name", true, m.Value);
            try
            {
                if (block.Value("type")?.ToLowerInvariant() is { } type) Controller(file, block, block.State ?? 0, type, [], []);
                else Triggers(file, block);
            }
            catch (RegexMatchTimeoutException) { } // 極端に長い式。1つだけ見送る
            if (block.Value("type") is not { } name || !_words.Controllers.TryGetValue(name, out var word)) continue;
            foreach (var i in block.Items.Where(i => i.Key != "type" && !word.Keys.Contains(i.Key, StringComparer.OrdinalIgnoreCase) && !_words.Unsure.Contains(i.Key) && !FreeKey().IsMatch(i.Key))) Add(file, i.Line, "zss.key", true, name, i.Key);
            foreach (var i in block.Items.Where(i => i.Key.EndsWith("alpha", StringComparison.OrdinalIgnoreCase)))
                if (i.Key[..^5] + "trans" is var trans && word.Keys.Contains(trans, StringComparer.OrdinalIgnoreCase) && block.Item(trans) is null) Add(file, i.Line, "need", true, name, trans);
        }
    }

    private void Def()
    {
        var def = _files.DefName;
        foreach (var section in new[] { "Info", "Files" })
            if (!_files.Lines(def).Any(l => l.TrimStart().StartsWith($"[{section}]", StringComparison.OrdinalIgnoreCase))) Add(def, null, "def.missing", false, $"[{section}]");
        if (_isOld) foreach (var key in new[] { "name", "displayname" })
            if (_files.Items.TryGetValue(key, out var item) && !(item.Value.Length > 1 && item.Value[0] == '"' && item.Value.IndexOf('"', 1) > 0)) Add(def, item.Line, "def.quote", false, key);
        if (!_files.Items.ContainsKey("name")) Add(def, null, "def.missing", false, "name");
        if (_isOld) foreach (var key in new[] { "versiondate", "mugenversion", "pal.defaults" })
            if (_files.Items.TryGetValue(key, out var item) && !(item.Value.Length > 0 && char.IsAsciiDigit(item.Value[0]))) Add(def, item.Line, "def.number", false, key);
        string[] required = _isIkemen ? [] : ["cmd", "cns", "st", "sprite", "anim"];
        foreach (var key in required.Concat(["stcommon", "sound"]).Concat(Enumerable.Range(0, 10).Select(i => $"st{i}")).Concat(Enumerable.Range(1, 12).Select(i => $"pal{i}")))
        {
            if (_files.Named(key) is not { } name)
            {
                if (required.Contains(key)) Add(def, _files.Items.GetValueOrDefault(key)?.Line, "def.missing", false, key);
            }
            else if (_isIkemen && _files.Find(name + ".zss") is not null) { } // 名前に .zss を足したファイルも読まれる
            else if (!_isIkemen && CharacterFiles.StateKeys.Contains(key) && ScriptFile.Is(name)) Add(def, _files.Items[key].Line, "zss", false, name, _words.EngineName);
            else if (_isOld && key == "sprite" && _files.Find(name) is { } sprites && IsNewSprites(sprites)) Add(def, _files.Items[key].Line, "sff.new", false, name);
            else if (_files.Find(name) is null) Add(def, _files.Items[key].Line, "file.missing", false, name);
            else if (CharacterFiles.StateKeys.Contains(key) && !ScriptFile.Is(name) && !_files.HasStates(name)) Add(def, _files.Items[key].Line, "file.empty", false, name);
        }
    }

    private static bool IsNewSprites(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            Span<byte> head = stackalloc byte[16];
            return file.ReadAtLeast(head, 16, false) == 16 && head[15] == 2;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    private void Air()
    {
        if (_files.Named("anim") is not { } name) return;
        var lines = _files.Lines(name);
        int? current = null;
        for (var i = 0; i < lines.Length; i++)
        {
            if (ActionHead().Match(lines[i]) is { Success: true } m && int.TryParse(m.Groups[1].Value, out var number)) _anims.TryAdd((current = number).Value, (i + 1, 0));
            else if (current is { } anim && Picture().IsMatch(lines[i])) _anims[anim] = (_anims[anim].Line, _anims[anim].Pictures + 1);
        }
        if (_isOld) foreach (var (anim, (line, pictures)) in _anims) if (pictures == 0) Add(name, line, "air.empty", false, anim);
    }

    private void States(string file)
    {
        var lines = _files.Lines(file);
        for (var i = 0; _isMugen && i < lines.Length; i++)
        {
            if (lines[i].Length < 32) continue; // 長さの点検だけなので、短い行は見ない
            var s = CharacterFiles.Code(lines[i]).TrimEnd();
            var size = Bytes(s);
            if (_isOld && size > 255 && s.Contains('=')) Add(file, i + 1, "line.long", false, size);
            if (size > 64 && s.TrimStart().StartsWith("[statedef", StringComparison.OrdinalIgnoreCase) && Bytes(s.Trim()) is > 64 and var length) Add(file, i + 1, "head.long", true, length);
        }
        if (file.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase))
        {
            var names = lines.Select(l => CommandName().Match(l)).Where(m => m.Success).Select(m => Space().Replace(m.Groups[1].Value, "")).Distinct().Count();
            if (_isMugen && names > 126) Add(file, null, "cmd.many", true, names);
        }
        var counts = new Dictionary<int, int>();
        var starts = new Dictionary<int, int>();
        var destroyed = new Dictionary<int, int>();
        foreach (var block in _files.Blocks(file))
        {
            if (TimeIsUp) return;
            if (block.State is not { } state) continue;
            if (block.IsStatedef)
            {
                Statedef(file, block, state);
                (counts[state], starts[state]) = (0, block.Line);
                destroyed.Remove(state);
                continue;
            }
            if (block.Value("type")?.ToLowerInvariant() is not { } type) continue;
            counts[state] = counts.GetValueOrDefault(state) + 1;
            if (_isMugen && counts[state] == 513 && state >= 0) Add(file, starts.GetValueOrDefault(state, block.Line), "state.many", true, state);
            try { Controller(file, block, state, type, lines, destroyed); }
            catch (RegexMatchTimeoutException) { } // 極端に長い式。1つだけ見送る
        }
    }

    private void Statedef(string file, CnsBlock block, int state)
    {
        // IKEMENのキャラは、負の番号のステートを複数のファイルに書ける。
        if (state < 0 && _isIkemen && _files.Items.ContainsKey("ikemenversion")) { }
        else if (_states.TryGetValue(state, out var first)) Add(file, block.Line, "state.dup", false, state, first.File, first.Line);
        else _states[state] = (file, block.Line);
        if (_isMugen && state == 52 && Is(block.Value("physics"), "A")) Add(file, block.Item("physics")!.Line, "state.52", true);
        if (_isOld && state == 140 && Is(block.Value("type"), "L")) Add(file, block.Item("type")!.Line, "state.140", true);
        MissingAnim(file, block.Item("anim"));
    }

    private void MissingAnim(string file, CnsItem? item)
    {
        if (item is not null && _anims.Count > 0 && item.Value.All(char.IsAsciiDigit) && int.TryParse(item.Value, out var anim) && !_anims.ContainsKey(anim)) Add(file, item.Line, "anim.missing", false, anim);
    }

    private void Controller(string file, CnsBlock block, int state, string type, string[] lines, Dictionary<int, int> destroyed)
    {
        var triggers = string.Join(' ', block.Items.Where(i => i.Key.StartsWith("trigger")).Select(i => i.Value));
        if (!_words.Controllers.TryGetValue(type, out var word))
        {
            if (Words.Having(w => w.Controllers.ContainsKey(type)) is { Length: > 0 } engines) Other(file, block.Item("type")!.Line, block.Value("type")!, engines);
            else Add(file, block.Item("type")!.Line, "type.unknown", false, block.Value("type")!);
        }
        else Keys(file, block, type, word);
        Since(file, block.Item("type")!.Line, block.Value("type")!);
        Triggers(file, block);
        if (_isIkemen)
        {
            foreach (var any in _words.Musts.GetValueOrDefault(type)?.Select(m => m.Split('/')) ?? [])
                if (!any.Any(k => block.Item(k) is not null)) Add(file, block.Line, "need", false, block.Value("type")!, string.Join(" / ", any));
        }
        else
        if (Needed.TryGetValue(type, out var needed) && !needed.Any(k => block.Item(k) is not null))
            Add(file, block.Line, needed is ["attr"] ? "need.attr" : "need", _isMugen && needed is not ["attr"], block.Value("type")!, string.Join(" / ", needed));
        if (VarControllers.Contains(type)) Variables(file, block, lines);
        if (type.EndsWith("toclipboard") && block.Item("text") is { } text) Clipboard(file, block, text);
        if (type == "changeanim") MissingAnim(file, block.Item("value"));
        if (type is "changestate" or "selfstate") MissingAnim(file, block.Item("anim"));
        if (_isIkemen) return;
        if (_isOld && type == "destroyself") destroyed[state] = block.Line;
        if (type is "helper" or "explod" && destroyed.TryGetValue(state, out var gone) && !triggers.Contains("playeridexist", StringComparison.OrdinalIgnoreCase)) Add(file, block.Line, "gone", true, block.Value("type")!, gone);
        if (type.StartsWith("target") && type != "targetdrop" && !OneTarget().IsMatch(triggers))
            foreach (var i in block.Items.Where(i => !i.Key.StartsWith("trigger") && i.Key != "type" && TargetRedirect().IsMatch(i.Value))) Add(file, i.Line, "target", true);
        if (Rereads.TryGetValue(type, out var rereads))
            foreach (var (key, cover) in rereads)
                if (block.Item(key) is { } item && Redirect().Matches(item.Value).Any(m => !m.Groups[1].Value.Trim().All(char.IsAsciiDigit)) && (cover.Length == 0 || !cover.All(c => block.Item(c) is not null)))
                    Add(file, item.Line, cover.Length == 0 ? "redirect.fixed" : "redirect", true, key, string.Join(", ", cover));
        if (_isOld && block.Item("snap") is { } snap && !Constants().IsMatch(snap.Value)) Add(file, snap.Line, "snap", false);
        foreach (var i in block.Items)
        {
            if (TeamMode().IsMatch(i.Value)) Add(file, i.Line, "team", true);
            if (_isOld && ElemZero().IsMatch(i.Value)) Add(file, i.Line, "elem", true);
            if ((i.Key.StartsWith("trigger") || i.Key.StartsWith("params") || i.Key.StartsWith("value")) && i.Value.Contains("proj", StringComparison.OrdinalIgnoreCase)
                && ProjTrigger().Matches(i.Value).Any(m => !Comparison().IsMatch(i.Value[(m.Index + m.Length)..]))) Add(file, i.Line, "proj", true);
            if (i.Key != "text" && i.Value.Contains('%') && FloatMod().IsMatch(i.Value)) Add(file, i.Line, "mod", true);
        }
    }

    private void Other(string file, int line, string name, string engines) => Add(file, line, "other", false, name, _words.EngineName, engines);

    /// <summary>1.1 は、DEFの mugenversion より新しい名前があると、キャラを読み込まない。</summary>
    private void Since(string file, int line, string name)
    {
        if (_words.Since.TryGetValue(name, out var since) && _version < since) Add(file, line, "version", true, name, since);
    }

    /// <summary>このエンジンでは読まれない項目と、使えない値。</summary>
    private void Keys(string file, CnsBlock block, string type, Word word)
    {
        foreach (var i in block.Items)
        {
            if (i.Key.StartsWith("trigger") || _words.CommonKeys.ContainsKey(i.Key)) continue;
            if (!word.Keys.Contains(i.Key, StringComparer.OrdinalIgnoreCase) && !_words.Unsure.Contains(i.Key)
                && Words.Having(w => w.Controllers.TryGetValue(type, out var other) && other.Keys.Contains(i.Key, StringComparer.OrdinalIgnoreCase)) is { Length: > 0 } engines)
                Add(file, i.Line, "other.key", false, block.Value("type")!, i.Key, _words.EngineName, engines);
            if (i.Key.StartsWith("flag") && type == "assertspecial") Value(file, i.Line, "flag", i.Value, i.Value);
        }
    }

    private void Value(string file, int line, string list, string value, string shown)
    {
        bool Has(Words w) => w.Values.TryGetValue(list, out var values) && values.Contains(value, StringComparer.OrdinalIgnoreCase);
        if (!Has(_words) && !_words.Unsure.Contains(value) && Words.Having(Has) is { Length: > 0 } engines) Other(file, line, shown, engines);
    }

    private void Triggers(string file, CnsBlock block)
    {
        foreach (var i in block.Items)
        {
            // 決まった値を書く項目と、文字や名前を書く項目には、トリガーは出てこない。
            if (i.Key is "type" or "text" or "name" or "attr" or "path" || !i.Key.StartsWith("trigger") && _words.Values.ContainsKey(i.Key)) continue;
            foreach (Match m in Name().Matches(i.Value))
            {
                if (m.Groups["list"].Success) Value(file, i.Line, m.Groups["list"].Value, m.Groups["value"].Value, m.Value.TrimEnd() + ")");
                else if (!m.Groups["name"].Success) continue;
                else if (_foreign.Contains(m.Value)) Other(file, i.Line, m.Value, Words.Having(w => w.Triggers.ContainsKey(m.Value)));
                else Since(file, i.Line, m.Value);
            }
        }
    }

    private void Variables(string file, CnsBlock block, string[] lines)
    {
        for (var line = block.Line; line < block.LastLine; line++)
            if (_isMugen && CapitalVar().IsMatch(lines[line])) { Add(file, line + 1, "var.case", true); break; }
        if (!block.Items.Any(i => i.Key == "value" || VarKey().IsMatch(i.Key))) Add(file, block.Line, "need", _isMugen, block.Value("type")!, "value");
        else if (block.Item("value") is not null && block.Item("v") is null && block.Item("fv") is null && !(_isIkemen && (block.Item("sysv") ?? block.Item("sysfv")) is not null)) Add(file, block.Line, "need.v", false, block.Value("type")!);
    }

    private void Clipboard(string file, CnsBlock block, CnsItem text)
    {
        var s = text.Value;
        var writes = WriteFormat().IsMatch(s);
        if (_isOld && writes) Add(file, text.Line, "mem", true);
        else if (_isOld && StringFormat().IsMatch(s)) Add(file, text.Line, "fmt.s", true);
        if (_isOld && WideFormat().IsMatch(s)) Add(file, text.Line, "fmt.wide", true);
        if (_isOld && BadClose().IsMatch(s)) Add(file, text.Line, "fmt.close", true);
        if (_isMugen && !_isOld && BadFormat().Match(s.Replace("%%", "")) is { Success: true } bad) Add(file, text.Line, "fmt.bad", true, bad.Value);
        var wanted = Format().Count(s.Replace("%%", ""));
        var given = block.Value("params") is not { } p ? 0 : Redirect().IsMatch(p) ? int.MaxValue : Comma().Count(p) + 1;
        if (_isMugen && !_isOld && wanted > 6) Add(file, text.Line, "fmt.many", true, wanted, 6);
        if (wanted > given) Add(file, text.Line, "fmt.few", _isMugen, wanted, given);
    }

    private static bool Is(string? value, string expected) => string.Equals(value, expected, StringComparison.OrdinalIgnoreCase);
    private static int Bytes(string s) => Encoding.GetEncoding(TextFile.Usual).GetByteCount(s);

    private static Dictionary<string, string[]> Need()
    {
        var need = new Dictionary<string, string[]>
        {
            ["appendtoclipboard"] = ["text"], ["displaytoclipboard"] = ["text"], ["assertspecial"] = ["flag"], ["hitby"] = ["value", "value2"], ["nothitby"] = ["value", "value2"],
            ["reversaldef"] = ["reversal.attr"], ["sndpan"] = ["channel"], ["stopsnd"] = ["channel"], ["tagin"] = ["stateno"], ["varrandom"] = ["v"], ["varrangeset"] = ["value", "fvalue"],
            ["width"] = ["edge", "player", "value"], ["hitdef"] = ["attr"], ["projectile"] = ["attr"], ["hitoverride"] = ["attr"],
        };
        foreach (var type in "attackdist attackmulset changeanim changeanim2 changestate ctrlset defencemulset hitadd lifeadd lifeset playerpush playsnd poweradd powerset selfstate targetlifeadd targetpoweradd targetstate".Split(' ')) need[type] = ["value"];
        return need;
    }

    private const RegexOptions Any = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const int LimitMs = 200;
    // Dialogue の text1 と speaker1、Helper の map.名前、シェーダーの param0。数や名前は決まっていない。
    [GeneratedRegex(@"^(map\..+|(text|speaker|flag|(\w+\.)?param)\d+)$", Any)] private static partial Regex FreeKey();
    [GeneratedRegex(@"^\s*\[\s*begin action\s+(-?\d+)", Any)] private static partial Regex ActionHead();
    // stateType = S のように、比べる相手として書く決まった値。
    [GeneratedRegex(@"(=|,|\bcall|\bmap\s*\(|\w\s)\s*$", Any)] private static partial Regex Compared();
    // shortcut: 比較かかっこが続く名前だけを見る。単独の名前も見るのは、本体の全部の書き方が辞書にそろった時。
    [GeneratedRegex(@"^\s*([=<>]|!=|\()")] private static partial Regex Compares();
    [GeneratedRegex(@"^\s*-?\d+\s*,")] private static partial Regex Picture();
    [GeneratedRegex(@"^\s*name\s*=([^;]*)", Any)] private static partial Regex CommandName();
    [GeneratedRegex(@"\s")] private static partial Regex Space();
    [GeneratedRegex(@"^1\.(\d)")] private static partial Regex NewVersion();
    // 文字列の中と、Const(size.head.pos.x) のような値の名前は、トリガーとして数えない。
    [GeneratedRegex(@"""[^""]*""?|\$\w+|\b(?<list>const|gethitvar|stagevar)\s*\(\s*(?<value>[\w.]+)\s*|[\w]*\.[\w.]+|(?<name>\b[a-z_]\w*)", Any)] private static partial Regex Name();
    [GeneratedRegex(@"\b(?:enemy|enemynear|target|playerid|helper|partner)\s*\(((?:[^()]|\([^()]*\))*)\)\s*,", Any, LimitMs)] private static partial Regex Redirect();
    [GeneratedRegex(@"\btarget\s*(\([^)]*\))?\s*,", Any, LimitMs)] private static partial Regex TargetRedirect();
    [GeneratedRegex(@"numtarget\s*(\([^)]*\))?\s*=\s*1\b", Any, LimitMs)] private static partial Regex OneTarget();
    [GeneratedRegex(@"^[-+\s\d.,]*$")] private static partial Regex Constants();
    [GeneratedRegex(@"teammode\s*!?=\s*(single|simul|turns)[&|^!=<>+*/-]", Any)] private static partial Regex TeamMode();
    [GeneratedRegex(@"animelemtime\s*\(\s*0\s*\)", Any)] private static partial Regex ElemZero();
    [GeneratedRegex(@"\bproj(?:contact|hit|guarded)\d*\b(?:\s*\((?:[^()]|\([^()]*\))*\))?", Any, LimitMs)] private static partial Regex ProjTrigger();
    [GeneratedRegex(@"^\s*(!?=|[<>])")] private static partial Regex Comparison();
    [GeneratedRegex(@"(\d\.\d*|\bfvar\s*\(\s*\d+\s*\))\s*%|%\s*(\d+\.\d|fvar\s*\()", Any)] private static partial Regex FloatMod();
    [GeneratedRegex(@"^(?:Var|Fvar|FVar|VAR|FVAR)\s*\(")] private static partial Regex CapitalVar();
    [GeneratedRegex(@"^(sys)?f?var\s*\(")] private static partial Regex VarKey();
    [GeneratedRegex(@"%[-+ #0-9.*]*[hlL]*[sS]")] private static partial Regex StringFormat();
    // 1.1 が受け付けるのは %d %i %e %f %g だけ。記号は数字の前に、# + - だけ。
    [GeneratedRegex(@"%(?![-+#]*\d*(\.\d*)?[dieEfFgG])[^""]{0,3}")] private static partial Regex BadFormat();
    [GeneratedRegex(@"%[hlL]*n")] private static partial Regex WriteFormat();
    [GeneratedRegex(@"%[-+ #]*\d{3,}|\.\d{3,}")] private static partial Regex WideFormat();
    [GeneratedRegex(@"\\\\""\s*$")] private static partial Regex BadClose();
    [GeneratedRegex(@"%[^%]")] private static partial Regex Format();
    [GeneratedRegex(@",(?![^()]*\))")] private static partial Regex Comma();
}
