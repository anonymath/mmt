using System.Globalization;
using Workbench.Debug;

namespace Workbench.App;

/// <summary>記録に出てきたキャラ。ヘルパーは、同じ番号のものをまとめて1つにする。</summary>
/// <param name="Number">本体は P1 などの順番 (0から)、ヘルパーは helperid。</param>
public sealed record ReplayTarget(bool IsHelper, int Side, int Number, string Name)
{
    public static ReplayTarget Of(EntitySnapshot e) => new(e.IsHelper, e.Side, e.IsHelper ? e.HelperId ?? 0 : e.Slot, e.Name);
    public override string ToString() => IsHelper ? $"P{Side} helper({Number})  {Name}" : $"P{Number + 1}  {Name}";
}

/// <summary>条件が成り立っていた、ひと続きのフレーム。0から数え、End も含む。</summary>
/// <param name="From">ちょうどの値にならずに通り過ぎた時の、1つ前の値。</param>
public sealed record FoundFrames(int Start, int End, int PlayerId, EntityValue? Value, EntityValue? From = null);

/// <summary>1つの条件で、1つの記録の全フレームを探す。</summary>
public sealed class ReplaySearch(ReplayTarget target, StopCondition condition, int count)
{
    private readonly List<(int PlayerId, EntityValue? Value, bool IsMet)>?[] _seen = new List<(int, EntityValue?, bool)>?[count];
    /// <summary>位置などの小数は、ぴったりの値になることがほとんどない。「=」では、書いた桁に丸めて比べる。</summary>
    private readonly double? _exact = condition.Operator == "=" && double.TryParse(condition.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;
    private readonly int _digits = Math.Clamp(condition.Value.IndexOf('.') is >= 0 and var point ? condition.Value.Length - point - 1 : 0, 0, 6);

    /// <summary>1フレームを調べる。どの順に、同時に呼んでもよい。</summary>
    public void Visit(int frame, GameSnapshot game)
    {
        foreach (var e in game.Entities)
        {
            if (ReplayTarget.Of(e) != target) continue;
            var value = EntityValue.Find(condition.Name, e, game);
            (_seen[frame] ??= []).Add((e.PlayerId, value, condition.IsMetBy(e, game) || value is { } v && IsDecimal(v) && Math.Round(v.Number, _digits, MidpointRounding.AwayFromZero) == _exact));
        }
    }

    private bool IsDecimal(EntityValue v) => _exact is not null && v is { Text: null, IsInteger: false };

    public List<FoundFrames> Found()
    {
        var found = new List<FoundFrames>();
        var open = new Dictionary<int, int>();
        for (var i = 0; i < count; i++)
            foreach (var (id, value, isMet) in _seen[i] ?? [])
            {
                var before = i > 0 && _seen[i - 1]?.FindIndex(s => s.PlayerId == id) is >= 0 and var at ? _seen[i - 1]![at] : default((int, EntityValue? Value, bool IsMet)?);
                if (isMet)
                {
                    if (before is { IsMet: true }) found[open[id]] = found[open[id]] with { End = i };
                    else { open[id] = found.Count; found.Add(new(i, i, id, value)); }
                }
                // 動きが速いと、その値を飛び越える。
                else if (value is { } now && before is { IsMet: false, Value: { } old } && IsDecimal(now) && (old.Number < _exact && now.Number > _exact || old.Number > _exact && now.Number < _exact))
                    found.Add(new(i, i, id, now, old));
            }
        return found;
    }
}
