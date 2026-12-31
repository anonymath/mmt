using System.Runtime.InteropServices;
using Workbench.Debug;

namespace Workbench.App;

/// <summary>リプレイの音を混ぜて鳴らす。音の出る所がないパソコンでは、何もしない。</summary>
internal sealed class ReplaySound : IDisposable
{
    private sealed class Playing(HeardSound sound, int frame)
    {
        public HeardSound Sound = sound;
        public readonly int Frame = frame;
        /// <summary>次に出す所 (左右で1つと数える)。</summary>
        public double At;
        /// <summary>記録ではもう鳴っていない。最後まで鳴らして終える。</summary>
        public bool IsLeaving;
    }

    // 短くするほど遅れないが、途切れやすい。約80ミリ秒。
    private const int OutputRate = 44100, BlockLength = 882, BlockCount = 4;

    private readonly Lock _lock = new();
    private readonly List<Playing> _playing = [];
    private readonly AutoResetEvent _wake = new(false);
    private Thread? _output;
    private volatile bool _closed;
    private double _volume = 1;

    /// <summary>0〜1。0で音なし。</summary>
    public double Volume { get => Volatile.Read(ref _volume); set => Volatile.Write(ref _volume, value); }

    /// <summary>1フレーム分進める。</summary>
    /// <param name="isFirst">再生を始めた最初のフレーム。途中からの音は鳴らさず、くり返す音だけを始める。</param>
    public void Advance(int frame, List<HeardSound> heard, bool isFirst)
    {
        lock (_lock)
        {
            foreach (var p in _playing)
            {
                if (heard.Find(h => h.Id == p.Sound.Id) is { } now) p.Sound = now;
                // 終わりまで鳴って消えたのか、途中で止められたのかを、試合の時間で見分ける。遅くや速く再生しても、音の高さは変えないため。
                else if (!p.Sound.IsLoop && (frame - p.Frame) / 60.0 > p.Sound.Seconds - .1) p.IsLeaving = true;
                else if (!p.IsLeaving) p.At = double.PositiveInfinity;
            }
            _playing.RemoveAll(p => double.IsInfinity(p.At));
            foreach (var h in heard)
                if ((!isFirst || h.IsLoop) && !_playing.Exists(p => p.Sound.Id == h.Id)) _playing.Add(new(h, frame));
                // 途中からの音も覚えておかないと、次のフレームで、今始まった音に見える。
                else if (isFirst && !h.IsLoop) _playing.Add(new(h, frame - (int)(h.Seconds * 60)) { At = double.MaxValue });
            if (_playing.Count == 0 || _output is not null) return;
            _output = new Thread(Run) { IsBackground = true, Name = "ReplaySound", Priority = ThreadPriority.AboveNormal };
            _output.Start();
        }
    }

    public void Silence() { lock (_lock) _playing.Clear(); }

    /// <summary>左右を交互に並べて埋める。</summary>
    public void Mix(Span<short> output)
    {
        Span<double> sum = stackalloc double[output.Length];
        sum.Clear();
        lock (_lock)
        {
            foreach (var p in _playing)
            {
                var s = p.Sound;
                var (length, step) = (s.Samples.Length / s.Channels, (double)s.Rate / OutputRate);
                if (length == 0) continue;
                for (var i = 0; i + 1 < output.Length; i += 2, p.At += step)
                {
                    if (p.At >= length) { if (!s.IsLoop) break; p.At %= length; }
                    var at = (int)p.At;
                    var next = at + 1 < length ? at + 1 : s.IsLoop ? 0 : at;
                    double Value(int side) => s.Samples[at * s.Channels + side] + (s.Samples[next * s.Channels + side] - s.Samples[at * s.Channels + side]) * (p.At - at);
                    sum[i] += Value(0) * s.Left;
                    sum[i + 1] += Value(s.Channels - 1) * s.Right;
                }
            }
            _playing.RemoveAll(p => p.IsLeaving && p.At >= p.Sound.Samples.Length / p.Sound.Channels);
        }
        // 真ん中の音は、左右に半分ずつ入っている。
        for (var i = 0; i < output.Length; i++) output[i] = (short)Math.Clamp(sum[i] * 2 * Volume, short.MinValue, short.MaxValue);
    }

    private void Run()
    {
        // 1つ目から順に: 無圧縮、左右、周波数、1秒の大きさ、1つの大きさ、16bit。
        var format = new WaveFormat { Tag = 1, Channels = 2, Rate = OutputRate, Bytes = OutputRate * 4, Align = 4, Bits = 16 };
        if (waveOutOpen(out var device, -1, format, _wake.SafeWaitHandle.DangerousGetHandle(), 0, 0x50000 /* 合図で知らせる */) != 0) return;
        const int size = BlockLength * 4;
        var memory = Marshal.AllocHGlobal(BlockCount * (HeadSize + size));
        Marshal.Copy(new byte[BlockCount * HeadSize], 0, memory, BlockCount * HeadSize);
        nint Head(int i) => memory + i * HeadSize;
        nint Data(int i) => memory + BlockCount * HeadSize + i * size;
        for (var i = 0; i < BlockCount; i++)
        {
            Marshal.WriteIntPtr(Head(i), Data(i));
            Marshal.WriteInt32(Head(i), 8, size);
            waveOutPrepareHeader(device, Head(i), HeadSize);
        }
        var block = new short[BlockLength * 2];
        while (!_closed)
        {
            for (var i = 0; i < BlockCount; i++)
            {
                if ((Marshal.ReadInt32(Head(i), FlagsAt) & 0x10 /* 並んでいる */) != 0) continue;
                Mix(block);
                Marshal.Copy(block, 0, Data(i), block.Length);
                // 使っている間に音の出る所が外されると、失敗する。
                if (waveOutWrite(device, Head(i), HeadSize) != 0) _closed = true;
            }
            _wake.WaitOne(20);
        }
        waveOutReset(device);
        for (var i = 0; i < BlockCount; i++) waveOutUnprepareHeader(device, Head(i), HeadSize);
        waveOutClose(device);
        Marshal.FreeHGlobal(memory);
    }

    public void Dispose()
    {
        _closed = true;
        _wake.Set();
    }

    private const int HeadSize = 48, FlagsAt = 24;

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private sealed class WaveFormat { public short Tag, Channels; public int Rate, Bytes; public short Align, Bits, Extra; }

    [DllImport("winmm")] private static extern int waveOutOpen(out nint device, int which, WaveFormat format, nint callback, nint instance, int flags);
    [DllImport("winmm")] private static extern int waveOutPrepareHeader(nint device, nint head, int size);
    [DllImport("winmm")] private static extern int waveOutWrite(nint device, nint head, int size);
    [DllImport("winmm")] private static extern int waveOutUnprepareHeader(nint device, nint head, int size);
    [DllImport("winmm")] private static extern int waveOutReset(nint device);
    [DllImport("winmm")] private static extern int waveOutClose(nint device);
}
