using System.Collections.Concurrent;
using System.IO.Compression;
using System.Numerics;
using System.Security.Cryptography;

namespace Workbench.Formats;

public enum BackupKind : byte { Character, BeforeSave }

/// <summary>バックアップに入っているファイル1つ。</summary>
/// <param name="Name">キャラのフォルダーから見た名前。外にあるファイルは、場所をそのまま書く。</param>
/// <param name="Parts">中身を分けたかたまりの印。並べると元のファイルになる。</param>
public sealed record BackupFile(string Name, DateTime Time, long Length, UInt128[] Parts)
{
    public bool IsOutside => Path.IsPathRooted(Name);
    public bool HasSame(BackupFile other) => Length == other.Length && Parts.AsSpan().SequenceEqual(other.Parts);
}

/// <summary>ある時の、キャラ全体か、保存する前のファイル1つ。</summary>
/// <param name="Folder">キャラのフォルダー。</param>
/// <param name="Def">DEFの名前。</param>
public sealed record BackupEntry(DateTime Time, BackupKind Kind, string Folder, string Def, List<BackupFile> Files)
{
    public string PlaceOf(BackupFile file) => Path.GetFullPath(Path.Combine(Folder, file.Name));
    public BackupFile? Find(string name) => Files.Find(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>前のバックアップと比べた結果。Last が null なら、まだバックアップがない。</summary>
public sealed record BackupState(DateTime? Last, int Changed, int Count, long Bytes);

/// <summary>
/// キャラ1人分のバックアップのファイル。どのファイルも中身で決まる境目で小さく分け、前からあるかたまりは書かないので、変わった分だけ増える。
/// 新しいかたまりは続けて並べて1つにしてから縮める。後ろに足すだけなので、書いている途中で落ちても前の分は残る。
/// </summary>
public sealed class CharacterBackup(string path)
{
    public const string Extension = ".mmtbak";
    private const int BlockSize = 8 << 20, HeadSize = 21;
    private const uint Mark = 0x4B42_4D4D;
    private static readonly byte[] Header = "MMT backup 1\r\n"u8.ToArray();
    private static readonly ConcurrentDictionary<string, object> Locks = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = Locks.GetOrAdd(System.IO.Path.GetFullPath(path), _ => new());

    public string Path => path;

    // ---- 読む ----

    /// <param name="At">縮めた中身の場所。</param>
    private sealed record Block(long Start, long At, int Length, byte[] Meta, (UInt128 Id, int Length)[] Parts) { public long Raw => Parts.Sum(p => (long)p.Length); }
    private sealed record Contents(List<Block> Blocks, List<(BackupEntry Entry, byte[] Meta)> Entries, Dictionary<UInt128, (Block Block, int At, int Length)> Parts, long End, bool IsDamaged);

    /// <summary>古い順。読めない所があれば、その前まで。</summary>
    public List<BackupEntry> Entries()
    {
        lock (_lock) return Scan().Entries.ConvertAll(e => e.Entry);
    }

    private Contents Scan()
    {
        if (!File.Exists(path)) return new([], [], [], 0, false);
        using var file = Open();
        return Scan(file);
    }

    private FileStream Open() => new(path, FileMode.Open, FileAccess.Read, FileShare.Read);

    private static Contents Scan(FileStream file)
    {
        List<Block> blocks = [];
        List<(BackupEntry, byte[])> entries = [];
        var (end, whole, isDamaged) = (0L, 0, false);
        var head = new byte[HeadSize];
        if (file.ReadAtLeast(head.AsSpan(0, Header.Length), Header.Length, false) < Header.Length || !head.AsSpan(0, Header.Length).SequenceEqual(Header)) return new([], [], [], 0, file.Length > 0);
        end = Header.Length;
        while (true)
        {
            var start = file.Position;
            var read = file.ReadAtLeast(head, HeadSize, false);
            // 書いている途中で落ちた時は、ここで終わるか、0が並ぶ。
            if (read < HeadSize || head.AsSpan().IndexOfAnyExcept((byte)0) < 0) break;
            var (kind, metaSize, size) = (head[4], BitConverter.ToInt32(head, 5), BitConverter.ToInt32(head, 9));
            if (BitConverter.ToUInt32(head) != Mark || metaSize < 0 || size < 0) { isDamaged = true; break; }
            if (file.Length - file.Position < (long)metaSize + size) break;
            var meta = new byte[metaSize];
            file.ReadExactly(meta);
            if (Sum(kind, size, meta) != BitConverter.ToUInt64(head, 13)) { isDamaged = true; break; }
            if (kind == 1) blocks.Add(new(start, file.Position, size, meta, ReadParts(meta)));
            else if (kind == 2) { entries.Add((ReadEntry(meta), meta)); (end, whole) = (file.Position, blocks.Count); }
            file.Position += size;
        }
        // 一覧に載る前に落ちた分は、中身も確かでないので使わない。
        blocks.RemoveRange(whole, blocks.Count - whole);
        Dictionary<UInt128, (Block, int, int)> parts = [];
        foreach (var block in blocks)
        {
            var at = 0;
            foreach (var (id, length) in block.Parts) { parts.TryAdd(id, (block, at, length)); at += length; }
        }
        return new(blocks, entries, parts, end, isDamaged);
    }

    private static ulong Sum(byte kind, int size, byte[] meta) => BitConverter.ToUInt64(SHA256.HashData([kind, .. BitConverter.GetBytes(size), .. meta]));

    private static (UInt128, int)[] ReadParts(byte[] meta)
    {
        using var from = new BinaryReader(new MemoryStream(meta));
        var parts = new (UInt128, int)[from.ReadInt32()];
        for (var i = 0; i < parts.Length; i++) parts[i] = (ReadId(from), from.ReadInt32());
        return parts;
    }

    private static UInt128 ReadId(BinaryReader from) => new(from.ReadUInt64(), from.ReadUInt64());
    private static void Write(BinaryWriter to, UInt128 id) { to.Write((ulong)(id >> 64)); to.Write((ulong)id); }

    private static BackupEntry ReadEntry(byte[] meta)
    {
        using var from = new BinaryReader(new BrotliStream(new MemoryStream(meta), CompressionMode.Decompress));
        var entry = new BackupEntry(new DateTime(from.ReadInt64(), DateTimeKind.Utc).ToLocalTime(), (BackupKind)from.ReadByte(), from.ReadString(), from.ReadString(), []);
        for (var left = from.ReadInt32(); left > 0; left--)
        {
            var (name, time, length, parts) = (from.ReadString(), new DateTime(from.ReadInt64(), DateTimeKind.Utc), from.ReadInt64(), new UInt128[from.ReadInt32()]);
            for (var i = 0; i < parts.Length; i++) parts[i] = ReadId(from);
            entry.Files.Add(new(name, time, length, parts));
        }
        return entry;
    }

    private static byte[] WriteEntry(BackupEntry entry)
    {
        var result = new MemoryStream();
        using (var to = new BinaryWriter(new BrotliStream(result, CompressionLevel.SmallestSize)))
        {
            to.Write(entry.Time.ToUniversalTime().Ticks);
            to.Write((byte)entry.Kind);
            to.Write(entry.Folder);
            to.Write(entry.Def);
            to.Write(entry.Files.Count);
            foreach (var file in entry.Files)
            {
                to.Write(file.Name);
                to.Write(file.Time.Ticks);
                to.Write(file.Length);
                to.Write(file.Parts.Length);
                foreach (var id in file.Parts) Write(to, id);
            }
        }
        return result.ToArray();
    }

    /// <summary>ファイルを元の中身にして、順に渡す。中身が壊れていれば InvalidDataException。</summary>
    public void Read(IEnumerable<BackupFile> files, Action<BackupFile, byte[]> take)
    {
        lock (_lock)
        {
            using var from = Open();
            var known = Scan(from);
            Dictionary<Block, byte[]> open = [];
            foreach (var file in files) take(file, Read(from, known, file.Parts, open));
        }
    }

    public byte[] Read(BackupFile file)
    {
        byte[] result = [];
        Read([file], (_, bytes) => result = bytes);
        return result;
    }

    private static byte[] Read(FileStream from, Contents known, IReadOnlyList<UInt128> parts, Dictionary<Block, byte[]> open)
    {
        var all = new (Block Block, int At, int Length)[parts.Count];
        for (var i = 0; i < all.Length; i++) if (!known.Parts.TryGetValue(parts[i], out all[i])) throw Broken(from);
        var (result, at) = (new byte[all.Sum(p => (long)p.Length)], 0);
        for (var i = 0; i < all.Length; i++)
        {
            if (!open.TryGetValue(all[i].Block, out var raw))
            {
                // 大きなキャラで、開いた分がメモリーにたまり続けないようにする。
                if (open.Count >= 16) open.Clear();
                open[all[i].Block] = raw = Unpack(from, all[i].Block);
            }
            var part = raw.AsSpan(all[i].At, all[i].Length);
            if (IdOf(part) != parts[i]) throw Broken(from);
            part.CopyTo(result.AsSpan(at));
            at += part.Length;
        }
        return result;
    }

    private static byte[] Unpack(FileStream from, Block block)
    {
        var (packed, raw) = (new byte[block.Length], new byte[block.Raw]);
        from.Position = block.At;
        from.ReadExactly(packed);
        return BrotliDecoder.TryDecompress(packed, raw, out var size) && size == raw.Length ? raw : throw Broken(from);
    }

    private static InvalidDataException Broken(FileStream file) => new(System.IO.Path.GetFileName(file.Name));

    // ---- 足す ----

    /// <summary>今のファイルを足す。</summary>
    /// <param name="paths">実際の場所。</param>
    /// <returns>前と同じで、足すものがなければ false。</returns>
    public bool Add(BackupKind kind, string folder, string def, IEnumerable<string> paths)
    {
        // 似たものを近くに置くと、よく縮む。
        var sorted = paths.OrderBy(System.IO.Path.GetExtension, StringComparer.OrdinalIgnoreCase).ThenBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
        while (true)
        {
            HashSet<UInt128> known;
            lock (_lock) known = [.. Scan().Parts.Keys];
            // 大きなキャラでは時間がかかるので、縮める間は、ほかの保存を待たせない。
            var packer = new Packer(isQuick: kind == BackupKind.BeforeSave);
            List<BackupFile> files = [];
            foreach (var path in sorted)
            {
                var (time, bytes) = (File.GetLastWriteTimeUtc(path), File.ReadAllBytes(path));
                List<UInt128> parts = [];
                foreach (var part in Cut(bytes))
                {
                    var id = IdOf(bytes.AsSpan(part));
                    parts.Add(id);
                    if (known.Add(id)) packer.Add(id, bytes.AsSpan(part));
                }
                files.Add(new(NameIn(folder, path), time, bytes.Length, [.. parts]));
            }
            var entry = new BackupEntry(DateTime.Now, kind, folder, def, files);
            var blocks = packer.Finish();
            lock (_lock)
            {
                var now = Scan();
                if (HasSame(now, entry)) return false;
                // 縮めている間に古いものが消され、当てにしたかたまりがなくなっていたら、やり直す。
                var made = blocks.SelectMany(b => b.Parts).Select(p => p.Id).ToHashSet();
                if (!files.TrueForAll(f => Array.TrueForAll(f.Parts, p => made.Contains(p) || now.Parts.ContainsKey(p)))) continue;
                Append(now, blocks, entry);
                return true;
            }
        }
    }

    private static bool HasSame(Contents now, BackupEntry entry)
    {
        if (entry.Kind == BackupKind.BeforeSave) return entry.Files.TrueForAll(f => now.Entries.FindLast(e => e.Entry.Find(f.Name) is not null).Entry?.Find(f.Name)?.HasSame(f) == true);
        return now.Entries.FindLast(e => e.Entry.Kind == BackupKind.Character).Entry is { } last && last.Files.Count == entry.Files.Count && entry.Files.TrueForAll(f => last.Find(f.Name)?.HasSame(f) == true);
    }

    private void Append(Contents now, List<Packed> blocks, BackupEntry entry)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        // 途中が壊れている時は、後ろを捨てる前に、そのままの写しを残す。
        if (now.IsDamaged && !File.Exists(path + ".damaged")) File.Copy(path, path + ".damaged");
        using var file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1 << 16);
        try
        {
            file.SetLength(now.End);
            file.Position = now.End;
            if (now.End == 0) file.Write(Header);
            foreach (var block in blocks) Write(file, 1, block.Meta, block.Bytes);
            // 中身が先に、確かに書かれているようにする。
            file.Flush(flushToDisk: true);
            Write(file, 2, WriteEntry(entry), []);
            file.Flush(flushToDisk: true);
        }
        catch (IOException)
        {
            try { file.SetLength(now.End); } catch (IOException) { }
            throw;
        }
    }

