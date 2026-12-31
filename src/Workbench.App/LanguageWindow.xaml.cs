using System.Windows;
using System.Windows.Controls;

namespace Workbench.App;

/// <summary>初めて動かした時に、言語をたずねる。選ばずに閉じたら英語で始め、次にまたたずねる。</summary>
public partial class LanguageWindow : Window
{
    private readonly AppSettings _settings;

    public LanguageWindow(AppSettings settings)
    {
        _settings = settings;
        InitializeComponent();
    }

    private void OnChoose(object sender, RoutedEventArgs e)
    {
        _settings.Language = (string)((Button)sender).Tag;
        _settings.Save();
        Close();
    }
}
