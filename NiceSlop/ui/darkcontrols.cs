using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using NiceSlop.Core;

namespace NiceSlop.UI;

/// <summary>
/// Тёмный флажок собственной отрисовки: читаемая рамка, тёмная заливка и
/// голубая галочка. Системный FlatStyle.Flat на тёмной теме рисовал серый
/// квадрат, который сливался с фоном секции.
/// </summary>
public sealed class DarkCheckBox : CheckBox
{
    private bool _hovered;

    public DarkCheckBox(string text, bool value, Color background)
    {
        Text = text;
        Checked = value;
        AutoSize = true;
        BackColor = background;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        FlatStyle = FlatStyle.Flat;
        Cursor = Cursors.Hand;
        UseMnemonic = false;
        Margin = new Padding(0);
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                 ControlStyles.SupportsTransparentBackColor, true);
    }

    /// <summary>Размер флажка: квадрат 16 px, зазор и текст, при нехватке ширины текст переносится.</summary>
    public override Size GetPreferredSize(Size proposedSize)
    {
        int limit = proposedSize.Width > 0 && proposedSize.Width < 10000 ? proposedSize.Width : int.MaxValue;
        if (MaximumSize.Width > 0)
        {
            limit = Math.Min(limit, MaximumSize.Width);
        }
        int textLimit = limit == int.MaxValue ? int.MaxValue : Math.Max(40, limit - 26);
        var measured = TextRenderer.MeasureText(string.IsNullOrEmpty(Text) ? " " : Text, Font,
            new Size(textLimit, int.MaxValue),
            TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl);
        int width = 26 + (limit == int.MaxValue ? measured.Width : Math.Min(measured.Width, textLimit));
        return new Size(Math.Max(24, width + 2), Math.Max(22, measured.Height + 6));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        const int box = 16;
        int top = Math.Max(1, (Height - box) / 2);
        var boxRect = new Rectangle(1, top, box, box);
        using (var fill = new SolidBrush(Theme.Field))
        {
            g.FillRectangle(fill, boxRect);
        }
        Color border = !Enabled ? Theme.Miss : (Focused || _hovered ? Theme.AccentHi : Theme.BtnHi);
        using (var pen = new Pen(border, Focused ? 1.6f : 1.2f))
        {
            g.DrawRectangle(pen, boxRect.X, boxRect.Y, boxRect.Width - 1, boxRect.Height - 1);
        }
        if (Checked)
        {
            using var check = new Pen(Enabled ? Theme.Accent : Theme.Miss, 2.1f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round,
            };
            g.DrawLines(check, new[]
            {
                new PointF(boxRect.X + 3.6f, boxRect.Y + 8.2f),
                new PointF(boxRect.X + 6.8f, boxRect.Y + 11.6f),
                new PointF(boxRect.X + 12.6f, boxRect.Y + 4.6f),
            });
        }
        var textRect = new Rectangle(24, 0, Math.Max(10, Width - 24), Height);
        TextRenderer.DrawText(g, Text, Font, textRect, Enabled ? Theme.Text : Theme.Miss,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak |
            TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.TextBoxControl);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _hovered = true;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hovered = false;
        Invalidate();
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        Invalidate();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        Invalidate();
    }
}

/// <summary>
/// Многостроный тёмный список строк (пути к папке 730) с собственной полосой
/// прокрутки. Умеет выбор мышью и клавиатурой, наведение и прокрутку колесом.
/// </summary>
public sealed class DarkListBox : Control
{
    private readonly List<string> _items = new();
    private readonly DarkScrollBar _bar;
    private int _selectedIndex = -1;
    private int _hover = -1;
    private int _scrollRow;
    public const int RowHeight = 26;

    public event EventHandler? SelectedIndexChanged;

    public IReadOnlyList<string> Items => _items;
    public int SelectedIndex => _selectedIndex;
    public int ScrollOffset => _scrollRow;
    public string SelectedItem => _selectedIndex >= 0 && _selectedIndex < _items.Count ? _items[_selectedIndex] : "";

