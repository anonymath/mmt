using System.Diagnostics;

namespace Workbench.Debug;

/// <summary>試合の音の一続き。MUGENが出した音をそのまま録ったもの。左右を交互に並べる。</summary>
/// <param name="From">録り始めから数えた、先頭の位置。</param>
/// <param name="Places">フレームごとの位置。FirstFrame から順に続く。</param>
public sealed record SoundClip(int FirstFrame, long From, int[] Places, short[] Samples)
{
    public const int Rate = SoundCapture.Rate;
    internal const int HeadSize = 20;

    public long End => From + Samples.Length / 2;

    /// <summary>普通の速さで進んでいたか。高速や遅い速度で動かした所の音は、等速の再生に合わない。</summary>
    public bool IsSteady { get; } = Places.Length < 3 || Median(Places) is > Rate / 60 * .8 and < Rate / 60 * 1.25;

    private static double Median(int[] places) => places.Skip(1).Zip(places, (b, a) => b - a).Order().ElementAt((places.Length - 1) / 2);

    /// <summary>先頭のフレーム、フレームの数、先頭の位置、長さ、フレームごとの位置、縮めた音。</summary>
    internal byte[] ToBytes(Adpcm codec)
    {
        var output = new MemoryStream();
        using var w = new BinaryWriter(output);
        w.Write(FirstFrame); w.Write(Places.Length); w.Write(From); w.Write(Samples.Length / 2);
        foreach (var p in Places) w.Write(p);
        if (Array.Exists(Samples, s => s != 0)) codec.Write(w, Samples);
        return output.ToArray();
    }

    /// <exception cref="InvalidDataException">壊れている。</exception>
    internal static SoundClip Read(byte[] data)
    {
        var b = new Block(data);
        if (data.Length < HeadSize || b.I32(4) is not (> 0 and <= 3600 and var count) || b.I32(16) is not (>= 0 and <= Rate * 60 and var length) || data.Length < HeadSize + count * 4) throw new InvalidDataException();
        var at = HeadSize + count * 4;
        var samples = new short[length * 2];
        // 無音は、長さだけを残してある。
        if (data.Length > at) Adpcm.Read(data.AsSpan(at), samples);
        return new(b.I32(0), BitConverter.ToInt64(data, 8), [.. Enumerable.Range(0, count).Select(i => b.I32(HeadSize + i * 4))], samples);
    }
}

/// <summary>16bitの音を4bitに縮める (IMA ADPCM)。1分で約2.6MB。</summary>
internal sealed class Adpcm
{
    private static readonly int[] Steps = [.. Enumerable.Range(0, 89).Select(i => StepOf(i))];
    private static readonly int[] Moves = [-1, -1, -1, -1, 2, 4, 6, 8];
    private readonly (int Value, int Index)[] _state = new (int, int)[2];

    // 1つ上がるごとに約1.1倍。書く側も読む側もこの表だけを使う。
    private static int StepOf(int i) => (int)Math.Min(32767, Math.Round(7 * Math.Pow(32767 / 7.0, i / 88.0)));

    public void Write(BinaryWriter output, short[] samples)
    {
        // 続きから始められるよう、前の終わりの状態を先頭に置く。
        foreach (var (value, index) in _state) { output.Write((short)value); output.Write((byte)index); }
        for (var i = 0; i + 1 < samples.Length; i += 2) output.Write((byte)(Encode(ref _state[0], samples[i]) | Encode(ref _state[1], samples[i + 1]) << 4));
    }

    public static void Read(ReadOnlySpan<byte> data, short[] samples)
    {
        if (data.Length != 6 + samples.Length / 2 || data[2] > 88 || data[5] > 88) throw new InvalidDataException();
        var (left, right) = (((int)BitConverter.ToInt16(data), (int)data[2]), ((int)BitConverter.ToInt16(data[3..]), (int)data[5]));
        for (var i = 0; i < samples.Length / 2; i++) (samples[i * 2], samples[i * 2 + 1]) = (Decode(ref left, data[6 + i] & 15), Decode(ref right, data[6 + i] >> 4));
    }

