using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Windows.Forms;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;
using System.Text.RegularExpressions;
using System.Security.Principal;

[assembly: System.Reflection.AssemblyTitle("SF6 Matchmaking Filter")]
[assembly: System.Reflection.AssemblyProduct("SF6 Matchmaking Filter")]
[assembly: System.Reflection.AssemblyVersion("1.5.0.0")]

namespace SF6MFUI
{
    public class ModeCfg
    {
        public bool[] skip = new bool[] { false, false, false };
        public bool[] connection = new bool[] { false, false, false };
        public bool characters = false;
    }

    public class RootCfg
    {
        public int version = 3;
        public int language = 0;
        public ModeCfg ranked = new ModeCfg();
        public ModeCfg casual = new ModeCfg();
        public List<int> characters = new List<int>();
    }

    public class Zone
    {
        public RectangleF rect;
        public string key;
        public int val;
        public Zone(RectangleF r, string k, int v) { rect = r; key = k; val = v; }
    }

    public class AppFonts : IDisposable
    {
        private PrivateFontCollection pfc = new PrivateFontCollection();
        private FontFamily fam;
        private Dictionary<string, Font> cache = new Dictionary<string, Font>();

        public AppFonts(string path)
        {
            try { if (File.Exists(path)) pfc.AddFontFile(path); } catch { }
            if (pfc.Families.Length > 0) fam = pfc.Families[0];
            else fam = new FontFamily("Microsoft YaHei UI");
        }
        public Font Get(float px, bool bold, bool italic)
        {
            string k = px.ToString("F1") + (bold ? "b" : "") + (italic ? "i" : "");
            Font f;
            if (cache.TryGetValue(k, out f)) return f;
            FontStyle st = FontStyle.Regular;
            if (bold) st |= FontStyle.Bold;
            if (italic) st |= FontStyle.Italic;
            try { f = new Font(fam, px, st, GraphicsUnit.Pixel); }
            catch { f = new Font(fam, px, FontStyle.Regular, GraphicsUnit.Pixel); }
            cache[k] = f;
            return f;
        }
        public void Dispose()
        {
            foreach (var f in cache.Values) f.Dispose();
            pfc.Dispose();
        }
    }

    public class MainForm : Form
    {
        // ---- palette (from ~/AI/finance dark theme) -------------------------
        static readonly Color BG = Color.FromArgb(20, 0, 40);
        static readonly Color CARD = Color.FromArgb(30, 0, 56);
        static readonly Color ELEV = Color.FromArgb(42, 0, 80);
        static readonly Color ELEV_HI = Color.FromArgb(58, 8, 104);
        static readonly Color BORDER = Color.FromArgb(75, 0, 130);
        static readonly Color DIV = Color.FromArgb(46, 0, 78);
        static readonly Color TEXT = Color.FromArgb(215, 189, 226);
        static readonly Color SECONDARY = Color.FromArgb(165, 105, 189);
        static readonly Color MUTED = Color.FromArgb(106, 58, 138);
        static readonly Color ACCENT = Color.FromArgb(224, 187, 228);
        static readonly Color ACCENT_TEXT = Color.FromArgb(20, 0, 40);
        static readonly Color GREEN = Color.FromArgb(102, 187, 106);
        static readonly Color RED = Color.FromArgb(207, 102, 121);

        static readonly int[] ORDER = new int[] { 2, 21, 5, 3, 17, 12, 7, 16, 11, 9, 1, 20,
                                                   15, 18, 10, 4, 6, 8, 14, 13, 19, 22, 26, 27,
                                                   28, 29, 25, 30, 31, 32, 33, 34 };
        static readonly Dictionary<int, string> ZH = new Dictionary<int, string>();
        static readonly Dictionary<int, string> EN = new Dictionary<int, string>();

        static void R(int id, string zh, string en) { ZH[id] = zh; EN[id] = en; }

