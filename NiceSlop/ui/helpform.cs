using NiceSlop.Core;
using CoreLib = NiceSlop.Core.Core;

namespace NiceSlop.UI;

/// <summary>
/// Окно справки с тремя вкладками: руководство, "О программе" и лицензия.
/// Вкладки - собственные тёмные кнопки, поэтому в окне нет ни светлой полосы
/// системного TabControl, ни белой рамки. Текст каждой вкладки занимает ровно
/// столько высоты, сколько нужно содержимому, а кнопка документа стоит сразу
/// под ним.
/// </summary>
public sealed class HelpForm : Form
{
    private const int PagePadX = 14;
    private const int PagePadTop = 10;
    private const int PagePadBottom = 8;
    private const int Gap = 8;
    private const int HeaderHeight = 92;

    private readonly MainForm _main;
    private readonly Panel _header;
    private readonly Panel _content;
    private readonly Panel _bottom;
    private readonly FlatButton _closeButton;
    private readonly List<TabDef> _defs = new();
    private readonly Font _readerFont = new("Segoe UI", 10.5f, FontStyle.Regular, GraphicsUnit.Point);
    private int _selected;
    private bool _laidOut;

    /// <summary>Одна вкладка: тёмная кнопка-заголовок, страница и её элементы.</summary>
    private sealed class TabDef
    {
        public string Title = "";
        public FlatButton Button = null!;
        public Panel Page = null!;
        public DarkReader Reader = null!;
        public FlatButton OpenButton = null!;
        public Panel? AboutHeader;
        public string Text = "";
        public int Index;
    }

    public HelpForm(MainForm main)
    {
        _main = main;
        Text = main.Tr("help_title");
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.Manual;
        MinimumSize = new Size(680, 460);
        ClientSize = new Size(860, 680);
        Icon = main.AppIcon;
        Theme.EnableDarkTitleBar(this);

        // Содержимое вкладок: каждая страница - обычная тёмная панель.
        _content = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg };
        _content.Resize += (_, _) => LayoutContent();