    private static void Write(Stream to, byte kind, byte[] meta, ReadOnlySpan<byte> bytes)
    {
        to.Write(BitConverter.GetBytes(Mark));
        to.WriteByte(kind);
        to.Write(BitConverter.GetBytes(meta.Length));
        to.Write(BitConverter.GetBytes(bytes.Length));
        to.Write(BitConverter.GetBytes(Sum(kind, bytes.Length, meta)));
        to.Write(meta);
        to.Write(bytes);
    }

    private sealed record Packed((UInt128 Id, int Length)[] Parts, byte[] Meta, byte[] Bytes);

    /// <summary>かたまりを並べて、まとめて縮める。</summary>
    /// <param name="isQuick">保存を待たせている時。大きな分は、縮み方より速さを取る。</param>
    private sealed class Packer(bool isQuick)
    {
        private readonly SemaphoreSlim _free = new(Math.Max(1, Environment.ProcessorCount / 2));
        private readonly List<Task<Packed>> _made = [];
        private MemoryStream _raw = new();
        private List<(UInt128, int)> _parts = [];

        public void Add(UInt128 id, ReadOnlySpan<byte> bytes)
        {
            _raw.Write(bytes);
            _parts.Add((id, bytes.Length));
            if (_raw.Length >= BlockSize) Close();
        }

