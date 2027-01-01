using System.Drawing.Drawing2D;

namespace StrataPanel;

internal sealed partial class MainForm
{
    private int Ui(int pixels) => Math.Max(1, (int)Math.Round(pixels * DeviceDpi / 96.0));

    private void LayoutCards()
    {
        if (closing || IsDisposed) return;
        int pad = Ui(10), gap = Ui(10), inset = Ui(16);
        int label = Math.Max(Ui(21), Font.Height + Ui(3));
        int button = Math.Max(Ui(31), Font.Height + Ui(11));
        int row = button + Ui(6);
        int top = Ui(36);
        int width = ClientSize.Width - pad * 2;
        if (width < Ui(700)) return;
        int end = width - inset;
        int y = Ui(4);
        int summary = Math.Min(Ui(460), width / 2);
        stateDot.SetBounds(pad + Ui(4), y + Ui(10), Ui(10), Ui(10));
        lblState.SetBounds(pad + Ui(21), y, summary - Ui(21), button);
        btnRefresh.SetBounds(pad + width - Ui(86), y, Ui(86), button);
        foreach (var info in new[] { lblProbeErr, lblObserver })
            info.SetBounds(pad + summary, y, width - summary - Ui(98), button);
        y += button + Ui(7);

        int svcHeight = top + ServiceCount * row + Ui(5);
        svcCard.SetBounds(pad, y, width, svcHeight);
        y += svcHeight + gap;
        for (int i = 0; i < ServiceCount; i++)
        {
            int rowY = top + i * row;
            rowDot[i].SetBounds(inset, rowY + (button - Ui(9)) / 2, Ui(9), Ui(9));
            rowName[i].SetBounds(Ui(34), rowY, Ui(i == 0 ? 145 : 206), button);
            if (i == 0) lblPortSource.SetBounds(Ui(179), rowY, Ui(83), button);
            int left = end;
            for (int b = 2; b >= 0; b--)
            {
                left -= Ui(62);
                rowBtn[i, b].SetBounds(left, rowY, Ui(62), button);
                left -= Ui(7);
            }
            int metaLeft = Ui(i == 0 ? 264 : 241);
            rowMeta[i].SetBounds(metaLeft, rowY, left - metaLeft - Ui(5), button);
        }

        actCard.SetBounds(pad, y, width, top + button + Ui(12));
        y += actCard.Height + gap;
        lblBatchInfo.SetBounds(Ui(150), Ui(6), end - Ui(150), Ui(24));
        int right = end;
        void ActionButton(Button item, int size)
        {
            right -= Ui(size);
            item.SetBounds(right, top, Ui(size), button);
            right -= Ui(7);
        }
        ActionButton(btnStopAll, 82);
        ActionButton(btnStartAll, 82);
        ActionButton(btnComfy, 109);
        ActionButton(btnSwitch, 90);
        int checkX = right - chkCompare.PreferredSize.Width - Ui(5);
        chkCompare.Location = new Point(checkX, top + (button - chkCompare.PreferredSize.Height) / 2);
        cbProfile.SetBounds(inset, top + (button - cbProfile.PreferredHeight) / 2,
            checkX - inset - Ui(10), cbProfile.PreferredHeight);
        int listWidth = Math.Max(cbProfile.Width, Ui(370));
        if (cbProfile.DropDownWidth != listWidth) cbProfile.DropDownWidth = listWidth;

        int textY = top - Ui(2);
        int tracksY = textY + label * 4 + Ui(5);
        int barY = tracksY + label + Ui(3);
        resCard.SetBounds(pad, y, width, barY + Ui(20));
        y += resCard.Height + gap;
        int sessionX = end - chkSessions.PreferredSize.Width;
        chkSessions.Location = new Point(sessionX, (top - chkSessions.PreferredSize.Height) / 2);
        lblSessionInfo.SetBounds(Ui(132), Ui(6), sessionX - Ui(146), Ui(24));
        foreach (var field in new[] { lblModel, lblCtx, lblPerf, lblCache })
        {
            field.SetBounds(inset, textY, width - 2 * inset, label);
            textY += label;
        }
        int trackW = (width - 2 * inset - Ui(24)) / 2;
        lblRam.SetBounds(inset, tracksY, trackW, label);
        barRam.SetBounds(inset, barY, trackW, Ui(7));
        lblVram.SetBounds(end - trackW, tracksY, trackW, label);
        barVram.SetBounds(end - trackW, barY, trackW, Ui(7));

        int logHeight = Math.Max(Ui(75), ClientSize.Height - y - pad);
        logCard.SetBounds(pad, y, width, logHeight);
        logHost.SetBounds(inset, top, width - 2 * inset, logHeight - top - Ui(11));
    }

