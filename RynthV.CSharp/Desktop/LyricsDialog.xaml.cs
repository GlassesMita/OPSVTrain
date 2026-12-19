using System.Globalization;
using System.Text;
using System.Windows;

namespace RynthV.Desktop;

public partial class LyricsDialog : Window
{
    private readonly int total;
    public string[] Words { get; private set; } = [];

    public LyricsDialog(IReadOnlyList<Note> notes, string language)
    {
        total = notes.Count;
        InitializeComponent();
        Split.IsChecked = language is "mandarin" or "cantonese" && notes.All(n => n.Lyrics.Length == 1);
        Input.Text = string.Join(" ", notes.Select(n => n.Lyrics));
        Parse();
        Loaded += (_, _) => { Input.Focus(); Input.SelectAll(); };
    }

    private void Update(object sender, RoutedEventArgs args)
    {
        if (Input != null) Parse();
    }

    private void Parse()
    {
        var tokens = Input.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (Split.IsChecked == true) tokens = tokens.SelectMany(SplitWord).ToArray();
        Words = Repeat.IsChecked == true && tokens.Length > 0 && tokens.Length < total
            ? Enumerable.Range(0, total).Select(i => tokens[i % tokens.Length]).ToArray()
            : tokens;
        Count.Text = $"{Words.Length} / {total} 个音符";
        Apply.IsEnabled = Words.Length > 0 && Words.Length <= total;
    }

    // Preserve Latin words, pinyin and Japanese digraphs when expanding CJK text.
    private static IEnumerable<string> SplitWord(string word)
    {
        var letters = new StringBuilder();
        var items = StringInfo.GetTextElementEnumerator(word);
        bool kana = false;
        while (items.MoveNext())
        {
            string text = items.GetTextElement();
            int c = char.ConvertToUtf32(text, 0);
            bool nextKana = c is >= 0x3041 and <= 0x3096 or >= 0x30a1 and <= 0x30fa or >= 0xff66 and <= 0xff9d;
            bool split = nextKana || c is >= 0x3400 and <= 0x9fff or >= 0xf900 and <= 0xfaff
                or >= 0x20000 and <= 0x323af or 0x30fc or >= 0xac00 and <= 0xd7a3 or >= 0x1100 and <= 0x11ff;
            bool join = kana && "ぁぃぅぇぉゃゅょゎァィゥェォャュョヮｧｨｩｪｫｬｭｮ".Contains(text);
            if ((split || kana) && !join && letters.Length > 0)
            {
                yield return letters.ToString();
                letters.Clear();
            }
            letters.Append(text);
            kana = nextKana;
            if (split && !kana)
            {
                yield return letters.ToString();
                letters.Clear();
            }
        }
        if (letters.Length > 0) yield return letters.ToString();
    }

    private void Accept(object sender, RoutedEventArgs args) => DialogResult = true;
}
