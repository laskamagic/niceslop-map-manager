using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;

namespace NiceSlop.UI;

/// <summary>
/// Поле поиска в стиле прежнего оформления: тёмная заливка, тонкая рамка
/// цвета панели в покое и яркая голубая рамка при вводе, подсказка внутри поля.
/// Сделано обёрткой над TextBox без системной рамки, чтобы управлять цветом.
/// </summary>
public sealed class SearchBox : Control
{
    private readonly TextBox _inner;
    private bool _focused;
    private string _placeholder = "";

    public new event EventHandler? TextChanged;
    public new event KeyEventHandler? KeyDown;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string PlaceholderText
    {
        get => _placeholder;
        set
        {
            _placeholder = value ?? "";
            Invalidate();
        }
    }

    [AllowNull]
    public override string Text
    {
        get => _inner.Text;
        set => _inner.Text = value ?? "";
    }

    public SearchBox(string text = "", string placeholder = "")
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Field;
        Height = 30;
        _placeholder = placeholder;
        _inner = new TextBox
        {
            AutoSize = false,
            BorderStyle = BorderStyle.None,
            BackColor = Theme.Field,
            ForeColor = Theme.Text,
            Font = new Font("Segoe UI", 10f, FontStyle.Regular, GraphicsUnit.Point),
            Text = text ?? "",
            Margin = new Padding(0),
            Padding = new Padding(0),
            TabStop = true,
            MaxLength = 0,
        };
        _inner.TextChanged += (_, _) =>
        {
            Invalidate();
            TextChanged?.Invoke(this, EventArgs.Empty);
        };
        _inner.KeyDown += (_, e) => KeyDown?.Invoke(this, e);
        _inner.Enter += (_, _) =>
        {
            _focused = true;
            Invalidate();
        };
        _inner.Leave += (_, _) =>
        {
            _focused = false;
            Invalidate();
        };
        Controls.Add(_inner);
    }

    public new bool Focus()
    {
        return _inner.Focus();
    }

    public void SelectAll()
    {
        _inner.SelectAll();
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        if (_inner is not null)
        {
            const int border = 1;
            // Нативную однострочную рамку ставим ровно по высоте текста и центрируем по вертикали:
            // при растянутой AutoSize=false рамке текст и курсор WinForms уезжали к верхнему краю.
            int textHeight = _inner.PreferredHeight;
            if (textHeight <= 0 || textHeight > Height)
            {
                textHeight = Math.Max(10, Height - 6);
            }
            int y = Math.Max(border, (Height - textHeight) / 2);
            const int insetX = 9;
            _inner.Bounds = new Rectangle(insetX, y, Math.Max(10, Width - insetX * 2), textHeight);
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        _inner.Focus();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        using (var back = new SolidBrush(Theme.Field))
        {
            g.FillRectangle(back, ClientRectangle);
        }
        if (_inner.TextLength == 0 && _placeholder.Length > 0)
        {
            var textRect = new Rectangle(1 + 8, 1, Math.Max(10, Width - 18), Height - 2);
            TextRenderer.DrawText(g, _placeholder, _inner.Font, textRect, _focused ? Theme.Sub : Theme.Miss,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis |
                TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        }
        using var pen = new Pen(_focused ? Theme.Accent : Theme.Panel, _focused ? 1.5f : 1f);
        g.SmoothingMode = SmoothingMode.None;
        g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }
}

/// <summary>
/// Коллекция пунктов выпадающего списка. Повторяет привычный интерфейс
/// Add/Clear/IndexOf, но принадлежит нашему тёмному контролу без системных анимаций.
/// </summary>
public sealed class ComboItems
{
    private readonly DarkComboBox _owner;
    private readonly List<string> _items = new();

    internal ComboItems(DarkComboBox owner)
    {
        _owner = owner;
    }

    internal IReadOnlyList<string> Raw => _items;

    public int Count => _items.Count;
    public string this[int index] => _items[index];

    /// <summary>Добавляет пункт в конец списка.</summary>
    public void Add(string item)
    {
        _items.Add(item ?? "");
        _owner.Invalidate();
    }

    /// <summary>Очищает пункты и сбрасывает выбранный индекс без события изменения.</summary>
    public void Clear()
    {
        _items.Clear();
        _owner.ResetSelection();
    }

    /// <summary>Возвращает индекс пункта по тексту или -1.</summary>
    public int IndexOf(string item) => _items.IndexOf(item ?? "");
}

/// <summary>
/// Тёмный выпадающий список собственной отрисовки. В отличие от системного
/// ComboBox не использует светлых элементов и не проигрывает анимацию при
/// открытии: список появляется обычным borderless-окном без эффектов.
/// </summary>
public sealed class DarkComboBox : Control
{
    private readonly ComboItems _items;
    private int _selectedIndex = -1;
    private bool _hovered;
    private bool _open;
    private ComboPopup? _popup;

    public ComboItems Items { get; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            int clamped = _items.Count == 0 ? -1 : Math.Clamp(value, -1, _items.Count - 1);
            if (clamped == _selectedIndex)
            {
                return;
            }
            _selectedIndex = clamped;
            Invalidate();
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public string SelectedItem => _selectedIndex >= 0 && _selectedIndex < _items.Count ? _items[_selectedIndex] : "";
    public event EventHandler? SelectedIndexChanged;

    public DarkComboBox()
    {
        _items = new ComboItems(this);
        Items = _items;
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        BackColor = Theme.Field;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        Height = 30;
        Cursor = Cursors.Hand;
        TabStop = true;
        AccessibleRole = AccessibleRole.ComboBox;
        Margin = new Padding(0);
    }

    internal void ResetSelection()
    {
        _selectedIndex = -1;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.None;
        using (var back = new SolidBrush(Theme.Field))
        {
            g.FillRectangle(back, ClientRectangle);
        }
        Color border = _open || Focused ? Theme.Accent : (_hovered ? Theme.BtnHi : Theme.Panel);
        using (var pen = new Pen(border, 1f))
        {
            g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }
        var textRect = new Rectangle(9, 1, Math.Max(10, Width - 34), Height - 2);
        TextRenderer.DrawText(g, SelectedItem.Length > 0 ? SelectedItem : "", Font, textRect, Theme.Text,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis |
            TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        // Стрелка рисуется двумя линиями, чтобы не зависеть от системного шрифта.
        int cx = Width - 16;
        int cy = Height / 2;
        using var arrow = new Pen(_open || Focused ? Theme.Accent : Theme.Sub, 1.6f);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.DrawLines(arrow, new[] { new Point(cx - 4, cy - 2), new Point(cx, cy + 2), new Point(cx + 4, cy - 2) });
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

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left)
        {
            Focus();
            OpenPopup();
        }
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

    protected override bool IsInputKey(Keys keyData)
    {
        // Escape нужен самому списку только когда он раскрыт. В закрытом состоянии
        // отпускаем его форме: иначе окно с фокусом на выпадающем списке (например,
        // "Настройки") не закрывается по Esc, как остальные окна.
        return (_open && keyData == Keys.Escape) ||
               keyData is Keys.Down or Keys.Up or Keys.Enter or Keys.Space ||
               base.IsInputKey(keyData);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        switch (e.KeyCode)
        {
            case Keys.Space:
            case Keys.Enter:
            case Keys.Down when !_open:
                OpenPopup();
                e.Handled = true;
                break;
            case Keys.Escape when _open:
                ClosePopup();
                e.Handled = true;
                break;
            case Keys.Up when !_open && _items.Count > 0:
                SelectedIndex = Math.Max(0, _selectedIndex - 1);
                e.Handled = true;
                break;
            case Keys.Down when !_open && _items.Count > 0:
                SelectedIndex = Math.Min(_items.Count - 1, _selectedIndex + 1);
                e.Handled = true;
                break;
        }
    }

    /// <summary>Открывает список под контролом; предыдущий открытый список закрывается.</summary>
    public void OpenPopup()
    {
        if (_items.Count == 0 || _popup is not null)
        {
            return;
        }
        var owner = FindForm();
        if (owner is null)
        {
            return;
        }
        _popup = new ComboPopup(_items.Raw, _selectedIndex, Width, Font);
        _popup.ItemChosen += index =>
        {
            ClosePopup();
            SelectedIndex = index;
            Focus();
        };
        _popup.FormClosed += (_, _) =>
        {
            _popup = null;
            _open = false;
            Invalidate();
        };
        _open = true;
        Invalidate();
        var screen = RectangleToScreen(ClientRectangle);
        var area = Screen.FromControl(this).WorkingArea;
        int visible = Math.Min(_items.Count, 10);
        int popupHeight = visible * ComboPopup.ItemHeight + 2;
        int x = Math.Clamp(screen.Left, area.Left, Math.Max(area.Left, area.Right - Width));
        int y = screen.Bottom + 2;
        if (y + popupHeight > area.Bottom)
        {
            y = Math.Max(area.Top, screen.Top - popupHeight - 2);
        }
        _popup.ShowAt(owner, new Point(x, y), visible);
    }

    private void ClosePopup()
    {
        var popup = _popup;
        if (popup is not null && !popup.IsDisposed)
        {
            popup.Close();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            ClosePopup();
        }
        base.Dispose(disposing);
    }
}

/// <summary>
/// Всплывающий список для DarkComboBox. Обычное окно без рамки и без анимации;
/// рисует пункты, подсветку под указателем и собственную тёмную полосу прокрутки.
/// </summary>
internal sealed class ComboPopup : Form
{
    public const int ItemHeight = 30;
    private readonly IReadOnlyList<string> _items;
    private readonly Font _font;
    private readonly DarkScrollBar _bar;
    private int _hover = -1;
    private int _scroll;
    private int _visibleCount;
    public event Action<int>? ItemChosen;

    public ComboPopup(IReadOnlyList<string> items, int selected, int width, Font font)
    {
        _items = items;
        _font = font;
        _hover = selected >= 0 && selected < items.Count ? selected : -1;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Theme.Field;
        DoubleBuffered = true;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Width = Math.Max(120, width);
        _bar = new DarkScrollBar { Visible = false };
        _bar.ScrollRequested += value =>
        {
            _scroll = value;
            Invalidate();
        };
        Controls.Add(_bar);
        _bar.MouseWheel += (_, e) => ScrollBy(-Math.Sign(e.Delta) * 2);
        KeyPreview = true;
        Deactivate += (_, _) => Close();
        MouseWheel += (_, e) => ScrollBy(-Math.Sign(e.Delta) * 2);
    }

    public void ShowAt(Form owner, Point location, int visibleCount)
    {
        _visibleCount = visibleCount;
        Height = visibleCount * ItemHeight + 2;
        Location = location;
        _bar.Bounds = new Rectangle(Width - 14, 1, 14, Height - 2);
        Show(owner);
        Activate();
        BringToFront();
        UpdateBar();
    }

    private int MaxScroll => Math.Max(0, _items.Count - _visibleCount);

    private void UpdateBar()
    {
        _bar.Visible = MaxScroll > 0;
        if (_bar.Visible)
        {
            _bar.SetMetrics(_items.Count, _visibleCount, _scroll);
        }
    }

    private void ScrollBy(int delta)
    {
        int next = Math.Clamp(_scroll + delta, 0, MaxScroll);
        if (next == _scroll)
        {
            return;
        }
        _scroll = next;
        UpdateBar();
        Invalidate();
    }

    private int IndexAt(Point point)
    {
        if (point.X >= Width - 14 && MaxScroll > 0)
        {
            return -1;
        }
        int index = (point.Y - 1) / ItemHeight + _scroll;
        return index >= 0 && index < _items.Count ? index : -1;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        using (var back = new SolidBrush(Theme.Field))
        {
            g.FillRectangle(back, ClientRectangle);
        }
        for (int row = 0; row < _visibleCount; row++)
        {
            int index = row + _scroll;
            if (index >= _items.Count)
            {
                break;
            }
            int y = 1 + row * ItemHeight;
            bool hovered = index == _hover;
            Color background = hovered ? Theme.CardHi : Theme.Field;
            Color foreground = hovered ? Theme.AccentHi : Theme.Text;
            if (hovered)
            {
                using var brush = new SolidBrush(background);
                g.FillRectangle(brush, 1, y, Width - (MaxScroll > 0 ? 15 : 2), ItemHeight);
            }
            TextRenderer.DrawText(g, _items[index], _font,
                new Rectangle(10, y, Width - 24, ItemHeight), foreground,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis |
                TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        }
        using var border = new Pen(Theme.Accent, 1f);
        g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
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
        int index = IndexAt(e.Location);
        if (index >= 0)
        {
            ItemChosen?.Invoke(index);
        }
    }

    protected override bool IsInputKey(Keys keyData)
    {
        return keyData is Keys.Up or Keys.Down or Keys.Enter or Keys.Escape || base.IsInputKey(keyData);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Escape)
        {
            Close();
            return;
        }
        if (e.KeyCode == Keys.Enter && _hover >= 0 && _hover < _items.Count)
        {
            ItemChosen?.Invoke(_hover);
            return;
        }
        if (e.KeyCode is Keys.Up or Keys.Down)
        {
            int next = Math.Clamp(_hover + (e.KeyCode == Keys.Down ? 1 : -1), 0, _items.Count - 1);
            _hover = next;
            if (_hover < _scroll)
            {
                _scroll = _hover;
            }
            else if (_hover >= _scroll + _visibleCount)
            {
                _scroll = _hover - _visibleCount + 1;
            }
            UpdateBar();
            Invalidate();
            e.Handled = true;
        }
    }
}

/// <summary>
/// Тёмная вертикальная полоса прокрутки той же формы, что и в списке карт:
/// тёмный желоб, голубой бегунок, перетаскивание и клик по желобу.
/// Используется панелями прокрутки и читалками текста.
/// </summary>
public sealed class DarkScrollBar : Control
{
    private int _total;
    private int _viewport;
    private int _value;
    private bool _dragging;
    private bool _hovered;
    private float _dragOffset;

    public event Action<int>? ScrollRequested;

    public DarkScrollBar()
    {
        Width = 14;
        DoubleBuffered = true;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Bg;
        TabStop = false;
        Cursor = Cursors.Default;
    }

    public int MaxValue => Math.Max(0, _total - _viewport);

    private float ThumbHeight => Math.Max(30f, _viewport * _viewport / (float)Math.Max(1, _total));

    private float ThumbTop => MaxValue > 0 ? (_viewport - ThumbHeight) * (_value / (float)MaxValue) : 0f;

    /// <summary>Передаёт размеры содержимого и видимой области; значение берётся извне.</summary>
    public void SetMetrics(int total, int viewport, int value)
    {
        _total = Math.Max(0, total);
        _viewport = Math.Max(0, viewport);
        if (!_dragging)
        {
            _value = Math.Clamp(value, 0, MaxValue);
        }
        Invalidate();
    }

    private void RequestValue(int value)
    {
        int next = Math.Clamp(value, 0, MaxValue);
        if (next == _value)
        {
            return;
        }
        _value = next;
        ScrollRequested?.Invoke(_value);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        using (var back = new SolidBrush(Theme.Bg))
        {
            g.FillRectangle(back, ClientRectangle);
        }
        if (MaxValue <= 0)
        {
            return;
        }
        float x = Math.Max(0, (Width - 7) / 2f);
        using var brush = new SolidBrush(_dragging ? Theme.Accent : (_hovered ? Theme.BtnHi : Theme.Btn));
        g.FillRectangle(brush, x, ThumbTop, 7f, ThumbHeight);
    }

    private bool InThumb(int y)
    {
        return MaxValue > 0 && y >= ThumbTop && y <= ThumbTop + ThumbHeight;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragging)
        {
            float range = Math.Max(1f, _viewport - ThumbHeight);
            float top = Math.Clamp(e.Y - _dragOffset, 0f, range);
            RequestValue((int)Math.Round(top / range * MaxValue));
            return;
        }
        bool hovered = MaxValue > 0;
        if (hovered != _hovered)
        {
            _hovered = hovered;
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hovered)
        {
            _hovered = false;
            Invalidate();
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || MaxValue <= 0)
        {
            return;
        }
        if (InThumb(e.Y))
        {
            _dragOffset = e.Y - ThumbTop;
        }
        else
        {
            _dragOffset = ThumbHeight / 2f;
            float range = Math.Max(1f, _viewport - ThumbHeight);
            RequestValue((int)Math.Round((e.Y - _dragOffset) / range * MaxValue));
        }
        _dragging = true;
        Capture = true;
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_dragging)
        {
            _dragging = false;
            Capture = false;
            Invalidate();
        }
    }
}

/// <summary>
/// Панель с собственной тёмной полосой прокрутки. Содержимое - обычно
/// FlowLayoutPanel с AutoSize: панель сама задаёт ему ширину, подставляет
/// высоту и сдвигает по вертикали, а колесо мыши перехватывает у всех детей.
/// </summary>
public sealed class DarkScrollPanel : Panel
{
    public const int BarWidth = 14;
    private readonly Control _content;
    private readonly DarkScrollBar _bar;
    private int _scroll;
    private bool _inLayout;
    private bool _refreshQueued;

    public Control Content => _content;
    public int ViewportWidth => Math.Max(1, ClientSize.Width - BarWidth);
    public int ViewportHeight => Math.Max(1, ClientSize.Height);
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int ScrollPosition
    {
        get => _scroll;
        set
        {
            UpdateLayout();
            _scroll = Math.Clamp(value, 0, MaxScroll);
            _content.Top = -_scroll;
            _bar.SetMetrics(MeasureContentHeight(_content), ViewportHeight, _scroll);
        }
    }

    public DarkScrollPanel(Control content)
    {
        _content = content;
        // Содержимое прокручивается вручную: авторазмер FlowLayoutPanel
        // конфликтовал бы с задаваемой шириной и вызывал бесконечную перестройку.
        _content.AutoSize = false;
        _bar = new DarkScrollBar { Visible = false };
        BackColor = content.BackColor;
        Padding = new Padding(0);
        Margin = new Padding(0);
        Controls.Add(_content);
        Controls.Add(_bar);
        _content.Location = new Point(0, 0);
        _bar.ScrollRequested += value =>
        {
            _scroll = Math.Clamp(value, 0, MaxScroll);
            _content.Top = -_scroll;
        };
        _bar.MouseWheel += OnMouseWheel;
        Resize += (_, _) => UpdateLayout();
        _content.SizeChanged += (_, _) => QueueLayout();
        _content.ControlAdded += (_, e) =>
        {
            if (e.Control is not null)
            {
                AttachWheel(e.Control);
            }
        };
        _content.ControlRemoved += (_, _) => QueueLayout();
        _content.MouseWheel += OnMouseWheel;
        AttachWheel(_content);
    }

    private int MaxScroll
    {
        get
        {
            int contentHeight = MeasureContentHeight(_content);
            return Math.Max(0, contentHeight - ViewportHeight);
        }
    }

    private void QueueLayout()
    {
        if (_refreshQueued || IsDisposed)
        {
            return;
        }
        _refreshQueued = true;
        try
        {
            BeginInvoke(new Action(() =>
            {
                _refreshQueued = false;
                if (!IsDisposed)
                {
                    UpdateLayout();
                }
            }));
        }
        catch
        {
            _refreshQueued = false;
        }
    }

    /// <summary>Применяет новую ширину содержимому и пересчитывает прокрутку.</summary>
    public void RefreshLayout()
    {
        _content.PerformLayout();
        UpdateLayout();
    }

    // При первом показе панель получает настоящие размеры только после
    // создания дескриптора окна: без немедленного пересчёта содержимое
    // оставалось нулевой высоты до первого изменения размера окна.
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        UpdateLayout();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible && !IsDisposed)
        {
            UpdateLayout();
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
            int viewW = ViewportWidth;
            int viewH = ViewportHeight;
            _bar.Bounds = new Rectangle(Math.Max(0, ClientSize.Width - BarWidth), 0, BarWidth, Math.Max(1, ClientSize.Height));
            if (_content.Width != viewW)
            {
                _content.Width = viewW;
            }
            _content.PerformLayout();
            int contentH = MeasureContentHeight(_content);
            if (_content.Height != contentH)
            {
                _content.Height = contentH;
            }
            _content.PerformLayout();
            int max = Math.Max(0, contentH - viewH);
            _scroll = Math.Clamp(_scroll, 0, max);
            _content.Location = new Point(0, -_scroll);
            _bar.Visible = max > 0;
            _bar.SetMetrics(contentH, viewH, _scroll);
        }
        finally
        {
            _inLayout = false;
        }
    }

    /// <summary>Вычисляет высоту содержимого по его дочерним элементам и отступам.</summary>
    internal static int MeasureContentHeight(Control content)
    {
        if (content is FlowLayoutPanel flow)
        {
            int total = flow.Padding.Vertical;
            foreach (Control child in flow.Controls)
            {
                // Считаем все дочерние элементы: у невидимого в тестах окна
                // свойство Visible ложно даже для нормально отображаемых строк.
                total += child.Height + child.Margin.Vertical;
            }
            return Math.Max(1, total);
        }
        return Math.Max(1, Math.Max(content.Height, content.PreferredSize.Height));
    }

    private void OnMouseWheel(object? sender, MouseEventArgs e)
    {
        if (e is HandledMouseEventArgs handled)
        {
            handled.Handled = true;
        }
        ScrollByWheel(e.Delta);
    }

    /// <summary>Прокручивает содержимое колесом мыши на один шаг.</summary>
    public void ScrollByWheel(int delta)
    {
        if (delta == 0)
        {
            return;
        }
        int step = Math.Max(60, ViewportHeight / 4);
        int next = Math.Clamp(_scroll - Math.Sign(delta) * step, 0, MaxScroll);
        if (next == _scroll)
        {
            return;
        }
        _scroll = next;
        _content.Top = -_scroll;
        _bar.SetMetrics(MeasureContentHeight(_content), ViewportHeight, _scroll);
    }

    private void AttachWheel(Control control)
    {
        control.MouseWheel -= OnMouseWheel;
        control.MouseWheel += OnMouseWheel;
        foreach (Control child in control.Controls)
        {
            AttachWheel(child);
        }
    }

    public void ScrollToTop()
    {
        UpdateLayout();
        _scroll = 0;
        _content.Top = 0;
        _bar.SetMetrics(MeasureContentHeight(_content), ViewportHeight, 0);
    }

    public void ScrollToEnd()
    {
        UpdateLayout();
        _scroll = MaxScroll;
        _content.Top = -_scroll;
        _bar.SetMetrics(MeasureContentHeight(_content), ViewportHeight, _scroll);
    }
}

