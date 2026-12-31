using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Workbench.Formats;

namespace Workbench.App;

/// <summary>キャラ全体のバックアップ。開いた時にたずねて残し、選んだ時の中身へ戻す。画面のスレッドで使う。</summary>
public sealed class CharacterBackups(AppSettings settings, CodeWorkspace code, Storage storage, Window owner)
{
    private readonly SemaphoreSlim _asking = new(1);

    /// <summary>窓の下に出す言葉が変わった。</summary>
    public event Action? Changed;
    public Message? Status { get; private set; }
    public bool IsWorking { get; private set; }

    private void Show(Message? status, bool isWorking = false)
    {
        (Status, IsWorking) = (status, isWorking);
        Changed?.Invoke();
    }

    private static bool IsUsual(Exception e) => e is IOException or UnauthorizedAccessException or InvalidDataException;
    public FileBackup BackupOf(string def) => new(settings.BackupPlace, def);
    private static CharacterFiles FilesOf(string def) => new(def, Path.Combine(Path.GetDirectoryName(def)!, "..", "..", "data"));

    /// <summary>前のバックアップから変わっていれば、残すかをたずねる。</summary>
    public async void Ask(OpenCharacter character)
    {
        if (!settings.AskBackup) return;
        BackupState state;
        var folder = Path.GetDirectoryName(character.DefPath)!;
        try { state = await Task.Run(() => BackupOf(character.DefPath).Pack.Compare(folder, new CharacterFiles(character.DefPath, character.DataFolder).BackupFiles())); }
        catch (Exception e) when (IsUsual(e)) { Show(new("Bak_Failed", character.Title, e.Message)); return; }
        if (state.Changed == 0) return;
        // 何人も続けて開いた時や、ほかの窓が答えを待っている時は、順番を待つ。
        await _asking.WaitAsync();
        try
        {
            while (owner.IsVisible && !IsWindowEnabled(new WindowInteropHelper(owner).Handle)) await Task.Delay(200);
            if (!owner.IsVisible || !settings.AskBackup || !code.Characters.Contains(character)) return;
            if (!BackupsWindow.Ask(character.Title, state, settings, owner)) return;
        }
        finally { _asking.Release(); }
        await Save(character.DefPath, character.DataFolder);
    }

    /// <returns>残せたか、前と同じだったか。</returns>
    public async Task<bool> Save(string def, string? data = null, bool prune = true)
    {
        var name = Path.GetFileNameWithoutExtension(def);
        Show(new("Bak_Saving", name), true);
        try
        {
            var isAdded = await Task.Run(() =>
            {
                List<string> files = [.. (data is null ? FilesOf(def) : new CharacterFiles(def, data)).BackupFiles().Where(File.Exists)];
                return files.Count > 0 && BackupOf(def).Pack.Add(BackupKind.Character, Path.GetDirectoryName(def)!, Path.GetFileName(def), files);
            });
            Show(new(isAdded ? "Bak_Saved" : "Bak_Same", name));
            if (prune && isAdded) storage.PruneBackups();
            return true;
        }
        catch (Exception e) when (IsUsual(e))
        {
            Show(null);
            App.ShowProblem(new("Bak_Failed", name, e.Message));
            return false;
        }
    }

    /// <summary>別のフォルダーへ取り出す。</summary>
    /// <returns>新しく作ったフォルダー。</returns>
    public async Task<string?> TakeOut(CharacterBackup pack, BackupEntry entry, string target)
    {
        var made = Path.Combine(target, $"{Path.GetFileName(entry.Folder)}_{entry.Time:yyyyMMdd-HHmmss}");
        for (var i = 2; Path.Exists(made); i++) made = Path.Combine(target, $"{Path.GetFileName(entry.Folder)}_{entry.Time:yyyyMMdd-HHmmss}_{i}");
        Show(new("Bak_Working"), true);
        try
        {
            await Task.Run(() => pack.Read(entry.Files, (file, bytes) =>
                Put(Inside(made, file.IsOutside ? Path.Combine("_outside", Path.GetFileName(Path.GetDirectoryName(file.Name)) ?? "", Path.GetFileName(file.Name)) : file.Name), file, bytes)));
            Show(new("Bak_TakenOut", made));
            return made;
        }
        catch (Exception e) when (IsUsual(e))
        {
            Show(null);
            App.ShowProblem(new("Bak_ReadFailed", e.Message));
            return null;
        }
    }

    /// <summary>元の場所へ戻す。先に今の状態を残す。バックアップにないファイルは、そのままにする。</summary>
    public async Task<bool> PutBack(CharacterBackup pack, BackupEntry entry)
    {
        Show(new("Bak_Working"), true);
        try
        {
            // 書き始める前に全部を読み、壊れたものがないことも確かめる。
            var changed = await Task.Run(() =>
            {
                List<BackupFile> list = [];
                pack.Read(entry.Files, (file, bytes) => { if (IsChanged(entry, file, bytes)) list.Add(file); });
                return list;
            });
            Show(null);
            if (changed.Count == 0) { Show(new("Bak_NothingToPutBack")); return false; }
            if (!App.Ask(new("Bak_ConfirmPutBack", $"{entry.Time:yyyy/MM/dd HH:mm}", entry.Folder, Names(changed)))) return false;
            // ここで古い分を消すと、これから戻すものまで消えることがある。
            if (!await Save(Path.Combine(entry.Folder, entry.Def), prune: false)) return false;
            Show(new("Bak_Working"), true);
            await Task.Run(() => pack.Read(changed, (file, bytes) => Put(PlaceOf(entry, file), file, bytes)));
            Show(new("Bak_PutBack", changed.Count));
            return true;
        }
        catch (Exception e) when (IsUsual(e))
        {
            Show(null);
            App.ShowProblem(new("Bak_PutBackFailed", e.Message));
            return false;
        }
        finally
        {
            storage.PruneBackups();
            code.CheckOutside();
        }
    }

    private static string PlaceOf(BackupEntry entry, BackupFile file) => file.IsOutside ? file.Name : Inside(entry.Folder, file.Name);

    /// <summary>外のファイルはほかのキャラも使うので、なくなった時だけ戻す。</summary>
    private static bool IsChanged(BackupEntry entry, BackupFile file, byte[] bytes)
    {
        var path = PlaceOf(entry, file);
        return !File.Exists(path) || !file.IsOutside && (new FileInfo(path).Length != bytes.Length || !File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes));
    }

    private static string Inside(string folder, string name) => CharacterBackup.NameIn(folder, Path.GetFullPath(Path.Combine(folder, name))) is var inside && !Path.IsPathRooted(inside)
        ? Path.Combine(folder, inside) : throw new InvalidDataException(name);

    private static void Put(string path, BackupFile file, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        SafeFile.Write(path, to => to.Write(bytes), null);
        File.SetLastWriteTimeUtc(path, file.Time);
    }

    /// <summary>ファイルの名前を、長くなりすぎない分だけ並べる。</summary>
    public static string Names(IReadOnlyList<BackupFile> files) => string.Join(", ", files.Take(6).Select(f => f.IsOutside ? Path.GetFileName(f.Name) : f.Name)) + (files.Count > 6 ? Loc.Current.Format("Bak_More", files.Count - 6) : "");

    [DllImport("user32")] private static extern bool IsWindowEnabled(nint window);
}
