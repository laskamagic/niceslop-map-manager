namespace NiceSlop.UI;

/// <summary>
/// Перенос длинных строк (путей, имён, заметок) по ширине элемента. В отличие от
/// TextRenderer.WordBreak длинное слово без пробелов тоже переносится посимвольно,
/// а предпочтительными местами переноса служат пробелы, слэши и разделители пути.
/// Ни один символ исходной строки не теряется и не дублируется.
/// </summary>
public static class TextWrap
{
    private const TextFormatFlags MeasureFlags =
        TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;

    /// <summary>Ширина одной строки текста в пикселях тем же GDI-измерением, что и у подписи.</summary>
    public static int MeasureWidth(string text, Font font)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }
        return TextRenderer.MeasureText(text, font, new Size(int.MaxValue, int.MaxValue), MeasureFlags).Width;
    }

    private static bool CanBreakAfter(char value)
        => value is '\\' or '/' or ' ' or '-' or '_' or ',' or ';' or ':' or '|' or ')' or ']';

    /// <summary>
    /// Возвращает текст с добавленными переводами строк так, чтобы каждая строка помещалась
    /// в width. Существующие переводы строк сохраняются. Пустой текст и width &lt;= 0 - без изменений.
    /// </summary>
    public static string WrapForWidth(string? text, Font font, int width)
    {
        if (string.IsNullOrEmpty(text) || width <= 0)
        {
            return text ?? "";
        }
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        var paragraphs = normalized.Split('\n');
        var output = new List<string>(paragraphs.Length);
        foreach (var paragraph in paragraphs)
        {
            if (paragraph.Length == 0 || MeasureWidth(paragraph, font) <= width)
            {
                output.Add(paragraph);
                continue;
            }
            int start = 0;
            while (start < paragraph.Length)
            {
                var rest = paragraph[start..];
                if (MeasureWidth(rest, font) <= width)
                {
                    output.Add(rest);
                    break;
                }
                // Двоичный поиск наибольшего префикса остатка, который помещается в ширину.
                int low = 1;
                int high = rest.Length - 1;
                int best = 1;
                while (low <= high)
                {
                    int middle = low + (high - low) / 2;
                    if (MeasureWidth(rest[..middle], font) <= width)
                    {
                        best = middle;
                        low = middle + 1;
                    }
                    else
                    {
                        high = middle - 1;
                    }
                }
                int cut = best;
                // Ищем удобный разделитель не дальше найденной границы и не в самом начале строки.
                int minPreferred = Math.Max(1, best / 3);
                for (int index = best - 1; index >= minPreferred; index--)
                {
                    if (CanBreakAfter(rest[index]))
                    {
                        cut = index + 1;
                        break;
                    }
                }
                // Не разрываем суррогатную пару emoji: переносим её целиком на следующую строку.
                if (cut < rest.Length && cut > 0 && char.IsHighSurrogate(rest[cut - 1]) && char.IsLowSurrogate(rest[cut]))
                {
                    cut--;
                }
                if (cut <= 0)
                {
                    cut = Math.Min(rest.Length, best);
                    if (cut < rest.Length && cut > 0 && char.IsHighSurrogate(rest[cut - 1]) && char.IsLowSurrogate(rest[cut]))
                    {
                        cut++;
                    }
                }
                cut = Math.Clamp(cut, 1, rest.Length);
                output.Add(rest[..cut]);
                start += cut;
            }
        }
        return string.Join("\n", output);
    }
}
