using System.Text.RegularExpressions;
using Workbench.Formats;

namespace Workbench.Debug;

/// <summary>ファイルの中の場所。</summary>
/// <param name="Path">実際のファイル。DEFに書かれたファイルが無い時などは null。</param>
/// <param name="Line">行が決まらない時は null。</param>
public sealed record SourceSite(string? Path, string File, int? Line, int? State = null, int? Index = null, string? Controller = null, string? Header = null);

/// <summary>理由。文は画面側で、Rule ごとに作る。</summary>
public sealed record Reason(string Rule, params object[] Values);

public sealed record Suspect(SourceSite Site, Reason Reason);

/// <summary>起きた異常と、推測した場所。</summary>
/// <param name="IsCertain">実行していた行、またはMUGENが示した行。偽なら、危険な書き方から挙げた候補。</param>
/// <param name="Site">見当もつかない時は null。</param>
/// <param name="Others">ほかの候補、または一緒に直すべき場所。</param>
/// <param name="Def">調べたキャラのDEF。</param>
public sealed record Diagnosis(ErrorCapture Capture, bool IsCertain, SourceSite? Site, Reason Reason, List<Suspect> Others, string? Def);

/// <summary>捕まえた異常を、キャラのファイルの行と理由に結び付ける。ファイルは読み取るだけ。</summary>
public sealed partial class Diagnoser(string engineFolder, IEnumerable<string>? expected = null)
{
    private readonly EngineKind _engine = Words.KindOf(Path.Combine(engineFolder, "mugen.exe"));
    private static readonly TimeSpan CheckLimit = TimeSpan.FromSeconds(6);
    private readonly Dictionary<string, (DateTime Stamp, CharacterFiles Files, Lazy<List<Finding>> Findings)> _characters = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _lock = new();

    public Diagnosis Diagnose(ErrorCapture capture)
    {
        lock (_lock)
        {
            // 直して保存したあとの試合で、古い内容を使わない。警告は続けて届くので、短い間だけ使い回す。
            foreach (var old in _characters.Where(c => DateTime.UtcNow - c.Value.Stamp > TimeSpan.FromSeconds(3)).Select(c => c.Key).ToArray()) _characters.Remove(old);
            return Known(capture) ?? Guess(capture);
        }
    }

    private Diagnosis? Known(ErrorCapture capture)
    {
        if (capture.Site is { } trail && Open(capture.Def) is { } own && own.Controller(trail.State, trail.Index) is { } at)
        {
            var site = At(own, at.File, at.Block, at.Block.Line);
            if (capture.Kind == ProblemKind.Warning) return new(capture, true, site, WarningReason(capture.Text), [], own.DefPath);
            if (FromCheck(own, at.File, at.Block, out var line) is { } found) return new(capture, true, site with { Line = line }, found, [], own.DefPath);
            // [Statedef] の書き方のせいで、その中のコントローラーがくり返される場合。
            if (capture.Kind == ProblemKind.Freeze && own.Statedef(trail.State) is { } def && FromCheck(own, def.File, def.Block, out line) is { } header)
                return new(capture, true, At(own, def.File, def.Block, line), header, [new(site, RunningReason(capture, at.Block))], own.DefPath);
            return new(capture, true, site, RunningReason(capture, at.Block), [], own.DefPath);
        }
        if (capture.Kind == ProblemKind.Warning)
        {
            var files = Open(capture.Def);
            var found = files is null ? [] : FromWarning(capture.Text, files);
            return new(capture, false, found.FirstOrDefault()?.Site, WarningReason(capture.Text), found.Count > 0 ? found[1..] : [], files?.DefPath);
        }
        foreach (var files in Suspects(capture))
        {
            var sites = FromText(capture.Text, files);
            if (sites.Count == 0 && capture.GameTime is null) sites = FromStrings(capture, files);
            if (sites.Count == 0) continue;
            var certain = sites.Count == 1 || sites[0].Reason.Rule is "loop" or "def.missing";
            return new(capture, certain, sites[0].Site, sites[0].Reason, sites[1..], files.DefPath);
        }
        return null;
    }

