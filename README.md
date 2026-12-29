# NiceSlop: map manager

NiceSlop: map manager - менеджер карт для CS2, CS:GO, Counter-Strike: Source. Может содержать баги.

Текущая версия: **v1.1.10**

## Где хранятся данные?

Все данные приложения хранятся в `%LOCALAPPDATA%\NiceSlop`:

- `settings.json` - настройки, в том числе список папок поиска `search_paths` и исключённые папки `excluded_search_paths`. Метаданные карт туда не пишутся.
- `maps\niceslop_info_<id>` - документы карт. Полный ID включает игру (`css:...`, `csgo:...`, `cs2:...`), поэтому одинаковые имена карт разных игр не сталкиваются. Внутри - название, автор, соавторы, избранное, режим, размеры, даты, источник, полный путь и ошибки чтения.
- `backups\install\...` - резервные копии файлов, заменённых при установке скачанных карт и архивов Source 1.
- `cache\images\` - превью карт.
- `tools\` - SteamCMD после первого обращения.
- `temp_downloads\` - временные загрузки.

## Ограничения

- Для Яндекс.Диска и веб-каталога без поля `game` поддерживаются zip-архивы с VPK для CS2; Source 1 - отдельные BSP в zip с `"game":"css"` или `"game":"csgo"`.
- Коллекция Steam должна быть публичной; моды других игр и удалённые карты пропускаются.
- SteamCMD скачивается с официальных серверов Valve при первом использовании.
- На запросы к Steam API действуют лимиты Valve; на загрузку через SteamCMD они не влияют.
- Очередь загрузок последовательная и не сохраняется при закрытии программы. Пауза, повтор и ограничение скорости не входят в эту версию.
- Если папка игры защищена правами или файл занят, установка завершается понятной ошибкой и откатом; NiceSlop не повышает права и не завершает игру.
- Встроенные кадры показываются, если автор упаковал их в VPK карты. Иконка и радар официальных карт CS2 берутся из `pak01_dir.vpk`, материалы Workshop-карт - из их VPK. 2D-схема строится из геометрии worldnodes и моделей карты, а не из entity lump. У BSP-карт CSS/CS:GO 2D-схемы нет.
- Яндекс.Диск и Steam-коллекции Source 1, префлайт-паспорт VPK и чек-лист материалов не входят в v1.1.10.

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

Готовый файл - `dist\NiceSlop.exe`. Установленный .NET для запуска не нужен.

## Лицензия

NiceSlop: map manager распространяется по лицензии **MIT**.

Галерея использует библиотеку ValveResourceFormat (Source 2 Viewer) под лицензией MIT.

Цветные векторные эмодзи строятся через WPF и Emoji.Wpf (Sam Hocevar, WTFPL) с библиотеками Typography.OpenFont и Typography.GlyphLayout (MIT); цветные флаги заранее отрисованы в компактный встроенный атлас. Уведомления и лицензии сторонних компонентов находятся в [credits.md](credits.md).

SteamCMD - отдельная программа Valve, загружается с официальных серверов Valve и не покрывается лицензией NiceSlop: map manager.
Карты и их превью принадлежат авторам из Steam Workshop.
