// LienePrint - offline print + cut tool for the Liene DHP700 (Hannto "perilla") printer.
// Talks to the printer over USB using the vendor's own DLLs from the installed Liene Photo folder.
// Contains no network code at all.
//
// Protocol (captured from the vendor PC app):
//   command : "cmd json\n" + {"method":...,"params":...,"id":N}   -> JSON reply
//   data    : "cmd data EXTLEN=<n>\n" + <job id, 4 bytes LE> + <n bytes>   -> "cmd data EXTLEN=<n> OK\r\n"
//   job     : combo-job [print-job, cut-job]; payload = cut file (PLT) followed by the JPEG.
//
// Media codes (from the Android app): size 5012 = 4x6, 5013 = 4x7 sticker sheet;
// type 2010 = 4x6 photo paper, 2030 = 4x7 sticker film. 300 dpi.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

static class Native
{
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool SetDllDirectory(string path);

    const string U = "ht_device_usb_core.dll";
    const string P = "ht_plt_core.dll";
    const CallingConvention C = CallingConvention.Cdecl;

    [DllImport(U, CallingConvention = C)] public static extern IntPtr usb_core_create_instance();
    [DllImport(U, CallingConvention = C)] public static extern void usb_core_destroy_instance(IntPtr h);
    [DllImport(U, CallingConvention = C)] public static extern int usb_core_open_by_vid_pid(IntPtr h, ushort vid, ushort pid);
    [DllImport(U, CallingConvention = C)] public static extern int usb_core_close(IntPtr h);
    [DllImport(U, CallingConvention = C)] public static extern int usb_core_write(IntPtr h, int channel, byte[] data, int len, out int written, int timeoutMs);
    [DllImport(U, CallingConvention = C)] public static extern int usb_core_read_available(IntPtr h, int channel, int maxLen, out IntPtr buf, out int len, int timeoutMs);
    [DllImport(U, CallingConvention = C)] public static extern void usb_core_free_bytes(IntPtr p);

    [DllImport(P, CallingConvention = C, CharSet = CharSet.Ansi)]
    public static extern IntPtr plt_generate_from_file(string imagePath, string configJson, double dilation, double angle, int mediaType, double kp);
    [DllImport(P, CallingConvention = C)] public static extern void plt_free_string(IntPtr p);
}

class Media
{
    public string Name; public int Size; public int Type; public int W; public int H; public string Tray;
    public bool CanCut { get { return this != Photo4x6; } }
    public Media(string n, int s, int t, int w, int h, string tray) { Name = n; Size = s; Type = t; W = w; H = h; Tray = tray; }
    public override string ToString() { return Name; }
    public static readonly Media Photo4x6 = new Media("6x4 photo paper (no cutting)", 5012, 2010, 1200, 1800, "4x6");
    public static readonly Media Sticker4x7 = new Media("4x7 sticker sheet", 5013, 2030, 1200, 2100, "3x3");
}

class Printer : IDisposable
{
    const int CH = 2;
    const int CHUNK = 10215;
    IntPtr h = IntPtr.Zero;
    int nextId = 1;
    JavaScriptSerializer js = new JavaScriptSerializer();
    public Action<string> Log = delegate { };
    public bool Quiet;   // suppress logging (background status polls)

    public void Open()
    {
        h = Native.usb_core_create_instance();
        if (h == IntPtr.Zero) throw new Exception("Could not create USB instance.");
        int rc = Native.usb_core_open_by_vid_pid(h, 0x302C, 0x3101);
        if (rc < 0) throw new Exception("Printer not found or busy (code " + rc + "). Is it on, plugged in, and is the Liene Photo app closed?");
    }

    void Write(byte[] data)
    {
        int written;
        int rc = Native.usb_core_write(h, CH, data, data.Length, out written, 10000);
        if (rc < 0) throw new Exception("USB write failed (code " + rc + ")");
    }