    /// <summary>足跡も文面の手がかりもない時。その時にいたステートにある危険な書き方から順に挙げる。</summary>
    private Diagnosis Guess(ErrorCapture capture)
    {
        var suspects = new List<(int Rank, Suspect Suspect)>();
        var last = capture.History.LastOrDefault();
        CharacterFiles? first = null;
        foreach (var files in Suspects(capture).Take(4))
        {
            first ??= files;
            var names = capture.Characters.Where(c => Same(Full(c.Def), files.DefPath)).Select(c => c.Name).ToHashSet();
            var states = last?.Entities.Where(e => names.Count == 0 || names.Contains(e.Name) || e.IsHelper).SelectMany(e => new[] { e.StateNo, e.PrevStateNo }).ToHashSet() ?? [];
            foreach (var f in Findings(files).Where(f => f.CanCrash || capture.GameTime is null))
            {
                var block = f.Line is { } line ? files.BlockAt(f.File, line) : null;
                var rank = block?.State is { } s ? states.Contains(s) ? 0 : s < 0 ? 1 : 2 : 3;
                suspects.Add((rank, new(block is null ? new(files.Find(f.File), f.File, f.Line) : At(files, f.File, block, f.Line), new(f.Rule, f.Values))));
            }
        }
        var ordered = suspects.OrderBy(s => s.Rank).Select(s => s.Suspect).ToList();
        return ordered.Count == 0
            ? new(capture, false, null, TextReason(capture.Text) ?? new("unknown"), [], first?.DefPath)
            : new(capture, false, ordered[0].Site, ordered[0].Reason, ordered[1..], first?.DefPath);
    }

    /// <summary>どのキャラのファイルを調べるか。確かな順。</summary>
    private IEnumerable<CharacterFiles> Suspects(ErrorCapture capture)
    {
        List<string> defs = [];
        if (capture.Def is { } own) defs.Add(own);
        if (LoadingDef().Match(capture.Text) is { Success: true } m) defs.Add(m.Groups[1].Value);
        // IKEMENの文面にはDEFではなく、読んでいたファイルの場所が出る。
        if (_engine == EngineKind.Ikemen && IkemenError().Match(capture.Text) is { Success: true } told && Path.GetDirectoryName(Full(told.Groups["file"].Value.Trim())) is { } folder && Directory.Exists(folder))
            defs.AddRange((expected ?? []).Concat(Directory.EnumerateFiles(folder, "*.def")).Where(d => Same(Path.GetDirectoryName(Full(d)) ?? "", folder)));
        defs.AddRange(capture.Strings.SelectMany(s => AnyDef().Matches(s)).Select(x => x.Value));
        // 無限ループの文面には、キャラの名前だけが書かれている。
        if (LoopText().Match(capture.Text) is { Success: true } loop) defs.AddRange(capture.Characters.Where(c => c.Name == loop.Groups[2].Value.Trim()).Select(c => c.Def));
        defs.AddRange(capture.Characters.Select(c => c.Def));
        if (capture.GameTime is null) defs.AddRange(expected ?? []);
        return defs.Select(Full).Distinct(StringComparer.OrdinalIgnoreCase).Select(Open).OfType<CharacterFiles>();
    }

    private string Full(string def)
    {
        try { return Path.GetFullPath(Path.Combine(engineFolder, def.Replace('/', '\\'))); }
        catch (ArgumentException) { return def; }
    }

    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    private CharacterFiles? Open(string? def)
    {
        if (def is null) return null;
        var path = Full(def);
        if (_characters.TryGetValue(path, out var known)) return known.Files;
        if (!File.Exists(path)) return null;
        var files = new CharacterFiles(path, Path.Combine(engineFolder, "data"));
        _characters[path] = (DateTime.UtcNow, files, new(() => CharacterCheck.Run(files, CheckLimit, _engine)));
        return files;
    }

    private List<Finding> Findings(CharacterFiles files) => _characters[files.DefPath].Findings.Value;

    private static SourceSite At(CharacterFiles files, string name, CnsBlock block, int? line)
    {
        int? index = null;
        if (!block.IsStatedef) index = files.Blocks(name).Where(b => !b.IsStatedef && b.State == block.State).ToList().IndexOf(block);
        return new(files.Find(name), name, line, block.State, index, block.IsStatedef ? null : block.Value("type"), block.Header);
    }

