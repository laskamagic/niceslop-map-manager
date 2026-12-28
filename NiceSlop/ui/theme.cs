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
    public static readonly Color Bg = Hex("#142230");
    public static readonly Color Head = Hex("#171a21");
    public static readonly Color Panel = Hex("#2a475e");
    public static readonly Color Card = Hex("#20364b");
    public static readonly Color CardHi = Hex("#294760");
    public static readonly Color Line = Hex("#355771");
    public static readonly Color Field = Hex("#142535");
    public static readonly Color Btn = Hex("#355e7c");
    public static readonly Color BtnHi = Hex("#4d83a6");
    public static readonly Color Accent = Hex("#66c0f4");
    public static readonly Color AccentHi = Hex("#8fd3ff");
    public static readonly Color Text = Hex("#d3e0ea");
    public static readonly Color Sub = Hex("#93a4b2");
    public static readonly Color Ok = Hex("#a4d007");
    public static readonly Color Upd = Hex("#e9a63a");
    public static readonly Color Miss = Hex("#738393");
    public static readonly Color Danger = Hex("#c0392b");
    public static readonly Color DangerHi = Hex("#df5b4f");
    public static readonly Color Ink = Hex("#0b1622");
    public static readonly Color Off = Hex("#243447");
    public static readonly Color Zm = Hex("#e0574a");
    public static readonly Color Orange = Hex("#f08a32");
    public static readonly Color GameCs2 = Hex("#66c0f4");
    public static readonly Color GameCsgo = Hex("#f2c94c");
    public static readonly Color GameCss = Hex("#7bd88f");
    public static readonly Color Sel = Hex("#1d3e55");
    public static readonly Color Shadow = Hex("#0f1b27");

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
    public static void EnableDarkTitleBar(Form form)
    {
        void Apply()
        {
            try
            {
                var handle = form.IsHandleCreated ? form.Handle : IntPtr.Zero;
                if (handle == IntPtr.Zero)
                {
                    return;
                }
                int enabled = 1;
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
        form.HandleCreated += (_, _) => Apply();
        form.Shown += (_, _) => Apply();
        if (form.IsHandleCreated)
        {
            Apply();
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
