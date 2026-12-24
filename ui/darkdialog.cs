namespace NiceSlop.UI;

/// <summary>
/// Собственный тёмный диалог подтверждения/предупреждения. Заменяет системный
/// MessageBox, у которого заголовок и фон не следуют тёмной теме приложения.
/// Поддерживает те же наборы кнопок, что и MessageBoxButtons, и возвращает DialogResult.
/// </summary>
internal sealed class DarkDialog : Form
{
    private DialogResult _result = DialogResult.Cancel;

    private DarkDialog(MainForm? main, string text, string title, MessageBoxButtons buttons,
        MessageBoxIcon icon, MessageBoxDefaultButton defaultButton)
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
        var badgeLabel = new Label
        {
            Text = glyph,
            AutoSize = false,
            Size = new Size(30, 30),
            TextAlign = ContentAlignment.MiddleCenter,
            BackColor = badge,
            ForeColor = Theme.Ink,
            Font = new Font("Segoe UI", 13f, FontStyle.Bold, GraphicsUnit.Point),
            Location = new Point(22, 24),
            UseMnemonic = false,
        };

        const int textWidth = 460;
        var messageFont = new Font("Segoe UI", 9.5f, FontStyle.Regular, GraphicsUnit.Point);
        var measured = TextRenderer.MeasureText(text.Length == 0 ? " " : text, messageFont,
            new Size(textWidth, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPadding |
                                              TextFormatFlags.TextBoxControl);
        int textHeight = Math.Max(24, measured.Height + 6);
        var message = new Label
        {
            Text = text,
            AutoSize = false,
            Location = new Point(66, 24),
            Size = new Size(textWidth, textHeight),
            ForeColor = Theme.Text,
            BackColor = Theme.Bg,
            Font = messageFont,
            UseMnemonic = false,
        };

        int width = 66 + textWidth + 24;
        int height = 24 + Math.Max(30, textHeight) + 58;
        ClientSize = new Size(width, height);
        Controls.Add(badgeLabel);
        Controls.Add(message);

        // Набор кнопок и их результаты; порядок слева направо как в Windows.
        var specs = new List<(string Text, DialogResult Result, bool Accent, bool IsCancel)>();
        switch (buttons)
        {
            case MessageBoxButtons.OK:
                specs.Add((T("dialog_ok", "OK"), DialogResult.OK, true, false));
                break;
            case MessageBoxButtons.OKCancel:
                specs.Add((T("dialog_ok", "OK"), DialogResult.OK, true, false));
                specs.Add((T("dialog_cancel", "Отмена"), DialogResult.Cancel, false, true));
                break;
            case MessageBoxButtons.YesNo:
                specs.Add((T("dialog_yes", "Да"), DialogResult.Yes, true, false));
                specs.Add((T("dialog_no", "Нет"), DialogResult.No, false, true));
                break;
            case MessageBoxButtons.YesNoCancel:
                specs.Add((T("dialog_yes", "Да"), DialogResult.Yes, true, false));
                specs.Add((T("dialog_no", "Нет"), DialogResult.No, false, false));
                specs.Add((T("dialog_cancel", "Отмена"), DialogResult.Cancel, false, true));
                break;
            case MessageBoxButtons.RetryCancel:
                specs.Add((T("dialog_retry", "Повторить"), DialogResult.Retry, true, false));
                specs.Add((T("dialog_cancel", "Отмена"), DialogResult.Cancel, false, true));
                break;
            default:
                specs.Add((T("dialog_ok", "OK"), DialogResult.OK, true, false));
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
        int left = width - 24 - totalWidth;
        int top = height - 24 - buttonHeight;
        for (int index = 0; index < specs.Count; index++)
        {
            var spec = specs[index];
            var button = buttonsList[index];
            button.Location = new Point(left, top);
            left += button.Width + gap;
            button.Click += (_, _) =>
            {
                _result = spec.Result;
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
        // это «Нет», чтобы случайный Enter не удалил данные.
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

    private static bool labelsContainNo(List<(string Text, DialogResult Result, bool Accent, bool IsCancel)> specs, int index)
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
}