    private static int Encode(ref (int Value, int Index) state, int sample)
    {
        var gap = sample - state.Value;
        var code = Math.Min(7, Math.Abs(gap) * 4 / Steps[state.Index]) | (gap < 0 ? 8 : 0);
        Decode(ref state, code);
        return code;
    }

    private static short Decode(ref (int Value, int Index) state, int code)
    {
        var move = Steps[state.Index] * ((code & 7) * 2 + 1) / 8;
        state = (Math.Clamp(state.Value + ((code & 8) != 0 ? -move : move), short.MinValue, short.MaxValue), Math.Clamp(state.Index + Moves[code & 7], 0, 88));
        return (short)state.Value;
    }
}

/// <summary>録った音を、どのフレームの時のものかと一緒に、約1秒ずつに分ける。</summary>
internal sealed class SoundTrack : IDisposable
{
    private const int ClipFrames = 60, Tail = SoundClip.Rate / 10, Gap = SoundClip.Rate / 2;

    private readonly Lock _lock = new();
    private readonly Action<byte[]> _add;
    private readonly SoundCapture? _capture;
    private readonly Adpcm _codec = new();
    private readonly List<short> _samples = [];
    private readonly List<long> _frames = [];
    private readonly Queue<(int FirstFrame, long[] Frames, long End)> _waiting = new();
    private int _first;
    /// <summary>_samples の先頭の位置、最後に届いた音の位置と時刻。</summary>
    private long _start, _place, _time;

    /// <param name="add">分けたものを、できた順に受け取る。</param>
    public SoundTrack(int pid, Action<byte[]> add) : this(add) => _capture = new SoundCapture(pid, Hear);

    internal SoundTrack(Action<byte[]> add) => _add = add;

    private long Heard => _start + _samples.Count / 2;

    internal void Hear(short[] samples, long time)
    {
        lock (_lock)
        {
            (_place, _time) = (Heard, time);
            _samples.AddRange(samples);
            // 一時停止の間の音は残さない。
            if (_frames.Count > 0 && Heard - _frames[^1] > SoundClip.Rate) Close(_frames[^1] + Tail);
            Trim();
        }
    }

    /// <param name="frame">記録の何番目のフレームか。</param>
    public void AddFrame(int frame, long time)
    {
        lock (_lock)
        {
            if (_time != 0)
            {
                var place = Math.Max(_start, _place + (long)((time - _time) * (double)SoundClip.Rate / Stopwatch.Frequency));
                if (_frames.Count > 0) place = Math.Max(place, _frames[^1]);
                if (_frames.Count > 0 && place - _frames[^1] > Gap) Close(_frames[^1] + Tail);
                else if (_frames.Count == ClipFrames) Close(place);
                if (_frames.Count == 0) _first = frame;
                _frames.Add(place);
            }
            Send(false);
        }
    }

    private void Close(long end)
    {
        _waiting.Enqueue((_first, [.. _frames], end));
        _frames.Clear();
    }

    private void Trim()
    {
        var keep = _waiting.TryPeek(out var next) ? next.Frames[0] : _frames.Count > 0 ? _frames[0] : Heard - Gap;
        // 詰めるのは、まとめて。
        if (keep - _start < SoundClip.Rate) return;
        _samples.RemoveRange(0, (int)Math.Min(_samples.Count, (keep - _start) * 2));
        _start = keep;
    }

    /// <summary>音は少し遅れて届くので、終わりまでそろったものから渡す。</summary>
    private void Send(bool all)
    {
        while (_waiting.TryPeek(out var clip) && (all || Heard >= clip.End))
        {
            _waiting.Dequeue();
            var from = clip.Frames[0];
            var samples = new short[(clip.End - from) * 2];
            var at = (int)(from - _start) * 2;
            if (at < _samples.Count) _samples.CopyTo(at, samples, 0, Math.Min(samples.Length, _samples.Count - at));
            _add(new SoundClip(clip.FirstFrame, from, [.. clip.Frames.Select(f => (int)(f - from))], samples).ToBytes(_codec));
        }
    }

    public void Dispose()
    {
        if (_capture is not null) Thread.Sleep(150); // 最後の音が届くまで
        _capture?.Dispose();
        lock (_lock)
        {
            if (_frames.Count > 0) Close(_frames[^1] + Tail);
            Send(true);
        }
    }
}
