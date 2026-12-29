using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace NiceSlop.UI;

/// <summary>
/// Единая палитра и фабрика элементов оформления. Все окна используют одни
/// и те же цвета и шрифты, чтобы интерфейс выглядел цельно.
/// </summary>
public static class Theme
{
    // Основная палитра перенесена из прежнего оформления: тёмно-синий фон,
    // панели-заголовки, карточки и акцентный голубой цвет.
    public const string ThemeDark = "dark";
    public const string ThemeLight = "light";
    public const string ThemeNewYear = "newyear";

    public static string Current { get; private set; } = ThemeDark;
    public static bool IsLight => Current == ThemeLight;
    public static bool SnowEnabled => Current == ThemeNewYear;

    public static Color Bg { get; private set; } = Hex("#142230");
    public static Color Head { get; private set; } = Hex("#171a21");
    public static Color Panel { get; private set; } = Hex("#2a475e");
    public static Color Card { get; private set; } = Hex("#20364b");
    public static Color CardHi { get; private set; } = Hex("#294760");
    public static Color Line { get; private set; } = Hex("#355771");
    public static Color Field { get; private set; } = Hex("#142535");
    public static Color Btn { get; private set; } = Hex("#355e7c");
    public static Color BtnHi { get; private set; } = Hex("#4d83a6");
    public static Color Accent { get; private set; } = Hex("#66c0f4");
    public static Color AccentHi { get; private set; } = Hex("#8fd3ff");
    public static Color Text { get; private set; } = Hex("#d3e0ea");
    public static Color Sub { get; private set; } = Hex("#93a4b2");
    public static Color Ok { get; private set; } = Hex("#a4d007");
    public static Color Upd { get; private set; } = Hex("#e9a63a");
    public static Color Miss { get; private set; } = Hex("#738393");
    public static Color Danger { get; private set; } = Hex("#c0392b");
    public static Color DangerHi { get; private set; } = Hex("#df5b4f");
    public static Color Ink { get; private set; } = Hex("#0b1622");
    public static Color Off { get; private set; } = Hex("#243447");
    public static Color Zm { get; private set; } = Hex("#e0574a");
    public static Color Orange { get; private set; } = Hex("#f08a32");
    public static Color GameCs2 { get; private set; } = Hex("#66c0f4");
    public static Color GameCsgo { get; private set; } = Hex("#f2c94c");
    public static Color GameCss { get; private set; } = Hex("#7bd88f");
    public static Color Sel { get; private set; } = Hex("#1d3e55");
    public static Color Shadow { get; private set; } = Hex("#0f1b27");

