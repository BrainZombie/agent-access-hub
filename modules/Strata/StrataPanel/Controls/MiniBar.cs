namespace StrataPanel;

/// <summary>Owner-drawn thin progress bar (WinForms ProgressBar ignores ForeColor on themed Windows).</summary>
internal sealed class MiniBar : Panel
{
    public Color Fill { get; set; } = Color.FromArgb(88, 82, 201);
    private double pct;

    public MiniBar()
    {
        BackColor = Color.FromArgb(235, 236, 250);
        DoubleBuffered = true;
        ResizeRedraw = true;
    }

    public void Set(double value, Color? color = null)
    {
        double valuePct = double.IsFinite(value) ? Math.Clamp(value, 0, 100) : 0;
        bool redraw = (int)(Width * valuePct / 100) != (int)(Width * pct / 100) || color.HasValue && color != Fill;
        pct = valuePct;
        if (color.HasValue) Fill = color.Value;
        if (redraw) Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        int w = (int)(Width * pct / 100.0);
        if (w > 0)
        {
            using var brush = new SolidBrush(Fill);
            e.Graphics.FillRectangle(brush, 0, 0, w, Height);
        }
    }
}
