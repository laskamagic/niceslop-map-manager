namespace NiceSlop.Core;

/// <summary>
/// Сведения о приложении: название, версия, строка User-Agent и имена служебных файлов.
/// Значения собраны в одном месте, чтобы бренд и версия не расползались по коду.
/// </summary>
public static class AppInfo
{
    // Отображаемое имя приложения. Используется в заголовках окон, сообщениях и User-Agent.
    public const string AppName = "NiceSlop: map manager";

    // Версия приложения в коротком виде - так она показывается пользователю.
    public const string Version = "v1.1.10";

    // Строка User-Agent для всех HTTP-запросов приложения.
    public const string UserAgent = "NiceSlop: map manager/v1.1.10";

    // Полный заголовок окна: название и версия.
    public const string DisplayTitle = "NiceSlop: map manager v1.1.10";

    // Имя папки данных внутри %LOCALAPPDATA%.
    public const string DataFolderName = "NiceSlop";

    // Имя переменной окружения, переопределяющей каталог данных (для тестов и изолированных запусков).
    public const string HomeEnvVar = "NICESLOP_HOME";
}
