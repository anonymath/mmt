using System.Text;
using System.Text.RegularExpressions;

namespace Workbench.Formats;

public enum SelectKind { Blank, Random, Character, Group }

/// <summary>キャラセレクトの1マス。</summary>
/// <param name="Raw">select.def に書かれたまま。Group (IKEMENの slot = { }) は何行もある。</param>
public sealed record SelectCell(string Raw)
{
    /// <summary>キャラがいない名前を書くと、空いたマスになる。</summary>
    public static readonly SelectCell Blank = new("BLANK");

    private string[] Parts => Raw.Split(';')[0].Split(',');
    public string Name => Kind == SelectKind.Group ? Names.FirstOrDefault("") : Parts[0].Trim();
    public string Stage => Kind != SelectKind.Group && Parts is [_, var stage, ..] && !stage.Contains('=') ? stage.Trim() : "";
    public string Music => Option("music");
    public int Order => int.TryParse(Option("order"), out var order) ? order : 1;

    public SelectKind Kind => SelectFile.IsGroup(Raw) ? SelectKind.Group : Parts[0].Trim().ToLowerInvariant() switch { "blank" or "empty" or "" => SelectKind.Blank, "randomselect" => SelectKind.Random, _ => SelectKind.Character };

    /// <summary>入っているキャラ。</summary>
    public IEnumerable<string> Names => SelectFile.IsGroup(Raw)
        ? Raw.Split('\n')[1..].Select(l => l.Split(';')[0].Split(',')[0].Trim()).Where(n => n.Length > 0 && n != "}")
        : Kind == SelectKind.Character ? [Parts[0].Trim()] : [];

    private static bool Is(string part, string key) => part.Split('=') is [var name, _, ..] && name.Trim().Equals(key, StringComparison.OrdinalIgnoreCase);
    private string Option(string key) => Kind != SelectKind.Group && Parts.Skip(1).FirstOrDefault(p => Is(p, key)) is { } part ? part[(part.IndexOf('=') + 1)..].Trim() : "";

    /// <summary>null の項目は変えない。知らない項目と注釈は、そのまま残す。</summary>
    public SelectCell With(string? stage = null, string? music = null, int? order = null)
    {
        if (Kind != SelectKind.Character || (stage ?? Stage, music ?? Music, order ?? Order) == (Stage, Music, Order)) return this;
        var others = Parts.Skip(Stage.Length > 0 ? 2 : 1).Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
        void Put(string key, string value)
        {
            var at = others.FindIndex(p => Is(p, key));
            if (at >= 0) others.RemoveAt(at);
            // IKEMENの unlock は、必ず最後に書く。
            if (value.Length > 0) others.Insert(at >= 0 ? at : others.FindIndex(p => Is(p, "unlock")) is >= 0 and var last ? last : others.Count, $"{key}={value}");
        }
        if (music is not null) Put("music", music);
        if (order is { } o) Put("order", o == 1 ? "" : $"{o}");
        var place = stage ?? Stage;
        // ステージを書かずにほかの項目を書けるのは、IKEMENだけ。
        if (place.Length == 0 && others.Count > 0) place = "random";
        var note = Raw.IndexOf(';') is >= 0 and var from ? " " + Raw[from..] : "";
        return new(string.Join(", ", new[] { Name, place }.Where(p => p.Length > 0).Concat(others)) + note);
    }
}

/// <summary>select.def の [Characters]。マスの中身だけを入れ替え、間の注釈とほかの区画は変えない。</summary>
public sealed partial class SelectFile
{
    private readonly List<(string Lead, string End)> _places = [];
    private readonly string _tail, _line;
    private readonly HashSet<string> _excluded = [];

    public IReadOnlyList<SelectCell> Cells { get; }

    private SelectFile(string[] lines, int start, string line)
    {
        (_line, var lead, List<SelectCell> cells) = (line, new StringBuilder(string.Concat(lines[..(start + 1)])), []);
        var i = start + 1;
        for (; i < lines.Length && CharacterFiles.SectionOf(lines[i]) is null; i++)
        {
            var body = lines[i].Split(';')[0].Trim();
            // IKEMENの exclude = 1 は、マスを使わない。
            var isOut = Excluded().IsMatch(body);
            if (isOut) _excluded.Add(KeyOf(body.Split(',')[0]));
            if (isOut || body.Length == 0) { lead.Append(lines[i]); continue; }
            var raw = lines[i];
            if (IsGroup(raw)) while (i + 1 < lines.Length && raw.Split('\n') is var inside && inside.Where(l => l.Length > 0).Last().Split(';')[0].Trim() != "}" && CharacterFiles.SectionOf(lines[i + 1]) is null) raw += lines[++i];
            var content = raw.TrimEnd('\r', '\n');
            cells.Add(new(content));
            _places.Add((lead.ToString(), raw[content.Length..]));
            lead.Clear();
        }
        if (cells.Count == 0) { _places.Add((lead.ToString(), "")); lead.Clear(); }
        (_tail, Cells) = (lead + string.Concat(lines[i..]), cells);
    }

