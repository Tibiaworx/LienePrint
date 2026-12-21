// Interactive sheet canvas: select, drag, resize (corner handle or mouse wheel), keyboard shortcuts.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

class CanvasView : Panel
{
    public List<Item> Items = new List<Item>();
    public int PageW = 1200, PageH = 1800;
    public Bitmap Overlay;          // cut outline at page resolution (or null)
    Item selected;

    public event Action LayoutChanged;     // geometry changed and settled (mouse up, key, etc.)
    public event Action SelectionChanged;
    public event Action<string[]> FilesDropped;
    public event Action<Item> ItemDoubleClicked;

    enum Drag { None, Move, Resize }
    Drag drag = Drag.None;
    PointF dragStartPage, itemStart;
    float scaleStart;
    const int HandlePx = 12;

    public CanvasView()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Theme.Workspace;
        SetStyle(ControlStyles.Selectable, true);
        TabStop = true;
        AllowDrop = true;
        DragEnter += delegate(object s, DragEventArgs e) { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
        DragDrop += delegate(object s, DragEventArgs e)
        {
            var f = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (f != null && f.Length > 0 && FilesDropped != null) FilesDropped(f);
        };
    }

    public Item Selected
    {
        get { return selected; }
        set { selected = value; Invalidate(); if (SelectionChanged != null) SelectionChanged(); }
    }

    public void NotifyChanged() { Invalidate(); if (LayoutChanged != null) LayoutChanged(); }

    // ---- view transform ----
    float S { get { return Math.Min((Width - 40f) / PageW, (Height - 60f) / PageH); } }
    PointF O { get { float s = S; return new PointF((Width - PageW * s) / 2f, (Height - 20 - PageH * s) / 2f); } }
    RectangleF ToScreen(RectangleF r) { float s = S; var o = O; return new RectangleF(o.X + r.X * s, o.Y + r.Y * s, r.Width * s, r.Height * s); }
    PointF ToPage(Point p) { float s = S; var o = O; return new PointF((p.X - o.X) / s, (p.Y - o.Y) / s); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        if (S <= 0) return;
        var pageRect = ToScreen(new RectangleF(0, 0, PageW, PageH));
        g.SmoothingMode = SmoothingMode.AntiAlias;
        for (int i = 6; i >= 1; i--)
            using (var sh = new SolidBrush(Color.FromArgb(10, 0, 0, 0)))
            {
                var r = pageRect; r.Offset(0, 3); r.Inflate(i, i);
                using (var path = Theme.Rounded(r, i + 2)) g.FillPath(sh, path);
            }
        g.SmoothingMode = SmoothingMode.None;
        g.FillRectangle(Brushes.White, pageRect);

        var state = g.Save();
        g.SetClip(pageRect);
        g.InterpolationMode = drag == Drag.None ? InterpolationMode.HighQualityBilinear : InterpolationMode.Bilinear;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        foreach (var it in Items) g.DrawImage(it.P.Thumb(it.Rot), ToScreen(it.Bounds));
        if (Overlay != null && drag == Drag.None)
        {
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.DrawImage(Overlay, pageRect);
        }
        g.Restore(state);

        using (var pen = new Pen(Color.FromArgb(40, 0, 0, 0))) g.DrawRectangle(pen, pageRect.X, pageRect.Y, pageRect.Width, pageRect.Height);

        if (selected != null && Items.Contains(selected))
        {
            var r = ToScreen(selected.Bounds);
            using (var pen = new Pen(Theme.Accent, 2f)) { pen.DashStyle = DashStyle.Dash; g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height); }
            var h = HandleRect(r);
            using (var hb = new SolidBrush(Theme.Accent)) g.FillRectangle(hb, h);
            g.DrawRectangle(Pens.White, h.X, h.Y, h.Width, h.Height);
        }

        using (var f = new Font("Segoe UI", 8.5f))
        using (var b = new SolidBrush(Color.FromArgb(110, 116, 128)))
        {
            var sf = new StringFormat(); sf.Alignment = StringAlignment.Center;
            g.DrawString("Drag to move  \u00b7  drag the blue corner or scroll to resize  \u00b7  R rotate  \u00b7  Ctrl+D duplicate  \u00b7  Del remove  \u00b7  arrows nudge",
                f, b, new RectangleF(0, Height - 20, Width, 18), sf);
        }