        static MainForm()
        {
            R(1, "隆", "Ryu"); R(2, "卢克", "Luke"); R(3, "金柏莉", "Kimberly"); R(4, "春丽", "Chun-Li");
            R(5, "曼侬", "Manon"); R(6, "桑吉尔夫", "Zangief"); R(7, "JP", "JP"); R(8, "达尔西姆", "Dhalsim");
            R(9, "嘉米", "Cammy"); R(10, "肯", "Ken"); R(11, "迪·杰", "Dee Jay"); R(12, "莉莉", "Lily");
            R(13, "阿鬼", "A.K.I."); R(14, "拉希德", "Rashid"); R(15, "布兰卡", "Blanka"); R(16, "韩蛛俐", "Juri");
            R(17, "玛丽莎", "Marisa"); R(18, "古烈", "Guile"); R(19, "爱德", "Ed"); R(20, "本田", "E. Honda");
            R(21, "杰米", "Jamie"); R(22, "豪鬼", "Akuma"); R(25, "沙加特", "Sagat"); R(26, "维加", "M. Bison");
            R(27, "特瑞", "Terry"); R(28, "舞", "Mai"); R(29, "艾琳娜", "Elena"); R(30, "深红毒蛇", "C. Viper");
            R(31, "阿里克斯", "Alex"); R(32, "英格丽德", "Ingrid"); R(33, "亚思敏", "Yasmine"); R(34, "阿俊", "Arjun");
        }

        // ---- state -----------------------------------------------------------
        float sc = 1f;
        AppFonts fonts;
        RootCfg cfg = new RootCfg();
        HashSet<int> chars = new HashSet<int>();
        string gameDir, cfgPath, nativePath, logPath, oldCfgPath;
        JavaScriptSerializer ser = new JavaScriptSerializer();
        List<Zone> zones = new List<Zone>();
        string hoverKey = "";
        string statusMsg = "";
        bool procLogged = false;

        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        public MainForm()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = true;
            Text = "SF6 匹配筛选";
            try { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            BackColor = BG;
            ForeColor = TEXT;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;

            Log("ctor start");
            FindGameDir();
            Log("gamedir=" + (gameDir == null ? "<null>" : gameDir));
            LoadConfig();
            Log("cfg loaded chars=" + chars.Count + " cfgPath=" + cfgPath);
            if (needMigrate) Save();
            fonts = new AppFonts(FindFont());
            Log("fonts made: " + FindFont());
            LoadFonts();
            Log("scale=" + sc + " dpi=" + DeviceDpi);
            Size = new Size(Device(620), Device(794));
            BuildRegion();
            Log("ctor done size=" + Width + "x" + Height);
        }

        public static void Log(string m)
        {
            try { File.AppendAllText(Path.Combine(Path.GetTempPath(), "sf6ui.log"), DateTime.Now.ToString("HH:mm:ss ") + m + "\r\n"); } catch { }
        }
        int Device(float logical) { return (int)Math.Round(logical * sc); }
        RectangleF D(float x, float y, float w, float h) { return new RectangleF(x * sc, y * sc, w * sc, h * sc); }

        void LoadFonts()
        {
            try { sc = DeviceDpi / 96f; } catch { sc = 1f; }
            try
            {
                int sh = Screen.PrimaryScreen.Bounds.Height;
                if (sh > 0)
                {
                    float hs = sh / 1080f;
                    if (hs > sc) sc = hs;
                }
            }
            catch { }
            if (sc < 0.5f) sc = 1f;
            if (sc > 2.5f) sc = 2.5f;
            Log("LoadFonts sc=" + sc);
        }

        string AppDir { get { return AppDomain.CurrentDomain.BaseDirectory; } }

        string FindFont()
        {
            string b = AppDir;
            string[] cands = new string[] {
                Path.Combine(b, "fonts", "MiSans-Regular.otf"),
                Path.Combine(b, "MiSans-Regular.otf"),
                @"C:\Windows\Fonts\MiSans-Regular.otf",
                @"C:\Windows\Fonts\msyh.ttc"
            };
            foreach (string f in cands) if (File.Exists(f)) return f;
            return "";
        }