    /// <summary>その [State] の中にある、落ちる原因になる書き方。</summary>
    private Reason? FromCheck(CharacterFiles files, string name, CnsBlock block, out int? line)
    {
        var found = Findings(files).Find(f => f.CanCrash && Same(f.File, name) && f.Line >= block.Line && f.Line <= block.LastLine);
        line = found?.Line;
        return found is null ? null : new(found.Rule, found.Values);
    }

    private static Reason RunningReason(ErrorCapture capture, CnsBlock block)
    {
        var type = block.Value("type") ?? "?";
        return TextReason(capture.Text) ?? capture.Kind switch
        {
            ProblemKind.Freeze => new("run.freeze", type),
            ProblemKind.ErrorDialog => new("run.error", type),
            _ => new("run.crash", type),
        };
    }

    // ---- MUGENの文面から ----

    /// <summary>MUGENの文面で、理由まで決まるもの。</summary>
    private static Reason? TextReason(string text)
    {
        Match m;
        if ((m = Regex.Match(text, @"Not a valid elem type: (.+)")).Success) return new("type.unknown", m.Groups[1].Value.Trim());
        if ((m = Regex.Match(text, @"Invalid trigger: (.+)")).Success) return new("trigger.unknown", m.Groups[1].Value.Trim());
        if (text.Contains("Invalid TeamMode")) return new("team");
        if (text.Contains("Message text not quote-delimited") || text.Contains("String must be in quotes")) return new("fmt.close");
        if ((m = Regex.Match(text, @"Text not specified for (\w+)")).Success) return new("need", m.Groups[1].Value, "text");
        if (text.Contains("AssertSpecial flag parameter missing")) return new("need", "AssertSpecial", "flag");
        if (text.Contains("Missing reversal.attr")) return new("need", "ReversalDef", "reversal.attr");
        if (text.Contains("Missing channel parameter")) return new("need", "SndPan / StopSnd", "channel");
        if (text.Contains("VarRangeSet value not specified")) return new("need", "VarRangeSet", "value / fvalue");
        if ((m = Regex.Match(text, @"Player has too many commands\. Only (\d+)")).Success) return new("cmd.many", m.Groups[1].Value);
        if ((m = Regex.Match(text, @"Missing closing parenthesis: (.+)")).Success) return new("parenthesis", m.Groups[1].Value.Trim());
        if ((m = Regex.Match(text, @"Invalid (attr|reversal\.attr|type|trans type|bind position)?:? ?(.+)")).Success && !text.Contains("Invalid menu")) return new("value.invalid", m.Groups[2].Value.Trim());
        if ((m = Regex.Match(text, @"Invalid format specifier in (.+)")).Success) return new("fmt.bad", m.Groups[1].Value.Trim());
        if (text.Contains("Type mismatch detected: 27")) return new("mod");
        if (text.Contains("malformed expression")) return new("expression");
        if (text.Contains("array.h")) return new("array");
        if (text.Contains("Out of memory")) return new("memory");
        if (text.Contains("Player cache too small")) return new("cache");
        if ((m = Regex.Match(text, @"Cannot find character: (.+)")).Success) return new("char.missing", m.Groups[1].Value.Trim());
        return null;
    }