    /// <summary>Применяет палитру: dark, light или newyear. Неизвестное значение сбрасывает на dark.</summary>
    public static void Apply(string? theme)
    {
        var normalized = (theme ?? "").Trim().ToLowerInvariant();
        if (normalized == ThemeLight)
        {
            Current = ThemeLight;
            Bg = Hex("#f1f5f9");
            Head = Hex("#e2eaf2");
            Panel = Hex("#cbd8e5");
            Card = Hex("#ffffff");
            CardHi = Hex("#e4edf6");
            Line = Hex("#b8c9d9");
            Field = Hex("#ffffff");
            Btn = Hex("#d6e3ef");
            BtnHi = Hex("#c1d5e8");
            Accent = Hex("#1f6fb2");
            AccentHi = Hex("#155c99");
            Text = Hex("#1b2a36");
            Sub = Hex("#566a7b");
            Ok = Hex("#2e7d32");
            Upd = Hex("#a85f00");
            Miss = Hex("#7a8b9b");
            Danger = Hex("#c0392b");
            DangerHi = Hex("#a93226");
            Ink = Hex("#ffffff");
            Off = Hex("#e6edf4");
            Zm = Hex("#c62828");
            Orange = Hex("#c46a00");
            GameCs2 = Hex("#1f6fb2");
            GameCsgo = Hex("#9a6a00");
            GameCss = Hex("#2e7d32");
            Sel = Hex("#d6e6f5");
            Shadow = Hex("#cfdae6");
        }
        else if (normalized == ThemeNewYear)
        {
            Current = ThemeNewYear;
            Bg = Hex("#0f1d28");
            Head = Hex("#162a36");
            Panel = Hex("#244b5a");
            Card = Hex("#183542");
            CardHi = Hex("#245464");
            Line = Hex("#3a6f7f");
            Field = Hex("#102630");
            Btn = Hex("#2e6f7f");
            BtnHi = Hex("#4a94a5");
            Accent = Hex("#ffd36b");
            AccentHi = Hex("#ffe6a3");
            Text = Hex("#eef7f8");
            Sub = Hex("#a8c5cc");
            Ok = Hex("#8ee3a1");
            Upd = Hex("#ffd36b");
            Miss = Hex("#6c8c95");
            Danger = Hex("#d9534f");
            DangerHi = Hex("#ef6b66");
            Ink = Hex("#12232b");
            Off = Hex("#1b3a46");
            Zm = Hex("#ff7b7b");
            Orange = Hex("#ffad5c");
            GameCs2 = Hex("#8fd3ff");
            GameCsgo = Hex("#ffd36b");
            GameCss = Hex("#8ee3a1");
            Sel = Hex("#1f4352");
            Shadow = Hex("#0a151c");
        }
        else
        {
            Current = ThemeDark;
            Bg = Hex("#142230");
            Head = Hex("#171a21");
            Panel = Hex("#2a475e");
            Card = Hex("#20364b");
            CardHi = Hex("#294760");
            Line = Hex("#355771");
            Field = Hex("#142535");
            Btn = Hex("#355e7c");
            BtnHi = Hex("#4d83a6");
            Accent = Hex("#66c0f4");
            AccentHi = Hex("#8fd3ff");
            Text = Hex("#d3e0ea");
            Sub = Hex("#93a4b2");
            Ok = Hex("#a4d007");
            Upd = Hex("#e9a63a");
            Miss = Hex("#738393");
            Danger = Hex("#c0392b");
            DangerHi = Hex("#df5b4f");
            Ink = Hex("#0b1622");
            Off = Hex("#243447");
            Zm = Hex("#e0574a");
            Orange = Hex("#f08a32");
            GameCs2 = Hex("#66c0f4");
            GameCsgo = Hex("#f2c94c");
            GameCss = Hex("#7bd88f");
            Sel = Hex("#1d3e55");
            Shadow = Hex("#0f1b27");
        }
    }

    // Шрифты интерфейса: Segoe UI для обычного текста, Consolas для ID и имён карт.
    // Обычный текст - только Normal/400, как в прежнем дизайне: крупнее и жирнее
    // он становится только у заголовков, меток и акцентных кнопок.
    public static readonly Font Brand = new("Segoe UI", 15f, FontStyle.Bold, GraphicsUnit.Point);
    public static readonly Font Title = new("Segoe UI", 10.5f, FontStyle.Regular, GraphicsUnit.Point);
    public static readonly Font Heading = new("Segoe UI", 14f, FontStyle.Bold, GraphicsUnit.Point);
    public static readonly Font Body = new("Segoe UI", 9f, FontStyle.Regular, GraphicsUnit.Point);
    public static readonly Font Small = new("Segoe UI", 8.25f, FontStyle.Regular, GraphicsUnit.Point);
    public static readonly Font SmallBold = new("Segoe UI", 8.25f, FontStyle.Bold, GraphicsUnit.Point);
    public static readonly Font Chip = new("Segoe UI", 8.25f, FontStyle.Bold, GraphicsUnit.Point);
    public static readonly Font Mono = new("Consolas", 9f, FontStyle.Regular, GraphicsUnit.Point);
    public static readonly Font MonoBold = new("Consolas", 10f, FontStyle.Bold, GraphicsUnit.Point);
    public static readonly Font Badge = new("Consolas", 10f, FontStyle.Bold, GraphicsUnit.Point);
    public static readonly Font Button = new("Segoe UI", 9f, FontStyle.Regular, GraphicsUnit.Point);
    public static readonly Font ButtonBold = new("Segoe UI", 9f, FontStyle.Bold, GraphicsUnit.Point);
    public static readonly Font Launch = new("Segoe UI", 12f, FontStyle.Bold, GraphicsUnit.Point);

