// LienePrint - offline print + cut tool for the Liene DHP700 (Hannto "perilla") printer.
// Talks to the printer over USB using the vendor's own DLLs from the installed Liene Photo folder.
// Contains no network code at all.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

static class Program
{
    public static string FindVendorDir()
    {
        string[] dirs = {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Liene Photo"),
            @"C:\Program Files\Liene Photo",
            AppDomain.CurrentDomain.BaseDirectory };
        foreach (var d in dirs)
            if (File.Exists(Path.Combine(d, "ht_device_usb_core.dll")) && File.Exists(Path.Combine(d, "ht_plt_core.dll"))) return d;
        return null;
    }

    static int Query(string outFile, Action<Printer> work)
    {
        var sb = new StringBuilder();
        try
        {
            using (var pr = new Printer()) { pr.Log = s => sb.AppendLine(s); pr.Open(); work(pr); }
        }
        catch (Exception ex) { sb.AppendLine("ERROR " + ex.Message); }
        File.WriteAllText(outFile, sb.ToString());
        return 0;
    }

    [STAThread]
    static int Main(string[] args)
    {
        string vendor = FindVendorDir();
        if (vendor == null)
        {
            MessageBox.Show("Liene Photo is not installed (needed for its printer DLLs).", "LienePrint");
            return 1;
        }
        Native.SetDllDirectory(vendor);
        // The vendor cut DLL writes a "logs" folder into the current directory; keep it out of the program folder.
        try
        {
            string work = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LienePrint");
            Directory.CreateDirectory(work);
            Environment.CurrentDirectory = work;
        }
        catch { }

        // Test helpers (no window):
        //   --status <out>                 device info + state
        //   --props <out> name...          get-prop each name
        //   --resume <out>                 clear a stopped printer
        //   --dryrun <outdir> <sticker|photo> <none|shape|box> <fill:0|1> <image>...   layout only, no printing
        if (args.Length >= 2 && args[0] == "--status")
            return Query(args[1], pr =>
            {
                pr.CallRaw("get-prop", new object[] { "device-info", "mac-address", "auto-off-interval" });
                pr.CallRaw("get-prop", new object[] { "printer-state", "printer-sub-state", "printer-state-alerts" });
            });
        if (args.Length >= 3 && args[0] == "--props")
            return Query(args[1], pr =>
            {
                for (int i = 2; i < args.Length; i++) pr.CallRaw("get-prop", new object[] { args[i] });
            });
        if (args.Length >= 2 && args[0] == "--resume")
            return Query(args[1], pr =>
            {
                pr.CallRaw("resume-printer", new Dictionary<string, object>());
                Thread.Sleep(1500);
                pr.CallRaw("get-prop", new object[] { "printer-state", "printer-sub-state", "printer-state-alerts" });
            });
        if (args.Length >= 6 && args[0] == "--dryrun") return DryRun(args);

        Application.EnableVisualStyles();
        string open = args.Length == 1 && File.Exists(args[0]) ? Path.GetFullPath(args[0]) : null;   // double-clicked .lieneprint
        Application.Run(new MainForm(open));
        return 0;
    }

    static int DryRun(string[] a)
    {
        string outDir = a[1];
        Directory.CreateDirectory(outDir);
        var log = new StringBuilder();
        try
        {
            Media m = a[2] == "photo" ? Media.Photo4x6 : Media.Sticker4x7;
            var s = new LayoutSettings();
            s.PageW = m.W; s.PageH = m.H;
            s.Cut = !m.CanCut || a[3] == "none" ? CutMode.None : a[3] == "box" ? CutMode.Box : CutMode.Shape;
            var items = new List<Item>();
            var t0 = DateTime.Now;
            for (int i = 5; i < a.Length; i++)
            {
                var it = new Item(); it.P = Pic.Load(a[i]);
                LayoutOps.DefaultSize(it, s);
                it.Scale *= 0.6f; // smaller stickers so nesting has something to do
                items.Add(it);
            }
            int failed = LayoutOps.NestAll(items, s);
            log.AppendLine("nested " + items.Count + " failed " + failed + " in " + (DateTime.Now - t0).TotalMilliseconds + " ms");
            if (a[4] == "1")
            {
                t0 = DateTime.Now;
                int added = LayoutOps.FillWithCopies(items, new List<Item>(items), s, 300);
                log.AppendLine("fill added " + added + " in " + (DateTime.Now - t0).TotalMilliseconds + " ms");
            }
            foreach (var it in items)
                log.AppendLine(string.Format("{0} rot={1} x={2:0} y={3:0} w={4:0} h={5:0}", it.P.Name, it.Rot, it.X, it.Y, it.W, it.H));

            using (var page = LayoutOps.RenderPage(items, s.PageW, s.PageH))
            {
                File.WriteAllBytes(Path.Combine(outDir, "page.jpg"), LayoutOps.Jpeg(page));
                if (s.Cut != CutMode.None)
                {
                    bool off;
                    var mask = LayoutOps.CutMask(items, s, out off);
                    log.AppendLine("cut off page: " + off);
                    using (var mb = LayoutOps.MaskToBitmap(mask, s.PageW, s.PageH))
                    {
                        mb.Save(Path.Combine(outDir, "mask.png"), ImageFormat.Png);
                        byte[] plt = LayoutOps.Plt(mb, m.Type);
                        File.WriteAllBytes(Path.Combine(outDir, "cut.plt"), plt);
                        log.AppendLine("plt bytes " + plt.Length);
                    }
                    using (var ov = LayoutOps.OutlineBitmap(mask, s.PageW, s.PageH, 3))
                    using (var prev = new Bitmap(page))
                    {
                        using (var g = Graphics.FromImage(prev)) g.DrawImage(ov, 0, 0);
                        prev.Save(Path.Combine(outDir, "preview.png"), ImageFormat.Png);
                    }
                }
            }
            log.AppendLine("ok");
        }
        catch (Exception ex) { log.AppendLine("ERROR " + ex); }
        File.WriteAllText(Path.Combine(outDir, "log.txt"), log.ToString());
        return 0;
    }
}
