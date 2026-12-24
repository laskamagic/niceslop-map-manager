namespace NiceSlop.UI;

/// <summary>
/// Небольшое модальное окно ввода строки: используется для создания и
/// переименования пользовательских групп карт.
/// </summary>
public static class InputDialog
{
    /// <summary>
    /// Запрашивает строку у пользователя. Возвращает null, если ввод отменён.
    /// </summary>
    public static string? Prompt(IWin32Window owner, string title, string prompt, string initial,
        string okText = "OK", string cancelText = "Отмена", int maxLength = 0, string counterTemplate = "")
    {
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
            ClientSize = new Size(440, 176),
            Font = Theme.Body,
            AutoScaleMode = AutoScaleMode.Dpi,
        };
        Theme.EnableDarkTitleBar(form);

        var label = new Label
        {
            Text = prompt,
            AutoSize = false,
            Location = new Point(18, 16),
            Size = new Size(404, 42),
            ForeColor = Theme.Text,
            BackColor = Theme.Bg,
            Font = Theme.Body,
        };
        var box = Theme.TextBox(initial);
        box.Location = new Point(18, 62);
        box.Size = new Size(404, 28);
        box.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        if (maxLength > 0)
        {
            box.MaxLength = maxLength;
            if (box.TextLength > maxLength)
            {
                box.Text = box.Text[..maxLength];
            }
        }
        Label? counter = null;
        if (maxLength > 0 && counterTemplate.Length > 0)
        {
            counter = new Label
            {
                AutoSize = false,
                Location = new Point(18, 94),
                Size = new Size(404, 20),
                BackColor = Theme.Bg,
                ForeColor = Theme.Sub,
                Font = new Font("Segoe UI", 8.5f, FontStyle.Regular, GraphicsUnit.Point),
                UseMnemonic = false,
            };
            void UpdateCounter()
            {
                int left = Math.Max(0, maxLength - box.TextLength);
                counter.Text = counterTemplate.Replace("{left}", left.ToString()).Replace("{max}", maxLength.ToString());
                counter.ForeColor = left == 0 ? Theme.Upd : Theme.Sub;
            }
            box.TextChanged += (_, _) => UpdateCounter();
            UpdateCounter();
            form.Controls.Add(counter);
        }

        var ok = new FlatButton(okText, FlatButtonKind.Accent);
        ok.Location = new Point(248, 126);
        ok.Size = new Size(80, 32);
        ok.DialogResult = DialogResult.OK;

        var cancel = new FlatButton(cancelText);
        cancel.Location = new Point(336, 126);
        cancel.Size = new Size(86, 32);
        cancel.DialogResult = DialogResult.Cancel;

        form.Controls.AddRange(new Control[] { label, box, ok, cancel });
        form.AcceptButton = ok;
        form.CancelButton = cancel;
        form.Shown += (_, _) =>
        {
            box.Focus();
            box.SelectAll();
        };

        return form.ShowDialog(owner) == DialogResult.OK ? box.Text : null;
    }
}
