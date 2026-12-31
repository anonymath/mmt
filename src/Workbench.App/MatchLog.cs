using System.Collections.ObjectModel;
using Workbench.Debug;

namespace Workbench.App;

/// <summary>起動してからの出来事。画面のスレッドだけで使う。</summary>
public sealed class MatchLog
{
    private GameSnapshot? _last;
    private int _round;
    private bool _roundOver;

    public ObservableCollection<Message> Items { get; } = [];

    /// <summary>これを超えたら、古いものから消す。</summary>
    public int Limit { get; set { field = value; while (Items.Count > value) Items.RemoveAt(0); } } = 1000;

    public void Add(Message message)
    {
        if (message.Key == "Log_Launched") (_last, _round, _roundOver) = (null, 0, false);
        while (Items.Count >= Limit) Items.RemoveAt(0);
        Items.Add(message);
    }

    public void Clear() => Items.Clear();

    /// <summary>読むたびに呼び、試合とラウンドの切り替わりを拾う。</summary>
    public void Follow(GameSnapshot game)
    {
        if (_last is null || game.GameTime < _last.GameTime)
        {
            // 始まる瞬間は、まだP1しかいないことがある。
            if (!game.Entities.Any(e => e.Side == 2)) return;
            Add(new Message("Log_Match", Side(game, 1), Side(game, 2)));
            _round = 0;
        }
        _last = game;
        if (game.RoundNo != _round && game.RoundState < 3)
        {
            (_round, _roundOver) = (game.RoundNo, false);
            Add(new Message("Log_Round", game.RoundNo));
        }
        if (game.RoundState == 4 && !_roundOver)
        {
            _roundOver = true;
            Add(new Message("Log_RoundEnd", game.GameTime, game.RoundNo, Life(game, 1), Life(game, 2)));
        }
    }

    public void AddDamage(DamageEvent d) => Add(d.AttackerId is { } attacker
        ? new Message("Log_Damage", d.GameTime, NameOf(attacker), NameOf(d.VictimId), d.Damage, d.LifeBefore, d.LifeBefore - d.Damage)
        : new Message("Log_DamageUnknown", d.GameTime, NameOf(d.VictimId), d.Damage, d.LifeBefore, d.LifeBefore - d.Damage));

    public void AddLastStates(GameSnapshot game)
    {
        foreach (var e in game.Entities.Take(20)) Add(new Message("Log_LastState", game.GameTime, Describe(e), e.StateNo, e.PrevStateNo, e.AnimNo));
    }

    public static string Describe(EntitySnapshot e) => e.IsHelper ? $"{e.Name} helper({e.HelperId}) [{e.PlayerId}]" : $"{e.Name} [{e.PlayerId}]";

    private string NameOf(int playerId) => MatchHost.Find(_last, playerId) is { } e ? Describe(e) : $"[{playerId}]";
    private static string Side(GameSnapshot game, int side) => string.Join(" + ", game.Entities.Where(e => e.Side == side && !e.IsHelper).Select(Describe));
    private static string Life(GameSnapshot game, int side) => string.Join(" + ", game.Entities.Where(e => e.Side == side && !e.IsHelper).Select(e => e.Life));
}
