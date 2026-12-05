namespace Bbfmix.Core.Text;

/// <summary>One line of a diff: ' ' unchanged, '-' only in the old text, '+' only in the new text.</summary>
public readonly record struct DiffLine(char Kind, string Text)
{
    public override string ToString() => $"{Kind}{Text}";
}

/// <summary>A small line diff (longest common subsequence), for showing what a generated file changes.</summary>
public static class LineDiff
{
    public static IReadOnlyList<DiffLine> Compare(string oldText, string newText)
    {
        var a = Lines(oldText);
        var b = Lines(newText);

        // lcs[i, j] = length of the longest common subsequence of a[i..] and b[j..]
        var lcs = new int[a.Length + 1, b.Length + 1];
        for (var i = a.Length - 1; i >= 0; i--)
        {
            for (var j = b.Length - 1; j >= 0; j--)
            {
                lcs[i, j] = a[i] == b[j] ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
            }
        }

        var result = new List<DiffLine>();
        int x = 0, y = 0;
        while (x < a.Length || y < b.Length)
        {
            if (x < a.Length && y < b.Length && a[x] == b[y])
            {
                result.Add(new DiffLine(' ', a[x++]));
                y++;
            }
            else if (y < b.Length && (x == a.Length || lcs[x, y + 1] > lcs[x + 1, y]))
            {
                result.Add(new DiffLine('+', b[y++]));
            }
            else
            {
                result.Add(new DiffLine('-', a[x++]));
            }
        }

        return result;
    }

    /// <summary>The changed lines with <paramref name="context"/> unchanged lines around each change; "…" marks gaps.</summary>
    public static IReadOnlyList<string> Format(IReadOnlyList<DiffLine> diff, int context = 2)
    {
        var keep = new bool[diff.Count];
        for (var i = 0; i < diff.Count; i++)
        {
            if (diff[i].Kind != ' ')
            {
                for (var k = Math.Max(0, i - context); k <= Math.Min(diff.Count - 1, i + context); k++)
                {
                    keep[k] = true;
                }
            }
        }

        var lines = new List<string>();
        for (var i = 0; i < diff.Count; i++)
        {
            if (keep[i])
            {
                lines.Add(diff[i].ToString());
            }
            else if (i > 0 && keep[i - 1])
            {
                lines.Add(" …");
            }
        }

        return lines;
    }

    private static string[] Lines(string text) =>
        text.Length == 0 ? [] : text.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n').Split('\n');
}