    /// <summary>IKEMENの警告に出るのは、その時にいたステートまでで、負の番号のステートや共通のファイルから出たこともある。文面の相手や番号が書かれた行を挙げる。</summary>
    private static List<Suspect> FromWarning(string text, CharacterFiles files)
    {
        if (Regex.Match(text, @"^WARNING: .* in state (-?\d+): (.*)$", RegexOptions.Singleline) is not { Success: true } m) return [];
        var (state, why) = (int.Parse(m.Groups[1].Value), m.Groups[2].Value);
        var number = Regex.Match(why, @"-?\d+(,-?\d+)?").Value.Replace(",", @"\s*,\s*");
        var who = Regex.Match(why, "has no (?:nearest )?(enemy|partner|helper|parent|root|target)").Groups[1].Value;
        if (number.Length == 0 && who.Length == 0) return [];
        var wanted = new Regex(who.Length == 0 ? $@"(?<![\w.]){number}(?![\w.])" : number.Length == 0 ? $@"\b{who}\w*\s*," : $@"\b{who}\s*\(\s*{number}\s*[,)]", RegexOptions.IgnoreCase);
        var reason = WarningReason(text);
        return [.. (from file in files.StateFiles()
                    let comment = file.EndsWith(".zss", StringComparison.OrdinalIgnoreCase) ? '#' : ';'
                    from line in files.Lines(file).Select((t, i) => (Text: t.Split(comment)[0], No: i + 1))
                    where wanted.IsMatch(line.Text)
                    let block = files.BlockAt(file, line.No)
                    where block is { State: not null }
                    orderby block.State == state ? 0 : block.State < 0 ? 1 : 2
                    select new Suspect(At(files, file, block, line.No), reason)).Take(20)];
    }

    private static Reason WarningReason(string text)
    {
        Match m;
        if ((m = Regex.Match(text, @"has no (?:(-?\d+)-th )?(nearest enemy|enemy|partner|helper|parent|root|target)(?: with (?:hit ID|ID|index))? ?(-?\d+)?")).Success)
            return new("warn.redirect", m.Groups[2].Value + (m.Groups[1].Success ? $"({m.Groups[1].Value})" : m.Groups[3].Success ? $"({m.Groups[3].Value})" : ""));
        if ((m = Regex.Match(text, @"non-existent player with ID (-?\d+)")).Success) return new("warn.redirect", $"playerid({m.Groups[1].Value})");
        if ((m = Regex.Match(text, @"invalid state (-?\d+)")).Success) return new("warn.state", m.Groups[1].Value);
        if ((m = Regex.Match(text, @"invalid action (-?\d+)")).Success) return new("anim.missing", m.Groups[1].Value);
        if (text.Contains("by zero")) return new("warn.zero");
        if (text.Contains("index out of range") || text.Contains("var out of range") || text.Contains("var range")) return new("warn.var");
        if (text.Contains("truncated")) return new("warn.truncated");
        if (text.Contains("negative")) return new("warn.negative");
        if (Regex.IsMatch(text, "illegal|invalid|<= 0", RegexOptions.IgnoreCase)) return new("warn.illegal");
        return new("warn.other");
    }

    private List<Suspect> FromText(string text, CharacterFiles files)
    {
        if (text.Length == 0) return [];
        if (_engine == EngineKind.Ikemen && IkemenError().Match(text) is { Success: true } told) return FromIkemen(told, files);
        if (LoopText().Match(text) is { Success: true } loop) return Loop(files, int.Parse(loop.Groups[1].Value));
        if (Regex.Match(text, @"state (-?\d+).*max of 512", RegexOptions.IgnoreCase) is { Success: true } many)
            return files.Statedef(int.Parse(many.Groups[1].Value)) is { } def ? [new(At(files, def.File, def.Block, def.Block.Line), new("state.many", many.Groups[1].Value))] : [];
        var at = ErrorIn().Match(text);
        var file = at.Success ? at.Groups[1].Value.Trim() : null;
        return file is not null && files.Find(file) is not null ? FromParser(text, file, files, at.Groups[2].Success ? int.Parse(at.Groups[2].Value) : null) : FromDef(text, file, files);
    }