        public List<Packed> Finish()
        {
            if (_parts.Count > 0) Close();
            return [.. Task.WhenAll(_made).GetAwaiter().GetResult()];
        }

        private void Close()
        {
            var (raw, parts, quality) = (_raw, _parts.ToArray(), isQuick && _raw.Length > 1 << 20 ? 5 : 11);
            (_raw, _parts) = (new(), []);
            _free.Wait();
            _made.Add(Task.Run(() =>
            {
                try
                {
                    var packed = new byte[BrotliEncoder.GetMaxCompressedLength((int)raw.Length)];
                    if (!BrotliEncoder.TryCompress(raw.GetBuffer().AsSpan(0, (int)raw.Length), packed, out var size, quality, 24)) throw new InvalidOperationException();
                    var meta = new MemoryStream();
                    using var to = new BinaryWriter(meta);
                    to.Write(parts.Length);
                    foreach (var (id, length) in parts) { Write(to, id); to.Write(length); }
                    return new Packed(parts, meta.ToArray(), packed[..size]);
                }
                finally { _free.Release(); }
            }));
        }
    }

    // ---- 分ける ----

    private static UInt128 IdOf(ReadOnlySpan<byte> bytes)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(bytes, hash);
        return new(BitConverter.ToUInt64(hash), BitConverter.ToUInt64(hash[8..]));
    }

    private static readonly ulong[] Gear = MakeGear();

    private static ulong[] MakeGear()
    {
        var gear = new ulong[256];
        var seed = 0UL;
        for (var i = 0; i < 256; i++)
        {
            seed += 0x9E3779B97F4A7C15;
            var z = (seed ^ (seed >> 30)) * 0xBF58476D1CE4E5B9;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EB;
            gear[i] = z ^ (z >> 31);
        }
        return gear;
    }

    /// <summary>直前の64バイトの並びで境目を決める。途中に書き足しても、離れた所の境目は動かない。1つは8〜128KB、平均で約40KB。</summary>
    private static IEnumerable<Range> Cut(byte[] bytes)
    {
        for (var start = 0; start < bytes.Length;)
        {
            var end = EndOf(bytes, start);
            yield return start..end;
            start = end;
        }
    }

    private static int EndOf(byte[] bytes, int start)
    {
        var (at, last, hash) = (Math.Min(start + (8 << 10), bytes.Length), (int)Math.Min(start + (128L << 10), bytes.Length), 0UL);
        for (var i = Math.Max(start, at - 64); i < at; i++) hash = (hash << 1) + Gear[bytes[i]];
        while (at < last)
        {
            if (hash >> 49 == 0) break; // 上の15ビット
            hash = (hash << 1) + Gear[bytes[at++]];
        }
        return at;
    }

    /// <summary>キャラのフォルダーの中なら、そこから見た名前。外なら、場所そのまま。</summary>
    public static string NameIn(string folder, string path)
    {
        var name = System.IO.Path.GetRelativePath(folder, path);
        return name == ".." || name.StartsWith("..\\") || System.IO.Path.IsPathRooted(name) ? System.IO.Path.GetFullPath(path) : name;
    }

    // ---- 比べる ----

    /// <summary>最後にキャラ全体を残した時から、変わったファイルの数を調べる。</summary>
    public BackupState Compare(string folder, IReadOnlyCollection<string> paths)
    {
        var last = Entries().FindLast(e => e.Kind == BackupKind.Character);
        var (changed, bytes) = (0, 0L);
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            var file = new FileInfo(path);
            var name = NameIn(folder, path);
            seen.Add(name);
            bytes += file.Length;
            if (last?.Find(name) is not { } before || before.Length != file.Length) { changed++; continue; }
            if (before.Time == file.LastWriteTimeUtc) continue;
            var now = File.ReadAllBytes(path);
            if (!Cut(now).Select(r => IdOf(now.AsSpan(r))).SequenceEqual(before.Parts)) changed++;
        }
        // 外のファイルは、同じフォルダーの別のDEFが使うものかもしれないので、数えない。
        if (last is not null) changed += last.Files.Count(f => !f.IsOutside && !seen.Contains(f.Name));
        return new(last?.Time, changed, paths.Count, bytes);
    }

    // ---- 減らす ----

    /// <summary>古い分を外していった時の大きさを、書き直さずに見積もる。</summary>
    internal sealed class Trimmer
    {
        private readonly CharacterBackup _backup;
        private readonly Contents _known;
        private readonly Dictionary<UInt128, int> _uses = [];
        private readonly Dictionary<Block, long> _used = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<BackupEntry> _gone = new(ReferenceEqualityComparer.Instance);

        public Trimmer(CharacterBackup backup)
        {
            _backup = backup;
            lock (backup._lock) _known = backup.Scan();
            foreach (var id in _known.Entries.SelectMany(e => e.Entry.Files).SelectMany(f => f.Parts))
            {
                _uses[id] = _uses.GetValueOrDefault(id) + 1;
                if (_uses[id] == 1 && _known.Parts.TryGetValue(id, out var part)) _used[part.Block] = _used.GetValueOrDefault(part.Block) + part.Length;
            }
        }

        public List<BackupEntry> Entries => _known.Entries.ConvertAll(e => e.Entry);

        /// <returns>減る量の見積もり。</returns>
        public long Drop(BackupEntry entry)
        {
            _gone.Add(entry);
            long freed = HeadSize + _known.Entries.Find(e => ReferenceEquals(e.Entry, entry)).Meta.Length;
            foreach (var id in entry.Files.SelectMany(f => f.Parts))
            {
                if (--_uses[id] > 0 || !_known.Parts.TryGetValue(id, out var part)) continue;
                var before = SizeOf(part.Block, _used[part.Block]);
                freed += before - SizeOf(part.Block, _used[part.Block] -= part.Length);
            }
            return freed;
        }

        private static bool IsSparse(Block block, long used) => used * 2 < block.Raw;
        private static long SizeOf(Block block, long used) => IsSparse(block, used) ? (long)(block.Length * (double)used / block.Raw) : block.Length;

        /// <summary>外した分を除いて書き直す。</summary>
        /// <returns>減った量。</returns>
        public long Apply()
        {
            if (_gone.Count == 0) return 0;
            lock (_backup._lock)
            {
                var path = _backup.Path;
                // 調べたあとに増えた分も残す。
                using (var from = _backup.Open())
                {
                    var now = Scan(from);
                    if (now.IsDamaged) return 0;
                    var gone = _gone.Select(e => (e.Time, e.Kind, e.Files[0].Name)).ToHashSet();
                    var kept = now.Entries.Where(e => !gone.Contains((e.Entry.Time, e.Entry.Kind, e.Entry.Files[0].Name))).ToList();
                    var needed = kept.SelectMany(e => e.Entry.Files).SelectMany(f => f.Parts).ToHashSet();
                    using var to = new FileStream(path + ".mwtmp", FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
                    to.Write(Header);
                    var packer = new Packer(isQuick: true);
                    foreach (var block in now.Blocks)
                    {
                        var used = block.Parts.Where(p => needed.Contains(p.Id) && ReferenceEquals(now.Parts[p.Id].Block, block)).ToList();
                        if (used.Count == 0) continue;
                        // 使わない分が多いまとまりだけ、詰め直す。
                        if (IsSparse(block, used.Sum(p => (long)p.Length)))
                        {
                            var raw = Unpack(from, block);
                            foreach (var (id, length) in used) packer.Add(id, raw.AsSpan(now.Parts[id].At, length));
                            continue;
                        }
                        var bytes = new byte[block.Length];
                        from.Position = block.At;
                        from.ReadExactly(bytes);
                        CharacterBackup.Write(to, 1, block.Meta, bytes);
                    }
                    foreach (var block in packer.Finish()) CharacterBackup.Write(to, 1, block.Meta, block.Bytes);
                    foreach (var (_, meta) in kept) CharacterBackup.Write(to, 2, meta, []);
                    to.Flush(flushToDisk: true);
                }
                var before = new FileInfo(path).Length;
                File.Move(path + ".mwtmp", path, overwrite: true);
                return before - new FileInfo(path).Length;
            }
        }
    }
}
