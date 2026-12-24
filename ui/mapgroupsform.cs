using NiceSlop.Core;

namespace NiceSlop.UI;

/// <summary>
/// Диалог «Группы карты»: позволяет отметить, в какие пользовательские
/// группы входит выбранная карта, и создать новую группу прямо здесь.
/// </summary>
public sealed class MapGroupsForm : Form
{
    private readonly MainForm _main;
    private readonly string _pid;
    private readonly string _mapTitle;
    private readonly FlowLayoutPanel _options;
    private readonly DarkScrollPanel _optionsHost;
    private readonly FlatButton _newButton;
    private readonly List<(GroupModel Group, CheckBox Box)> _checks = new();
    internal string MapTitle => _mapTitle;

    public MapGroupsForm(MainForm main, string pid)
    {
        _main = main;
        _pid = pid;
        _mapTitle = main.MapDisplayTitle(pid);

        Text = main.Tr("map_groups_title", ("title", _mapTitle));
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(470, 410);
        MinimumSize = new Size(420, 320);
        Icon = main.AppIcon;
        Theme.EnableDarkTitleBar(this);

        var hint = Theme.WrappedLabel(main.Tr("map_groups_hint"), 430, true, Theme.Bg, 9f);
        hint.Location = new Point(16, 14);
        hint.Width = 430;
        hint.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        hint.Height = Theme.TextHeight(hint, 430);

        _options = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Theme.Head,
            Padding = new Padding(10, 8, 10, 8),
            Margin = new Padding(0),
        };
        _options.Resize += (_, _) => ResizeCheckBoxes();
        _optionsHost = new DarkScrollPanel(_options)
        {
            Location = new Point(16, 72),
            Size = new Size(438, 260),
            Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
            BackColor = Theme.Head,
        };

        var footer = new Panel
        {
            Location = new Point(0, 346),
            Size = new Size(470, 56),
            Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
            BackColor = Theme.Bg,
        };
        _newButton = new FlatButton(main.Tr("map_groups_new_btn"))
        {
            Location = new Point(16, 10),
            Size = new Size(130, 34),
        };
        _newButton.Click += (_, _) => NewGroup();
        var closeButton = new FlatButton(main.Tr("close"))
        {
            Location = new Point(354, 10),
            Size = new Size(100, 34),
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
        };
        closeButton.Click += (_, _) => Close();
        var saveButton = new FlatButton(main.Tr("map_groups_save"), FlatButtonKind.Accent)
        {
            Location = new Point(256, 10),
            Size = new Size(90, 34),
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
        };
        saveButton.Click += (_, _) => SaveSelection();
        footer.Controls.AddRange(new Control[] { _newButton, closeButton, saveButton });
        footer.Resize += (_, _) =>
        {
            closeButton.Left = Math.Max(0, footer.ClientSize.Width - closeButton.Width - 16);
            saveButton.Left = Math.Max(0, closeButton.Left - saveButton.Width - 8);
        };

        Controls.AddRange(new Control[] { hint, _optionsHost, footer });
        CancelButton = closeButton;
        AcceptButton = saveButton;
        ReloadGroups();
    }

    /// <summary>Перечитывает группы из модели и заново строит список флажков.</summary>
    private void ReloadGroups()
    {
        _options.SuspendLayout();
        foreach (Control control in _options.Controls.Cast<Control>().ToList())
        {
            _options.Controls.Remove(control);
            control.Dispose();
        }
        _checks.Clear();

        if (_main.CustomGroups.Count == 0)
        {
            var empty = Theme.WrappedLabel(_main.Tr("map_groups_none"), 390, true, Theme.Head, 9f);
            empty.Margin = new Padding(0, 8, 0, 8);
            _options.Controls.Add(empty);
        }
        else
        {
            foreach (var group in _main.CustomGroups)
            {
                var box = Theme.CheckBox(group.Name, group.Maps.Contains(_pid), Theme.Head);
                box.Margin = new Padding(0, 3, 0, 3);
                box.Tag = group;
                _checks.Add((group, box));
                _options.Controls.Add(box);
            }
        }
        _options.ResumeLayout();
        _newButton.Enabled = _main.CustomGroups.Count < Groups.MaxGroups;
        _optionsHost.RefreshLayout();
        ResizeCheckBoxes();
    }

    /// <summary>Растягивает флажки на ширину прокручиваемой области.</summary>
    private void ResizeCheckBoxes()
    {
        // Событие изменения размера может прийти во время создания панели
        // прокрутки, когда поле _optionsHost ещё не присвоено.
        if (_optionsHost is null || _optionsHost.IsDisposed || _options.IsDisposed)
        {
            return;
        }
        int width = Math.Max(160, _options.ClientSize.Width - _options.Padding.Horizontal - 22);
        foreach (var (_, box) in _checks)
        {
            if (box.IsDisposed)
            {
                continue;
            }
            box.MaximumSize = new Size(width, 0);
        }
        _optionsHost.RefreshLayout();
    }

    private void NewGroup()
    {
        var created = _main.CreateCustomGroup(false);
        if (created is not null)
        {
            ReloadGroups();
        }
    }

    private void SaveSelection()
    {
        var selected = _checks.Where(item => item.Box.Checked).Select(item => item.Group.Id).ToList();
        _main.SetMapGroupsFor(_pid, selected);
        _main.SetStatus(_main.Tr("map_groups_saved", ("name", _mapTitle)));
        Close();
    }
}
