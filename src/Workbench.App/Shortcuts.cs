using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;

namespace Workbench.App;

/// <summary>1回の押し方。設定には「Ctrl+OemQuestion」のように、キーボードの種類で変わらない名前で残す。</summary>
public readonly record struct Press(Key Key, ModifierKeys Modifiers = ModifierKeys.None)
{
    // 変換中のキーは Key.ImeProcessed のまま比べる。日本語を打っている間のF9 (英数字への変換) を取らないようにする。
    public static Press Of(KeyEventArgs e) => new(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers);

    public static Press? Parse(string? text)
    {
        var modifiers = ModifierKeys.None;
        var parts = (text ?? "").Split('+');
        foreach (var part in parts[..^1])
        {
            if (Array.IndexOf(Names, part) is var at && at < 0) return null;
            modifiers |= Order[at];
        }
        return Enum.TryParse<Key>(parts[^1], out var key) && !int.TryParse(parts[^1], out _) && new Press(key, modifiers) is var press && (press.IsUsable || press.IsUsableNear) ? press : null;
    }

    private static readonly ModifierKeys[] Order = [ModifierKeys.Control, ModifierKeys.Alt, ModifierKeys.Shift];
    private static readonly string[] Names = ["Ctrl", "Alt", "Shift"];

    // 同じ番号に2つの名前があるので、決まった方で残す。
    public override string ToString() => Mark(Key switch { Key.PageUp => "PageUp", Key.PageDown => "PageDown", _ => Key.ToString() });

    /// <summary>画面に出す名前。</summary>
    public string Shown => Mark(Key switch
    {
        >= Key.D0 and <= Key.D9 => ((char)('0' + (Key - Key.D0))).ToString(),
        Key.Scroll => "ScrollLock",
        Key.PageUp => "PageUp",
        Key.PageDown => "PageDown",
        _ when Key.ToString().StartsWith("Oem", StringComparison.Ordinal) && MapVirtualKey(KeyInterop.VirtualKeyFromKey(Key), 2) is > 32 and < 127 and var sign => ((char)sign).ToString(),
        _ => Key.ToString(),
    });

    private string Mark(string key)
    {
        var modifiers = Modifiers;
        return string.Concat(Names.Where((_, i) => modifiers.HasFlag(Order[i])).Select(n => n + "+")) + key;
    }

    private bool IsFunction => Key is >= Key.F1 and <= Key.F24 or Key.Pause or Key.Scroll;

    /// <summary>文字を打つ、カーソルを動かす、窓を閉じるなど、ほかの働きを失わせないキーか。</summary>
    public bool IsUsable => !Modifiers.HasFlag(ModifierKeys.Windows) && this != new Press(Key.F4, ModifierKeys.Alt)
        && (IsFunction || (Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) != 0
            && !(Modifiers == ModifierKeys.Control && Key is Key.C or Key.X or Key.V or Key.A) && !(Modifiers == ModifierKeys.Alt && Key == Key.Space)
            && Key is >= Key.A and <= Key.Z or >= Key.D0 and <= Key.D9 or >= Key.NumPad0 and <= Key.Divide or Key.Space or >= Key.Oem1 and <= Key.Oem3 or >= Key.Oem4 and <= Key.Oem8 or Key.Oem102);

    /// <summary>1つだけで押しても、マウスを近づけた時だけ働くものになら使えるキーか。</summary>
    public bool IsUsableNear => (Modifiers & (ModifierKeys.Windows | ModifierKeys.Alt)) == 0 && Key is Key.PageUp or Key.PageDown or Key.Up or Key.Down or Key.Insert or Key.Add or Key.Subtract;

    /// <summary>
    /// MUGENが試合中に自分で使うキーか。説明書 (readme.txt) と、試合中のキーを調べる処理 (0x420FDD から) で確かめた。
    /// F1とCtrl+F1のように、修飾キーを替えても別の働きがあるので、ファンクションキーは組み合わせによらない。
    /// </summary>
    public bool IsEngineKey => Key is >= Key.F1 and <= Key.F5 or Key.F8 or Key.F12 or Key.Pause or Key.Scroll or Key.Space
        || Modifiers.HasFlag(ModifierKeys.Control) && Key is Key.C or Key.D or Key.F or Key.I or Key.L or Key.S or Key.T or Key.V or >= Key.D1 and <= Key.D4;

    [DllImport("user32", EntryPoint = "MapVirtualKeyW")] private static extern uint MapVirtualKey(int code, uint type);
}

