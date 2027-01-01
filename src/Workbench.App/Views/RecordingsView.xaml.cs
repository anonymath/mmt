using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using Workbench.Debug;

namespace Workbench.App.Views;

/// <summary>残っている記録の一覧。</summary>
public partial class RecordingsView : UserControl
{
    private sealed record Row(StoredRecording Stored, string Match, string Detail, string End);

    private readonly MatchHost _match;
    private readonly AppSettings _settings;
    private readonly Storage _storage;
    private (MatchState, bool, bool) _state;

    public RecordingsView(MatchHost match, AppSettings settings, Storage storage, Action<RecordingMode> record)
    {
        InitializeComponent();
        (_match, _settings, _storage) = (match, settings, storage);
        Mode.SelectionChanged += (_, _) => { if (Mode.SelectedIndex >= 0 && Mode.SelectedIndex != (int)_match.Usable(_settings.Recording)) record((RecordingMode)Mode.SelectedIndex); };
        IsVisibleChanged += (_, _) => { if (IsVisible) Refresh(); };
        Loc.Current.PropertyChanged += (_, _) => Refresh();
        storage.ConvertingChanged += ShowConverting;
        storage.Changed += () => { if (IsVisible) Refresh(); };
        match.Changed += () =>
        {
            if (_state == (match.State, match.IsRecording, match.CanRebuild)) return;
            _state = (match.State, match.IsRecording, match.CanRebuild);
            if (IsVisible) Refresh();
        };
        Refresh();
    }

    private RecordingLibrary Library => new(_settings.RecordingPlace);
    private StoredRecording? Chosen => (List.SelectedItem as Row)?.Stored;

    private void Refresh()
    {
        RecordDialog.Allow(Rebuild, _match.CanRebuild);
        Mode.SelectedIndex = (int)_match.Usable(_settings.Recording);
        var chosen = Chosen?.Path ?? _match.Replay?.Path;
        var all = Library.List();
        var rows = all.ConvertAll(ToRow);
        List.ItemsSource = rows;
        List.SelectedItem = rows.Find(r => r.Stored.Path == chosen);
        Empty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Usage.Text = Loc.Current.Format("Rec_Usage", all.Sum(r => r.Bytes) / 1e6, _settings.RecordingLimitMb);
        ShowButtons();
        ShowConverting();
    }

    private static Row ToRow(StoredRecording r)
    {
        var info = r.Info;
        var length = info.Frames is { } n ? $"{n / 3600}:{n / 60 % 60:00}" : "-";
        var detail = $"{info.Started:MM/dd HH:mm}   {length}   {r.Bytes / 1e6:0.0} MB   " + Loc.Current[info.HasScreens ? "Settings_RecFull" : info.HasScene ? "Settings_RecData" : "Rec_ValuesOnly"] + (info.IsRaw ? "   " + Loc.Current[RecordingConverter.IsReady(r.Path) ? "Rec_Ready" : "Rec_Raw"] : "") + (info.Kept ? "   " + Loc.Current["Rec_Kept"] : "");
        return new(r, info.Side1.Length + info.Side2.Length == 0 ? Loc.Current["Rec_NoMatch"] : $"{info.Side1} - {info.Side2}", detail, info.Problem is { } problem ? Loc.Current["Err_" + problem] : "");
    }

    private void ShowConverting()
    {
        Converting.Visibility = _storage.Converting is null ? Visibility.Collapsed : Visibility.Visible;
        if (_storage.Converting is { } now) (ConvertingText.Text, ConvertingBar.Value) = (Loc.Current.Format("Rec_Converting", now.Done), now.Done);
    }

    private void ShowButtons()
    {
        Watch.IsEnabled = Keep.IsEnabled = SaveAvi.IsEnabled = Remove.IsEnabled = Chosen is not null;
        Keep.Content = Loc.Current[Chosen is { Info.Kept: true } ? "Rec_Unkeep" : "Rec_Keep"];
    }

    private void OnSelect(object sender, SelectionChangedEventArgs e) => ShowButtons();
    private void OnDoubleClick(object sender, MouseButtonEventArgs e) => OnWatch(sender, e);
    private void OnWatch(object sender, RoutedEventArgs e) { if (Chosen is { } r) _match.OpenReplay(r.Path, 0); }

    private void OnKeep(object sender, RoutedEventArgs e)
    {
        if (Chosen is not { } r) return;
        RecordingLibrary.Keep(r, !r.Info.Kept);
        Refresh();
    }

    private void OnSaveAvi(object sender, RoutedEventArgs e) { if (Chosen is { } r) MovieExport.Show(false, r.Path, null, _match.SceneFiles, this); }

    private void OnDelete(object sender, RoutedEventArgs e)
    {
        if (List.SelectedItem is not Row row) return;
        if (MessageBox.Show(Loc.Current.Format("Rec_ConfirmDelete", row.Match, row.Detail), Loc.Current["AppName"], MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        if (_match.Replay?.Path == row.Stored.Path) _match.CloseReplay();
        if (!RecordingLibrary.Delete(row.Stored)) App.ShowProblem(new Message("Rec_DeleteFailed"));
        Refresh();
    }

    private void OnOpenFile(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = Loc.Current["Rec_Filter"] + " (*.mwrec)|*" + RecordingLibrary.Extension };
        if (HasPlace()) dialog.InitialDirectory = Library.Folder;
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) _match.OpenReplay(dialog.FileName, 0);
    }

    private void OnOpenFolder(object sender, RoutedEventArgs e)
    {
        if (HasPlace()) App.Explore($"\"{Library.Folder}\"");
        else App.ShowProblem(new Message("Rec_NoPlace", Library.Folder));
    }

    /// <summary>まだ1つも記録していなくても開けるよう、保存先がなければ作る。</summary>
    private bool HasPlace()
    {
        try { return Directory.CreateDirectory(Library.Folder).Exists; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }
}