    public DarkListBox()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        BackColor = Theme.Field;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        TabStop = true;
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.List;
        _bar = new DarkScrollBar { Visible = false };
        _bar.ScrollRequested += value =>
        {
            _scrollRow = value;
            UpdateBar();
            Invalidate();
        };
        Controls.Add(_bar);
        _bar.MouseWheel += (_, e) => ScrollByWheel(e.Delta);
        MouseWheel += (_, e) => ScrollByWheel(e.Delta);
    }

    private int VisibleRows => Math.Max(1, ClientSize.Height / RowHeight);
    private int MaxScroll => Math.Max(0, _items.Count - VisibleRows);

    /// <summary>Заменяет содержимое и выбранную строку, не поднимая лишних событий.</summary>
    public void SetItems(IEnumerable<string> items, int selectedIndex)
    {
        _items.Clear();
        _items.AddRange(items);
        _selectedIndex = Math.Clamp(selectedIndex, -1, _items.Count - 1);
        _hover = -1;
        _scrollRow = 0;
        EnsureSelectedVisible();
        UpdateBar();
        Invalidate();
    }

    /// <summary>Программно выбирает строку; SelectedIndexChanged при этом не вызывается.</summary>
    public void SetSelectedIndex(int index)
    {
        _selectedIndex = Math.Clamp(index, -1, _items.Count - 1);
        EnsureSelectedVisible();
        UpdateBar();
        Invalidate();
    }

    private void UpdateBar()
    {
        _bar.Bounds = new Rectangle(Math.Max(0, Width - 14), 1, 14, Math.Max(1, Height - 2));
        _bar.Visible = _items.Count > VisibleRows;
        _bar.SetMetrics(_items.Count, VisibleRows, _scrollRow);
    }

    private void EnsureSelectedVisible()
    {
        if (_selectedIndex >= 0)
        {
            if (_selectedIndex < _scrollRow)
            {
                _scrollRow = _selectedIndex;
            }
            else if (_selectedIndex >= _scrollRow + VisibleRows)
            {
                _scrollRow = _selectedIndex - VisibleRows + 1;
            }
        }
        _scrollRow = Math.Clamp(_scrollRow, 0, MaxScroll);
    }

    private void ScrollBy(int rows)
    {
        int next = Math.Clamp(_scrollRow + rows, 0, MaxScroll);
        if (next == _scrollRow)
        {
            return;
        }
        _scrollRow = next;
        UpdateBar();
        Invalidate();
    }

    /// <summary>Прокручивает список колесом мыши на нужное число строк.</summary>
    public void ScrollByWheel(int delta)
    {
        if (delta == 0)
        {
            return;
        }
        int rows = Math.Max(1, Math.Abs(delta) / 120);
        ScrollBy(-Math.Sign(delta) * rows);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (_bar is not null)
        {
            _scrollRow = Math.Clamp(_scrollRow, 0, MaxScroll);
            UpdateBar();
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        UpdateBar();
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        Invalidate();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Field);
        int textRight = Width - (_bar.Visible ? 16 : 2);
        for (int row = 0; row < VisibleRows; row++)
        {
            int index = row + _scrollRow;
            if (index >= _items.Count)
            {
                break;
            }
            int y = row * RowHeight;
            bool selected = index == _selectedIndex;
            bool hovered = index == _hover;
            if (selected || hovered)
            {
                using var back = new SolidBrush(selected ? Theme.CardHi : Theme.Card);
                g.FillRectangle(back, 1, y + 1, Math.Max(0, textRight - 1), RowHeight - 2);
            }
            if (selected)
            {
                using var marker = new SolidBrush(Theme.Accent);
                g.FillRectangle(marker, 1, y + 1, 3, RowHeight - 2);
            }
            TextRenderer.DrawText(g, _items[index], Font,
                new Rectangle(10, y, Math.Max(10, textRight - 12), RowHeight), selected ? Theme.Accent : Theme.Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis |
                TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        }
        using var border = new Pen(Focused ? Theme.Accent : Theme.Panel, Focused ? 1.5f : 1f);
        g.SmoothingMode = SmoothingMode.None;
        g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
    }

    private int IndexAt(Point point)
    {
        if (_bar.Visible && point.X >= Width - 14)
        {
            return -1;
        }
        int index = point.Y / RowHeight + _scrollRow;
        return index >= 0 && index < _items.Count ? index : -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int hover = IndexAt(e.Location);
        if (hover != _hover)
        {
            _hover = hover;
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover != -1)
        {
            _hover = -1;
            Invalidate();
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left)
        {
            return;
        }
        Focus();
        int index = IndexAt(e.Location);
        if (index >= 0 && index != _selectedIndex)
        {
            _selectedIndex = index;
            EnsureSelectedVisible();
            UpdateBar();
            Invalidate();
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override bool IsInputKey(Keys keyData)
    {
        return keyData is Keys.Up or Keys.Down or Keys.Home or Keys.End or Keys.Enter or Keys.Space ||
               base.IsInputKey(keyData);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_items.Count == 0)
        {
            return;
        }
        int next = _selectedIndex;
        switch (e.KeyCode)
        {
            case Keys.Up:
                next = Math.Max(0, _selectedIndex - 1);
                break;
            case Keys.Down:
                next = Math.Min(_items.Count - 1, _selectedIndex + 1);
                break;
            case Keys.Home:
                next = 0;
                break;
            case Keys.End:
                next = _items.Count - 1;
                break;
            case Keys.PageUp:
                next = Math.Max(0, _selectedIndex - VisibleRows);
                break;
            case Keys.PageDown:
                next = Math.Min(_items.Count - 1, _selectedIndex + VisibleRows);
                break;
            default:
                return;
        }
        if (next != _selectedIndex)
        {
            _selectedIndex = next;
            EnsureSelectedVisible();
            UpdateBar();
            Invalidate();
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        }
        e.Handled = true;
    }
}

/// <summary>
/// Тёмный журнал с цветными строками: ошибки красные, предупреждения
/// оранжевые, обычные события светлые. Использует RichTextBox без системной
/// рамки и собственную тёмную полосу прокрутки.
/// </summary>
internal sealed class LegacyRichLogView : Control
{
    private const int EmGetLineCount = 0x00BA;
    private const int EmGetFirstVisibleLine = 0x00CE;
    private const int EmLineScroll = 0x00B6;
    private readonly RichTextBox _rich;
    private readonly DarkScrollBar _bar;
    private bool _inLayout;

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    public LegacyRichLogView(Font font)
    {
        BackColor = Theme.Field;
        DoubleBuffered = true;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        _rich = new RichTextBox
        {
            Multiline = true,
            ReadOnly = true,
            BorderStyle = BorderStyle.None,
            BackColor = Theme.Field,
            ForeColor = Theme.Text,
            Font = font,
            WordWrap = true,
            ScrollBars = RichTextBoxScrollBars.None,
            DetectUrls = false,
            TabStop = false,
            ShortcutsEnabled = true,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        _bar = new DarkScrollBar { Visible = false };
        _bar.ScrollRequested += value => ScrollToLine(value);
        _bar.MouseWheel += OnWheel;
        _rich.MouseWheel += OnWheel;
        _rich.KeyUp += (_, _) => SyncFromText();
        _rich.KeyDown += (_, _) =>
        {
            try
            {
                BeginInvoke(new Action(SyncFromText));
            }
            catch
            {
                // Окно уже закрывается: синхронизация прокрутки не нужна.
            }
        };
        _rich.Resize += (_, _) => { if (!_inLayout) { UpdateLayout(); SyncFromText(); } };
        Resize += (_, _) => UpdateLayout();
        Controls.Add(_rich);
        Controls.Add(_bar);
    }

    /// <summary>Цвет строки журнала по уровню события.</summary>
    public static Color ColorFor(LogLevel level) => level switch
    {
        LogLevel.Error => Theme.Zm,
        LogLevel.Warn => Theme.Upd,
        _ => Theme.Text,
    };

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        UpdateLayout();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var border = new Pen(Theme.Panel, 1f);
        e.Graphics.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
    }

    private int LineCount
    {
        get
        {
            EnsureHandle();
            return Math.Max(1, (int)SendMessage(_rich.Handle, EmGetLineCount, IntPtr.Zero, IntPtr.Zero));
        }
    }

    private int VisibleLines
    {
        get
        {
            int lineHeight = Math.Max(8, _rich.Font.Height + 1);
            return Math.Max(1, _rich.ClientSize.Height / lineHeight);
        }
    }

    private int MaxTop => Math.Max(0, LineCount - VisibleLines);

    private void EnsureHandle()
    {
        if (!_rich.IsHandleCreated)
        {
            _ = _rich.Handle;
        }
    }

    private void UpdateLayout()
    {
        if (_inLayout || IsDisposed)
        {
            return;
        }
        _inLayout = true;
        try
        {
            const int border = 1;
            const int barWidth = 14;
            int textLeft = border + 6;
            int textTop = border + 2;
            int textWidth = Math.Max(20, Width - textLeft - barWidth - border - 4);
            int textHeight = Math.Max(10, Height - textTop * 2);
            _rich.Bounds = new Rectangle(textLeft, textTop, textWidth, textHeight);
            _bar.Bounds = new Rectangle(Math.Max(0, Width - barWidth - border), border, barWidth,
                Math.Max(1, Height - border * 2));
        }
        finally
        {
            _inLayout = false;
        }
    }

    private void ScrollToLine(int line)
    {
        EnsureHandle();
        int target = Math.Clamp(line, 0, MaxTop);
        int current = (int)SendMessage(_rich.Handle, EmGetFirstVisibleLine, IntPtr.Zero, IntPtr.Zero);
        int delta = target - current;
        if (delta != 0)
        {
            SendMessage(_rich.Handle, EmLineScroll, IntPtr.Zero, new IntPtr(delta));
        }
        _bar.SetMetrics(LineCount, VisibleLines, target);
    }

    private void SyncFromText()
    {
        if (IsDisposed || _rich.IsDisposed || !_rich.IsHandleCreated)
        {
            return;
        }
        int top = (int)SendMessage(_rich.Handle, EmGetFirstVisibleLine, IntPtr.Zero, IntPtr.Zero);
        _bar.SetMetrics(LineCount, VisibleLines, top);
    }

    private void OnWheel(object? sender, MouseEventArgs e)
    {
        if (e is HandledMouseEventArgs handled)
        {
            handled.Handled = true;
        }
        int lines = Math.Max(1, VisibleLines / 3);
        EnsureHandle();
        int current = (int)SendMessage(_rich.Handle, EmGetFirstVisibleLine, IntPtr.Zero, IntPtr.Zero);
        ScrollToLine(current - Math.Sign(e.Delta) * lines);
    }

    public void ScrollToTop()
    {
        UpdateLayout();
        ScrollToLine(0);
    }

    public void ScrollToEnd()
    {
        UpdateLayout();
        EnsureHandle();
        ScrollToLine(MaxTop);
    }

    /// <summary>
    /// Заполняет журнал историей одним RTF-документом. Раньше каждая из тысяч
    /// строк вставлялась отдельным AppendText с выбором цвета: RichEdit
    /// перестраивал документ на каждой строке, и окно открывалось секундами.
    /// </summary>
    public void SetEntries(IEnumerable<LogEntry> entries)
    {
        var list = entries as IList<LogEntry> ?? entries.ToList();
        _rich.SuspendLayout();
        try
        {
            if (list.Count == 0)
            {
                _rich.Clear();
            }
            else
            {
                _rich.Rtf = BuildRtf(list, _rich.Font);
            }
        }
        catch (ArgumentException)
        {
            // Непредвиденный символ в RTF: используем прежний построчный путь,
            // чтобы журнал всё равно открылся.
            _rich.Clear();
            bool first = true;
            foreach (var entry in list)
            {
                AppendColored(entry, first);
                first = false;
            }
        }
        finally
        {
            _rich.ResumeLayout();
        }
        _rich.SelectionStart = 0;
        _rich.SelectionLength = 0;
        ScrollToEnd();
    }

    /// <summary>Собирает RTF с тремя цветами уровней и экранированием Unicode.</summary>
    internal static string BuildRtf(IList<LogEntry> entries, Font font)
    {
        var sb = new System.Text.StringBuilder(Math.Max(256, entries.Count * 96));
        sb.Append(@"{\rtf1\ansi\ansicpg1252\deff0{\fonttbl{\f0\fnil\fcharset0 Consolas;}}");
        sb.Append(@"{\colortbl ;\red224\green87\blue74;\red233\green166\blue58;\red211\green224\blue234;}");
        int halfPoints = Math.Max(8, (int)Math.Round(font.SizeInPoints * 2f, MidpointRounding.AwayFromZero));
        sb.Append(@"\viewkind4\uc1\pard\f0\fs").Append(halfPoints.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(' ');
        for (int index = 0; index < entries.Count; index++)
        {
            if (index > 0)
            {
                sb.Append(@"\par ");
            }
            int color = entries[index].Level switch
            {
                LogLevel.Error => 1,
                LogLevel.Warn => 2,
                _ => 3,
            };
            sb.Append(@"\cf").Append(color.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(' ');
            AppendRtfEscaped(sb, entries[index].Text ?? "");
        }
        sb.Append('}');
        return sb.ToString();
    }

    // Управляющие символы RTF, фигурные скобки и не-ASCII кодовые единицы UTF-16.
    private static void AppendRtfEscaped(System.Text.StringBuilder sb, string text)
    {
        for (int index = 0; index < text.Length; index++)
        {
            char ch = text[index];
            if (ch == '\r')
            {
                if (index + 1 < text.Length && text[index + 1] == '\n')
                {
                    index++;
                }
                sb.Append(@"\par ");
                continue;
            }
            if (ch == '\n')
            {
                sb.Append(@"\par ");
                continue;
            }
            if (ch == '\t')
            {
                sb.Append(@"\tab ");
                continue;
            }
            if (ch is '\\' or '{' or '}')
            {
                sb.Append('\\').Append(ch);
                continue;
            }
            if (ch < 0x20)
            {
                continue;
            }
            if (ch <= 0x7e)
            {
                sb.Append(ch);
                continue;
            }
            sb.Append(@"\u").Append(((short)ch).ToString(System.Globalization.CultureInfo.InvariantCulture)).Append('?');
        }
    }

    /// <summary>Добавляет строку журнала заданного уровня и прокручивает к ней.</summary>
    public void Append(LogEntry entry)
    {
        AppendColored(entry, _rich.TextLength == 0);
        ScrollToEnd();
    }

    /// <summary>Дописывает цветную строку в конец RichTextBox.</summary>
    private void AppendColored(LogEntry entry, bool first)
    {
        _rich.SelectionStart = _rich.TextLength;
        _rich.SelectionLength = 0;
        _rich.SelectionColor = ColorFor(entry.Level);
        _rich.AppendText((first ? "" : Environment.NewLine) + entry.Text);
        _rich.SelectionColor = Theme.Text;
    }
}

/// <summary>
/// Быстрый виртуальный журнал: хранит строки в списке и рисует только видимые.
/// Прежний RichEdit при открытии разбирал сотни килобайт RTF на UI-потоке и
/// заметно подвешивал окно; здесь SetEntries только копирует строки и считает
/// их высоты, а OnPaint рисует 20-40 видимых строк. Цвета уровней прежние:
/// ошибки красные, предупреждения оранжевые, обычные события светлые.
/// </summary>
public sealed class DarkLogView : Control
{
    private const int Border = 1;
    private const int TextLeft = 7;
    private const int TextTop = 3;
    private const int BarWidth = 14;

    private readonly Font _font;
    private readonly List<LogEntry> _entries = new();
    private readonly List<int> _heights = new();
    private readonly List<int> _tops = new() { 0 };
    private readonly DarkScrollBar _bar;
    private readonly int _lineHeight;
    private readonly double _averageCharWidth;
    private int _layoutWidth = -1;
    private int _scroll;
    private bool _pendingEnd = true;

    /// <summary>Сколько строк сейчас хранит журнал (для проверок и доступности).</summary>
    public int EntryCount => _entries.Count;
    public int ScrollOffset => _scroll;

    private static TextFormatFlags TextFlags =>
        TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding |
        TextFormatFlags.TextBoxControl | TextFormatFlags.Left | TextFormatFlags.Top;

    public DarkLogView(Font font)
    {
        _font = font ?? throw new ArgumentNullException(nameof(font));
        _lineHeight = Math.Max(8, _font.Height + 1);
        // Consolas - моноширинный шрифт журнала. Средняя ширина цифры позволяет
        // за O(1) отличить короткую строку от длинной, не вызывая GDI MeasureText
        // для каждой из тысяч строк при открытии окна.
        _averageCharWidth = Math.Max(1.0, TextRenderer.MeasureText("0000000000", _font,
            new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine |
                                                   TextFormatFlags.NoPrefix).Width / 10.0);
        BackColor = Theme.Field;
        DoubleBuffered = true;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        _bar = new DarkScrollBar { Visible = false };
        _bar.ScrollRequested += value =>
        {
            int next = Math.Clamp(value, 0, MaxScroll);
            if (next != _scroll)
            {
                _scroll = next;
                Invalidate();
            }
            if (_bar.Visible)
            {
                _bar.SetMetrics(TotalHeight, ViewportHeight, _scroll);
            }
        };
        _bar.MouseWheel += (_, e) => HandleWheel(e);
        Controls.Add(_bar);
    }

    /// <summary>Цвет строки журнала по уровню события.</summary>
    public static Color ColorFor(LogLevel level) => level switch
    {
        LogLevel.Error => Theme.Zm,
        LogLevel.Warn => Theme.Upd,
        _ => Theme.Text,
    };

    private int ViewportHeight => Math.Max(1, ClientSize.Height - TextTop * 2);
    private int TextWidth => Math.Max(40, ClientSize.Width - TextLeft - BarWidth - Border - 4);
    private int TotalHeight => _tops.Count > 0 ? _tops[^1] : 0;
    private int MaxScroll => Math.Max(0, TotalHeight - ViewportHeight);
    // До реальной раскладки ширина контрола равна нулю (например, в конструкторе
    // окна журнала). Измерять переносы строк в такой ширине бессмысленно и очень
    // долго: тысячи строк получают ложное число переносов. Ждём настоящий размер.
    private bool CanLayout => ClientSize.Width >= 160 && ClientSize.Height > 0;

    private int MeasureHeight(string? text)
    {
        string value = string.IsNullOrEmpty(text) ? " " : text;
        // Быстрый путь: строка гарантированно помещается в одну строку.
        if (value.IndexOf('\n') < 0 && value.IndexOf('\t') < 0 &&
            value.Length * _averageCharWidth + 12 <= TextWidth)
        {
            return _lineHeight;
        }
        var measured = TextRenderer.MeasureText(value, _font, new Size(TextWidth, int.MaxValue), TextFlags);
        return Math.Max(_lineHeight, measured.Height + 1);
    }

    private void RebuildLayout()
    {
        _heights.Clear();
        _tops.Clear();
        _tops.Add(0);
        int y = 0;
        foreach (var entry in _entries)
        {
            int height = MeasureHeight(entry.Text);
            _heights.Add(height);
            y += height;
            _tops.Add(y);
        }
        _layoutWidth = TextWidth;
        if (_pendingEnd)
        {
            _scroll = MaxScroll;
            _pendingEnd = false;
        }
        else
        {
            _scroll = Math.Clamp(_scroll, 0, MaxScroll);
        }
    }

    private bool EnsureLayout()
    {
        if (!CanLayout)
        {
            return false;
        }
        if (_layoutWidth != TextWidth || _heights.Count != _entries.Count)
        {
            RebuildLayout();
        }
        return true;
    }

    private void UpdateBar()
    {
        if (IsDisposed || _bar is null || _bar.IsDisposed)
        {
            return;
        }
        _bar.Bounds = new Rectangle(Math.Max(0, Width - BarWidth - Border), Border, BarWidth,
            Math.Max(1, Height - Border * 2));
        int total = TotalHeight;
        int viewport = Math.Max(1, ClientSize.Height);
        bool needed = total > ViewportHeight;
        if (_bar.Visible != needed)
        {
            _bar.Visible = needed;
        }
        if (needed)
        {
            _bar.SetMetrics(total, viewport, _scroll);
        }
    }

    private void SetScroll(int value)
    {
        int next = Math.Clamp(value, 0, MaxScroll);
        if (next == _scroll)
        {
            return;
        }
        _scroll = next;
        Invalidate();
        if (_bar.Visible)
        {
            _bar.SetMetrics(TotalHeight, Math.Max(1, ClientSize.Height), _scroll);
        }
    }

    private void ScrollBy(int delta) => SetScroll(_scroll + delta);

    /// <summary>Заменяет содержимое журнала. Тяжёлого разбора RTF и перерисовки нет.</summary>
    public void SetEntries(IEnumerable<LogEntry> entries)
    {
        _entries.Clear();
        _entries.AddRange(entries);
        _heights.Clear();
        _tops.Clear();
        _tops.Add(0);
        _layoutWidth = -1;
        _scroll = 0;
        _pendingEnd = true;
        // Раскладка строится только при реальной ширине. При нулевой ширине
        // (конструктор ещё не показанного окна) работа откладывается до показа.
        EnsureLayout();
        UpdateBar();
        Invalidate();
    }

    /// <summary>Добавляет строку в конец; если журнал пролистан вниз, остаётся на последней.</summary>
    public void Append(LogEntry entry)
    {
        if (IsDisposed)
        {
            return;
        }
        bool layoutValid = CanLayout && _layoutWidth == TextWidth && _heights.Count == _entries.Count;
        bool follow = _pendingEnd || (layoutValid && _scroll >= MaxScroll - 1);
        _entries.Add(entry);
        if (layoutValid)
        {
            int height = MeasureHeight(entry.Text);
            _heights.Add(height);
            _tops.Add(_tops[^1] + height);
            if (follow)
            {
                _scroll = MaxScroll;
            }
        }
        else
        {
            // Контрол ещё не получил настоящий размер: откладываем пересчёт
            // высот до первой отрисовки, чтобы не мерить строки в нулевой ширине.
            _heights.Clear();
            _tops.Clear();
            _tops.Add(0);
            _layoutWidth = -1;
            if (follow)
            {
                _pendingEnd = true;
            }
        }
        UpdateBar();
        Invalidate();
    }

    public void ScrollToTop()
    {
        if (EnsureLayout())
        {
            SetScroll(0);
        }
        else
        {
            _pendingEnd = false;
            _scroll = 0;
        }
        UpdateBar();
    }

    public void ScrollToEnd()
    {
        if (EnsureLayout())
        {
            SetScroll(MaxScroll);
        }
        else
        {
            _pendingEnd = true;
        }
        UpdateBar();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (_bar is null || IsDisposed)
        {
            return;
        }
        // Не пересчитываем тысячи строк прямо в обработчике Resize: при создании
        // скрытого окна журнала контрол ещё не имеет финальной ширины. Раскладка
        // будет построена один раз при первой отрисовке в настоящем размере.
        _layoutWidth = -1;
        UpdateBar();
        Invalidate();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        UpdateBar();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.Clear(Theme.Field);
        if (!EnsureLayout())
        {
            return;
        }
        using var border = new Pen(Theme.Panel, 1f);
        g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
        if (_entries.Count == 0)
        {
            return;
        }
        int first = FirstVisibleEntry(_scroll);
        for (int index = first; index < _entries.Count; index++)
        {
            int top = TextTop + _tops[index] - _scroll;
            if (top >= ClientSize.Height)
            {
                break;
            }
            int height = _heights[index];
            if (top + height <= 0)
            {
                continue;
            }
            var rect = new Rectangle(TextLeft, top, TextWidth, height);
            TextRenderer.DrawText(g, _entries[index].Text ?? "", _font, rect,
                ColorFor(_entries[index].Level), TextFlags);
        }
    }

    // Двоичный поиск первой строки, которая пересекает верхнюю границу окна.
    private int FirstVisibleEntry(int offset)
    {
        int low = 0;
        int high = _entries.Count - 1;
        int result = 0;
        while (low <= high)
        {
            int middle = (low + high) / 2;
            if (_tops[middle + 1] > offset)
            {
                result = middle;
                high = middle - 1;
            }
            else
            {
                low = middle + 1;
            }
        }
        return result;
    }

    private void HandleWheel(MouseEventArgs e)
    {
        if (e is HandledMouseEventArgs handled)
        {
            handled.Handled = true;
        }
        int notches = e.Delta == 0 ? 0 : Math.Max(1, Math.Abs(e.Delta) / 120) * Math.Sign(e.Delta);
        ScrollBy(-notches * _lineHeight * 3);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        HandleWheel(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
    }

    protected override bool IsInputKey(Keys keyData)
    {
        return keyData is Keys.Up or Keys.Down or Keys.PageUp or Keys.PageDown or Keys.Home or Keys.End
            || base.IsInputKey(keyData);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        switch (e.KeyCode)
        {
            case Keys.Up:
                ScrollBy(-_lineHeight);
                break;
            case Keys.Down:
                ScrollBy(_lineHeight);
                break;
            case Keys.PageUp:
                ScrollBy(-Math.Max(_lineHeight, ViewportHeight - _lineHeight));
                break;
            case Keys.PageDown:
                ScrollBy(Math.Max(_lineHeight, ViewportHeight - _lineHeight));
                break;
            case Keys.Home:
                SetScroll(0);
                break;
            case Keys.End:
                SetScroll(MaxScroll);
                break;
            default:
                if (e.Control && e.KeyCode == Keys.C)
                {
                    CopyAll();
                    break;
                }
                return;
        }
        e.Handled = true;
        e.SuppressKeyPress = true;
    }

    /// <summary>Копирует весь журнал в буфер обмена: выделять строки мышью больше не нужно.</summary>
    private void CopyAll()
    {
        try
        {
            Clipboard.SetText(string.Join(Environment.NewLine, _entries.Select(entry => entry.Text)));
        }
        catch (Exception)
        {
            // Буфер обмена может быть занят другим приложением - журнал не падает.
        }
    }
}
