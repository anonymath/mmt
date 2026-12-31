using System.Text;

namespace Workbench.Formats;

/// <summary>選んだ文字コードで書けない文字があった。</summary>
public sealed class CannotEncodeException(int line, string character, string encoding) : Exception
{
    public int Line => line;
    public string Character => character;
    public string EncodingName => encoding;
}

/// <summary>
/// キャラの文字のファイル。開いて何も変えずに保存すれば、1バイトも変わらない。
/// 文字コードと改行は、選び直さない限り元のまま保つ。読めないバイトは専用の文字 (U+EF00〜) に置き換えて見せ、保存の時に元のバイトへ戻す。
/// </summary>
public sealed class TextFile
{
    public const int Utf8Page = 65001;
    private const char RawByte = '\uEF00';
    private static readonly byte[] Bom = [0xEF, 0xBB, 0xBF];
    private static readonly Dictionary<int, Encoding> Encodings = Prepare();

    /// <summary>選べる文字コード。並びは画面での順。</summary>
    public static readonly int[] CodePages = [932, 936, 950, 949, 1252, 1250, 1251, 1254, 874, Utf8Page];

    /// <summary>UTF-8ではないファイルを読む時の文字コード。MUGENが動くパソコンの言語で決まる。</summary>
    public static int Usual { get; set; } = 932;

    /// <summary>同じ文字に2通りのバイトがある時など、書き直すと元と変わる行の、元のバイト。</summary>
    private readonly Dictionary<string, Queue<byte[]>> _exact = [];
    /// <summary>いつもと違うバイトで書かれていた文字。その行の別の所を直しても、バイトを変えないために使う。</summary>
    private readonly Dictionary<char, byte[]> _odd = [];
    private bool _hasBom;
    /// <summary>UTF-8として正しくないバイトが混ざっている。</summary>
    private bool _isMixed;

    public string Path { get; }
    /// <summary>最後に読んだ、または保存した時の中身。</summary>
    public string Text { get; private set; }
    public int CodePage { get; private set; }
    public string EncodingName => NameOf(CodePage);
    private byte[] _bytes { get; set { field = value; _print = null; } }
    private string? _print;
    private (DateTime Time, long Length) _stamp;

    private TextFile(string path, byte[] bytes, int? codePage, int? other)
    {
        (Path, _bytes, _stamp) = (path, bytes, Stamp(path));
        CodePage = codePage ?? Detect(bytes, other ?? Usual);
        _hasBom = CodePage == Utf8Page && bytes.AsSpan().StartsWith(Bom);
        var start = _hasBom ? 3 : 0;
        Text = Encodings[CodePage].GetString(bytes, start, bytes.Length - start);
        _isMixed = CodePage == Utf8Page && !IsUtf8(bytes);
        if (CodePage != Utf8Page || _isMixed) KeepExact(bytes[start..]);
    }

    /// <param name="codePage">利用者が選んだ文字コード。null なら中身から決める。</param>
    /// <param name="other">中身から決める時に、UTF-8でなければ使うもの。</param>
    public static TextFile Load(string path, int? codePage = null, int? other = null) => new(path, File.ReadAllBytes(path), codePage, other);

    /// <summary>同じファイルの控えを、このファイルと同じ見方で読む。</summary>
    public TextFile LoadCopy(byte[] copy) => new(Path, copy, _isMixed ? Utf8Page : null, CodePage == Utf8Page ? null : CodePage);

    public static string Decode(byte[] bytes) => Encodings[Detect(bytes, Usual)].GetString(bytes).TrimStart('\uFEFF');

    /// <summary>半角英数だけなら、どれでも同じ。WinMUGENに合わせて、あとで日本語などを書いても読めるものにする。</summary>
    private static int Detect(byte[] bytes, int other) => !Ascii.IsValid(bytes) && IsUtf8(bytes) ? Utf8Page : other;

