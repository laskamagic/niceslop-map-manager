# NiceSlop: map manager

Текущая версия: **v1.0**

Если лень ковыряться в папках, то простой мап менеджер может помочь

## Где хранятся данные?

Все данные находятся в `%LOCALAPPDATA%\NiceSlop`:
- `settings.json` - настройки, группы карт, язык, позиции окон;
- `cache\` - сведения о картах, авторах, облачных данных и превью `cache\images\<id>.img`;
- `logs\` - журналы по датам;
- `tools\` - SteamCMD после первого обращения к нему;
- `temp_downloads\` - временные загрузки.

## Ограничения

- Для Яндекс.Диска и веб-каталога поддерживаются только прямые ссылки на zip-архивы с `.vpk` внутри.
- Коллекция Steam должна быть публичной (закрытые коллекции, моды из других игр и удаленные карты пропускаются).
- SteamCMD скачивается с официальных серверов Valve при первом использовании.
- Очередь загрузок работает последовательно по одной карте и не сохраняется при закрытии программы.
- На запросы к Steam API могут действовать лимиты частоты со стороны Valve (не влияют на SteamCMD).

## Сборка из исходников

Нужны Windows 10/11 x64 и .NET SDK 10.

```powershell
dotnet run --project NiceSlop
```

Сборка одного exe:

```powershell
dotnet publish NiceSlop\NiceSlop.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o dist
```

Готовый файл - `dist\NiceSlop.exe`. Он не требует установленного .NET.

## Контрольная сумма

файл `NiceSlop.exe` для Windows x64, размер 49 487 431 байт:

```text
SHA-256: 8C4FB321DE49E14DEEA9F5BF8F846E0087FE3EBD32229319233B5D995A5D813D
```

Проверить скачанный файл в терминале/PowerShell:

```powershell
Get-FileHash .\NiceSlop.exe -Algorithm SHA256
```

## Лицензия

NiceSlop: map manager распространяется по лицензии **MIT**.

SteamCMD - отдельная программа Valve, при первом использовании загружается с официальных серверов Valve и не покрывается лицензией NiceSlop: map manager.

Карты и их превью принадлежат авторам из Steam Workshop.
