using System.Globalization;
using System.Text.RegularExpressions;

namespace Workbench.Formats;

public enum BoxKind { Attack = 1, Hurt = 2 }

/// <summary>判定の枠。角の2点。書かれた順のまま持つ。</summary>
public sealed record AirBox(int X1, int Y1, int X2, int Y2)
{
    public int Left => Math.Min(X1, X2);
    public int Right => Math.Max(X1, X2);
    public int Top => Math.Min(Y1, Y2);
    public int Bottom => Math.Max(Y1, Y2);
    public AirBox Moved(int dx, int dy) => new(X1 + dx, Y1 + dy, X2 + dx, Y2 + dy);
}

/// <summary>コマの1行に書かれた値。</summary>
public sealed record AirElement(int Group, int Number, int X, int Y, int Time, string Flip, string Blend)
{
    public bool FlipX => Flip.Contains('H', StringComparison.OrdinalIgnoreCase);
    public bool FlipY => Flip.Contains('V', StringComparison.OrdinalIgnoreCase);

    /// <summary>合成のしかた。引く時は IsSubtract。元の色と下の色の割合は 0〜256。</summary>
    public (int Source, int Below, bool IsSubtract) Mix
    {
        get
        {
            var b = Blend.Trim().ToUpperInvariant();
            if (b.StartsWith('S')) return (256, 256, true);
            if (!b.StartsWith('A')) return (256, 0, false);
            if (b == "A1") return (256, 128, false);
            var m = AirFile.Alpha().Match(b);
            return m.Success ? (Limit(m.Groups[1].Value), Limit(m.Groups[2].Value), false) : (256, 256, false);
        }
    }

    private static int Limit(string text) => int.TryParse(text, out var n) ? Math.Clamp(n, 0, 256) : 256;
}

/// <param name="Line">書かれている行 (1から)。</param>
public sealed record AirFrame(int Line, AirElement Element, IReadOnlyList<AirBox> Attack, IReadOnlyList<AirBox> Hurt, bool IsLoopStart)
{
    public IReadOnlyList<AirBox> Boxes(BoxKind kind) => kind == BoxKind.Attack ? Attack : Hurt;
}

/// <param name="Line">[Begin Action] の行 (1から)。</param>
/// <param name="LastLine">このアニメの最後の行。次のアニメの上に書かれた注釈は含まない。</param>
public sealed record AirAction(int Number, int Line, int LastLine, string Name, IReadOnlyList<AirFrame> Frames, bool IsIgnored)
{
    /// <summary>最後のコマで止まるなら null。</summary>
    public int? Length => Frames.Any(f => f.Element.Time < 0) ? null : Frames.Sum(f => f.Element.Time);
    public int LoopStart => Math.Max(0, Frames.ToList().FindIndex(f => f.IsLoopStart));

    /// <summary>始めから数えて、そのフレームに出ているコマ。</summary>
    public int FrameAt(int tick)
    {
        if (Length is { } whole && tick >= whole)
        {
            var before = Frames.Take(LoopStart).Sum(f => f.Element.Time);
            var loop = whole - before;
            tick = loop > 0 ? before + (tick - before) % loop : Math.Max(0, whole - 1);
        }
        for (var i = 0; i < Frames.Count; i++)
        {
            if (Frames[i].Element.Time < 0 || tick < Frames[i].Element.Time) return i;
            tick -= Frames[i].Element.Time;
        }
        return Frames.Count - 1;
    }
}

/// <summary>
/// AIRを読む。判定は、コマの行の前で最後に書かれたものが使われ、ClsnNDefault でないものは次のコマで既定に戻る (WinMUGENで実測)。
/// </summary>
public static partial class AirFile
{
    public static List<AirAction> Read(string[] lines)
    {
        List<AirAction> actions = [];
        var known = new HashSet<int>();
        var start = -1;
        var number = 0;
        for (var i = 0; i <= lines.Length; i++)
        {
            if (i < lines.Length && !(lines[i].Contains('[') && Head().IsMatch(lines[i]))) continue;
            if (start >= 0)
            {
                var end = i;
                while (end > start + 1 && CharacterFiles.Code(lines[end - 1]).Trim().Length == 0) end--;
                actions.Add(new(number, start + 1, end, CharacterMap.NameOf(lines, start), new AirBlock(lines[start..end]).Frames(start), !known.Add(number)));
            }
            if (i == lines.Length) break;
            start = i;
            number = int.TryParse(Head().Match(lines[i]).Groups[1].Value, out var n) ? n : 0;
        }
        return actions;
    }

