// Main window: header with connection indicator, sidebar of cards, sheet canvas, status bar.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

class MainForm : Form
{
    const int CardW = 292, Inner = CardW - 28;

    CanvasView canvas = new CanvasView();
    PrinterLink link = new PrinterLink();
    Segmented paperSeg, cutSeg;
    NumericUpDown offset, spacing, margin, widthMm, copies;
    CheckBox allowRotate = new CheckBox();
    Label paperNote, sizeLabel, status, connText;
    Dot connDot = new Dot();
    Button connBtn, printBtn, resumeBtn;
    Card selCard;
    Panel conn;
    Button editTextBtn;
    TextBox log = new TextBox();
    System.Windows.Forms.Timer overlayTimer = new System.Windows.Forms.Timer();
    Media media = Media.Sticker4x7;
    bool updating, printing;
    TextSpec lastText;
    string projectPath;     // null until saved or opened
    bool dirty;
    ToolTip tips = new ToolTip();

    public MainForm() : this(null) { }

    public MainForm(string openPath)
    {
        Text = "LienePrint";
        ClientSize = new Size(1180, 820);
        MinimumSize = new Size(900, 640);
        Font = new Font("Segoe UI", 9.5f);
        BackColor = Theme.Bg;
        try { Icon = Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location); } catch { }

        // ---------- header ----------
        var header = new Panel(); header.Dock = DockStyle.Top; header.Height = 60; header.BackColor = Theme.Header;
        var title = Theme.Label("LienePrint", Color.White, 15f, FontStyle.Bold); title.Location = new Point(18, 9);
        var sub = Theme.Label("Offline sticker and photo printing", Color.FromArgb(156, 163, 175), 8.5f); sub.Location = new Point(21, 36);
        header.Controls.Add(title); header.Controls.Add(sub); sub.BringToFront();

        // project buttons
        int hx = 290;
        foreach (var hb in new[] {
            HeaderButton("New", 62, delegate { NewProject(); }, "New empty sheet (Ctrl+N)"),
            HeaderButton("Open...", 76, delegate { OpenProject(); }, "Open a saved project (Ctrl+O)"),
            HeaderButton("Save", 62, delegate { SaveProject(false); }, "Save the project (Ctrl+S)"),
            HeaderButton("Save as...", 90, delegate { SaveProject(true); }, "Save the project under a new name (Ctrl+Shift+S)") })
        {
            hb.Location = new Point(hx, 13); hx += hb.Width + 6;
            header.Controls.Add(hb);
        }

        conn = new Panel(); conn.Size = new Size(420, 36); conn.BackColor = Theme.Header;
        connDot.BackColor = Theme.Header;
        connText = Theme.Label("Not connected", Color.White, 9.5f); connText.Margin = new Padding(0);
        connBtn = Theme.Button("Connect", 104, delegate { ToggleConnection(); });
        connBtn.BackColor = Theme.Header; connBtn.ForeColor = Color.White;
        connBtn.FlatAppearance.BorderColor = Color.FromArgb(75, 85, 99);
        connBtn.FlatAppearance.MouseOverBackColor = Color.FromArgb(45, 50, 62);
        connBtn.FlatAppearance.MouseDownBackColor = Color.FromArgb(55, 61, 75);
        conn.Controls.Add(connDot); conn.Controls.Add(connText); conn.Controls.Add(connBtn);
        header.Controls.Add(conn);
        header.Resize += delegate { conn.Location = new Point(header.Width - conn.Width - 16, (header.Height - conn.Height) / 2); };

        // ---------- sidebar ----------
        var side = new FlowLayoutPanel();
        side.FlowDirection = FlowDirection.TopDown; side.WrapContents = false; side.AutoScroll = true;
        side.Dock = DockStyle.Fill; side.Padding = new Padding(14, 14, 0, 4);
        side.BackColor = Theme.Bg;

        // Pictures
        var pics = new Card("Pictures", CardW);
        var picRow = new FlowLayoutPanel(); picRow.AutoSize = true; picRow.Margin = new Padding(0); picRow.WrapContents = false;
        picRow.Controls.Add(Theme.Button("+  Pictures", 108, delegate { AddPictures(); }, true));
        picRow.Controls.Add(Theme.Button("Aa  Text", 92, delegate { AddText(); }, true));
        var clr = Theme.Button("Clear", Inner - 212, delegate { ClearSheet(); }); clr.Margin = new Padding(0, 3, 0, 3);
        picRow.Controls.Add(clr);
        pics.Controls.Add(picRow);
        pics.Controls.Add(Theme.Wrap("Or drag files onto the sheet. Text and transparent PNGs are cut around their shape.", Inner, 34));
        side.Controls.Add(pics);