    /// <summary>Преобразует HTML-цвет вида #rrggbb в Color.</summary>
    public static Color Hex(string value) => ColorTranslator.FromHtml(value);

    /// <summary>Смешивает два цвета: k=0 даёт a, k=1 даёт b.</summary>
    public static Color Mix(Color a, Color b, float k)
    {
        k = Math.Clamp(k, 0f, 1f);
        return Color.FromArgb(
            (int)Math.Round(a.R + (b.R - a.R) * k),
            (int)Math.Round(a.G + (b.G - a.G) * k),
            (int)Math.Round(a.B + (b.B - a.B) * k));
    }

    /// <summary>Цвет метки режима игры.</summary>
    public static Color ModeColor(string? mode) => mode switch
    {
        // ZE - красный, ZM - оранжевый; остальные режимы сохраняют свои цвета.
        "ZE" => Zm,
        "ZM" => Orange,
        // MG и COOP объединены в один зелёный режим, KZ и BHOP - в один сиреневый.
        "MG_COOP" => Ok,
        "SURF" => Hex("#4dd0e1"),
        "KZ_BHOP" => Hex("#c792ea"),
        _ => Miss,
    };

    /// <summary>Цвет подписи игры: CS2 - голубой, CS:GO - жёлтый, CS:S - зелёный.</summary>
    public static Color GameColor(string? game) => game switch
    {
        "cs2" => GameCs2,
        "csgo" => GameCsgo,
        "css" => GameCss,
        _ => Miss,
    };

    /// <summary>Цвет метки состояния установленной карты.</summary>
    public static Color StatusColor(string? state) => state switch
    {
        "ok" => Ok,
        "update" => Upd,
        "unverified" => Accent,
        "local" => Accent,
        _ => Miss,
    };

