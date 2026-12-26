# NiceSlop: map manager

Текущая версия: **v1.1.8**

Простой менеджер карт для CS2, CS:GO и Counter-Strike: Source. Может содержать баги.

## Данные

Все данные приложения хранятся в `%LOCALAPPDATA%\NiceSlop`:

- `settings.json` - настройки;
- `maps\niceslop_info_<id>` - сведения о картах;
- `cache\images\` - превью карт;
- `logs\` - журналы по датам;
- `tools\` - SteamCMD после первого обращения;
- `temp_downloads\` - временные загрузки;
- `backups\` - резервные копии файлов, заменённых при установке скачанных архивов.

## Ограничения

- Яндекс.Диск: публичные zip-архивы с VPK-картами CS2.
- Веб-каталог: zip-архивы с VPK для CS2 или с BSP и одноимёнными sidecar-файлами для CSS/CS:GO.
- Коллекция Steam должна быть публичной. Закрытые коллекции, карты других игр и удалённые карты пропускаются.
- SteamCMD скачивается с официальных серверов Valve при первом использовании.
- Очередь загрузок последовательная и не сохраняется при закрытии программы.
- На запросы к Steam API действуют лимиты Valve; на загрузку через SteamCMD они не влияют.

## Сборка

Нужны Windows 10/11 x64 и .NET SDK 10.

```powershell
dotnet run --project NiceSlop\niceslop.csproj
```

Один self-contained exe:

```powershell
dotnet publish NiceSlop\niceslop.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:DebugType=none -p:DebugSymbols=false -o dist
```

Готовый файл - `dist\NiceSlop.exe`. Установленный .NET для запуска не нужен.

## Контрольная сумма

`NiceSlop.exe` для Windows x64, размер **74 995 007 байт**:

```text
SHA-256: 2EB651DB33631A3708FDBF9D5C52DEF74FE9EE2C27CA19946D9715F30898DE28
```

## Лицензия

NiceSlop: map manager распространяется по лицензии **MIT**.

SteamCMD - отдельная программа Valve, загружается с официальных серверов Valve и не покрывается лицензией NiceSlop: map manager.

Карты и их превью принадлежат авторам из Steam Workshop.
