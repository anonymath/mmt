using Workbench.Formats;

namespace Workbench.App.Sprites;

/// <summary>選んだ枠だけ、今のコマの枠すべて、選んだコマの枠すべて。</summary>
public enum BoxScope { Picked, Frame, Frames }

/// <summary>アニメとコマと判定への操作。</summary>
public sealed class AnimCommands(VisualContext visual)
{
    /// <summary>枠を動かしたり形を変えたりする相手。</summary>
    public BoxScope Scope { get; set { field = value; ScopeChanged?.Invoke(); } }
    public event Action? ScopeChanged;
    /// <summary>隠している種類の枠は、まとめて変える相手に入れない。</summary>
    public bool ShowsAttack { get; set; } = true;
    public bool ShowsHurt { get; set; } = true;
    /// <summary>絵を動かす時に、そのコマの枠も動かす。</summary>
    public bool MovesBoxes { get; set; }

    private readonly List<(AirElement Element, IReadOnlyList<AirBox> Attack, IReadOnlyList<AirBox> Hurt)> _frames = [];
    private List<(IReadOnlyList<AirBox> Attack, IReadOnlyList<AirBox> Hurt)> _boxes = [];

    private AirDocument? Doc => visual.Anims;

    // ---- アニメ ----

    private int FreeAction(int from)
    {
        var used = Doc!.Actions.Select(a => a.Number).ToHashSet();
        while (used.Contains(from)) from++;
        return from;
    }

    /// <summary>今のアニメの下に、選んでいる絵で新しいアニメを作る。</summary>
    public void Add()
    {
        if (Doc is not { } d) return;
        d.Refresh();
        var chosen = visual.Sprites is { } s ? s.Selected.Select(i => s.Items[i]).ToList() : [];
        var lines = chosen.Select(x => AirBlock.Format(new(x.Group, x.Number, 0, 0, 5, "", ""))).ToList();
        if (lines.Count == 0) lines.Add(AirBlock.Format(new(0, 0, 0, 0, 5, "", "")));
        d.Add(FreeAction(d.Current is { } now ? now.Number + 1 : chosen.FirstOrDefault()?.Group ?? 0), lines);
    }

    public void Duplicate()
    {
        if (Doc is not { } d) return;
        d.Refresh();
        Insert(d, Taken(d));
    }

    private static List<(int Number, string[] Lines, string? Name)> Taken(AirDocument d) => d.Current is null ? [] : [.. d.Chosen.Select(i => d.Actions[i]).Select(a => (a.Number, d.Body(a), (string?)a.Name))];

    /// <summary>選んだアニメの下に入れる。番号がもう使われていれば、その後ろの空いている番号にする。</summary>
    private static void Insert(AirDocument d, List<(int Number, string[] Lines, string? Name)> actions)
    {
        var used = d.Actions.Select(a => a.Number).ToHashSet();
        int Free(int number) { while (!used.Add(number)) number++; return number; }
        d.AddAll([.. actions.Select(a => (Free(a.Number), a.Lines.AsEnumerable(), a.Name))], d.Actions.Count > 0 ? d.Actions[d.Chosen[^1]].LastLine : d.File.Document.LineCount);
    }

    public void Copy()
    {
        if (Doc is not { Current: not null } d) return;
        d.Refresh();
        visual.CopiedAnims.Clear();
        visual.CopiedAnims.AddRange(Taken(d));
    }

    public void Cut() { Copy(); Doc?.Remove(); }

    public void Paste()
    {
        if (Doc is not { } d || visual.CopiedAnims.Count == 0) return;
        d.Refresh();
        Insert(d, visual.CopiedAnims);
    }

    /// <summary>選んだアニメの中身を、コピーしたものに替える。番号は残す。1つだけ選んでいれば、そこから下へ順に。</summary>
    public void PasteOver()
    {
        if (Doc is not { Current: not null } d || visual.CopiedAnims.Count == 0) return;
        d.Refresh();
        d.Overwrite(visual.CopiedAnims.ConvertAll(a => a.Lines), d.Chosen.Length > 1 ? d.Chosen : [.. Enumerable.Range(d.Index, visual.CopiedAnims.Count).Where(i => i < d.Actions.Count)]);
    }

    /// <summary>選んだアニメの番号を、最初のものの番号から順に付け直す。選んでいないアニメの番号は飛ばす。</summary>
    public void Tidy()
    {
        if (Doc is not { Current: not null } d) return;
        d.Refresh();
        var used = d.Actions.Where((_, i) => !d.Chosen.Contains(i)).Select(a => a.Number).ToHashSet();
        var next = d.Actions[d.Chosen[0]].Number;
        d.Renumber((_, _) => { while (!used.Add(next)) next++; return next; });
    }

