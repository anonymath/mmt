using System.Runtime.InteropServices;

namespace Workbench.Debug;

/// <summary>
/// NVIDIAのドライバーに入っているエンコーダー (NVENC) を直接使う。Windowsの部品を通すと、前後のコマの両方から作るコマ (B) が使えず、大きくなる。
/// 構造体は、公開されている仕様 (NVENC API 12.1) の大きさと位置で書く。ドライバーは古い版の呼び方も受け付ける。
/// </summary>
internal static class NvidiaEncoder
{
    /// <param name="Time">絵としての順番。</param>
    public readonly record struct Packet(byte[] Data, int Time, bool IsKey);

    private const uint Api = 12 | 1 << 24;
    private static uint Version(uint of, bool isWide = false) => Api | of << 16 | 7u << 28 | (isWide ? 1u << 31 : 0);

    private static readonly Guid H264 = new("6bc82762-4e63-4ca4-aa85-1e50f321f6bf"),
        High = new("e7cbc309-4f7a-4b89-af2a-d537c92be310"), P7 = new("84848c12-6f71-4c13-931b-53e283f57974");

    /// <summary>関数の表の中の番号。</summary>
    private enum Call { GetCaps = 7, InitializeEncoder = 11, CreateInput = 12, DestroyInput = 13, CreateOutput = 14, DestroyOutput = 15, Encode = 16, LockOutput = 17, UnlockOutput = 18, LockInput = 19, UnlockInput = 20, Destroy = 27, Open = 29, GetPreset = 39 }

    private delegate int One(nint a);
    private delegate int Two(nint a, nint b);
    private delegate int Caps(nint encoder, Guid codec, nint what, nint value);
    private delegate int Preset(nint encoder, Guid codec, Guid preset, int tuning, nint config);

