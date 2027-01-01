using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Workbench.Debug;

/// <summary>
/// ツールが起動したMUGEN。窓は画面の外へ置き、映像はサムネイルでツールの中に映す。
/// 子窓にすると、MUGENがキー入力を受け取らなくなるため (実測)。
/// 入力の待ち行列がつながると、MUGENが固まった時にツールも固まる。親子や所有の関係は作らず、窓への操作は待たずに頼む。
/// </summary>
public sealed class EngineProcess : IDisposable
{
    private const int Away = -20000, ExStyle = -20;
    private readonly Process _process;
    private readonly nint _job;
    private bool _layered;

    private EngineProcess(Process process, nint job, string path, IkemenView? ikemen) => (_process, _job, Path, Ikemen) = (process, job, path, ikemen);

    /// <summary>IKEMENから値を受け取る口。ほかのエンジンでは null。</summary>
    internal IkemenView? Ikemen { get; }

    public string Path { get; }

    public int Id => _process.Id;
    public bool HasExited => _process.HasExited;
    public uint ExitCode => unchecked((uint)_process.ExitCode);

    /// <summary>MUGENの窓。まだ開いていなければ0。</summary>
    public nint Window { get; private set; }

    /// <summary>MUGENがキー入力を受け取る状態か。</summary>
    public bool HasFocus => Window != 0 && GetForegroundWindow() == Window;

    /// <summary>このツールの窓が前面にあるか。前面にある時だけ、ほかの窓を前面にできる。</summary>
    public static bool IsToolInFront
    {
        get
        {
            GetWindowThreadProcessId(GetForegroundWindow(), out var owner);
            return owner == Environment.ProcessId;
        }
    }

    public static EngineProcess Start(MugenInstall install, IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo(install.ExePath, arguments) { WorkingDirectory = install.Folder, UseShellExecute = false };
        var ikemen = Workbench.Formats.Words.KindOf(install.ExePath) == Workbench.Formats.EngineKind.Ikemen ? new IkemenView(install.Folder) : null;
        if (ikemen is not null) start.Environment[IkemenScript.PipeVariable] = ikemen.PipePath;
        Process process;
        try { process = Process.Start(start)!; }
        catch { ikemen?.Dispose(); throw; }
        ikemen?.Console = new(process);
        // ツールが落ちても、見えない場所にMUGENが残らないようにする。
        var job = CreateJobObject(0, null);
        var limit = new JobLimit { Flags = 0x2000 /* 閉じたら終わらせる */ };
        if (!SetInformationJobObject(job, 9, ref limit, Marshal.SizeOf<JobLimit>()) || !AssignProcessToJobObject(job, process.Handle))
        {
            var error = new Win32Exception();
            CloseHandle(job);
            if (!process.HasExited) process.Kill();
            process.Dispose();
            ikemen?.Dispose();
            throw error;
        }
        ikemen?.ExitCode = () => process.HasExited ? unchecked((uint)process.ExitCode) : null;
        return new EngineProcess(process, job, install.ExePath, ikemen);
    }

    /// <summary>
    /// 呼んだスレッドからは、窓の大きさをMUGENと同じ数え方 (画面の拡大率を無視した画素) で扱う。
    /// WinMUGENは拡大率に対応していないため、これがないと125%などの画面で大きさがずれる。
    /// </summary>
    public static void UseEnginePixels() => SetThreadDpiAwarenessContext(-1);

    /// <summary>窓が開いていれば画面の外へ移す。MUGEN自身が動かすこともあるので、くり返し呼ぶ。</summary>
    public void Update()
    {
        if (Window == 0 || !IsWindow(Window))
        {
            Window = Windows.Find(Id, "#32770", exclude: true);
            _layered = false;
        }
        if (Window == 0 || IsHungAppWindow(Window)) return;
        if (!_layered)
        {
            // 普通の窓は画面の外へ出すと描き直されなくなる。半透明にできる種類の窓は、見えなくても描かれ続ける (実測)。
            SetWindowLongPtr(Window, ExStyle, GetWindowLongPtr(Window, ExStyle) | 0x00080000);
            SetLayeredWindowAttributes(Window, 0, 255, 2);
            _layered = true;
        }
        GetWindowRect(Window, out var r);
        if (r.Left != Away) SetWindowPos(Window, 0, Away, 0, 0, 0, 0x0001 | 0x0004 | 0x0010 | 0x4000);
        // 起動直後は小さな窓なので、本来の大きさになるのを待つ。
        IsReady |= GetClientRect(Window, out var c) && c.Right >= 200;
    }

    /// <summary>映像を映せる状態か。</summary>
    public bool IsReady { get; private set; }

    public void Focus()
    {
        if (Window != 0) SetForegroundWindow(Window);
    }

    /// <summary>MUGENのエラー画面の文面。出ていなければ null。</summary>
    public string? ErrorDialog() => HasExited ? null : Windows.ErrorDialogText(Id);

    public void Kill()
    {
        if (!_process.HasExited) _process.Kill();
    }

    public void Dispose()
    {
        CloseHandle(_job);
        Ikemen?.Dispose();
        _process.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobLimit
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public nuint MinSet, MaxSet;
        public uint ActiveProcesses;
        public nuint Affinity;
        public uint Priority, Scheduling;
        public ulong Reads, Writes, Others, ReadBytes, WriteBytes, OtherBytes;
        public nuint ProcessMemory, JobMemory, PeakProcess, PeakJob;
    }

    [DllImport("user32")] private static extern bool IsWindow(nint window);
    [DllImport("user32")] private static extern bool IsHungAppWindow(nint window);
    [DllImport("user32")] private static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint window, int index);
    [DllImport("user32", EntryPoint = "SetWindowLongPtrW")] private static extern nint SetWindowLongPtr(nint window, int index, nint value);
    [DllImport("user32")] private static extern bool SetLayeredWindowAttributes(nint window, uint key, byte alpha, uint flags);
    [DllImport("user32")] private static extern bool GetClientRect(nint window, out Rect rect);
    [DllImport("user32")] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32")] private static extern nint GetForegroundWindow();
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint window, out int pid);
    [DllImport("user32")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int w, int h, uint flags);
    [DllImport("kernel32", CharSet = CharSet.Unicode, EntryPoint = "CreateJobObjectW")] private static extern nint CreateJobObject(nint security, string? name);
    [DllImport("kernel32", SetLastError = true)] private static extern bool SetInformationJobObject(nint job, int kind, ref JobLimit limit, int size);
    [DllImport("kernel32", SetLastError = true)] private static extern bool AssignProcessToJobObject(nint job, nint process);
    [DllImport("kernel32")] private static extern bool CloseHandle(nint handle);
}