    public void Delete()
    {
        if (Doc is { Current: { } now } d && App.Ask(d.Chosen.Length > 1 ? new Message("Air_ConfirmDeleteMany", d.Chosen.Length) : new Message("Air_ConfirmDelete", now.Number))) d.Remove();
    }

    // ---- コマ ----

    private void Frames(Func<AirElement, AirElement> change, object? step = null)
    {
        if (Doc is not { Frame: not null } d) return;
        d.Edit(b => { foreach (var i in d.Selected) b.Set(i, change(d.Current!.Frames[i].Element)); }, step: step);
    }

    public void Change(Func<AirElement, AirElement> change, object? step = null) => Frames(change, step);

    /// <summary>選び方に関係なく、このコマだけを変える。</summary>
    public void ChangeAt(int frame, Func<AirElement, AirElement> change)
    {
        if (Doc is { Current: { } a } d && frame < a.Frames.Count) d.Edit(b => b.Set(frame, change(a.Frames[frame].Element)));
    }

    /// <summary>コマを、判定ごと、この場所へ動かす。前か後ろにはみ出す時は、端まで。</summary>
    public void MoveFrame(int from, int to)
    {
        if (Doc is not { Current: { } a } d || from >= a.Frames.Count) return;
        to = Math.Clamp(to, 0, a.Frames.Count - 1);
        d.Edit(b =>
        {
            for (var i = from; i < to; i++) b.SwapWithNext(i);
            for (var i = from; i > to; i--) b.SwapWithNext(i - 1);
        }, to);
    }

    /// <summary>今のコマが置いてある所を見せる。</summary>
    public event Action? PlaceAsked;
    public void ShowPlace() => PlaceAsked?.Invoke();

    public void Move(int dx, int dy)
    {
        if (dx == 0 && dy == 0 || Doc is not { Frame: not null } d) return;
        d.Edit(b =>
        {
            foreach (var i in d.Selected)
            {
                var f = d.Current!.Frames[i];
                b.Set(i, f.Element with { X = f.Element.X + dx, Y = f.Element.Y + dy });
                if (MovesBoxes) foreach (var kind in Kinds) b.SetBoxes(i, kind, [.. f.Boxes(kind).Select(x => x.Moved(dx, dy))]);
            }
        });
    }

    public void CopyFrames()
    {
        if (Doc is not { Frame: not null } d) return;
        _frames.Clear();
        _frames.AddRange(d.Selected.Select(i => d.Current!.Frames[i]).Select(f => (f.Element, f.Attack, f.Hurt)));
    }

    /// <summary>コピーしたコマを、判定ごと、選んだコマの下に入れる。</summary>
    public void PasteFrames()
    {
        if (Doc is not { Current: { } a } d || _frames.Count == 0) return;
        var at = a.Frames.Count == 0 ? 0 : d.Selected[^1] + 1;
        d.Edit(b =>
        {
            for (var k = 0; k < _frames.Count; k++)
            {
                b.Insert(at + k, _frames[k].Element, null);
                b.SetBoxes(at + k, BoxKind.Attack, _frames[k].Attack);
                b.SetBoxes(at + k, BoxKind.Hurt, _frames[k].Hurt);
            }
        }, at, Enumerable.Range(at, _frames.Count));
    }

    /// <summary>選んだコマの下に、同じコマを足す。</summary>
    public void AddFrame()
    {
        if (Doc is not { Current: { } a } d) return;
        if (a.Frames.Count == 0)
        {
            var s = visual.Sprites?.CurrentSprite;
            d.Edit(b => b.Insert(0, new(s?.Group ?? 0, s?.Number ?? 0, 0, 0, 5, "", ""), null), 0);
            return;
        }
        var chosen = d.Selected;
        var at = chosen[^1] + 1;
        d.Edit(b =>
        {
            // 選んだコマより後ろに入れるので、元のコマの番号は変わらない。
            for (var k = 0; k < chosen.Length; k++) b.Insert(at + k, a.Frames[chosen[k]].Element, chosen[k]);
        }, at, Enumerable.Range(at, chosen.Length));
    }

    public void DeleteFrames()
    {
        if (Doc is not { Frame: not null } d) return;
        var chosen = d.Selected;
        d.Edit(b => { foreach (var i in chosen.Reverse()) b.Remove(i); }, Math.Max(0, chosen[0] - (chosen[0] >= d.Current!.Frames.Count - chosen.Length ? 1 : 0)));
    }