    /// <summary>Создаёт подпись с заданным цветом и шрифтом.</summary>
    public static Label Label(string text, bool sub = false, bool bold = false, Color? bg = null,
        float size = 9f, Color? fg = null)
    {
        var label = new Label
        {
            Text = text,
            AutoSize = true,
            BackColor = bg ?? Head,
            ForeColor = fg ?? (sub ? Sub : Text),
            Font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point),
            Margin = new Padding(0),
            UseMnemonic = false,
        };
        return label;
    }

    /// <summary>Создаёт многострочную подпись с переносом по ширине.</summary>
    public static Label WrappedLabel(string text, int width, bool sub = false, Color? bg = null,
        float size = 9f, Color? fg = null, bool bold = false)
    {
        var label = Label(text, sub, bold, bg, size, fg);
        label.AutoSize = false;
        label.MaximumSize = new Size(width, 0);
        label.Size = new Size(width, 20);
        label.Height = TextHeight(label, width);
        return label;
    }

    /// <summary>Измеряет требуемую высоту текста для многострочной подписи.</summary>
    public static int TextHeight(Label label, int width)
    {
        var proposed = new Size(Math.Max(20, width), 0);
        var measured = TextRenderer.MeasureText(label.Text, label.Font, proposed,
            TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.TextBoxControl);
        return Math.Max(16, measured.Height + 6);
    }

    /// <summary>Создаёт тёмное поле ввода в общем стиле.</summary>
    public static TextBox TextBox(string text = "", bool multiline = false)
    {
        var box = new TextBox
        {
            Text = text,
            BackColor = Field,
            ForeColor = Text,
            BorderStyle = BorderStyle.FixedSingle,
            Font = new Font("Segoe UI", 10f, FontStyle.Regular, GraphicsUnit.Point),
            Multiline = multiline,
            AcceptsReturn = multiline,
            ScrollBars = multiline ? ScrollBars.Vertical : ScrollBars.None,
            Margin = new Padding(0),
            PlaceholderText = "",
        };
        return box;
    }

    /// <summary>Создаёт флажок в стиле тёмной темы.</summary>
    public static CheckBox CheckBox(string text, bool value, Color? bg = null)
    {
        // Флажок рисуется вручную тёмным контролом: системный FlatStyle.Flat на
        // тёмном фоне делает рамку и галочку серыми и почти невидимыми.
        return new DarkCheckBox(text, value, bg ?? Head);
    }

    /// <summary>Создаёт тёмную кнопку-ссылку на боковую группу карт.</summary>
    public static FlatButton GroupButton(string text, EventHandler onClick)
    {
        var button = new FlatButton(text, FlatButtonKind.Group);
        button.Click += onClick;
        return button;
    }

    // Вызовы DwmSetWindowAttribute доступны только в Windows 10/11; ошибки
    // игнорируются, чтобы на старой системе окно всё равно открылось.
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    /// <summary>Преобразует цвет в формат COLORREF, который ожидает DWM.</summary>
    private static int ToColorRef(Color color) => color.R | (color.G << 8) | (color.B << 16);

    /// <summary>
    /// Включает тёмный заголовок и тёмную рамку окна. Сначала пробуем атрибут 20
    /// (Windows 11), затем 19 (Windows 10 1809+), а цвета заголовка задаём
    /// атрибутами 35/36 там, где они поддерживаются.
    /// </summary>
    private static void ApplyTitleBarCore(Form form)
    {
        try
        {
            var handle = form.IsHandleCreated ? form.Handle : IntPtr.Zero;
            if (handle == IntPtr.Zero)
            {
                return;
            }
            int enabled = IsLight ? 0 : 1;
            if (DwmSetWindowAttribute(handle, 20, ref enabled, sizeof(int)) != 0)
            {
                DwmSetWindowAttribute(handle, 19, ref enabled, sizeof(int));
            }
            int caption = ToColorRef(Head);
            DwmSetWindowAttribute(handle, 35, ref caption, sizeof(int));
            int text = ToColorRef(Text);
            DwmSetWindowAttribute(handle, 36, ref text, sizeof(int));
            int border = ToColorRef(Line);
            DwmSetWindowAttribute(handle, 34, ref border, sizeof(int));
        }
        catch
        {
            // На системах без DWM или со старым билдом остаётся стандартный заголовок.
        }
    }

    /// <summary>Перекрашивает заголовок уже открытого окна после смены темы.</summary>
    public static void RefreshTitleBar(Form form) => ApplyTitleBarCore(form);

    public static void EnableDarkTitleBar(Form form)
    {
        form.HandleCreated += (_, _) => ApplyTitleBarCore(form);
        form.Shown += (_, _) => ApplyTitleBarCore(form);
        if (form.IsHandleCreated)
        {
            ApplyTitleBarCore(form);
        }
    }
}

/// <summary>Варианты оформления плоской кнопки.</summary>
public enum FlatButtonKind
{
    Normal,
    Accent,
    Danger,
    Group,
    Small,
    Page,
    Item,
    Tab,
    Emoji,
}

/// <summary>
/// Плоская кнопка с собственным состоянием наведения и отключения.
/// Наследование позволяет единообразно менять цвета при наведении и доступности.
/// </summary>
public sealed class FlatButton : Button
{
    private readonly FlatButtonKind _kind;
    private bool _hovered;
    private bool _activeGroup;

    public Color BaseColor { get; private set; }
    public Color HoverColor { get; private set; }

    /// <summary>Рисовать эмодзи в подписи цветными растрами (для кнопок выбора эмодзи).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool ColorEmoji { get; set; }

