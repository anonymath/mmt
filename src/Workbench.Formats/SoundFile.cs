using System.Buffers.Binary;

namespace Workbench.Formats;

/// <summary>WAVの中身。</summary>
/// <param name="Tag">形式の番号。1が無圧縮、3が小数。</param>
/// <param name="IsExtended">形式の番号を後ろに書く、新しい書き方。</param>
public sealed record Wave(int Tag, bool IsExtended, int Channels, int Rate, int Bits, ReadOnlyMemory<byte> Samples)
{
    private int Frame => Channels * Bits / 8;
    public int Length => Samples.Length / Frame;
    public double Seconds => (double)Length / Rate;
    /// <summary>本体が読める形式か。読めない音が1つでもあると、起動が止まる (実測、survey_snd.py)。</summary>
    public bool IsReadable => Tag == 1 && !IsExtended && Bits is 8 or 16 && Channels is 1 or 2;

    /// <summary>WAVとして読めなければ null。長さの欄が実際と違うものもよくあるので、ある分だけを読む。</summary>
    public static Wave? Read(ReadOnlyMemory<byte> file)
    {
        var s = file.Span;
        if (s.Length < 12 || !s.StartsWith("RIFF"u8) || !s[8..].StartsWith("WAVE"u8)) return null;
        Wave? format = null;
        for (long at = 12; at + 8 <= s.Length;)
        {
            var id = s.Slice((int)at, 4);
            var body = (int)at + 8;
            var size = BinaryPrimitives.ReadUInt32LittleEndian(s[((int)at + 4)..]);
            var length = (int)Math.Min(size, s.Length - body);
            if (id.SequenceEqual("fmt "u8) && length >= 16)
            {
                var f = s.Slice(body, length);
                int Short(int i) => BinaryPrimitives.ReadUInt16LittleEndian(file.Span[(body + i)..]);
                var (tag, isExtended) = (Short(0), Short(0) == 0xFFFE);
                if (isExtended && length >= 26) tag = Short(24);
                format = new(tag, isExtended, Short(2), (int)BinaryPrimitives.ReadUInt32LittleEndian(f[4..]), Short(14), default);
                if (format.Channels == 0 || format.Rate <= 0 || format.Bits is not (8 or 16 or 24 or 32)) return null;
            }
            else if (id.SequenceEqual("data"u8) && format is not null) return format with { Samples = file.Slice(body, length - length % format.Frame) };
            at = body + (long)size + (size & 1);
        }
        return null;
    }

    /// <summary>1つ分を -1〜1 で。</summary>
    private double At(int frame, int channel)
    {
        var s = Samples.Span[(frame * Frame + channel * Bits / 8)..];
        return Bits switch
        {
            8 => (s[0] - 128) / 128.0,
            16 => BinaryPrimitives.ReadInt16LittleEndian(s) / 32768.0,
            24 => ((s[0] << 8 | s[1] << 16 | s[2] << 24) >> 8) / 8388608.0,
            _ => Tag == 3 ? BinaryPrimitives.ReadSingleLittleEndian(s) : BinaryPrimitives.ReadInt32LittleEndian(s) / 2147483648.0,
        };
    }

