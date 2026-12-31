using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using Workbench.App.Views;

namespace Workbench.App;

/// <summary>よく使う形を選んで、編集欄に入れる。</summary>
public partial class TemplateWindow : Window
{
    private sealed record Item(string Name, string Text, UserTemplate? Mine)
    {
        public override string ToString() => Name;
    }

    private readonly CodeArea _view;
    private readonly AppSettings _settings;
    private readonly Action _save;

    public TemplateWindow(CodeArea view, AppSettings settings, Action save)
    {
        InitializeComponent();
        (_view, _settings, _save) = (view, settings, save);
        Number.Text = view.Active.FreeState().ToString();
        Refresh(0);
    }

    /// <summary>用意してある定型文。## の行が名前、{n} がステート番号、{n+1} がその次の番号。</summary>
    private static IEnumerable<Item> BuiltIn()
    {
        using var reader = new StreamReader(typeof(TemplateWindow).Assembly.GetManifestResourceStream("Workbench.App.Templates.txt")!);
        foreach (var part in reader.ReadToEnd().Replace("\r", "").Split("## ", StringSplitOptions.RemoveEmptyEntries))
            yield return new(Loc.Current["Template_" + part[..part.IndexOf('\n')].Trim()], part[(part.IndexOf('\n') + 1)..].Trim('\n') + "\n", null);
    }

    private void Refresh(int select)
    {
        List.ItemsSource = BuiltIn().Concat(_settings.Templates.Select(t => new Item(t.Name, t.Text, t))).ToList();
        List.SelectedIndex = Math.Clamp(select, 0, List.Items.Count - 1);
        ShowButtons();
    }

    private void ShowButtons()
    {
        if (_view is null) return;
        Register.IsEnabled = _view.Active.SelectedText.Trim().Length > 0 && NewName.Text.Trim().Length > 0;
        Register.ToolTip = _view.Active.SelectedText.Trim().Length > 0 ? null : Loc.Current["Template_NeedSelection"];
        Remove.IsEnabled = List.SelectedItem is Item { Mine: not null };
        InsertButton.IsEnabled = List.SelectedItem is not null && int.TryParse(Number.Text, out _);
        Preview.Text = Filled() ?? "";
    }

    private string? Filled() => List.SelectedItem is not Item item ? null
        : !int.TryParse(Number.Text, out var number) ? item.Text
        : NumberMark().Replace(item.Text, m => (number + (m.Groups[1].Success ? int.Parse(m.Groups[1].Value) : 0)).ToString());

    private void OnInsert(object sender, RoutedEventArgs e)
    {
        if (Filled() is not { } text) return;
        Close();
        _view.Active.InsertBlock(text);
    }

    private void OnRegister(object sender, RoutedEventArgs e)
    {
        _settings.Templates.Add(new UserTemplate(NewName.Text.Trim(), _view.Active.SelectedText.Replace("\r\n", "\n").Trim('\n') + "\n"));
        _save();
        NewName.Text = "";
        Refresh(int.MaxValue);
    }

    private void OnRemove(object sender, RoutedEventArgs e)
    {
        if (List.SelectedItem is not Item { Mine: { } mine } || !App.Ask(new Message("Template_ConfirmRemove", mine.Name))) return;
        _settings.Templates.Remove(mine);
        _save();
        Refresh(List.SelectedIndex - 1);
    }

    private void OnSelect(object sender, SelectionChangedEventArgs e) => ShowButtons();
    private void OnNumber(object sender, TextChangedEventArgs e) => ShowButtons();
    private void OnNewName(object sender, TextChangedEventArgs e) => ShowButtons();

    [GeneratedRegex(@"\{n(?:\+(\d+))?\}")] private static partial Regex NumberMark();
}
