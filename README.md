# NiceSlop: map manager (beta)

Текущая версия: **v1.1.9**

Простой менеджер карт для CS2, CS:GO и Counter-Strike: Source. Может содержать баги.

## Где хранятся данные?

Все данные приложения хранятся в `%LOCALAPPDATA%\NiceSlop`:

- `settings.json` - настройки, в том числе список папок поиска `search_paths` и исключённые папки `excluded_search_paths`. Метаданные карт туда не пишутся. Правь вручную только при закрытой программе.
- `index.json` - единый индекс: авторы, профили, каталоги источников, локальный кэш Workshop и кэш проверки VPK (по пути, размеру и mtime).
- `cache\images\` - превью карт.
- `logs\` - журналы по датам.
- `languages\` - встроенные файлы языков, `readme.txt` и шаблон `_template.json`.
- `tools\` - SteamCMD после первого обращения.
- `temp_downloads\` - временные загрузки.
- `backups\install\...` - резервные копии файлов, заменённых при установке скачанных карт и архивов Source 1.
- `maps\niceslop_info_<id>` - канонические документы карт. Полный ID включает игру (`css:...`, `csgo:...`, `cs2:...`), поэтому одинаковые имена карт разных игр не сталкиваются. Внутри - название, автор, соавторы, избранное, режим, размеры, даты, источник, полный путь и ошибки чтения. Для новых загрузок CS2 служебные сведения (`version_ts`, `download_source`, `dl_ws_ts`, `source`, `archive`, `downloaded_at`, `method`) пишутся только сюда, а не в папку Workshop. `dl_ws_ts` заполняется только для SteamCMD; старые ошибочные значения у Яндекс.Диска и веб-каталога игнорируются и очищаются.

## Ограничения

- Для Яндекс.Диска и веб-каталога без поля `game` поддерживаются zip-архивы с VPK для CS2; Source 1 - отдельные BSP в zip с `"game":"css"` или `"game":"csgo"`.
- Коллекция Steam должна быть публичной; моды других игр и удалённые карты пропускаются.
- SteamCMD скачивается с официальных серверов Valve при первом использовании.
- На запросы к Steam API действуют лимиты Valve; на загрузку через SteamCMD они не влияют.
- Очередь загрузок последовательная и не сохраняется при закрытии программы. Пауза, повтор и ограничение скорости не входят в эту версию.
- Если папка игры защищена правами или файл занят, установка завершается понятной ошибкой и откатом; NiceSlop не повышает права и не завершает игру.
- Встроенные кадры и радар показываются, только если автор упаковал их в VPK установленной карты CS2; это готовые изображения, а не игровой рендер. У BSP-карт CSS/CS:GO и карт без изображений показывается заглушка.
## Сборка

Нужны Windows 10/11 x64 и .NET SDK 10.

```powershell
dotnet build NiceSlop\niceslop.csproj
dotnet run --project tests\smoketests\smoketests.csproj
```

Сборка одного exe:

```powershell
dotnet publish NiceSlop\niceslop.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:DebugType=none -p:DebugSymbols=false -o dist
```

Готовый файл - `dist\NiceSlop.exe`. Установленный .NET для запуска не нужен. В релиз входят `NiceSlop.exe`, `readme.md`, `credits.md`, `license`; в архив исходников - код, ресурсы, документы и тесты. `settings.json`, `config.json`, `cache/`, `temp_downloads/`, `tools/`, `logs/`, `languages/` и временные файлы пользователя в поставку не входят.

### Лицензия

- NiceSlop: map manager распространяется по лицензии **MIT**.
- Галерея использует библиотеку ValveResourceFormat (Source 2 Viewer) под лицензией MIT.
- Цветные векторные эмодзи строятся через WPF и Emoji.Wpf (Sam Hocevar, WTFPL) с библиотеками Typography.OpenFont и Typography.GlyphLayout (MIT); цветные флаги заранее отрисованы в компактный встроенный атлас.
- SteamCMD - отдельная программа Valve, загружается с официальных серверов Valve и не покрывается лицензией NiceSlop: map manager. Карты и их превью принадлежат авторам из Steam Workshop.