        // Paper
        var paper = new Card("Paper", CardW);
        paperSeg = new Segmented(Inner, "Sticker sheet 4x7", "Photo paper 6x4");
        paperSeg.Changed += delegate { ChangePaper(paperSeg.SelectedIndex == 0 ? Media.Sticker4x7 : Media.Photo4x6); };
        paper.Controls.Add(paperSeg);
        paperNote = Theme.Wrap("", Inner, 20);
        paper.Controls.Add(paperNote);
        side.Controls.Add(paper);

        // Cutting & layout
        var cut = new Card("Cutting and layout", CardW);
        cutSeg = new Segmented(Inner, "No cut", "Shape", "Box");
        cutSeg.SelectedIndex = 1;
        cutSeg.Changed += delegate { ScheduleOverlay(); };
        cut.Controls.Add(cutSeg);
        offset = Theme.Number(0, 15, 2, 0.5m); spacing = Theme.Number(0, 20, 2, 0.5m); margin = Theme.Number(0, 20, 3, 0.5m);
        cut.Controls.Add(Theme.Row("Border offset (mm)", offset, Inner - 82));
        cut.Controls.Add(Theme.Row("Gap between stickers (mm)", spacing, Inner - 82));
        cut.Controls.Add(Theme.Row("Edge margin (mm)", margin, Inner - 82));
        allowRotate.Text = "Rotate pieces to fit better"; allowRotate.Checked = true; allowRotate.AutoSize = true;
        allowRotate.ForeColor = Theme.Text; allowRotate.Margin = new Padding(0, 4, 0, 6);
        cut.Controls.Add(allowRotate);
        var nestRow = new FlowLayoutPanel(); nestRow.AutoSize = true; nestRow.Margin = new Padding(0); nestRow.WrapContents = false;
        nestRow.Controls.Add(Theme.Button("Auto-nest", Inner / 2 - 3, delegate { AutoNest(); }));
        var fill = Theme.Button("Fill with copies", Inner - Inner / 2 - 3, delegate { FillCopies(); }); fill.Margin = new Padding(0, 3, 0, 3);
        nestRow.Controls.Add(fill);
        cut.Controls.Add(nestRow);
        side.Controls.Add(cut);

        // Selected picture
        selCard = new Card("Selected picture", CardW);
        widthMm = Theme.Number(3, 400, 50, 0.5m);
        widthMm.ValueChanged += delegate { WidthEdited(); };
        selCard.Controls.Add(Theme.Row("Width (mm)", widthMm, Inner - 82));
        sizeLabel = Theme.Wrap("", Inner, 20);
        selCard.Controls.Add(sizeLabel);
        editTextBtn = Theme.Button("Edit text...", Inner, delegate { if (canvas.Selected != null) EditText(canvas.Selected); });
        editTextBtn.Margin = new Padding(0, 3, 0, 3); editTextBtn.Visible = false;
        selCard.Controls.Add(editTextBtn);
        int b3 = (Inner - 12) / 3;
        var r1 = new FlowLayoutPanel(); r1.AutoSize = true; r1.Margin = new Padding(0); r1.WrapContents = false;
        r1.Controls.Add(Theme.Button("Rotate", b3, delegate { RotateSel(); }));
        r1.Controls.Add(Theme.Button("Duplicate", b3, delegate { DuplicateSel(); }));
        var del = Theme.Button("Delete", Inner - 2 * b3 - 12, delegate { DeleteSel(); }); del.ForeColor = Theme.Danger;
        del.Margin = new Padding(0, 3, 0, 3);
        r1.Controls.Add(del);
        selCard.Controls.Add(r1);
        var r2 = new FlowLayoutPanel(); r2.AutoSize = true; r2.Margin = new Padding(0); r2.WrapContents = false;
        r2.Controls.Add(Theme.Button("Fit to sheet", Inner / 2 - 3, delegate { FitSel(false); }));
        var fs = Theme.Button("Fill sheet (crop)", Inner - Inner / 2 - 3, delegate { FitSel(true); }); fs.Margin = new Padding(0, 3, 0, 3);
        r2.Controls.Add(fs);
        selCard.Controls.Add(r2);
        side.Controls.Add(selCard);

