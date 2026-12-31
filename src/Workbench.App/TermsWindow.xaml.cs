using System.Windows;

namespace Workbench.App;

/// <summary>利用規約と製作者。初めて動かした時に、言語の次に出す。あとからはヘルプのメニューで開く。</summary>
public partial class TermsWindow : Window
{
    public TermsWindow() => InitializeComponent();

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
