using System.Text;

namespace Workbench.Debug;

internal static class EngineText
{
    /// <summary>MUGENの文字 (日本語のShift_JIS)。使う部品の順番によらず読めるよう、準備もここで済ませる。</summary>
    public static Encoding Ansi { get; } = Prepare();

    private static Encoding Prepare()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(932);
    }
}
