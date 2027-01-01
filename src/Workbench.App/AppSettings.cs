using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Workbench.Debug;
using Workbench.Formats;

namespace Workbench.App;

/// <summary>試合の残し方。Values は値から画面を描き直す再現式、Full は画面の動画も残す録画式、Whole は試合の外も続けて録る録画式。</summary>
public enum RecordingMode { None, Values, Full, Whole }

/// <param name="Colors">色の番号。</param>
public sealed record PalettePart(string Name, int[] Colors);

public sealed record SetupPreset(string Name, MatchSetup Setup) { public override string ToString() => Name; }

/// <summary>対戦設定のキャラの一覧に、何を出すか。</summary>
public enum CharacterSource { All, Registered, Own }

/// <summary>キャラの一覧に、利用者がした並べ替えと削除。chars のファイルと select.def は変えない。</summary>
public sealed class CharacterOrder
{
    public List<string> Order { get; set; } = [];
    public List<string> Removed { get; set; } = [];

    /// <summary>並べ替えた後に増えたキャラは、最後に付ける。</summary>
    public List<string> Apply(List<string> found)
    {
        var rest = found.ToHashSet(StringComparer.OrdinalIgnoreCase);
        rest.ExceptWith(Removed);
        List<string> ordered = [.. Order.Where(rest.Remove)];
        return [.. ordered, .. found.Where(rest.Contains)];
    }
}

public sealed record UserTemplate(string Name, string Text);

/// <summary>次回も使う設定。</summary>
public sealed class AppSettings
{
    /// <summary>まだ選んでいなければ null。</summary>
    public string? Language { get; set; }
    public List<string> Engines { get; set; } = [];
    public string? Engine { get; set; }
    public MatchSetup? LastMatch { get; set; }
    /// <summary>β16までの「P1は人、カラーは1と2」から、「全員AI、カラーは1」に替えたか。</summary>
    public bool IsWatchFirst { get; set; }
    public CharacterSource CharacterSource { get; set; }
    /// <summary>「出すもの|MUGENの場所」ごと。Own では、Order がそのまま一覧になる。</summary>
    public Dictionary<string, CharacterOrder> CharacterLists { get; set; } = [];
    /// <summary>MUGENが動いている間ずっと、エラーの場所を調べられるように見張る。</summary>
    public bool FindErrors { get; set; } = true;

    /// <summary>選ばれている記録の方式。None でも、記録のボタンかキーでは始められる。</summary>
    public RecordingMode Recording { get; set; }

    /// <summary>MUGENを起動したら、選んである方式で記録を始める。偽なら、記録のボタンかキーを押すまで始めない。</summary>
    public bool AutoRecord { get; set; }

    /// <summary>方式が None のまま、記録のボタンかキーで始めた時に選んだ方式。選ぶまでは null。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RecordingMode? RecordBy { get; set; }

    [JsonIgnore]
    public RecordingMode RecordWith => Recording != RecordingMode.None ? Recording : RecordBy ?? RecordingMode.Values;

    /// <summary>記録を始める前と終える前に、確かめる窓を出す。</summary>
    public bool AskRecording { get; set; } = true;

    /// <summary>記録の合計が上限を超えそうな時に、試合を止めてたずねる。</summary>
    public bool AskLimit { get; set; } = true;

    /// <summary>録画式の記録を、記録のあとで動画に縮める。</summary>
    public bool CompressRecordings { get; set; } = true;

    /// <summary>縮め終えたらすぐに、元の記録と置き換える。偽なら、次に起動した時に置き換える。</summary>
    public bool ReplaceRecordings { get; set; } = true;

    /// <summary>録画式の動画を、使えるハードウェアがあればそれで作る。</summary>
    public bool HardwareVideo { get; set; } = true;

    /// <summary>リプレイの音の大きさ (0〜1)。</summary>
    public double ReplayVolume { get; set; } = .5;

    /// <summary>初期値から変えたショートカット。働きの名前ごと。</summary>
    public Dictionary<string, string> Keys { get; set; } = [];

    /// <summary>記録を置く場所。null なら決まった場所。</summary>
    public string? RecordingFolder { get; set; }

    /// <summary>記録の合計がこれを超えたら、古いものから消す。</summary>
    public int RecordingLimitMb { get; set; } = 100;

    /// <summary>β1までの設定。あれば、上限を下げてよいかをまだ聞いていない。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? RecordingLimitGb { get; set; }

    /// <summary>再現式の記録で、キャラとステージを探すほかのフォルダー。MUGENのフォルダーはいつも探す。</summary>
    public List<string> SceneFolders { get; set; } = [];

    [JsonIgnore]
    public string RecordingPlace => RecordingFolder ?? Path.Combine(DataFolder, "recordings");