    string ReadText(int timeoutMs)
    {
        var sb = new StringBuilder();
        DateTime end = DateTime.Now.AddMilliseconds(timeoutMs);
        while (DateTime.Now < end)
        {
            IntPtr buf; int len;
            Native.usb_core_read_available(h, CH, 65536, out buf, out len, 500);
            if (buf != IntPtr.Zero && len > 0)
            {
                byte[] b = new byte[len];
                Marshal.Copy(buf, b, 0, len);
                Native.usb_core_free_bytes(buf);
                sb.Append(Encoding.UTF8.GetString(b));
                string s = sb.ToString().TrimEnd();
                if (s.EndsWith("}") || s.EndsWith("OK") || s.Contains("ERR")) return s;
            }
            else Thread.Sleep(20);
        }
        if (sb.Length > 0) return sb.ToString();
        throw new Exception("Printer did not answer (timeout).");
    }

    public string CallRaw(string method, object prms)
    {
        var req = new Dictionary<string, object>();
        req["method"] = method; req["params"] = prms; req["id"] = nextId++;
        string json = js.Serialize(req);
        if (!Quiet) Log("> " + json);
        Write(Encoding.UTF8.GetBytes("cmd json\n" + json));
        string resp = ReadText(8000);
        if (!Quiet) Log("< " + resp);
        return resp;
    }

    public Dictionary<string, object> Call(string method, object prms)
    {
        string r = CallRaw(method, prms);
        var d = js.Deserialize<Dictionary<string, object>>(r);
        if (d.ContainsKey("error")) throw new Exception("Printer error: " + js.Serialize(d["error"]));
        return d;
    }

    public void SendData(int jobId, byte[] payload, Action<int> progress)
    {
        int off = 0;
        while (off < payload.Length)
        {
            int n = Math.Min(CHUNK, payload.Length - off);
            byte[] hdr = Encoding.ASCII.GetBytes("cmd data EXTLEN=" + n + "\n");
            byte[] pkt = new byte[hdr.Length + 4 + n];
            Buffer.BlockCopy(hdr, 0, pkt, 0, hdr.Length);
            Buffer.BlockCopy(BitConverter.GetBytes(jobId), 0, pkt, hdr.Length, 4);
            Buffer.BlockCopy(payload, off, pkt, hdr.Length + 4, n);
            Write(pkt);
            string ack = ReadText(10000);
            if (!ack.Contains("OK")) throw new Exception("Printer rejected data packet: " + ack);
            off += n;
            progress(off * 100 / payload.Length);
        }
    }

    public void Dispose()
    {
        if (h != IntPtr.Zero) { Native.usb_core_close(h); Native.usb_core_destroy_instance(h); h = IntPtr.Zero; }
    }
}

// Builds and sends one job. jpg = page image; plt = cut file or null.
static class JobSender
{
    public static int Send(Printer pr, Media m, byte[] jpg, byte[] plt, int copies, Action<string> status)
    {
        var print = new Dictionary<string, object>();
        print["channel"] = 0; print["copies"] = copies; print["file-size"] = jpg.Length;
        print["media-size"] = m.Size; print["media-type"] = m.Type;

        Dictionary<string, object> r;
        byte[] payload;
        if (plt != null)
        {
            print["job-type"] = 600; // generalPrintCutTask
            var cut = new Dictionary<string, object>(); cut["file-size"] = plt.Length; cut["job-type"] = 600;
            var a = new Dictionary<string, object>(); a["method"] = "print-job"; a["params"] = print;
            var b = new Dictionary<string, object>(); b["method"] = "cut-job"; b["params"] = cut;
            r = pr.Call("combo-job", new object[] { a, b });
            payload = new byte[plt.Length + jpg.Length];
            Buffer.BlockCopy(plt, 0, payload, 0, plt.Length);
            Buffer.BlockCopy(jpg, 0, payload, plt.Length, jpg.Length);
        }
        else
        {
            print["job-type"] = 0; // photoPrintJob
            r = pr.Call("print-job", print);
            payload = jpg;
        }
        var res = r["result"] as Dictionary<string, object>;
        if (res == null || !res.ContainsKey("job_id")) throw new Exception("Printer did not accept the job.");
        int jobId = Convert.ToInt32(res["job_id"]);
        status("Sending job " + jobId + "...");
        pr.SendData(jobId, payload, delegate(int pct) { status("Sending job " + jobId + ": " + pct + "%"); });
        return jobId;
    }
}