        // Тёмная полоса вкладок вместо системного TabControl.
        _header = new Panel { Dock = DockStyle.Top, Height = 46, BackColor = Theme.Head };
        _header.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Line, 1f);
            e.Graphics.DrawLine(pen, 0, _header.Height - 1, _header.Width, _header.Height - 1);
        };

        // Нижняя панель с кнопкой закрытия.
        _bottom = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 58,
            BackColor = Theme.Bg,
            Padding = new Padding(0, 8, 0, 12),
        };
        _closeButton = new FlatButton(main.Tr("close"), FlatButtonKind.Accent)
        {
            Size = new Size(110, 35),
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleCenter,
            Location = new Point((ClientSize.Width - 110) / 2, 11),
        };
        _closeButton.Click += (_, _) => Close();
        _bottom.Controls.Add(_closeButton);
        _bottom.Resize += (_, _) =>
        {
            _closeButton.Left = Math.Max(0, (_bottom.ClientSize.Width - _closeButton.Width) / 2);
        };

        // Вкладка руководства.
        AddTab(main.Tr("help_tab_guide"), main.Tr("help_guide_text"), main.Tr("help_readme_btn"), true,
            () => main.OpenDocFile("readme.md"));

        // Вкладка "О программе": значок, название и версия над текстом.
        var aboutHeader = BuildAboutHeader(main);
        AddTab(main.Tr("help_tab_about"), main.Tr("about_text"), main.Tr("credits_open_btn"), false,
            () => main.OpenDocFile("credits.md"), aboutHeader);

        // Вкладка лицензии.
        AddTab(main.Tr("help_tab_license"), main.Tr("license_text"), main.Tr("license_open_btn"), true,
            () => main.OpenDocFile("license"));

        // Порядок добавления: заполняющая область, нижняя панель, верхняя полоса.
        Controls.Add(_content);
        Controls.Add(_bottom);
        Controls.Add(_header);
        CancelButton = _closeButton;

        SelectTab(0, scrollTop: true);
        FormClosed += (_, _) => main.ForgetWindow("help", this);
    }

    /// <summary>Создаёт тёмную панель-шапку вкладки "О программе".</summary>
    private static Panel BuildAboutHeader(MainForm main)
    {
        var header = new Panel
        {
            Height = HeaderHeight,
            BackColor = Theme.Bg,
            Padding = new Padding(4, 4, 4, 8),
        };
        var iconBox = new PictureBox
        {
            Size = new Size(84, 84),
            Location = new Point(4, 4),
            SizeMode = PictureBoxSizeMode.Zoom,
            BackColor = Theme.Bg,
            Image = main.GetAboutImage(),
        };
        header.Controls.Add(iconBox);
        var brandLabel = new Label
        {
            Text = AppInfo.AppName.ToUpperInvariant(),
            AutoSize = true,
            ForeColor = Theme.Text,
            BackColor = Theme.Bg,
            Font = Theme.Brand,
            Location = new Point(104, 12),
            UseMnemonic = false,
        };
        header.Controls.Add(brandLabel);
        var versionBadge = new Label
        {
            Text = AppInfo.Version,
            AutoSize = true,
            ForeColor = Theme.Ink,
            BackColor = Theme.Accent,
            Font = Theme.Badge,
            Padding = new Padding(7, 3, 7, 3),
            Location = new Point(104, 48),
            UseMnemonic = false,
        };
        header.Controls.Add(versionBadge);
        return header;
    }

    /// <summary>Добавляет вкладку: кнопку в тёмную полосу и страницу с читалкой и кнопкой документа.</summary>
    private void AddTab(string title, string text, string buttonText, bool accent, Action onClick, Panel? aboutHeader = null)
    {
        int index = _defs.Count;
        var page = new Panel { BackColor = Theme.Bg, Visible = false };
        var def = new TabDef { Title = title, Page = page, Index = index, Text = text };
        var normalized = DarkReader.NormalizeNewlines(text);
        def.Reader = new DarkReader(normalized, _readerFont)
        {
            BackColor = Theme.Field,
            ForeColor = Theme.Text,
        };
        page.Controls.Add(def.Reader);
        def.OpenButton = new FlatButton(buttonText, accent ? FlatButtonKind.Accent : FlatButtonKind.Normal)
        {
            AutoSize = true,
        };
        def.OpenButton.Click += (_, _) => onClick();
        page.Controls.Add(def.OpenButton);
        if (aboutHeader is not null)
        {
            def.AboutHeader = aboutHeader;
            page.Controls.Add(aboutHeader);
        }
        def.Button = new FlatButton(title, FlatButtonKind.Tab) { AutoSize = true };
        def.Button.Click += (_, _) => SelectTab(index, scrollTop: false);
        _header.Controls.Add(def.Button);
        _content.Controls.Add(page);
        _defs.Add(def);
    }

    /// <summary>Переключает видимую вкладку и обновляет её тёмную подсветку.</summary>
    private void SelectTab(int index, bool scrollTop)
    {
        if (index < 0 || index >= _defs.Count)
        {
            return;
        }
        _selected = index;
        for (int i = 0; i < _defs.Count; i++)
        {
            bool active = i == index;
            _defs[i].Page.Visible = active;
            _defs[i].Button.SetActive(active);
        }
        LayoutHeader();
        LayoutContent();
        if (scrollTop)
        {
            _defs[index].Reader.ScrollToTop();
        }
    }

    /// <summary>Раскладывает кнопки-вкладки слева направо в тёмной полосе.</summary>
    private void LayoutHeader()
    {
        int x = 6;
        int rowHeight = 0;
        foreach (var def in _defs)
        {
            rowHeight = Math.Max(rowHeight, def.Button.PreferredSize.Height);
        }
        foreach (var def in _defs)
        {
            var size = def.Button.PreferredSize;
            def.Button.Size = size;
            def.Button.Location = new Point(x, Math.Max(0, _header.Height - 1 - size.Height));
            x += size.Width + 2;
        }
        _ = rowHeight;
    }

    /// <summary>
    /// Раскладывает текущую страницу: блок текста получает высоту своего
    /// содержимого (но не больше доступной области), кнопка - сразу под ним.
    /// </summary>
    private void LayoutContent()
    {
        if (_defs.Count == 0 || _content.ClientSize.Width < 40 || _content.ClientSize.Height < 40)
        {
            return;
        }
        var def = _defs[_selected];
        int contentWidth = Math.Max(80, _content.ClientSize.Width);
        int contentHeight = Math.Max(80, _content.ClientSize.Height);
        def.Page.Bounds = new Rectangle(0, 0, contentWidth, contentHeight);
        int width = Math.Max(120, contentWidth - PagePadX * 2);
        int x = PagePadX;
        int y = PagePadTop;
        if (def.AboutHeader is not null)
        {
            def.AboutHeader.Bounds = new Rectangle(x, y, width, HeaderHeight);
            y += HeaderHeight + Gap;
        }
        int buttonHeight = Math.Max(30, def.OpenButton.PreferredSize.Height);
        int maxReaderHeight = contentHeight - y - PagePadBottom - Gap - buttonHeight;
        if (maxReaderHeight < 60)
        {
            maxReaderHeight = Math.Max(40, maxReaderHeight);
        }
        int desired = MeasureTextHeight(def.Text, _readerFont, Math.Max(60, width - 28));
        int readerHeight = Math.Min(maxReaderHeight, Math.Max(44, desired + 12));
        def.Reader.Bounds = new Rectangle(x, y, width, readerHeight);
        def.OpenButton.Location = new Point(x, y + readerHeight + Gap);
        def.OpenButton.Visible = def.OpenButton.Bottom <= contentHeight - 2;
    }

    /// <summary>Измеряет высоту перенесённого текста в пикселях для заданной ширины.</summary>
    private static int MeasureTextHeight(string normalizedText, Font font, int width)
    {
        if (string.IsNullOrEmpty(normalizedText))
        {
            return font.Height + 4;
        }
        var measured = TextRenderer.MeasureText(normalizedText, font, new Size(Math.Max(40, width), int.MaxValue),
            TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.TextBoxControl |
            TextFormatFlags.NoPrefix);
        return Math.Max(font.Height + 4, measured.Height);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        LayoutHeader();
        LayoutContent();
        if (!_laidOut)
        {
            _laidOut = true;
            BeginInvoke(new Action(() =>
            {
                if (IsDisposed)
                {
                    return;
                }
                LayoutHeader();
                LayoutContent();
                foreach (var def in _defs)
                {
                    def.Reader.ScrollToTop();
                }
            }));
        }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (!IsHandleCreated || WindowState == FormWindowState.Minimized)
        {
            return;
        }
        LayoutHeader();
        LayoutContent();
    }
}
