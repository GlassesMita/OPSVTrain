using System.Text;

namespace OpenSV;

internal sealed record TimedPhoneme(string Language, string Symbol, int Frames);

internal sealed record PhoneSet(
    string Name, string[] Symbols, string[] Categories, string[] Unified, string[] Classes)
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static PhoneSet Load(Model model, int index)
    {
        var node = model.Nodes[index];
        Require(node.Kind == "_psv2" && node.Children.Length == 0, "expected _psv2");
        var bytes = node.Payload;
        int offset = 0;

        int ReadLength(string error)
        {
            uint count = Model.U32At(bytes, offset);
            offset += 4;
            Require(count <= 4096, error);
            return (int)count;
        }

        string ReadString()
        {
            int length = ReadLength("invalid phone string");
            Require(length <= bytes.Length - offset, "invalid phone string");
            string value = Utf8.GetString(bytes, offset, length);
            offset += length;
            Require(!value.Contains('\0'), "null in phone string");
            return value;
        }

        string[] ReadList()
        {
            var list = new string[ReadLength("phone list limit")];
            for (int i = 0; i < list.Length; i++)
                list[i] = ReadString();
            return list;
        }

        PhoneSet set = new(ReadString(), ReadList(), ReadList(), ReadList(), ReadList());
        Require(offset == bytes.Length && set.Symbols.Length > 0 &&
                set.Symbols.Length == set.Categories.Length && set.Unified.Length >= set.Symbols.Length,
                "invalid phone table");
        return set;
    }

    public int Index(string symbol)
    {
        int index = Array.IndexOf(Symbols, symbol);
        if (index < 0)
            throw new InvalidDataException($"unknown phoneme {symbol} in {Name}");
        return index;
    }

    public static int LanguageIndex(PhoneSet[] sets, string language)
    {
        Require(!string.IsNullOrEmpty(language), "language required");
        int match = -1;
        for (int i = 0; i < sets.Length; i++)
        {
            if (!sets[i].Name.Contains(language, StringComparison.Ordinal))
                continue;
            if (match >= 0)
                throw new InvalidDataException($"unknown or ambiguous language {language}");
            match = i;
        }
        if (match < 0)
            throw new InvalidDataException($"unknown or ambiguous language {language}");
        return match;
    }
}