    /// <summary>選んだコマを、1つ前か後ろへ動かす。</summary>
    public void Shift(int way)
    {
        if (Doc is not { Frame: not null } d) return;
        var chosen = d.Selected;
        if (way < 0 ? chosen[0] == 0 : chosen[^1] == d.Current!.Frames.Count - 1) return;
        var current = d.FrameIndex + way;
        d.Edit(b => { foreach (var i in way < 0 ? chosen : [.. chosen.Reverse()]) b.SwapWithNext(way < 0 ? i - 1 : i); }, current, chosen.Select(i => i + way));
    }

    public void ToggleLoop() { if (Doc is { Frame: not null } d) d.Edit(b => b.ToggleLoopStart(d.FrameIndex)); }

    // ---- 判定 ----

    private static readonly BoxKind[] Kinds = [BoxKind.Attack, BoxKind.Hurt];

    private bool IsTarget(AirDocument d, BoxKind kind, int index) => Scope == BoxScope.Picked ? d.Picked.Contains((kind, index)) : kind == BoxKind.Attack ? ShowsAttack : ShowsHurt;
    public bool HasTarget => Doc is { Frame: not null } d && (Scope != BoxScope.Picked || d.Box is not null);

    /// <param name="change">null を返した枠は消す。</param>
    private void ChangeBoxes(Func<AirBox, AirBox?> change)
    {
        if (Doc is not { Frame: not null } d || !HasTarget) return;
        d.Edit(b =>
        {
            foreach (var i in Scope == BoxScope.Frames ? d.Selected : [d.FrameIndex])
                foreach (var kind in Kinds)
                {
                    var before = d.Current!.Frames[i].Boxes(kind);
                    List<AirBox> after = [.. before.Select((x, k) => IsTarget(d, kind, k) ? change(x) : x).OfType<AirBox>()];
                    if (!after.SequenceEqual(before)) b.SetBoxes(i, kind, after);
                }
        });
    }

    public void MoveBoxes(int dx, int dy) => ChangeBoxes(b => b.Moved(dx, dy));

    /// <summary>枠を回して伸び縮みさせる。枠は傾けられないので、回した形を囲む枠にする。</summary>
    /// <param name="angle">AngleDraw と同じ向き。</param>
    /// <param name="aroundAxis">軸を中心にする。違えば、それぞれの枠の真ん中。</param>
    public void Reshape(double across, double down, int angle, bool aroundAxis)
    {
        var (sin, cos) = Math.SinCos(angle * Math.PI / 180);
        ChangeBoxes(b =>
        {
            var (cx, cy) = aroundAxis ? (0, 0) : ((b.Left + b.Right) / 2.0, (b.Top + b.Bottom) / 2.0);
            var points = new[] { (b.Left, b.Top), (b.Right, b.Top), (b.Left, b.Bottom), (b.Right, b.Bottom) }.Select(p =>
            {
                var (x, y) = ((p.Item1 - cx) * across, (p.Item2 - cy) * down);
                return (X: cx + x * cos + y * sin, Y: cy + y * cos - x * sin);
            }).ToList();
            static int Whole(double v) => (int)Math.Round(v, MidpointRounding.AwayFromZero);
            return new(Whole(points.Min(p => p.X)), Whole(points.Min(p => p.Y)), Whole(points.Max(p => p.X)), Whole(points.Max(p => p.Y)));
        });
    }

    /// <summary>選んだ枠か、選んだコマの枠すべてを控える。</summary>
    public void CopyBoxes()
    {
        if (Doc is not { Frame: { } frame } d) return;
        IReadOnlyList<AirBox> Of(BoxKind kind) => [.. frame.Boxes(kind).Where((_, k) => d.Picked.Contains((kind, k)))];
        _boxes = Scope == BoxScope.Picked && d.Picked.Count > 0 ? [(Of(BoxKind.Attack), Of(BoxKind.Hurt))]
            : [.. (Scope == BoxScope.Frame ? [d.FrameIndex] : d.Selected).Select(i => d.Current!.Frames[i]).Select(f => (f.Attack, f.Hurt))];
    }

