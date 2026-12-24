using System.Text;

namespace MdModManager.Services;

// Match MDT's searchTags text format, including escaped separators in imported tags.
internal static class DraftKeywords
{
    private const string Separators = ",，;；、|\r\n";

    internal static string Format(IEnumerable<string> tags) =>
        string.Join(", ", tags.Select(tag =>
        {
            var text = new StringBuilder();
            foreach (char c in tag)
            {
                if (c == '\\' || Separators.Contains(c)) text.Append('\\');
                text.Append(c);
            }
            return text.ToString();
        }));

    internal static string[] Parse(string text)
    {
        var tags = new List<string>();
        var current = new StringBuilder();
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\\' && i + 1 < text.Length && (text[i+1] == '\\' || Separators.Contains(text[i+1])))
                current.Append(text[++i]);
            else if (Separators.Contains(c))
            {
                tags.Add(current.ToString().Trim());
                current.Clear();
            }
            else current.Append(c);
        }
        tags.Add(current.ToString().Trim());
        return tags.Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