    /// <summary>編集中の内容の控えと、連続対戦の途中を置く場所。別の設定で動かした時は混ざらないようにする。</summary>
    [JsonIgnore]
    public string StatePlace => _path == DefaultPath ? DataFolder : _path + ".state";

    /// <summary>名前を付けて保存した対戦の設定。</summary>
    public List<SetupPreset> Presets { get; set; } = [];

    public LeagueOptions League { get; set; } = new();

    /// <summary>最近開いたキャラのDEF。新しい順。</summary>
    public List<string> RecentCharacters { get; set; } = [];

    /// <summary>利用者が変数に付けた名前。DEFの場所ごと。</summary>
    public Dictionary<string, Dictionary<string, string>> VariableNames { get; set; } = [];

    /// <summary>利用者が音に付けたラベル。DEFの場所ごと、「グループ,番号」ごと。SNDには名前を書く場所がない。</summary>
    public Dictionary<string, Dictionary<string, string>> SoundLabels { get; set; } = [];

    /// <summary>利用者がパレットの部分に付けた名前。DEFの場所ごと。</summary>
    public Dictionary<string, List<PalettePart>> PaletteParts { get; set; } = [];

    /// <summary>保存する前の中身を控えておく場所。null なら決まった場所。</summary>
    public string? BackupFolder { get; set; }

    [JsonIgnore]
    public string BackupPlace => BackupFolder ?? Path.Combine(DataFolder, "backups");

    /// <summary>控えの合計がこれを超えたら、古いものから消す。</summary>
    public int BackupLimitMb { get; set; } = 100;

    /// <summary>キャラを開いた時に、バックアップに残すかをたずねる。</summary>
    public bool AskBackup { get; set; } = true;

    /// <summary>作業の履歴の合計がこれを超えたら、古いものから消す。</summary>
    public int HistoryLimitMb { get; set; } = 100;

    /// <summary>連続対戦の結果がこれを超えたら、古い試合の結果から消す。</summary>
    public int LeagueLimitMb { get; set; } = 100;

    /// <summary>対戦履歴とエラーの一覧の、それぞれの件数の上限。</summary>
    public int ScreenLimit { get; set; } = 1000;

    [JsonIgnore]
    public string HistoryPlace => Path.Combine(StatePlace, "history");

    /// <summary>UTF-8ではないキャラのファイルを読む時の文字コード。</summary>
    public int CodePage { get; set; } = 932;

    /// <summary>文字のファイルを保存する時に、文字コードをたずねる。</summary>
    public bool AskEncoding { get; set; } = true;

    /// <summary>中身を見ても文字コードが決まらないファイルと、利用者が選んだもの。小文字にした場所ごと。</summary>
    public Dictionary<string, int> FileEncodings { get; set; } = [];

    /// <summary>作業の履歴の窓の場所。β5までは、切り離した画面の窓も画面の名前で入れていた。</summary>
    public Dictionary<string, ScreenPlace> Windows { get; set; } = [];

    /// <summary>β5までの、元の窓に並べていた画面。切り替える所の名前は空。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Views.SplitLayout? MainLayout { get; set; }

    /// <summary>ツールの中のウインドウ。後ろにあるほど手前。null なら、β5までの控えから引き継ぐ。</summary>
    public List<Views.FloatPlace>? Floats { get; set; }

    /// <summary>自分の画面から外した欄の、外す前の並び。元の場所に戻す時に使う。欄の名前ごと。</summary>
    public Dictionary<string, Views.SplitLayout> Homes { get; set; } = [];

    /// <summary>上に並べる画面のボタンの順。空なら最初の順。</summary>
    public List<string> ScreenOrder { get; set; } = [];

    /// <summary>欄の並びと、隠した欄。画面の名前ごと。</summary>
    public Dictionary<string, Views.PanelLayout> Panels { get; set; } = [];

    /// <summary>コードの編集欄の分け方。</summary>
    public Views.SplitLayout? CodeLayout { get; set; }

    /// <summary>スプライト画面とアニメ画面で重ねる絵。閉じる時に保存する。</summary>
    public Sprites.Overlays SpriteLayers { get; set; } = new();
    public Sprites.Overlays OnionSkin { get; set; } = new();

    /// <summary>画面の文字と、コードの文字。</summary>
    public TextLook ScreenText { get; set; } = TextLook.Screen;
    public TextLook CodeText { get; set; } = TextLook.Code;

    /// <summary>スプライトを差し込むと色がおかしくなりそうな時に、警告を出すか。</summary>
    public bool WarnColors { get; set; } = true;

    /// <summary>ライトモードにしているか。</summary>
    public bool IsLight { get; set; }