        // Print
        var print = new Card("Print", CardW);
        copies = Theme.Number(1, 20, 1, 1);
        print.Controls.Add(Theme.Row("Copies", copies, Inner - 82));
        printBtn = Theme.Button("Print", Inner, delegate { DoPrint(); }, true);
        printBtn.Height = 44; printBtn.Font = new Font("Segoe UI", 11f, FontStyle.Bold); printBtn.Margin = new Padding(0, 6, 0, 3);
        print.Controls.Add(printBtn);
        resumeBtn = Theme.Button("Clear printer error", Inner, delegate { ClearError(); });
        resumeBtn.ForeColor = Theme.Warn; resumeBtn.Margin = new Padding(0, 3, 0, 0); resumeBtn.Visible = false;
        print.Controls.Add(resumeBtn);
        print.Margin = new Padding(0);
        var printHost = new Panel(); printHost.Dock = DockStyle.Bottom; printHost.BackColor = Theme.Bg; printHost.Padding = new Padding(14, 8, 0, 14);
        print.Location = new Point(14, 8);
        printHost.Controls.Add(print);
        EventHandler fitPrint = delegate { printHost.Height = print.Height + 22; };
        print.SizeChanged += fitPrint; fitPrint(null, null);
        var sideOuter = new Panel(); sideOuter.Dock = DockStyle.Left; sideOuter.Width = CardW + 36; sideOuter.BackColor = Theme.Bg;
        sideOuter.Controls.Add(side); sideOuter.Controls.Add(printHost);

        // ---------- status bar + log ----------
        var bar = new Panel(); bar.Dock = DockStyle.Bottom; bar.Height = 30; bar.BackColor = Color.White;
        bar.Paint += delegate(object s, PaintEventArgs e) { using (var p = new Pen(Theme.Border)) e.Graphics.DrawLine(p, 0, 0, bar.Width, 0); };
        status = Theme.Label("Add pictures to start.", Theme.Text, 9f);
        status.AutoSize = false; status.Dock = DockStyle.Fill; status.TextAlign = ContentAlignment.MiddleLeft; status.Padding = new Padding(12, 0, 0, 0);
        var logLink = new LinkLabel(); logLink.Text = "Show log"; logLink.AutoSize = false; logLink.Width = 80; logLink.Dock = DockStyle.Right;
        logLink.TextAlign = ContentAlignment.MiddleCenter; logLink.LinkColor = Theme.Muted; logLink.ActiveLinkColor = Theme.Accent; logLink.LinkBehavior = LinkBehavior.HoverUnderline;
        logLink.Click += delegate { log.Visible = !log.Visible; logLink.Text = log.Visible ? "Hide log" : "Show log"; };
        bar.Controls.Add(status); bar.Controls.Add(logLink);

        log.Multiline = true; log.ScrollBars = ScrollBars.Vertical; log.ReadOnly = true; log.Visible = false;
        log.Dock = DockStyle.Bottom; log.Height = 130; log.Font = new Font("Consolas", 8.5f);
        log.BorderStyle = BorderStyle.None; log.BackColor = Color.FromArgb(250, 250, 251);

        canvas.Dock = DockStyle.Fill;
        Controls.Add(canvas); Controls.Add(sideOuter); Controls.Add(log); Controls.Add(bar); Controls.Add(header);

        // ---------- wiring ----------
        foreach (var n in new[] { offset, spacing, margin }) n.ValueChanged += delegate { ScheduleOverlay(); };
        canvas.LayoutChanged += delegate { ScheduleOverlay(); };
        canvas.SelectionChanged += SelectionChanged;
        canvas.FilesDropped += DroppedFiles;
        canvas.LayoutChanged += MarkDirty;
        foreach (var n in new[] { offset, spacing, margin }) n.ValueChanged += delegate { MarkDirty(); };
        cutSeg.Changed += MarkDirty; paperSeg.Changed += MarkDirty;
        allowRotate.CheckedChanged += delegate { MarkDirty(); };
        canvas.ItemDoubleClicked += delegate(Item it) { if (it.P.Text != null) EditText(it); };
        canvas.DeleteSelected = DeleteSel; canvas.DuplicateSelected = DuplicateSel; canvas.RotateSelected = RotateSel;
        overlayTimer.Interval = 200;
        overlayTimer.Tick += delegate { overlayTimer.Stop(); RebuildOverlay(); };

        link.Log = AddLog;
        link.Changed += delegate { if (IsHandleCreated) BeginInvoke((Action)ShowConnection); };
        Shown += delegate { link.Connect(); };
        FormClosing += delegate(object s, FormClosingEventArgs e)
        {
            if (!ConfirmDiscard()) { e.Cancel = true; return; }
            link.Dispose();
        };

