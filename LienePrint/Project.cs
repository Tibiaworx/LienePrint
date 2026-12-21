// Project files (*.lieneprint): the sheet, its settings and every picture, in one self-contained JSON file.
// Pictures are embedded (PNG when they have transparency, JPEG otherwise) so a project opens on any PC
// even if the original files were moved or deleted. Text labels keep their settings so they stay editable.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

class ProjectData
{
    public Media Paper = Media.Sticker4x7;
    public CutMode Cut = CutMode.Shape;
    public double OffsetMm = 2, SpacingMm = 2, MarginMm = 3;
    public bool AllowRotate = true;
    public List<Item> Items = new List<Item>();
}

static class Project
{
    public const string Ext = ".lieneprint";
    public const string Filter = "LienePrint project (*.lieneprint)|*.lieneprint";
    const string Format = "lieneprint-project";
    const int Version = 1;

    static JavaScriptSerializer Json() { var j = new JavaScriptSerializer(); j.MaxJsonLength = int.MaxValue; return j; }

    public static void Save(string path, ProjectData p)
    {
        var pics = new List<Pic>();
        var picIndex = new Dictionary<Pic, int>();
        foreach (var it in p.Items)
            if (!picIndex.ContainsKey(it.P)) { picIndex[it.P] = pics.Count; pics.Add(it.P); }

        var jp = new List<object>();
        foreach (var pic in pics)
        {
            var d = new Dictionary<string, object>();
            d["name"] = pic.Name ?? "";
            string fmt; d["image"] = Convert.ToBase64String(Encode(pic, out fmt)); d["format"] = fmt;
            if (pic.Text != null) d["text"] = TextToJson(pic.Text);
            jp.Add(d);
        }
        var ji = new List<object>();
        foreach (var it in p.Items)
        {
            var d = new Dictionary<string, object>();
            d["pic"] = picIndex[it.P]; d["x"] = it.X; d["y"] = it.Y; d["scale"] = it.Scale; d["rot"] = it.Rot;
            ji.Add(d);
        }
        var root = new Dictionary<string, object>();
        root["format"] = Format; root["version"] = Version;
        root["paper"] = p.Paper == Media.Photo4x6 ? "photo-6x4" : "sticker-4x7";
        root["cut"] = p.Cut.ToString().ToLowerInvariant();
        root["offsetMm"] = p.OffsetMm; root["spacingMm"] = p.SpacingMm; root["marginMm"] = p.MarginMm;
        root["allowRotate"] = p.AllowRotate;
        root["pictures"] = jp; root["items"] = ji;

        // write to a temp file first so a failed save never destroys the old project
        string tmp = path + ".saving";
        File.WriteAllText(tmp, Json().Serialize(root), new UTF8Encoding(false));
        if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
    }

    public static ProjectData Load(string path)
    {
        Dictionary<string, object> root;
        try { root = Json().Deserialize<Dictionary<string, object>>(File.ReadAllText(path, Encoding.UTF8)); }
        catch (Exception) { throw new InvalidDataException("This is not a LienePrint project file."); }
        if (root == null || Str(root, "format") != Format) throw new InvalidDataException("This is not a LienePrint project file.");
        if (Num(root, "version", 1) > Version) throw new InvalidDataException("This project was saved by a newer LienePrint. Update LienePrint to open it.");

        var p = new ProjectData();
        p.Paper = Str(root, "paper") == "photo-6x4" ? Media.Photo4x6 : Media.Sticker4x7;
        string cut = Str(root, "cut");
        p.Cut = cut == "none" ? CutMode.None : cut == "box" ? CutMode.Box : CutMode.Shape;
        p.OffsetMm = Num(root, "offsetMm", 2); p.SpacingMm = Num(root, "spacingMm", 2); p.MarginMm = Num(root, "marginMm", 3);
        object ar; p.AllowRotate = !root.TryGetValue("allowRotate", out ar) || !(ar is bool) || (bool)ar;

        var pics = new List<Pic>();
        foreach (var o in List(root, "pictures"))
        {
            var d = (Dictionary<string, object>)o;
            Bitmap bmp;
            using (var ms = new MemoryStream(Convert.FromBase64String(Str(d, "image"))))
            using (var img = Image.FromStream(ms))
            {
                bmp = new Bitmap(img.Width, img.Height, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(bmp)) { g.Clear(Color.Transparent); g.DrawImage(img, new Rectangle(0, 0, img.Width, img.Height)); }
            }
            var pic = Pic.FromBitmap(bmp, Str(d, "name"));
            object t;
            if (d.TryGetValue("text", out t) && t is Dictionary<string, object>)
            {
                pic.Text = TextFromJson((Dictionary<string, object>)t);
                pic.HasAlpha = true;   // text labels are always cut around their shape
            }
            pics.Add(pic);
        }
        foreach (var o in List(root, "items"))
        {
            var d = (Dictionary<string, object>)o;
            int idx = (int)Num(d, "pic", -1);
            if (idx < 0 || idx >= pics.Count) continue;
            var it = new Item(); it.P = pics[idx];
            it.X = (float)Num(d, "x", 0); it.Y = (float)Num(d, "y", 0);
            it.Scale = (float)Num(d, "scale", 1); it.Rot = ((int)Num(d, "rot", 0) % 4 + 4) % 4;
            if (it.Scale <= 0) it.Scale = 1;
            p.Items.Add(it);
        }
        return p;
    }