    /// <summary>次に開く時に、中身だけでは今の文字コードに決まらない。</summary>
    public bool NeedsRemembering => Detect(_bytes, Usual) != CodePage;

    private static bool IsUtf8(byte[] bytes) => System.Text.Unicode.Utf8.IsValid(bytes);

    public static string NameOf(int codePage) => codePage switch { 932 => "Shift_JIS", 936 => "GBK", 950 => "Big5", 949 => "EUC-KR", Utf8Page => "UTF-8", _ => $"Windows-{codePage}" };

    private static Dictionary<int, Encoding> Prepare()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return new[] { 932, 936, 950, 949, 1252, 1250, 1251, 1254, 874, Utf8Page }.ToDictionary(c => c, c => Encoding.GetEncoding(c, new EncoderExceptionFallback(), new RawByteFallback()));
    }

    private static bool IsRaw(char c) => c is >= RawByte and <= (char)(RawByte + 0xFF);
    private static bool HasRaw(string text) => text.AsSpan().ContainsAnyInRange(RawByte, (char)(RawByte + 0xFF));

    private void KeepExact(byte[] bytes)
    {
        if (Encode(Text, CodePage, null).AsSpan().SequenceEqual(bytes)) return;
        var encoding = Encodings[CodePage];
        var count = new Dictionary<char, int>();
        foreach (var piece in ByteLines(bytes))
        {
            var original = piece.ToArray();
            var line = encoding.GetString(original);
            if (Encode(line, CodePage, null).AsSpan().SequenceEqual(original)) continue;
            if (!_exact.TryGetValue(line, out var list)) _exact[line] = list = [];
            list.Enqueue(original);
            if (CodePage == Utf8Page) continue;
            for (var i = 0; i < original.Length;)
            {
                var length = i + 1 < original.Length && encoding.GetString(original, i, 2).Length == 1 ? 2 : 1;
                var (part, text) = (original[i..(i + length)], encoding.GetString(original, i, length));
                i += length;
                if (text.Length != 1 || IsRaw(text[0]) || Encode(text, CodePage, null).AsSpan().SequenceEqual(part)) continue;
                if (_odd.TryAdd(text[0], part) || _odd[text[0]].AsSpan().SequenceEqual(part)) count[text[0]] = count.GetValueOrDefault(text[0]) + 1;
            }
        }
        // 1つの文字に両方のバイトが使われていると、どちらか決められない。
        foreach (var (c, n) in count) if (Text.AsSpan().Count(c) != n) _odd.Remove(c);
    }

    /// <summary>改行までを1つとして分ける。どの文字コードでも、改行のバイトは文字の途中に出てこない。</summary>
    public static List<ReadOnlyMemory<byte>> ByteLines(byte[] bytes)
    {
        List<ReadOnlyMemory<byte>> lines = [];
        for (var start = 0; start < bytes.Length;)
        {
            var end = Array.IndexOf(bytes, (byte)'\n', start) is >= 0 and var at ? at + 1 : bytes.Length;
            lines.Add(bytes.AsMemory(start, end - start));
            start = end;
        }
        return lines;
    }

    /// <summary>保存する時のバイト列。</summary>
    public byte[] Encode(string text, int codePage)
    {
        // 読めないバイトをUTF-8のファイルに入れると、別のバイトになるか、次に開く時に全体が読めなくなる。
        if (codePage == Utf8Page && !_isMixed && HasRaw(text) && (CodePage != Utf8Page || !HasRaw(Text)))
            throw Cannot(text, text.AsSpan().IndexOfAnyInRange(RawByte, (char)(RawByte + 0xFF)), codePage);
        if (codePage != CodePage) return Encode(text, codePage, null);
        var bytes = Encode(text, codePage, _exact.ToDictionary(p => p.Key, p => new Queue<byte[]>(p.Value)));
        return _hasBom ? [.. Bom, .. bytes] : bytes;
    }

    /// <param name="exact">元のバイトを使う行。null なら、どの文字もいつものバイトで書く。</param>
    private byte[] Encode(string text, int codePage, Dictionary<string, Queue<byte[]>>? exact)
    {
        var encoding = Encodings[codePage];
        // 正しいUTF-8のファイルに元からある U+EF00〜 は、読めないバイトの印ではない。
        var isRaw = codePage != Utf8Page || _isMixed;
        if (exact is null or { Count: 0 } && !(isRaw && HasRaw(text)))
        {
            try { return encoding.GetBytes(text); }
            catch (EncoderFallbackException e) { throw Cannot(text, e.Index, codePage); }
        }
        using var result = new MemoryStream(text.Length + text.Length / 4);
        for (var start = 0; start < text.Length;)
        {
            var end = text.IndexOf('\n', start) is >= 0 and var at ? at + 1 : text.Length;
            var line = text[start..end];
            if (exact is not null && exact.TryGetValue(line, out var known))
                result.Write(known.Count > 1 ? known.Dequeue() : known.Peek());
            else
                for (var i = 0; i < line.Length;)
                {
                    if (isRaw && IsRaw(line[i])) { result.WriteByte((byte)(line[i++] - RawByte)); continue; }
                    if (exact is not null && _odd.TryGetValue(line[i], out var odd)) { result.Write(odd); i++; continue; }
                    var run = i;
                    while (i < line.Length && !(isRaw && IsRaw(line[i])) && !(exact is not null && _odd.ContainsKey(line[i]))) i++;
                    try { result.Write(encoding.GetBytes(line[run..i])); }
                    catch (EncoderFallbackException e) { throw Cannot(text, start + run + e.Index, codePage); }
                }
            start = end;
        }
        return result.ToArray();
    }

    private static CannotEncodeException Cannot(string text, int index, int codePage)
    {
        var at = Math.Min(index, text.Length - 1);
        var isPair = char.IsHighSurrogate(text[at]) && at + 1 < text.Length && char.IsLowSurrogate(text[at + 1]);
        return new(CharacterFiles.Split(text[..at]).Length, IsRaw(text[at]) ? $"0x{text[at] - RawByte:X2}" : text.Substring(at, isPair ? 2 : 1), NameOf(codePage));
    }

    /// <summary>最後に読んだ、または保存した中身を見分ける値。</summary>
    public string Print => _print ??= Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(_bytes));

    /// <summary>前に書き始めた時の中身と違えば、ほかのソフトが変えたものとして扱う。</summary>
    public void CompareTo(string print) { if (print != Print) (_bytes, _stamp) = ([], default); }

    /// <summary>読んだあとに、ほかのソフトが中身を変えたか。消えた時も true。</summary>
    public bool IsChangedOutside()
    {
        if (Stamp(Path) == _stamp) return false;
        if (!File.Exists(Path)) return true;
        if (!File.ReadAllBytes(Path).AsSpan().SequenceEqual(_bytes)) return true;
        _stamp = Stamp(Path); // 日時だけが変わった
        return false;
    }

    /// <summary>ほかのソフトが変えた今の中身を、知っているものとして扱う。次の保存で上書きされる (控えは残る)。</summary>
    public void AcceptOutside() => (_bytes, _stamp) = (File.ReadAllBytes(Path), Stamp(Path));

    /// <summary>今ある中身を控えてから、書き終えた一時ファイルと置き換える。途中で失敗しても、元のファイルは残る。</summary>
    public void Save(string text, FileBackup? backup, int codePage)
    {
        var bytes = Encode(text, codePage);
        SafeFile.Write(Path, file => file.Write(bytes), backup);
        (_bytes, Text, _stamp) = (bytes, text, Stamp(Path));
        if (codePage == CodePage) return;
        (CodePage, _hasBom, _isMixed) = (codePage, false, false);
        _exact.Clear();
        _odd.Clear();
    }

    private static (DateTime, long) Stamp(string path) => SafeFile.Stamp(path);

    private sealed class RawByteFallback : DecoderFallback
    {
        public override int MaxCharCount => 4;
        public override DecoderFallbackBuffer CreateFallbackBuffer() => new Buffer();

        private sealed class Buffer : DecoderFallbackBuffer
        {
            private string _text = "";
            private int _next;
            public override int Remaining => _text.Length - _next;
            // 2バイト文字の後半が改行や半角の時は、そのまま文字として残す。
            public override bool Fallback(byte[] bytes, int index) { (_text, _next) = (string.Concat(bytes.Select(b => b < 0x80 ? (char)b : (char)(RawByte + b))), 0); return true; }
            public override char GetNextChar() => _next < _text.Length ? _text[_next++] : '\0';
            public override bool MovePrevious() { if (_next == 0) return false; _next--; return true; }
            public override void Reset() => (_text, _next) = ("", 0);
        }
    }
}

