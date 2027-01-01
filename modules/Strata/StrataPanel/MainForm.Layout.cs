namespace StrataPanel;

internal sealed partial class MainForm
{
    // ---------- Layout ----------

    /// <summary>Design baseline: pixel line height of 9pt "Microsoft YaHei UI" at 96 DPI.</summary>
    private const int DesignFontHeight = 16;

    /// <summary>Scales design pixels by the live font height (and DPI) so labels never clip at 125%/150%.</summary>
    private int Ui(int designPx)
    {
        double fontRatio = (double)Font.Height / DesignFontHeight;
        double dpiRatio = DeviceDpi / 96.0;
        double scale = Math.Max(1.0, Math.Max(fontRatio, dpiRatio));
        return Math.Max(1, (int)Math.Round(designPx * scale));
    }

    private void LayoutCards()
    {
        int pad = Ui(16);
        int gap = Ui(12);
        int captionH = Font.Height + Ui(8);
        int labelH = Font.Height + Ui(4);
        int barH = Ui(8);
        int btnH = Font.Height + Ui(13);
        int btnGap = Ui(8);

        // Card heights are summed from font-derived rows instead of fixed pixels.
        int svcTop = captionH + Ui(12);
        int svcRowStep = Ui(42);
        int svcH = svcTop + svcRowStep * ServiceCount + Ui(4);

        int resTop = captionH + Ui(8);
        int resRow2 = resTop + labelH + Ui(2);
        int resRowPerf = resRow2 + labelH + Ui(2);
        int cacheY = resRowPerf + labelH + Ui(2);
        int resRow3 = cacheY + labelH + Ui(6);
        int resBar1 = resRow3 + labelH;
        int resRow4 = resBar1 + barH + Ui(8);
        int resBar2 = resRow4 + labelH;
        int resH = resBar2 + barH + Ui(12);

        int actBtnY = captionH + Ui(10);
        int actH = actBtnY + btnH + Ui(14);

        int w = Math.Max(Ui(460), ClientSize.Width - pad * 2);
        int y = Ui(68);

        svcCard.SetBounds(pad, y, w, svcH); y += svcH + gap;
        resCard.SetBounds(pad, y, w, resH); y += resH + gap;
        actCard.SetBounds(pad, y, w, actH); y += actH + gap;

        int logH = Math.Max(Ui(110), ClientSize.Height - y - pad);
        logCard.SetBounds(pad, y, w, logH);
        logHost.SetBounds(Ui(12), Ui(26), Math.Max(Ui(100), w - Ui(24)), Math.Max(Ui(60), logH - Ui(38)));

        // Header: title, state dot/line and the probe error line.
        lblTitle.Location = new Point(Ui(18), Ui(12));
        stateDot.Size = new Size(Ui(10), Ui(10));
        stateDot.Location = new Point(Ui(18), Ui(44));
        lblState.Location = new Point(Ui(34), Ui(40));
        lblProbeErr.SetBounds(
            Ui(260),
            Ui(14),
            Math.Max(Ui(120), ClientSize.Width - Ui(260) - pad),
            labelH);

        // Service rows
        for (int i = 0; i < ServiceCount; i++)
        {
            int rowY = svcTop + i * svcRowStep;
            rowDot[i].Size = new Size(Ui(10), Ui(10));
            rowDot[i].Location = new Point(Ui(16), rowY + Ui(8));
            rowName[i].Location = new Point(Ui(34), rowY + Ui(4));

            int btnW = Ui(54);
            int btnGapX = Ui(6);
            int right = w - Ui(16);
            for (int b = 2; b >= 0; b--)
            {
                right -= btnW;
                rowBtn[i, b].SetBounds(right, rowY, btnW, Ui(28));
                right -= btnGapX;
            }

            int metaLeft = Math.Max(Ui(248), right - Ui(300));
            int metaW = Math.Max(Ui(120), right - metaLeft - Ui(8));
            rowMeta[i].SetBounds(metaLeft, rowY + Ui(4), metaW, labelH);
        }

        // Model & Resources
        lblModel.SetBounds(Ui(16), resTop, w - Ui(32), labelH);
        lblCtx.SetBounds(Ui(16), resRow2, w - Ui(32), labelH);
        lblPerf.SetBounds(Ui(16), resRowPerf, w - Ui(32), labelH);
        lblCache.SetBounds(Ui(16), cacheY, w - Ui(32), labelH);
        lblRam.SetBounds(Ui(16), resRow3, w - Ui(32), labelH);
        barRam.SetBounds(Ui(16), resBar1, w - Ui(32), barH);
        lblVram.SetBounds(Ui(16), resRow4, w - Ui(32), labelH);
        barVram.SetBounds(Ui(16), resBar2, w - Ui(32), barH);

        // Switch & Batch: [ComboBox] [含对照档]  [切换/启动] [让路 ComfyUI] [全部启动] [全部停止]
        int stopW = Ui(78);
        int startW = Ui(78);
        int comfyW = Ui(104);
        int switchW = Ui(86);
        int totalBtnsW = switchW + comfyW + startW + stopW + btnGap * 3;
        int chkW = Ui(82);
        int comboH = Font.Height + Ui(8);

        int rightEdge = w - Ui(16);
        int btnStopX = rightEdge - stopW;
        int btnStartX = btnStopX - btnGap - startW;
        int btnComfyX = btnStartX - btnGap - comfyW;
        int btnSwitchX = btnComfyX - btnGap - switchW;

        int comboX = Ui(16);
        int comboW = Math.Max(Ui(150), btnSwitchX - comboX - chkW - Ui(18));
        int chkX = comboX + comboW + Ui(10);

        // If window is narrow, clamp cleanly so controls never overlap.
        if (chkX + chkW + Ui(8) > btnSwitchX)
        {
            comboW = Math.Max(Ui(120), w - Ui(32) - totalBtnsW - chkW - Ui(22));
            chkX = comboX + comboW + Ui(8);
            btnSwitchX = chkX + chkW + Ui(8);
            btnComfyX = btnSwitchX + switchW + btnGap;
            btnStartX = btnComfyX + comfyW + btnGap;
            btnStopX = btnStartX + startW + btnGap;
        }

        cbProfile.SetBounds(comboX, actBtnY, comboW, comboH);
        chkCompare.Location = new Point(chkX, actBtnY + Ui(4));
        btnSwitch.SetBounds(btnSwitchX, actBtnY, switchW, btnH);
        btnComfy.SetBounds(btnComfyX, actBtnY, comfyW, btnH);
        btnStartAll.SetBounds(btnStartX, actBtnY, startW, btnH);
        btnStopAll.SetBounds(btnStopX, actBtnY, stopW, btnH);
    }

