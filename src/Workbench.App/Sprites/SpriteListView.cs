using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using Workbench.Formats;

namespace Workbench.App.Sprites;

/// <summary>絵の一覧。スプライトとアニメの画面で同じものを使う。</summary>
public sealed class SpriteListView : DockPanel
{
    private sealed class Row(VisualContext visual, Sprite sprite) : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        public Sprite Sprite { get; private set; } = sprite;
        public string Number => $"{Sprite.Group}, {Sprite.Number}";
        public int Group => Sprite.Group;
        public int Own => Sprite.Number;
        public int X => Sprite.AxisX;
        public int Y => Sprite.AxisY;
        public string Detail => $"{Sprite.Image.Width}×{Sprite.Image.Height}  {(Sprite.IsCopy ? "＝" : Sprite.IsShared ? "" : "●")}";
        public string Note => Sprite.Image is { IsBroken: true, IsTrueColor: false } ? Loc.Current["Spr_Broken"] : Sprite.Image.IsTrueColor ? Loc.Current["Spr_TrueColor"]
            : Loc.Current[Sprite.IsCopy ? "Spr_IsCopy" : Sprite.IsShared ? "Spr_IsShared" : "Spr_IsOwn"] + "\n" + Loc.Current[visual.Sprites?.ShowsAct(Sprite) == true ? "Spr_Changes" : "Spr_Stays"];
        public void Set(Sprite s) { if (ReferenceEquals(s, Sprite)) return; Sprite = s; Notify(); }
        public void Notify() => PropertyChanged?.Invoke(this, new(null));
        public override string ToString() => Number;
    }

    /// <summary>何千枚でも、選び直しを1回で済ませる一覧。押したまま動かすと、通った所までをまとめて選ぶ。</summary>
    internal class Rows : ListBox
    {
        /// <summary>引いて選ぶボタン。</summary>
        protected virtual MouseButton Sweep => MouseButton.Left;
        /// <summary>引いて、2行以上に届いた。</summary>
        protected virtual void OnSwept() { }

        /// <summary>引き始めた行と、今の行。</summary>
        private int _from = -1, _to;
        /// <summary>Ctrl を押して引き始めた時に、残しておくもの。</summary>
        private List<object> _kept = [];
        private bool _isDragging;
        private DispatcherTimer? _edge;

        public void Choose(IEnumerable<object> rows) => SetSelectedItems(rows);
        /// <summary>選び方が変わった時の、今の行。引いている間は届いた行、普段は最後に足した行。</summary>
        public object? Newest(SelectionChangedEventArgs e) => _reached ?? (e.AddedItems.Count > 0 ? e.AddedItems[^1] : null);
        private object? _reached;

        protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
        {
            base.OnPreviewMouseDown(e);
            if (e.ChangedButton != Sweep) return;
            Stop();
            if (SelectionMode != SelectionMode.Extended || e.ClickCount > 1 || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) || e.OriginalSource is not DependencyObject at || ContainerFromElement(at) is not ListBoxItem row) return;
            _from = _to = ItemContainerGenerator.IndexFromContainer(row);
            _kept = Keyboard.Modifiers == ModifierKeys.Control ? [.. SelectedItems.Cast<object>()] : [];
        }

        protected override void OnPreviewMouseMove(MouseEventArgs e)
        {
            base.OnPreviewMouseMove(e);
            if (_from < 0) return;
            if ((Sweep == MouseButton.Left ? e.LeftButton : e.RightButton) != MouseButtonState.Pressed) { Stop(); return; }
            if (!_isDragging)
            {
                if (IndexAt(e.GetPosition(this)) == _from) return;
                // 一覧がマウスをつかんだままだと、元からある動きが、1行だけを選び直してしまう。
                if (!Mouse.Capture((IInputElement)System.Windows.Media.VisualTreeHelper.GetChild(this, 0), CaptureMode.SubTree)) { Stop(); return; }
                _isDragging = true;
                OnSwept();
                _edge = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(50) };
                _edge.Tick += (_, _) => Roll();
                _edge.Start();
            }
            Reach(IndexAt(e.GetPosition(this)));
            e.Handled = true;
        }

        protected override void OnPreviewMouseUp(MouseButtonEventArgs e) { base.OnPreviewMouseUp(e); if (e.ChangedButton == Sweep) Stop(); }
        protected override void OnLostMouseCapture(MouseEventArgs e) { base.OnLostMouseCapture(e); if (_isDragging && !IsMouseCaptureWithin) Stop(); }

        private void Stop()
        {
            var isDragging = _isDragging;
            (_from, _isDragging, _kept) = (-1, false, []);
            _edge?.Stop();
            if (isDragging && IsMouseCaptureWithin) Mouse.Capture(null);
        }

        /// <summary>一覧の外まで引いている間は、その向きへ送り続ける。</summary>
        private void Roll()
        {
            var y = Mouse.GetPosition(this).Y;
            if (y >= 0 && y <= ActualHeight || Items.Count == 0) return;
            var next = Math.Clamp(_to + (y < 0 ? -1 : 1), 0, Items.Count - 1);
            ScrollIntoView(Items[next]);
            Reach(next);
        }

        /// <summary>引いて届いた行まで選ぶ。</summary>
        internal void Reach(int to)
        {
            if (to == _to || _from < 0 || _from >= Items.Count || to < 0 || to >= Items.Count) return;
            _to = to;
            var range = Enumerable.Range(Math.Min(_from, to), Math.Abs(to - _from) + 1).Select(i => Items[i]!);
            _reached = Items[to];
            Choose(_kept.Count == 0 ? range : _kept.Concat(range).Distinct());
            _reached = null;
        }

        protected int IndexAt(Point at)
        {
            var y = Math.Clamp(at.Y, 2, Math.Max(2, ActualHeight - 2));
            if (InputHitTest(new Point(Math.Min(ActualWidth, 80) / 2, y)) is DependencyObject hit && ContainerFromElement(hit) is ListBoxItem row) return ItemContainerGenerator.IndexFromContainer(row);
            // 最後の行より下の、何もない所。
            return ItemContainerGenerator.ContainerFromIndex(Items.Count - 1) is ListBoxItem last && last.TranslatePoint(new Point(0, last.ActualHeight), this).Y <= y ? Items.Count - 1 : _to;
        }
    }

    private readonly VisualContext _visual;
    private readonly SpriteCommands _commands;
    private readonly Rows _list = Ui.Id(new Rows { SelectionMode = SelectionMode.Extended, BorderThickness = default, Background = System.Windows.Media.Brushes.Transparent, AllowDrop = true, HorizontalContentAlignment = HorizontalAlignment.Stretch }, "SpriteList");
    private readonly TextBlock _count = Ui.Plain("SpriteCount"), _reading = Ui.Plain("SpriteProblem");
    private readonly ComboBox _acts = Ui.Id(new ComboBox { Margin = new Thickness(0, 0, 0, 6) }, "SpriteAct");
    private static readonly Column[] Columns =
    [
        new("Spr_Group", nameof(Row.Group), 42, Edit: "SpriteGroup"), new("Spr_Number", nameof(Row.Own), 42, Edit: "SpriteNumber"),
        new("Spr_X", nameof(Row.X), 38, Edit: "SpriteX"), new("Spr_Y", nameof(Row.Y), 38, Edit: "SpriteY"), new("Spr_Size", nameof(Row.Detail), 0, "SubFore"),
    ];
    private List<Row> _rows = [];
    private bool _isShowing;

    public SpriteListView(VisualContext visual, SpriteCommands commands)
    {
        (_visual, _commands, Margin) = (visual, commands, new Thickness(6));
        var jump = Ui.Id(new TextBox { Margin = new Thickness(0, 0, 0, 6) }, "SpriteJump");
        jump.SetBinding(TagProperty, Loc.Bind("Spr_Jump"));
        jump.KeyDown += (_, e) => { if (e.Key == Key.Enter) { _commands.Jump(jump.Text); e.Handled = true; } };
        jump.TextChanged += (_, _) =>
        {
            // 打っている途中で次の絵へ進まないよう、今の絵が合っていれば動かない。
            if (_visual.Sprites?.CurrentSprite is { } s && (jump.Text.Trim() == s.Group.ToString() || jump.Text.Replace(" ", "") == $"{s.Group},{s.Number}")) return;
            _commands.Jump(jump.Text);
        };
        _acts.SelectionChanged += (_, _) => { if (!_isShowing) _visual.UseAct(_acts.SelectedIndex <= 0 ? null : (string)((ComboBoxItem)_acts.SelectedItem).Tag); };
        foreach (UIElement top in new UIElement[] { jump, _acts, _count, _reading, Table.Head(_list, "SpritesHead", Columns) }) { SetDock(top, Dock.Top); Children.Add(top); }
        Children.Add(_list);
        VirtualizingPanel.SetScrollUnit(_list, ScrollUnit.Item);
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _list.ItemTemplate = Ui.Template(() => Table.Row(Columns));
        var style = new Style(typeof(ListBoxItem), (Style)Application.Current.Resources["ListItem"]);
        style.Setters.Add(new Setter(Control.PaddingProperty, default(Thickness))); // 線を隣の行とつなぐ
        style.Setters.Add(new Setter(ToolTipProperty, new Binding(nameof(Row.Note)) { Mode = BindingMode.OneWay }));
        style.Setters.Add(new Setter(System.Windows.Automation.AutomationProperties.NameProperty, new Binding(nameof(Row.Number)) { Mode = BindingMode.OneWay }));
        _list.ItemContainerStyle = style;
        _list.SelectionChanged += OnSelect;
        _list.MouseDoubleClick += (_, e) => { if (e.OriginalSource is FrameworkElement { DataContext: Row }) _commands.SelectGroup(); };
        // 二度押しで同じグループを選んだ直後は、まとめて書き換えないよう開かない。
        Table.OnEdit(_list, (row, name) => { if (_list.SelectedItems.Count == 1) Edit((Row)row, name); });
        _list.PreviewKeyDown += OnKey;
        _list.DragOver += (_, e) => { e.Effects = Dropped(e).Length > 0 && _visual.Sprites is not null ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        _list.Drop += OnDrop;
        _list.ContextMenu = Menu();
        visual.Switched += Fill;
        visual.SpritesChanged += Fill;
        visual.SpriteSelected += ShowSelection;
        visual.ActChanged += () => { _isShowing = true; ShowAct(); _isShowing = false; foreach (var row in _rows) row.Notify(); };
        Loc.Current.PropertyChanged += (_, _) => Fill();
        // 見えていない間に選ばれた絵へ動かす。
        Loaded += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Background, ShowSelection);
        Fill();
    }

    public bool HasFocus => _list.IsKeyboardFocusWithin;

    private void Fill()
    {
        var (doc, character) = (_visual.Sprites, _visual.Character);
        _reading.Text = character is null ? Loc.Current["Visual_None"] : character.IsReadingSprites ? Loc.Current["Code_Reading"] : character.SpriteProblem?.ToString() ?? "";
        _reading.Visibility = _reading.Text.Length > 0 && doc is null ? Visibility.Visible : Visibility.Collapsed;
        _count.Text = doc is null ? "" : Loc.Current.Format("Spr_Count", doc.Items.Count, doc.ReplacedCount);
        _isShowing = true;
        _acts.Items.Clear();
        _acts.Items.Add(new ComboBoxItem { Content = Loc.Current["Spr_ActNone"] });
        foreach (var slot in character?.Palettes ?? []) if (slot.Act is not null) _acts.Items.Add(new ComboBoxItem { Content = Loc.Current.Format("Spr_Act", slot.Name), Tag = slot.Name });
        ShowAct();
        _acts.IsEnabled = _acts.Items.Count > 1;
        var items = doc?.Items ?? [];
        if (items.Count == _rows.Count) for (var i = 0; i < items.Count; i++) _rows[i].Set(items[i]);
        else
        {
            var known = _rows.DistinctBy(r => (object)r.Sprite, ReferenceEqualityComparer.Instance).ToDictionary(r => (object)r.Sprite, ReferenceEqualityComparer.Instance!);
            _rows = [.. items.Select(s => known.Remove(s, out var row) ? row : new Row(_visual, s))];
            _list.ItemsSource = _rows;
        }
        _isShowing = false;
        ShowSelection();
    }

    private void ShowAct() => _acts.SelectedIndex = Math.Max(0, _acts.Items.Cast<ComboBoxItem>().ToList().FindIndex(i => i.Tag is string t && t == _visual.Act?.Name));

    private void ShowSelection()
    {
        if (_isShowing || _visual.Sprites is not { } doc || _rows.Count != doc.Items.Count) return;
        _isShowing = true;
        if (_list.SelectedItems.Count != doc.Selected.Length || !doc.Selected.All(i => _list.SelectedItems.Contains(_rows[i]) || doc.Selected.Length > 500))
            _list.Choose(doc.Selected.Select(i => _rows[i]));
        else if (doc.Selected.Length > 500) _list.Choose(doc.Selected.Select(i => _rows[i]));
        if (doc.Current >= 0 && !_list.IsMouseCaptureWithin) _list.ScrollIntoView(_rows[doc.Current]);
        _isShowing = false;
    }

    private void OnSelect(object sender, SelectionChangedEventArgs e)
    {
        if (_isShowing || _visual.Sprites is not { } doc) return;
        var chosen = _list.SelectedItems.Cast<Row>().ToHashSet();
        var indexes = _rows.Select((r, i) => (r, i)).Where(x => chosen.Contains(x.r)).Select(x => x.i).ToList();
        // 最後に押した絵を、作業欄に出す。
        var current = _list.Newest(e) is Row now ? _rows.IndexOf(now) : indexes.Contains(doc.Current) ? doc.Current : indexes.Count > 0 ? indexes[^1] : -1;
        doc.Select(indexes, current);
    }

    private ContextMenu Menu()
    {
        var menu = new ContextMenu();
        Fill(menu.Items.Add);
        return menu;
    }

    /// <summary>右クリックと、窓の上のメニューの両方に出す。</summary>
    public void Fill(Func<object, int> add)
    {
        foreach (var item in new object[]
        {
            Ui.Item("Edit_Cut", _commands.Cut, "Ctrl+X"), Ui.Item("Edit_Copy", _commands.Copy, "Ctrl+C"), Ui.Item("Spr_Paste", _commands.Paste, "Ctrl+V"),
            Ui.Item("Spr_PasteOver", () => _commands.PasteOver(false)), Ui.Item("Spr_PasteImage", () => _commands.PasteOver(true)), Ui.Item("Spr_PasteColors", _commands.PasteColors), Ui.Item("Spr_Delete", _commands.Delete, "Del"),
            new Separator(), Ui.Item("Spr_Regive", () => EditNow("SpriteGroup")), Ui.Item("Air_Renumber", () => EditNow("SpriteNumber"), "F2", "Spr_NumberNote"), Ui.Item("Spr_ChangeX", () => EditNow("SpriteX")), Ui.Item("Spr_ChangeY", () => EditNow("SpriteY")), Places(),
            new Separator(), Shape(),
            Group("Spr_AddPictures", Ui.Item("Spr_AddLast", _commands.AddLast), Ui.Item("Spr_AddHere", _commands.AddHere), Ui.Item("Spr_ReplacePicture", _commands.ReplaceSelected, note: "Spr_ReplaceNote"), Ui.Item("Spr_ReplaceGroup", _commands.ReplaceGroup, note: "Spr_ReplaceGroupNote"),
                Ui.Item("Spr_ExportTable", _commands.ExportTable, note: "Spr_ExportTableNote"), Ui.Item("Spr_Build", _commands.BuildFromTable, note: "Spr_BuildNote")),
            Group("Spr_Palette", Ui.Item("Spr_Share", _commands.Share, note: "Spr_ShareNote"), Ui.Item("Spr_Unify", _commands.Unify, note: "Spr_UnifyNote"), Ui.Item("Spr_Own", _commands.MakeOwn, note: "Spr_OwnNote"), Ui.Item("Spr_LoadAct", _commands.LoadAct, note: "Spr_LoadActNote"), Ui.Item("Spr_SaveAct", _commands.SaveAct)),
            Group("Spr_Tidy", Ui.Item("Spr_Import", () => new SpriteImport(_visual, this).Start(), note: "Spr_ImportNote"), Ui.Item("Spr_Check", () => SpriteCheck.Show(_visual, this)), Ui.Item("Spr_Regroup", () => Regroup.Show(_visual, this)), Ui.Item("Spr_Sort", _commands.Sort)),
            new Separator(), Ui.Item("Spr_SelectAll", _commands.SelectAll, "Ctrl+A"), Ui.Item("Spr_SelectGroup", _commands.SelectGroup), Ui.Item("Spr_SelectShared", _commands.SelectShared), Ui.Item("Spr_SelectSame", _commands.SelectSame), Ui.Item("Spr_NextOwn", _commands.NextOwn),
            new Separator(), Ui.Item("Spr_SortChosen", () => _commands.SortChosen(false)), Ui.Item("Spr_SortNumbers", () => _commands.SortChosen(true)),
            new Separator(), Ui.Item("Spr_ToAnim", _commands.AddToAnim), Ui.Item("Spr_WhereUsed", WhereUsed), Ui.Item("Spr_Export", () => _commands.Export()), Ui.Item("Spr_ExportSame", () => _commands.Export(true), note: "Spr_ExportSameNote"),
        }) add(item);
    }

    private static MenuItem Group(string key, params MenuItem[] items)
    {
        var group = Ui.Id(new MenuItem(), key);
        group.SetBinding(HeaderedItemsControl.HeaderProperty, Loc.Bind(key));
        foreach (var item in items) group.Items.Add(item);
        return group;
    }

    private MenuItem Shape() => Group("Spr_Shape",
        Ui.Item("Spr_Crop", _commands.Crop, note: "Spr_CropNote"), Ui.Item("Spr_Pad", () => PadView.Show(_visual, _commands, this), note: "Spr_PadNote"), Ui.Item("Spr_Resize", () => SpriteShape.Resize(_visual, _commands, this), note: "Spr_ResizeNote"),
        Ui.Item("Spr_FlipX", () => _commands.Flip(false)), Ui.Item("Spr_FlipY", () => _commands.Flip(true)), Ui.Item("Spr_TurnLeft", () => _commands.Rotate(false)), Ui.Item("Spr_TurnRight", () => _commands.Rotate(true)));

    private MenuItem Places() => Group("Spr_AxisQuick", [.. "↖↑↗←・→↙↓↘".Select((mark, i) =>
    {
        var item = Ui.Id(new MenuItem { Header = mark.ToString() }, $"Axis{i % 3}{i / 3}");
        item.Click += (_, _) => _commands.PlaceAxis(i % 3, i / 3);
        return item;
    })]);

    /// <summary>メニューから開いた時は、メニューが閉じてから。先に出すと、閉じる時に入力欄から外れる。</summary>
    private void EditNow(string name) => Dispatcher.BeginInvoke(DispatcherPriority.Input, () => { if (_visual.Sprites is { Current: >= 0 } doc) Edit(_rows[doc.Current], name); });

    /// <summary>選んだ絵すべてに効く。番号は、打った番号から順に付ける。</summary>
    private void Edit(Row row, string name)
    {
        if (_visual.Sprites is not { } doc) return;
        // ほかの行を押して決めた時は、その行が選ばれた後に変える。相手は今のうちに控える。
        var chosen = doc.Selected;
        var was = name switch { "SpriteGroup" => row.Group, "SpriteNumber" => row.Own, "SpriteX" => row.X, _ => row.Y };
        Table.Edit(_list, row, name, was.ToString(), text =>
        {
            if (!int.TryParse(text, out var value)) return;
            Dispatcher.BeginInvoke(() =>
            {
                var items = doc.Items.ToList();
                for (var k = 0; k < chosen.Length; k++)
                {
                    if (chosen[k] >= items.Count) break;
                    var (s, v) = (items[chosen[k]], SpriteCommands.Short(name == "SpriteNumber" ? SpriteCommands.Short(value) + k : value));
                    items[chosen[k]] = name switch { "SpriteGroup" => s with { Group = v }, "SpriteNumber" => s with { Number = v }, "SpriteX" => s with { AxisX = v }, _ => s with { AxisY = v } };
                }
                doc.Apply(items);
            });
        }, name == "SpriteNumber" ? "Spr_NumberNote" : null);
    }

    private void WhereUsed()
    {
        if (_visual.Sprites?.CurrentSprite is { } s) new ReferencesWindow(_visual.Code, ReferenceKind.Sprite, $"{s.Group}, {s.Number}", () => _visual.Go("code")) { Owner = Window.GetWindow(this) }.Show();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox) return;
        switch (Keyboard.Modifiers, e.Key)
        {
            case (ModifierKeys.Control, Key.A): _commands.SelectAll(); break;
            case (ModifierKeys.Control, Key.X): _commands.Cut(); break;
            case (ModifierKeys.Control, Key.C): _commands.Copy(); break;
            case (ModifierKeys.Control, Key.V): _commands.Paste(); break;
            case (ModifierKeys.None, Key.Delete): _commands.Delete(); break;
            case (ModifierKeys.None, Key.F2): EditNow("SpriteNumber"); break;
            default: return;
        }
        e.Handled = true;
    }

    private static string[] Dropped(DragEventArgs e) => e.Data.GetData(DataFormats.FileDrop) is string[] files ? [.. files.Where(f => ImageFiles.IsPicture(f) || SpriteTable.IsTable(f)).Order(StringComparer.OrdinalIgnoreCase)] : [];

    /// <summary>選んでいる絵の上に落とせば置き換え、ほかの絵の上ならその下に入れる。</summary>
    private void OnDrop(object sender, DragEventArgs e)
    {
        if (_visual.Sprites is not { } doc || Dropped(e) is not { Length: > 0 } files) return;
        var at = e.OriginalSource is FrameworkElement { DataContext: Row row } ? _rows.IndexOf(row) : -1;
        e.Handled = true;
        // 落とした側のソフトを待たせないよう、受け取ってから読む。
        Dispatcher.BeginInvoke(() =>
        {
            if (files.FirstOrDefault(SpriteTable.IsTable) is { } table) _commands.Build(table);
            else if (at >= 0 && doc.Selected.Contains(at)) _commands.Replace(files, doc.Selected);
            else _commands.Add(files, at < 0 ? doc.Items.Count : at + 1);
        });
    }
}