    /// <summary>IKEMENは、ファイルと行と理由を、いつも同じ形で書く。</summary>
    private List<Suspect> FromIkemen(Match told, CharacterFiles files)
    {
        // 本体のフォルダーから数えた場所なので、キャラの中の名前になるまで前を削る。
        var file = told.Groups["file"].Value.Trim().Replace('\\', '/');
        while (files.Find(file) is null && !Same(file, files.DefName) && file.IndexOf('/') is >= 0 and var cut) file = file[(cut + 1)..];
        var (message, isDef) = (told.Groups["why"].Value.Trim(), Same(file, files.DefName));
        if (!told.Groups["line"].Success)
        {
            var wanted = message.Replace('\\', '/');
            var item = files.Items.Values.FirstOrDefault(i => Same(Path.GetFileName(i.Value.Trim('"')), Path.GetFileName(wanted)));
            return isDef && told.Value.Contains("open ") ? [new(new(files.DefPath, files.DefName, item?.Line), new("file.missing", wanted))] : [];
        }
        if (files.Find(file) is not { } path) return [];
        // 言われた行は、書き終わりの次の行のことがある。
        var line = Math.Min(int.Parse(told.Groups["line"].Value), files.Lines(file).Length);
        var block = files.Blocks(file).LastOrDefault(b => b.Line <= line);
        var known = Findings(files).Where(f => Same(f.File, file) && f.Rule != "anim.missing" && f.Line is { } at && (Math.Abs(at - line) <= 1 || block is not null && at >= block.Line && at <= line)).MaxBy(f => f.Line);
        var name = Regex.Match(message, @"^Invalid (?<of>data|state controller): (?<name>.+)") is { Success: true } m ? m : null;
        Reason reason = name is not null ? new(name.Groups["of"].Value == "data" && known?.Rule != "type.unknown" ? "trigger.unknown" : "type.unknown", name.Groups["name"].Value.Trim())
            : known is not null ? new(known.Rule, known.Values) : TextReason(message) ?? new("unreadable", block?.Value("type") ?? block?.Header ?? message);
        if (known?.Line is { } exact) line = exact;
        else if (name is not null && block?.Items.Find(i => i.Value.Contains(name.Groups["name"].Value.Trim(), StringComparison.OrdinalIgnoreCase)) is { } item) line = item.Line;
        return [new(block is null ? new(path, file, line) : At(files, file, block, line), reason)];
    }

    /// <summary>ステートを読み込んでいる時のエラー。文面にファイル、[Statedef]、[State]、トリガーが並ぶ。</summary>
    /// <param name="told">1.1 が文面に書いた行。読み終えた最後の行なので、原因はその行か、すぐ下にある。</param>
    private List<Suspect> FromParser(string text, string file, CharacterFiles files, int? told)
    {
        var reason = TextReason(text);
        if (reason?.Rule == "cmd.many") return [new(new(files.Find(file), file, told), reason)];
        var statedef = Regex.Match(text, @"Error in \[Statedef\s+(-?\d+)", RegexOptions.IgnoreCase);
        var head = Regex.Match(text, @"Error parsing (\[State [^\]]*\])", RegexOptions.IgnoreCase);
        var trigger = Regex.Match(text, @"Error parsing (trigger\w+)(?:, *(\d+))?", RegexOptions.IgnoreCase);
        List<Suspect> found = [];
        foreach (var block in files.Blocks(file))
        {
            if (told is { } last && (last < block.Line || last > block.LastLine)) continue;
            if (head.Success ? block.IsStatedef || Squeeze(block.Header) != Squeeze(head.Groups[1].Value) : !block.IsStatedef) continue;
            if (statedef.Success && block.State != int.Parse(statedef.Groups[1].Value)) continue;
            int? line = told ?? block.Line;
            var why = reason;
            if (trigger.Success)
                line = block.Items.Where(i => i.Key == trigger.Groups[1].Value.ToLowerInvariant()).ElementAtOrDefault(trigger.Groups[2].Success ? int.Parse(trigger.Groups[2].Value) - 1 : 0)?.Line ?? line;
            else if (reason?.Rule == "type.unknown") line = block.Item("type")?.Line ?? line;
            if (why is null && FromCheck(files, file, block, out var at) is { } known) (why, line) = (known, trigger.Success ? line : at);
            found.Add(new(At(files, file, block, line), why ?? new("unreadable", block.Value("type") ?? block.Header)));
        }
        // 同じ見出しが並ぶ時は、危険な書き方のある方を先にする。
        return [.. found.OrderBy(f => f.Reason.Rule == "unreadable")];
    }

