using System.Globalization;

namespace Workbench.Debug;

public enum ConditionTarget { P1, P2, P3, P4, Helper, PlayerId }

/// <summary>試合を止める条件。成り立っていなかったものが成り立った瞬間に止める。</summary>
/// <param name="Id">Target がヘルパーなら helperid、PlayerId なら playerid。</param>
/// <param name="Operator">= != &lt; &lt;= &gt; &gt;= と、どれかのビットが立っていることを表す &amp;。</param>
public sealed record StopCondition(bool Enabled, ConditionTarget Target, int Id, string Name, string Operator, string Value)
{
    public static readonly string[] Operators = ["=", "!=", "<", "<=", ">", ">=", "&"];

    /// <summary>大小やビットで比べる時、右側が数でなければ使えない。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsValid => Name switch
    {
        Command => Value.Length > 0 && Operator is "=" or "!=",
        AttackAttr => EntityValue.AttackBits(Value) != 0 && Operator is "=" or "!=",
        _ => EntityValue.Normalize(Name) is not null && IsComparable,
    };

    /// <summary>MUGENと同じく、右側にコマンドの名前や「S, NA」のような属性を書く。</summary>
    public const string Command = "command", AttackAttr = "hitdefattr";

    private bool IsComparable => double.TryParse(Value, NumberStyles.Float, CultureInfo.InvariantCulture, out _)
        ? Operator != "&" || int.TryParse(Value, out _) : Value.Length > 0 && Operator is "=" or "!=";

    public override string ToString() => $"{TargetText} {Name} {Operator} {Value}";

    private string TargetText => Target switch { ConditionTarget.Helper => $"helper({Id})", ConditionTarget.PlayerId => $"playerid({Id})", _ => Target.ToString() };

    public bool IsMet(GameSnapshot game) => game.Entities.Any(e => Matches(e) && IsMetBy(e, game));

    /// <summary>対象が誰かは見ずに、このキャラで成り立っているか。</summary>
    public bool IsMetBy(EntitySnapshot e, GameSnapshot game)
    {
        if (Name == AttackAttr)
        {
            int now = EntityValue.HitDefAttr(e), wanted = EntityValue.AttackBits(Value);
            return ((now & wanted & 7) != 0 && (now & wanted & ~7) != 0) == (Operator == "=");
        }
        if (Name == Command) return EntityValue.Find($"command({Value.Trim('"')})", e, game) is { } active && (active.Number != 0) == (Operator == "=");
        return EntityValue.Find(Name, e, game) is { } value && Compare(value);
    }

    private bool Matches(EntitySnapshot e) => Target switch
    {
        ConditionTarget.Helper => e.IsHelper && e.HelperId == Id,
        ConditionTarget.PlayerId => e.PlayerId == Id,
        _ => !e.IsHelper && e.Slot == (int)Target,
    };

    private bool Compare(EntityValue v)
    {
        if (v.Text is { } text) return Operator switch
        {
            "=" => text.Equals(Value, StringComparison.OrdinalIgnoreCase),
            "!=" => text != EntityValue.None && !text.Equals(Value, StringComparison.OrdinalIgnoreCase),
            _ => false,
        };
        if (!double.TryParse(Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var right)) return false;
        // 小数の変数は単精度なので、同じ精度にそろえて比べる。
        if (!v.IsInteger) right = (float)right;
        return Operator switch
        {
            "=" => v.Number == right, "!=" => v.Number != right,
            "<" => v.Number < right, "<=" => v.Number <= right, ">" => v.Number > right, ">=" => v.Number >= right,
            "&" => v.IsInteger && ((int)v.Number & (int)right) != 0,
            _ => false,
        };
    }
}