        void FindGameDir()
        {
            gameDir = null;
            try
            {
                string d = AppDir.TrimEnd('\\');
                for (int i = 0; i < 5 && !string.IsNullOrEmpty(d); i++)
                {
                    if (File.Exists(Path.Combine(d, "StreetFighter6.exe"))) { gameDir = d; break; }
                    DirectoryInfo p = Directory.GetParent(d);
                    if (p == null) break;
                    d = p.FullName;
                }
            } catch { }
            if (gameDir == null)
            {
                List<string> c = new List<string>();
                c.Add(@"C:\Program Files (x86)\Steam\steamapps\common\Street Fighter 6");
                c.Add(@"C:\Program Files\Steam\steamapps\common\Street Fighter 6");
                try
                {
                    using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
                    {
                        if (k != null)
                        {
                            string sp = k.GetValue("SteamPath") as string;
                            if (!string.IsNullOrEmpty(sp))
                            {
                                c.Add(Path.Combine(sp, @"steamapps\common\Street Fighter 6"));
                                string vdf = Path.Combine(sp, "steamapps\\libraryfolders.vdf");
                                if (File.Exists(vdf))
                                {
                                    string txt = File.ReadAllText(vdf);
                                    foreach (Match m in Regex.Matches(txt, "\"path\"\\s+\"([^\"]+)\""))
                                    {
                                        string lib = m.Groups[1].Value.Replace("\\\\", "\\");
                                        c.Add(Path.Combine(lib, @"steamapps\common\Street Fighter 6"));
                                    }
                                }
                            }
                        }
                    }
                } catch { }
                foreach (string x in c) if (File.Exists(Path.Combine(x, "StreetFighter6.exe"))) { gameDir = x; break; }
            }
            if (gameDir != null)
            {
                string data = Path.Combine(gameDir, @"reframework\data");
                oldCfgPath = Path.Combine(data, "SF6MatchmakingFilter.json");
                logPath = Path.Combine(data, "SF6MatchmakingFilter.native.log");
            }
            // v1.4: keep config in %APPDATA% (the app was denied write in the game folder)
            string ad = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string adir = Path.Combine(ad, "SF6MatchmakingFilter");
            cfgPath = Path.Combine(adir, "SF6MatchmakingFilter.json");
            nativePath = Path.Combine(adir, "SF6MatchmakingFilter.native.txt");
        }

        bool needMigrate = false;
        void LoadConfig()
        {
            try
            {
                if (cfgPath != null && File.Exists(cfgPath))
                {
                    RootCfg c = ser.Deserialize<RootCfg>(File.ReadAllText(cfgPath, Encoding.UTF8));
                    if (c != null) cfg = c;
                }
                else if (oldCfgPath != null && File.Exists(oldCfgPath))
                {
                    RootCfg c = ser.Deserialize<RootCfg>(File.ReadAllText(oldCfgPath, Encoding.UTF8));
                    if (c != null) cfg = c;
                    needMigrate = true;
                    Log("migrating old config from game folder");
                }
            } catch (Exception ex) { statusMsg = "配置读取失败: " + ex.Message; }
            if (cfg.ranked == null) cfg.ranked = new ModeCfg();
            if (cfg.casual == null) cfg.casual = new ModeCfg();
            if (cfg.ranked.skip == null || cfg.ranked.skip.Length < 3) cfg.ranked.skip = new bool[] { false, false, false };
            if (cfg.casual.skip == null || cfg.casual.skip.Length < 3) cfg.casual.skip = new bool[] { false, false, false };
            if (cfg.ranked.connection == null || cfg.ranked.connection.Length < 3) cfg.ranked.connection = new bool[] { false, false, false };
            if (cfg.casual.connection == null || cfg.casual.connection.Length < 3) cfg.casual.connection = new bool[] { false, false, false };
            cfg.ranked.skip[2] = false; cfg.casual.skip[2] = false;
            if (cfg.characters == null) cfg.characters = new List<int>();
            chars = new HashSet<int>();
            foreach (int id in cfg.characters) if (ZH.ContainsKey(id)) chars.Add(id);
            if (cfg.language != 1) cfg.language = 0;
        }

        string L(string zh, string en) { return cfg.language == 1 ? en : zh; }

        void Save()
        {
            try
            {
                if (cfgPath == null) { statusMsg = "找不到游戏目录"; Invalidate(); return; }
                Directory.CreateDirectory(Path.GetDirectoryName(cfgPath));
                cfg.version = 4;
                cfg.characters = new List<int>(chars);
                cfg.characters.Sort();
                cfg.ranked.skip[2] = false; cfg.casual.skip[2] = false;

                File.WriteAllText(cfgPath, ser.Serialize(cfg), new UTF8Encoding(false));
                WriteNative();
                statusMsg = L("已保存", "Saved");
                Invalidate();
            }
            catch (Exception ex)
            {
                statusMsg = "保存失败: " + ex.Message; Log("SAVE ERR: " + ex.ToString()); Invalidate();
                try { Log("id=" + WindowsIdentity.GetCurrent().Name + " admin=" + new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator) + " session=" + Process.GetCurrentProcess().SessionId); } catch { }
                try { string tf = Path.Combine(Path.GetTempPath(), "sf6out.json"); File.WriteAllText(tf, "x"); Log("temp write ok"); try { File.Copy(tf, cfgPath, true); Log("copy cfg ok"); } catch (Exception e2) { Log("copy cfg ERR " + e2.Message); } } catch (Exception e0) { Log("temp write ERR " + e0.Message); }
                try { File.WriteAllText(Path.Combine(Path.GetDirectoryName(cfgPath), "zz_appwrite_test.txt"), "x"); Log("newfile in data ok"); } catch (Exception e3) { Log("newfile in data ERR " + e3.Message); }
            }
        }