    /// <summary>DEFに原因がある時。</summary>
    private static List<Suspect> FromDef(string text, string? file, CharacterFiles files)
    {
        var def = files.DefName;
        var lines = files.Lines(def);
        List<Suspect> One(int? line, Reason reason) => [new(new(files.DefPath, def, line), reason)];
        int? Line(string pattern) => Array.FindIndex(lines, l => Regex.IsMatch(l, pattern, RegexOptions.IgnoreCase)) is >= 0 and var i ? i + 1 : null;
        int? Uses(string name) => files.Items.Values.Where(i => Same(i.Value.Trim('"').Replace('\\', '/'), name) || Same(Path.GetFileName(i.Value.Trim('"')), Path.GetFileName(name))).Select(i => (int?)i.Line).FirstOrDefault();

        if (Regex.Match(text, @"String value for (\w+) must be in quotes") is { Success: true } quote) return One(Line($@"^\s*{quote.Groups[1].Value}\s*="), new("def.quote", quote.Groups[1].Value));
        if (Regex.Match(text, @"Cannot find parameter: (\S+?)(?=Error loading|\s|$)") is { Success: true } lost) return One(Line($@"^\s*{Regex.Escape(lost.Groups[1].Value)}\b"), new("def.missing", lost.Groups[1].Value));
        if (Regex.Match(text, @"Can't access (Info|Files)\b") is { Success: true } section) return One(null, new("def.missing", $"[{section.Groups[1].Value}]"));
        if (Regex.Match(text, @"(?:Can't|Could not) (?:load|(?:open|find|read) file|open)[: ]+(.+?)\s*(?=Error loading|$)", RegexOptions.Multiline) is { Success: true } missing && missing.Groups[1].Value.Trim() is { Length: > 0 } wanted && Uses(wanted.Replace('\\', '/')) is { } used)
            return One(used, text.Contains("Out of memory") ? new("memory") : new("file.missing", wanted));
        if (file is not null && Uses(file.Replace('\\', '/')) is { } named) return One(named, new("file.missing", file));
        if (file is null && LoadingDef().IsMatch(text))
            return [.. new[] { "cmd", "cns", "st", "sprite", "anim" }.Where(k => files.Named(k) is null).Select(k => new Suspect(new(files.DefPath, def, files.Items.GetValueOrDefault(k)?.Line), new("def.missing", k)))];
        return [];
    }

    /// <summary>state を通って元に戻る ChangeState の並び。行き先が式のものは追えない。</summary>
    private static List<Suspect> Loop(CharacterFiles files, int state)
    {
        var edges = new Dictionary<int, List<(int To, Suspect At)>>();
        var done = new HashSet<int>();
        foreach (var file in files.StateFiles())
        {
            var blocks = files.Blocks(file);
            var mine = blocks.Where(b => b.IsStatedef).Select(b => b.State!.Value).Where(s => !done.Contains(s)).ToHashSet();
            done.UnionWith(mine);
            foreach (var b in blocks)
            {
                if (b.IsStatedef || b.State is not { } from || !mine.Contains(from) || b.Value("type")?.ToLowerInvariant() is not ("changestate" or "selfstate") || !int.TryParse(b.Value("value"), out var to)) continue;
                if (!edges.TryGetValue(from, out var list)) edges[from] = list = [];
                list.Add((to, new(At(files, file, b, b.Line), new("loop", from, to))));
            }
        }
        var todo = new Queue<(int State, List<Suspect> Path)>([(state, [])]);
        var seen = new HashSet<int>();
        while (todo.TryDequeue(out var next))
            foreach (var (to, at) in edges.GetValueOrDefault(next.State) ?? [])
            {
                if (to == state) return [.. next.Path, at];
                if (seen.Add(to)) todo.Enqueue((to, [.. next.Path, at]));
            }
        // 行き先が式か、MUGENが自分で戻している (140番など)。くり返したステートまでは確か。
        return files.Statedef(state) is { } own ? [new(At(files, own.File, own.Block, own.Block.Line), new("loop", state, state))] : [];
    }

    // ---- 読み込み中に落ちた時、スタックに残った文字列から ----

