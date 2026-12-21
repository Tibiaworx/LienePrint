// Text labels: typed text rendered to a transparent image, then handled like any other picture.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;

enum LabelStyle { Plain, Outline, Label }

class TextSpec
{
    public string Text = "Your text";
    public string Font = TextRender.DefaultFont();
    public bool Bold = true, Italic;
    public StringAlignment Align = StringAlignment.Center;
    public LabelStyle Style = LabelStyle.Label;
    public Color Fore = Color.FromArgb(30, 30, 30);
    public Color Back = Color.FromArgb(255, 236, 160);
    public bool Border;
    public double SizeMm = 8;     // em height of one line on the sheet

    public TextSpec Clone() { return (TextSpec)MemberwiseClone(); }
}

static class TextRender
{
    public const float EmPx = 240f;   // render resolution: px per em
    const int MaxSide = 2400;

    public static string DefaultFont()
    {
        foreach (var name in new[] { "Arial Rounded MT Bold", "Segoe UI", "Arial" })
            foreach (var f in FontFamily.Families) if (f.Name == name) return name;
        return FontFamily.GenericSansSerif.Name;
    }

    public static FontStyle Style(TextSpec s)
    {
        return (s.Bold ? FontStyle.Bold : FontStyle.Regular) | (s.Italic ? FontStyle.Italic : FontStyle.Regular);
    }

    static FontFamily Family(TextSpec s)
    {
        try
        {
            var f = new FontFamily(s.Font);
            if (f.IsStyleAvailable(Style(s))) return f;
            if (f.IsStyleAvailable(FontStyle.Regular)) { s.Bold = s.Italic = false; return f; }
        }
        catch { }
        return FontFamily.GenericSansSerif;
    }

    public static Bitmap Render(TextSpec s)
    {
        var fam = Family(s);
        var st = Style(s);
        float lineH = EmPx * fam.GetLineSpacing(st) / fam.GetEmHeight(st);
        string[] lines = (s.Text ?? "").Replace("\r", "").Split('\n');

        // build each line as a path, then align them horizontally
        var linePaths = new List<GraphicsPath>();
        float maxW = 0;
        for (int i = 0; i < lines.Length; i++)
        {
            var p = new GraphicsPath();
            if (lines[i].Trim().Length > 0)
                p.AddString(lines[i], fam, (int)st, EmPx, new PointF(0, i * lineH), StringFormat.GenericTypographic);
            linePaths.Add(p);
            if (p.PointCount > 0) maxW = Math.Max(maxW, p.GetBounds().Right);
        }
        var path = new GraphicsPath();
        foreach (var p in linePaths)
        {
            if (p.PointCount == 0) continue;
            var b = p.GetBounds();
            float dx = s.Align == StringAlignment.Center ? (maxW - b.Right) / 2 : s.Align == StringAlignment.Far ? maxW - b.Right : 0;
            using (var m = new Matrix()) { m.Translate(dx, 0); p.Transform(m); }
            path.AddPath(p, false);
            p.Dispose();
        }
        if (path.PointCount == 0) path.AddRectangle(new RectangleF(0, 0, EmPx * 0.5f, EmPx * 0.8f)); // empty text: small blank

        var bounds = path.GetBounds();
        float stroke = EmPx * 0.09f;
        float padX, padY;
        if (s.Style == LabelStyle.Label) { padX = EmPx * 0.38f; padY = EmPx * 0.26f; }
        else if (s.Style == LabelStyle.Outline) { padX = padY = stroke + 4; }
        else { padX = padY = 4; }

        float w = bounds.Width + 2 * padX, h = bounds.Height + 2 * padY;
        float k = Math.Min(1f, MaxSide / Math.Max(w, h));
        using (var m = new Matrix())
        {
            m.Scale(k, k);
            m.Translate(padX - bounds.X, padY - bounds.Y);
            path.Transform(m);
        }
        int W = Math.Max(1, (int)Math.Ceiling(w * k)), H = Math.Max(1, (int)Math.Ceiling(h * k));

        var bmp = new Bitmap(W, H, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            if (s.Style == LabelStyle.Label)
            {
                float rad = Math.Min(EmPx * 0.3f * k, Math.Min(W, H) / 2f - 1);
                using (var rr = Theme.Rounded(new RectangleF(1, 1, W - 2, H - 2), rad))
                using (var bg = new SolidBrush(s.Back))
                {
                    g.FillPath(bg, rr);
                    if (s.Border)
                    {
                        float bw = EmPx * 0.05f * k, inset = EmPx * 0.1f * k;
                        using (var inner = Theme.Rounded(new RectangleF(inset, inset, W - 2 * inset, H - 2 * inset), Math.Max(1, rad - inset * 0.7f)))
                        using (var pen = new Pen(s.Fore, bw)) g.DrawPath(pen, inner);
                    }
                }
            }
            else if (s.Style == LabelStyle.Outline)
            {
                using (var pen = new Pen(s.Back, stroke * 2 * k)) { pen.LineJoin = LineJoin.Round; g.DrawPath(pen, path); }
                using (var fillBack = new SolidBrush(s.Back)) g.FillPath(fillBack, path);
            }
            using (var fg = new SolidBrush(s.Fore)) g.FillPath(fg, path);
        }
        path.Dispose();
        return bmp;
    }

