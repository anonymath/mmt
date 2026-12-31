using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Workbench.Formats;

/// <summary>見つけた書き方。文は画面側で、Rule ごとに作る。</summary>
/// <param name="Line">そのファイルにないこと自体が問題の時は null。</param>
/// <param name="CanCrash">落ちる、または固まる原因になる。落ちた場所をたどれない時の候補に使う。</param>
public sealed record Finding(string File, int? Line, string Rule, bool CanCrash, params object[] Values);

/// <summary>
/// 既知の不具合一覧にある書き方を探す。正常に動くキャラにも多いため、見つかっただけでは間違いと言えない (ERROR_CHECK.md)。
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

    private CharacterCheck(CharacterFiles files, TimeSpan limit) => (_files, _deadline) = (files, Stopwatch.GetTimestamp() + (long)(limit.TotalSeconds * Stopwatch.Frequency));

    /// <param name="limit">大きなキャラで長くかかる時は、ここで打ち切り、それまでに見つけたものを返す。</param>
    public static List<Finding> Run(CharacterFiles files, TimeSpan limit)
    {
        var check = new CharacterCheck(files, limit);
        check.Def();
        check.Air();
        foreach (var name in files.StateFiles().Where(f => files.Find(f) is not null)) check.States(name);
        return check._found;
    }

    private bool TimeIsUp => Stopwatch.GetTimestamp() > _deadline;

    private void Add(string file, int? line, string rule, bool canCrash, params object[] values) => _found.Add(new(file, line, rule, canCrash, values));

    private void Def()
    {
        var def = _files.DefName;
        foreach (var section in new[] { "Info", "Files" })
            if (!_files.Lines(def).Any(l => l.TrimStart().StartsWith($"[{section}]", StringComparison.OrdinalIgnoreCase))) Add(def, null, "def.missing", false, $"[{section}]");
        foreach (var key in new[] { "name", "displayname" })
            if (_files.Items.TryGetValue(key, out var item) && !(item.Value.Length > 1 && item.Value[0] == '"' && item.Value.IndexOf('"', 1) > 0)) Add(def, item.Line, "def.quote", false, key);
        if (!_files.Items.ContainsKey("name")) Add(def, null, "def.missing", false, "name");
        foreach (var key in new[] { "versiondate", "mugenversion", "pal.defaults" })
            if (_files.Items.TryGetValue(key, out var item) && !(item.Value.Length > 0 && char.IsAsciiDigit(item.Value[0]))) Add(def, item.Line, "def.number", false, key);
        string[] required = ["cmd", "cns", "st", "sprite", "anim"];
        foreach (var key in required.Concat(["stcommon", "sound"]).Concat(Enumerable.Range(0, 10).Select(i => $"st{i}")).Concat(Enumerable.Range(1, 12).Select(i => $"pal{i}")))
        {
            if (_files.Named(key) is not { } name)
            {
                if (required.Contains(key)) Add(def, _files.Items.GetValueOrDefault(key)?.Line, "def.missing", false, key);
            }
            else if (_files.Find(name) is null) Add(def, _files.Items[key].Line, "file.missing", false, name);
            else if (CharacterFiles.StateKeys.Contains(key) && !_files.HasStates(name)) Add(def, _files.Items[key].Line, "file.empty", false, name);
        }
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
        foreach (var (anim, (line, pictures)) in _anims) if (pictures == 0) Add(name, line, "air.empty", false, anim);
    }

    private void States(string file)
    {
        var lines = _files.Lines(file);
        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i].Length < 32) continue; // 長さの点検だけなので、短い行は見ない
            var s = CharacterFiles.Code(lines[i]).TrimEnd();
            var size = Bytes(s);
            if (size > 255 && s.Contains('=')) Add(file, i + 1, "line.long", false, size);
            if (size > 64 && s.TrimStart().StartsWith("[statedef", StringComparison.OrdinalIgnoreCase) && Bytes(s.Trim()) is > 64 and var length) Add(file, i + 1, "head.long", true, length);
        }
        if (file.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase))
        {
            var names = lines.Select(l => CommandName().Match(l)).Where(m => m.Success).Select(m => Space().Replace(m.Groups[1].Value, "")).Distinct().Count();
            if (names > 126) Add(file, null, "cmd.many", true, names);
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
            if (counts[state] == 513 && state >= 0) Add(file, starts.GetValueOrDefault(state, block.Line), "state.many", true, state);
            try { Controller(file, block, state, type, lines, destroyed); }
            catch (RegexMatchTimeoutException) { } // 極端に長い式。1つだけ見送る
        }
    }

    private void Statedef(string file, CnsBlock block, int state)
    {
        if (_states.TryGetValue(state, out var first)) Add(file, block.Line, "state.dup", false, state, first.File, first.Line);
        else _states[state] = (file, block.Line);
        if (state == 52 && Is(block.Value("physics"), "A")) Add(file, block.Item("physics")!.Line, "state.52", true);
        if (state == 140 && Is(block.Value("type"), "L")) Add(file, block.Item("type")!.Line, "state.140", true);
        MissingAnim(file, block.Item("anim"));
    }

    private void MissingAnim(string file, CnsItem? item)
    {
        if (item is not null && _anims.Count > 0 && item.Value.All(char.IsAsciiDigit) && int.TryParse(item.Value, out var anim) && !_anims.ContainsKey(anim)) Add(file, item.Line, "anim.missing", false, anim);
    }

    private void Controller(string file, CnsBlock block, int state, string type, string[] lines, Dictionary<int, int> destroyed)
    {
        var triggers = string.Join(' ', block.Items.Where(i => i.Key.StartsWith("trigger")).Select(i => i.Value));
        if (!Words.Controllers.ContainsKey(type)) Add(file, block.Item("type")!.Line, "type.unknown", false, block.Value("type")!);
        if (Needed.TryGetValue(type, out var needed) && !needed.Any(k => block.Item(k) is not null))
            Add(file, block.Line, needed is ["attr"] ? "need.attr" : "need", needed is not ["attr"], block.Value("type")!, string.Join(" / ", needed));
        if (VarControllers.Contains(type)) Variables(file, block, lines);
        if (type.EndsWith("toclipboard") && block.Item("text") is { } text) Clipboard(file, block, text);
        if (type == "destroyself") destroyed[state] = block.Line;
        if (type is "helper" or "explod" && destroyed.TryGetValue(state, out var gone) && !triggers.Contains("playeridexist", StringComparison.OrdinalIgnoreCase)) Add(file, block.Line, "gone", true, block.Value("type")!, gone);
        if (type.StartsWith("target") && type != "targetdrop" && !OneTarget().IsMatch(triggers))
            foreach (var i in block.Items.Where(i => !i.Key.StartsWith("trigger") && i.Key != "type" && TargetRedirect().IsMatch(i.Value))) Add(file, i.Line, "target", true);
        if (Rereads.TryGetValue(type, out var rereads))
            foreach (var (key, cover) in rereads)
                if (block.Item(key) is { } item && Redirect().Matches(item.Value).Any(m => !m.Groups[1].Value.Trim().All(char.IsAsciiDigit)) && (cover.Length == 0 || !cover.All(c => block.Item(c) is not null)))
                    Add(file, item.Line, cover.Length == 0 ? "redirect.fixed" : "redirect", true, key, string.Join(", ", cover));
        if (block.Item("snap") is { } snap && !Constants().IsMatch(snap.Value)) Add(file, snap.Line, "snap", false);
        if (type == "changeanim") MissingAnim(file, block.Item("value"));
        if (type is "changestate" or "selfstate") MissingAnim(file, block.Item("anim"));
        foreach (var i in block.Items)
        {
            if (TeamMode().IsMatch(i.Value)) Add(file, i.Line, "team", true);
            if (ElemZero().IsMatch(i.Value)) Add(file, i.Line, "elem", true);
            if ((i.Key.StartsWith("trigger") || i.Key.StartsWith("params") || i.Key.StartsWith("value")) && i.Value.Contains("proj", StringComparison.OrdinalIgnoreCase)
                && ProjTrigger().Matches(i.Value).Any(m => !Comparison().IsMatch(i.Value[(m.Index + m.Length)..]))) Add(file, i.Line, "proj", true);
            if (i.Key != "text" && i.Value.Contains('%') && FloatMod().IsMatch(i.Value)) Add(file, i.Line, "mod", true);
        }
    }

    private void Variables(string file, CnsBlock block, string[] lines)
    {
        for (var line = block.Line; line < block.LastLine; line++)
            if (CapitalVar().IsMatch(lines[line])) { Add(file, line + 1, "var.case", true); break; }
        if (!block.Items.Any(i => i.Key == "value" || VarKey().IsMatch(i.Key))) Add(file, block.Line, "need", true, block.Value("type")!, "value");
        else if (block.Item("value") is not null && block.Item("v") is null && block.Item("fv") is null) Add(file, block.Line, "need.v", false, block.Value("type")!);
    }

    private void Clipboard(string file, CnsBlock block, CnsItem text)
    {
        var s = text.Value;
        var writes = WriteFormat().IsMatch(s);
        if (writes) Add(file, text.Line, "mem", true);
        else if (StringFormat().IsMatch(s)) Add(file, text.Line, "fmt.s", true);
        if (WideFormat().IsMatch(s)) Add(file, text.Line, "fmt.wide", true);
        if (BadClose().IsMatch(s)) Add(file, text.Line, "fmt.close", true);
        var wanted = Format().Count(s.Replace("%%", ""));
        var given = block.Value("params") is not { } p ? 0 : Redirect().IsMatch(p) ? int.MaxValue : Comma().Count(p) + 1;
        if (wanted > given) Add(file, text.Line, "fmt.few", true, wanted, given);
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
    [GeneratedRegex(@"^\s*\[\s*begin action\s+(-?\d+)", Any)] private static partial Regex ActionHead();
    [GeneratedRegex(@"^\s*-?\d+\s*,")] private static partial Regex Picture();
    [GeneratedRegex(@"^\s*name\s*=([^;]*)", Any)] private static partial Regex CommandName();
    [GeneratedRegex(@"\s")] private static partial Regex Space();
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
    [GeneratedRegex(@"%[hlL]*n")] private static partial Regex WriteFormat();
    [GeneratedRegex(@"%[-+ #]*\d{3,}|\.\d{3,}")] private static partial Regex WideFormat();
    [GeneratedRegex(@"\\\\""\s*$")] private static partial Regex BadClose();
    [GeneratedRegex(@"%[^%]")] private static partial Regex Format();
    [GeneratedRegex(@",(?![^()]*\))")] private static partial Regex Comma();
}
