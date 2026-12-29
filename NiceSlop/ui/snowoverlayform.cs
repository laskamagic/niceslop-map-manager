using System.Drawing.Drawing2D;

namespace NiceSlop.UI;

/// <summary>
/// Прозрачное окно со снежинками поверх главного окна. Не принимает фокус и не
/// перехватывает мышь, поэтому интерфейс под ним остаётся полностью рабочим.
/// При показе снежинки распределяются по ширине окна и входят сверху постепенно,
/// с разными задержками, а не появляются все сразу в одном месте.
/// </summary>
public sealed class SnowOverlayForm : Form
{
    private const int WmMouseTransparent = 0x00000020;
    private const int WmNoActivate = 0x08000000;
    private const int WmToolWindow = 0x00000080;
    private const int WmLayered = 0x00080000;
    private const float SpawnWindowSeconds = 8f;

    private sealed class Flake
    {
        public float X;
        public float Y;
        public float Size;
        public float Speed;
        public float Drift;
        public float Sway;
        public float Phase;
        public float Delay;
    }

    private readonly MainForm _owner;
    private readonly System.Windows.Forms.Timer _timer;
    private readonly List<Flake> _flakes = new();
    private readonly Random _random = new();
    private float _time;
    private int _layoutWidth;
    private int _layoutHeight;
    private readonly SolidBrush _snowBrush = new(Color.FromArgb(245, 250, 255));
    private readonly SolidBrush _iceBrush = new(Color.FromArgb(190, 225, 250));
    private readonly SolidBrush _goldBrush = new(Color.FromArgb(255, 220, 130));