// One shared USB connection with a background status poll (drives the connection indicator).
enum LinkState { Off, Connecting, Ready, Busy, Attention, NotFound }

class PrinterLink : IDisposable
{
    readonly object gate = new object();
    Printer pr;
    volatile bool want;
    Thread poller;
    readonly AutoResetEvent wake = new AutoResetEvent(false);

    public LinkState State = LinkState.Off;
    public string Detail = "Not connected";
    public event Action Changed;
    public Action<string> Log = delegate { };
    public bool Wanted { get { return want; } }

    public void Connect()
    {
        want = true;
        Set(LinkState.Connecting, "Connecting...");
        if (poller == null)
        {
            poller = new Thread(PollLoop); poller.IsBackground = true; poller.Start();
        }
        wake.Set();
    }

    public void Disconnect()
    {
        want = false;
        lock (gate) Close();
        Set(LinkState.Off, "Not connected");
    }

    void Close()
    {
        if (pr != null) { try { pr.Dispose(); } catch { } pr = null; }
    }

    // Runs work on the open printer, reconnecting if needed. Any failure drops the handle so the next use reopens it.
    public T Use<T>(Func<Printer, T> work)
    {
        lock (gate)
        {
            if (!want) throw new Exception("Not connected to the printer.");
            if (pr == null)
            {
                var p = new Printer();
                p.Log = delegate(string s) { Log(s); };
                try { p.Open(); } catch { p.Dispose(); throw; }
                pr = p;
            }
            try { return work(pr); }
            catch { Close(); wake.Set(); throw; }
        }
    }

    public void Poke() { wake.Set(); }

    void Set(LinkState st, string detail)
    {
        bool changed = st != State || detail != Detail;
        State = st; Detail = detail;
        if (changed && Changed != null) Changed();
    }

    static string Str(object o)
    {
        var list = o as ArrayList;
        if (list != null)
        {
            var parts = new List<string>();
            foreach (var x in list) parts.Add(Convert.ToString(x));
            return string.Join(",", parts.ToArray());
        }
        return Convert.ToString(o);
    }

    void PollLoop()
    {
        while (true)
        {
            wake.WaitOne(3000);
            if (!want) continue;
            try
            {
                var r = Use(delegate(Printer p)
                {
                    p.Quiet = true;
                    try { return p.Call("get-prop", new object[] { "printer-state", "printer-sub-state", "printer-state-alerts" }); }
                    finally { p.Quiet = false; }
                });
                if (!want) continue;
                var a = r["result"] as ArrayList;
                string state = a != null && a.Count > 0 ? Str(a[0]) : "?";
                string alert = a != null && a.Count > 2 ? Str(a[2]) : "";
                if (state == "20") Set(LinkState.Ready, "Connected - ready");
                else if (state == "60") Set(LinkState.Attention, "Needs attention" + (alert.Length > 0 ? " (alert " + alert + ")" : ""));
                else if (state == "40") Set(LinkState.Busy, "Connected - printing");
                else Set(LinkState.Busy, "Connected - busy");
            }
            catch (Exception ex)
            {
                if (want) Log("status check failed: " + ex.Message);
                if (want) Set(LinkState.NotFound, ex.Message.StartsWith("Printer not found") ? "Printer not found or in use" : "Can't reach printer - retrying");
            }
        }
    }

    public void Dispose() { Disconnect(); }
}
