using NiceSlop.UI;
using NiceSlop.Core;
using CoreLib = NiceSlop.Core.Core;

namespace NiceSlop;

/// <summary>
/// Точка входа приложения. Здесь выполняется только выбор режима запуска
/// и передача управления главному окну; вся логика находится в Core и UI.
/// </summary>
internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // Аргумент --version печатает короткую строку версии и завершает работу.
        // WinExe не имеет консоли, поэтому вывод дополнительно пишется в stdout,
        // если он был перенаправлен вызывающим процессом.
        if (args.Any(value => string.Equals(value, "--version", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                Console.WriteLine($"{AppInfo.AppName} {AppInfo.Version}");
            }
            catch
            {
                // Отсутствие консоли не должно мешать завершению команды.
            }
            return;
        }

        // Инициализация WinForms вручную. Визуальные стили обычно подключаются
        // через временный манифест в папке TEMP; если TEMP недоступен для записи,
        // не падаем, а продолжаем работу: манифест приложения уже подключает
        // общие элементы управления версии 6 и современное оформление.
        try
        {
            Application.EnableVisualStyles();
        }
        catch (UnauthorizedAccessException)
        {
            // Оформление останется базовым, но программа запустится.
        }
        catch (System.IO.IOException)
        {
            // Та же причина: недоступна временная папка для манифеста стилей.
        }
        Application.SetCompatibleTextRenderingDefault(false);
        // Базовый шрифт приложения - обычный Segoe UI 9pt (Normal/400), как в
        // прежнем дизайне. GDI-текст WinForms рисуется с ClearType, поэтому
        // буквы остаются тонкими и чёткими, без утолщения жирными начертаниями.
        try
        {
            Application.SetDefaultFont(new Font("Segoe UI", 9f, FontStyle.Regular, GraphicsUnit.Point));
        }
        catch
        {
            // Если системный шрифт недоступен, WinForms использует свой по умолчанию.
        }
        try
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        }
        catch
        {
            // DPI-режим уже задан манифестом; ошибка здесь не критична.
        }

        // Единый обработчик необработанных исключений интерфейса: показываем
        // сообщение и не завершаем процесс молча, чтобы пользователь знал причину.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
        {
            try
            {
                MessageBox.Show(
                    $"Непредвиденная ошибка:\n{e.Exception.Message}",
                    AppInfo.AppName,
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
            catch
            {
                // Если показать сообщение не удалось, просто продолжаем работу.
            }
        };

        Application.Run(new MainForm());
    }
}
