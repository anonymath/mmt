using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Workbench.Debug;

/// <summary>
/// 1つのプログラムが出している音だけを録る。Windows 10 の2004より前と、音の出る所がないパソコンでは、何も録れない。
/// ほかのアプリの音は入らない。
/// </summary>
internal sealed class SoundCapture : IDisposable
{
    public const int Rate = 44100;

    private readonly int _pid;
    private readonly Action<short[], long> _heard;
    private readonly AutoResetEvent _wake = new(false);
    private readonly Thread _thread;
    private volatile bool _closed;

    /// <param name="heard">左右を交互に並べた音と、その先頭の時刻 (Stopwatch と同じ数え方)。録るスレッドから呼ばれる。</param>
    public SoundCapture(int pid, Action<short[], long> heard)
    {
        (_pid, _heard) = (pid, heard);
        _thread = new Thread(Run) { IsBackground = true, Name = "SoundCapture", Priority = ThreadPriority.AboveNormal };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    private void Run()
    {
        // 失敗の種類はWindowsの版やドライバーで違う。音が録れなくても、値と画面の記録は続ける。
        try { Record(); }
        catch (Exception e) { Error = e; }
    }

    /// <summary>録れなかった理由。</summary>
    public Exception? Error { get; private set; }

    private void Record()
    {
        // 起動の種類 (1 = プログラムを選んで録る)、プログラムの番号、0 = そのプログラムと、そこから起動したもの。
        var parameters = Marshal.AllocHGlobal(12);
        var format = Marshal.AllocHGlobal(18);
        try
        {
            Marshal.Copy(new[] { 1, _pid, 0 }, 0, parameters, 3);
            var done = new Completion();
            Check(ActivateAudioInterfaceAsync(@"VAD\Process_Loopback", typeof(IAudioClient).GUID, new Variant { Type = 65 /* BLOB */, Size = 12, Data = parameters }, done, out _));
            if (!done.Ready.Wait(3000) || done.Client is not { } client) { Check(done.Result); return; }
            // 無圧縮、左右、周波数、1秒の大きさ、1つの大きさ、16bit。
            Marshal.Copy(new short[] { 1, 2, unchecked((short)Rate), 0, unchecked((short)(Rate * 4)), (short)(Rate * 4 >> 16), 4, 16, 0 }, 0, format, 9);
            // 鳴っている音を録る、用意できたら合図する、周波数を合わせてもらう。
            client.Initialize(0, 0x20000 | 0x40000 | unchecked((int)0x80000000), 2_000_000, 0, format, 0);
            client.SetEventHandle(_wake.SafeWaitHandle.DangerousGetHandle());
            var capture = (IAudioCaptureClient)client.GetService(typeof(IAudioCaptureClient).GUID);
            client.Start();
            while (!_closed)
            {
                _wake.WaitOne(100);
                while (!_closed && capture.GetNextPacketSize() > 0)
                {
                    capture.GetBuffer(out var data, out var count, out var flags, out _, out var time);
                    var samples = new short[count * 2];
                    if ((flags & 2 /* 無音 */) == 0) Marshal.Copy(data, samples, 0, samples.Length);
                    capture.ReleaseBuffer(count);
                    // 時刻は100ナノ秒単位で届く。
                    if (count > 0) _heard(samples, (long)(time * (Stopwatch.Frequency / 1e7)));
                }
            }
            client.Stop();
            Marshal.ReleaseComObject(capture);
            Marshal.ReleaseComObject(client);
        }
        finally { Marshal.FreeHGlobal(parameters); Marshal.FreeHGlobal(format); }
    }

    private static void Check(int result) => Marshal.ThrowExceptionForHR(result);

    public void Dispose()
    {
        _closed = true;
        _wake.Set();
        _thread.Join(1000);
    }

    private sealed class Completion : ICompletion, IAgile
    {
        public readonly ManualResetEventSlim Ready = new();
        public IAudioClient? Client;
        public int Result;

        public void ActivateCompleted(IOperation operation)
        {
            operation.GetActivateResult(out Result, out var made);
            Client = made as IAudioClient;
            Ready.Set();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Variant { public short Type, A, B, C; public int Size; public nint Data; }

    [DllImport("Mmdevapi", ExactSpelling = true)]
    private static extern int ActivateAudioInterfaceAsync([MarshalAs(UnmanagedType.LPWStr)] string device, in Guid kind, in Variant parameters, ICompletion done, out IOperation operation);

    [ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICompletion { void ActivateCompleted(IOperation operation); }

    /// <summary>どのスレッドから呼ばれてもよい、という印。ないと断られる。</summary>
    [ComImport, Guid("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAgile { }

    [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IOperation { void GetActivateResult(out int result, [MarshalAs(UnmanagedType.IUnknown)] out object? made); }

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        void Initialize(int mode, int flags, long length, long period, nint format, nint session);
        int GetBufferSize();
        long GetStreamLatency();
        int GetCurrentPadding();
        void IsFormatSupported();
        void GetMixFormat();
        void GetDevicePeriod();
        void Start();
        void Stop();
        void Reset();
        void SetEventHandle(nint handle);
        [return: MarshalAs(UnmanagedType.IUnknown)] object GetService(in Guid kind);
    }

    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        void GetBuffer(out nint data, out int count, out int flags, out long position, out long time);
        void ReleaseBuffer(int count);
        int GetNextPacketSize();
    }
}
