namespace StrataPanel;

/// <summary>Owner-drawn thin progress bar (WinForms ProgressBar ignores ForeColor on themed Windows).</summary>
internal sealed class MiniBar : Panel
{
    public Color Fill { get; set; } = Color.FromArgb(59, 130, 246);
    private double pct;

    public MiniBar()
    {
        BackColor = Color.FromArgb(231, 239, 243);
        DoubleBuffered = true;
    }

    public void Set(double value, Color? color = null)
    {
        pct = Math.Max(0, Math.Min(100, value));
        if (color.HasValue) Fill = color.Value;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using (var pen = new Pen(Color.FromArgb(224, 232, 237)))
            e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        int w = (int)((Width - 2) * pct / 100.0);
        if (w > 0)
        {
            using var brush = new SolidBrush(Fill);
            e.Graphics.FillRectangle(brush, 1, 1, w, Height - 2);
        }
    }
}
