using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace Workbench.Debug;

/// <summary>
/// 画面をグラフィックボードでH.264の動画にし、絵へ戻す。NVIDIAでは <see cref="NvidiaEncoder"/>、AMDとIntelではWindowsに入っている Media Foundation を使う。
/// どれも色を縦横半分に間引いてしまうので、明るさと2つの色差を縦に3枚並べ、白黒の1枚として渡す。
/// </summary>
internal sealed record HardwareClip(int Width, int Height, int[] Frames, byte[] Movie)
{
    /// <summary>Media Foundation で縮める強さ (0〜100、大きいほどきれい)。平均のPSNRが <see cref="NvidiaEncoder"/> と並ぶところ (実測)。</summary>
    private const int Quality = 42;

    private static int Round(int size) => (size + 15) / 16 * 16;

    public byte[] ToBytes()
    {
        var output = new MemoryStream();
        using var w = new BinaryWriter(output);
        w.Write((ushort)Width); w.Write((ushort)Height); w.Write(Frames.Length);
        foreach (var f in Frames) w.Write(f);
        w.Write(Movie);
        return output.ToArray();
    }

    /// <exception cref="InvalidDataException">壊れている。</exception>
    public static HardwareClip Read(byte[] raw)
    {
        var (width, height, count) = VideoClip.Head(raw);
        return new(width, height, [.. Enumerable.Range(0, count).Select(i => BitConverter.ToInt32(raw, 8 + i * 4))], raw[(8 + count * 4)..]);
    }