    static byte[] Encode(Pic pic, out string fmt)
    {
        using (var ms = new MemoryStream())
        {
            if (pic.HasAlpha || pic.Text != null) { pic.Src.Save(ms, ImageFormat.Png); fmt = "png"; return ms.ToArray(); }
            using (var flat = new Bitmap(pic.Src.Width, pic.Src.Height, PixelFormat.Format24bppRgb))
            {
                using (var g = Graphics.FromImage(flat)) { g.Clear(Color.White); g.DrawImage(pic.Src, 0, 0, pic.Src.Width, pic.Src.Height); }
                fmt = "jpeg"; return LayoutOps.Jpeg(flat);
            }
        }
    }

    static Dictionary<string, object> TextToJson(TextSpec s)
    {
        var d = new Dictionary<string, object>();
        d["text"] = s.Text; d["font"] = s.Font; d["bold"] = s.Bold; d["italic"] = s.Italic;
        d["align"] = s.Align == StringAlignment.Near ? "left" : s.Align == StringAlignment.Far ? "right" : "center";
        d["style"] = s.Style.ToString().ToLowerInvariant();
        d["fore"] = ColorTranslator.ToHtml(s.Fore); d["back"] = ColorTranslator.ToHtml(s.Back);
        d["border"] = s.Border; d["sizeMm"] = s.SizeMm;
        return d;
    }

    static TextSpec TextFromJson(Dictionary<string, object> d)
    {
        var s = new TextSpec();
        s.Text = Str(d, "text"); string f = Str(d, "font"); if (f != "") s.Font = f;
        object b; s.Bold = d.TryGetValue("bold", out b) && b is bool && (bool)b;
        s.Italic = d.TryGetValue("italic", out b) && b is bool && (bool)b;
        s.Border = d.TryGetValue("border", out b) && b is bool && (bool)b;
        string a = Str(d, "align"); s.Align = a == "left" ? StringAlignment.Near : a == "right" ? StringAlignment.Far : StringAlignment.Center;
        string st = Str(d, "style"); s.Style = st == "plain" ? LabelStyle.Plain : st == "outline" ? LabelStyle.Outline : LabelStyle.Label;
        try { s.Fore = ColorTranslator.FromHtml(Str(d, "fore")); } catch { }
        try { s.Back = ColorTranslator.FromHtml(Str(d, "back")); } catch { }
        s.SizeMm = Num(d, "sizeMm", 8);
        return s;
    }

    static string Str(Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) && v != null ? v.ToString() : ""; }
    static double Num(Dictionary<string, object> d, string k, double def)
    {
        object v; if (!d.TryGetValue(k, out v) || v == null) return def;
        try { return Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture); } catch { return def; }
    }
    static IEnumerable List(Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) && v is IEnumerable ? (IEnumerable)v : new object[0]; }
}