    /// <summary>16bitにした写し。</summary>
    /// <param name="volume">音量を掛ける。</param>
    /// <param name="pan">-1 で左だけ、1 で右だけ。0 でなければ2チャンネルになる。</param>
    public Wave To16(double volume = 1, double pan = 0)
    {
        // shortcut: 3つ目より後ろのチャンネルは捨てる。5.1chの声が欠ける時は、混ぜるように変える。
        var channels = pan != 0 ? 2 : Math.Min(Channels, 2);
        double[] gain = [volume * Math.Min(1, 1 - pan), volume * Math.Min(1, 1 + pan)];
        var bytes = new byte[Length * channels * 2];
        for (var i = 0; i < Length; i++)
            for (var c = 0; c < channels; c++) BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan((i * channels + c) * 2), (short)Math.Clamp(Math.Round(At(i, Math.Min(c, Channels - 1)) * gain[c] * 32768), short.MinValue, short.MaxValue));
        return new(1, false, channels, Rate, 16, bytes);
    }

    public byte[] ToFile()
    {
        var file = new byte[44 + Samples.Length + (Samples.Length & 1)];
        var s = file.AsSpan();
        void Put(int at, int value) => BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(at), value);
        "RIFF"u8.CopyTo(s); Put(4, file.Length - 8); "WAVEfmt "u8.CopyTo(s[8..]); Put(16, 16);
        BinaryPrimitives.WriteInt16LittleEndian(s[20..], (short)Tag); BinaryPrimitives.WriteInt16LittleEndian(s[22..], (short)Channels);
        Put(24, Rate); Put(28, Rate * Frame);
        BinaryPrimitives.WriteInt16LittleEndian(s[32..], (short)Frame); BinaryPrimitives.WriteInt16LittleEndian(s[34..], (short)Bits);
        "data"u8.CopyTo(s[36..]); Put(40, Samples.Length); Samples.Span.CopyTo(s[44..]);
        return file;
    }

    /// <param name="from">1つ分を1と数えた場所。</param>
    public Wave Part(int from, int to) => this with { Samples = Samples[(from * Frame)..(to * Frame)] };
    public Wave Without(int from, int to) => this with { Samples = (byte[])[.. Samples.Span[..(from * Frame)], .. Samples.Span[(to * Frame)..]] };
    public bool IsLike(Wave other) => (Tag, Channels, Rate, Bits) == (other.Tag, other.Channels, other.Rate, other.Bits);
    /// <summary>形式が同じ音を、後ろにつなぐ。</summary>
    public Wave With(Wave next) => this with { Samples = (byte[])[.. Samples.Span, .. next.Samples.Span] };
    /// <summary>値を読める形式か。</summary>
    public bool IsPlain => Tag is 1 or 3;

    /// <summary>前と後ろの、ほとんど聞こえない所を除く。全部がそうなら、そのまま。</summary>
    // shortcut: 聞こえないとみなす大きさは1%で決め打ち。録音の雑音が残って困るなら、選べるようにする。
    public Wave Trimmed()
    {
        bool IsQuiet(int i) { for (var c = 0; c < Channels; c++) if (Math.Abs(At(i, c)) > .01) return false; return true; }
        var (from, to) = (0, Length);
        while (from < to && IsQuiet(from)) from++;
        while (to > from && IsQuiet(to - 1)) to--;
        return from == to ? this : Part(from, to);
    }

    /// <summary>大きさを減らす。元より細かくはしない。</summary>
    /// <param name="rate">これより低い音は、そのままの周波数にする。</param>
    /// <param name="freqmul">PlaySndのfreqmulと同じ。大きいほど高く、短くなる。</param>
    public Wave Convert(int rate, bool isByte, bool isMono, double volume, double freqmul = 1)
    {
        rate = Math.Min(rate, Rate);
        var (channels, bits) = (isMono ? 1 : Math.Min(Channels, 2), isByte || Bits == 8 ? 8 : 16);
        // 早送りや遅回しをした時の周波数。
        var played = (int)Math.Clamp(Math.Round(Rate * freqmul), 1, int.MaxValue);
        if (volume == 1 && played == Rate && IsReadable && (rate, channels, bits) == (Rate, Channels, Bits)) return this;
        var length = Length == 0 ? 0 : Math.Max(1, (int)((long)Length * rate / played));
        var bytes = new byte[length * channels * bits / 8];
        for (var i = 0; i < length; i++)
        {
            // 間引くだけだと雑音が乗るので、まとめる分の平均にする。
            var (from, to) = ((int)((long)i * played / rate), (int)Math.Min(Length, Math.Max((long)i * played / rate + 1, (i + 1L) * played / rate)));
            for (var c = 0; c < channels; c++)
            {
                var value = 0.0;
                // 半端な倍率で平均にすると、まとめる数がばらついて濁るので、前後の間を取る。
                if (played != Rate && played < rate * 2L)
                {
                    var part = (double)((long)i * played % rate) / rate;
                    value = Mixed(from, c) * (1 - part) + Mixed(Math.Min(from + 1, Length - 1), c) * part;
                }
                else for (var k = from; k < to; k++) value += Mixed(k, c) / (to - from);
                value *= volume;
                if (bits == 8) bytes[i * channels + c] = (byte)Math.Clamp(Math.Round(value * 128) + 128, 0, 255);
                else BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan((i * channels + c) * 2), (short)Math.Clamp(Math.Round(value * 32768), short.MinValue, short.MaxValue));
            }
        }
        return new(1, false, channels, rate, bits, bytes);

        double Mixed(int k, int c)
        {
            if (!isMono) return At(k, c);
            var sum = 0.0;
            for (var s = 0; s < Channels; s++) sum += At(k, s) / Channels;
            return sum;
        }
    }

    /// <summary>波形を描くための、横に分けた区切りごとの一番下と上。</summary>
    /// <param name="start">見せる始まり。</param>
    /// <param name="length">見せる長さ。</param>
    public (double Low, double High)[] Peaks(int columns, int start, int length)
    {
        var peaks = new (double Low, double High)[Math.Max(0, columns)];
        for (var x = 0; x < peaks.Length && length > 0; x++)
        {
            var from = start + (int)((long)x * length / columns);
            // 1つ前の点も入れると、短い音でも線がつながる。
            var (low, high) = (1.0, -1.0);
            for (var i = Math.Max(0, from - 1); i < Math.Min(Length, Math.Max(from + 1, start + (long)(x + 1) * length / columns)); i++)
                for (var c = 0; c < Channels; c++) { var v = At(i, c); (low, high) = (Math.Min(low, v), Math.Max(high, v)); }
            peaks[x] = (low, high);
        }
        return peaks;
    }
}

