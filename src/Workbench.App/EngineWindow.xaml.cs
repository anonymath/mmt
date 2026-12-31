using System.IO;
using System.Windows;
using System.Windows.Media;

namespace Workbench.App;

/// <summary>初めて動かした時に、言語の次に、使うMUGENをたずねる。あとからでも設定で選べる。</summary>
public partial class EngineWindow : Window
{
    private readonly AppSettings _settings;

    public EngineWindow(AppSettings settings)
    {
        _settings = settings;
        InitializeComponent();
    }

    private void OnChoose(object sender, RoutedEventArgs e)
    {
        if (!SettingsWindow.PickEngine(_settings, this)) return;
        // 選び直した時に、前のものを残さない。
        _settings.Engines = [_settings.Engine!];
        try
        {
            _settings.Save();
            Problem.Text = "";
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { Problem.Text = Loc.Current.Format("Settings_SaveFailed", x.Message); }
        var (key, note, color) = SettingsWindow.Describe(_settings.Engine!);
        PathText.Text = _settings.Engine;
        StateText.Text = Loc.Current[key] + (note is null ? "" : ": " + Loc.Current[note]);
        StateText.Foreground = (Brush)FindResource(color);
        Chosen.Visibility = Visibility.Visible;
        StartButton.IsEnabled = true;
        LaterButton.Visibility = Visibility.Collapsed;
        StartButton.Focus();
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
