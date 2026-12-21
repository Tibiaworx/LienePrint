// LienePrint installer. Per-user install (no admin rights), fully offline.
//   LienePrint-Setup.exe                 install wizard
//   LienePrint-Setup.exe /silent         install without questions (desktop shortcut included)
//   Uninstall.exe /uninstall [/silent]   remove (Uninstall.exe is a copy of this program)
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

static class Setup
{
    public const string AppName = "LienePrint";
    public const string Version = "2.1.0";
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\LienePrint";

    public static string InstallDir
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", AppName); }
    }
    static string StartMenuLink
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName + ".lnk"); }
    }
    static string DesktopLink
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), AppName + ".lnk"); }
    }

    [STAThread]
    static int Main(string[] args)
    {
        bool silent = Array.IndexOf(args, "/silent") >= 0;
        Application.EnableVisualStyles();
        try
        {
            if (args.Length >= 2 && args[0] == "/uninstall-run") return RunUninstall(args[1], silent);
            if (args.Length >= 1 && args[0] == "/uninstall") return StartUninstall(silent);
            if (silent) { Install(true); return 0; }
            Application.Run(new SetupForm());
            return 0;
        }
        catch (Exception ex)
        {
            if (!silent) MessageBox.Show(ex.Message, AppName + " setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    public static bool VendorInstalled()
    {
        string[] dirs = {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Liene Photo"),
            @"C:\Program Files\Liene Photo" };
        foreach (var d in dirs)
            if (File.Exists(Path.Combine(d, "ht_device_usb_core.dll")) && File.Exists(Path.Combine(d, "ht_plt_core.dll"))) return true;
        return false;
    }

    // Returns false if the user chose not to close a running copy.
    public static bool CloseRunning(bool silent)
    {
        var procs = Process.GetProcessesByName(AppName);
        if (procs.Length == 0) return true;
        if (!silent && MessageBox.Show("LienePrint is running. Close it and continue?", AppName + " setup",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return false;
        foreach (var p in procs)
        {
            try
            {
                p.CloseMainWindow();
                if (!p.WaitForExit(4000)) { p.Kill(); p.WaitForExit(4000); }
            }
            catch { }
        }
        return true;
    }

    public static void Install(bool desktopShortcut)
    {
        string dir = InstallDir;
        Directory.CreateDirectory(dir);
        string exe = Path.Combine(dir, AppName + ".exe");

        using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.exe"))
        {
            if (s == null) throw new Exception("Installer is damaged (program missing).");
            using (var f = File.Create(exe)) s.CopyTo(f);
        }
        string uninst = Path.Combine(dir, "Uninstall.exe");
        string self = Assembly.GetExecutingAssembly().Location;
        if (!string.Equals(Path.GetFullPath(self), Path.GetFullPath(uninst), StringComparison.OrdinalIgnoreCase))
            File.Copy(self, uninst, true);

        MakeShortcut(StartMenuLink, exe, dir);
        if (desktopShortcut) MakeShortcut(DesktopLink, exe, dir);
        else if (File.Exists(DesktopLink)) File.Delete(DesktopLink);

        long kb = (new FileInfo(exe).Length + new FileInfo(uninst).Length) / 1024;
        using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            k.SetValue("DisplayName", AppName);
            k.SetValue("DisplayVersion", Version);
            k.SetValue("Publisher", AppName);
            k.SetValue("DisplayIcon", exe + ",0");
            k.SetValue("InstallLocation", dir);
            k.SetValue("UninstallString", "\"" + uninst + "\" /uninstall");
            k.SetValue("QuietUninstallString", "\"" + uninst + "\" /uninstall /silent");
            k.SetValue("NoModify", 1, RegistryValueKind.DWord);
            k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            k.SetValue("EstimatedSize", (int)kb, RegistryValueKind.DWord);
            k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
        }
        Associate(exe);
    }

    // .lieneprint project files open in LienePrint (per user, HKCU\Software\Classes).
    const string ProgId = "LienePrint.Project";
    [System.Runtime.InteropServices.DllImport("shell32.dll")] static extern void SHChangeNotify(int e, int f, IntPtr a, IntPtr b);

    static void Associate(string exe)
    {
        try
        {
            using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\.lieneprint")) k.SetValue("", ProgId);
            using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + ProgId))
            {
                k.SetValue("", "LienePrint project");
                using (var i = k.CreateSubKey("DefaultIcon")) i.SetValue("", "\"" + exe + "\",0");
                using (var c = k.CreateSubKey(@"shell\open\command")) c.SetValue("", "\"" + exe + "\" \"%1\"");
            }
            SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
        }
        catch { }   // not essential
    }

    static void Unassociate()
    {
        try
        {
            string cur = null;
            using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Classes\.lieneprint")) if (k != null) cur = k.GetValue("") as string;
            if (cur == ProgId) Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\.lieneprint", false);
            Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\" + ProgId, false);
            SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
        }
        catch { }
    }

    static void MakeShortcut(string lnk, string target, string workDir)
    {
        Type t = Type.GetTypeFromProgID("WScript.Shell");
        object shell = Activator.CreateInstance(t);
        try
        {
            object sc = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
            Type st = sc.GetType();
            st.InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc, new object[] { target });
            st.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, sc, new object[] { workDir });
            st.InvokeMember("IconLocation", BindingFlags.SetProperty, null, sc, new object[] { target + ",0" });
            st.InvokeMember("Description", BindingFlags.SetProperty, null, sc, new object[] { "Offline sticker and photo printing" });
            st.InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
            System.Runtime.InteropServices.Marshal.ReleaseComObject(sc);
        }
        finally { System.Runtime.InteropServices.Marshal.ReleaseComObject(shell); }
    }

    // Uninstall.exe can't delete itself, so it runs a temporary copy that does the work.
    static int StartUninstall(bool silent)
    {
        if (!silent && MessageBox.Show("Remove LienePrint from this computer?", AppName,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return 0;
        string tmp = Path.Combine(Path.GetTempPath(), "LienePrint-uninstall-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".exe");
        File.Copy(Assembly.GetExecutingAssembly().Location, tmp, true);
        var psi = new ProcessStartInfo(tmp, "/uninstall-run \"" + InstallDir + "\"" + (silent ? " /silent" : ""));
        psi.UseShellExecute = false;
        Process.Start(psi); // exit right away so the helper can delete this file
        return 0;
    }

    static int RunUninstall(string dir, bool silent)
    {
        Thread.Sleep(800); // let Uninstall.exe exit
        if (!CloseRunning(silent)) return 1;
        foreach (var l in new[] { StartMenuLink, DesktopLink }) try { if (File.Exists(l)) File.Delete(l); } catch { }
        try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch { }
        Unassociate();
        bool ok = true;
        for (int i = 0; i < 20; i++)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); ok = true; break; }
            catch { ok = false; Thread.Sleep(500); }
        }
        try
        {
            string work = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppName);
            if (Directory.Exists(work)) Directory.Delete(work, true);
        }
        catch { }

        if (!silent)
            MessageBox.Show(ok ? "LienePrint was removed." : "LienePrint was removed, but some files in\n" + dir + "\ncould not be deleted.",
                AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);

        // delete this temporary copy once it has exited
        var psi = new ProcessStartInfo("cmd.exe", "/c ping 127.0.0.1 -n 3 >nul & del /f /q \"" + Assembly.GetExecutingAssembly().Location + "\"");
        psi.CreateNoWindow = true; psi.UseShellExecute = false; psi.WindowStyle = ProcessWindowStyle.Hidden;
        Process.Start(psi);
        return 0;
    }
}