    private Panel MakeCard(string caption, Color tint)
    {
        var card = new Surface(caption, tint, MakeFont("Microsoft YaHei UI", 10F, FontStyle.Bold));
        Controls.Add(card);
        return card;
    }

    private sealed class Surface : Panel
    {
        private readonly string title;
        private readonly Color tint;
        private readonly Font titleFont;

        public Surface(string title, Color tint, Font font)
        {
            this.title = title;
            this.tint = tint;
            titleFont = font;
            AccessibleName = title;
            BackColor = Card;
            DoubleBuffered = true;
            ResizeRedraw = true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (Width < 40 || Height < 40) return;
            float scale = DeviceDpi / 96f;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var outline = new GraphicsPath();
            float d = 26 * scale;
            outline.AddArc(1, 1, d, d, 180, 90);
            outline.AddArc(Width - d - 2, 1, d, d, 270, 90);
            outline.AddArc(Width - d - 2, Height - d - 2, d, d, 0, 90);
            outline.AddArc(1, Height - d - 2, d, d, 90, 90);
            outline.CloseFigure();
            g.Clear(Bg);
            using var border = new Pen(Line, scale);
            g.FillPath(Brushes.White, outline);
            g.DrawPath(border, outline);
            // Twin glints echo the host's indigo and sakura palette.
            void Glint(float x, float y, float r, Color color)
            {
                using var fill = new SolidBrush(color);
                var points = new PointF[8];
                for (int i = 0; i < 8; i++)
                {
                    float radius = (i % 2 == 0 ? r : r * .38f);
                    points[i] = new PointF(scale * (x + radius * MathF.Cos(i * MathF.PI / 4)),
                        scale * (y + radius * MathF.Sin(i * MathF.PI / 4)));
                }
                g.FillPolygon(fill, points);
            }
            Glint(22, 19, 7, tint);
            Glint(29, 12, 3, tint == Pink ? Accent : Pink);
            TextRenderer.DrawText(g, title, titleFont,
                new Rectangle((int)(36 * scale), 0, (int)(94 * scale), (int)(36 * scale)), Txt,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }
    }

    private sealed class SignalDot(Color surface) : Panel
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(surface);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var brush = new SolidBrush(BackColor);
            e.Graphics.FillEllipse(brush, 0, 0, Width - 1, Height - 1);
        }
    }

    private Button MakeSmallButton(Control parent, string text, Color back, Color fore, EventHandler onClick)
    {
        var b = new Button
        {
            Text = text,
            BackColor = back,
            ForeColor = fore,
            FlatStyle = FlatStyle.Flat,
            UseVisualStyleBackColor = false,
            Cursor = Cursors.Hand,
            Font = MakeFont("Microsoft YaHei UI", 9F)
        };
        b.FlatAppearance.BorderColor = back == Accent ? Accent : Line;
        b.FlatAppearance.MouseOverBackColor = back == Accent ? Color.FromArgb(69, 63, 179) :
            back == Danger ? Color.FromArgb(255, 223, 234) : Color.FromArgb(236, 235, 255);
        b.FlatAppearance.MouseDownBackColor = back == Accent ? Color.FromArgb(59, 53, 159) :
            back == Danger ? Color.FromArgb(255, 210, 225) : Color.FromArgb(222, 220, 255);
        b.EnabledChanged += (_, _) =>
        {
            b.BackColor = b.Enabled ? back : Color.FromArgb(246, 246, 252);
            b.FlatAppearance.BorderColor = b.Enabled && back == Accent ? Accent : Line;
        };
        b.Click += onClick;
        parent.Controls.Add(b);
        return b;
    }

    private Button MakeActionButton(Panel parent, string text, Color back, Color fore, EventHandler onClick)
        => MakeSmallButton(parent, text, back, fore, onClick);
}