        static string B(bool b) { return b ? "1" : "0"; }

        void WriteNative()
        {
            List<int> ids = new List<int>(chars); ids.Sort();
            bool has = ids.Count > 0;
            StringBuilder sb = new StringBuilder();
            sb.Append("ranked_control=" + B(cfg.ranked.skip[0]) + "," + B(cfg.ranked.skip[1]) + ",0\n");
            sb.Append("casual_control=" + B(cfg.casual.skip[0]) + "," + B(cfg.casual.skip[1]) + ",0\n");
            sb.Append("ranked_connection=" + B(cfg.ranked.connection[0]) + "," + B(cfg.ranked.connection[1]) + "," + B(cfg.ranked.connection[2]) + "\n");
            sb.Append("casual_connection=" + B(cfg.casual.connection[0]) + "," + B(cfg.casual.connection[1]) + "," + B(cfg.casual.connection[2]) + "\n");
            sb.Append("ranked_characters=" + B(has) + "\n");
            sb.Append("casual_characters=" + B(has) + "\n");
            sb.Append("characters=");
            for (int i = 0; i < ids.Count; i++) { if (i > 0) sb.Append(","); sb.Append(ids[i]); }
            sb.Append("\n");
            File.WriteAllText(nativePath, sb.ToString(), new UTF8Encoding(false));
        }