class SetupForm : Form
{
    CheckBox desktop = new CheckBox(), launch = new CheckBox();
    Button go, cancel;
    Label body, pathLabel;
    bool done;

    public SetupForm()
    {
        Text = "LienePrint setup";
        ClientSize = new Size(540, 360);
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 9.5f);
        BackColor = Color.White;
        try { Icon = Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location); } catch { }

        var header = new Panel(); header.Dock = DockStyle.Top; header.Height = 92; header.BackColor = Theme.Header;
        var pic = new PictureBox(); pic.Size = new Size(56, 56); pic.Location = new Point(22, 18); pic.SizeMode = PictureBoxSizeMode.Zoom;
        try { pic.Image = new Icon(Icon, 64, 64).ToBitmap(); } catch { }
        var t = Theme.Label("LienePrint", Color.White, 16f, FontStyle.Bold); t.Location = new Point(90, 20);
        var v = Theme.Label("Version " + Setup.Version + "  -  offline sticker and photo printing", Color.FromArgb(156, 163, 175), 9f); v.Location = new Point(93, 52);
        header.Controls.Add(pic); header.Controls.Add(t); header.Controls.Add(v);

        body = Theme.Label("", Theme.Text, 9.5f);
        body.AutoSize = false; body.Location = new Point(24, 108); body.Size = new Size(492, 66);
        body.Text = "This installs LienePrint for your Windows user account. It does not need administrator rights and never connects to the internet.";

        pathLabel = Theme.Label("Install folder:  " + Setup.InstallDir, Theme.Muted, 8.5f);
        pathLabel.AutoSize = false; pathLabel.Location = new Point(24, 170); pathLabel.Size = new Size(492, 34);

        desktop.Text = "Create a desktop shortcut"; desktop.Checked = true; desktop.AutoSize = true; desktop.Location = new Point(24, 210);
        launch.Text = "Start LienePrint when setup finishes"; launch.Checked = true; launch.AutoSize = true; launch.Location = new Point(24, 236);
        launch.ForeColor = desktop.ForeColor = Theme.Text;

        var warn = Theme.Label("", Theme.Warn, 9f);
        warn.AutoSize = false; warn.Location = new Point(24, 266); warn.Size = new Size(492, 36);
        if (!Setup.VendorInstalled())
            warn.Text = "Note: the Liene Photo app was not found. LienePrint uses its printer driver files, so install Liene Photo too.";

        var footer = new Panel(); footer.Dock = DockStyle.Bottom; footer.Height = 56; footer.BackColor = Theme.Bg;
        go = Theme.Button("Install", 110, delegate { Go(); }, true);
        go.Location = new Point(540 - 24 - 110, 12); go.Height = 34;
        cancel = Theme.Button("Cancel", 96, delegate { Close(); });
        cancel.Location = new Point(go.Left - 10 - 96, 12); cancel.Height = 34;
        footer.Controls.Add(go); footer.Controls.Add(cancel);

        Controls.Add(body); Controls.Add(pathLabel); Controls.Add(desktop); Controls.Add(launch); Controls.Add(warn);
        Controls.Add(header); Controls.Add(footer);
        AcceptButton = go;
    }

    void Go()
    {
        if (done)
        {
            if (launch.Checked)
            {
                var psi = new ProcessStartInfo(Path.Combine(Setup.InstallDir, Setup.AppName + ".exe"));
                psi.WorkingDirectory = Setup.InstallDir;
                Process.Start(psi);
            }
            Close();
            return;
        }
        if (!Setup.CloseRunning(false)) return;
        go.Enabled = cancel.Enabled = false;
        Cursor = Cursors.WaitCursor;
        try
        {
            Setup.Install(desktop.Checked);
            done = true;
            body.Text = "LienePrint is installed. You'll find it in the Start menu" + (desktop.Checked ? " and on your desktop" : "") +
                        ".\r\n\r\nTo remove it later, use Settings > Apps.";
            desktop.Enabled = false;
            go.Text = "Finish"; go.Enabled = true;
            cancel.Visible = false;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Setup failed: " + ex.Message, "LienePrint setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
            go.Enabled = cancel.Enabled = true;
        }
        finally { Cursor = Cursors.Default; }
    }
}
