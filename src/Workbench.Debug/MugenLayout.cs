namespace Workbench.Debug;

/// <summary>MUGENの中の処理の場所。</summary>
/// <param name="RunSpecialStates">-3 -2 -1 番のステートを実行する。引数は 実体、ステート番号。</param>
/// <param name="AfterRunCurrentState">現在のステートを実行する処理からの戻り先。</param>
/// <param name="TriggerAt">コントローラーの中の、トリガーの場所。</param>
/// <param name="Print">画面のデバッグ表示へ1件書く。警告は必ずここを通る。</param>
/// <param name="Present">描き終えた1枚を窓に出す。試合だけでなく、タイトルやキャラセレクトでも、1枚ごとに必ずここを通る。</param>
internal sealed record EngineCode(uint Start, int Size, uint RunSpecialStates, uint RunSpecialStatesEnd, uint[] AfterRunCurrentState, uint TestTriggers, uint Execute, int TriggerAt, uint Print, uint Present, uint DoneMarks = 0);

/// <summary>
/// WinMUGEN内部の値の位置。検証キャラに既知の値を入れて実測した (m0/tools)。
/// 版ごとに異なるため、exeのSHA-256が一致したときだけ使う。
/// </summary>
internal static class WinMugenLayout
{
    public const string EngineName = "WinMUGEN 2002.04.14";

    private static readonly HashSet<string> KnownHashes = new(StringComparer.OrdinalIgnoreCase)
    {
        "E891C97AF03BC1A3CCB7E1B478C480130B9EBE03BD5A67622C30E66642CA9F89",
        // 4GBパッチ適用済み。違いはPEヘッダーの4バイトだけ。
        "92B3B971492599D2E1B08719DD5A7859431BC743292C3395621F2BBD215E6C16",
    };

    public static bool Supports(string sha256) => KnownHashes.Contains(sha256);

    public const uint GamePointer = 0x4B5B4C;

    /// <summary>描く先の画面。用意が済むまで0。自分の窓が一度前面になるまで、用意は終わらない (実測)。</summary>
    public const uint ScreenPointer = 0x4B5518;

    public const uint TicksPerSecond = 0x4B68C4;

    /// <summary>1バイトの切替。StepOnce を立てると、そのフレームの終わりに自分で消えて Paused が立つ (ScrollLock と同じ)。</summary>
    public const uint Paused = 0x4B6A81, StepOnce = 0x4B5524;

    /// <summary>Ghidraと実測で確かめた (m0/tools/diagnose.py)。Print のあとに呼び出し元が積む値は、表示先、書式、値...。</summary>
    public static readonly EngineCode Code = new(0x401000, 0x9D000, 0x47F7D0, 0x47F8B0, [0x441522, 0x44156E], 0x47A810, 0x46E750, 0, 0x4131F0, 0x4174E0);

    /// <summary>引数で始めた試合の道筋 (m0/tools/try_again.py)。Options は引数を読み取った結果のスタックでの位置、Players はその中の、キャラごとの指定の位置。</summary>
    public static class Quick
    {
        public const uint ReadArguments = 0x414730, Begin = 0x42B7D7, Leave = 0x42BC64, LeaveText = 0x4A6C14, SleepImport = 0x49F128, Options = 0x230, Players = 0x298;
    }

    /// <summary>読み込んだキャラの記録。Data が実体の先頭の値と一致する。</summary>
    public static class CharacterCache
    {
        public const int Data = 0x8, DefName = 0x20C, Folder = 0x40C, Size = 0xE30;
    }

    /// <summary>試合全体のデータ。先頭からの位置。</summary>
    public static class Game
    {
        public const int CharacterCache = 0xCD0, ExplodPool = 0xA2E4, Time = 0xB3FC, CameraX = 0xB428, EntityTable = 0xB754, Flags = 0xBB78,
            PauseTime = 0xBBD4, SuperPauseTime = 0xBBF8, RoundNo = 0xBC04, RoundState = 0xBC30, RoundTimeLeft = 0xBC40,
            CameraY = 0xB42C, CameraWhole = 0xB430, GroundY = 0x5CEC, EdgeRight = 0xA88, EdgeLeft = 0xA8C,
            Wins = 0xBC08, WinsCounted = 0xBC10, Draws = 0xBC14, Winner = 0xBC34, WinKind = 0xBC38, OverTime = 0xBC3C, OverWait = 0x9A20,
            NoP2 = 0xB460, MatchNo = 0xBCF8, Size = 0xBCFC;

        /// <summary>登録したキャラの数と、登録できる数。PlayerOptions は引数での、キャラごとの色・AI・体力・パワー。</summary>
        public const int CharacterCount = 0xCD4, CharacterRoom = 0xCDC, PlayerOptions = 0xC020;