    public FlatButton(string text, FlatButtonKind kind = FlatButtonKind.Normal)
    {
        _kind = kind;
        // Двойная буферизация убирает мерцание при смене цвета и активности
        // (кнопки страниц, вкладки, наведение).
        DoubleBuffered = true;
        Text = text;
        UseVisualStyleBackColor = false;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        FlatAppearance.MouseOverBackColor = Color.Transparent;
        FlatAppearance.MouseDownBackColor = Color.Transparent;
        TabStop = true;
        UseMnemonic = false;
        Margin = new Padding(0);
        Font = kind is FlatButtonKind.Accent or FlatButtonKind.Danger ? Theme.ButtonBold : Theme.Button;

        switch (kind)
        {
            case FlatButtonKind.Accent:
                BaseColor = Theme.Accent;
                HoverColor = Theme.AccentHi;
                ForeColor = Theme.Ink;
                break;
            case FlatButtonKind.Danger:
                BaseColor = Theme.Danger;
                HoverColor = Theme.DangerHi;
                ForeColor = Color.White;
                break;
            case FlatButtonKind.Group:
                BaseColor = Theme.Head;
                HoverColor = Theme.Panel;
                ForeColor = Theme.Text;
                Font = new Font("Segoe UI", 10f, FontStyle.Bold, GraphicsUnit.Point);
                TextAlign = ContentAlignment.MiddleLeft;
                Padding = new Padding(10, 7, 10, 7);
                AutoSize = false;
                Height = 38;
                Cursor = Cursors.Hand;
                break;
            case FlatButtonKind.Small:
                BaseColor = Theme.Btn;
                HoverColor = Theme.BtnHi;
                ForeColor = Theme.Text;
                Font = new Font("Segoe UI", 8f, FontStyle.Regular, GraphicsUnit.Point);
                Padding = new Padding(5, 3, 5, 3);
                break;
            case FlatButtonKind.Page:
                BaseColor = Theme.Btn;
                HoverColor = Theme.BtnHi;
                ForeColor = Theme.Text;
                Padding = new Padding(0);
                break;
            case FlatButtonKind.Item:
                BaseColor = Theme.Field;
                HoverColor = Theme.CardHi;
                ForeColor = Theme.Text;
                Font = Theme.Mono;
                TextAlign = ContentAlignment.MiddleLeft;
                Padding = new Padding(7, 3, 7, 3);
                AutoSize = false;
                Height = 27;
                Cursor = Cursors.Hand;
                break;
            case FlatButtonKind.Tab:
                BaseColor = Theme.Head;
                HoverColor = Theme.CardHi;
                ForeColor = Theme.Sub;
                Font = new Font("Segoe UI", 10f, FontStyle.Regular, GraphicsUnit.Point);
                TextAlign = ContentAlignment.MiddleCenter;
                Padding = new Padding(18, 8, 18, 8);
                Cursor = Cursors.Hand;
                break;
            case FlatButtonKind.Emoji:
                // Клетка выбора эмодзи: тёмная плитка, цветной значок рисуется
                // растром, при наведении подсвечивается фон.
                BaseColor = Theme.Field;
                HoverColor = Theme.CardHi;
                ForeColor = Theme.Text;
                Padding = new Padding(0);
                break;
            default:
                BaseColor = Theme.Btn;
                HoverColor = Theme.BtnHi;
                ForeColor = Theme.Text;
                break;
        }

        BackColor = BaseColor;
        if (kind is not (FlatButtonKind.Group or FlatButtonKind.Page or FlatButtonKind.Item))
        {
            Padding = new Padding(11, 5, 11, 5);
        }
        AutoSize = kind != FlatButtonKind.Group;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        MinimumSize = new Size(0, kind == FlatButtonKind.Group ? 38 : 30);
        Cursor = Cursors.Hand;
        ApplyState();
    }

    /// <summary>Переключает вид кнопки группы: выбранная группа подсвечивается.</summary>
    public void SetGroupActive(bool active)
    {
        if (_activeGroup == active)
        {
            return;
        }
        _activeGroup = active;
        ApplyState();
    }

    /// <summary>Переключает активное состояние вкладки или кнопки страницы.</summary>
    public void SetActive(bool active)
    {
        if (_activeGroup == active)
        {
            return;
        }
        _activeGroup = active;
        ApplyState();
    }

    /// <summary>Меняет подпись кнопки без потери оформления.</summary>
    public void SetText(string text)
    {
        if (Text != text)
        {
            Text = text;
        }
    }

    /// <summary>Переключает вид строки имени карты: выбранное имя подсвечивается.</summary>
    public void SetSelected(bool selected)
    {
        _activeGroup = selected;
        ApplyState();
    }

