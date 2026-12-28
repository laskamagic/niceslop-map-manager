namespace NiceSlop.Core;

/// <summary>Единый вид путей Windows для хранения, сравнения и показа пользователю.</summary>
public static class PathStandard
{
    /// <summary>
    /// Полный путь с обратными слэшами и заглавной буквой диска. Регистр остальных
    /// букв не меняется; завершающий разделитель снимается, кроме корня диска.
    /// </summary>
    public static string Normalize(string? path)
    {
        var text = (path ?? "").Trim().Trim('"');
        if (text.Length == 0)
        {
            return "";
        }
        try
        {
            var full = Path.GetFullPath(text);
            if (OperatingSystem.IsWindows())
            {
                full = full.Replace('/', '\\');
                if (full.Length >= 2 && full[1] == ':' && char.IsLetter(full[0]))
                {
                    full = char.ToUpperInvariant(full[0]) + full[1..];
                }
            }
            return Path.TrimEndingDirectorySeparator(full);
        }
        catch
        {
            var fallback = text.Replace('/', '\\');
            if (fallback.Length >= 2 && fallback[1] == ':' && char.IsLetter(fallback[0]))
            {
                fallback = char.ToUpperInvariant(fallback[0]) + fallback[1..];
            }
            return fallback.TrimEnd('\\');
        }
    }

    /// <summary>Ключ сравнения путей: канонизированный путь в нижнем регистре.</summary>
    public static string Key(string? path) => Normalize(path).ToLowerInvariant();

    public static string NormalizeExisting(string? path) => Normalize(path);
}