    [GeneratedRegex(@"^\s*\[\s*begin\s+action\s+(-?\d+)[^\]]*\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] internal static partial Regex Head();
    [GeneratedRegex(@"^\s*clsn([12])(default)?\s*:\s*(-?\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] internal static partial Regex Declaration();
    [GeneratedRegex(@"^(\s*clsn[^=]*=\s*)(-?\d+)(\s*,\s*)(-?\d+)(\s*,\s*)(-?\d+)(\s*,\s*)(-?\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] internal static partial Regex Box();
    [GeneratedRegex(@"^AS(\d+)A?D(\d+)")] internal static partial Regex Alpha();
}

/// <summary>1つのアニメの本文。値だけを書き換え、注釈と書き方はできるだけ残す。</summary>
public sealed class AirBlock
{
    private sealed record Part(string Text);

    /// <summary>ClsnN の宣言と、続く枠の行。間の注釈も含む。</summary>
    private sealed record Declaration(string Text, BoxKind Kind, bool IsDefault, List<AirBox> Boxes, List<string> Lines);

    /// <summary>1コマの行と、その前に書かれたもの。</summary>
    private sealed class Slot
    {
        public List<object> Lead { get; } = [];
        public string? Line { get; set; }
        public int At { get; set; }
        public bool IsLoopStart => Lead.Any(IsLoop);
    }

    private readonly string _head;
    private readonly List<Slot> _slots = [];
    /// <summary>最後のコマよりあとの行。</summary>
    private readonly List<object> _tail = [];

    /// <param name="lines">[Begin Action] から、そのアニメの最後の行まで。</param>
    public AirBlock(string[] lines)
    {
        _head = lines[0];
        var slot = new Slot();
        for (var i = 1; i < lines.Length; i++)
        {
            var line = lines[i];
            if (AirFile.Declaration().Match(line) is { Success: true } d)
            {
                var count = Number(d, 3);
                List<AirBox> boxes = [];
                List<string> body = [];
                while (boxes.Count < count && i + 1 < lines.Length)
                {
                    var next = lines[i + 1];
                    if (AirFile.Box().Match(next) is { Success: true } b) boxes.Add(new(Number(b, 2), Number(b, 4), Number(b, 6), Number(b, 8)));
                    else if (CharacterFiles.Code(next).Trim().Length > 0) break;
                    body.Add(next);
                    i++;
                }
                slot.Lead.Add(new Declaration(line, (BoxKind)int.Parse(d.Groups[1].Value), d.Groups[2].Success, boxes, body));
            }
            else if (Parse(line) is not null)
            {
                (slot.Line, slot.At) = (line, i);
                _slots.Add(slot);
                slot = new();
            }
            else slot.Lead.Add(new Part(line));
        }
        _tail.AddRange(slot.Lead);
    }

    private static int Number(Match m, int group) => int.TryParse(m.Groups[group].Value, out var n) ? n : 0;
    private static bool IsLoop(object item) => item is Part p && CharacterFiles.Code(p.Text).Trim().Equals("loopstart", StringComparison.OrdinalIgnoreCase);

    /// <summary>コマの行でなければ null。</summary>
    public static AirElement? Parse(string line)
    {
        var code = CharacterFiles.Code(line);
        var f = code.Split(',');
        if (f.Length < 5 || !Whole(f[0], out var group) || !Whole(f[1], out var number) || !Whole(f[2], out var x) || !Whole(f[3], out var y) || !Whole(f[4], out var time)) return null;
        return new(group, number, x, y, time, f.Length > 5 ? f[5].Trim() : "", f.Length > 6 ? f[6].Trim() : "");
    }

    /// <summary>MUGENと同じく、数字の続くところまでを読む。</summary>
    private static bool Whole(string text, out int value)
    {
        var s = text.AsSpan().Trim();
        var end = s.Length > 0 && s[0] is '-' or '+' ? 1 : 0;
        while (end < s.Length && char.IsAsciiDigit(s[end])) end++;
        return int.TryParse(s[..end], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>それぞれのコマで実際に使われる枠。</summary>
    private List<IReadOnlyList<AirBox>> Effective(BoxKind kind)
    {
        IReadOnlyList<AirBox> usual = [];
        List<IReadOnlyList<AirBox>> result = [];
        foreach (var slot in _slots)
        {
            var now = usual;
            foreach (var d in slot.Lead.OfType<Declaration>().Where(d => d.Kind == kind))
            {
                now = d.Boxes;
                if (d.IsDefault) usual = d.Boxes;
            }
            result.Add(now);
        }
        return result;
    }

    internal List<AirFrame> Frames(int offset)
    {
        var (attack, hurt) = (Effective(BoxKind.Attack), Effective(BoxKind.Hurt));
        return [.. _slots.Select((s, i) => new AirFrame(offset + s.At + 1, Parse(s.Line!)!, attack[i], hurt[i], s.IsLoopStart))];
    }

    public int Count => _slots.Count;

    public string[] Lines()
    {
        List<string> lines = [_head];
        foreach (var slot in _slots)
        {
            Add(lines, slot.Lead);
            lines.Add(slot.Line!);
        }
        Add(lines, _tail);
        return [.. lines];
    }

    private static void Add(List<string> lines, List<object> items)
    {
        foreach (var item in items)
        {
            if (item is Declaration d) { lines.Add(d.Text); lines.AddRange(d.Lines); }
            else lines.Add(((Part)item).Text);
        }
    }

    // ---- 書き換え ----

    /// <summary>値が変わった欄だけを書き換える。</summary>
    public void Set(int frame, AirElement element)
    {
        var line = _slots[frame].Line!;
        var code = CharacterFiles.Code(line);
        var f = code.Split(',').ToList();
        var now = Parse(line)!;
        int[] before = [now.Group, now.Number, now.X, now.Y, now.Time], after = [element.Group, element.Number, element.X, element.Y, element.Time];
        for (var i = 0; i < 5; i++) if (before[i] != after[i]) f[i] = Swap(f[i], after[i].ToString(CultureInfo.InvariantCulture));
        // 注釈との間の空白は、最後の欄の後ろに付いている。
        var space = f[^1][f[^1].TrimEnd().Length..];
        if (now.Flip != element.Flip || now.Blend != element.Blend)
        {
            f[^1] = f[^1].TrimEnd();
            while (f.Count < (element.Blend.Length > 0 ? 7 : element.Flip.Length > 0 ? 6 : 5)) f.Add(" ");
            if (f.Count > 5) f[5] = Swap(f[5], element.Flip);
            if (f.Count > 6) f[6] = Swap(f[6], element.Blend);
            if (f.Count == 7 && element.Blend.Length == 0) f.RemoveAt(6);
            if (f.Count == 6 && element.Flip.Length == 0) f.RemoveAt(5);
            f[^1] += space;
        }
        _slots[frame].Line = string.Join(',', f) + line[code.Length..];
    }

    private static string Swap(string field, string value)
    {
        var body = field.Trim();
        if (body.Length == 0) return (field.Length > 0 && value.Length > 0 ? " " : field) + value;
        var at = field.IndexOf(body, StringComparison.Ordinal);
        return field[..at] + value + field[(at + body.Length)..];
    }

    /// <summary>枠を替える。ほかのコマの枠は変わらない。</summary>
    public void SetBoxes(int frame, BoxKind kind, IReadOnlyList<AirBox> boxes)
    {
        var wanted = Effective(kind);
        wanted[frame] = boxes;
        Match(kind, wanted);
    }

    /// <summary>すべてのコマを同じ枠にする。</summary>
    public void SetAllBoxes(BoxKind kind, IReadOnlyList<AirBox> boxes)
    {
        if (_slots.Count == 0) return;
        foreach (var lead in _slots.Select(s => s.Lead).Append(_tail)) lead.RemoveAll(i => i is Declaration d && d.Kind == kind);
        if (boxes.Count > 0) _slots[0].Lead.Insert(Place(_slots[0]), Write(kind, true, boxes));
    }

    /// <summary>実際に使われる枠が望みどおりになるよう、足りない所だけを書き換える。</summary>
    private void Match(BoxKind kind, List<IReadOnlyList<AirBox>> wanted)
    {
        IReadOnlyList<AirBox> usual = [];
        for (var i = 0; i < _slots.Count; i++)
        {
            var lead = _slots[i].Lead;
            var now = usual;
            Declaration? last = null;
            foreach (var d in lead.OfType<Declaration>().Where(d => d.Kind == kind))
            {
                (now, last) = (d.Boxes, d);
                if (d.IsDefault) usual = d.Boxes;
            }
            if (now.SequenceEqual(wanted[i])) continue;
            var own = lead.FindLastIndex(x => x is Declaration { IsDefault: false } d && d.Kind == kind);
            // 書き直すだけで済む時は、行の注釈と空白を残す。
            if (last is { IsDefault: false } && wanted[i].Count == last.Boxes.Count && wanted[i].Count > 0) { lead[own] = Rewrite(last, wanted[i]); continue; }
            lead.RemoveAll(x => x is Declaration { IsDefault: false } d && d.Kind == kind);
            if (wanted[i].SequenceEqual(usual)) continue;
            if (wanted[i].Count > 0) { lead.Insert(Place(_slots[i]), Write(kind, false, wanted[i])); continue; }
            // ClsnN: 0 はMUGENが読み込みに失敗する。既定をやめて、必要なコマにだけ書く。
            for (var k = 0; k < _slots.Count; k++)
            {
                _slots[k].Lead.RemoveAll(x => x is Declaration d && d.Kind == kind);
                if (wanted[k].Count > 0) _slots[k].Lead.Insert(Place(_slots[k]), Write(kind, false, wanted[k]));
            }
            return;
        }
    }

    /// <summary>枠を書き足す場所。コマの行のすぐ上。Loopstart があれば、その上。</summary>
    private static int Place(Slot slot)
    {
        var loop = slot.Lead.FindIndex(IsLoop);
        var last = slot.Lead.FindLastIndex(x => x is Declaration);
        return loop > last ? loop : slot.Lead.Count;
    }

    private static Declaration Write(BoxKind kind, bool isDefault, IReadOnlyList<AirBox> boxes)
        => new($"Clsn{(int)kind}{(isDefault ? "Default" : "")}: {boxes.Count}", kind, isDefault, [.. boxes], [.. boxes.Select((b, i) => $" Clsn{(int)kind}[{i}] = {b.X1}, {b.Y1}, {b.X2}, {b.Y2}")]);

    private static Declaration Rewrite(Declaration old, IReadOnlyList<AirBox> boxes)
    {
        var at = 0;
        var lines = old.Lines.ConvertAll(line =>
        {
            if (AirFile.Box().Match(line) is not { Success: true } m) return line;
            var b = boxes[at++];
            return $"{m.Groups[1]}{b.X1}{m.Groups[3]}{b.Y1}{m.Groups[5]}{b.X2}{m.Groups[7]}{b.Y2}{line[m.Length..]}";
        });
        return old with { Boxes = [.. boxes], Lines = lines };
    }

    /// <summary>並びを変えたあと、どのコマの枠も変わらないようにする。</summary>
    private void Keep(List<(Slot Slot, IReadOnlyList<AirBox> Attack, IReadOnlyList<AirBox> Hurt)> wanted)
    {
        Match(BoxKind.Attack, wanted.ConvertAll(w => w.Attack));
        Match(BoxKind.Hurt, wanted.ConvertAll(w => w.Hurt));
    }

    private List<(Slot Slot, IReadOnlyList<AirBox> Attack, IReadOnlyList<AirBox> Hurt)> All()
    {
        var (attack, hurt) = (Effective(BoxKind.Attack), Effective(BoxKind.Hurt));
        return [.. _slots.Select((s, i) => (s, attack[i], hurt[i]))];
    }

    /// <param name="at">入れる場所。Count なら最後。</param>
    /// <param name="like">同じ枠にするコマ。null なら枠なし。</param>
    public void Insert(int at, AirElement element, int? like)
    {
        var all = All();
        var slot = new Slot { Line = Format(element) };
        // 前のコマにかかっていた、最後の余りの行。
        if (at == _slots.Count) { slot.Lead.AddRange(_tail.Where(t => t is not Part)); _tail.RemoveAll(t => t is not Part); }
        all.Insert(at, like is { } i ? (slot, all[i].Attack, all[i].Hurt) : (slot, [], []));
        _slots.Insert(at, slot);
        Keep(all);
    }

    public static string Format(AirElement e)
        => $"{e.Group},{e.Number}, {e.X},{e.Y}, {e.Time}" + (e.Blend.Length > 0 ? $", {e.Flip}, {e.Blend}" : e.Flip.Length > 0 ? $", {e.Flip}" : "");

    public void Remove(int frame)
    {
        var all = All();
        var slot = _slots[frame];
        all.RemoveAt(frame);
        _slots.RemoveAt(frame);
        // 既定の枠、Loopstart、注釈は、次のコマに引き継ぐ。
        var rest = slot.Lead.Where(x => x is not Declaration { IsDefault: false }).ToList();
        if (frame < _slots.Count)
        {
            if (_slots[frame].IsLoopStart) rest.RemoveAll(IsLoop);
            _slots[frame].Lead.InsertRange(0, rest);
        }
        else _tail.InsertRange(0, rest.Where(x => x is Part && !IsLoop(x)));
        Keep(all);
    }

    /// <summary>隣のコマと入れ替える。Loopstart の場所は変わらない。</summary>
    public void SwapWithNext(int frame)
    {
        var all = All();
        var (a, b) = (_slots[frame], _slots[frame + 1]);
        (a.Line, b.Line) = (b.Line, a.Line);
        (all[frame], all[frame + 1]) = ((a, all[frame + 1].Attack, all[frame + 1].Hurt), (b, all[frame].Attack, all[frame].Hurt));
        Keep(all);
    }

    /// <summary>このコマからくり返す。もうそうなっていれば、やめる。</summary>
    public void ToggleLoopStart(int frame)
    {
        var was = _slots[frame].IsLoopStart;
        foreach (var lead in _slots.Select(s => s.Lead).Append(_tail)) lead.RemoveAll(x => IsLoop(x));
        if (!was) _slots[frame].Lead.Add(new Part("Loopstart"));
    }
}