        /// <summary>対戦の種類 (0=対戦、1=サバイバル、2=WATCH、3=トレーニング) と、タイトルで選んだ項目の番号 (1=VS MODE、8=WATCH)。</summary>
        public const int Kind = 0x26A4, MenuItem = 0x26C0;

        /// <summary>チームごとの記録。TeamWins は勝ちに必要な数、その次の4バイトは引き分けの上限、TeamCount はそこからの位置で人数。</summary>
        public const int HomeTeam = 0x26B8, TeamWins = 0x415C, TeamCount = 0x10, TeamStride = 0x1A9C, TeamMode = 0x5C04, TeamModeStride = 0x5C;

        /// <summary>Ctrl+D、Ctrl+C、Ctrl+S で変わる値。DebugTarget は EntityTable の位置に1を足したもの。</summary>
        public const int DebugTarget = 0xC518, DebugText = 0xC520, DebugAllowed = 0xC524, Boxes = 0xC52C, Fast = 0xC934;
        public const int EntitySlots = 60;

        /// <summary>Flags から1バイトずつ並ぶ。null は用途未確認。</summary>
        public static readonly string?[] FlagNames =
            ["intro", "roundnotover", "noko", null, null, "nomusic", "globalnoshadow", "timerfreeze", "nobardisplay", "nobg", "nofg"];
    }

    /// <summary>画面を描き直すのに使う場所。Screen のほかは Game の先頭からの位置。</summary>
    public static class Scene
    {
        public const uint Screen = 0x4B6C38, DirectBackground = 0x4A75AC;
        public const int ScreenWidth = 0x14, ScreenHeight = 0x20;

        public const int Size = 0xC530, EngineFolder = 0x200, StageDef = 0x414, MotifDef = 0xC0CC, Shadow = 0xA90, Reflection = 0xAA4, TeamKind = 0x26BC, TeamSize = 0x26D0, Screens = 0x26C8,
            SparkList = 0x5CDC, SpriteList = 0x5CE0, EnvColorUnder = 0x5CFC, EnvColor = 0x5D00, EnvColorTime = 0x5D04, EffectImage = 0x5D08, Layout = 0x5D10, FightImage = 0x5D10, FightAnims = 0x5D14, Combo = 0x9174, ComboState = 0xBD08, Fonts = 0x5D18,
            HasBars = 0xA2E0, SystemPool = 0xA2E8, Background = 0xB13C, BarsHidden = 0xB404, Skip = 0xB408, Shake = 0xB440,
            NoShadow = 0xBB7E, NoBars = 0xBB80, NoBackground = 0xBB81, NoForeground = 0xBB82, Intro = 0xBB8C, IntroShown = 0xBBA8, WinIcons = 0xBC50, Mode = 0xBD50, ShadowOn = 0xBDAC;

        /// <summary>絵の束を指す場所。CharacterImage はキャラの、BackgroundImage は背景の、FontImage は文字の先頭からの位置。</summary>
        public const int CharacterImage = 0x3C8, BackgroundImage = 0x28, FontImage = 0x818;

        /// <summary>PictureSize は絵1枚の、EntrySize は描く順の一覧1件の大きさ。</summary>
        public const int PictureSize = 0x34, EntrySize = 0x38, PaletteColors = 0x5C;
    }

    /// <summary>プレイヤー/ヘルパー1体分のデータ。</summary>
    public static class Entity
    {
        public const int Character = 0x0, PlayerId = 0x4, Number = 0x8, Side = 0xC, IsHelper = 0x1C, Name = 0x20, NameLength = 0x30,
            Exists = 0x158, Life = 0x160, Power = 0x178, AttackMul = 0x188, Facing = 0x190, PosX = 0x19C, PosY = 0x1A0,
            VelX = 0x1B4, VelY = 0x1B8, PauseMoveTime = 0x1DC, SuperMoveTime = 0x1E0, Flags = 0x204,
            ProjectilePool = 0x21C, TargetPool = 0x220, StateTable = 0xBE8, StateOwner = 0xBF0, StateNo = 0xBF4, PrevStateNo = 0xBF8,
            StateType = 0xE00, MoveType = 0xE04, Physics = 0xE08, Ctrl = 0xE0C, HitPauseTime = 0xE18, Alive = 0xE24,
            ContactKind = 0xE30, ContactTime = 0xE34, OwnTime = 0xE2C, Var = 0xE40, FVar = 0xF30, SysVar = 0xFD0, SysFVar = 0xFE4,
            HitByAttr = 0xFFC, HitByTime = 0x1004, Attacker = 0x1014, Damage = 0x1028, HitShakeTime = 0x1034, HitTime = 0x1038, FallDamage = 0x1074,
            HitOverride = 0x10A8, HitOverrideStride = 0x14, Anim = 0x13BC, HelperId = 0x2618, ParentId = 0x261C, Size = 0x2620;

