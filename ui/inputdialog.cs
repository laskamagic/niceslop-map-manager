using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace NiceSlop.UI;

/// <summary>
/// Небольшое модальное окно ввода строки для пользовательских групп карт.
/// Поле построено на RichEdit: оно принимает суррогатные пары и ZWJ-эмодзи,
/// а счётчик считает видимые символы Unicode, а не UTF-16-кодовые единицы.
/// </summary>
public static class InputDialog
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref NativeRect rect);

    // EM_SETRECTNP задаёт область форматирования RichEdit: так текст и каретка
    // центрируются по вертикали, а слева появляется нормальный внутренний отступ.
    private const int EmSetRectNp = 0x00B4;

    private static void CenterRichEditText(RichTextBox box)
    {
        if (!box.IsHandleCreated || box.ClientSize.Width <= 24 || box.ClientSize.Height <= 4)
        {
            return;
        }
        const int insetX = 10;
        int textHeight = Math.Max(12, TextRenderer.MeasureText("Ао", box.Font).Height);
        int top = Math.Max(1, (box.ClientSize.Height - textHeight) / 2);
        var rect = new NativeRect
        {
            Left = insetX,
            Top = top,
            Right = Math.Max(insetX + 10, box.ClientSize.Width - insetX),
            Bottom = Math.Min(box.ClientSize.Height, top + textHeight + 3),
        };
        SendMessage(box.Handle, EmSetRectNp, IntPtr.Zero, ref rect);
        box.Invalidate();
    }

    /// <summary>Запрашивает строку у пользователя. Возвращает null, если ввод отменён.</summary>
    public static string? Prompt(IWin32Window owner, string title, string prompt, string initial,
        string okText = "OK", string cancelText = "Отмена", int maxLength = 0, string counterTemplate = "")
    {
        const int clientWidth = 440;
        const int pad = 18;
        const int fieldsWidth = clientWidth - pad * 2;
        using var form = new Form
        {
            Text = title,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            BackColor = Theme.Bg,
            ForeColor = Theme.Text,
            ClientSize = new Size(clientWidth, 180),
            Font = Theme.Body,
            AutoScaleMode = AutoScaleMode.Dpi,
        };
        Theme.EnableDarkTitleBar(form);

        var measured = TextRenderer.MeasureText(prompt, Theme.Body, new Size(fieldsWidth, int.MaxValue),
            TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.TextBoxControl);
        int labelHeight = Math.Max(22, measured.Height + 2);
        var label = new Label
        {
            Text = prompt,
            AutoSize = false,
            Location = new Point(pad, 15),
            Size = new Size(fieldsWidth, labelHeight),
            ForeColor = Theme.Text,
            BackColor = Theme.Bg,
            Font = Theme.Body,
            UseMnemonic = false,
        };

        // Richtext сохраняет эмодзи как суррогатные пары и умеет ZWJ-последовательности.
        int boxY = label.Bottom + 7;
        var boxHost = new Panel
        {
            Location = new Point(pad, boxY),
            Size = new Size(fieldsWidth, 32),
            BackColor = Theme.BtnHi,
            Padding = new Padding(1),
        };
        var box = new RichTextBox
        {
            Text = initial,
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            BackColor = Theme.Field,
            ForeColor = Theme.Text,
            Font = new Font("Segoe UI", 10.5f, FontStyle.Regular, GraphicsUnit.Point),
            // RichEdit с явной областью форматирования: одна строка по центру по вертикали.
            Multiline = true,
            DetectUrls = false,
            WordWrap = false,
            ScrollBars = RichTextBoxScrollBars.None,
            AcceptsTab = false,
            MaxLength = maxLength > 0 ? maxLength * 24 + 32 : int.MaxValue,
            ShortcutsEnabled = true,
            Margin = new Padding(0),
        };
        box.HandleCreated += (_, _) => CenterRichEditText(box);
        box.Resize += (_, _) => CenterRichEditText(box);
        boxHost.Controls.Add(box);
        box.GotFocus += (_, _) => boxHost.BackColor = Theme.Accent;
        box.LostFocus += (_, _) => boxHost.BackColor = Theme.BtnHi;
        box.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                form.DialogResult = DialogResult.OK;
                form.Close();
            }
            else if (e.KeyCode == Keys.Escape)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                form.DialogResult = DialogResult.Cancel;
                form.Close();
            }
        };

        Label? counter = null;
        if (maxLength > 0 && counterTemplate.Length > 0)
        {
            counter = new Label
            {
                AutoSize = false,
                Location = new Point(pad, boxHost.Bottom + 6),
                Size = new Size(fieldsWidth, 18),
                BackColor = Theme.Bg,
                ForeColor = Theme.Sub,
                Font = new Font("Segoe UI", 8.5f, FontStyle.Regular, GraphicsUnit.Point),
                UseMnemonic = false,
            };
            void UpdateCounter()
            {
                int used = Core.Groups.DisplayLength(box.Text);
                int left = Math.Max(0, maxLength - used);
                counter.Text = counterTemplate.Replace("{left}", left.ToString()).Replace("{max}", maxLength.ToString());
                counter.ForeColor = left == 0 ? Theme.Upd : Theme.Sub;
            }
            box.TextChanged += (_, _) => UpdateCounter();
            UpdateCounter();
            form.Controls.Add(counter);
        }

        int buttonsY = (counter is not null ? counter.Bottom : boxHost.Bottom) + 16;
        const int buttonWidth = 104;
        const int buttonHeight = 32;
        const int gap = 10;
        int okLeft = (clientWidth - (buttonWidth * 2 + gap)) / 2;
        var ok = new FlatButton(okText, FlatButtonKind.Accent)
        {
            Location = new Point(okLeft, buttonsY),
            Size = new Size(buttonWidth, buttonHeight),
            MinimumSize = Size.Empty,
            AutoSize = false,
            Padding = new Padding(0),
            TextAlign = ContentAlignment.MiddleCenter,
            DialogResult = DialogResult.OK,
        };
        var cancel = new FlatButton(cancelText)
        {
            Location = new Point(okLeft + buttonWidth + gap, buttonsY),
            Size = new Size(buttonWidth, buttonHeight),
            MinimumSize = Size.Empty,
            AutoSize = false,
            Padding = new Padding(0),
            TextAlign = ContentAlignment.MiddleCenter,
            DialogResult = DialogResult.Cancel,
        };
        // Небольшая скруглённая рамка поля ввода без светлой системной окантовки.
        boxHost.Paint += (_, e) =>
        {
            using var pen = new Pen(boxHost.BackColor, 1f);
            e.Graphics.DrawRectangle(pen, 0, 0, boxHost.Width - 1, boxHost.Height - 1);
        };

        form.ClientSize = new Size(clientWidth, buttonsY + buttonHeight + 18);
        form.Controls.AddRange(new Control[] { label, boxHost, ok, cancel });
        form.AcceptButton = ok;
        form.CancelButton = cancel;
        form.Shown += (_, _) =>
        {
            box.Focus();
            box.SelectAll();
            CenterRichEditText(box);
        };

        return form.ShowDialog(owner) == DialogResult.OK ? box.Text : null;
    }
}
