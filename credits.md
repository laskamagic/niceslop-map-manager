# NiceSlop: map manager v1.1.5 - авторы, кредиты и лицензия

NiceSlop: map manager - бесплатная и свободная программа. Версия v1.1.5.

Галерея карты работает на [Source 2 Viewer](https://s2v.app) ([ValveResourceFormat](https://github.com/ValveResourceFormat/ValveResourceFormat)).

## Авторы

- **laska magic** (Discord: laskamagic) - идея, требования, проверка.

## Лицензия

Основная лицензия кода проекта NiceSlop: map manager - **MIT**. Автор - laska magic, 2026. Полный текст лицензии лежит в файле `license`. Гарантий нет: программа предоставляется "как есть".

## Использованные программы и библиотеки

| Название | Для чего используется | Лицензия |
|---|---|---|
| .NET 10 (Microsoft.NETCore.App) | среда выполнения | MIT |
| Windows Forms (Microsoft.WindowsDesktop.App) | графический интерфейс | MIT |
| Windows Presentation Foundation (Microsoft.WindowsDesktop.App.WPF) | векторные цветные эмодзи в кнопках групп | MIT |
| System.Text.Json | чтение и запись JSON | MIT |
| System.Net.Http | сетевые запросы | MIT |
| System.IO.Compression | работа с zip-архивами | MIT |
| System.Drawing | обложки, значки и отрисовка интерфейса | MIT |
| Emoji.Wpf 0.3.4 | цветные векторные слои шрифта Segoe UI Emoji, включая флаги, тон кожи и семейные ZWJ-последовательности | WTFPL |
| Typography.OpenFont, Typography.GlyphLayout | чтение и раскладка глифов в составе Emoji.Wpf | MIT |
| ValveResourceFormat (Source 2 Viewer) | чтение VPK и декодирование встроенных кадров и радара Source 2 | MIT |
| ValvePak | чтение архивов VPK | MIT |
| SkiaSharp и Skia | декодирование и сжатие изображений | MIT / BSD-3-Clause |
| K4os.Compression.LZ4, ZstdSharp.Port | распаковка ресурсов Source 2 | MIT |
| SharpGLTF, KeyValues2, ValveKeyValue, TinyBCSharp, TinyEXR.NET, Blake3, System.IO.Hashing, Vortice.SpirvCross | зависимости ValveResourceFormat | MIT / BSD-2-Clause / BSD-3-Clause |

Библиотеки входят в exe в соответствии со своими лицензиями; их условия не заменяют MIT для кода NiceSlop: map manager. Авторские уведомления ValveResourceFormat и сторонних компонентов приведены в конце этого файла.

## Инструменты

- **DeepSeek AI** - инструмент для помощи с кодом и документацией. Автором NiceSlop: map manager не является.
- Программа переписана на C# при участии уставшей нейронки.

## Steam, карты и превью

- **Steam Web API** и **SteamCMD** принадлежат Valve. NiceSlop: map manager читает публичные сведения Steam Workshop и запускает SteamCMD для анонимной загрузки карт.
- **SteamCMD** - отдельная программа Valve. Она скачивается самой программой в `%LOCALAPPDATA%\NiceSlop\tools\steamcmd`, не входит в архив поставки и не покрывается лицензией NiceSlop: map manager.
- **Карты и их превью** берутся из Steam Workshop и принадлежат их авторам. Кадры и радар в галерее - изображения, которые автор карты упаковал в её VPK; права на них остаются у авторов.
- Названия CS2, Steam и Steam Workshop используются только для описания совместимости. NiceSlop: map manager не является официальным продуктом Valve.

## Картинки и иконка

- Иконка NiceSlop: map manager (`icon.png`, `icon.ico`) нарисована специально для проекта.
- Шрифты Segoe UI и Consolas - системные шрифты Windows; в архив они не вложены.

## Языки интерфейса

- В программу встроены русский и английский языки. Других языков в комплекте нет.
- Пользовательские переводы: файлы `*.json` лежат в `%LOCALAPPDATA%\NiceSlop\languages`. При первом запуске программа создаёт там `readme.txt` с инструкцией и шаблон `_template.json`.
- Пользовательские языки делают люди, а не авторы NiceSlop: map manager; в поставку и в архив релиза они не входят. Встроенные русский и английский языки удалить нельзя, а файлы с кодами `ru` и `en` могут их дополнять.

## Что не входит в поставку

`settings.json`, `config.json`, `cache/`, `temp_downloads/`, `tools/`, `logs/`, `icons/`, `languages/` и временные файлы не входят в архив релиза. Пользовательские группы хранятся в `settings.json`, очередь загрузок - только в памяти и тоже не входит в поставку.

Файлы `readme.md`, `credits.md` и `license` входят в exe. При каждом запуске программы их актуальные копии сохраняются рядом с `settings.json` в `%LOCALAPPDATA%\NiceSlop`.

## ValveResourceFormat (Source 2 Viewer)

ValveResourceFormat - библиотека с открытым исходным кодом для разбора форматов Source 2. NiceSlop: map manager использует её для чтения VPK, декодирования встроенных в карту текстур и получения изображений галереи. Исходники: https://github.com/ValveResourceFormat/ValveResourceFormat , сайт: https://s2v.app .

The MIT License (MIT)

Copyright (c) 2015 ValveResourceFormat Contributors

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

## Emoji.Wpf и цветные эмодзи

GDI и GDI+ рисуют Segoe UI Emoji только монохромным контуром, а региональные индикаторы флагов - буквами. Для кнопок групп NiceSlop: map manager получает цветные векторные слои шрифта через открытую библиотеку [Emoji.Wpf](https://github.com/samhocevar/emoji.wpf) (Sam Hocevar) и WPF, после чего рисует готовые цветные значки в обычной кнопке Windows Forms. Emoji.Wpf распространяется по лицензии WTFPL версии 2; в пакет входят Typography.OpenFont и Typography.GlyphLayout под лицензией MIT. Шрифт Segoe UI Emoji - системный компонент Windows и в поставку не вложен.

```text
DO WHAT THE FUCK YOU WANT TO PUBLIC LICENSE
Version 2, December 2004

Copyright (C) 2004 Sam Hocevar <sam@hocevar.net>

Everyone is permitted to copy and distribute verbatim or modified
copies of this license document, and changing it is allowed as long
as the name is changed.

DO WHAT THE FUCK YOU WANT TO PUBLIC LICENSE
TERMS AND CONDITIONS FOR COPYING, DISTRIBUTION AND MODIFICATION

0. You just DO WHAT THE FUCK YOU WANT TO.
```

## Уведомления сторонних компонентов ValveResourceFormat

Ниже приведена краткая выжимка из `THIRD_PARTY_NOTICES.txt` ValveResourceFormat; перечень относится к её библиотеке и зависимостям. Полный оригинал с текстами лицензий находится в репозитории ValveResourceFormat.

```text
THIRD PARTY NOTICES
===================

ValveResourceFormat (Source 2 Viewer) is licensed under the MIT License (see LICENSE).
Its third party material is listed below with its own copyright and license.

Blake3 - BSD-2-Clause, Copyright (c) 2020, Alexandre Mutel, https://github.com/xoofx/Blake3.NET
Datamodel.NET / KeyValues2 - MIT, Copyright (c) 2013 Tom Edwards; Copyright (c) 2018-2026 ValveResourceFormat contributors, https://github.com/ValveResourceFormat/Datamodel.NET
K4os.Compression.LZ4 - MIT, Copyright (c) 2017 Milosz Krajewski, https://github.com/MiloszKrajewski/K4os.Compression.LZ4
.NET Runtime and Libraries - MIT, Copyright (c) .NET Foundation and Contributors, https://github.com/dotnet/runtime
SharpGLTF - MIT, Copyright (c) 2019 Vicente Penades, https://github.com/vpenades/SharpGLTF
Skia - BSD-3-Clause, Copyright (c) 2011 Google Inc., https://skia.org/
SkiaSharp - MIT, Copyright (c) 2015-2016 Xamarin, Inc.; Copyright (c) 2017-2018 Microsoft Corporation, https://github.com/mono/SkiaSharp
SPIRV-Cross - Apache-2.0 OR MIT, Copyright 2015-2021 Arm Limited; Copyright 2019-2021 Hans-Kristian Arntzen, https://github.com/KhronosGroup/SPIRV-Cross
TinyBCSharp - MIT, Copyright (c) 2025 Jan De Kock, https://github.com/jandk/TinyBCSharp
TinyEXR.NET - MIT, https://github.com/ksgfk/TinyEXR.NET
uTinyRipper (Etc decoder) - MIT, Copyright (c) 2020 mafaca; Copyright (c) 2017 Ishotihadus (mikunyan), https://github.com/mafaca/UtinyRipper
ValveKeyValue - MIT, Copyright (c) 2016 ValveKeyValue Contributors, https://github.com/ValveResourceFormat/ValveKeyValue
ValvePak - MIT, Copyright (c) 2008 Rick (gibbed); Copyright (c) 2016 ValvePak Contributors, https://github.com/ValveResourceFormat/ValvePak
Vortice.SpirvCross - MIT, Copyright (c) Amer Koleci and Contributors, https://github.com/amerkoleci/Vortice.Vulkan
ZstdSharp.Port - MIT, Copyright (c) Oleg Stepanischev, https://github.com/oleg-st/ZstdSharp

Лицензии: MIT - https://opensource.org/license/mit ; BSD-2-Clause - https://opensource.org/license/bsd-2-clause ; BSD-3-Clause - https://opensource.org/license/bsd-3-clause ; Apache-2.0 - https://opensource.org/license/apache-2-0 .
```