    /// <summary>選んだコマへ順に貼る。1コマだけ選んでいれば、そこから下へ、コピーしたコマの数だけ。</summary>
    /// <param name="isReplaced">前からある枠を消す。</param>
    public void PasteBoxes(bool isReplaced)
    {
        if (Doc is not { Frame: not null } d || _boxes.Count == 0) return;
        var frames = d.Current!.Frames;
        var targets = d.Selected.Length > 1 ? d.Selected : [.. Enumerable.Range(d.Selected[0], _boxes.Count).Where(i => i < frames.Count)];
        d.Edit(b =>
        {
            for (var k = 0; k < targets.Length; k++)
            {
                var (attack, hurt) = _boxes[k % _boxes.Count];
                b.SetBoxes(targets[k], BoxKind.Attack, isReplaced ? attack : [.. frames[targets[k]].Attack, .. attack]);
                b.SetBoxes(targets[k], BoxKind.Hurt, isReplaced ? hurt : [.. frames[targets[k]].Hurt, .. hurt]);
            }
        });
    }

    /// <summary>今の絵の大きさに合わせた枠を足す。</summary>
    /// <param name="drawn">マウスで描いた枠。</param>
    public void AddBox(BoxKind kind, AirBox? drawn = null)
    {
        if (Doc is not { Frame: { } frame } d) return;
        var box = new AirBox(-20, -80, 20, 0);
        if (drawn is not null) box = drawn;
        else if (visual.Sprites?.Find(frame.Element.Group, frame.Element.Number) is { } s)
        {
            var (left, top) = (frame.Element.X - s.AxisX, frame.Element.Y - s.AxisY);
            var (w, h) = (s.Image.Width, s.Image.Height);
            // 食らい判定は絵の8割、攻撃判定は前の半分。
            box = kind == BoxKind.Hurt ? new(left + w / 10, top + h / 10, left + w * 9 / 10, top + h) : new(left + w / 2, top + h / 4, left + w, top + h / 2);
        }
        var index = frame.Boxes(kind).Count;
        d.Edit(b => { foreach (var i in d.Selected) b.SetBoxes(i, kind, [.. d.Current!.Frames[i].Boxes(kind), box]); });
        d.SelectBox((kind, index));
    }

    public void ChangeBox(Func<AirBox, AirBox> change)
    {
        if (Doc is not { Frame: { } frame, Box: { } box } d) return;
        var boxes = frame.Boxes(box.Kind).ToList();
        boxes[box.Index] = change(boxes[box.Index]);
        d.Edit(b => b.SetBoxes(d.FrameIndex, box.Kind, boxes));
    }

    public void Grow(int by) => ChangeBoxes(b => b.Right - b.Left + by * 2 < 1 || b.Bottom - b.Top + by * 2 < 1 ? b : new(b.Left - by, b.Top - by, b.Right + by, b.Bottom + by));

    /// <summary>真ん中を軸に、縦と横を入れ替える。</summary>
    public void Turn() => ChangeBoxes(b =>
    {
        var (w, h, x, y) = (b.Right - b.Left, b.Bottom - b.Top, b.Left + b.Right, b.Top + b.Bottom);
        var (left, top) = ((int)Math.Floor((x - h) / 2.0), (int)Math.Floor((y - w) / 2.0));
        return new(left, top, left + h, top + w);
    });

    public void DeleteBox()
    {
        var isMany = Doc?.Picked.Count > 1 || Scope != BoxScope.Picked;
        ChangeBoxes(_ => null);
        // 残った枠が、同じ番号になって選ばれたままにならないようにする。
        if (isMany) Doc?.SelectBox(null);
    }

    /// <summary>それぞれ1つ前のコマと同じ判定にする。</summary>
    public void CopyFromBefore()
    {
        if (Doc is not { Frame: not null } d || d.Selected[^1] == 0) return;
        var first = d.Selected[0] == 0 ? 0 : d.Selected[0] - 1;
        var from = d.Current!.Frames[first];
        d.Edit(b => { foreach (var i in d.Selected) { b.SetBoxes(i, BoxKind.Attack, from.Attack); b.SetBoxes(i, BoxKind.Hurt, from.Hurt); } });
    }

    /// <summary>今のコマの判定を、このアニメのすべてのコマに使う。枠を選んでいれば、その種類だけ。</summary>
    public void CopyToAll()
    {
        if (Doc is not { Frame: { } frame } d) return;
        var kind = d.Box?.Kind;
        d.Edit(b =>
        {
            if (kind != BoxKind.Hurt) b.SetAllBoxes(BoxKind.Attack, frame.Attack);
            if (kind != BoxKind.Attack) b.SetAllBoxes(BoxKind.Hurt, frame.Hurt);
        });
    }
}