    public static Pic MakePic(TextSpec s)
    {
        var p = Pic.FromBitmap(Render(s), "Text: " + Short(s.Text));
        p.HasAlpha = true;   // always cut around the drawn shape
        p.Text = s.Clone();
        return p;
    }

    static string Short(string t)
    {
        t = (t ?? "").Replace("\r", "").Replace("\n", " ").Trim();
        return t.Length > 24 ? t.Substring(0, 24) + "..." : t;
    }

    // page px per source px for the spec's text size
    public static float ScaleFor(TextSpec s) { return Units.MmToPx(s.SizeMm) / EmPx; }
}

// Editor window for a text label with live preview.
class TextDialog : Form
{
    public TextSpec Spec;
    TextBox text = new TextBox();
    ComboBox font = new ComboBox();
    CheckBox bold = new CheckBox(), italic = new CheckBox(), border = new CheckBox();
    Segmented align, style;
    Button foreBtn, backBtn;
    NumericUpDown size;
    PictureBox preview = new PictureBox();
    Label backLabel;
    bool loading;

    public TextDialog(TextSpec start, bool editing)
    {
        Spec = start != null ? start.Clone() : new TextSpec();
        Text = editing ? "Edit text" : "Add text";
        ClientSize = new Size(760, 500);
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false;
        Font = new Font("Segoe UI", 9.5f); BackColor = Color.White;

        const int L = 20, W = 330;
        int y = 16;
        Controls.Add(At(Theme.Label("Text", Theme.Text, 9.5f, FontStyle.Bold), L, y)); y += 24;
        text.Multiline = true; text.AcceptsReturn = true; text.ScrollBars = ScrollBars.Vertical;
        text.Font = new Font("Segoe UI", 12f); text.BorderStyle = BorderStyle.FixedSingle;
        text.SetBounds(L, y, W, 84); Controls.Add(text); y += 96;

        Controls.Add(At(Theme.Label("Font", Theme.Text), L, y + 4));
        font.DropDownStyle = ComboBoxStyle.DropDownList; font.SetBounds(L + 80, y, W - 80, 28);
        font.DrawMode = DrawMode.OwnerDrawFixed; font.ItemHeight = 22; font.MaxDropDownItems = 14;
        font.DrawItem += DrawFontItem;
        foreach (var f in FontFamily.Families)
            if (f.IsStyleAvailable(FontStyle.Regular) || f.IsStyleAvailable(FontStyle.Bold)) font.Items.Add(f.Name);
        Controls.Add(font); y += 36;

        bold.Text = "Bold"; italic.Text = "Italic";
        bold.AutoSize = italic.AutoSize = true;
        Controls.Add(At(bold, L + 80, y)); Controls.Add(At(italic, L + 150, y)); y += 30;

        Controls.Add(At(Theme.Label("Align", Theme.Text), L, y + 5));
        align = new Segmented(W - 80, "Left", "Center", "Right");
        Controls.Add(At(align, L + 80, y)); y += 42;

        Controls.Add(At(Theme.Label("Style", Theme.Text), L, y + 5));
        style = new Segmented(W - 80, "Plain text", "Outlined", "Label");
        Controls.Add(At(style, L + 80, y)); y += 42;

        Controls.Add(At(Theme.Label("Text colour", Theme.Text), L, y + 6));
        foreBtn = Swatch(delegate { Pick(ref Spec.Fore); });
        Controls.Add(At(foreBtn, L + 110, y));
        backLabel = Theme.Label("Background", Theme.Text);
        Controls.Add(At(backLabel, L + 170, y + 6));
        backBtn = Swatch(delegate { Pick(ref Spec.Back); });
        Controls.Add(At(backBtn, L + 270, y)); y += 40;

        border.Text = "Border line inside the label"; border.AutoSize = true;
        Controls.Add(At(border, L + 110, y)); y += 34;

        Controls.Add(At(Theme.Label("Text size (mm)", Theme.Text), L, y + 4));
        size = Theme.Number(2, 80, 8, 0.5m);
        Controls.Add(At(size, L + 110, y));
        Controls.Add(At(Theme.Label("height of one line", Theme.Muted, 8.5f), L + 200, y + 5));

        // preview
        Controls.Add(At(Theme.Label("Preview", Theme.Text, 9.5f, FontStyle.Bold), 380, 16));
        preview.SetBounds(380, 40, 360, 370);
        preview.SizeMode = PictureBoxSizeMode.Zoom;
        preview.Paint += delegate(object s, PaintEventArgs e) { };
        preview.BackgroundImage = Checker(); preview.BackgroundImageLayout = ImageLayout.Tile;
        Controls.Add(preview);
        Controls.Add(At(Theme.Wrap("The cut line follows the shape you see here, plus the border offset.", 360, 34), 380, 414));

        var footer = new Panel(); footer.Dock = DockStyle.Bottom; footer.Height = 56; footer.BackColor = Theme.Bg;
        var ok = Theme.Button(editing ? "Update" : "Add to sheet", 130, delegate { Read(); DialogResult = DialogResult.OK; Close(); }, true);
        ok.SetBounds(760 - 20 - 130, 11, 130, 34);
        var cancel = Theme.Button("Cancel", 96, delegate { DialogResult = DialogResult.Cancel; Close(); });
        cancel.SetBounds(ok.Left - 10 - 96, 11, 96, 34);
        footer.Controls.Add(ok); footer.Controls.Add(cancel);
        Controls.Add(footer);
        CancelButton = cancel;

        // load spec
        loading = true;
        text.Text = Spec.Text.Replace("\r", "").Replace("\n", "\r\n");
        int fi = font.Items.IndexOf(Spec.Font); font.SelectedIndex = fi >= 0 ? fi : Math.Max(0, font.Items.IndexOf(TextRender.DefaultFont()));
        bold.Checked = Spec.Bold; italic.Checked = Spec.Italic; border.Checked = Spec.Border;
        align.SelectedIndex = Spec.Align == StringAlignment.Near ? 0 : Spec.Align == StringAlignment.Far ? 2 : 1;
        style.SelectedIndex = (int)Spec.Style;
        size.Value = (decimal)Math.Max(2, Math.Min(80, Math.Round(Spec.SizeMm * 2) / 2));
        loading = false;

        text.TextChanged += delegate { Refresh2(); };
        font.SelectedIndexChanged += delegate { Refresh2(); };
        bold.CheckedChanged += delegate { Refresh2(); };
        italic.CheckedChanged += delegate { Refresh2(); };
        border.CheckedChanged += delegate { Refresh2(); };
        align.Changed += delegate { Refresh2(); };
        style.Changed += delegate { Refresh2(); };
        Shown += delegate { text.Focus(); text.SelectAll(); };
        Refresh2();
    }

