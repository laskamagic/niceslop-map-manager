using NiceSlop.Core;

namespace NiceSlop.UI;

/// <summary>
/// Небольшие действия настроек, вызываемые из окна параметров: смена источника,
/// переключатели Steam API и авторов. Само окно настроек находится в SettingsForm.
/// </summary>
public sealed partial class MainForm
{
    /// <summary>Устанавливает выбранный способ скачивания и запоминает его.</summary>
    internal void SetSourceMode(string source)
    {
        if (source is not ("yandex" or "web" or "collection"))
        {
            return;
        }
        bool changed = source != _state.Config.SourceMode;
        _state.Config.SourceMode = source;
        MarkConfigDirty();
        _settingsForm?.SyncSourceCombo();
        if (changed)
        {
            Log(Tr("log_source_changed", ("source", SourceLabel(source))));
        }
    }

    /// <summary>Включает или выключает запросы к официальному Steam API.</summary>
    internal void SetAllowSteamApi(bool value)
    {
        _state.Config.AllowSteamApi = value;
        MarkConfigDirty();
        Log(Tr("log_steam_api", ("state", Tr(value ? "log_on" : "log_off"))));
        if (!value)
        {
            Log(Tr("refresh_blocked"));
        }
    }

    /// <summary>Включает или выключает чтение ников авторов со страниц карт.</summary>
    internal void SetFetchAuthors(bool value)
    {
        _state.Config.FetchAuthorsFromPages = value;
        MarkConfigDirty();
        Log(Tr("log_authors", ("state", Tr(value ? "log_on" : "log_off"))));
    }
}