        // ---- drawing helpers -------------------------------------------------
        void FillRound(Graphics g, RectangleF r, float rad, Color c)
        {
            using (GraphicsPath p = RoundPath(r, rad)) using (SolidBrush b = new SolidBrush(c)) g.FillPath(b, p);
        }
        void StrokeRound(Graphics g, RectangleF r, float rad, Color c, float w)
        {
            using (GraphicsPath p = RoundPath(r, rad)) using (Pen pen = new Pen(c, w)) { pen.Alignment = PenAlignment.Inset; g.DrawPath(pen, p); }
        }
        static GraphicsPath RoundPath(RectangleF r, float rad)
        {
            GraphicsPath p = new GraphicsPath();
            float d = rad * 2;
            if (d > r.Height) d = r.Height;
            if (d > r.Width) d = r.Width;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
        void Txt(Graphics g, string s, Font f, Color c, float x, float y)
        {
            TextRenderer.DrawText(g, s, f, new Point((int)Math.Round(x), (int)Math.Round(y)), c,
                TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        }
        Size TextSize(Graphics g, string s, Font f)
        {
            return TextRenderer.MeasureText(g, s, f, new Size(4000, 4000), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        }
        void TxtRight(Graphics g, string s, Font f, Color c, float right, float y)
        {
            Size z = TextSize(g, s, f);
            Txt(g, s, f, c, right - z.Width, y);
        }
        void TxtCenter(Graphics g, string s, Font f, Color c, RectangleF r)
        {
            Size z = TextSize(g, s, f);
            Txt(g, s, f, c, r.X + (r.Width - z.Width) / 2f, r.Y + (r.Height - z.Height) / 2f);
        }
        bool Hot(Zone z) { return hoverKey == z.key + ":" + z.val; }

        void Add(Graphics g, RectangleF r, string key, int val)
        {
            zones.Add(new Zone(r, key, val));
        }

        void Chip(Graphics g, string label, bool active, RectangleF r, string key, int val, float fs)
        {
            bool hov = (hoverKey == key + ":" + val);
            Color bgc = active ? ACCENT : (hov ? ELEV_HI : ELEV);
            Color fgc = active ? ACCENT_TEXT : (hov ? ACCENT : SECONDARY);
            FillRound(g, r, r.Height / 2f, bgc);
            if (!active) StrokeRound(g, r, r.Height / 2f, hov ? SECONDARY : BORDER, Math.Max(1f, sc));
            Font f = fonts.Get(fs * sc, false, false);
            TxtCenter(g, label, f, fgc, r);
            Add(g, r, key, val);
        }

        // ---- painting --------------------------------------------------------
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BG);
            zones.Clear();

            float pad = 24;
            float W = 620;
            float cw = W - pad * 2;   // 572

            // header
            Txt(g, L("SF6 匹配筛选", "SF6 Matchmaking Filter"), fonts.Get(25 * sc, false, false), TEXT, pad * sc, 16 * sc);
            Txt(g, "v1.5.0", fonts.Get(11 * sc, false, false), MUTED, (pad + 2) * sc, 52 * sc);

            // top-right window controls
            float bx = W - pad - 26;
            RectangleF rclose = D(bx, 14, 26, 26);
            TxtCenter(g, "✕", fonts.Get(15 * sc, false, false), hoverKey == "close:0" ? ACCENT : SECONDARY, rclose);
            Add(g, rclose, "close", 0);
            RectangleF rmin = D(bx - 30, 14, 26, 26);
            TxtCenter(g, "—", fonts.Get(15 * sc, false, false), hoverKey == "min:0" ? ACCENT : SECONDARY, rmin);
            Add(g, rmin, "min", 0);

            string langLabel = cfg.language == 1 ? "中文" : "English";
            Font lf = fonts.Get(12 * sc, false, false);
            Size lz = TextSize(g, langLabel, lf);
            RectangleF rlang = D(W - pad - 26 - 30 - 26 - 12 - (lz.Width / sc + 20), 14, lz.Width / sc + 20, 26);
            Chip(g, langLabel, false, rlang, "lang", 0, 12);

            // status
            string st = L("已就绪", "Ready");
            Txt(g, "●", fonts.Get(12 * sc, false, false), GREEN, pad * sc, 80 * sc);
            Txt(g, st, fonts.Get(12 * sc, false, false), GREEN, (pad + 16) * sc, 80 * sc);

            // mode cards
            float my = 110;
            float mgap = 12;
            float mcw = (cw - mgap) / 2f;
            for (int mi = 0; mi < 2; mi++)
            {
                bool ranked = mi == 0;
                float mx = pad + mi * (mcw + mgap);
                RectangleF mrect = D(mx, my, mcw, 162);
                FillRound(g, mrect, 16 * sc, CARD);
                StrokeRound(g, mrect, 16 * sc, BORDER, Math.Max(1f, sc));

                Txt(g, ranked ? L("排位", "Ranked") : L("休闲", "Casual"), fonts.Get(18 * sc, false, false), TEXT, (mx + 16) * sc, (my + 12) * sc);
                Txt(g, L("对手是这些模式 → 跳过", "Skip these controls"), fonts.Get(11 * sc, false, false), SECONDARY, (mx + 16) * sc, (my + 42) * sc);

                bool[] sk = ranked ? cfg.ranked.skip : cfg.casual.skip;
                for (int ci = 0; ci < 2; ci++)
                {
                    string lab = ci == 0 ? L("经典", "Classic") : L("现代", "Modern");
                    RectangleF cr = D(mx + 16 + ci * 88, my + 66, 80, 30);
                    Chip(g, lab, sk[ci], cr, "mode", mi * 2 + ci, 14);
                }

                Txt(g, L("对手连接类型 → 跳过", "Skip their connection"), fonts.Get(11 * sc, false, false), SECONDARY, (mx + 16) * sc, (my + 100) * sc);
                bool[] cn = ranked ? cfg.ranked.connection : cfg.casual.connection;
                for (int ci = 0; ci < 2; ci++)
                {
                    string lab = ci == 0 ? "WiFi" : L("有线", "Wired");
                    RectangleF cr = D(mx + 16 + ci * 88, my + 123, 80, 30);
                    Chip(g, lab, cn[ci + 1], cr, "conn", mi * 10 + ci + 1, 14);
                }
            }

            // character section
            float cy = 290;
            Txt(g, L("要跳过的角色", "Characters to skip"), fonts.Get(18 * sc, false, false), TEXT, pad * sc, cy * sc);
            float hw = TextSize(g, L("要跳过的角色", "Characters to skip"), fonts.Get(18 * sc, false, false)).Width / sc;
            Txt(g, L("已选 " + chars.Count, chars.Count + " selected"), fonts.Get(11 * sc, false, false), SECONDARY, (pad + hw + 12) * sc, (cy + 8) * sc);

            Font sf = fonts.Get(12 * sc, false, false);
            Size zc = TextSize(g, L("清空", "Clear"), sf);
            Size za = TextSize(g, L("全选", "All"), sf);
            RectangleF rclear = D(W - pad - (zc.Width / sc + 18), cy + 2, zc.Width / sc + 18, 26);
            RectangleF rall = D(rclear.X / sc - (za.Width / sc + 18) - 6, cy + 2, za.Width / sc + 18, 26);
            Chip(g, L("全选", "All"), false, rall, "all", 0, 12);
            Chip(g, L("清空", "Clear"), false, rclear, "clear", 0, 12);

            float gy = 324;
            float gap = 10;
            float gcw = (cw - gap * 3) / 4f;
            float gch = 44;
            for (int i = 0; i < ORDER.Length; i++)
            {
                int id = ORDER[i];
                int r = i / 4, c = i % 4;
                RectangleF cr = D(pad + c * (gcw + gap), gy + r * (gch + 8), gcw, gch);
                bool on = chars.Contains(id);
                bool hov = hoverKey == "char:" + id;
                Color bgc = on ? ACCENT : (hov ? ELEV_HI : ELEV);
                Color fgc = on ? ACCENT_TEXT : TEXT;
                FillRound(g, cr, 10 * sc, bgc);
                if (!on) StrokeRound(g, cr, 10 * sc, hov ? SECONDARY : BORDER, Math.Max(1f, sc));
                string nm = cfg.language == 1 ? (EN.ContainsKey(id) ? EN[id] : ZH[id]) : ZH[id];
                string lab = on ? "✕ " + nm : nm;
                Font cf = fonts.Get(on ? 14 * sc : 14 * sc, false, false);
                TxtCenter(g, lab, cf, fgc, cr);
                Add(g, cr, "char", id);
            }

            float after = gy + 8 * (gch + 8) - 8;
            Txt(g, L("✕ = 跳过该角色（排位、休闲共用这份名单）。", "✕ = skip this fighter (shared by Ranked and Casual)."),
                fonts.Get(11 * sc, false, false), SECONDARY, pad * sc, (after + 12) * sc);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            string nk = "";
            for (int i = zones.Count - 1; i >= 0; i--)
                if (zones[i].rect.Contains(e.X, e.Y)) { nk = zones[i].key + ":" + zones[i].val; break; }
            if (nk != hoverKey) { hoverKey = nk; Cursor = nk == "" ? Cursors.Default : Cursors.Hand; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hoverKey != "") { hoverKey = ""; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            for (int i = zones.Count - 1; i >= 0; i--)
            {
                Zone z = zones[i];
                if (z.rect.Contains(e.X, e.Y)) { DoAction(z); return; }
            }
            // drag from anywhere that isn't a control
            ReleaseCapture();
            SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero);
        }

        void DoAction(Zone z)
        {
            if (z.key == "close") { Close(); return; }
            if (z.key == "min") { WindowState = FormWindowState.Minimized; return; }
            if (z.key == "lang") { cfg.language = cfg.language == 1 ? 0 : 1; Save(); hoverKey = ""; Invalidate(); return; }
            if (z.key == "mode")
            {
                int mi = z.val / 2, ci = z.val % 2;
                bool[] sk = mi == 0 ? cfg.ranked.skip : cfg.casual.skip;
                sk[ci] = !sk[ci];
                Save();
                return;
            }
            if (z.key == "conn")
            {
                int mi = z.val / 10, ci = z.val % 10;
                bool[] cn = mi == 0 ? cfg.ranked.connection : cfg.casual.connection;
                cn[ci] = !cn[ci];
                Save();
                return;
            }
            if (z.key == "char") { if (chars.Contains(z.val)) chars.Remove(z.val); else chars.Add(z.val); Save(); return; }
            if (z.key == "all") { foreach (int id in ORDER) chars.Add(id); Save(); return; }
            if (z.key == "clear") { chars.Clear(); Save(); return; }
        }

        void BuildRegion()
        {
            using (GraphicsPath p = RoundPath(new RectangleF(0, 0, Width, Height), 22 * sc))
                Region = new Region(p);
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); BuildRegion(); }

        protected override CreateParams CreateParams
        {
            get { CreateParams cp = base.CreateParams; cp.ClassStyle |= 0x20000; return cp; }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            base.OnFormClosed(e);
            fonts.Dispose();
        }

        [STAThread]
        static void Main()
        {
            try { SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Log("main start");
            try
            {
                MainForm f = new MainForm();
                Log("form made");
                Application.Run(f);
                Log("form closed");
            }
            catch (Exception ex)
            {
                Log("FATAL " + ex.ToString());
                try { MessageBox.Show(ex.ToString()); } catch { }
            }
        }
    }
}