/// <summary>
/// Тёмное поле только для чтения с собственной полосой прокрутки: заменяет
/// стандартные белые полосы справки, журнала и описания веб-каталога.
/// Прокрутка выполняется через EM_LINESCROLL, поэтому нативный скроллбар не нужен.
/// </summary>
public sealed class DarkReader : Control
{
    private const int EmGetLineCount = 0x00BA;
    private const int EmGetFirstVisibleLine = 0x00CE;
    private const int EmLineScroll = 0x00B6;
    private readonly TextBox _text;
    private readonly DarkScrollBar _bar;
    private int _topLine;
    private bool _inLayout;

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    public DarkReader(string text, Font font)
    {
        BackColor = Theme.Field;
        DoubleBuffered = true;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        _text = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            BorderStyle = BorderStyle.None,
            BackColor = Theme.Field,
            ForeColor = Theme.Text,
            Font = font,
            WordWrap = true,
            ScrollBars = ScrollBars.None,
            TabStop = false,
            ShortcutsEnabled = true,
            Text = NormalizeNewlines(text),
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        _bar = new DarkScrollBar { Visible = false };
        _bar.ScrollRequested += value => ScrollToLine(value);
        _bar.MouseWheel += OnWheel;
        _text.MouseWheel += OnWheel;
        _text.KeyUp += (_, _) => SyncFromText();
        _text.KeyDown += (_, _) => BeginInvoke(new Action(SyncFromText));
        _text.Resize += (_, _) => { if (!_inLayout) { UpdateLayout(); SyncFromText(); } };
        Resize += (_, _) => UpdateLayout();
        Controls.Add(_text);
        Controls.Add(_bar);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        UpdateLayout();
        SyncFromText();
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
            EnsureTextHandle();
            return Math.Max(1, (int)SendMessage(_text.Handle, EmGetLineCount, IntPtr.Zero, IntPtr.Zero));
        }
    }

    private int VisibleLines
    {
        get
        {
            int lineHeight = Math.Max(8, _text.Font.Height + 1);
            return Math.Max(1, _text.ClientSize.Height / lineHeight);
        }
    }

    private int MaxTop => Math.Max(0, LineCount - VisibleLines);

    private void EnsureTextHandle()
    {
        if (!_text.IsHandleCreated)
        {
            _ = _text.Handle;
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
            int barWidth = 14;
            int textLeft = border + 4;
            int textTop = border + 1;
            int textWidth = Math.Max(20, Width - textLeft - barWidth - border - 4);
            int textHeight = Math.Max(10, Height - textTop * 2);
            _text.Bounds = new Rectangle(textLeft, textTop, textWidth, textHeight);
            _bar.Bounds = new Rectangle(Math.Max(0, Width - barWidth - border), border, barWidth, Math.Max(1, Height - border * 2));
        }
        finally
        {
            _inLayout = false;
        }
    }

    private void ScrollToLine(int line)
    {
        EnsureTextHandle();
        int max = MaxTop;
        int target = Math.Clamp(line, 0, max);
        int current = (int)SendMessage(_text.Handle, EmGetFirstVisibleLine, IntPtr.Zero, IntPtr.Zero);
        int delta = target - current;
        if (delta != 0)
        {
            SendMessage(_text.Handle, EmLineScroll, IntPtr.Zero, new IntPtr(delta));
        }
        _topLine = target;
        _bar.SetMetrics(LineCount, VisibleLines, target);
    }

    private void SyncFromText()
    {
        if (IsDisposed || _text.IsDisposed || !_text.IsHandleCreated)
        {
            return;
        }
        _topLine = (int)SendMessage(_text.Handle, EmGetFirstVisibleLine, IntPtr.Zero, IntPtr.Zero);
        _bar.SetMetrics(LineCount, VisibleLines, _topLine);
    }

    private void OnWheel(object? sender, MouseEventArgs e)
    {
        if (e is HandledMouseEventArgs handled)
        {
            handled.Handled = true;
        }
        int lines = Math.Max(1, VisibleLines / 3);
        // Текущую позицию читаем у редактора: пользователь мог прокрутить текст клавишами.
        int current = (int)SendMessage(_text.Handle, EmGetFirstVisibleLine, IntPtr.Zero, IntPtr.Zero);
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
        EnsureTextHandle();
        ScrollToLine(MaxTop);
    }

    /// <summary>Добавляет строку в конец текста (для журнала).</summary>
    public void AppendLine(string line)
    {
        if (IsDisposed || _text.IsDisposed)
        {
            return;
        }
        try
        {
            _text.AppendText((_text.TextLength > 0 ? Environment.NewLine : "") + NormalizeNewlines(line));
            ScrollToEnd();
        }
        catch (ObjectDisposedException)
        {
            // Окно уже закрывается: дописывать строку некуда.
        }
    }

    /// <summary>
    /// Приводит переводы строк к CRLF: многострочный TextBox WinForms не
    /// показывает одиночные \n как переносы, из-за чего текст справки
    /// сливался в одну длинную строку.
    /// </summary>
    public static string NormalizeNewlines(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }
        return text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", Environment.NewLine);
    }
}