        if (Items.Count == 0)
        {
            using (var f = new Font("Segoe UI", 12f))
            using (var b = new SolidBrush(Theme.Muted))
            {
                var sf = new StringFormat(); sf.Alignment = StringAlignment.Center; sf.LineAlignment = StringAlignment.Center;
                g.DrawString("Drop pictures here\nor use \"+ Pictures\" / \"Aa Text\"", f, b, pageRect, sf);
            }
        }
    }

    static RectangleF HandleRect(RectangleF r) { return new RectangleF(r.Right - HandlePx / 2f, r.Bottom - HandlePx / 2f, HandlePx, HandlePx); }

    Item HitTest(Point p)
    {
        for (int i = Items.Count - 1; i >= 0; i--)
            if (ToScreen(Items[i].Bounds).Contains(p)) return Items[i];
        return null;
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        var hit = HitTest(e.Location);
        if (hit != null && ItemDoubleClicked != null) ItemDoubleClicked(hit);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        Focus();
        if (e.Button != MouseButtons.Left) return;
        if (selected != null && Items.Contains(selected))
        {
            var h = HandleRect(ToScreen(selected.Bounds)); h.Inflate(4, 4);
            if (h.Contains(e.Location)) { drag = Drag.Resize; StartDrag(e.Location); return; }
        }
        var hit = HitTest(e.Location);
        Selected = hit;
        if (hit != null)
        {
            // bring to front
            Items.Remove(hit); Items.Add(hit);
            drag = Drag.Move; StartDrag(e.Location);
        }
    }

    void StartDrag(Point p)
    {
        dragStartPage = ToPage(p);
        itemStart = new PointF(selected.X, selected.Y);
        scaleStart = selected.Scale;
        Capture = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (drag == Drag.None)
        {
            Cursor c = Cursors.Default;
            if (selected != null && Items.Contains(selected))
            {
                var h = HandleRect(ToScreen(selected.Bounds)); h.Inflate(4, 4);
                if (h.Contains(e.Location)) c = Cursors.SizeNWSE;
                else if (ToScreen(selected.Bounds).Contains(e.Location)) c = Cursors.SizeAll;
            }
            Cursor = c;
            return;
        }
        var p = ToPage(e.Location);
        if (drag == Drag.Move)
        {
            selected.X = itemStart.X + (p.X - dragStartPage.X);
            selected.Y = itemStart.Y + (p.Y - dragStartPage.Y);
        }
        else
        {
            // keep aspect ratio; follow whichever direction the mouse moved more
            float w0 = selected.SrcW * scaleStart, h0 = selected.SrcH * scaleStart;
            float fw = (p.X - selected.X) / w0, fh = (p.Y - selected.Y) / h0;
            float f = Math.Max(fw, fh);
            float minScale = 40f / Math.Max(selected.SrcW, selected.SrcH); // ~3.4 mm minimum
            selected.Scale = Math.Max(minScale, scaleStart * f);
        }
        Invalidate();
        if (SelectionChanged != null) SelectionChanged();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (drag != Drag.None)
        {
            drag = Drag.None; Capture = false;
            NotifyChanged();
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (selected == null) return;
        float f = e.Delta > 0 ? 1.05f : 1 / 1.05f;
        float cx = selected.X + selected.W / 2, cy = selected.Y + selected.H / 2;
        selected.Scale *= f;
        selected.X = cx - selected.W / 2; selected.Y = cy - selected.H / 2;
        if (SelectionChanged != null) SelectionChanged();
        NotifyChanged();
    }

    protected override bool IsInputKey(Keys k)
    {
        var kc = k & Keys.KeyCode;
        if (kc == Keys.Left || kc == Keys.Right || kc == Keys.Up || kc == Keys.Down) return true;
        return base.IsInputKey(k);
    }

    public Action DeleteSelected, DuplicateSelected, RotateSelected;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (selected == null) return;
        float step = e.Shift ? 30 : 5;
        switch (e.KeyCode)
        {
            case Keys.Delete: case Keys.Back: if (DeleteSelected != null) DeleteSelected(); break;
            case Keys.D: if (e.Control && DuplicateSelected != null) DuplicateSelected(); break;
            case Keys.R: if (RotateSelected != null) RotateSelected(); break;
            case Keys.Left: selected.X -= step; NotifyChanged(); break;
            case Keys.Right: selected.X += step; NotifyChanged(); break;
            case Keys.Up: selected.Y -= step; NotifyChanged(); break;
            case Keys.Down: selected.Y += step; NotifyChanged(); break;
        }
    }
}
