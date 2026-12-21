// Small flat UI kit: colours, buttons, cards, segmented toggles, status dot.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

static class Theme
{
    public static readonly Color Bg = Color.FromArgb(243, 244, 246);
    public static readonly Color Card = Color.White;
    public static readonly Color Border = Color.FromArgb(222, 225, 231);
    public static readonly Color Text = Color.FromArgb(31, 41, 55);
    public static readonly Color Muted = Color.FromArgb(107, 114, 128);
    public static readonly Color Accent = Color.FromArgb(37, 99, 235);
    public static readonly Color AccentHover = Color.FromArgb(29, 78, 216);
    public static readonly Color AccentSoft = Color.FromArgb(232, 240, 254);
    public static readonly Color Hover = Color.FromArgb(240, 242, 246);
    public static readonly Color Danger = Color.FromArgb(220, 38, 38);
    public static readonly Color Ok = Color.FromArgb(22, 163, 74);
    public static readonly Color Warn = Color.FromArgb(234, 138, 0);
    public static readonly Color Header = Color.FromArgb(24, 27, 34);
    public static readonly Color Workspace = Color.FromArgb(214, 218, 225);

    public static Button Button(string text, int width, EventHandler click, bool primary = false)
    {
        var b = new Button();
        b.Text = text; b.Width = width; b.Height = 32;
        b.FlatStyle = FlatStyle.Flat; b.UseVisualStyleBackColor = false; b.Cursor = Cursors.Hand;
        b.Margin = new Padding(0, 3, 6, 3);
        Style(b, primary);
        if (click != null) b.Click += click;
        return b;
    }

    public static void Style(Button b, bool primary)
    {
        b.BackColor = primary ? Accent : Card;
        b.ForeColor = primary ? Color.White : Text;
        b.FlatAppearance.BorderColor = primary ? Accent : Border;
        b.FlatAppearance.MouseOverBackColor = primary ? AccentHover : Hover;
        b.FlatAppearance.MouseDownBackColor = primary ? AccentHover : Border;
    }

    public static Label Label(string text, Color color, float size = 9.5f, FontStyle style = FontStyle.Regular)
    {
        var l = new Label();
        l.Text = text; l.AutoSize = true; l.ForeColor = color;
        l.Font = new Font("Segoe UI", size, style);
        l.Margin = new Padding(0, 3, 0, 3);
        return l;
    }

    public static Label Wrap(string text, int width, int height)
    {
        var l = Label(text, Muted, 8.5f);
        l.AutoSize = false; l.Width = width; l.Height = height;
        return l;
    }

    public static Control Row(string label, Control c, int labelWidth = 168)
    {
        var p = new FlowLayoutPanel();
        p.AutoSize = true; p.WrapContents = false; p.Margin = new Padding(0, 2, 0, 2);
        var l = Label(label, Text);
        l.AutoSize = false; l.Width = labelWidth; l.Height = 28; l.TextAlign = ContentAlignment.MiddleLeft; l.Margin = new Padding(0);
        p.Controls.Add(l); p.Controls.Add(c);
        return p;
    }

    public static NumericUpDown Number(decimal min, decimal max, decimal val, decimal inc)
    {
        var n = new NumericUpDown();
        n.Minimum = min; n.Maximum = max; n.DecimalPlaces = inc < 1 ? 1 : 0; n.Increment = inc; n.Value = val;
        n.Width = 80; n.BorderStyle = BorderStyle.FixedSingle; n.TextAlign = HorizontalAlignment.Right;
        n.Margin = new Padding(0, 3, 0, 3);
        return n;
    }

    public static GraphicsPath Rounded(RectangleF r, float rad)
    {
        var p = new GraphicsPath();
        float d = rad * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}

// A white rounded card with a small caps title; add content to Body.
class Card : FlowLayoutPanel
{
    public Card(string title, int width)
    {
        FlowDirection = FlowDirection.TopDown; WrapContents = false;
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        MinimumSize = new Size(width, 0); MaximumSize = new Size(width, 0);
        Padding = new Padding(14, 10, 14, 12); Margin = new Padding(0, 0, 0, 10);
        BackColor = Theme.Bg;
        DoubleBuffered = true;
        var t = Theme.Label(title.ToUpperInvariant(), Theme.Muted, 8f, FontStyle.Bold);
        t.Margin = new Padding(0, 0, 0, 6);
        Controls.Add(t);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Theme.Bg);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = Theme.Rounded(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 8))
        using (var b = new SolidBrush(Theme.Card))
        using (var pen = new Pen(Theme.Border))
        {
            e.Graphics.FillPath(b, path);
            e.Graphics.DrawPath(pen, path);
        }
    }

    protected override void OnControlAdded(ControlEventArgs e)
    {
        base.OnControlAdded(e);
        if (!(e.Control is Button) && !(e.Control is NumericUpDown) && !(e.Control is TextBox)) e.Control.BackColor = Theme.Card;
    }
}

// Row of toggle buttons where exactly one is selected.
class Segmented : FlowLayoutPanel
{
    readonly List<Button> buttons = new List<Button>();
    int selected = -1;
    public event Action Changed;

    public Segmented(int width, params string[] options)
    {
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;  // GrowOnly kept a hidden 100px-tall box that covered the rows below
        WrapContents = false; Margin = new Padding(0, 2, 0, 4); Padding = new Padding(0);
        int w = width / options.Length;
        for (int i = 0; i < options.Length; i++)
        {
            int idx = i;
            var b = Theme.Button(options[i], i == options.Length - 1 ? width - w * (options.Length - 1) : w, delegate { SelectedIndex = idx; });
            b.Margin = new Padding(0); b.Height = 30;
            buttons.Add(b); Controls.Add(b);
        }
        SelectedIndex = 0;
    }

    public int SelectedIndex
    {
        get { return selected; }
        set
        {
            if (value == selected) return;
            selected = value;
            Restyle();
            if (Changed != null) Changed();
        }
    }

    void Restyle()
    {
        for (int i = 0; i < buttons.Count; i++)
        {
            bool on = i == selected, en = Enabled;
            var b = buttons[i];
            b.Enabled = en;
            b.BackColor = !en ? Theme.Hover : on ? Theme.AccentSoft : Theme.Card;
            b.ForeColor = !en ? Color.FromArgb(170, 175, 185) : on ? Theme.Accent : Theme.Text;
            b.FlatAppearance.BorderColor = on && en ? Theme.Accent : Theme.Border;
            b.FlatAppearance.MouseOverBackColor = on ? Theme.AccentSoft : Theme.Hover;
            b.Font = new Font("Segoe UI", 9f, on && en ? FontStyle.Bold : FontStyle.Regular);
        }
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        Restyle();
    }
}

// Coloured status dot (with a soft halo).
class Dot : Control
{
    Color color = Color.Gray;
    public Color Color { get { return color; } set { color = value; Invalidate(); } }

    public Dot()
    {
        SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
        Size = new Size(16, 16);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var halo = new SolidBrush(Color.FromArgb(70, color))) g.FillEllipse(halo, 0, 0, Width - 1, Height - 1);
        using (var b = new SolidBrush(color)) g.FillEllipse(b, 3, 3, Width - 7, Height - 7);
    }
}