    /// <summary>最初の色から変えたもの。#4080c0 の形。Colors はダークモードの分。</summary>
    public Dictionary<string, string> Colors { get; set; } = [];
    public Dictionary<string, string> LightColors { get; set; } = [];

    /// <summary>利用者が登録した定型文。</summary>
    public List<UserTemplate> Templates { get; set; } = [];

    public List<StopCondition> Conditions { get; set; } = [];

    /// <summary>「監視」に並べる値の名前。</summary>
    public List<string> Watches { get; set; } = [];

    /// <summary>名前を付けて保存した作業の状態。</summary>
    public List<Workspace> Workspaces { get; set; } = [];

    /// <summary>名前で選んだ設定の写し。元を変えても変わらない。</summary>
    internal JsonObject Take(IEnumerable<string> names)
    {
        var taken = new JsonObject();
        foreach (var name in names) taken[name] = JsonSerializer.SerializeToNode(typeof(AppSettings).GetProperty(name)!.GetValue(this), typeof(AppSettings).GetProperty(name)!.PropertyType);
        return taken;
    }

    internal void Put(JsonObject taken, IEnumerable<string> names)
    {
        foreach (var name in names.Where(taken.ContainsKey))
        {
            var property = typeof(AppSettings).GetProperty(name)!;
            property.SetValue(this, taken[name].Deserialize(property.PropertyType));
        }
    }

    /// <summary>書きかけの設定。本物に影響しない。</summary>
    internal AppSettings Copy()
    {
        var copy = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(this))!;
        copy._path = _path;
        return copy;
    }

    private static readonly JsonSerializerOptions Format = new() { WriteIndented = true };
    private string _path = "";

    /// <summary>設定、記録、控えなど、残すものを全部置く場所。アプリのフォルダーの外 (AppDataなど) には置かない。</summary>
    private static readonly string DataFolder = Path.Combine(AppContext.BaseDirectory, "data");

    public static string DefaultPath => Path.Combine(DataFolder, "settings.json");

    public static AppSettings Load(string path)
    {
        AppSettings? settings = null;
        try
        {
            if (File.Exists(path)) settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path));
        }
        catch (JsonException)
        {
            // 壊れた設定は残しておき、初期状態で始める。
            File.Copy(path, path + ".broken", overwrite: true);
        }
        settings ??= new AppSettings();
        settings._path = path;
        settings.Colors ??= [];
        settings.LightColors ??= [];
        settings.ScreenOrder ??= [];
        (settings.ScreenText, settings.CodeText) = (TextLook.Repair(settings.ScreenText, TextLook.Screen), TextLook.Repair(settings.CodeText, TextLook.Code));
        settings.Homes ??= [];
        settings.Keys ??= [];
        settings.CharacterLists ??= [];
        settings.League ??= new();
        if (settings.League.Matches is null || settings.League.Matches.Exists(m => m?.P1?.Character is null || m.P2?.Character is null || m.Stage is null)) settings.League = settings.League with { Matches = [] };
        if (!settings.IsWatchFirst)
        {
            static PlayerSetup? Ai(PlayerSetup? player) => player is null ? null : player with { IsAi = true };
            static MatchSetup Watch(MatchSetup match) => match with { P1 = Ai(match.P1)!, P2 = Ai(match.P2)!, P3 = Ai(match.P3), P4 = Ai(match.P4) };
            if (settings.LastMatch is { P1: not null, P2: not null } last) settings.LastMatch = Watch(last) with { P1 = last.P1 with { IsAi = true, Color = 1 }, P2 = last.P2 with { IsAi = true, Color = 1 } };
            settings.League = settings.League with { Matches = settings.League.Matches.ConvertAll(Watch) };
            settings.IsWatchFirst = true;
        }
        settings.FileEncodings = (settings.FileEncodings ?? []).Where(f => TextFile.CodePages.Contains(f.Value)).ToDictionary();
        if (!TextFile.CodePages.Contains(settings.CodePage) || settings.CodePage == TextFile.Utf8Page) settings.CodePage = 932;
        TextFile.Usual = settings.CodePage;
        (settings.SpriteLayers ??= new()).Repair();
        (settings.OnionSkin ??= new()).Repair();
        if (settings.RecordBy is not (RecordingMode.Values or RecordingMode.Full or RecordingMode.Whole)) settings.RecordBy = null;
        if (settings.Language is not ("ja" or "en" or "zh-Hans")) settings.Language = null;
        return settings;
    }

    /// <summary>書き込みの途中で落ちても前の設定が残るよう、別名で書いてから置き換える。</summary>
    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path + ".tmp", JsonSerializer.Serialize(this, Format));
        File.Move(_path + ".tmp", _path, overwrite: true);
    }
}