    private static readonly Lazy<string?> Found = new(() =>
    {
        try
        {
            MFStartup(0x20070, 0);
            var output = new TypeInfo { Major = MediaVideo, Sub = H264 };
            if (MFTEnumEx(new("f79eac7d-e545-4387-bdee-d647d7bde42a"), 0x44 /* 部品のうちハードウェアだけ、よい順 */, 0, output, out var list, out var count) != 0 || count == 0) return null;
            string? name = null;
            for (var i = 0; i < count; i++)
            {
                var one = Marshal.ReadIntPtr(list, i * nint.Size);
                if (name is null)
                {
                    var text = new char[256];
                    ((IAttributes)Marshal.GetObjectForIUnknown(one)).GetString(new("314ffbae-5b41-4c95-9c19-4e7d586face3"), text, text.Length, out var length);
                    name = new string(text, 0, length);
                }
                Marshal.Release(one);
            }
            Marshal.FreeCoTaskMem(list);
            return name;
        }
        // 「メディア機能」の入っていないWindows (N版) など。
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or COMException) { return null; }
    });

    /// <summary>このパソコンで使える、動画を作るハードウェアの名前。なければ null。</summary>
    public static string? EncoderName => Found.Value is { } name && !name.Contains("NVIDIA") && NvidiaEncoder.IsHere ? "NVIDIA NVENC" : Found.Value;

    /// <returns>できた一続き。止めた時は null。</returns>
    /// <exception cref="COMException">ハードウェアが受け付けなかった。</exception>
    public static HardwareClip? Encode(int width, int height, int[] frames, IEnumerable<ScreenImage> images, CancellationToken stop)
    {
        _ = Found.Value;
        var (wide, plane) = (Round(width), Round(height));
        var tall = plane * 3;
        List<NvidiaEncoder.Packet>? packets = null;
        if (NvidiaEncoder.IsHere)
            try { if ((packets = NvidiaEncoder.Encode(wide, tall, frames.Length, Pages(), stop)) is null) return null; }
            catch (ArgumentException) { } // 同時に使える数を超えた時など。下の方法で作る。
        var memory = SHCreateMemStream(null, 0);
        object? stream = null, writerObject = null;
        try
        {
            MFCreateMFByteStreamOnStream(memory, out stream);
            var options = Attributes();
            if (packets is null) options.SetUINT32(new("a634a91c-822b-41b9-a494-4de4643612b0"), 1); // ハードウェアを使う
            options.SetGUID(new("150ff23f-4abc-478b-ac4f-e1916fba1cca"), new("dc6cd05d-b9d0-40ef-bd35-fa622c1ab28a")); // MP4
            MFCreateSinkWriterFromURL(null, stream, options, out writerObject);
            var writer = (ISinkWriter)writerObject;
            var made = Type(H264, wide, tall);
            int index;
            if (packets is not null)
            {
                writer.AddStream(made, out index);
                writer.SetInputMediaType(index, made, Attributes());
                writer.BeginWriting();
                for (var i = 0; i < packets.Count; i++)
                {
                    var packet = packets[i];
                    // 読む順と見せる順が違うので、見せる時刻をBの数だけ後ろへずらし、読む時刻を別に書く。
                    Write(packet.Data, packet.Time + NvidiaEncoder.Between, sample =>
                    {
                        sample.SetUINT64(new("73a954d4-09e2-4861-befc-94bd97c08e6e"), i * 10_000_000L / 60);
                        if (packet.IsKey) sample.SetUINT32(new("9cdf01d8-a0f0-43ba-b077-eaa06cbd728e"), 1);
                    });
                }
            }
            else
            {
                ((IAttributes)made).SetUINT32(new("20332624-fb0d-4d9e-bd0d-cbf6786c102e"), 8_000_000); // 要るが、画質で決めるので使われない
                ((IAttributes)made).SetUINT32(new("ad76a80b-2d5c-4e0b-b375-64e520137036"), 100); // High
                writer.AddStream(made, out index);
                var how = Attributes();
                how.SetUINT32(new("1c0608e9-370c-4710-8a58-cb6181c42423"), 3); // 画質を決めて縮める
                how.SetUINT32(new("fcbf57a3-7ea5-4b0c-9644-69b40c39c391"), Quality);
                how.SetUINT32(new("95f31b26-95a4-41aa-9303-246a7fc6eef1"), Av1Encoder.ClipFrames);
                writer.SetInputMediaType(index, Type(Nv12, wide, tall), how);
                writer.BeginWriting();
                var sent = 0;
                foreach (var pixels in Pages())
                {
                    if (stop.IsCancellationRequested) return null;
                    Write(pixels, sent++);
                }
            }
            writer.End();
            memory.Stat(out var stat, 1);
            var movie = new byte[stat.cbSize];
            memory.Seek(0, 0, 0);
            memory.Read(movie, movie.Length, 0);
            return new(width, height, frames, movie);

            void Write(byte[] data, int time, Action<IAttributes>? more = null)
            {
                MFCreateMemoryBuffer(data.Length, out var buffer);
                buffer.Lock(out var to, out _, out _);
                Marshal.Copy(data, 0, to, data.Length);
                buffer.Unlock();
                buffer.SetCurrentLength(data.Length);
                MFCreateSample(out var sample);
                sample.AddBuffer(buffer);
                sample.SetSampleTime(time * 10_000_000L / 60);
                sample.SetSampleDuration(10_000_000L / 60);
                more?.Invoke((IAttributes)sample);
                writer.WriteSample(index, sample);
                Marshal.ReleaseComObject(sample);
                Marshal.ReleaseComObject(buffer);
            }
        }
        finally
        {
            if (writerObject is not null) Marshal.ReleaseComObject(writerObject);
            if (stream is not null) Marshal.ReleaseComObject(stream);
            Marshal.ReleaseComObject(memory);
        }

        // 渡す1枚 (NV12)。同じ配列を使い回す。
        IEnumerable<byte[]> Pages()
        {
            var pixels = new byte[wide * tall * 3 / 2];
            pixels.AsSpan(wide * tall).Fill(128);
            var yuv = new byte[width * height * 3];
            foreach (var image in images)
            {
                Av1Encoder.ToYuv(image, yuv);
                for (var p = 0; p < 3; p++)
                    for (var y = 0; y < plane; y++)
                    {
                        // 余りは端の色で埋める。急に変わると、そこに容量を取られる。
                        var row = pixels.AsSpan((p * plane + y) * wide, wide);
                        yuv.AsSpan(p * width * height + Math.Min(y, height - 1) * width, width).CopyTo(row);
                        row[width..].Fill(row[width - 1]);
                    }
                yield return pixels;
            }
        }
    }

    /// <summary>前から順の絵。戻すのは、どのWindowsにもある部品なので、作ったパソコンと違ってもよい。</summary>
    /// <exception cref="InvalidDataException">壊れている、または枚数が足りない。</exception>
    public IEnumerable<ScreenImage> Images()
    {
        _ = Found.Value;
        var (wide, plane) = (Round(Width), Round(Height));
        var memory = SHCreateMemStream(Movie, Movie.Length);
        object? stream = null, readerObject = null;
        try
        {
            ISourceReader reader;
            try
            {
                MFCreateMFByteStreamOnStream(memory, out stream);
                MFCreateSourceReaderFromByteStream(stream, null, out readerObject);
                reader = (ISourceReader)readerObject;
                reader.SetCurrentMediaType(FirstVideo, 0, Type(Nv12, wide, plane * 3));
            }
            catch (COMException e) { throw new InvalidDataException("h264", e); }
            for (var i = 0; i < Frames.Length; i++)
            {
                ISample? sample = null;
                try { for (var flags = 0; sample is null && (flags & 3) == 0;) reader.ReadSample(FirstVideo, 0, out _, out flags, out _, out sample); }
                catch (COMException e) { throw new InvalidDataException("h264", e); }
                if (sample is null) throw new InvalidDataException("h264");
                yield return ToImage(sample, wide, plane);
                Marshal.ReleaseComObject(sample);
            }
        }
        finally
        {
            if (readerObject is not null) Marshal.ReleaseComObject(readerObject);
            if (stream is not null) Marshal.ReleaseComObject(stream);
            Marshal.ReleaseComObject(memory);
        }
    }

    private ScreenImage ToImage(ISample sample, int wide, int plane)
    {
        sample.ConvertToContiguousBuffer(out var buffer);
        buffer.Lock(out var from, out _, out var length);
        try
        {
            if (length < wide * plane * 3) throw new InvalidDataException("h264");
            return Av1Decoder.ToImage(Width, Height, 0, from, wide, from + wide * plane, wide, from + wide * plane * 2, wide);
        }
        finally { buffer.Unlock(); Marshal.ReleaseComObject(buffer); }
    }

    private static IAttributes Attributes() { MFCreateAttributes(out var made, 4); return made; }

    private static object Type(Guid sub, int width, int height)
    {
        MFCreateMediaType(out var made);
        var type = (IAttributes)made;
        type.SetGUID(new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"), MediaVideo);
        type.SetGUID(new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"), sub);
        type.SetUINT64(new("1652c33d-d6b2-4012-b834-72030849a37d"), (long)width << 32 | (uint)height);
        type.SetUINT64(new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0"), 60L << 32 | 1);
        type.SetUINT64(new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6"), 1L << 32 | 1);
        type.SetUINT32(new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd"), 2);
        return made;
    }

    // ---- Media Foundation ----

    private const int FirstVideo = unchecked((int)0xFFFFFFFC);
    private static readonly Guid MediaVideo = new("73646976-0000-0010-8000-00aa00389b71"), H264 = new("34363248-0000-0010-8000-00aa00389b71"), Nv12 = new("3231564e-0000-0010-8000-00aa00389b71");

    [StructLayout(LayoutKind.Sequential)] private sealed class TypeInfo { public Guid Major, Sub; }

    [DllImport("mfplat", PreserveSig = false)] private static extern void MFStartup(int version, int flags);
    [DllImport("mfplat")] private static extern int MFTEnumEx(Guid category, int flags, nint input, TypeInfo output, out nint list, out int count);
    [DllImport("mfplat", PreserveSig = false)] private static extern void MFCreateAttributes(out IAttributes made, int size);
    [DllImport("mfplat", PreserveSig = false)] private static extern void MFCreateMediaType([MarshalAs(UnmanagedType.IUnknown)] out object made);
    [DllImport("mfplat", PreserveSig = false)] private static extern void MFCreateSample(out ISample made);
    [DllImport("mfplat", PreserveSig = false)] private static extern void MFCreateMemoryBuffer(int size, out IMediaBuffer made);
    [DllImport("mfplat", PreserveSig = false)] private static extern void MFCreateMFByteStreamOnStream(IStream stream, [MarshalAs(UnmanagedType.IUnknown)] out object made);
    [DllImport("mfreadwrite", PreserveSig = false, CharSet = CharSet.Unicode)] private static extern void MFCreateSinkWriterFromURL(string? url, [MarshalAs(UnmanagedType.IUnknown)] object stream, IAttributes options, [MarshalAs(UnmanagedType.IUnknown)] out object made);
    [DllImport("mfreadwrite", PreserveSig = false)] private static extern void MFCreateSourceReaderFromByteStream([MarshalAs(UnmanagedType.IUnknown)] object stream, IAttributes? options, [MarshalAs(UnmanagedType.IUnknown)] out object made);
    [DllImport("shlwapi")] private static extern IStream SHCreateMemStream(byte[]? data, int size);

    // 使わないものも、並びを合わせるために数だけ置く。
    [ComImport, Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAttributes
    {
        void A0(); void A1(); void A2(); void A3(); void A4(); void A5(); void A6(); void A7(); void A8();
        void GetString(in Guid key, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] char[] text, int size, out int length);
        void A10(); void A11(); void A12(); void A13(); void A14(); void A15(); void A16(); void A17();
        void SetUINT32(in Guid key, int value);
        void SetUINT64(in Guid key, long value);
        void A20();
        void SetGUID(in Guid key, in Guid value);
    }

    [ComImport, Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISample
    {
        void A0(); void A1(); void A2(); void A3(); void A4(); void A5(); void A6(); void A7(); void A8(); void A9();
        void A10(); void A11(); void A12(); void A13(); void A14(); void A15(); void A16(); void A17(); void A18(); void A19();
        void A20(); void A21(); void A22(); void A23(); void A24(); void A25(); void A26(); void A27(); void A28(); void A29();
        void GetSampleFlags(); void SetSampleFlags(); void GetSampleTime();
        void SetSampleTime(long time);
        void GetSampleDuration();
        void SetSampleDuration(long time);
        void GetBufferCount(); void GetBufferByIndex();
        void ConvertToContiguousBuffer(out IMediaBuffer buffer);
        void AddBuffer(IMediaBuffer buffer);
    }

    [ComImport, Guid("045fa593-8799-42b8-bc8d-8968c6453507"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMediaBuffer
    {
        void Lock(out nint data, out int most, out int length);
        void Unlock();
        void GetCurrentLength(out int length);
        void SetCurrentLength(int length);
    }

    [ComImport, Guid("3137f1cd-fe5e-4805-a5d8-fb477448cb3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISinkWriter
    {
        void AddStream([MarshalAs(UnmanagedType.IUnknown)] object type, out int index);
        void SetInputMediaType(int index, [MarshalAs(UnmanagedType.IUnknown)] object type, IAttributes how);
        void BeginWriting();
        void WriteSample(int index, ISample sample);
        void SendStreamTick(); void PlaceMarker(); void NotifyEndOfSegment(); void Flush();
        void End();
    }

    [ComImport, Guid("70ae66f2-c809-4e4f-8915-bdcb406b7993"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISourceReader
    {
        void GetStreamSelection(); void SetStreamSelection(); void GetNativeMediaType(); void GetCurrentMediaType();
        void SetCurrentMediaType(int index, nint reserved, [MarshalAs(UnmanagedType.IUnknown)] object type);
        void SetCurrentPosition();
        void ReadSample(int index, int control, out int actual, out int flags, out long time, out ISample? sample);
    }
}