    static Control At(Control c, int x, int y) { c.Location = new Point(x, y); return c; }

    Button Swatch(EventHandler click)
    {
        var b = Theme.Button("", 44, click); b.Height = 30; b.Margin = new Padding(0);
        return b;
    }

    void Pick(ref Color c)
    {
        using (var d = new ColorDialog())
        {
            d.Color = c; d.FullOpen = true; d.AnyColor = true;
            if (d.ShowDialog(this) == DialogResult.OK) c = d.Color;
        }
        Refresh2();
    }

    void Read()
    {
        Spec.Text = text.Text.Replace("\r", "");
        if (font.SelectedItem != null) Spec.Font = (string)font.SelectedItem;
        Spec.Bold = bold.Checked; Spec.Italic = italic.Checked; Spec.Border = border.Checked;
        Spec.Align = align.SelectedIndex == 0 ? StringAlignment.Near : align.SelectedIndex == 2 ? StringAlignment.Far : StringAlignment.Center;
        Spec.Style = (LabelStyle)style.SelectedIndex;
        Spec.SizeMm = (double)size.Value;
    }

    void Refresh2()
    {
        if (loading) return;
        Read();
        foreBtn.BackColor = Spec.Fore; foreBtn.FlatAppearance.MouseOverBackColor = Spec.Fore;
        backBtn.BackColor = Spec.Back; backBtn.FlatAppearance.MouseOverBackColor = Spec.Back;
        bool hasBack = Spec.Style != LabelStyle.Plain;
        backBtn.Visible = backLabel.Visible = hasBack;
        backLabel.Text = Spec.Style == LabelStyle.Outline ? "Outline" : "Background";
        border.Visible = Spec.Style == LabelStyle.Label;
        var old = preview.Image;
        var bmp = TextRender.Render(Spec);
        // pad so small text doesn't get blown up to fill the box
        double aspect = 360.0 / 370.0;
        int fw = Math.Max(bmp.Width, (int)(900 * aspect)), fh = Math.Max(bmp.Height, 900);
        if ((double)fw / fh > aspect) fh = (int)(fw / aspect); else fw = (int)(fh * aspect);
        var framed = new Bitmap(fw, fh, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(framed))
        {
            g.Clear(Color.Transparent);
            g.DrawImage(bmp, (framed.Width - bmp.Width) / 2, (framed.Height - bmp.Height) / 2, bmp.Width, bmp.Height);
        }
        bmp.Dispose();
        preview.Image = framed;
        if (old != null) old.Dispose();
    }

    void DrawFontItem(object sender, DrawItemEventArgs e)
    {
        e.DrawBackground();
        if (e.Index < 0) return;
        string name = (string)font.Items[e.Index];
        Font f = null;
        try
        {
            var fam = new FontFamily(name);
            var st = fam.IsStyleAvailable(FontStyle.Regular) ? FontStyle.Regular : FontStyle.Bold;
            f = new Font(fam, 11f, st);
        }
        catch { }
        using (var b = new SolidBrush((e.State & DrawItemState.Selected) != 0 ? SystemColors.HighlightText : Theme.Text))
            e.Graphics.DrawString(name, f ?? e.Font, b, e.Bounds.X + 2, e.Bounds.Y + 1);
        if (f != null) f.Dispose();
    }

    static Bitmap Checker()
    {
        var b = new Bitmap(16, 16);
        using (var g = Graphics.FromImage(b))
        {
            g.Clear(Color.White);
            using (var br = new SolidBrush(Color.FromArgb(232, 234, 238))) { g.FillRectangle(br, 0, 0, 8, 8); g.FillRectangle(br, 8, 8, 8, 8); }
        }
        return b;
    }
}