/// <summary>同じファイルの、前の中身。</summary>
public sealed record FileCopy(DateTime Time, long Length, Func<byte[]> Read);

/// <summary>保存で置き換える前の中身を、キャラのバックアップに足す。</summary>
/// <param name="root">すべてのキャラのバックアップを置く場所。</param>
public sealed class FileBackup(string root, string defPath)
{
    private readonly string _character = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(defPath))!;

    /// <summary>β3までの、ファイルのまま写した控えの場所。</summary>
    private string Folder => System.IO.Path.Combine(root, Unique(_character));

    public CharacterBackup Pack => new(Folder + CharacterBackup.Extension);

    // 同じ名前のフォルダーが別の場所にあっても混ざらないようにする。
    private static string Unique(string place) => System.IO.Path.GetFileName(place) + "_" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(place.ToLowerInvariant())))[..8];

    /// <summary>β3までの控えで、このファイルの写しに付いた場所と名前。どちらの控えかによらず、同じファイルを見分けるのにも使う。</summary>
    internal static string OldPlace(string folder, string name) => System.IO.Path.IsPathRooted(name)
        ? System.IO.Path.Combine(folder, Unique(System.IO.Path.GetDirectoryName(name)!), System.IO.Path.GetFileName(name))
        : System.IO.Path.Combine(folder, name);

    public void Keep(string path) => Pack.Add(BackupKind.BeforeSave, _character, System.IO.Path.GetFileName(defPath), [path]);

    /// <summary>そのファイルの前の中身。新しい順。続けて同じ中身なら1つにする。</summary>
    public List<FileCopy> CopiesOf(string path)
    {
        var (pack, name) = (Pack, CharacterBackup.NameIn(_character, path));
        List<(DateTime Time, BackupFile File)> packed = [];
        foreach (var entry in pack.Entries())
            if (entry.Find(name) is { } file && (packed.Count == 0 || !packed[^1].File.HasSame(file))) packed.Add((entry.Time, file));
        var old = new FileInfo(OldPlace(Folder, name));
        var loose = old.Directory is { Exists: true } place ? place.GetFiles(System.IO.Path.GetFileNameWithoutExtension(old.Name) + ".*" + old.Extension).Where(f => IsOurs(f.Name, old.Name)) : [];
        return [.. packed.Select(p => new FileCopy(p.Time, p.File.Length, () => pack.Read(p.File)))
            .Concat(loose.Select(f => new FileCopy(f.LastWriteTime, f.Length, () => File.ReadAllBytes(f.FullName)))).OrderByDescending(c => c.Time)];
    }

    private static bool IsOurs(string copy, string name)
    {
        var extension = System.IO.Path.GetExtension(name);
        var middle = copy[(name.Length - extension.Length + 1)..^extension.Length];
        return middle.Length == 19 && middle.All(c => char.IsAsciiDigit(c) || c == '-');
    }
}