        ChangePaper(media);
        SelectionChanged();
        ShowConnection();
        dirty = false;
        if (openPath != null) Shown += delegate { LoadProjectFile(openPath); };
        UpdateTitle();
    }

    Button HeaderButton(string text, int w, EventHandler click, string tip)
    {
        var b = Theme.Button(text, w, click);
        b.Height = 34; b.Margin = new Padding(0);
        b.BackColor = Theme.Header; b.ForeColor = Color.White;
        b.FlatAppearance.BorderColor = Color.FromArgb(75, 85, 99);
        b.FlatAppearance.MouseOverBackColor = Color.FromArgb(45, 50, 62);
        b.FlatAppearance.MouseDownBackColor = Color.FromArgb(55, 61, 75);
        tips.SetToolTip(b, tip);
        return b;
    }

    // ---------- projects ----------
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.S)) { SaveProject(false); return true; }
        if (keyData == (Keys.Control | Keys.Shift | Keys.S)) { SaveProject(true); return true; }
        if (keyData == (Keys.Control | Keys.O)) { OpenProject(); return true; }
        if (keyData == (Keys.Control | Keys.N)) { NewProject(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    void MarkDirty()
    {
        if (updating || dirty) return;
        dirty = true; UpdateTitle();
    }

    void UpdateTitle()
    {
        string name = projectPath != null ? Path.GetFileNameWithoutExtension(projectPath) : "Untitled";
        Text = name + (dirty ? " *" : "") + " - LienePrint";
    }

    // true = go ahead (saved, discarded, or nothing to lose)
    bool ConfirmDiscard()
    {
        if (!dirty || (canvas.Items.Count == 0 && projectPath == null)) return true;
        string name = projectPath != null ? Path.GetFileNameWithoutExtension(projectPath) : "this sheet";
        var r = MessageBox.Show(this, "Save changes to " + name + "?", "LienePrint", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        if (r == DialogResult.Cancel) return false;
        if (r == DialogResult.Yes) return SaveProject(false);
        return true;
    }

    void NewProject()
    {
        if (!ConfirmDiscard()) return;
        updating = true;
        try { canvas.Items.Clear(); canvas.Selected = null; canvas.NotifyChanged(); }
        finally { updating = false; }
        projectPath = null; dirty = false; UpdateTitle();
        SelectionChanged();
        SetStatus("New sheet.");
    }

    void OpenProject()
    {
        if (!ConfirmDiscard()) return;
        using (var d = new OpenFileDialog())
        {
            d.Title = "Open project"; d.Filter = Project.Filter + "|All files|*.*";
            d.InitialDirectory = ProjectFolder();
            if (d.ShowDialog(this) == DialogResult.OK) LoadProjectFile(d.FileName);
        }
    }

    void DroppedFiles(string[] files)
    {
        if (files.Length == 1 && files[0].EndsWith(Project.Ext, StringComparison.OrdinalIgnoreCase))
        {
            if (ConfirmDiscard()) LoadProjectFile(files[0]);
            return;
        }
        LoadFiles(files);
    }

    void LoadProjectFile(string path)
    {
        ProjectData p;
        Cursor = Cursors.WaitCursor;
        try { p = Project.Load(path); }
        catch (Exception ex)
        {
            Cursor = Cursors.Default;
            MessageBox.Show(this, "Could not open " + Path.GetFileName(path) + ":\r\n" + ex.Message, "Open project", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        updating = true;
        try
        {
            // empty the sheet first so switching paper doesn't rescale the loaded pictures
            canvas.Items.Clear(); canvas.Selected = null;
            paperSeg.SelectedIndex = p.Paper == Media.Photo4x6 ? 1 : 0;
            if (media != p.Paper) ChangePaper(p.Paper);
            cutSeg.SelectedIndex = (int)p.Cut;
            offset.Value = Clamp(offset, p.OffsetMm); spacing.Value = Clamp(spacing, p.SpacingMm); margin.Value = Clamp(margin, p.MarginMm);
            allowRotate.Checked = p.AllowRotate;
            canvas.Items.AddRange(p.Items);
            foreach (var it in p.Items) if (it.P.Text != null) { lastText = it.P.Text.Clone(); }
            canvas.NotifyChanged();
        }
        finally { updating = false; Cursor = Cursors.Default; }
        projectPath = path; dirty = false; UpdateTitle();
        SelectionChanged(); ScheduleOverlay();
        SetStatus("Opened " + Path.GetFileName(path) + " (" + p.Items.Count + " picture" + (p.Items.Count == 1 ? "" : "s") + ").");
    }

    static decimal Clamp(NumericUpDown n, double v) { return Math.Max(n.Minimum, Math.Min(n.Maximum, (decimal)v)); }

    bool SaveProject(bool saveAs)
    {
        string path = projectPath;
        if (saveAs || path == null)
        {
            using (var d = new SaveFileDialog())
            {
                d.Title = "Save project"; d.Filter = Project.Filter; d.DefaultExt = Project.Ext; d.AddExtension = true;
                d.InitialDirectory = projectPath != null ? Path.GetDirectoryName(projectPath) : ProjectFolder();
                d.FileName = projectPath != null ? Path.GetFileName(projectPath) : "My stickers" + Project.Ext;
                if (d.ShowDialog(this) != DialogResult.OK) return false;
                path = d.FileName;
            }
        }
        var p = new ProjectData();
        p.Paper = media;
        p.Cut = (CutMode)cutSeg.SelectedIndex;
        p.OffsetMm = (double)offset.Value; p.SpacingMm = (double)spacing.Value; p.MarginMm = (double)margin.Value;
        p.AllowRotate = allowRotate.Checked;
        p.Items.AddRange(canvas.Items);
        Cursor = Cursors.WaitCursor;
        try { Project.Save(path, p); }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Could not save the project:\r\n" + ex.Message, "Save project", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        finally { Cursor = Cursors.Default; }
        projectPath = path; dirty = false; UpdateTitle();
        SetStatus("Saved " + Path.GetFileName(path) + ".");
        return true;
    }

    // Documents\LienePrint projects (created on first use)
    static string ProjectFolder()
    {
        string d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "LienePrint projects");
        try { Directory.CreateDirectory(d); } catch { }
        return d;
    }

    // ---------- connection ----------
    void ToggleConnection()
    {
        if (link.Wanted)
        {
            if (printing) { MessageBox.Show(this, "Wait for the current print to finish."); return; }
            link.Disconnect();
        }
        else link.Connect();
    }

    void ShowConnection()
    {
        Color c;
        switch (link.State)
        {
            case LinkState.Ready: c = Theme.Ok; break;
            case LinkState.Busy: c = Color.FromArgb(59, 130, 246); break;
            case LinkState.Attention: c = Theme.Warn; break;
            case LinkState.Connecting: c = Color.FromArgb(156, 163, 175); break;
            case LinkState.NotFound: c = Theme.Danger; break;
            default: c = Color.FromArgb(107, 114, 128); break;
        }
        connDot.Color = c;
        connText.Text = link.Detail;
        connBtn.Text = link.Wanted ? "Disconnect" : "Connect";
        resumeBtn.Visible = link.State == LinkState.Attention;
        connBtn.Location = new Point(conn.Width - connBtn.Width, (conn.Height - connBtn.Height) / 2);
        int tw = connText.PreferredWidth;
        connText.Location = new Point(connBtn.Left - 14 - tw, (conn.Height - connText.PreferredHeight) / 2);
        connDot.Location = new Point(connText.Left - connDot.Width - 6, (conn.Height - connDot.Height) / 2);
    }

    void ClearError()
    {
        RunPrinter(delegate
        {
            link.Use(delegate(Printer p) { return p.Call("resume-printer", new Dictionary<string, object>()); });
            Thread.Sleep(1500);
            SetStatus("Sent \"clear error\" to the printer.");
        });
    }

    // ---------- helpers ----------
    void AddLog(string s)
    {
        if (InvokeRequired) { BeginInvoke((Action)(() => AddLog(s))); return; }
        if (s.Length > 600) s = s.Substring(0, 600) + "...";
        log.AppendText(s + Environment.NewLine);
    }

    void SetStatus(string s)
    {
        if (InvokeRequired) { BeginInvoke((Action)(() => SetStatus(s))); return; }
        status.Text = s;
    }

    LayoutSettings Settings()
    {
        var s = new LayoutSettings();
        s.PageW = media.W; s.PageH = media.H;
        s.Cut = media.CanCut ? (CutMode)cutSeg.SelectedIndex : CutMode.None;
        s.OffsetMm = (double)offset.Value; s.SpacingMm = (double)spacing.Value; s.MarginMm = (double)margin.Value;
        s.AllowRotate = allowRotate.Checked;
        return s;
    }

    void ChangePaper(Media m)
    {
        var old = media;
        media = m;
        if (old != null && (old.W != m.W || old.H != m.H) && canvas.Items.Count > 0)
        {
            float f = Math.Min((float)m.W / old.W, (float)m.H / old.H);
            foreach (var it in canvas.Items) { it.X *= f; it.Y *= f; it.Scale *= f; }
        }
        canvas.PageW = m.W; canvas.PageH = m.H;
        cutSeg.Enabled = m.CanCut; offset.Enabled = m.CanCut;
        paperNote.Text = m.CanCut ? "Prints and cuts."
                                  : "Print only - the cutter can't take 6x4 paper.";
        canvas.NotifyChanged();
        SelectionChanged();
    }

    void ScheduleOverlay() { overlayTimer.Stop(); overlayTimer.Start(); }

    void RebuildOverlay()
    {
        var s = Settings();
        Bitmap ov = null;
        if (s.Cut != CutMode.None && canvas.Items.Count > 0)
        {
            bool off;
            var mask = LayoutOps.CutMask(canvas.Items, s, out off);
            ov = LayoutOps.OutlineBitmap(mask, s.PageW, s.PageH, 3);
        }
        var old = canvas.Overlay; canvas.Overlay = ov; if (old != null) old.Dispose();
        canvas.Invalidate();
    }

    // ---------- pictures ----------
    void AddPictures()
    {
        using (var d = new OpenFileDialog())
        {
            d.Multiselect = true;
            d.Title = "Add pictures";
            d.Filter = "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff;*.webp|All files|*.*";
            d.InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            if (d.ShowDialog(this) == DialogResult.OK) LoadFiles(d.FileNames);
        }
    }

    void ClearSheet()
    {
        if (canvas.Items.Count == 0) return;
        if (MessageBox.Show(this, "Remove all pictures from the sheet?", "Clear sheet", MessageBoxButtons.OKCancel) != DialogResult.OK) return;
        canvas.Items.Clear(); canvas.Selected = null; canvas.NotifyChanged();
        SetStatus("Sheet cleared.");
    }

    void LoadFiles(string[] files)
    {
        var s = Settings();
        var fresh = new List<Item>();
        var errors = new List<string>();
        Cursor = Cursors.WaitCursor;
        try
        {
            foreach (var f in files)
            {
                try
                {
                    var it = new Item(); it.P = Pic.Load(f);
                    LayoutOps.DefaultSize(it, s);
                    fresh.Add(it);
                }
                catch (Exception ex) { errors.Add(Path.GetFileName(f) + ": " + ex.Message); }
            }
            if (fresh.Count == 0) { if (errors.Count > 0) MessageBox.Show(this, string.Join("\r\n", errors), "Could not open"); return; }

            int failed;
            if (!media.CanCut && canvas.Items.Count == 0 && fresh.Count == 1)
            {
                // turn a landscape photo to match the portrait paper instead of cropping a third of it away
                if (s.AllowRotate && (fresh[0].P.Src.Width > fresh[0].P.Src.Height) != (s.PageW > s.PageH)) fresh[0].Rot = 1;
                LayoutOps.FitPage(fresh[0], s, true);
                failed = 0;
            }
            else failed = LayoutOps.PlaceNew(canvas.Items, fresh, s);
            if (failed > 0)
            {
                int k = 0;
                foreach (var it in fresh) if (it.X == 0 && it.Y == 0) { it.X = 20 + 30 * k; it.Y = 20 + 30 * k; k++; }
            }
            canvas.Items.AddRange(fresh);
            canvas.Selected = fresh[fresh.Count - 1];
            canvas.NotifyChanged();
            string msg = "Added " + fresh.Count + " picture" + (fresh.Count == 1 ? "." : "s.");
            if (failed > 0) msg += " " + failed + " didn't fit in the free space - resize them or use Auto-nest.";
            if (errors.Count > 0) msg += " " + errors.Count + " file(s) could not be opened.";
            SetStatus(msg);
            if (errors.Count > 0) MessageBox.Show(this, string.Join("\r\n", errors), "Some files could not be opened");
        }
        finally { Cursor = Cursors.Default; }
    }

    void AddText()
    {
        var start = lastText != null ? lastText.Clone() : new TextSpec();
        using (var d = new TextDialog(start, false))
        {
            if (d.ShowDialog(this) != DialogResult.OK) return;
            lastText = d.Spec.Clone();
            var it = new Item(); it.P = TextRender.MakePic(d.Spec);
            it.Scale = TextRender.ScaleFor(d.Spec);
            var s = Settings();
            if (it.W > s.PageW - 2 * s.MarginPx) it.Scale *= (s.PageW - 2 * s.MarginPx) / it.W;  // too wide for the sheet
            if (LayoutOps.PlaceNew(canvas.Items, new List<Item> { it }, s) > 0) { it.X = 20; it.Y = 20; SetStatus("Added text, but it didn't fit in the free space - move or resize things."); }
            else SetStatus("Added text. Double-click it to edit.");
            canvas.Items.Add(it); canvas.Selected = it; canvas.NotifyChanged();
        }
    }

    // Edits a label; every copy of the same label on the sheet is updated too.
    void EditText(Item item)
    {
        var spec = item.P.Text.Clone();
        spec.SizeMm = Math.Round(item.Scale * TextRender.EmPx / Units.MmToPx(1) * 2) / 2;
        using (var d = new TextDialog(spec, true))
        {
            if (d.ShowDialog(this) != DialogResult.OK) return;
            lastText = d.Spec.Clone();
            var oldPic = item.P;
            var pic = TextRender.MakePic(d.Spec);
            float scale = TextRender.ScaleFor(d.Spec);
            int n = 0;
            foreach (var it in canvas.Items)
            {
                if (it.P != oldPic) continue;
                float cx = it.X + it.W / 2, cy = it.Y + it.H / 2;
                it.P = pic; it.Scale = scale;
                it.X = cx - it.W / 2; it.Y = cy - it.H / 2;
                n++;
            }
            canvas.NotifyChanged(); SelectionChanged();
            SetStatus(n > 1 ? "Updated " + n + " copies of the label. Use Auto-nest if they now overlap." : "Text updated.");
        }
    }

    void AutoNest()
    {
        if (canvas.Items.Count == 0) return;
        Cursor = Cursors.WaitCursor;
        try
        {
            int failed = LayoutOps.NestAll(canvas.Items, Settings());
            canvas.NotifyChanged(); SelectionChanged();
            SetStatus(failed == 0 ? "Packed " + canvas.Items.Count + " picture(s)."
                                  : failed + " picture(s) didn't fit and were left where they were. Make them smaller or remove some.");
        }
        finally { Cursor = Cursors.Default; }
    }

    void FillCopies()
    {
        if (canvas.Items.Count == 0) return;
        var templates = new List<Item>();
        if (canvas.Selected != null) templates.Add(canvas.Selected);
        else
        {
            var seen = new HashSet<Pic>();
            foreach (var it in canvas.Items) if (seen.Add(it.P)) templates.Add(it);
        }
        Cursor = Cursors.WaitCursor;
        try
        {
            int added = LayoutOps.FillWithCopies(canvas.Items, templates, Settings(), 300);
            canvas.NotifyChanged(); SelectionChanged();
            SetStatus("Added " + added + " cop" + (added == 1 ? "y" : "ies") + ". " + canvas.Items.Count + " on the sheet." +
                      (canvas.Selected != null ? "" : " (Select one picture first to fill with only that one.)"));
        }
        finally { Cursor = Cursors.Default; }
    }

    // ---------- selected picture ----------
    void SelectionChanged()
    {
        var sel = canvas.Selected;
        for (int i = 1; i < selCard.Controls.Count; i++) selCard.Controls[i].Enabled = sel != null;
        updating = true;
        if (sel != null)
        {
            decimal w = (decimal)Units.PxToMm(sel.W);
            widthMm.Value = Math.Max(widthMm.Minimum, Math.Min(widthMm.Maximum, Math.Round(w, 1)));
            sizeLabel.Text = SizeText(sel);
        }
        else sizeLabel.Text = "Click a picture on the sheet to select it.";
        editTextBtn.Visible = sel != null && sel.P.Text != null;
        updating = false;
    }

    static string SizeText(Item sel)
    {
        return string.Format("{0:0.0} x {1:0.0} mm  -  {2}", Units.PxToMm(sel.W), Units.PxToMm(sel.H), sel.P.Name);
    }

    void WidthEdited()
    {
        if (updating || canvas.Selected == null) return;
        var sel = canvas.Selected;
        float cx = sel.X + sel.W / 2, cy = sel.Y + sel.H / 2;
        sel.Scale = Units.MmToPx((double)widthMm.Value) / sel.SrcW;
        sel.X = cx - sel.W / 2; sel.Y = cy - sel.H / 2;
        sizeLabel.Text = SizeText(sel);
        canvas.NotifyChanged();
    }

    void RotateSel()
    {
        var sel = canvas.Selected; if (sel == null) return;
        float cx = sel.X + sel.W / 2, cy = sel.Y + sel.H / 2;
        sel.Rot = (sel.Rot + 1) % 4;
        sel.X = cx - sel.W / 2; sel.Y = cy - sel.H / 2;
        canvas.NotifyChanged(); SelectionChanged();
    }

    void DuplicateSel()
    {
        var sel = canvas.Selected; if (sel == null) return;
        var c = sel.Clone();
        if (LayoutOps.PlaceNew(canvas.Items, new List<Item> { c }, Settings()) > 0) { c.X = sel.X + 40; c.Y = sel.Y + 40; }
        canvas.Items.Add(c); canvas.Selected = c; canvas.NotifyChanged();
    }

    void DeleteSel()
    {
        var sel = canvas.Selected; if (sel == null) return;
        canvas.Items.Remove(sel); canvas.Selected = null; canvas.NotifyChanged();
    }

    void FitSel(bool cover)
    {
        var sel = canvas.Selected; if (sel == null) return;
        LayoutOps.FitPage(sel, Settings(), cover);
        canvas.NotifyChanged(); SelectionChanged();
    }

    // ---------- printing ----------
    void RunPrinter(Action work)
    {
        if (!link.Wanted) link.Connect();
        printBtn.Enabled = false; resumeBtn.Enabled = false; printing = true;
        var t = new Thread(delegate()
        {
            try { work(); }
            catch (Exception ex) { SetStatus("Error: " + ex.Message); AddLog("ERROR " + ex.Message); }
            finally
            {
                link.Poke();
                BeginInvoke((Action)delegate { printBtn.Enabled = true; resumeBtn.Enabled = true; printing = false; });
            }
        });
        t.IsBackground = true; t.Start();
    }

    void DoPrint()
    {
        if (canvas.Items.Count == 0) { MessageBox.Show(this, "Add some pictures first.", "Print"); return; }
        var s = Settings();
        Bitmap page = null; byte[] jpg, plt = null;
        Cursor = Cursors.WaitCursor;
        try
        {
            page = LayoutOps.RenderPage(canvas.Items, s.PageW, s.PageH);
            jpg = LayoutOps.Jpeg(page);
            if (s.Cut != CutMode.None)
            {
                bool off;
                var mask = LayoutOps.CutMask(canvas.Items, s, out off);
                if (off && MessageBox.Show(this, "Some cut lines touch or run off the edge of the sheet. Print anyway?",
                        "Cut lines", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
                using (var mb = LayoutOps.MaskToBitmap(mask, s.PageW, s.PageH)) plt = LayoutOps.Plt(mb, media.Type);
            }
        }
        catch (Exception ex) { MessageBox.Show(this, "Could not prepare the print: " + ex.Message); return; }
        finally { Cursor = Cursors.Default; if (page != null) page.Dispose(); }

        var m = media; int n = (int)copies.Value;
        SetStatus("Connecting to the printer...");
        RunPrinter(delegate
        {
            int id = link.Use(delegate(Printer pr) { return JobSender.Send(pr, m, jpg, plt, n, SetStatus); });
            SetStatus("Job " + id + " sent. Printing...");
            for (int i = 0; i < 900; i++)
            {
                Thread.Sleep(2000);
                var r = link.Use(delegate(Printer pr)
                {
                    pr.Quiet = true;
                    try { return pr.Call("get-job-info", new Dictionary<string, object> { { "job-id", id } }); }
                    finally { pr.Quiet = false; }
                });
                var arr = r["result"] as ArrayList;
                var info = arr != null && arr.Count > 0 ? arr[0] as Dictionary<string, object> : null;
                if (info == null) { SetStatus("Job " + id + " finished."); return; }
                int state = Convert.ToInt32(info["job-state"]);
                if (state == 9) { SetStatus("Job " + id + " done."); return; }
                if (state == 7 || state == 8)
                {
                    SetStatus("Job " + id + " was stopped by the printer (reason " + info["job-state-reason"] + "). Check the paper, then \"Clear printer error\".");
                    return;
                }
                string extra = info.ContainsKey("cutting-progress") && info.ContainsKey("cut-contours") && Convert.ToInt32(info["cut-contours"]) > 0
                    ? ", cutting " + info["cutting-progress"] + "/" + info["cut-contours"] : "";
                SetStatus("Job " + id + ": printing (stage " + info["job-sub-state"] + extra + ")");
            }
        });
    }
}