    private void ApplyState()
    {
        if (!Enabled)
        {
            BackColor = Theme.Off;
            ForeColor = Theme.Sub;
            Cursor = Cursors.Default;
            return;
        }

        if (_kind == FlatButtonKind.Group)
        {
            if (_hovered && !_activeGroup)
            {
                BackColor = Theme.Panel;
            }
            else
            {
                BackColor = _activeGroup ? Theme.CardHi : Theme.Head;
            }
            ForeColor = _activeGroup ? Theme.Accent : Theme.Text;
            Font = _activeGroup
                ? new Font("Segoe UI", 10f, FontStyle.Bold, GraphicsUnit.Point)
                : new Font("Segoe UI", 10f, FontStyle.Regular, GraphicsUnit.Point);
            Cursor = Cursors.Hand;
            return;
        }

        if (_kind == FlatButtonKind.Item)
        {
            BackColor = _hovered ? HoverColor : BaseColor;
            ForeColor = _activeGroup ? Theme.Accent : Theme.Text;
            Font = _activeGroup ? Theme.MonoBold : Theme.Mono;
            Cursor = Cursors.Hand;
            return;
        }

        if (_kind == FlatButtonKind.Page)
        {
            BackColor = _activeGroup ? Theme.Accent : (_hovered ? HoverColor : BaseColor);
            ForeColor = _activeGroup ? Theme.Ink : Theme.Text;
            Font = _activeGroup ? Theme.ButtonBold : Theme.Button;
            Cursor = Cursors.Hand;
            return;
        }

        if (_kind == FlatButtonKind.Tab)
        {
            BackColor = _activeGroup ? Theme.Panel : (_hovered ? HoverColor : BaseColor);
            ForeColor = _activeGroup ? Theme.Accent : (_hovered ? Theme.Text : Theme.Sub);
            Cursor = Cursors.Hand;
            return;
        }

        if (_kind == FlatButtonKind.Emoji)
        {
            BackColor = _hovered ? HoverColor : BaseColor;
            ForeColor = Theme.Text;
            Cursor = Cursors.Hand;
            return;
        }

        BackColor = _hovered ? HoverColor : BaseColor;
        ForeColor = _kind switch
        {
            FlatButtonKind.Accent => Theme.Ink,
            FlatButtonKind.Danger => Color.White,
            _ => Theme.Text,
        };
        Cursor = Cursors.Hand;
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hovered = true;
        ApplyState();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hovered = false;
        ApplyState();
        base.OnMouseLeave(e);
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        ApplyState();
    }

