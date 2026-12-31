namespace Workbench.Formats;

/// <summary>途中で失敗しても、元のファイルが残る書き込み。</summary>
public static class SafeFile
{
    /// <summary>今ある中身を控えてから、書き終えた一時ファイルと置き換える。</summary>
    public static void Write(string path, Action<Stream> write, FileBackup? backup)
    {
        if (File.Exists(path)) backup?.Keep(path);
        var temporary = path + ".mwtmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
            {
                write(file);
                file.Flush(flushToDisk: true);
            }
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }
        catch
        {
            try { File.Delete(temporary); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    /// <summary>控えに書いておき、次に開いた時に比べるための形。</summary>
    public static string Print((DateTime Time, long Length) stamp) => $"{stamp.Time.Ticks} {stamp.Length}";

    public static (DateTime Time, long Length) Stamp(string path) => new FileInfo(path) is { Exists: true } f ? (f.LastWriteTimeUtc, f.Length) : default;
}