    private static readonly Lazy<nint> Table = new(() =>
    {
        try
        {
            if (cuInit(0) != 0 || cuDeviceGetCount(out var count) != 0 || count == 0) return 0;
            var table = Zeroed(8192);
            Marshal.WriteInt32(table, (int)Version(2));
            return NvEncodeAPICreateInstance(table) == 0 ? table : 0;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { return 0; }
    });

    public static bool IsHere => Table.Value != 0;

    private static T Function<T>(Call call) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Table.Value, 8 + (int)call * 8));
    private static nint Zeroed(int size) { var at = Marshal.AllocHGlobal(size); Marshal.Copy(new byte[size], 0, at, size); return at; }
    private static void Put(nint at, Guid value) => Marshal.StructureToPtr(value, at, false);
    private static void Check(int result) { if (result != 0) throw new ArgumentException($"nvenc: {result}"); }

    /// <summary>前後のコマから作るコマが、いくつ続くか。</summary>
    public const int Between = 3;

    /// <summary>縮める粗さ (0〜51、小さいほどきれい)。元になるコマほどきれいにし、他のコマの元にならないコマを粗くする。</summary>
    /// <remarks>640x480を2倍に広げて見て、形と色が崩れないところを選んだ (実測)。色の面だけを粗くすると、もっと縮むが、色味が変わる。</remarks>
    private const int First = 24, Forward = 34, Both = 41;

    /// <param name="pages">NV12の絵。</param>
    /// <returns>読む順に並んだコマ。止めた時は null。</returns>
    /// <exception cref="ArgumentException">ドライバーが受け付けなかった。</exception>
    public static List<Packet>? Encode(int width, int height, int count, IEnumerable<byte[]> pages, CancellationToken stop)
    {
        var memory = new List<nint>();
        nint New(int size) { var at = Zeroed(size); memory.Add(at); return at; }
        var two = new Dictionary<Call, Two>();
        int Do(Call call, nint a, nint b) => (two.TryGetValue(call, out var f) ? f : two[call] = Function<Two>(call))(a, b);
        nint context = 0, encoder = 0;
        var (inputs, outputs) = (new List<nint>(), new List<nint>());
        try
        {
            Check(cuDeviceGet(out var device, 0));
            Check(cuCtxCreate_v2(out context, 4 /* 待つ間は休む */, device));
            var open = New(1552);
            Marshal.WriteInt32(open, (int)Version(1));
            Marshal.WriteInt32(open, 4, 1); // CUDA
            Marshal.WriteIntPtr(open, 8, context);
            Marshal.WriteInt32(open, 24, (int)Api);
            var made = New(8);
            Check(Do(Call.Open, open, made));
            encoder = Marshal.ReadIntPtr(made);

            var preset = New(5128);
            Marshal.WriteInt32(preset, (int)Version(4, true));
            var config = preset + 8;
            Marshal.WriteInt32(config, (int)Version(8, true));
            Check(Function<Preset>(Call.GetPreset)(encoder, H264, P7, 1 /* 画質優先 */, preset));
            Put(config + 4, High);
            Marshal.WriteInt32(config, 20, count); // 単独で読めるコマは、最初の1枚だけ
            Marshal.WriteInt32(config, 24, Between + 1);
            var rate = config + 40;
            Marshal.WriteInt32(rate, 4, 0); // 粗さを決めて縮める
            Marshal.WriteInt32(rate, 8, Forward); Marshal.WriteInt32(rate, 12, Both); Marshal.WriteInt32(rate, 16, First);
            // 先読みなどを切る。プリセットが入れていると、出てくる数が変わり、まだ無いコマを待ってしまう。
            Marshal.WriteInt32(rate, 36, 0); Marshal.WriteInt16(rate, 90, 0); Marshal.WriteInt32(rate, 100, 0);
            Marshal.WriteInt32(config, 168 + 8, count);
            // 前後から作るコマのうち、真ん中のものは他のコマの元にもする。古い世代 (GTX 10など) にはできない。
            var ask = New(256);
            Marshal.WriteInt32(ask, (int)Version(1));
            Marshal.WriteInt32(ask, 4, 43);
            var can = New(8);
            Marshal.WriteInt32(config, 168 + 200, Function<Caps>(Call.GetCaps)(encoder, H264, ask, can) == 0 ? Marshal.ReadInt32(can) & 2 : 0);

            var how = New(1808);
            Marshal.WriteInt32(how, (int)Version(6, true));
            Put(how + 4, H264); Put(how + 20, P7);
            foreach (var (at, value) in new[] { (36, width), (40, height), (44, width), (48, height), (52, 60), (56, 1), (64, 1), (96, width), (100, height), (136, 1) }) Marshal.WriteInt32(how, at, value);
            Marshal.WriteIntPtr(how, 88, config);
            Check(Do(Call.InitializeEncoder, encoder, how));

            var slots = Between + 4;
            for (var i = 0; i < slots; i++)
            {
                var input = New(776);
                foreach (var (at, value) in new[] { (0, (int)Version(1)), (4, width), (8, height), (16, 1) }) Marshal.WriteInt32(input, at, value);
                Check(Do(Call.CreateInput, encoder, input));
                inputs.Add(Marshal.ReadIntPtr(input, 24));
                var output = New(776);
                Marshal.WriteInt32(output, (int)Version(1));
                Check(Do(Call.CreateOutput, encoder, output));
                outputs.Add(Marshal.ReadIntPtr(output, 16));
            }

            var (packets, taken, sent) = (new List<Packet>(count), 0, 0);
            var (picture, held, got) = (New(3360), New(1544), New(1552));
            void Take(int until)
            {
                for (; taken < until; taken++)
                {
                    Marshal.Copy(new byte[1552], 0, got, 1552);
                    Marshal.WriteInt32(got, (int)Version(1, true));
                    Marshal.WriteIntPtr(got, 8, outputs[taken % slots]);
                    Check(Do(Call.LockOutput, encoder, got)); // 「待たずに戻る」にすると、書き終わる前の大きさが返る
                    var data = new byte[Marshal.ReadInt32(got, 36)];
                    Marshal.Copy(Marshal.ReadIntPtr(got, 56), data, 0, data.Length);
                    packets.Add(new(data, (int)Marshal.ReadInt64(got, 40), Marshal.ReadInt32(got, 64) == 3));
                    Check(Do(Call.UnlockOutput, encoder, outputs[taken % slots]));
                }
            }
            foreach (var pixels in pages)
            {
                if (stop.IsCancellationRequested) break; // 渡した分は、受け取ってから片づける
                var slot = sent % slots;
                Marshal.Copy(new byte[1544], 0, held, 1544);
                Marshal.WriteInt32(held, (int)Version(1));
                Marshal.WriteIntPtr(held, 8, inputs[slot]);
                Check(Do(Call.LockInput, encoder, held));
                var (to, pitch) = (Marshal.ReadIntPtr(held, 16), Marshal.ReadInt32(held, 24));
                for (var y = 0; y < height * 3 / 2; y++) Marshal.Copy(pixels, y * width, to + y * pitch, width);
                Check(Do(Call.UnlockInput, encoder, inputs[slot]));
                Marshal.Copy(new byte[3360], 0, picture, 3360);
                foreach (var (at, value) in new[] { (0, (int)Version(6, true)), (4, width), (8, height), (12, pitch), (20, sent), (64, 1), (68, 1) }) Marshal.WriteInt32(picture, at, value);
                Marshal.WriteInt64(picture, 24, sent);
                Marshal.WriteIntPtr(picture, 40, inputs[slot]);
                Marshal.WriteIntPtr(picture, 48, outputs[slot]);
                // 17 = まだ出せない。後のコマを渡すと、まとめて出てくる。
                if (Do(Call.Encode, encoder, picture) is not 17 and var result) { Check(result); Take(sent + 1); }
                sent++;
            }
            Marshal.Copy(new byte[3360], 0, picture, 3360);
            Marshal.WriteInt32(picture, (int)Version(6, true));
            Marshal.WriteInt32(picture, 16, 8); // 終わり
            Check(Do(Call.Encode, encoder, picture));
            Take(sent);
            return stop.IsCancellationRequested ? null : packets;
        }
        finally
        {
            if (encoder != 0)
            {
                foreach (var i in inputs) Do(Call.DestroyInput, encoder, i);
                foreach (var o in outputs) Do(Call.DestroyOutput, encoder, o);
                Function<One>(Call.Destroy)(encoder);
            }
            if (context != 0) cuCtxDestroy_v2(context);
            memory.ForEach(Marshal.FreeHGlobal);
        }
    }

    [DllImport("nvEncodeAPI64")] private static extern int NvEncodeAPICreateInstance(nint table);
    [DllImport("nvcuda")] private static extern int cuInit(uint flags);
    [DllImport("nvcuda")] private static extern int cuDeviceGetCount(out int count);
    [DllImport("nvcuda")] private static extern int cuDeviceGet(out int device, int index);
    [DllImport("nvcuda")] private static extern int cuCtxCreate_v2(out nint context, uint flags, int device);
    [DllImport("nvcuda")] private static extern int cuCtxDestroy_v2(nint context);
}