/// <summary>利用者が決められるキー。画面に出すキーの名前も、すべてここから取る。</summary>
public sealed class Shortcuts : INotifyPropertyChanged
{
    /// <param name="Name">働きの名前の文字列。</param>
    public sealed record Entry(string Id, string Name, Press Usual);

    public const string Record = "Record", ZoomIn = "ZoomIn", ZoomOut = "ZoomOut";

    public static readonly Entry[] All =
    [
        new(Record, "Key_Record", new(Key.F9)),
        new("Gather", "Menu_Gather", new(Key.F8)),
        new("Open", "Code_OpenCharacter", new(Key.O, ModifierKeys.Control)),
        new("Save", "Tool_Save", new(Key.S, ModifierKeys.Control)),
        new("Undo", "Tool_Undo", new(Key.Z, ModifierKeys.Control)),
        new("Redo", "Edit_Redo", new(Key.Y, ModifierKeys.Control)),
        new("History", "His_Title", new(Key.H, ModifierKeys.Control)),
        new("Find", "Edit_Find", new(Key.F, ModifierKeys.Control)),
        new("Next", "Code_Next", new(Key.F3)),
        new("Previous", "Code_Previous", new(Key.F3, ModifierKeys.Shift)),
        new("Comment", "Edit_Comment", new(Key.OemQuestion, ModifierKeys.Control)),
        new("Suggest", "Key_Suggest", new(Key.Space, ModifierKeys.Control)),
        new(ZoomIn, "Key_ZoomIn", new(Key.PageUp)),
        new(ZoomOut, "Key_ZoomOut", new(Key.PageDown)),
    ];

    public static Shortcuts Current { get; } = new();

    private Dictionary<string, string> _own = [];

    private Shortcuts() => Loc.Current.PropertyChanged += (_, _) => Tell();

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>設定の窓で、決めるキーが押されるのを待っている。その間は、どのキーも働かせない。</summary>
    public bool IsChoosing { get; set; }

    /// <param name="own">初期値から変えたものだけ。</param>
    public void Use(Dictionary<string, string> own)
    {
        _own = new(own);
        Tell();
    }

    private void Tell() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(Binding.IndexerName));

    public static Press Of(string id, Dictionary<string, string> own) => Press.Parse(own.GetValueOrDefault(id)) is { } press && IsUsable(id, press) ? press : All.First(i => i.Id == id).Usual;

    public static bool IsUsable(string id, Press press) => press.IsUsable || id is ZoomIn or ZoomOut && press.IsUsableNear;

    public Press Of(string id) => Of(id, _own);

    /// <summary>キーの名前。「Next Code_Next」のように文字列の名前を続けると、キーの名前を入れた文にする。</summary>
    public string this[string what]
    {
        get
        {
            var at = what.IndexOf(' ');
            if (at < 0) return Of(what).Shown;
            var (key, text) = (Of(what[..at]).Shown, Loc.Current[what[(at + 1)..]]);
            return text.Contains("{0}") ? string.Format(text, key) : $"{text} ({key})";
        }
    }

    /// <summary>押されたキーの働き。なければ null。</summary>
    public string? Find(KeyEventArgs e)
    {
        if (IsChoosing) return null;
        var press = Press.Of(e);
        return All.FirstOrDefault(i => Of(i.Id) == press)?.Id;
    }

    public static Binding Bind(string what) => new($"[{what}]") { Source = Current, Mode = BindingMode.OneWay };
}

/// <summary>XAMLで {l:K Open} と書くと、今決めてあるキーの名前になる。Text を付けると、それを入れた文になる。</summary>
public sealed class KExtension(string id) : MarkupExtension
{
    public string? Text { get; set; }

    public override object ProvideValue(IServiceProvider services) => Shortcuts.Bind(Text is null ? id : id + " " + Text).ProvideValue(services);
}
