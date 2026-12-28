namespace NiceSlop.UI;

/// <summary>Вариант выбора в тёмном диалоге: подпись кнопки и код результата.</summary>
internal readonly record struct DialogChoice(string Text, string Key);

/// <summary>
/// Собственный тёмный диалог подтверждения/предупреждения. Заменяет системный
/// MessageBox, у которого заголовок и фон не следуют тёмной теме приложения.
/// Поддерживает те же наборы кнопок, что и MessageBoxButtons, и возвращает DialogResult.
/// </summary>
internal sealed class DarkDialog : Form
{
    private DialogResult _result = DialogResult.Cancel;
    private string? _chosenKey;

    private DarkDialog(MainForm? main, string text, string title, MessageBoxButtons buttons,
        MessageBoxIcon icon, MessageBoxDefaultButton defaultButton,
        IReadOnlyList<DialogChoice>? choices = null, string? cancelText = null)
    {
        string T(string key, string fallback) => main?.Tr(key) ?? fallback;
        Text = title;
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = main is null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent;
        Icon = main?.AppIcon;
        AutoScaleMode = AutoScaleMode.Dpi;
        Theme.EnableDarkTitleBar(this);

        // Единые внешние поля: слева до значка и справа от текста одинаково.
        const int outerPad = 24;
        const int badgeSize = 32;
        const int iconGap = 12;
        const int maxTextWidth = 460;
        // Отступ от текста до ряда кнопок: кнопки не прилипают к последней строке.
        const int buttonTopGap = 20;

        // Значок рисуем цветной плашкой с символом, чтобы не зависеть от системных иконок.
        string glyph = icon switch
        {
            MessageBoxIcon.Warning => "!",
            MessageBoxIcon.Error => "×",
            MessageBoxIcon.Question => "?",
            _ => "i",
        };
        Color badge = icon switch
        {
            MessageBoxIcon.Warning => Theme.Upd,
            MessageBoxIcon.Error => Theme.Danger,
            MessageBoxIcon.Question => Theme.Accent,
            _ => Theme.Accent,
        };
        var badgeLabel = new DialogGlyphBadge
        {
            Size = new Size(badgeSize, badgeSize),
            Glyph = glyph,
            BadgeColor = badge,
            GlyphColor = icon == MessageBoxIcon.Error ? Color.White : Theme.Ink,
            Location = new Point(outerPad, outerPad),
        };

        var messageFont = new Font("Segoe UI", 9.5f, FontStyle.Regular, GraphicsUnit.Point);
        string safeText = text.Length == 0 ? " " : text;
        // Ширина окна по содержимому: самую длинную строку измеряем без переноса,
        // но длинные абзацы ограничиваем 460 px и переносим по словам.
        int naturalWidth = 0;
        foreach (string rawLine in safeText.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            string line = rawLine.Length == 0 ? " " : rawLine;
            int lineWidth = TextRenderer.MeasureText(line, messageFont, new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;
            naturalWidth = Math.Max(naturalWidth, lineWidth);
        }
        // Небольшой запас по ширине: Label с WordBreak переносит строку чуть
        // раньше, чем измерение SingleLine, и без запаса последнее слово
        // могло оказаться на обрезанной четвёртой строке.
        int textWidth = Math.Clamp(naturalWidth + 20, 28, maxTextWidth);
        var measured = TextRenderer.MeasureText(safeText, messageFont,
            new Size(textWidth, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPadding |
                                              TextFormatFlags.TextBoxControl);
        int textHeight = Math.Max(messageFont.Height + 2, measured.Height + 4);
        int textX = outerPad + badgeSize + iconGap;
        var message = new Label
        {
            Text = text,
            AutoSize = false,
            Location = new Point(textX, outerPad),
            Size = new Size(textWidth, textHeight),
            ForeColor = Theme.Text,
            BackColor = Theme.Bg,
            Font = messageFont,
            UseMnemonic = false,
        };

        Controls.Add(badgeLabel);
        Controls.Add(message);

        // Набор кнопок и их результаты; порядок слева направо как в Windows.
        var specs = new List<(string Text, DialogResult Result, bool Accent, bool IsCancel, string Key)>();
        if (choices is not null)
        {
            for (int index = 0; index < choices.Count; index++)
            {
                specs.Add((choices[index].Text, DialogResult.None, index == 0, false, choices[index].Key));
            }
            specs.Add((cancelText ?? T("dialog_cancel", "Отмена"), DialogResult.Cancel, false, true, ""));
        }
        else switch (buttons)
        {
            case MessageBoxButtons.OK:
                specs.Add((T("dialog_ok", "OK"), DialogResult.OK, true, false, ""));
                break;
            case MessageBoxButtons.OKCancel:
                specs.Add((T("dialog_ok", "OK"), DialogResult.OK, true, false, ""));
                specs.Add((T("dialog_cancel", "Отмена"), DialogResult.Cancel, false, true, ""));
                break;
            case MessageBoxButtons.YesNo:
                specs.Add((T("dialog_yes", "Да"), DialogResult.Yes, true, false, ""));
                specs.Add((T("dialog_no", "Нет"), DialogResult.No, false, true, ""));
                break;
            case MessageBoxButtons.YesNoCancel:
                specs.Add((T("dialog_yes", "Да"), DialogResult.Yes, true, false, ""));
                specs.Add((T("dialog_no", "Нет"), DialogResult.No, false, false, ""));
                specs.Add((T("dialog_cancel", "Отмена"), DialogResult.Cancel, false, true, ""));
                break;
            case MessageBoxButtons.RetryCancel:
                specs.Add((T("dialog_retry", "Повторить"), DialogResult.Retry, true, false, ""));
                specs.Add((T("dialog_cancel", "Отмена"), DialogResult.Cancel, false, true, ""));
                break;
            default:
                specs.Add((T("dialog_ok", "OK"), DialogResult.OK, true, false, ""));
                break;
        }

        int buttonHeight = 34;
        int gap = 8;
        var buttonsList = new List<FlatButton>();
        int totalWidth = 0;
        foreach (var spec in specs)
        {
            var button = new FlatButton(spec.Text, spec.Accent ? FlatButtonKind.Accent : FlatButtonKind.Normal)
            {
                AutoSize = false,
                Height = buttonHeight,
                MinimumSize = Size.Empty,
                TextAlign = ContentAlignment.MiddleCenter,
                DialogResult = spec.Result,
            };
            button.Width = Math.Max(specs.Count == 1 ? 100 : 88, button.PreferredSize.Width + 24);
            buttonsList.Add(button);
            totalWidth += button.Width + gap;
        }
        totalWidth -= gap;
        // Содержимое задаёт ширину, но ряд кнопок тоже должен помещаться целиком.
        int width = Math.Max(textX + textWidth + outerPad, totalWidth + outerPad * 2);
        // Чётность ширины подгоняем под ряд кнопок: тогда (width-totalWidth)/2
        // целое и группа кнопок стоит строго по центру без сдвига на пиксель.
        if (((width - totalWidth) & 1) != 0)
        {
            width++;
        }
        int top = outerPad + textHeight + buttonTopGap;
        int height = top + buttonHeight + outerPad;
        ClientSize = new Size(width, height);
        int left = (width - totalWidth) / 2;
        for (int index = 0; index < specs.Count; index++)
        {
            var spec = specs[index];
            var button = buttonsList[index];
            button.Location = new Point(left, top);
            left += button.Width + gap;
            button.Click += (_, _) =>
            {
                _result = spec.Result;
                _chosenKey = spec.Key;
                Close();
            };
            Controls.Add(button);
            if (spec.IsCancel)
            {
                CancelButton = button;
            }
        }
        // Кнопка по умолчанию: выбранный вариант, если он есть, иначе первая.
        int defaultIndex = defaultButton switch
        {
            MessageBoxDefaultButton.Button2 => Math.Min(1, buttonsList.Count - 1),
            MessageBoxDefaultButton.Button3 => Math.Min(2, buttonsList.Count - 1),
            _ => 0,
        };
        if (labelsContainNo(specs, defaultIndex) && specs.Count >= 2)
        {
            defaultIndex = 1;
        }
        AcceptButton = buttonsList[defaultIndex];
        // Явно ставим фокус на кнопку по умолчанию: для опасных подтверждений
        // это "Нет", чтобы случайный Enter не удалил данные.
        Shown += (_, _) =>
        {
            if (buttonsList.Count > defaultIndex)
            {
                ActiveControl = buttonsList[defaultIndex];
                buttonsList[defaultIndex].Focus();
            }
        };
        KeyPreview = true;
    }

    private static bool labelsContainNo(List<(string Text, DialogResult Result, bool Accent, bool IsCancel, string Key)> specs, int index)
    {
        return index >= 0 && index < specs.Count && specs[index].Result is DialogResult.No or DialogResult.Cancel;
    }

    /// <summary>Показывает тёмный диалог и возвращает выбранный результат.</summary>
    public static DialogResult Show(IWin32Window? owner, string text, string caption,
        MessageBoxButtons buttons = MessageBoxButtons.OK, MessageBoxIcon icon = MessageBoxIcon.None,
        MessageBoxDefaultButton defaultButton = MessageBoxDefaultButton.Button1)
    {
        MainForm? main = owner as MainForm;
        if (main is null && owner is Form form)
        {
            main = form.Owner as MainForm ?? form.Owner?.Owner as MainForm;
        }
        main ??= Application.OpenForms.OfType<MainForm>().FirstOrDefault();
        using var dialog = new DarkDialog(main, text, caption, buttons, icon, defaultButton);
        if (owner is Form ownerForm && !ownerForm.IsDisposed && ownerForm.Visible)
        {
            dialog.ShowDialog(ownerForm);
        }
        else if (owner is not null)
        {
            dialog.ShowDialog(owner);
        }
        else
        {
            dialog.ShowDialog();
        }
        return dialog._result;
    }

    /// <summary>
    /// Показывает тёмный диалог с произвольными кнопками выбора. Возвращает ключ
    /// выбранного варианта или null, если пользователь отменил или закрыл окно.
    /// Первый вариант получает акцентную заливку и фокус по умолчанию.
    /// </summary>
    public static string? ShowChoice(IWin32Window? owner, string text, string caption,
        IReadOnlyList<DialogChoice> choices, string cancelText)
    {
        if (choices.Count == 0)
        {
            return null;
        }
        MainForm? main = owner as MainForm;
        if (main is null && owner is Form form)
        {
            main = form.Owner as MainForm ?? form.Owner?.Owner as MainForm;
        }
        main ??= Application.OpenForms.OfType<MainForm>().FirstOrDefault();
        using var dialog = new DarkDialog(main, text, caption, MessageBoxButtons.OK, MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button1, choices, cancelText);
        if (owner is Form ownerForm && !ownerForm.IsDisposed && ownerForm.Visible)
        {
            dialog.ShowDialog(ownerForm);
        }
        else if (owner is not null)
        {
            dialog.ShowDialog(owner);
        }
        else
        {
            dialog.ShowDialog();
        }
        return dialog._chosenKey;
    }
}

/// <summary>
/// Аккуратный значок диалога: скруглённый квадрат и символ, отцентрированный
/// по измеренным пикселям глифа, а не по общим метрикам строки шрифта.
/// </summary>
internal sealed class DialogGlyphBadge : Control
{
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string Glyph { get; set; } = "";
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Color BadgeColor { get; set; } = Theme.Accent;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Color GlyphColor { get; set; } = Theme.Ink;

    public DialogGlyphBadge()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Theme.Bg;
        Size = new Size(32, 32);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Theme.Bg);
        const float inset = 1.5f;
        var rect = new RectangleF(inset, inset, Width - inset * 2, Height - inset * 2);
        float radius = 8f;
        float d = radius * 2f;
        using var path = new System.Drawing.Drawing2D.GraphicsPath();
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        using var fill = new SolidBrush(BadgeColor);
        g.FillPath(fill, path);

        using var font = new Font("Segoe UI", 16f, FontStyle.Bold, GraphicsUnit.Pixel);
        var flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
        var measured = TextRenderer.MeasureText(g, Glyph, font, Size.Empty, flags);
        // У "!" сверху есть заметный свисающий вынос; сдвигаем на 1 px для оптического центра.
        int nudge = Glyph is "!" ? -1 : 0;
        var target = new Point((Width - measured.Width) / 2, (Height - measured.Height) / 2 + nudge);
        TextRenderer.DrawText(g, Glyph, font, target, GlyphColor, flags);
    }
}
