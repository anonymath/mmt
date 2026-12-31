using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text;
using Workbench.Debug;

namespace Workbench.App;

/// <summary>起きたエラー1件。</summary>
public sealed class ErrorEntry(Diagnosis diagnosis, WarningCount? count, int match) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public Diagnosis Diagnosis => diagnosis;
    public ErrorCapture Capture => diagnosis.Capture;
    /// <summary>何回目の起動で起きたか。</summary>
    public int Run => match;
    public bool IsWarning => Capture.Kind == ProblemKind.Warning;
    public bool IsCertain => diagnosis.IsCertain;

    public string Title => Loc.Current[Capture.Kind == ProblemKind.ErrorDialog && Capture.GameTime is null ? "Err_LoadError" : "Err_" + Capture.Kind];

    /// <summary>警告は数が多いので、一覧で見分けられるよう文面も添える。</summary>
    public string ListTitle => IsWarning ? $"{Title}  {Capture.Text.Split('\n')[^1].Trim()}" : Title;
    public string When => (Capture.GameTime is { } time ? Loc.Current.Format("Err_When", match, time) : Loc.Current.Format("Err_WhenLoading", match))
        + (count is null ? "" : " " + Loc.Current.Format("Err_Times", count.Count));
    public string Where => diagnosis.Site is { } site ? Place(site) : Loc.Current["Err_NoSite"];
    public string Certainty => IsCertain ? Loc.Current["Err_Certain"]
        : diagnosis.Site is null ? Loc.Current["Err_Unknown"] : Loc.Current.Format("Err_Candidates", diagnosis.Others.Count + 1);

    public static string Place(SourceSite site) => site.Line is { } line ? Loc.Current.Format("Err_Place", site.File, line) : site.File;
    public static string Why(Reason reason) => Loc.Current.Format("Why_" + reason.Rule, reason.Values);
    public static string Fix(Reason reason) => Loc.Current.Format("Fix_" + reason.Rule, reason.Values);

    /// <summary>実行していたキャラ。消えたヘルパーなどで名前がわからない時は null。</summary>
    public string? Actor => Capture.Actor is { } actor ? MatchLog.Describe(actor) : null;

    /// <summary>MUGENが出した文面。文面のない落ち方なら、例外の番号と場所。</summary>
    public string EngineText => Capture.Fault is { } f ? $"{f.Code:X8}  {f.Address:X8}" + (f.Target is { } to ? $"  {(f.IsWrite ? "write" : "read")} {to:X8}" : "") : Capture.Text.Trim();

    /// <summary>回数と言語を反映し直す。</summary>
    public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));

    /// <summary>ほかの人に渡せる形の文。</summary>
    public string ToText()
    {
        var text = new StringBuilder().AppendLine($"{Title}  {When}  ({Certainty})").AppendLine(Where);
        if (diagnosis.Site is { } site)
        {
            if (site.Header is { } header) text.AppendLine(header);
            if (site.State is { } state) text.AppendLine($"{Loc.Current["Err_State"]}: {state}");
            if (site.Index is { } index) text.AppendLine($"{Loc.Current["Err_Controller"]}: {Loc.Current.Format("Err_Nth", index + 1, site.Controller)}");
        }
        if (Actor is not null) text.AppendLine($"{Loc.Current["Err_Actor"]}: {Actor}");
        text.AppendLine(Why(diagnosis.Reason)).AppendLine($"{Loc.Current["Err_Fix"]}: {Fix(diagnosis.Reason)}");
        if (EngineText.Length > 0) text.AppendLine().AppendLine(EngineText);
        foreach (var other in diagnosis.Others) text.AppendLine($"- {Place(other.Site)}  {Why(other.Reason)}");
        return text.ToString();
    }
}

/// <summary>起きたエラーの一覧。ファイルを調べる作業は裏で行い、結果を画面のスレッドで加える。</summary>
public sealed class ErrorLog(Action<Action> post)
{
    /// <summary>直前の試合の値は大きいので、新しいものだけ全部を持つ。</summary>
    private const int Whole = 50, KeptFrames = 10;
    private readonly BlockingCollection<Action> _work = [];
    private Thread? _worker;

    public ObservableCollection<ErrorEntry> Items { get; } = [];

    /// <summary>これを超えたら、古いものから消す。</summary>
    public int Limit { get; set { field = value; while (Items.Count > value) Items.RemoveAt(Items.Count - 1); } } = 1000;

    /// <summary>画面に詳しく出している1件。</summary>
    public ErrorEntry? Selected { get; private set; }

    /// <summary>コードに出している場所。ほかの候補を選ぶと変わる。</summary>
    public SourceSite? Shown { get; private set; }

    public event Action? SelectionChanged;

    /// <summary>警告以外が加わった。</summary>
    public event Action<ErrorEntry>? Failed;

    public void Select(ErrorEntry? entry)
    {
        if (entry == Selected) return;
        (Selected, Shown) = (entry, entry?.Diagnosis.Site);
        SelectionChanged?.Invoke();
    }

    public void Show(SourceSite site)
    {
        Shown = site;
        SelectionChanged?.Invoke();
    }

    public void Clear()
    {
        Items.Clear();
        Select(null);
    }

    /// <summary>見張りのスレッドから呼べる。MUGENを待たせないよう、すぐに戻る。</summary>
    public void Add(Diagnoser diagnoser, ErrorCapture capture, WarningCount? count, int match)
    {
        if (_worker is null)
        {
            _worker = new Thread(() => { foreach (var work in _work.GetConsumingEnumerable()) work(); }) { IsBackground = true, Name = "Diagnose", Priority = ThreadPriority.BelowNormal };
            _worker.Start();
        }
        _work.Add(() =>
        {
            Diagnosis diagnosis;
            // 壊れたファイルを調べている最中の失敗で、エラーの知らせそのものを失わない。
            try { diagnosis = diagnoser.Diagnose(capture); }
            catch (Exception) { diagnosis = new(capture, false, null, new Reason("unknown"), [], null); }
            var entry = new ErrorEntry(diagnosis, count, match);
            post(() => Add(entry));
        });
    }

    private void Add(ErrorEntry entry)
    {
        while (Items.Count >= Limit) Items.RemoveAt(Items.Count - 1);
        Items.Insert(0, entry);
        if (Items.Count > Whole && Items[Whole].Capture.History is { Count: > KeptFrames } old) old.RemoveRange(0, old.Count - KeptFrames);
        if (entry.IsWarning) return;
        Select(entry);
        Failed?.Invoke(entry);
    }
}