    public SnowOverlayForm(MainForm owner)
    {
        _owner = owner;
        Text = "";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.Magenta;
        TransparencyKey = Color.Magenta;
        DoubleBuffered = true;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        _timer = new System.Windows.Forms.Timer { Interval = 33 };
        _timer.Tick += (_, _) => TickSnow();
        Shown += (_, _) =>
        {
            SyncToOwner();
            _layoutWidth = ClientSize.Width;
            _layoutHeight = ClientSize.Height;
            ResetFlakes();
            _timer.Start();
        };
        FormClosed += (_, _) =>
        {
            _timer.Stop();
            _timer.Dispose();
            _snowBrush.Dispose();
            _iceBrush.Dispose();
            _goldBrush.Dispose();
        };
        Resize += (_, _) => ResizeFlakes();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.ExStyle |= WmMouseTransparent | WmNoActivate | WmToolWindow | WmLayered;
            return parameters;
        }
    }

    /// <summary>Совмещает границы снега с клиентской областью главного окна.</summary>
    public void SyncToOwner()
    {
        if (_owner.IsDisposed || !_owner.Visible || _owner.WindowState == FormWindowState.Minimized)
        {
            if (Visible)
            {
                Hide();
            }
            return;
        }
        try
        {
            var bounds = new Rectangle(_owner.PointToScreen(Point.Empty), _owner.ClientSize);
            if (Bounds != bounds)
            {
                Bounds = bounds;
            }
        }
        catch (Exception)
        {
            return;
        }
        if (!Visible)
        {
            Show(_owner);
        }
    }

    private int WantedCount()
    {
        if (ClientSize.Width <= 0 || ClientSize.Height <= 0)
        {
            return 0;
        }
        return Math.Clamp(ClientSize.Width * ClientSize.Height / 22000, 45, 170);
    }

    // При смене размера уже существующие снежинки пересчитываются по ширине,
    // а новые появляются сверху с задержкой, не сбиваясь в левый край.
    private void ResizeFlakes()
    {
        var width = Math.Max(1, ClientSize.Width);
        var height = Math.Max(1, ClientSize.Height);
        if (_layoutWidth <= 0 || _layoutHeight <= 0)
        {
            _layoutWidth = width;
            _layoutHeight = height;
            ResetFlakes();
            return;
        }
        if (width == _layoutWidth && height == _layoutHeight)
        {
            return;
        }
        var scaleX = width / (float)_layoutWidth;
        var scaleY = height / (float)_layoutHeight;
        foreach (var flake in _flakes)
        {
            flake.X = Math.Clamp(flake.X * scaleX, -8f, width + 8f);
            if (flake.Y > height + 8f)
            {
                flake.Y = -8f - (float)(_random.NextDouble() * 40.0);
                flake.X = (float)(_random.NextDouble() * width);
            }
            else
            {
                flake.Y *= scaleY;
            }
        }
        _layoutWidth = width;
        _layoutHeight = height;
        EnsureFlakes();
    }

    private void ResetFlakes()
    {
        _flakes.Clear();
        _layoutWidth = Math.Max(1, ClientSize.Width);
        _layoutHeight = Math.Max(1, ClientSize.Height);
        EnsureFlakes(resetDelays: true);
    }

    private void EnsureFlakes(bool resetDelays = false)
    {
        var wanted = WantedCount();
        if (wanted <= 0)
        {
            return;
        }
        if (resetDelays)
        {
            _flakes.Clear();
        }
        while (_flakes.Count < wanted)
        {
            var index = _flakes.Count;
            var delay = resetDelays
                ? 0.15f + index / (float)wanted * SpawnWindowSeconds + (float)(_random.NextDouble() * 0.25)
                : 0.4f + (float)(_random.NextDouble() * 4.0);
            _flakes.Add(NewFlake(delay));
        }
        while (_flakes.Count > wanted)
        {
            _flakes.RemoveAt(_flakes.Count - 1);
        }
    }

    private Flake NewFlake(float delay)
    {
        var width = Math.Max(1, ClientSize.Width);
        return new Flake
        {
            X = (float)(_random.NextDouble() * width),
            Y = -8f - (float)(_random.NextDouble() * 40.0),
            Size = (float)(1.4 + _random.NextDouble() * 2.8),
            Speed = (float)(22 + _random.NextDouble() * 46),
            Drift = (float)(-8 + _random.NextDouble() * 16),
            Sway = (float)(4 + _random.NextDouble() * 10),
            Phase = (float)(_random.NextDouble() * Math.PI * 2),
            Delay = delay,
        };
    }

    private void TickSnow()
    {
        if (!Visible || _owner.IsDisposed || _owner.WindowState == FormWindowState.Minimized)
        {
            return;
        }
        SyncToOwner();
        EnsureFlakes();
        const float step = 0.033f;
        _time += step;
        var width = Math.Max(1, ClientSize.Width);
        var height = Math.Max(1, ClientSize.Height);
        foreach (var flake in _flakes)
        {
            if (flake.Delay > 0f)
            {
                flake.Delay -= step;
                if (flake.Delay > 0f)
                {
                    continue;
                }
                flake.Y = -8f;
            }
            flake.Y += flake.Speed * step;
            flake.X += (flake.Drift + (float)Math.Sin(_time * 1.3f + flake.Phase) * flake.Sway) * step;
            if (flake.Y > height + 8)
            {
                ResetFlake(flake);
            }
            if (flake.X < -8)
            {
                flake.X = width + 6;
            }
            else if (flake.X > width + 8)
            {
                flake.X = -6;
            }
        }
        Invalidate();
    }

    private void ResetFlake(Flake flake)
    {
        flake.X = (float)(_random.NextDouble() * Math.Max(1, ClientSize.Width));
        flake.Y = -8f;
        flake.Delay = (float)(_random.NextDouble() * 1.2);
        flake.Speed = (float)(22 + _random.NextDouble() * 46);
        flake.Size = (float)(1.4 + _random.NextDouble() * 2.8);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var graphics = e.Graphics;
        graphics.Clear(BackColor);
        graphics.SmoothingMode = SmoothingMode.None;
        var index = 0;
        foreach (var flake in _flakes)
        {
            if (flake.Delay > 0f || flake.Y < -20f)
            {
                continue;
            }
            var brush = (index++ % 9) == 0 ? _goldBrush : (index % 3 == 0 ? _iceBrush : _snowBrush);
            if (flake.Size < 2.6f)
            {
                var size = Math.Max(2f, flake.Size * 1.5f);
                graphics.FillEllipse(brush, flake.X, flake.Y, size, size);
            }
            else
            {
                using var pen = new Pen(brush.Color, 1f);
                var half = flake.Size;
                graphics.DrawLine(pen, flake.X - half, flake.Y, flake.X + half, flake.Y);
                graphics.DrawLine(pen, flake.X, flake.Y - half, flake.X, flake.Y + half);
                graphics.DrawLine(pen, flake.X - half * 0.7f, flake.Y - half * 0.7f,
                    flake.X + half * 0.7f, flake.Y + half * 0.7f);
                graphics.DrawLine(pen, flake.X - half * 0.7f, flake.Y + half * 0.7f,
                    flake.X + half * 0.7f, flake.Y - half * 0.7f);
            }
        }
    }
}
