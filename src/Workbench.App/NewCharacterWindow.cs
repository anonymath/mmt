using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Workbench.App.Sprites;
using Workbench.Formats;

namespace Workbench.App;

/// <summary>名前を決めて、新しいキャラを作る。</summary>
internal static class NewCharacterWindow
{
    /// <returns>作ったDEFの場所。やめた時は null。</returns>
    public static string? Show(string chars, Window owner)
    {
        string? made = null;
        var (folder, title, author) = (Box("NewCharFolder"), Box("NewCharTitle"), Box("NewCharAuthor"));
        var problem = Ui.Plain("NewCharProblem");
        problem.SetResourceReference(TextBlock.ForegroundProperty, "Red");
        problem.TextWrapping = TextWrapping.Wrap;
        var note = Ui.Text("NewChar_Note");
        note.TextWrapping = TextWrapping.Wrap;
        var window = Ui.Dialog("NewChar_Title", Ui.Scroll(Ui.Stack(Row("NewChar_Folder", folder), Row("NewChar_Name", title), Row("NewChar_Author", author), note, problem)), "NewChar_Make", Make, 520, 400, owner);
        window.Loaded += (_, _) => folder.Focus();
        window.ShowDialog();
        return made;

        static TextBox Box(string id) => Ui.Id(new TextBox { Margin = new Thickness(0, 4, 0, 12) }, id);

        static StackPanel Row(string key, TextBox box)
        {
            var label = Ui.Text(key);
            System.Windows.Automation.AutomationProperties.SetLabeledBy(box, label);
            return Ui.Stack(label, box);
        }

        bool Make()
        {
            var name = folder.Text.Trim();
            var shown = title.Text.Trim() is { Length: > 0 } t ? t : name;
            var path = Path.Combine(chars, name);
            if (!NewCharacter.IsUsableFolder(name)) return Fail(new("NewChar_BadFolder"));
            if (!NewCharacter.IsUsableTitle(shown) || author.Text.Trim() is { Length: > 0 } by && !NewCharacter.IsUsableTitle(by)) return Fail(new("NewChar_BadName"));
            if (Path.Exists(path)) return Fail(new("NewChar_Exists", name));
            try { made = NewCharacter.Create(path, shown, author.Text); }
            catch (EncoderFallbackException) { return Fail(new("NewChar_CannotEncode", TextFile.NameOf(TextFile.Usual))); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Fail(new("NewChar_Failed", e.Message)); }
            return true;
        }

        bool Fail(Message message)
        {
            problem.Text = message.ToString();
            return false;
        }
    }
}