        public const int TeamIndex = 0x10, Const = 0x50, LifeMax = 0x164, PowerPointer = 0x170, PowerMaxPointer = 0x174, WidthFront = 0x1F4, WidthBack = 0x1F8,
            ProjectileHitId = 0x210, ProjectileHitKind = 0x214, ProjectileHitTime = 0x218, Commands = 0x968, CommandLimit = 0x80, Time = 0xDFC,
            HitId = 0x1064, HitDefAttr = 0x1164, GuardDist = 0x12CC, EdgeScale = 0x1348, HitCount = 0x139C, UniqHitCount = 0x13A0, PalNo = 0x13C4;

        /// <summary>Size より後ろにある、親と本体の位置。</summary>
        public const int Links = 0x2620;

        // Damage は約1フレームで消えるため、DamageWatcher が短い間隔で読む。
        // OwnTime は停止中や未処理の間は進まない、本人だけの時間。

        public const int ScreenCenterX = 160;

        public static readonly string[] FlagNames =
            ["nostandguard", "nocrouchguard", "noairguard", "noautoturn", "noshadow", "nojugglecheck", "nowalk", "unguardable", "invisible"];
    }

    /// <summary>実体の終わりの方。先頭からは遠いので、別に読む。位置は At から。</summary>
    public static class Tail
    {
        public const int At = 0x3424, P2 = 0x0, RoundsExisted = 0x8, StandBy = 0x3C, Size = 0x40;
    }

    /// <summary>キャラの定義 (実体の先頭が指す)。</summary>
    public static class Character
    {
        public const int Author = 0x60, CommandItems = 0x3B4, Anims = 0x3CC, CommandSize = 0x18, CommandNumber = 0x10;
    }

    /// <summary>鳴っている音。Voices から後ろは、音を鳴らす部品 (ALLEG40.DLL) の中の位置で、部品の場所は Import が指す先から分かる。</summary>
    public static class Audio
    {
        public const uint On = 0x4B5FC4, Import = 0x49F288, ImportOffset = 0x3CE20, Voices = 0x96B40, Sounding = 0x97F40;
        public const int Count = 0x4B5FCC, Channels = 0x4B5FD0, HeadSize = 0x10;

        /// <summary>チャンネル1つは、鳴らした人 (0は止めた後) と Voices の番号。Voices は、音の場所、Sounding の番号、始めた時刻 (+12)。</summary>
        public const int ChannelSize = 12, VoiceSize = 20, SoundingSize = 44;
        public const int Mode = 0x4, Volume = 0x8, Pan = 0x14, Frequency = 0x20;

        /// <summary>読み込まれた音の一覧を指す場所。CharacterSounds はキャラの、ほかは Game の先頭からの位置。</summary>
        public const uint CharacterSounds = 0x3D4, FightSounds = 0x5D40, CommonSounds = 0x5D44;
    }

    /// <summary>可変長の一覧 (projectile, target, アニメ表) に共通の管理欄。</summary>
    public static class Pool
    {
        public const int Count = 0x8, Capacity = 0xC, Stride = 0x4, Items = 0x14, Index = 0x18, Size = 0x1C;

        /// <summary>Index が指す索引。1件ごとに使用中の印と、検索用の番号を持つ。</summary>
        public const int EntrySize = 0x10, EntryUsed = 0x0, EntryKey = 0xC;
    }

    public static class Explod
    {
        public const int PoolItems = 0x0, PoolCapacity = 0x4, PoolCount = 0x8;
        public const int Active = 0x0, OwnerId = 0xC, Id = 0x10, X = 0x14, Y = 0x18, Age = 0x3C, RemoveTime = 0x40, Anim = 0x80, Size = 0xE4;
    }

    public static class Projectile
    {
        public const int Id = 0x0, Active = 0x4, AnimNo = 0x10, Facing = 0x34, X = 0x44, Y = 0x48, HasHit = 0x98, GuardDist = 0x20C, Size = 0x2DC;
    }

    /// <summary>再生中アニメ → アニメ表 → 番号。番号ではなく通し番号で記録されている。</summary>
    public static class Anim
    {
        public const int Table = 0x0, Index = 0xC, Elapsed = 0x1C, Size = 0x20;

        /// <summary>アニメ1つ分の定義。Elements はコマの一覧で、1件の先頭が始まる時間。</summary>
        public const int Elements = 0x0, ElementCount = 0x4, Total = 0x8, LoopStart = 0xC, DefSize = 0x10;
    }
}