    private List<Suspect> FromStrings(ErrorCapture capture, CharacterFiles files)
    {
        var texts = capture.Strings.ConvertAll(s => s.Replace('\\', '/'));
        var names = files.StateFiles().Append(files.Named("anim")).OfType<string>().ToList();
        // 共通のファイル (common1.cns) の名前はいつも残っているので、キャラのフォルダーにあるものだけを手がかりにする。
        // 名前だけなら前に読んだファイルのこともある。フォルダーの付いた方が、開いていたファイル。
        var read = texts.Where(t => StateFile().IsMatch(t)).OrderBy(t => t.StartsWith("chars/", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .Select(t => names.Find(n => t.Trim().EndsWith(n.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase) && File.Exists(CharacterFiles.PathIn(files.Folder, n)))).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var plain = capture.Kind == ProblemKind.Crash ? new Reason("load.crash") : TextReason(capture.Text) ?? new("load.crash");
        if (read.Count == 0)
        {
            // DEFを読んでいる時は、読もうとした項目の名前が残る。
            var item = texts.Where(t => DefKey().IsMatch(t)).Select(files.Items.GetValueOrDefault).FirstOrDefault(i => i is not null);
            if (item is null) return [];
            var known = Findings(files).Find(f => f.File == files.DefName && f.Line == item.Line);
            return [new(new(files.DefPath, files.DefName, item.Line), known is null ? plain : new(known.Rule, known.Values))];
        }
        string? First(string start) => texts.Where(t => Regex.IsMatch(t, start, RegexOptions.IgnoreCase)).Select(Squeeze).FirstOrDefault();
        var head = First(@"^\[\s*state\s");
        var statedef = First(@"^\[\s*statedef\s") is { } s ? s[..Math.Min(60, s.Length)] : null;
        var file = read.Find(f => Hits(f).Count > 0) ?? read[0];
        var hits = Hits(file);
        if (hits.Count == 0) return [new(new(files.Find(file), file, null), plain)];
        return hits.ConvertAll(b =>
        {
            var reason = FromCheck(files, file, b, out var line);
            return new Suspect(At(files, file, b, line ?? b.Line), reason ?? plain);
        });

        List<CnsBlock> Hits(string name)
        {
            var blocks = files.Blocks(name);
            var defs = blocks.Where(b => b.IsStatedef && statedef is not null && Squeeze(b.Header).StartsWith(statedef, StringComparison.Ordinal)).ToList();
            List<CnsBlock> hits;
            if (head is null) hits = defs.Take(1).ToList();
            else
            {
                var states = defs.Select(d => d.State).ToHashSet();
                hits = blocks.Where(b => !b.IsStatedef && Squeeze(b.Header) == head && (states.Count == 0 || states.Contains(b.State))).ToList();
                // 同じ見出しが並ぶ時は、残っていた項目の行がある [State] にしぼる。
                var left = texts.Where(t => t.Contains('=')).Select(t => Squeeze(t).Replace(" ", "")).ToHashSet();
                int Score(CnsBlock b) => b.Items.Count(i => left.Contains($"{i.Key}={i.Value}".Replace(" ", "").ToLowerInvariant()));
                var best = hits.Select(Score).DefaultIfEmpty().Max();
                hits = hits.Where(b => Score(b) == best).ToList();
            }
            return hits;
        }
    }

    private static string Squeeze(string s) => Spaces().Replace(CharacterFiles.Code(s), " ").Trim().ToLowerInvariant();

    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"^Error in (?!\[)(.+?\.\w+)(?::(\d+))?\s*$", RegexOptions.Multiline)] private static partial Regex ErrorIn();
    [GeneratedRegex(@"(?<file>[^\s:][^:\r\n]*\.\w+):(?:(?<line>\d+):)?[ \t]*\r?\n(?<why>[^\r\n]+)(\r?\n[^\r\n]*)?")] private static partial Regex IkemenError();
    [GeneratedRegex(@"Error loading (.+?\.def)", RegexOptions.IgnoreCase)] private static partial Regex LoadingDef();
    [GeneratedRegex(@"chars/.+?\.def", RegexOptions.IgnoreCase)] private static partial Regex AnyDef();
    [GeneratedRegex(@"stuck in loop.*?: (-?\d+) for ([^\r\n]*)")] private static partial Regex LoopText();
    [GeneratedRegex(@"\.(cns|cmd|air|st)\s*$", RegexOptions.IgnoreCase)] private static partial Regex StateFile();
    [GeneratedRegex(@"^[a-z][\w.]{3,}$")] private static partial Regex DefKey();
}
