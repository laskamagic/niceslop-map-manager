using System.Globalization;

namespace NiceSlop.UI;

/// <summary>
/// RichEdit для ввода имени группы: нативный редактор по-прежнему отвечает за
/// ввод, каретку, выделение, буфер обмена и любые Unicode/ZWJ-последовательности,
/// но поверх его монохромных глифов эмодзи рисуются цветные растры Segoe UI Emoji.
/// Иначе вставленный из палитры эмодзи выглядел бы бесцветным контуром.
/// </summary>
internal sealed class EmojiRichTextBox : RichTextBox
{
    private const int WmPaint = 0x000F;
    private const int WmPrint = 0x0317;
    private const int WmPrintClient = 0x0318;
    private bool _overlaying;

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg == WmPaint)
        {
            PaintColorEmoji(IntPtr.Zero);
        }
        else if ((m.Msg == WmPrint || m.Msg == WmPrintClient) && m.WParam != IntPtr.Zero)
        {
            // DrawToBitmap и печать приходят через WM_PRINT/WM_PRINTCLIENT, а не WM_PAINT.
            PaintColorEmoji(m.WParam);
        }
    }

    // Штатный метод RichTextBox сам вызывает EM_POSFROMCHAR и учитывает прокрутку.
    private int PositionOfChar(int index)
    {
        try
        {
            return GetPositionFromCharIndex(index).X;
        }
        catch (ArgumentOutOfRangeException)
        {
            return -1;
        }
    }

    private void PaintColorEmoji(IntPtr hdc)
    {
        if (_overlaying || IsDisposed || String.IsNullOrEmpty(Text))
        {
            return;
        }
        _overlaying = true;
        try
        {
            using var graphics = hdc != IntPtr.Zero ? Graphics.FromHdc(hdc) : Graphics.FromHwnd(Handle);
            var previousMode = graphics.InterpolationMode;
            var previousOffset = graphics.PixelOffsetMode;
            graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
            graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
            try
            {
                var enumerator = StringInfo.GetTextElementEnumerator(Text);
                while (enumerator.MoveNext())
                {
                    string element = enumerator.GetTextElement();
                    if (!EmojiText.IsEmojiElement(element))
                    {
                        continue;
                    }
                    int start = enumerator.ElementIndex;
                    int end = start + element.Length;
                    int xStart = PositionOfChar(start);
                    if (xStart < 0)
                    {
                        continue;
                    }
                    int xEnd = end <= TextLength ? PositionOfChar(end) : xStart;
                    int nativeSpan = Math.Max(0, xEnd - xStart);
                    Bitmap? colored = EmojiText.GetColoredBitmap(graphics, element, Font);
                    if (colored is null)
                    {
                        continue;
                    }
                    // Нативная ячейка RichEdit под монохромный глиф уже цветного
                    // растра (14 px против 20 px). Вписываем цветной значок в эту
                    // ячейку, иначе соседние эмодзи перекрывали бы друг друга.
                    int width = nativeSpan > 0 ? nativeSpan : colored.Width;
                    int left = xStart;
                    int right = left + width;
                    if (right <= 0 || left >= ClientSize.Width)
                    {
                        continue;
                    }
                    int visibleLeft = Math.Max(0, left);
                    int visibleRight = Math.Min(ClientSize.Width, right);
                    if (visibleRight <= visibleLeft)
                    {
                        continue;
                    }
                    bool selected = SelectionLength > 0 && start < SelectionStart + SelectionLength && end > SelectionStart;
                    Color back = selected ? (Focused ? SystemColors.Highlight : Theme.CardHi) : BackColor;
                    using (var brush = new SolidBrush(back))
                    {
                        graphics.FillRectangle(brush, visibleLeft, 0, visibleRight - visibleLeft, ClientSize.Height);
                    }
                    int targetWidth = Math.Min(colored.Width, width);
                    int targetHeight = Math.Max(1, (int)Math.Round(colored.Height * (targetWidth / (double)colored.Width)));
                    int drawX = left + (width - targetWidth) / 2;
                    int drawY = Math.Max(0, (ClientSize.Height - targetHeight) / 2);
                    if (targetWidth == colored.Width && targetHeight == colored.Height)
                    {
                        graphics.DrawImageUnscaled(colored, drawX, drawY);
                    }
                    else
                    {
                        graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                        graphics.DrawImage(colored, new Rectangle(drawX, drawY, targetWidth, targetHeight));
                    }
                }
            }
            finally
            {
                graphics.InterpolationMode = previousMode;
                graphics.PixelOffsetMode = previousOffset;
            }
        }
        catch (Exception)
        {
            // Ошибка цветной подложки не должна ломать ввод: остаётся нативный монохромный глиф.
        }
        finally
        {
            _overlaying = false;
        }
    }
}