    protected override void OnPaint(PaintEventArgs pevent)
    {
        // Собственная отрисовка нужна, чтобы отключённая кнопка гарантированно
        // получала тёмный фон и приглушённый текст на всех версиях Windows.
        pevent.Graphics.Clear(BackColor);
        // У активной вкладки снизу рисуем акцентную полосу, чтобы выбор читался
        // не только цветом текста.
        if (_kind == FlatButtonKind.Tab && _activeGroup && Enabled)
        {
            using var line = new SolidBrush(Theme.Accent);
            pevent.Graphics.FillRectangle(line, 0, Height - 3, Width, 3);
        }
        // У выбранной группы слева рисуем акцентную полосу, как у выбранной строки списка.
        if (_kind == FlatButtonKind.Group && _activeGroup && Enabled)
        {
            using var accent = new SolidBrush(Theme.Accent);
            pevent.Graphics.FillRectangle(accent, 0, 0, 4, Height);
        }
        // Стрелки страниц рисуем векторно: так они не зависят от шрифта и
        // не превращаются в многоточие при узкой кнопке.
        if (_kind == FlatButtonKind.Page && (Text == "←" || Text == "→" || Text == "‹" || Text == "›"))
        {
            pevent.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float cx = Width / 2f;
            float cy = Height / 2f;
            bool left = Text is "←" or "‹";
            float dx = 4.5f;
            float dy = 5.5f;
            using var pen = new Pen(ForeColor, 1.9f);
            if (left)
            {
                pevent.Graphics.DrawLines(pen, new[]
                {
                    new PointF(cx + dx / 2f, cy - dy), new PointF(cx - dx / 2f, cy), new PointF(cx + dx / 2f, cy + dy),
                });
            }
            else
            {
                pevent.Graphics.DrawLines(pen, new[]
                {
                    new PointF(cx - dx / 2f, cy - dy), new PointF(cx + dx / 2f, cy), new PointF(cx - dx / 2f, cy + dy),
                });
            }
            return;
        }
        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;
        if (_kind is FlatButtonKind.Page)
        {
            // Номер страницы всегда рисуется целиком по центру: прежний вариант
            // с EndEllipsis и боковым отступом превращал "1" в "1...".
            flags |= TextFormatFlags.HorizontalCenter;
        }
        else if (_kind == FlatButtonKind.Tab)
        {
            flags |= TextFormatFlags.HorizontalCenter;
        }
        else if (_kind is FlatButtonKind.Group or FlatButtonKind.Item)
        {
            flags |= TextFormatFlags.Left | TextFormatFlags.EndEllipsis;
        }
        else
        {
            flags |= TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis;
        }
        var rect = ClientRectangle;
        if (_kind is not (FlatButtonKind.Page or FlatButtonKind.Tab))
        {
            rect.X += Padding.Left;
            rect.Width = Math.Max(0, rect.Width - Padding.Horizontal);
            rect.Y += Padding.Top;
            rect.Height = Math.Max(0, rect.Height - Padding.Vertical);
        }
        // GDI-текст (TextRenderer) с ClearType - чёткий, без "зернистости" GDI+.
        // Кнопка группы с эмодзи рисуется по кускам: обычный текст прежним шрифтом,
        // эмодзи - шрифтом Segoe UI Emoji, иначе GDI показывал бы квадратики.
        if ((_kind == FlatButtonKind.Group || ColorEmoji) && EmojiText.ContainsEmoji(Text))
        {
            bool centered = _kind != FlatButtonKind.Group && _kind != FlatButtonKind.Item;
            EmojiText.Draw(pevent.Graphics, Text, Font, rect, ForeColor, ellipsis: true, center: centered);
            return;
        }
        TextRenderer.DrawText(pevent.Graphics, Text, Font, rect, ForeColor, flags);
    }
}

/// <summary>
/// Декоративная градиентная полоса под шапкой и над строкой состояния.
/// Повторяет фирменный переход "тёмный - голубой - зелёный - голубой - тёмный".
/// </summary>
public sealed class GradientStrip : Control
{
    public GradientStrip(int height = 3)
    {
        Height = height;
        Dock = DockStyle.Top;
        DoubleBuffered = true;
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
        TabStop = false;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        int width = Math.Max(2, Width);
        var stops = new (float Position, Color Color)[]
        {
            (0.0f, Theme.Head), (0.22f, Theme.Accent), (0.50f, Theme.Ok),
            (0.78f, Theme.Accent), (1.0f, Theme.Head),
        };
        using var brush = new SolidBrush(Theme.Head);
        e.Graphics.FillRectangle(brush, ClientRectangle);
        for (int index = 0; index < width; index++)
        {
            float position = width <= 1 ? 0f : index / (float)(width - 1);
            Color color = stops[^1].Color;
            for (int part = 0; part < stops.Length - 1; part++)
            {
                if (position >= stops[part].Position && position <= stops[part + 1].Position)
                {
                    float span = stops[part + 1].Position - stops[part].Position;
                    float k = span > 0 ? (position - stops[part].Position) / span : 0f;
                    color = Theme.Mix(stops[part].Color, stops[part + 1].Color, k);
                    break;
                }
            }
            using var pen = new Pen(color, 1f);
            e.Graphics.DrawLine(pen, index, 0, index, Height);
        }
    }
}

/// <summary>Полоса-разделитель с тонкой линией цвета рамки.</summary>
public sealed class Separator : Control
{
    public Separator()
    {
        Height = 1;
        Dock = DockStyle.Top;
        BackColor = Theme.Line;
        TabStop = false;
    }
}

/// <summary>Скруглённая область-подложка для меток режима и состояния.</summary>
public static class DrawHelper
{
    public static GraphicsPath RoundedRect(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        float d = Math.Min(radius * 2, Math.Min(rect.Width, rect.Height));
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