/// <summary>SNDの中の音1つ。番号を変えても、音の中身は触らない。</summary>
public sealed class Sound(int group, int number, ReadOnlyMemory<byte> data)
{
    private readonly Lazy<Wave?> _wave = new(() => Wave.Read(data));
    public int Group => group;
    public int Number => number;
    /// <summary>入っていたままのWAV。</summary>
    public ReadOnlyMemory<byte> Data => data;
    public Wave? Wave => _wave.Value;
    public bool IsReadable => Wave is { IsReadable: true };
    public override string ToString() => $"{group}, {number}";
}

public sealed class SoundFile
{
    private const int HeaderSize = 512, SubHeaderSize = 16;
    private static readonly byte[] Signature = "ElecbyteSnd\0"u8.ToArray();
    private readonly byte[] _header;

    private SoundFile(byte[] header, List<Sound> sounds) => (_header, Sounds) = (header, sounds);

    /// <summary>書かれた順。番号が重なる時は、前のものだけが鳴る (実測)。</summary>
    public IReadOnlyList<Sound> Sounds { get; }

    private static SoundFile Empty()
    {
        var header = new byte[HeaderSize];
        Signature.CopyTo(header, 0);
        header[12] = 4;
        return new(header, []);
    }

    /// <exception cref="InvalidDataException">SNDではない。</exception>
    public static SoundFile Read(byte[] file)
    {
        if (file.Length == 0) return Empty(); // 音がないキャラに、空のファイルを置く作者が多い
        if (file.Length < HeaderSize || !file.AsSpan().StartsWith(Signature)) throw new InvalidDataException();
        int Int(long at) => BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan((int)at));
        List<Sound> sounds = [];
        var count = (uint)Int(16);
        for (long at = (uint)Int(20); sounds.Count < count && at >= 24 && at + SubHeaderSize <= file.Length;)
        {
            var start = (int)at + SubHeaderSize;
            sounds.Add(new(Int(at + 8), Int(at + 12), file.AsMemory(start, (int)Math.Min((uint)Int(at + 4), file.Length - start))));
            var next = (uint)Int(at);
            if (next <= at) break;
            at = next;
        }
        return new(file[..HeaderSize], sounds);
    }

    /// <summary>作者の書き込みなど、最初の512バイトの残りはそのままにする。</summary>
    public void Write(Stream file, IReadOnlyList<Sound> sounds)
    {
        var header = (byte[])_header.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(16), sounds.Count);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(20), HeaderSize);
        file.Write(header);
        long at = HeaderSize;
        Span<byte> head = stackalloc byte[SubHeaderSize];
        foreach (var sound in sounds)
        {
            at += SubHeaderSize + sound.Data.Length;
            BinaryPrimitives.WriteUInt32LittleEndian(head, checked((uint)at));
            BinaryPrimitives.WriteInt32LittleEndian(head[4..], sound.Data.Length);
            BinaryPrimitives.WriteInt32LittleEndian(head[8..], sound.Group);
            BinaryPrimitives.WriteInt32LittleEndian(head[12..], sound.Number);
            file.Write(head);
            file.Write(sound.Data.Span);
        }
    }
}