    /// <summary>[Characters] がなければ null。</summary>
    public static SelectFile? Parse(string text)
    {
        var lines = LineStart().Split(text).Where(l => l.Length > 0).ToArray();
        var start = Array.FindIndex(lines, l => CharacterFiles.SectionOf(l)?.Trim() == "characters");
        return start < 0 ? null : new(lines, start, text.Contains("\r\n") ? "\r\n" : "\n");
    }

    public string Write(IReadOnlyList<SelectCell> cells)
    {
        var text = new StringBuilder();
        for (var i = 0; i < Math.Max(cells.Count, _places.Count); i++)
        {
            if (i < _places.Count) text.Append(_places[i].Lead);
            if (i >= cells.Count) continue;
            if (text.Length > 0 && text[^1] != '\n') text.Append(_line);
            text.Append(cells[i].Raw).Append(i < Cells.Count ? _places[i].End : _line);
        }
        return text.Append(_tail).ToString();
    }

    /// <summary>同じキャラかを見分ける名前。chars から見たDEFの場所。</summary>
    public static string KeyOf(string name)
    {
        name = name.Trim().Replace('\\', '/').ToLowerInvariant();
        return name.EndsWith(".def") || name.Contains(".zip") ? name : $"{name}/{name.Split('/')[^1]}.def";
    }

    public HashSet<string> Registered(IEnumerable<SelectCell> cells) => [.. cells.SelectMany(c => c.Names).Select(KeyOf), .. _excluded];

    /// <summary>select.def に書ける名前か。この字があると、途中で切れる。</summary>
    public static bool IsUsable(string name) => name.IndexOfAny([',', ';']) < 0;

    private SelectCell[] Trim(List<SelectCell> cells)
    {
        while (cells.Count > Cells.Count && cells[^1].Kind == SelectKind.Blank) cells.RemoveAt(cells.Count - 1);
        return [.. cells];
    }

    private static List<SelectCell> Upto(IReadOnlyList<SelectCell> cells, int at) => [.. cells, .. Enumerable.Repeat(SelectCell.Blank, Math.Max(0, at + 1 - cells.Count))];

    public SelectCell[] Swap(IReadOnlyList<SelectCell> cells, int a, int b)
    {
        var made = Upto(cells, Math.Max(a, b));
        (made[a], made[b]) = (made[b], made[a]);
        return Trim(made);
    }

    public SelectCell[] Change(IReadOnlyList<SelectCell> cells, IReadOnlyCollection<int> at, Func<SelectCell, SelectCell> change)
    {
        var made = Upto(cells, at.Max());
        foreach (var i in at) made[i] = change(made[i]);
        return Trim(made);
    }

    /// <summary>もう登録してあるキャラなら、二重にせず、そのマスと入れ替える。</summary>
    public SelectCell[] Put(IReadOnlyList<SelectCell> cells, int at, string name)
    {
        var known = cells.ToList().FindIndex(c => c.Names.Select(KeyOf).Contains(KeyOf(name)));
        return known >= 0 ? Swap(cells, known, at) : Change(cells, [at], _ => new(name));
    }

    /// <summary>空いたマスに、前から順に入れる。登録済みのキャラは飛ばす。</summary>
    /// <param name="room">画面に出るマスの数。</param>
    public (SelectCell[] Cells, int Added, int Left) Fill(IReadOnlyList<SelectCell> cells, IEnumerable<string> names, int room)
    {
        var known = Registered(cells);
        var fresh = names.Where(n => IsUsable(n) && known.Add(KeyOf(n))).ToList();
        var made = Upto(cells, room - 1);
        int[] free = [.. Enumerable.Range(0, room).Where(i => made[i].Kind == SelectKind.Blank)];
        foreach (var (at, name) in free.Zip(fresh)) made[at] = new(name);
        var added = Math.Min(free.Length, fresh.Count);
        return (Trim(made), added, fresh.Count - added);
    }

    internal static bool IsGroup(string raw) => Group().IsMatch(raw);

    [GeneratedRegex(@"(?<=\n)")] private static partial Regex LineStart();
    [GeneratedRegex(@"^\s*slot\s*=\s*\{", RegexOptions.IgnoreCase)] private static partial Regex Group();
    [GeneratedRegex(@",\s*exclude\s*=\s*1", RegexOptions.IgnoreCase)] private static partial Regex Excluded();
}