    private Panel MakeCard(string caption)
    {
        var card = new Panel { BackColor = Card };
        card.Paint += (_, e) =>
        {
            using var pen = new Pen(Line);
            e.Graphics.DrawRectangle(pen, 0, 0, card.Width - 1, card.Height - 1);
        };
        var cap = new Label
        {
            Text = caption,
            ForeColor = Accent,
            BackColor = Card,
            AutoSize = true,
            Location = new Point(Ui(12), Ui(8)),
            Font = MakeFont("Microsoft YaHei UI", 9F, FontStyle.Bold)
        };
        card.Controls.Add(cap);
        Controls.Add(card);
        return card;
    }

    private Button MakeSmallButton(Panel parent, string text, Color back, Color fore, EventHandler onClick)
    {
        var b = new Button
        {
            Text = text,
            Size = new Size(Ui(54), Ui(24)),
            BackColor = back,
            ForeColor = fore,
            FlatStyle = FlatStyle.Flat,
            Font = MakeFont("Microsoft YaHei UI", 8F)
        };
        b.UseVisualStyleBackColor = false;
        b.Cursor = Cursors.Hand;
        b.FlatAppearance.BorderColor = back == Accent ? Accent : Line;
        b.FlatAppearance.MouseOverBackColor = back == Accent ? Color.FromArgb(17, 88, 79) :
            back == Danger ? Color.FromArgb(255, 226, 224) : Color.FromArgb(230, 242, 240);
        b.EnabledChanged += (_, _) =>
        {
            b.BackColor = b.Enabled ? back : Bg;
            b.FlatAppearance.BorderColor = b.Enabled && back == Accent ? Accent : Line;
        };
        b.Click += onClick;
        parent.Controls.Add(b);
        return b;
    }

    private Button MakeActionButton(Panel parent, string text, Color back, Color fore, EventHandler onClick)
    {
        var b = new Button
        {
            Text = text,
            Size = new Size(Ui(92), Ui(26)),
            BackColor = back,
            ForeColor = fore,
            FlatStyle = FlatStyle.Flat,
            Font = MakeFont("Microsoft YaHei UI", 8.5F)
        };
        b.UseVisualStyleBackColor = false;
        b.Cursor = Cursors.Hand;
        b.FlatAppearance.BorderColor = back == Accent ? Accent : Line;
        b.FlatAppearance.MouseOverBackColor = back == Accent ? Color.FromArgb(17, 88, 79) :
            back == Danger ? Color.FromArgb(255, 226, 224) : Color.FromArgb(230, 242, 240);
        b.EnabledChanged += (_, _) =>
        {
            b.BackColor = b.Enabled ? back : Bg;
            b.FlatAppearance.BorderColor = b.Enabled && back == Accent ? Accent : Line;
        };
        b.Click += onClick;
        parent.Controls.Add(b);
        return b;
    }
}
