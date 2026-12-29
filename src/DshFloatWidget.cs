// DSH 桌面悬浮窗（WinForms / .NET Framework 4.8，C# 5 语法）
// 通过 %LOCALAPPDATA%\dsh-float-widget\bridge.json 找到 Host 插件的本地回环桥接。
using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace DshFloatWidget
{
    // 全局界面缩放：进程是 DPI 感知的，所有像素常量与字号统一乘 K（150% 屏幕时 K=1.25）。
    internal static class Ui
    {
        public static float K = 1f;
        // 字体单独加一档可读性缩放：版式骨架沿用 K，文字明显放大而不把整窗等比例吹胀。
        public static float TypeScale = 1.18f;

        public static void Init()
        {
            try
            {
                using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) K = Math.Max(1f, g.DpiX / 96f * 5f / 6f);
            }
            catch { K = 1f; }
        }

        public static int S(int v) { return (int)Math.Round(v * K, MidpointRounding.AwayFromZero); }
        public static float F(float v) { return v * K; }

        // 字号按磅值书写，内部换算成像素单位，避免跟随系统 DPI 再次放大。
        public static Font Font(string family, float points, FontStyle style)
        {
            return new Font(family, points * 96f / 72f * K * TypeScale, style, GraphicsUnit.Pixel);
        }
    }

    internal static class JsonHelp
    {
        public static Dictionary<string, object> AsDict(object value)
        {
            return value as Dictionary<string, object>;
        }

        public static object Get(Dictionary<string, object> dict, string key)
        {
            if (dict == null || !dict.ContainsKey(key)) return null;
            return dict[key];
        }

        public static Dictionary<string, object> Dict(Dictionary<string, object> dict, string key)
        {
            return AsDict(Get(dict, key));
        }

        public static List<object> AsList(object value)
        {
            List<object> list = new List<object>();
            if (value == null || value is string) return list;
            IEnumerable en = value as IEnumerable;
            if (en == null) return list;
            foreach (object item in en) list.Add(item);
            return list;
        }

        public static List<object> List(Dictionary<string, object> dict, string key)
        {
            return AsList(Get(dict, key));
        }

        public static string Str(Dictionary<string, object> dict, string key)
        {
            if (dict == null || !dict.ContainsKey(key) || dict[key] == null) return string.Empty;
            return Convert.ToString(dict[key]);
        }

        public static string Str(Dictionary<string, object> dict, string key, string fallback)
        {
            string value = Str(dict, key);
            return value.Length > 0 ? value : fallback;
        }

        public static bool Bool(Dictionary<string, object> dict, string key, bool fallback)
        {
            if (dict == null || !dict.ContainsKey(key) || dict[key] == null) return fallback;
            object value = dict[key];
            if (value is bool) return (bool)value;
            bool parsed;
            if (bool.TryParse(Convert.ToString(value), out parsed)) return parsed;
            return fallback;
        }

        public static int Int(Dictionary<string, object> dict, string key, int fallback)
        {
            if (dict == null || !dict.ContainsKey(key) || dict[key] == null) return fallback;
            try { return Convert.ToInt32(dict[key]); }
            catch { return fallback; }
        }
    }

    internal sealed class BridgeClient
    {
        private readonly HttpClient http;
        private readonly string bridgePath;
        private readonly JavaScriptSerializer serializer = new JavaScriptSerializer();
        private string lastBridgeRaw = string.Empty;
        private int port;
        private string token = string.Empty;

        public BridgeClient(string bridgePath)
        {
            this.bridgePath = bridgePath;
            this.http = new HttpClient();
            this.http.Timeout = TimeSpan.FromMilliseconds(1600);
        }

        public JavaScriptSerializer Serializer { get { return serializer; } }

        private bool LoadBridge()
        {
            try
            {
                if (!File.Exists(bridgePath)) return false;
                string raw = File.ReadAllText(bridgePath, Encoding.UTF8);
                if (raw != lastBridgeRaw || port == 0 || token.Length == 0)
                {
                    Dictionary<string, object> data = serializer.DeserializeObject(raw) as Dictionary<string, object>;
                    if (data == null) return false;
                    int newPort = JsonHelp.Int(data, "port", 0);
                    string newToken = JsonHelp.Str(data, "token");
                    if (newPort <= 0 || newToken.Length == 0) return false;
                    port = newPort;
                    token = newToken;
                    lastBridgeRaw = raw;
                }
                return true;
            }
            catch { return false; }
        }

        public async Task<Dictionary<string, object>> GetStateAsync()
        {
            if (!LoadBridge()) return null;
            try
            {
                using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:" + port + "/state"))
                {
                    request.Headers.Add("x-float-token", token);
                    request.Headers.Add("x-float-client", "widget");
                    using (HttpResponseMessage response = await http.SendAsync(request).ConfigureAwait(false))
                    {
                        string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        if (!response.IsSuccessStatusCode) return null;
                        Dictionary<string, object> data = serializer.DeserializeObject(body) as Dictionary<string, object>;
                        if (data == null || !JsonHelp.Bool(data, "ok", false)) return null;
                        return data;
                    }
                }
            }
            catch { return null; }
        }

        public async Task<Dictionary<string, object>> PostJsonAsync(string path, Dictionary<string, object> payload)
        {
            if (!LoadBridge())
            {
                Dictionary<string, object> missing = new Dictionary<string, object>();
                missing["ok"] = false;
                missing["error"] = "无法连接 DSH（找不到桥接文件）";
                return missing;
            }
            try
            {
                serializer.MaxJsonLength = 16 * 1024 * 1024;
                string json = serializer.Serialize(payload);
                using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:" + port + path))
                {
                    request.Headers.Add("x-float-token", token);
                    request.Headers.Add("x-float-client", "widget");
                    request.Content = new StringContent(json, Encoding.UTF8, "application/json");
                    using (HttpResponseMessage response = await http.SendAsync(request).ConfigureAwait(false))
                    {
                        string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        Dictionary<string, object> data = null;
                        try { data = serializer.DeserializeObject(body) as Dictionary<string, object>; }
                        catch { data = null; }
                        if (data == null)
                        {
                            data = new Dictionary<string, object>();
                            data["ok"] = response.IsSuccessStatusCode;
                            if (!response.IsSuccessStatusCode) data["error"] = "HTTP " + (int)response.StatusCode;
                        }
                        return data;
                    }
                }
            }
            catch (Exception ex)
            {
                Dictionary<string, object> error = new Dictionary<string, object>();
                error["ok"] = false;
                error["error"] = "请求失败：" + ex.Message;
                return error;
            }
        }

        public Dictionary<string, object> PostJsonBlocking(string path, Dictionary<string, object> payload)
        {
            // 退出/关闭前等待 Host 落盘完成，避免进程先结束导致设置丢失。
            try { return PostJsonAsync(path, payload).GetAwaiter().GetResult(); }
            catch { return null; }
        }
    }

    // ak-ui 风格控件：方硬切角、中性石墨表面、功能色只作信号。
    internal enum AkButtonKind
    {
        Primary,
        Success,
        Danger,
        Secondary,
        Ghost
    }

    // ak-ui semantic tokens: keep signal roles centralized so state changes
    // remain legible without turning every surface into a neon decoration.
    internal static class AkTokens
    {
        public static readonly Color Canvas = Color.FromArgb(5, 8, 13);
        public static readonly Color Panel = Color.FromArgb(8, 13, 21);
        public static readonly Color Raised = Color.FromArgb(13, 21, 33);
        public static readonly Color Inverse = Color.FromArgb(7, 11, 18);
        public static readonly Color Line = Color.FromArgb(32, 64, 98);
        public static readonly Color LineQuiet = Color.FromArgb(20, 40, 64);
        public static readonly Color Text = Color.FromArgb(230, 240, 248);
        public static readonly Color TextSecondary = Color.FromArgb(140, 166, 190);
        public static readonly Color TextQuiet = Color.FromArgb(88, 116, 146);
        public static readonly Color Info = Color.FromArgb(46, 160, 255);
        public static readonly Color Action = Color.FromArgb(238, 162, 46);
        public static readonly Color Success = Color.FromArgb(70, 196, 124);
        public static readonly Color Danger = Color.FromArgb(226, 66, 58);
        public static readonly Color Emphasis = Color.FromArgb(255, 132, 34);
    }

    // Death Stranding 风格 HUD 图元：细线、宽字距英文、开罗尔蓝节点环、橙色小标签。
    internal static class DsHud
    {
        public static readonly Color Chiral = Color.FromArgb(46, 160, 255);
        public static readonly Color Strand = Color.FromArgb(255, 176, 64);
        public static readonly Color Cargo = Color.FromArgb(255, 132, 34);

        public static int Spaced(Graphics g, string text, Font font, Color color, int x, int y, int gap)
        {
            TextFormatFlags f = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
            foreach (char c in text)
            {
                string s = c.ToString();
                if (c != ' ') TextRenderer.DrawText(g, s, font, new Point(x, y), color, f);
                x += (c == ' ' ? Ui.S(4) : TextRenderer.MeasureText(g, s, font, Size.Empty, f).Width) + gap;
            }
            return x;
        }

        // 同心圆节点：实心核 + 两圈渐淡光环。
        public static void Node(Graphics g, float cx, float cy, float r, Color c, int alpha)
        {
            using (SolidBrush halo = new SolidBrush(Color.FromArgb(alpha / 5, c)))
                g.FillEllipse(halo, cx - r, cy - r, r * 2, r * 2);
            using (Pen ring = new Pen(Color.FromArgb(alpha, c), 1F))
            {
                g.DrawEllipse(ring, cx - r, cy - r, r * 2, r * 2);
                g.DrawEllipse(ring, cx - r * .55f, cy - r * .55f, r * 1.1f, r * 1.1f);
            }
            using (SolidBrush core = new SolidBrush(Color.FromArgb(Math.Min(255, alpha + 60), 225, 244, 255)))
                g.FillEllipse(core, cx - Ui.F(1.5f), cy - Ui.F(1.5f), Ui.F(3f), Ui.F(3f));
        }

        public static void Brackets(Graphics g, Rectangle r, int len, Color c)
        {
            using (Pen p = new Pen(c, 1F))
            {
                g.DrawLines(p, new Point[] { new Point(r.Left, r.Top + len), new Point(r.Left, r.Top), new Point(r.Left + len, r.Top) });
                g.DrawLines(p, new Point[] { new Point(r.Right - len, r.Top), new Point(r.Right, r.Top), new Point(r.Right, r.Top + len) });
                g.DrawLines(p, new Point[] { new Point(r.Left, r.Bottom - len), new Point(r.Left, r.Bottom), new Point(r.Left + len, r.Bottom) });
                g.DrawLines(p, new Point[] { new Point(r.Right - len, r.Bottom), new Point(r.Right, r.Bottom), new Point(r.Right, r.Bottom - len) });
            }
        }

        // 地图动态层：节点脉冲环、雷达扫掠、沿绳索流动的数据包。与 Map 使用同一组节点坐标。
        public static void Live(Graphics g, int w, int h, int ms)
        {
            if (w < 40 || h < 40) return;
            PointF[] n = { new PointF(w * .14f, h * .84f), new PointF(w * .40f, h * .70f), new PointF(w * .72f, h * .66f), new PointF(w * .86f, h * .22f) };
            float cx = n[2].X, cy = n[2].Y;

            float sweep = (ms % 7000) / 7000f * 360f;
            float sr = Math.Max(w, h) * .52f;
            for (int i = 0; i < 6; i++)
                using (SolidBrush b = new SolidBrush(Color.FromArgb(22 - i * 3, Chiral)))
                    g.FillPie(b, cx - sr, cy - sr, sr * 2, sr * 2, sweep - (i + 1) * 7f, 7f);
            using (Pen edge = new Pen(Color.FromArgb(70, Chiral), 1F))
            {
                double a = sweep * Math.PI / 180.0;
                g.DrawLine(edge, cx, cy, cx + (float)Math.Cos(a) * sr, cy + (float)Math.Sin(a) * sr);
            }

            float[] size = { Ui.F(9f), Ui.F(5f), Ui.F(17f), Ui.F(11f) };
            for (int i = 0; i < n.Length; i++)
            {
                float k = ((ms + i * 650) % 2600) / 2600f;
                float r = size[i] + k * size[i] * 1.6f;
                using (Pen ring = new Pen(Color.FromArgb((int)((1 - k) * 110), Chiral), 1F))
                    g.DrawEllipse(ring, n[i].X - r, n[i].Y - r, r * 2, r * 2);
            }

            for (int i = 0; i < 2; i++)
            {
                float u = ((ms + i * 2100) % 4200) / 4200f * 3f;
                int seg = Math.Min(2, (int)u);
                float f = u - seg;
                float x = n[seg].X + (n[seg + 1].X - n[seg].X) * f;
                float y = n[seg].Y + (n[seg + 1].Y - n[seg].Y) * f;
                float tf = Math.Max(0f, f - .18f);
                using (Pen tail = new Pen(Color.FromArgb(150, Strand), Ui.F(2f)))
                    g.DrawLine(tail, n[seg].X + (n[seg + 1].X - n[seg].X) * tf, n[seg].Y + (n[seg + 1].Y - n[seg].Y) * tf, x, y);
                using (SolidBrush dot = new SolidBrush(Color.FromArgb(235, 255, 214, 150))) g.FillEllipse(dot, x - Ui.F(2f), y - Ui.F(2f), Ui.F(4f), Ui.F(4f));
            }
        }

        // 任务简报地图底纹：经纬网格、扫描楔形、同心弧、连接线与节点。
        public static void Map(Graphics g, int w, int h)
        {
            if (w < 40 || h < 40) return;
            using (Pen grid = new Pen(Color.FromArgb(18, Chiral), 1F))
            {
                for (int x = Ui.S(24); x < w; x += Ui.S(48)) g.DrawLine(grid, x, 0, x, h);
                for (int y = Ui.S(24); y < h; y += Ui.S(48)) g.DrawLine(grid, 0, y, w, y);
            }
            using (SolidBrush wedge = new SolidBrush(Color.FromArgb(14, Chiral)))
                g.FillPolygon(wedge, new PointF[] { new PointF(w * .72f, h * .66f), new PointF(w, h * .30f), new PointF(w, h * .58f) });
            using (Pen arc = new Pen(Color.FromArgb(24, Chiral), 1F))
            {
                for (int i = 1; i <= 3; i++)
                {
                    float rr = Math.Max(w, h) * .26f * i;
                    g.DrawEllipse(arc, w * .72f - rr, h * .66f - rr, rr * 2, rr * 2);
                }
            }
            PointF a = new PointF(w * .14f, h * .84f), b = new PointF(w * .40f, h * .70f), c = new PointF(w * .72f, h * .66f), d = new PointF(w * .86f, h * .22f);
            using (Pen link = new Pen(Color.FromArgb(64, Strand), 1F)) g.DrawLines(link, new PointF[] { a, b, c, d });
            using (Pen link2 = new Pen(Color.FromArgb(34, 200, 230, 255), 1F))
                g.DrawBezier(link2, a, new PointF(w * .2f, h * .3f), new PointF(w * .6f, h * .15f), d);
            Node(g, a.X, a.Y, Ui.F(9f), Chiral, 80);
            Node(g, b.X, b.Y, Ui.F(5f), Chiral, 70);
            Node(g, c.X, c.Y, Ui.F(17f), Chiral, 90);
            Node(g, d.X, d.Y, Ui.F(11f), Chiral, 80);
        }
    }

    internal static class AkGeometry
    {
        public static GraphicsPath Notch(Rectangle r, int cutTopRight, int cutBottomLeft, int cutBottomRight)
        {
            int l = r.Left;
            int t = r.Top;
            int ri = r.Right;
            int bo = r.Bottom;
            int tr = Math.Max(0, Math.Min(cutTopRight, Math.Min(r.Width, r.Height) / 2));
            int bl = Math.Max(0, Math.Min(cutBottomLeft, Math.Min(r.Width, r.Height) / 2));
            int br = Math.Max(0, Math.Min(cutBottomRight, Math.Min(r.Width, r.Height) / 2));
            List<Point> pts = new List<Point>();
            pts.Add(new Point(l, t));
            if (tr > 0) { pts.Add(new Point(ri - tr, t)); pts.Add(new Point(ri, t + tr)); }
            else pts.Add(new Point(ri, t));
            if (br > 0) { pts.Add(new Point(ri, bo - br)); pts.Add(new Point(ri - br, bo)); }
            else pts.Add(new Point(ri, bo));
            if (bl > 0) { pts.Add(new Point(l + bl, bo)); pts.Add(new Point(l, bo - bl)); }
            else pts.Add(new Point(l, bo));
            GraphicsPath path = new GraphicsPath();
            path.AddPolygon(pts.ToArray());
            path.CloseFigure();
            return path;
        }
    }

    internal sealed class AkButton : Button
    {
    internal sealed class AkButtonPlaceholder { }
        private bool hover;
        private bool pressed;
        private AkButtonKind kind = AkButtonKind.Secondary;
        private bool active;
        private int cut = 6;

        public AkButtonKind Kind
        {
            get { return kind; }
            set { if (kind != value) { kind = value; Invalidate(); } }
        }

        public bool Active
        {
            get { return active; }
            set { if (active != value) { active = value; Invalidate(); } }
        }

        public int Cut
        {
            get { return cut; }
            set { cut = Math.Max(0, Math.Min(10, value)); Invalidate(); }
        }

        public AkButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            UseVisualStyleBackColor = false;
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            hover = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            hover = false;
            pressed = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs mevent)
        {
            pressed = true;
            Invalidate();
            base.OnMouseDown(mevent);
        }

        protected override void OnMouseUp(MouseEventArgs mevent)
        {
            pressed = false;
            Invalidate();
            base.OnMouseUp(mevent);
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            Invalidate();
            base.OnEnabledChanged(e);
        }

        protected override void OnGotFocus(EventArgs e)
        {
            Invalidate();
            base.OnGotFocus(e);
        }

        protected override void OnLostFocus(EventArgs e)
        {
            Invalidate();
            base.OnLostFocus(e);
        }

        protected override void OnPaint(PaintEventArgs pevent)
        {
            Graphics g = pevent.Graphics;
            if (BackColor.A < 255) base.OnPaintBackground(pevent); // 毛玻璃底上切角与幽灵按钮不留黑块
            else g.Clear(Parent != null && Parent.BackColor.A == 255 ? Parent.BackColor : BackColor); // 切角处不残留缓冲区脏像素
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            Rectangle r = new Rectangle(0, 0, Math.Max(1, Width - 1), Math.Max(1, Height - 1));
            Color fill;
            Color border;
            Color fg;

            if (!Enabled)
            {
                fill = Color.FromArgb(13, 18, 26);
                border = Color.FromArgb(28, 42, 58);
                fg = AkTokens.TextQuiet;
            }
            else if (kind == AkButtonKind.Primary)
            {
                fill = pressed ? Color.FromArgb(208, 136, 30) : (hover ? Color.FromArgb(255, 188, 88) : Color.FromArgb(238, 162, 46));
                border = Color.FromArgb(255, 196, 104);
                fg = Color.FromArgb(8, 13, 21);
            }
            else if (kind == AkButtonKind.Success)
            {
                fill = pressed ? Color.FromArgb(53, 168, 102) : (hover ? Color.FromArgb(89, 211, 141) : Color.FromArgb(70, 196, 124));
                border = Color.FromArgb(105, 224, 154);
                fg = Color.FromArgb(15, 26, 19);
            }
            else if (kind == AkButtonKind.Danger)
            {
                fill = pressed ? Color.FromArgb(173, 40, 40) : (hover ? Color.FromArgb(240, 82, 82) : Color.FromArgb(226, 66, 58));
                border = Color.FromArgb(255, 112, 112);
                fg = Color.FromArgb(255, 255, 255);
            }
            else if (kind == AkButtonKind.Ghost)
            {
                fill = active ? Color.FromArgb(8, 42, 84) : (pressed ? Color.FromArgb(16, 32, 52) : (hover ? Color.FromArgb(16, 34, 56) : BackColor));
                border = active ? Color.FromArgb(46, 150, 235) : (hover ? Color.FromArgb(40, 84, 128) : Color.FromArgb(20, 42, 68));
                fg = active ? Color.FromArgb(127, 212, 255) : (hover ? Color.FromArgb(230, 240, 248) : Color.FromArgb(140, 166, 190));
            }
            else
            {
                fill = active ? Color.FromArgb(8, 42, 84) : (pressed ? Color.FromArgb(18, 40, 66) : (hover ? Color.FromArgb(16, 34, 56) : Color.FromArgb(10, 18, 30)));
                border = active ? Color.FromArgb(46, 150, 235) : (hover ? Color.FromArgb(70, 144, 210) : Color.FromArgb(32, 64, 98));
                fg = active ? Color.FromArgb(159, 216, 255) : Color.FromArgb(230, 240, 248);
            }

            using (GraphicsPath path = AkGeometry.Notch(r, 0, 0, Ui.S(Cut)))
            using (SolidBrush brush = new SolidBrush(fill))
            using (Pen pen = new Pen(border, 1F))
            {
                g.FillPath(brush, path);
                g.DrawPath(pen, path);
                if ((kind == AkButtonKind.Success || kind == AkButtonKind.Danger) && Enabled)
                {
                    using (SolidBrush rb = new SolidBrush(border)) g.FillRectangle(rb, 0, 1, Ui.S(3), Math.Max(1, Height - Ui.S(2)));
                }
                if (kind == AkButtonKind.Secondary && Enabled)
                {
                    // 左侧细信号轨：悬停/激活时由信息蓝点亮。
                    Color rail = active ? Color.FromArgb(46, 160, 255) : (hover ? Color.FromArgb(46, 160, 255) : Color.FromArgb(28, 92, 160));
                    using (SolidBrush rb = new SolidBrush(rail)) g.FillRectangle(rb, 0, 1, Ui.S(3), Math.Max(1, Height - Ui.S(2)));
                }
            }

            TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
            bool leftAlign = (TextAlign == ContentAlignment.MiddleLeft || TextAlign == ContentAlignment.TopLeft || TextAlign == ContentAlignment.BottomLeft);
            Rectangle textRect;
            if (leftAlign)
            {
                flags |= TextFormatFlags.Left;
                textRect = new Rectangle(Ui.S(12), 0, Math.Max(Ui.S(8), Width - Ui.S(20)), Height);
                if (Height > Ui.S(40)) flags = (flags & ~TextFormatFlags.SingleLine) | TextFormatFlags.WordBreak; // 长选项换行
            }
            else
            {
                flags |= TextFormatFlags.HorizontalCenter;
                textRect = new Rectangle(Ui.S(4), 0, Math.Max(Ui.S(8), Width - Ui.S(8)), Height);
            }
            if (Text.Length <= 3 && !leftAlign) flags = flags & ~TextFormatFlags.EndEllipsis;
            TextRenderer.DrawText(g, Text, Font, textRect, fg, flags);

            if (Focused && ShowFocusCues)
            {
                using (Pen fp = new Pen(kind == AkButtonKind.Primary || kind == AkButtonKind.Success ? Color.FromArgb(8, 13, 21) : Color.FromArgb(238, 162, 46), 1F))
                {
                    fp.DashStyle = DashStyle.Dot;
                    g.DrawRectangle(fp, Ui.S(2), Ui.S(2), Math.Max(1, Width - Ui.S(5)), Math.Max(1, Height - Ui.S(5)));
                }
            }
        }
    }

    // 带细边与信号色左轨的石墨面板；切角只用于大轮廓，不堆叠装饰。
    internal sealed class AkPanel : Panel
    {
        private Color borderColor = Color.Empty;
        private Color accentColor = Color.Empty;
        private Color focusAccent = Color.Empty;
        private bool focused;
        private int railWidth = 3;
        public int CutTopRight = 0;
        public int CutBottomLeft = 0;
        public int CutBottomRight = 0;

        public Color BorderColor
        {
            get { return borderColor; }
            set { borderColor = value; Invalidate(); }
        }

        public Color AccentColor
        {
            get { return accentColor; }
            set { accentColor = value; Invalidate(); }
        }

        public Color FocusAccent
        {
            get { return focusAccent; }
            set { focusAccent = value; }
        }

        public bool FocusedLook
        {
            get { return focused; }
            set { if (focused != value) { focused = value; Invalidate(); } }
        }

        public int RailWidth
        {
            get { return railWidth; }
            set { railWidth = Math.Max(0, Math.Min(6, value)); Invalidate(); }
        }

        public AkPanel()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            Rectangle r = new Rectangle(0, 0, Math.Max(1, Width - 1), Math.Max(1, Height - 1));
            using (GraphicsPath path = AkGeometry.Notch(r, Ui.S(CutTopRight), Ui.S(CutBottomLeft), Ui.S(CutBottomRight)))
            {
                if (Parent != null && Parent.BackColor.A == 255) g.Clear(Parent.BackColor);
                using (SolidBrush b = new SolidBrush(BackColor)) g.FillPath(b, path);
                if (borderColor != Color.Empty)
                {
                    using (Pen p = new Pen(borderColor, 1F)) g.DrawPath(p, path);
                }
                Color rail = (focused && focusAccent != Color.Empty) ? focusAccent : accentColor;
                if (rail != Color.Empty)
                {
                    using (SolidBrush rb = new SolidBrush(rail))
                    {
                        if (RailWidth > 0) g.FillRectangle(rb, 0, 1, Ui.S(RailWidth), Math.Min(Ui.S(18), Math.Max(1, Height - Ui.S(2))));
                    }
                }
                DsHud.Brackets(g, r, Ui.S(8), Color.FromArgb(150, DsHud.Chiral));
            }
        }
    }

    // 多选项：与 AkButton 次级样式一致的自绘复选行（保留原生键盘与无障碍行为）。
    internal sealed class AkCheck : CheckBox
    {
        private bool hover;

        public AkCheck()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = new Rectangle(0, 0, Math.Max(1, Width - 1), Math.Max(1, Height - 1));
            Color fill = Checked ? Color.FromArgb(8, 42, 84) : (hover ? Color.FromArgb(16, 34, 56) : Color.FromArgb(10, 18, 30));
            using (GraphicsPath path = AkGeometry.Notch(r, 0, 0, Ui.S(5)))
            using (SolidBrush b = new SolidBrush(fill))
            using (Pen p = new Pen(Checked ? Color.FromArgb(46, 150, 235) : (hover ? Color.FromArgb(70, 144, 210) : AkTokens.Line), 1F))
            {
                g.FillPath(b, path);
                g.DrawPath(p, path);
            }
            using (SolidBrush rail = new SolidBrush(Checked || hover ? AkTokens.Info : Color.FromArgb(28, 92, 160)))
                g.FillRectangle(rail, 0, 1, Ui.S(3), Math.Max(1, Height - Ui.S(2)));
            int s = Ui.S(14);
            Rectangle box = new Rectangle(Ui.S(12), (Height - s) / 2, s, s);
            using (SolidBrush bb = new SolidBrush(Checked ? AkTokens.Info : AkTokens.Canvas))
            using (Pen bp = new Pen(AkTokens.Info, 1F))
            {
                g.FillRectangle(bb, box);
                g.DrawRectangle(bp, box);
            }
            if (Checked)
            {
                using (Pen tick = new Pen(AkTokens.Canvas, Ui.F(2f)))
                    g.DrawLines(tick, new Point[] { new Point(box.X + s / 5, box.Y + s / 2), new Point(box.X + s * 2 / 5, box.Y + s * 7 / 10), new Point(box.X + s * 4 / 5, box.Y + s * 3 / 10) });
            }
            TextRenderer.DrawText(g, Text, Font, new Rectangle(Ui.S(34), 0, Math.Max(Ui.S(8), Width - Ui.S(42)), Height), AkTokens.Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            if (Focused && ShowFocusCues)
            {
                using (Pen fp = new Pen(AkTokens.Action, 1F))
                {
                    fp.DashStyle = DashStyle.Dot;
                    g.DrawRectangle(fp, Ui.S(2), Ui.S(2), Math.Max(1, Width - Ui.S(5)), Math.Max(1, Height - Ui.S(5)));
                }
            }
        }
    }

    internal sealed class AkMenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return AkTokens.Raised; } }
        public override Color MenuBorder { get { return AkTokens.Line; } }
        public override Color MenuItemBorder { get { return AkTokens.Info; } }
        public override Color MenuItemSelected { get { return Color.FromArgb(16, 34, 56); } }
        public override Color SeparatorDark { get { return AkTokens.Line; } }
        public override Color SeparatorLight { get { return AkTokens.Raised; } }
    }

    // 原生 ComboBox 的 Flat 边框在深色下偏亮，WM_PAINT 后覆盖为石墨细边与信息蓝底线。
    internal sealed class AkCombo : ComboBox
    {
        public Color BorderColor = Color.FromArgb(32, 64, 98);
        public Color BottomSignal = Color.FromArgb(46, 160, 255);

        public AkCombo()
        {
            FlatStyle = FlatStyle.Flat;
            DrawMode = DrawMode.OwnerDrawFixed;
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg == 0x000F && IsHandleCreated && !IsDisposed)
            {
                try
                {
                    using (Graphics g = Graphics.FromHwnd(Handle))
                    using (Pen p = new Pen(BorderColor, 1F))
                    using (Pen signal = new Pen(BottomSignal, 1F))
                    {
                        // 盖掉原生浅色下拉按钮，换成深色底 + 开罗尔蓝尖角。
                        int bw = SystemInformation.VerticalScrollBarWidth + Ui.S(2);
                        using (SolidBrush cover = new SolidBrush(BackColor)) g.FillRectangle(cover, Width - bw, 1, bw - 1, Height - Ui.S(2));
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        float ax = Width - bw / 2f, ay = Height / 2f;
                        using (Pen chevron = new Pen(BottomSignal, Ui.F(1.6f)))
                            g.DrawLines(chevron, new PointF[] { new PointF(ax - Ui.S(4), ay - Ui.S(2)), new PointF(ax, ay + Ui.S(2)), new PointF(ax + Ui.S(4), ay - Ui.S(2)) });
                        g.SmoothingMode = SmoothingMode.None;
                        g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
                        g.DrawLine(signal, 1, Height - 1, Width - Ui.S(2), Height - 1);
                        using (SolidBrush mark = new SolidBrush(DsHud.Cargo)) g.FillRectangle(mark, 0, Height - Ui.S(3), Ui.S(10), Ui.S(3));
                    }
                }
                catch { }
            }
        }
    }

    // ak-ui 风格胶囊开关：自绘轨道、滑块与“开/关”状态字，支持鼠标与键盘。
    internal sealed class AkSwitch : Control
    {
        private bool @checked = false;
        private bool hover = false;
        private bool pressed = false;

        public bool Checked
        {
            get { return @checked; }
            set
            {
                if (@checked == value) return;
                @checked = value;
                Invalidate();
            }
        }

        public AkSwitch()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, true);
            BackColor = AkTokens.Panel;
            Font = Ui.Font("Microsoft YaHei UI", 8.2F, FontStyle.Bold);
            Cursor = Cursors.Hand;
            TabStop = true;
            AccessibleRole = AccessibleRole.CheckButton;
        }

        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }

        protected override void OnMouseLeave(EventArgs e)
        {
            hover = false;
            pressed = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                pressed = true;
                Focus();
                Invalidate();
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                pressed = false;
                Invalidate();
            }
            base.OnMouseUp(e);
        }

        protected override void OnClick(EventArgs e)
        {
            Checked = !Checked;
            base.OnClick(e);
        }

        protected override bool IsInputKey(Keys keyData)
        {
            if (keyData == Keys.Enter || keyData == Keys.Space) return true;
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                OnClick(EventArgs.Empty);
                return;
            }
            base.OnKeyDown(e);
        }

        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (SolidBrush bg = new SolidBrush(BackColor)) g.FillRectangle(bg, ClientRectangle);
            int w = Width;
            int h = Height;
            int trackHeight = Math.Min(Ui.S(26), Math.Max(Ui.S(16), h - Ui.S(2)));
            Rectangle track = new Rectangle(1, (h - trackHeight) / 2, Math.Max(Ui.S(24), w - Ui.S(2)), trackHeight);
            Color fill = @checked ? (pressed ? Color.FromArgb(24, 74, 95) : Color.FromArgb(18, 57, 74)) : (pressed ? Color.FromArgb(44, 48, 52) : AkTokens.Raised);
            Color border = @checked ? AkTokens.Info : (hover ? AkTokens.Line : AkTokens.LineQuiet);
            if (@checked && hover) border = Color.FromArgb(116, 200, 240);
            using (GraphicsPath path = AkGeometry.Notch(track, 0, 0, Ui.S(6)))
            using (SolidBrush b = new SolidBrush(fill))
            using (Pen p = new Pen(border, Ui.F(1.2f)))
            {
                g.FillPath(b, path);
                g.DrawPath(p, path);
            }
            int knob = Math.Max(Ui.S(14), track.Height - Ui.S(8));
            int kx = @checked ? track.Right - knob - Ui.S(4) : track.Left + Ui.S(4);
            int ky = track.Top + (track.Height - knob) / 2;
            using (SolidBrush kb = new SolidBrush(@checked ? AkTokens.Info : Color.FromArgb(154, 160, 163)))
            using (SolidBrush shine = new SolidBrush(@checked ? Color.FromArgb(176, 224, 247) : Color.FromArgb(198, 202, 203)))
            {
                g.FillRectangle(kb, kx, ky, knob, knob);
                g.FillRectangle(shine, kx + Ui.S(3), ky + Ui.S(3), Math.Max(Ui.S(3), knob / 3), Math.Max(Ui.S(2), knob / 6));
            }
            Color fg = @checked ? Color.FromArgb(190, 231, 249) : AkTokens.TextSecondary;
            Rectangle tr = @checked
                ? new Rectangle(track.Left + Ui.S(6), track.Top, Math.Max(Ui.S(8), track.Width - knob - Ui.S(12)), track.Height)
                : new Rectangle(track.Left + knob + Ui.S(6), track.Top, Math.Max(Ui.S(8), track.Width - knob - Ui.S(12)), track.Height);
            TextRenderer.DrawText(g, @checked ? "开" : "关", Font, tr, fg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            if (Focused && ShowFocusCues)
            {
                Rectangle fr = Rectangle.Inflate(track, 1, 1);
                ControlPaint.DrawFocusRectangle(g, fr, AkTokens.Text, fill);
            }
        }
    }

    // ak-ui 风格的细轨滑条：用于窗口透明度等强度调节，支持拖动、滚轮与键盘。
    internal sealed class AkSlider : Control
    {
        private int minimum = 0;
        private int maximum = 55;
        private int value = 0;
        private bool hover = false;
        private bool pressed = false;

        public event EventHandler ValueChanged;

        public int Minimum
        {
            get { return minimum; }
            set
            {
                if (value > maximum) maximum = value;
                minimum = value;
                ClampValue();
                Invalidate();
            }
        }

        public int Maximum
        {
            get { return maximum; }
            set
            {
                maximum = Math.Max(value, minimum);
                ClampValue();
                Invalidate();
            }
        }

        public int Value
        {
            get { return value; }
            set
            {
                int next = Math.Max(minimum, Math.Min(maximum, value));
                if (next == this.value) return;
                this.value = next;
                Invalidate();
                OnValueChanged(EventArgs.Empty);
            }
        }

        public AkSlider()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, true);
            BackColor = AkTokens.Panel;
            Cursor = Cursors.Hand;
            TabStop = true;
            AccessibleRole = AccessibleRole.Slider;
            Height = Ui.S(26);
        }

        private void OnValueChanged(EventArgs e)
        {
            EventHandler handler = ValueChanged;
            if (handler != null) handler(this, e);
        }

        private void ClampValue()
        {
            int next = Math.Max(minimum, Math.Min(maximum, value));
            if (next == value) return;
            value = next;
            OnValueChanged(EventArgs.Empty);
        }

        private Rectangle TrackRectangle()
        {
            int pad = Ui.S(10);
            int h = Ui.S(6);
            return new Rectangle(pad, Math.Max(0, (Height - h) / 2), Math.Max(Ui.S(10), Width - pad * 2), h);
        }

        private void SetFromX(int x)
        {
            Rectangle track = TrackRectangle();
            double ratio = (double)(x - track.Left) / Math.Max(1, track.Width);
            ratio = Math.Max(0.0, Math.Min(1.0, ratio));
            Value = minimum + (int)Math.Round(ratio * (maximum - minimum));
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }

        protected override void OnMouseLeave(EventArgs e)
        {
            hover = false;
            if (!pressed) Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                pressed = true;
                Focus();
                SetFromX(e.X);
                Capture = true;
                Invalidate();
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (pressed && (e.Button & MouseButtons.Left) == MouseButtons.Left) SetFromX(e.X);
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                pressed = false;
                Capture = false;
                Invalidate();
            }
            base.OnMouseUp(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (e.Delta != 0) Value = Math.Max(minimum, Math.Min(maximum, value + (e.Delta > 0 ? 2 : -2)));
            base.OnMouseWheel(e);
        }

        protected override bool IsInputKey(Keys keyData)
        {
            switch (keyData)
            {
                case Keys.Left:
                case Keys.Right:
                case Keys.Up:
                case Keys.Down:
                case Keys.Home:
                case Keys.End:
                case Keys.PageUp:
                case Keys.PageDown:
                    return true;
            }
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            int next = value;
            if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Down) next -= 2;
            else if (e.KeyCode == Keys.Right || e.KeyCode == Keys.Up) next += 2;
            else if (e.KeyCode == Keys.PageDown) next -= 10;
            else if (e.KeyCode == Keys.PageUp) next += 10;
            else if (e.KeyCode == Keys.Home) next = minimum;
            else if (e.KeyCode == Keys.End) next = maximum;
            else { base.OnKeyDown(e); return; }
            e.Handled = true;
            e.SuppressKeyPress = true;
            Value = next;
        }

        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (SolidBrush bg = new SolidBrush(BackColor)) g.FillRectangle(bg, ClientRectangle);
            Rectangle track = TrackRectangle();
            double ratio = maximum > minimum ? (double)(value - minimum) / (maximum - minimum) : 0.0;
            int knob = Ui.S(14);
            int cy = track.Top + track.Height / 2;
            int cx = track.Left + (int)Math.Round(track.Width * ratio);
            using (GraphicsPath trackPath = AkGeometry.Notch(track, 0, 0, 0))
            using (SolidBrush trackFill = new SolidBrush(AkTokens.Raised))
            using (Pen trackBorder = new Pen(hover || Focused ? AkTokens.Line : AkTokens.LineQuiet, Ui.F(1.1f)))
            {
                g.FillPath(trackFill, trackPath);
                g.DrawPath(trackBorder, trackPath);
            }
            int filled = cx - track.Left;
            if (filled > 1)
            {
                Rectangle fillRect = new Rectangle(track.Left, track.Top, Math.Min(track.Width, filled), track.Height);
                using (GraphicsPath fillPath = AkGeometry.Notch(fillRect, 0, 0, 0))
                using (SolidBrush fillBrush = new SolidBrush(pressed ? Color.FromArgb(116, 200, 240) : AkTokens.Info))
                {
                    g.FillPath(fillBrush, fillPath);
                }
            }
            Rectangle knobRect = new Rectangle(cx - knob / 3, cy - knob / 2, knob * 2 / 3, knob);
            using (SolidBrush knobBrush = new SolidBrush(hover || Focused || pressed ? Color.FromArgb(176, 224, 247) : Color.FromArgb(210, 231, 241)))
            using (Pen knobBorder = new Pen(AkTokens.Info, Ui.F(1.5f)))
            {
                g.FillRectangle(knobBrush, knobRect);
                g.DrawRectangle(knobBorder, knobRect);
            }
            if (Focused && ShowFocusCues)
            {
                Rectangle fr = new Rectangle(track.Left - Ui.S(2), Ui.S(2), track.Width + Ui.S(4), Height - Ui.S(4));
                ControlPaint.DrawFocusRectangle(g, fr, AkTokens.Text, BackColor);
            }
        }
    }

    internal sealed class ChatLine
    {
        public readonly string Label;
        public readonly string Text;
        public readonly Color LabelColor;
        public readonly bool ShowLabel;
        public readonly Color TextColor;

        public ChatLine(string label, string text, Color labelColor, bool showLabel, Color textColor)
        {
            Label = label;
            Text = text;
            LabelColor = labelColor;
            ShowLabel = showLabel;
            TextColor = textColor;
        }
    }

    // 自绘聊天列表：背景图 + 暗色遮罩 + 文本，支持滚轮、键盘翻页和滚动条拖动。
    internal sealed class ChatView : Control
    {
        private static int PadLeft { get { return Ui.S(14); } }
        private static int PadRight { get { return Ui.S(14); } }
        private static int PadTop { get { return Ui.S(10); } }
        private static int PadBottom { get { return Ui.S(12); } }

        private readonly Font fontNormal;
        private readonly Font fontBold;
        private readonly Color bgColor;
        private readonly Color textMain;
        private readonly Color textMuted;
        private readonly List<ChatLine> lines = new List<ChatLine>();
        private Image backgroundImage;
        private Bitmap blurredBackground;
        private int blurredWidth = -1;
        private int blurredHeight = -1;
        private int blurredRadius = -1;
        private int backgroundVersion = 0;
        private int blurredVersion = -1;
        private int blurRadius = 0;
        private int frostLevel = 0;
        private float scroll = 0f;
        private float lastMaxScroll = 0f;
        private bool pendingScrollBottom = true;
        private bool draggingThumb = false;
        private int dragStartY = 0;
        private float dragStartScroll = 0f;
        private Rectangle thumbRect = Rectangle.Empty;

        public ChatView(Font normal, Font bold, Color bg, Color main, Color muted)
        {
            fontNormal = normal;
            fontBold = bold;
            bgColor = bg;
            textMain = main;
            textMuted = muted;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = bg;
            TabStop = false;
            AccessibleName = "对话记录";
            Cursor = Cursors.Default;
        }

        private System.Windows.Forms.Timer liveTimer;
        private int scanStart = -100000;
        private string lastLinesSig;
        private const int ScanMs = 620;

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (liveTimer != null) return;
            liveTimer = new System.Windows.Forms.Timer();
            liveTimer.Interval = 60;
            liveTimer.Tick += delegate
            {
                Form f = FindForm();
                if (Visible && f != null && f.Visible && f.WindowState == FormWindowState.Normal) Invalidate();
            };
            liveTimer.Start();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && liveTimer != null) { liveTimer.Dispose(); liveTimer = null; }
            base.Dispose(disposing);
        }

        public void SetLines(List<ChatLine> next)
        {
            string sig = next == null || next.Count == 0 ? string.Empty : next.Count + "|" + next[next.Count - 1].Label + "|" + next[next.Count - 1].Text;
            if (lastLinesSig != null && sig != lastLinesSig) scanStart = Environment.TickCount;
            lastLinesSig = sig;
            lines.Clear();
            if (next != null) lines.AddRange(next);
            pendingScrollBottom = true;
            Invalidate();
        }

        public void SetBackgroundImage(Image image)
        {
            backgroundImage = image;
            backgroundVersion++;
            if (blurredBackground != null)
            {
                try { blurredBackground.Dispose(); } catch { }
                blurredBackground = null;
            }
            Invalidate();
        }

        // 毛玻璃强度：0 表示直接显示原图；大于 0 时按当前控件尺寸缓存一份高斯近似模糊图。
        public void SetBackgroundBlur(int radius)
        {
            radius = Math.Max(0, Math.Min(40, radius));
            if (blurRadius == radius) return;
            blurRadius = radius;
            if (blurRadius == 0 && blurredBackground != null)
            {
                try { blurredBackground.Dispose(); } catch { }
                blurredBackground = null;
            }
            Invalidate();
        }

        // 毛玻璃强度 0–100：映射到 1–20px 的模糊半径，并同步调整霜面蒙版层次。
        public void SetBackgroundFrost(int strength)
        {
            int level = Math.Max(0, Math.Min(100, strength));
            int radius = level <= 0 ? 0 : Math.Max(1, (int)Math.Round(level * 0.20));
            if (frostLevel == level && blurRadius == radius) return;
            frostLevel = level;
            blurRadius = radius;
            if (blurRadius == 0 && blurredBackground != null)
            {
                try { blurredBackground.Dispose(); } catch { }
                blurredBackground = null;
            }
            Invalidate();
        }

        internal static Bitmap BuildBlurredBackground(Image backgroundImage, int width, int height, int radius)
        {
            if (backgroundImage == null || width <= 0 || height <= 0) return null;
            Bitmap work = null;
            Bitmap final = null;
            BitmapData data = null;
            try
            {
                // 先把原图按 cover 方式缩放到控件大小，再在像素数组上做三次盒式模糊，效果接近高斯且开销很小。
                work = new Bitmap(width, height, PixelFormat.Format32bppArgb);
                using (Graphics g = Graphics.FromImage(work))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.SmoothingMode = SmoothingMode.HighQuality;
                    float scale = Math.Max((float)width / backgroundImage.Width, (float)height / backgroundImage.Height);
                    int dw = (int)Math.Ceiling(backgroundImage.Width * scale);
                    int dh = (int)Math.Ceiling(backgroundImage.Height * scale);
                    g.DrawImage(backgroundImage, new Rectangle((width - dw) / 2, (height - dh) / 2, dw, dh));
                }
                data = work.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                int[] source = new int[width * height];
                int[] target = new int[width * height];
                for (int y = 0; y < height; y++)
                {
                    Marshal.Copy(new IntPtr(data.Scan0.ToInt64() + (long)y * data.Stride), source, y * width, width);
                }
                work.UnlockBits(data);
                data = null;
                for (int pass = 0; pass < 3; pass++)
                {
                    BoxBlurHorizontal(source, target, width, height, radius);
                    BoxBlurVertical(target, source, width, height, radius);
                }
                final = new Bitmap(width, height, PixelFormat.Format32bppArgb);
                BitmapData outData = final.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                try
                {
                    for (int y = 0; y < height; y++)
                    {
                        Marshal.Copy(source, y * width, new IntPtr(outData.Scan0.ToInt64() + (long)y * outData.Stride), width);
                    }
                }
                finally { final.UnlockBits(outData); }
                if (work != null) { work.Dispose(); work = null; }
                return final;
            }
            catch
            {
                if (data != null) { try { work.UnlockBits(data); } catch { } }
                if (work != null) { try { work.Dispose(); } catch { } }
                if (final != null) { try { final.Dispose(); } catch { } }
                return null;
            }
        }

        private static int ClampChannel(int v) { return v < 0 ? 0 : (v > 255 ? 255 : v); }

        private static void BoxBlurHorizontal(int[] src, int[] dst, int width, int height, int radius)
        {
            int window = radius * 2 + 1;
            for (int y = 0; y < height; y++)
            {
                int row = y * width;
                int a = 0, r = 0, g = 0, b = 0;
                for (int i = -radius; i <= radius; i++)
                {
                    int x = Math.Max(0, Math.Min(width - 1, i));
                    int p = src[row + x];
                    a += (p >> 24) & 255; r += (p >> 16) & 255; g += (p >> 8) & 255; b += p & 255;
                }
                for (int x = 0; x < width; x++)
                {
                    dst[row + x] = (ClampChannel(a / window) << 24) | (ClampChannel(r / window) << 16) | (ClampChannel(g / window) << 8) | ClampChannel(b / window);
                    int xo = Math.Max(0, Math.Min(width - 1, x - radius));
                    int xi = Math.Max(0, Math.Min(width - 1, x + radius + 1));
                    int po = src[row + xo];
                    int pi = src[row + xi];
                    a += ((pi >> 24) & 255) - ((po >> 24) & 255);
                    r += ((pi >> 16) & 255) - ((po >> 16) & 255);
                    g += ((pi >> 8) & 255) - ((po >> 8) & 255);
                    b += (pi & 255) - (po & 255);
                }
            }
        }

        private static void BoxBlurVertical(int[] src, int[] dst, int width, int height, int radius)
        {
            int window = radius * 2 + 1;
            for (int x = 0; x < width; x++)
            {
                int a = 0, r = 0, g = 0, b = 0;
                for (int i = -radius; i <= radius; i++)
                {
                    int y = Math.Max(0, Math.Min(height - 1, i));
                    int p = src[y * width + x];
                    a += (p >> 24) & 255; r += (p >> 16) & 255; g += (p >> 8) & 255; b += p & 255;
                }
                for (int y = 0; y < height; y++)
                {
                    dst[y * width + x] = (ClampChannel(a / window) << 24) | (ClampChannel(r / window) << 16) | (ClampChannel(g / window) << 8) | ClampChannel(b / window);
                    int yo = Math.Max(0, Math.Min(height - 1, y - radius));
                    int yi = Math.Max(0, Math.Min(height - 1, y + radius + 1));
                    int po = src[yo * width + x];
                    int pi = src[yi * width + x];
                    a += ((pi >> 24) & 255) - ((po >> 24) & 255);
                    r += ((pi >> 16) & 255) - ((po >> 16) & 255);
                    g += ((pi >> 8) & 255) - ((po >> 8) & 255);
                    b += (pi & 255) - (po & 255);
                }
            }
        }

        private static StringFormat WrapFormat()
        {
            StringFormat sf = new StringFormat();
            sf.Alignment = StringAlignment.Near;
            sf.LineAlignment = StringAlignment.Near;
            sf.Trimming = StringTrimming.None;
            return sf;
        }

        private float TextHeight(Graphics g, string text, float width, StringFormat sf)
        {
            if (string.IsNullOrEmpty(text)) return 0f;
            return g.MeasureString(text, fontNormal, new SizeF(Math.Max(Ui.F(20f), width), 100000f), sf).Height;
        }

        private float MeasureContent(Graphics g, float textWidth)
        {
            float y = PadTop;
            using (StringFormat sf = WrapFormat())
            {
                foreach (ChatLine ln in lines)
                {
                    if (ln.ShowLabel)
                    {
                        y += fontBold.Height + Ui.F(2f);
                    }
                    y += TextHeight(g, ln.Text, textWidth, sf);
                    y += ln.ShowLabel ? Ui.F(16f) : Ui.F(4f);
                }
            }
            return y + PadBottom;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.Clear(bgColor);
            int w = ClientSize.Width;
            int h = ClientSize.Height;
            if (backgroundImage != null && w > 0 && h > 0)
            {
                bool frosted = blurRadius > 0;
                Image drawImage = backgroundImage;
                if (frosted)
                {
                    if (blurredBackground == null || blurredWidth != w || blurredHeight != h || blurredRadius != blurRadius || blurredVersion != backgroundVersion)
                    {
                        if (blurredBackground != null) { try { blurredBackground.Dispose(); } catch { } }
                        blurredBackground = BuildBlurredBackground(backgroundImage, w, h, blurRadius);
                        blurredWidth = w;
                        blurredHeight = h;
                        blurredRadius = blurRadius;
                        blurredVersion = backgroundVersion;
                    }
                    if (blurredBackground != null) drawImage = blurredBackground;
                }
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                if (drawImage == blurredBackground && blurredBackground != null && blurredWidth == w && blurredHeight == h)
                {
                    g.DrawImageUnscaled(blurredBackground, 0, 0);
                }
                else
                {
                    float scale = Math.Max((float)w / backgroundImage.Width, (float)h / backgroundImage.Height);
                    int dw = (int)Math.Ceiling(backgroundImage.Width * scale);
                    int dh = (int)Math.Ceiling(backgroundImage.Height * scale);
                    int dx = (w - dw) / 2;
                    int dy = (h - dh) / 2;
                    g.DrawImage(backgroundImage, new Rectangle(dx, dy, dw, dh));
                }
                // 暗色遮罩保证任何图片上的文字对比度都足够；毛玻璃强度越高，底色越通透柔和、霜面越明显。
                int veilAlpha = frosted ? 152 - frostLevel * 18 / 100 : 174;
                using (SolidBrush veil = new SolidBrush(Color.FromArgb(veilAlpha, 4, 10, 20)))
                {
                    g.FillRectangle(veil, ClientRectangle);
                }
                if (frosted)
                {
                    // 斜向柔光高光 + 细颗粒，模拟磨砂玻璃的散射质感。
                    int sheenAlpha = 12 + frostLevel * 18 / 100;
                    int milkAlpha = 6 + frostLevel * 12 / 100;
                    using (LinearGradientBrush sheen = new LinearGradientBrush(new Rectangle(0, 0, Math.Max(1, w), Math.Max(1, h)), Color.FromArgb(sheenAlpha, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 32f))
                    {
                        g.FillRectangle(sheen, ClientRectangle);
                    }
                    using (SolidBrush milk = new SolidBrush(Color.FromArgb(milkAlpha, 165, 195, 215)))
                    {
                        g.FillRectangle(milk, ClientRectangle);
                    }
                }
            }
            DsHud.Map(g, w, h);
            DsHud.Live(g, w, h, Environment.TickCount & int.MaxValue);
            // 右下角宽字距水印，呼应任务简报页眉。
            DsHud.Spaced(g, "BRIEFING", fontBold, Color.FromArgb(62, 112, 160), Math.Max(Ui.S(8), w - Ui.S(132)), h - fontBold.Height - Ui.S(4), Ui.S(5));
            float content = MeasureContent(g, w - PadLeft - PadRight);
            float maxScroll = Math.Max(0f, content - h + PadBottom);
            float textWidth = w - PadLeft - PadRight - (maxScroll > 0f ? Ui.F(10f) : 0f);
            if (maxScroll > 0f)
            {
                content = MeasureContent(g, textWidth);
                maxScroll = Math.Max(0f, content - h + PadBottom);
            }
            lastMaxScroll = maxScroll;
            if (pendingScrollBottom)
            {
                scroll = maxScroll;
                pendingScrollBottom = false;
            }
            if (scroll < 0f) scroll = 0f;
            if (scroll > maxScroll) scroll = maxScroll;

            float y = PadTop - scroll;
            using (StringFormat sf = WrapFormat())
            {
                foreach (ChatLine ln in lines)
                {
                    if (ln.ShowLabel)
                    {
                        TextRenderer.DrawText(g, ln.Label, fontBold, new Point(PadLeft, (int)Math.Round(y - 1f)), ln.LabelColor,
                            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                        // 章节分隔线：标签后接渐隐细线，起点一个节点方块。
                        int lx = PadLeft + TextRenderer.MeasureText(g, ln.Label, fontBold, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width + Ui.S(8);
                        int ly = (int)Math.Round(y + fontBold.Height / 2f);
                        int lr = PadLeft + (int)textWidth;
                        if (lr - lx > 20)
                        {
                            using (LinearGradientBrush lb = new LinearGradientBrush(new Rectangle(lx - 1, ly - 1, lr - lx + Ui.S(2), Ui.S(3)), Color.FromArgb(130, ln.LabelColor), Color.FromArgb(0, ln.LabelColor), 0f))
                            using (Pen lp = new Pen(lb, 1F)) g.DrawLine(lp, lx, ly, lr, ly);
                            using (SolidBrush dot = new SolidBrush(ln.LabelColor)) g.FillRectangle(dot, lx - 1, ly - 1, Ui.S(3), Ui.S(3));
                        }
                        y += fontBold.Height + Ui.F(2f);
                    }
                    if (!string.IsNullOrEmpty(ln.Text))
                    {
                        SizeF sz = g.MeasureString(ln.Text, fontNormal, new SizeF(Math.Max(Ui.F(20f), textWidth), 100000f), sf);
                        using (SolidBrush tb = new SolidBrush(ln.TextColor))
                        {
                            g.DrawString(ln.Text, fontNormal, tb, new RectangleF(PadLeft, y, textWidth, sz.Height + Ui.F(2f)), sf);
                        }
                        y += sz.Height;
                    }
                    y += ln.ShowLabel ? Ui.F(16f) : Ui.F(4f);
                }
            }
            // 新消息到达：一道自上而下的扫描线。
            int scanAge = unchecked(Environment.TickCount - scanStart);
            if (scanAge >= 0 && scanAge < ScanMs)
            {
                float k = scanAge / (float)ScanMs;
                int sy = (int)(k * h);
                int fade = (int)((1 - k * k) * 255);
                using (LinearGradientBrush band = new LinearGradientBrush(new Rectangle(0, sy - 41, Math.Max(1, w), 42), Color.FromArgb(0, DsHud.Chiral), Color.FromArgb(fade / 4, DsHud.Chiral), 90f))
                    g.FillRectangle(band, 0, sy - Ui.S(40), w, Ui.S(40));
                using (Pen beam = new Pen(Color.FromArgb(fade, 160, 220, 255), Ui.F(1.4f))) g.DrawLine(beam, 0, sy, w, sy);
            }
            thumbRect = Rectangle.Empty;
            if (maxScroll > 0f)
            {
                int trackTop = Ui.S(8);
                int trackH = Math.Max(Ui.S(20), h - Ui.S(16));
                float thumbH = Math.Max(Ui.F(26f), trackH * h / Math.Max((float)h, content));
                float thumbTop = trackTop + (trackH - thumbH) * (scroll / maxScroll);
                RectangleF tr = new RectangleF(w - Ui.F(8f), thumbTop, Ui.F(4f), thumbH);
                thumbRect = Rectangle.Round(tr);
                using (GraphicsPath gp = RoundPath(tr, 2f))
                using (SolidBrush sb = new SolidBrush(draggingThumb ? Color.FromArgb(220, 200, 202, 200) : Color.FromArgb(140, 170, 173, 170)))
                {
                    g.FillPath(sb, gp);
                }
            }
        }

        private static GraphicsPath RoundPath(RectangleF r, float radius)
        {
            GraphicsPath path = new GraphicsPath();
            float d = Math.Min(radius * 2f, Math.Min(r.Width, r.Height));
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public void HandleWheel(int delta)
        {
            if (delta == 0 || lastMaxScroll <= 0f) return;
            float step = Math.Max(Ui.F(36f), fontNormal.Height * 3f);
            scroll -= (delta / 120f) * step;
            if (scroll < 0f) scroll = 0f;
            if (scroll > lastMaxScroll) scroll = lastMaxScroll;
            Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            HandleWheel(e.Delta);
            base.OnMouseWheel(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (CanFocus) Focus();
            if (e.Button == MouseButtons.Left && lastMaxScroll > 0f && thumbRect.Contains(e.Location))
            {
                draggingThumb = true;
                dragStartY = e.Y;
                dragStartScroll = scroll;
                Capture = true;
                Invalidate();
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (draggingThumb && lastMaxScroll > 0f)
            {
                int trackH = Math.Max(Ui.S(20), ClientSize.Height - Ui.S(16));
                int thumbH = Math.Max(Ui.S(26), thumbRect.Height);
                int movable = Math.Max(1, trackH - thumbH);
                scroll = dragStartScroll + (e.Y - dragStartY) * lastMaxScroll / movable;
                if (scroll < 0f) scroll = 0f;
                if (scroll > lastMaxScroll) scroll = lastMaxScroll;
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (draggingThumb)
            {
                draggingThumb = false;
                Capture = false;
                Invalidate();
            }
            base.OnMouseUp(e);
        }

        protected override bool IsInputKey(Keys keyData)
        {
            Keys key = keyData & Keys.KeyCode;
            if (key == Keys.Up || key == Keys.Down || key == Keys.PageUp || key == Keys.PageDown || key == Keys.Home || key == Keys.End) return true;
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            float step = Math.Max(Ui.F(36f), fontNormal.Height * 3f);
            if (e.KeyCode == Keys.Up) { scroll -= step; e.Handled = true; }
            else if (e.KeyCode == Keys.Down) { scroll += step; e.Handled = true; }
            else if (e.KeyCode == Keys.PageUp) { scroll -= Math.Max(Ui.F(80f), ClientSize.Height * 0.8f); e.Handled = true; }
            else if (e.KeyCode == Keys.PageDown || e.KeyCode == Keys.Space) { scroll += Math.Max(Ui.F(80f), ClientSize.Height * 0.8f); e.Handled = true; }
            else if (e.KeyCode == Keys.Home) { scroll = 0f; e.Handled = true; }
            else if (e.KeyCode == Keys.End) { scroll = lastMaxScroll; e.Handled = true; }
            if (e.Handled)
            {
                if (scroll < 0f) scroll = 0f;
                if (scroll > lastMaxScroll) scroll = lastMaxScroll;
                Invalidate();
                e.SuppressKeyPress = true;
            }
            base.OnKeyDown(e);
        }
    }

    // 运行进度条：ak-ui 风格的阶段进度 + 活动高光。百分比由 Host 按事件推进，仅用于阶段提示。
    // 模型指标条：评分刻度 + 输入/输出单价。数据解析自 Host 下发的 detailText。
    internal sealed class ModelMetaStrip : Control
    {
        public ModelMetaStrip()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            TabStop = false;
        }

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            AccessibleName = Text;
            Invalidate();
        }

        private static string Pick(string source, string pattern)
        {
            System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(source, pattern);
            return m.Success ? m.Groups[1].Value : null;
        }

        private int Draw(Graphics g, string text, Font font, Color color, int x)
        {
            TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;
            int width = TextRenderer.MeasureText(g, text, font, new Size(int.MaxValue, Height), flags).Width;
            TextRenderer.DrawText(g, text, font, new Rectangle(x, 0, width, Height), color, flags);
            return x + width;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            string source = Text ?? string.Empty;
            if (source.Length == 0) return;

            string score = Pick(source, @"评分\s*([\d.]+)");
            string input = Pick(source, @"输入\s*([¥$][\d.]+)");
            string output = Pick(source, @"输出\s*([¥$][\d.]+)");

            using (Font bold = new Font(Font, FontStyle.Bold))
            {
                int x = 0;
                if (source.Contains("评分"))
                {
                x = Draw(g, "评分", Font, AkTokens.TextQuiet, 0) + Ui.S(5);
                double value;
                if (score != null && double.TryParse(score, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value))
                {
                    Color tone = value >= 55 ? AkTokens.Success : (value >= 40 ? AkTokens.Info : AkTokens.Action);
                    x = Draw(g, score, bold, tone, x) + Ui.S(6);
                    int cellW = Math.Max(Ui.S(3), Height / 4);
                    FontFamily family = bold.FontFamily;
                    int lineH = TextRenderer.MeasureText(g, score, bold, new Size(int.MaxValue, Height), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Height;
                    int baseline = (Height - lineH) / 2 + (int)Math.Round(lineH * (double)family.GetCellAscent(FontStyle.Bold) / family.GetLineSpacing(FontStyle.Bold));
                    int cellH = Math.Max(6, (int)Math.Round(bold.GetHeight(g) * 0.56));
                    int lit = (int)Math.Round(Math.Max(0, Math.Min(100, value)) / 10.0);
                    using (SolidBrush on = new SolidBrush(tone))
                    using (SolidBrush off = new SolidBrush(AkTokens.LineQuiet))
                    {
                        for (int i = 0; i < 10; i++)
                        {
                            g.FillRectangle(i < lit ? on : off, x, baseline - cellH, cellW, cellH);
                            x += cellW + Ui.S(2);
                        }
                    }
                }
                else x = Draw(g, "暂无", Font, AkTokens.TextSecondary, x);
                }

                // 价格靠右排列
                if (input == null && output == null && !source.Contains("暂无价格")) return;
                TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
                string[] parts = input == null && output == null
                    ? new string[] { "暂无价格" }
                    : new string[] { "入 ", input ?? "—", "  出 ", output ?? "—", " /百万" };
                int total = 0;
                for (int i = 0; i < parts.Length; i++)
                    total += TextRenderer.MeasureText(g, parts[i], (i == 1 || i == 3) ? bold : Font, new Size(int.MaxValue, Height), flags).Width;
                int px = Math.Max(x + Ui.S(8), Width - total);
                for (int i = 0; i < parts.Length; i++)
                {
                    bool number = i == 1 || i == 3;
                    Color color = i == 1 ? AkTokens.Text : (i == 3 ? DsHud.Strand : AkTokens.TextQuiet);
                    px = Draw(g, parts[i], number ? bold : Font, color, px);
                }
            }
        }
    }

    internal sealed class RunProgressStrip : Control
    {
        private readonly Font fontLabel;
        private readonly Font fontMeta;
        private string phase = "thinking";
        private string tool = string.Empty;
        private int step = 0;
        private int toolsDone = 0;
        private int toolsStarted = 0;
        private int value = 0;
        private bool done = false;
        private int animPhase = 0;
        private long elapsedMs = 0;
        private string lastSig = string.Empty;

        public RunProgressStrip(Font labelFont, Font metaFont)
        {
            fontLabel = labelFont;
            fontMeta = metaFont;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = AkTokens.Panel;
            TabStop = false;
            AccessibleName = "运行进度";
        }

        public void SetProgress(string nextPhase, string nextTool, int nextStep, int nextToolsStarted, int nextToolsDone, int nextValue, bool nextDone)
        {
            string sig = nextPhase + "|" + nextTool + "|" + nextStep + "|" + nextToolsStarted + "|" + nextToolsDone + "|" + nextValue + "|" + nextDone;
            if (sig == lastSig) return;
            lastSig = sig;
            phase = nextPhase ?? "thinking";
            tool = nextTool ?? string.Empty;
            step = nextStep;
            toolsStarted = nextToolsStarted;
            toolsDone = nextToolsDone;
            value = Math.Max(0, Math.Min(100, nextValue));
            done = nextDone;
            Invalidate();
        }

        public void SetAnimation(int nextPhase)
        {
            animPhase = nextPhase;
            if (Visible) Invalidate();
        }

        public void SetElapsed(long ms)
        {
            ms = Math.Max(0, ms);
            if (Math.Abs(ms - elapsedMs) < 80) return;
            elapsedMs = ms;
            if (Visible) Invalidate();
        }

        private static string FormatElapsed(long ms)
        {
            double sec = ms / 1000.0;
            if (sec < 60) return sec.ToString("0.0") + "s";
            return ((int)(sec / 60)) + "m" + ((int)(sec % 60)).ToString("00") + "s";
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            int w = ClientSize.Width;
            int h = ClientSize.Height;
            using (SolidBrush bg = new SolidBrush(AkTokens.Panel)) g.FillRectangle(bg, ClientRectangle);

            Color accent = done ? AkTokens.Success : AkTokens.Info;
            string label;
            if (done) label = "本轮已完成";
            else if (phase == "tool") label = tool.Length > 0 ? "正在执行 · " + tool : "正在执行工具";
            else if (phase == "finishing") label = "正在整理回答";
            else if (step > 1) label = "正在思考下一步";
            else if (step == 1) label = "正在思考";
            else label = "正在启动";

            string meta = string.Empty;
            if (step > 0) meta = "第" + step + "步";
            string elapsed = FormatElapsed(elapsedMs);
            meta = (meta.Length > 0 ? meta + " · " + elapsed : elapsed) + " · 详情 ›";

            int metaW = TextRenderer.MeasureText(g, meta, fontMeta, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width;
            int labelX = Ui.S(8);
            int labelW = Math.Max(Ui.S(20), w - labelX - metaW - Ui.S(10));
            // 左侧信号小竖条（ak-ui 的锐利分段语言）
            using (SolidBrush tick = new SolidBrush(accent)) g.FillRectangle(tick, 0, Ui.S(4), Ui.S(2), Ui.S(10));
            Rectangle labelRect = new Rectangle(labelX, 0, labelW, Ui.S(17));
            TextRenderer.DrawText(g, label, fontLabel, labelRect, AkTokens.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            Rectangle metaRect = new Rectangle(w - metaW - 1, 0, metaW + 1, Ui.S(17));
            TextRenderer.DrawText(g, meta, fontMeta, metaRect, AkTokens.TextSecondary, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);

            // 绳索（Strand）进度：细轨 + 中继节点 + 前沿节点环。
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            float cy = Ui.F(22.5f);
            float x0 = Ui.F(5f), x1 = Math.Max(Ui.S(20), w - Ui.S(7));
            float head = x0 + (x1 - x0) * (value / 100f);
            using (Pen track = new Pen(Color.FromArgb(70, DsHud.Chiral), 1F)) g.DrawLine(track, x0, cy, x1, cy);
            if (head > x0)
            {
                using (Pen glow = new Pen(Color.FromArgb(60, accent), Ui.F(5f))) g.DrawLine(glow, x0, cy, head, cy);
                using (Pen line = new Pen(accent, Ui.F(2f))) g.DrawLine(line, x0, cy, head, cy);
                if (!done && head - x0 > 20)
                {
                    float px = x0 + (animPhase * 5) % (head - x0);
                    using (Pen pulse = new Pen(Color.FromArgb(230, 235, 248, 255), Ui.F(2f))) g.DrawLine(pulse, px, cy, Math.Min(head, px + Ui.S(14)), cy);
                }
            }
            for (int i = 0; i <= 4; i++)
            {
                float tx = x0 + (x1 - x0) * i / 4f;
                bool lit = value >= i * 25;
                PointF[] dia = { new PointF(tx, cy - Ui.F(3.5f)), new PointF(tx + Ui.F(3.5f), cy), new PointF(tx, cy + Ui.F(3.5f)), new PointF(tx - Ui.F(3.5f), cy) };
                using (SolidBrush fill = new SolidBrush(lit ? accent : AkTokens.Panel)) g.FillPolygon(fill, dia);
                using (Pen edge = new Pen(lit ? accent : Color.FromArgb(110, DsHud.Chiral), 1F)) g.DrawPolygon(edge, dia);
            }
            if (!done) DsHud.Node(g, head, cy, 4.5f + (animPhase % 8) * .15f, DsHud.Chiral, 200);
        }
    }

    // 进展汇报记录列表：只读、可滚轮查看，最新一条在最上方。
    internal sealed class ProgressReportTimeline : Control
    {
        private sealed class ReportRow
        {
            public string TimeText;
            public string KindText;
            public string Health;
            public string HealthText;
            public string Title;
            public string Detail;
            public int DetailHeight;
            public int Height;
        }

        private readonly Font fontLabel;
        private readonly Font fontBody;
        private readonly Font fontSmall;
        private readonly List<ReportRow> rows = new List<ReportRow>();
        private string lastSignature = "\u0000";
        private int scrollOffset = 0;
        private int maxScroll = 0;
        private int layoutWidth = -1;

        public ProgressReportTimeline(Font labelFont, Font bodyFont, Font smallFont)
        {
            fontLabel = labelFont;
            fontBody = bodyFont;
            fontSmall = smallFont;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Color.FromArgb(5, 8, 13);
            TabStop = true;
            AccessibleName = "进展汇报记录";
            AccessibleDescription = "最新记录在最上方，可用鼠标滚轮或上下方向键查看全部记录";
        }

        public void ResetScroll()
        {
            scrollOffset = 0;
            Invalidate();
        }

        public void SetReport(List<object> items)
        {
            StringBuilder sig = new StringBuilder();
            if (items != null)
            {
                foreach (object raw in items)
                {
                    Dictionary<string, object> item = JsonHelp.AsDict(raw);
                    if (item == null) continue;
                    sig.Append(JsonHelp.Str(item, "seq")).Append('\u0001')
                       .Append(JsonHelp.Str(item, "at")).Append('\u0001')
                       .Append(JsonHelp.Str(item, "kind")).Append('\u0001')
                       .Append(JsonHelp.Str(item, "health")).Append('\u0001')
                       .Append(JsonHelp.Str(item, "title")).Append('\u0001')
                       .Append(JsonHelp.Str(item, "detail")).Append('\u0002');
                }
            }
            string next = sig.ToString();
            if (next == lastSignature) return;
            lastSignature = next;
            rows.Clear();
            if (items != null)
            {
                foreach (object raw in items)
                {
                    Dictionary<string, object> item = JsonHelp.AsDict(raw);
                    if (item == null) continue;
                    ReportRow row = new ReportRow();
                    long at = 0;
                    try { if (item.ContainsKey("at") && item["at"] != null) at = Convert.ToInt64(item["at"]); } catch { at = 0; }
                    row.TimeText = at > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(at).ToLocalTime().ToString("HH:mm:ss") : "--:--:--";
                    row.KindText = KindLabel(JsonHelp.Str(item, "kind", string.Empty));
                    row.Health = JsonHelp.Str(item, "health", "idle");
                    row.HealthText = JsonHelp.Str(item, "healthText", string.Empty);
                    row.Title = JsonHelp.Str(item, "title", "进展");
                    row.Detail = JsonHelp.Str(item, "detail", string.Empty);
                    rows.Add(row);
                }
            }
            layoutWidth = -1;
            scrollOffset = 0;
            Invalidate();
        }

        private static string KindLabel(string kind)
        {
            switch (kind)
            {
                case "start": return "开始";
                case "step": return "步骤";
                case "tool": return "工具";
                case "milestone": return "进展";
                case "periodic": return "定时汇报";
                case "manual": return "手动汇报";
                case "final": return "结束";
                default: return "记录";
            }
        }

        private static Color HealthColor(string health)
        {
            switch (health)
            {
                case "ok": return Color.FromArgb(70, 196, 124);
                case "slow": return Color.FromArgb(238, 162, 46);
                case "stalled": return Color.FromArgb(232, 86, 76);
                case "done": return Color.FromArgb(46, 160, 255);
                case "ended": return Color.FromArgb(232, 86, 76);
                default: return Color.FromArgb(140, 166, 190);
            }
        }

        private void EnsureLayout(Graphics g)
        {
            int w = Math.Max(Ui.S(120), ClientSize.Width);
            if (layoutWidth == w) return;
            layoutWidth = w;
            int textW = Math.Max(Ui.S(60), w - Ui.S(34));
            int y = 0;
            TextFormatFlags detailFlags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.Left | TextFormatFlags.Top;
            foreach (ReportRow row in rows)
            {
                int detailH = 0;
                if (!string.IsNullOrEmpty(row.Detail))
                {
                    Size measured = TextRenderer.MeasureText(g, row.Detail, fontSmall, new Size(textW, 1000), detailFlags);
                    detailH = Math.Min(measured.Height, fontSmall.Height * 3 + Ui.S(4));
                    detailH = Math.Max(16, detailH);
                }
                row.DetailHeight = detailH;
                row.Height = Ui.S(8) + Ui.S(16) + Ui.S(2) + Ui.S(18) + (detailH > 0 ? Ui.S(3) + detailH : 0) + Ui.S(8);
                y += row.Height + Ui.S(6);
            }
            maxScroll = Math.Max(0, y - Ui.S(6) - ClientSize.Height);
            if (scrollOffset > maxScroll) scrollOffset = maxScroll;
            if (scrollOffset < 0) scrollOffset = 0;
        }

        protected override void OnResize(EventArgs e)
        {
            layoutWidth = -1;
            base.OnResize(e);
            Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            HandledMouseEventArgs handled = e as HandledMouseEventArgs;
            if (handled != null) handled.Handled = true;
            int step = Math.Max(Ui.S(36), fontSmall.Height * 3);
            scrollOffset = Math.Max(0, Math.Min(maxScroll, scrollOffset - Math.Sign(e.Delta) * step));
            Invalidate();
            base.OnMouseWheel(e);
        }

        protected override bool IsInputKey(Keys keyData)
        {
            switch (keyData)
            {
                case Keys.Up:
                case Keys.Down:
                case Keys.PageUp:
                case Keys.PageDown:
                case Keys.Home:
                case Keys.End:
                    return true;
            }
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            int page = Math.Max(Ui.S(40), ClientSize.Height - Ui.S(40));
            if (e.KeyCode == Keys.Up) scrollOffset -= 30;
            else if (e.KeyCode == Keys.Down) scrollOffset += 30;
            else if (e.KeyCode == Keys.PageUp) scrollOffset -= page;
            else if (e.KeyCode == Keys.PageDown) scrollOffset += page;
            else if (e.KeyCode == Keys.Home) scrollOffset = 0;
            else if (e.KeyCode == Keys.End) scrollOffset = maxScroll;
            else { base.OnKeyDown(e); return; }
            e.Handled = true;
            e.SuppressKeyPress = true;
            scrollOffset = Math.Max(0, Math.Min(maxScroll, scrollOffset));
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            using (SolidBrush bg = new SolidBrush(BackColor)) g.FillRectangle(bg, ClientRectangle);
            EnsureLayout(g);
            if (rows.Count == 0)
            {
                TextRenderer.DrawText(g, "暂无进展记录\n任务开始时，这里会自动记录模型的每一步。", fontSmall, ClientRectangle,
                    Color.FromArgb(140, 166, 190), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                return;
            }
            int w = ClientSize.Width;
            int cardW = Math.Max(Ui.S(80), w - Ui.S(12));
            int cardX = 0;
            int textW = Math.Max(Ui.S(60), cardW - Ui.S(22));
            int y = -scrollOffset;
            TextFormatFlags single = TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.Left | TextFormatFlags.VerticalCenter;
            TextFormatFlags right = single | TextFormatFlags.Right;
            TextFormatFlags detailFlags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.Left | TextFormatFlags.Top;
            int railX = cardX + 1;
            using (Pen rail = new Pen(Color.FromArgb(28, 54, 82), 1F)) g.DrawLine(rail, railX, Math.Max(Ui.S(4), y), railX, Math.Min(ClientSize.Height - Ui.S(4), y + rows.Count * 90));
            foreach (ReportRow row in rows)
            {
                Rectangle card = new Rectangle(cardX, y, cardW, row.Height);
                if (card.Bottom >= 0 && card.Top <= ClientSize.Height)
                {
                    Color accent = HealthColor(row.Health);
                    using (SolidBrush fill = new SolidBrush(Color.FromArgb(10, 18, 30))) g.FillRectangle(fill, card);
                    using (Pen border = new Pen(Color.FromArgb(29, 55, 84), 1F)) g.DrawRectangle(border, card.X, card.Y, card.Width - 1, card.Height - 1);
                    using (SolidBrush accentBrush = new SolidBrush(accent)) g.FillRectangle(accentBrush, card.X, card.Y, Ui.S(3), card.Height);

                    int tx = card.X + Ui.S(11);
                    string stamp = row.TimeText + "  ·  " + row.KindText;
                    TextRenderer.DrawText(g, stamp, fontSmall, new Rectangle(tx, y + Ui.S(6), textW, Ui.S(16)), Color.FromArgb(140, 166, 190), single | TextFormatFlags.VerticalCenter);
                    if (!string.IsNullOrEmpty(row.HealthText))
                    {
                        Size badgeSize = TextRenderer.MeasureText(g, row.HealthText, fontSmall, new Size(1000, Ui.S(100)),
                            TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                        int badgeW = Math.Min(textW / 2, badgeSize.Width + Ui.S(6));
                        TextRenderer.DrawText(g, row.HealthText, fontSmall, new Rectangle(tx + textW - badgeW, y + Ui.S(6), badgeW, Ui.S(16)), accent, right);
                    }
                    TextRenderer.DrawText(g, row.Title, fontLabel, new Rectangle(tx, y + Ui.S(23), textW, Ui.S(18)), Color.FromArgb(230, 240, 248), single);
                    if (!string.IsNullOrEmpty(row.Detail) && row.DetailHeight > 0)
                    {
                        Rectangle detailRect = new Rectangle(tx, y + Ui.S(44), textW, row.DetailHeight);
                        TextRenderer.DrawText(g, row.Detail, fontSmall, detailRect, Color.FromArgb(163, 184, 204), detailFlags);
                    }
                }
                y += row.Height + Ui.S(6);
            }
            if (maxScroll > 0)
            {
                int trackH = Math.Max(Ui.S(20), ClientSize.Height - Ui.S(6));
                int thumbH = Math.Max(Ui.S(20), (int)(trackH * (double)ClientSize.Height / (ClientSize.Height + maxScroll)));
                int thumbY = 3 + (int)((trackH - thumbH) * (double)scrollOffset / maxScroll);
                using (SolidBrush track = new SolidBrush(Color.FromArgb(16, 30, 47))) g.FillRectangle(track, w - Ui.S(4), Ui.S(3), Ui.S(3), trackH);
                using (SolidBrush thumb = new SolidBrush(Color.FromArgb(64, 120, 170))) g.FillRectangle(thumb, w - Ui.S(5), thumbY, Ui.S(5), thumbH);
            }
        }
    }

    internal sealed class BgThumbnail : Control
    {
        private readonly Color bgColor;
        private readonly Color borderColor;
        private readonly Font fontSmall;
        public Image PreviewImage;

        public BgThumbnail(Color bg, Color border, Font small)
        {
            bgColor = bg;
            borderColor = border;
            fontSmall = small;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = bg;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(bgColor);
            if (PreviewImage != null)
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                float scale = Math.Max((float)Width / PreviewImage.Width, (float)Height / PreviewImage.Height);
                int dw = (int)Math.Ceiling(PreviewImage.Width * scale);
                int dh = (int)Math.Ceiling(PreviewImage.Height * scale);
                g.DrawImage(PreviewImage, new Rectangle((Width - dw) / 2, (Height - dh) / 2, dw, dh));
                using (SolidBrush veil = new SolidBrush(Color.FromArgb(80, 4, 10, 20))) g.FillRectangle(veil, ClientRectangle);
            }
            else
            {
                TextRenderer.DrawText(g, "默认", fontSmall, ClientRectangle, AkTokens.TextSecondary,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
            using (Pen p = new Pen(borderColor, 1f))
            {
                g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
                using (SolidBrush rail = new SolidBrush(AkTokens.Info)) g.FillRectangle(rail, 0, 1, Ui.S(2), Math.Max(1, Height - Ui.S(2)));
            }
        }
    }

    // 主窗口左侧外挂的相机按钮：不抢焦点，跟随主窗口移动。
    internal class CameraTab : Form
    {
        protected bool hover;
        protected readonly ToolTip tip = new ToolTip();

        public CameraTab()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Color.FromArgb(8, 13, 21);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            tip.SetToolTip(this, "截图并询问用途");
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get { CreateParams cp = base.CreateParams; cp.ExStyle |= 0x08000000 | 0x80; return cp; } // NOACTIVATE | TOOLWINDOW
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

        private bool onRight;
        public bool OnRight
        {
            get { return onRight; }
            set { if (onRight != value) { onRight = value; Invalidate(); } }
        }

        // 书签箭头轮廓：贴窗一侧是直边，外侧收成尖角。OnRight 时水平镜像。
        private PointF[] Outline(float w, float h)
        {
            float tipX = 15f * h / 40f;
            PointF[] pts = { new PointF(w, 0), new PointF(tipX, 0), new PointF(0, h / 2f), new PointF(tipX, h), new PointF(w, h) };
            if (onRight) for (int i = 0; i < pts.Length; i++) pts[i].X = w - pts[i].X;
            return pts;
        }

        public void ApplyShape()
        {
            using (GraphicsPath path = new GraphicsPath())
            {
                path.AddPolygon(Outline(Width, Height));
                Region old = Region;
                Region = new Region(path);
                if (old != null) old.Dispose();
            }
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(hover ? Color.FromArgb(18, 38, 62) : BackColor);
            float u = H / 40f;
            Color line = hover ? Color.FromArgb(170, 225, 255) : Color.FromArgb(46, 160, 255);
            PointF[] o = Outline(Width - 1, Height - 1);
            // 只描外沿，贴窗一侧不画线，看起来与主窗口是一体的。
            using (Pen border = new Pen(Color.FromArgb(46, 100, 150), 1.4f * u)) g.DrawLines(border, o);
            using (Pen tag = new Pen(Color.FromArgb(255, 132, 34), 3.5f * u)) g.DrawLines(tag, new PointF[] { o[1], o[2], o[3] });
            DrawContent(g, u, line);
        }

        protected bool Mirrored { get { return onRight; } }
        private float H { get { return Height; } }

        protected virtual void DrawContent(Graphics g, float u, Color line)
        {
            using (Pen pen = new Pen(line, 1.8f * u))
            {
                pen.LineJoin = LineJoin.Round;
                float x = (onRight ? 9f : 17f) * u, y = (Height - 16 * u) / 2f;
                g.DrawPolygon(pen, new PointF[] {
                    new PointF(x, y + 3 * u), new PointF(x + 5 * u, y + 3 * u), new PointF(x + 7 * u, y), new PointF(x + 13 * u, y),
                    new PointF(x + 15 * u, y + 3 * u), new PointF(x + 20 * u, y + 3 * u), new PointF(x + 20 * u, y + 16 * u), new PointF(x, y + 16 * u) });
                g.DrawEllipse(pen, x + 6 * u, y + 5.5f * u, 8 * u, 8 * u);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) tip.Dispose();
            base.Dispose(disposing);
        }
    }

    // 任务书签：相机书签下方，一个任务一页。
    internal sealed class TaskTab : CameraTab
    {
        public string SessionId = string.Empty;
        private string label = string.Empty;
        private string tipText = string.Empty;
        private bool current;
        private bool running;

        public void SetTask(string title, bool isCurrent, bool isRunning)
        {
            string text = title.Length > 2 ? title.Substring(0, 2) : title;
            string hint = title + (isRunning ? " · 运行中" : " · 已完成");
            if (hint != tipText) { tipText = hint; tip.SetToolTip(this, hint); }
            if (text == label && current == isCurrent && running == isRunning) return;
            label = text; current = isCurrent; running = isRunning;
            BackColor = current ? Color.FromArgb(16, 44, 74) : Color.FromArgb(8, 13, 21);
            Invalidate();
        }

        protected override void DrawContent(Graphics g, float u, Color line)
        {
            float left = Mirrored ? 6 * u : 14 * u;
            using (Font f = new Font("Microsoft YaHei UI", 11f * u, FontStyle.Bold, GraphicsUnit.Pixel))
                TextRenderer.DrawText(g, label, f, new Rectangle((int)left, 0, (int)(Width - 20 * u), Height),
                    current || hover ? Color.White : Color.FromArgb(170, 196, 220),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            Color dot = running ? Color.FromArgb(46, 160, 255) : Color.FromArgb(70, 196, 124);
            float x = Mirrored ? 3 * u : Width - 8 * u;
            using (SolidBrush b = new SolidBrush(dot)) g.FillEllipse(b, x, 3 * u, 5 * u, 5 * u);
            if (current)
                using (SolidBrush bar = new SolidBrush(Color.FromArgb(255, 132, 34))) g.FillRectangle(bar, left, Height - 5 * u, Width - 20 * u, 2.5f * u);
        }
    }

    // 截图后的询问卡：缩略图 + 用途输入 + 快捷项。
    internal sealed class ShotAskForm : Form
    {
        private readonly TextBox input = new TextBox();
        private readonly Label status = new Label();
        private readonly Button send;
        private readonly Bitmap shot;
        private readonly System.Windows.Forms.Timer glint = new System.Windows.Forms.Timer();
        private float scale;
        public Func<string, Bitmap, Task<string>> Submit;

        // 玻璃 / 毛玻璃 / 吸附
        private Image wallpaper;               // 与悬浮窗共用的自定义背景（副本）
        private Rectangle screenBounds;        // shot 对应的屏幕区域
        private Bitmap frostBitmap;
        private int frost;
        private bool snap;
        private bool dragging;
        private Point dragCursor, dragRaw;
        private bool lockL, lockR, lockT, lockB, relL, relR, relT, relB;

        public void SetScene(Image background, Rectangle screenArea)
        {
            if (wallpaper != null) wallpaper.Dispose();
            wallpaper = background == null ? null : new Bitmap(background);
            screenBounds = screenArea;
            DropFrost();
        }

        public void ApplyStyle(int opacityPercent, int glassStrength, bool snapEnabled)
        {
            snap = snapEnabled;
            double target = opacityPercent / 100.0;
            if (Math.Abs(Opacity - target) > 0.0005) Opacity = target;
            if (frost != glassStrength) { frost = glassStrength; DropFrost(); }
        }

        private void DropFrost()
        {
            if (frostBitmap != null) { frostBitmap.Dispose(); frostBitmap = null; }
            Invalidate(true);
        }

        // 有自定义背景就磨砂背景图，否则磨砂卡片身后的屏幕（1/4 尺寸模糊后放大）。
        private void PaintGlass(Graphics g)
        {
            int radius = frost <= 0 ? 0 : Math.Max(1, (int)Math.Round(frost * 0.20));
            if (wallpaper == null && (radius == 0 || screenBounds.Width < 4 || screenBounds.Height < 4)) return;
            if (frostBitmap == null && radius > 0)
            {
                frostBitmap = wallpaper != null
                    ? ChatView.BuildBlurredBackground(wallpaper, Width, Height, radius)
                    : ChatView.BuildBlurredBackground(shot, screenBounds.Width / 4, screenBounds.Height / 4, Math.Max(1, radius / 4));
            }
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            if (wallpaper == null)
            {
                if (frostBitmap == null) return;
                g.DrawImage(frostBitmap, new Rectangle(screenBounds.X - Left, screenBounds.Y - Top, screenBounds.Width, screenBounds.Height));
            }
            else if (frostBitmap != null) g.DrawImage(frostBitmap, new Rectangle(0, 0, Width, Height));
            else
            {
                float k = Math.Max((float)Width / wallpaper.Width, (float)Height / wallpaper.Height);
                int dw = (int)Math.Ceiling(wallpaper.Width * k), dh = (int)Math.Ceiling(wallpaper.Height * k);
                g.DrawImage(wallpaper, new Rectangle((Width - dw) / 2, (Height - dh) / 2, dw, dh));
            }
            using (SolidBrush veil = new SolidBrush(Color.FromArgb(radius > 0 ? 152 - frost * 18 / 100 : 174, 4, 10, 20))) g.FillRectangle(veil, 0, 0, Width, Height);
            if (radius == 0) return;
            using (LinearGradientBrush sheen = new LinearGradientBrush(new Rectangle(0, 0, Width, Height), Color.FromArgb(12 + frost * 18 / 100, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 32f))
                g.FillRectangle(sheen, 0, 0, Width, Height);
            using (SolidBrush milk = new SolidBrush(Color.FromArgb(6 + frost * 12 / 100, 165, 195, 215))) g.FillRectangle(milk, 0, 0, Width, Height);
        }

        protected override void OnMove(EventArgs e)
        {
            base.OnMove(e);
            if (frost > 0 && wallpaper == null) Invalidate(true);
        }

        public ShotAskForm(Bitmap image, float s)
        {
            shot = image;
            Text = "DSH 截图";
            FormBorderStyle = FormBorderStyle.None;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            scale = s;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Color.FromArgb(5, 8, 13);
            ForeColor = Color.FromArgb(230, 240, 248);
            Font = Ui.Font("Microsoft YaHei UI", 9F, FontStyle.Regular);
            KeyPreview = true;
            ClientSize = new Size((int)(360 * s), (int)(370 * s));

            PictureBox pic = new PictureBox();
            pic.SetBounds((int)(12 * s), (int)(12 * s), (int)(336 * s), (int)(170 * s));
            pic.SizeMode = PictureBoxSizeMode.Zoom;
            pic.BackColor = Color.Transparent;
            pic.Image = shot;
            Controls.Add(pic);

            Label ask = new Label();
            ask.Text = "想用这张截图做什么？";
            ask.BackColor = Color.Transparent;
            ask.SetBounds((int)(12 * s), (int)(190 * s), (int)(336 * s), (int)(20 * s));
            Controls.Add(ask);

            string[] quick = { "解释内容", "排查报错", "提取文字", "翻译" };
            for (int i = 0; i < quick.Length; i++)
            {
                string q = quick[i];
                Button b = MakeButton(q, Color.FromArgb(13, 21, 33), ForeColor);
                b.SetBounds((int)((12 + i * 85) * s), (int)(214 * s), (int)(81 * s), (int)(28 * s));
                b.Click += delegate { input.Text = q; input.Focus(); input.SelectionStart = input.TextLength; };
                Controls.Add(b);
            }

            AkPanel inputBox = new AkPanel();
            inputBox.SetBounds((int)(12 * s), (int)(248 * s), (int)(336 * s), (int)(34 * s));
            inputBox.BackColor = Color.FromArgb(13, 21, 33);
            inputBox.BorderColor = AkTokens.Line;
            inputBox.AccentColor = AkTokens.LineQuiet;
            inputBox.FocusAccent = DsHud.Cargo;
            inputBox.CutBottomRight = 8;
            input.BackColor = inputBox.BackColor;
            input.ForeColor = ForeColor;
            input.BorderStyle = BorderStyle.None;
            input.MaxLength = 4000;
            inputBox.Controls.Add(input);
            input.Width = inputBox.Width - (int)(20 * s);
            input.Location = new Point((int)(10 * s), Math.Max(0, (inputBox.Height - input.PreferredHeight) / 2));
            input.GotFocus += delegate { inputBox.FocusedLook = true; inputBox.Invalidate(); };
            input.LostFocus += delegate { inputBox.FocusedLook = false; inputBox.Invalidate(); };
            inputBox.Click += delegate { input.Focus(); };
            Controls.Add(inputBox);

            send = MakeButton("发送", Color.FromArgb(238, 162, 46), Color.FromArgb(5, 8, 13));
            send.SetBounds((int)(268 * s), (int)(290 * s), (int)(80 * s), (int)(30 * s));
            send.Click += async delegate { await DoSend(); };
            Controls.Add(send);
            Button copy = MakeButton("复制图片", Color.FromArgb(13, 21, 33), ForeColor);
            copy.SetBounds((int)(180 * s), (int)(290 * s), (int)(82 * s), (int)(30 * s));
            copy.Click += delegate
            {
                try { Clipboard.SetImage(shot); status.Text = "已复制到剪贴板"; }
                catch (Exception ex) { status.Text = "复制失败：" + ex.Message; }
            };
            Controls.Add(copy);
            status.SetBounds((int)(12 * s), (int)(290 * s), (int)(162 * s), (int)(36 * s));
            status.ForeColor = Color.FromArgb(140, 166, 190);
            status.Text = "Enter 发送 · Esc 丢弃";
            status.BackColor = Color.Transparent;
            Controls.Add(status);

            // 整体下移，让出自绘标题栏。
            foreach (Control c in Controls) c.Top += (int)(40 * s);
            AkButton close = MakeButton("×", Color.Transparent, ForeColor);
            close.Kind = AkButtonKind.Ghost;
            close.SetBounds((int)(324 * s), (int)(7 * s), (int)(26 * s), (int)(26 * s));
            close.TabStop = false;
            close.Click += delegate { Close(); };
            Controls.Add(close);
            glint.Interval = 50;
            glint.Tick += delegate { Invalidate(new Rectangle(0, (int)(34 * scale), Width, (int)(7 * scale)), false); };
            glint.Start();

            AcceptButton = send;
            KeyDown += delegate(object o, KeyEventArgs e) { if (e.KeyCode == Keys.Escape) Close(); };
            Shown += delegate { Activate(); input.Focus(); };
        }

        private static AkButton MakeButton(string text, Color back, Color fore)
        {
            AkButton b = new AkButton();
            b.Text = text;
            b.BackColor = Color.Transparent;
            b.Kind = back == Color.FromArgb(238, 162, 46) ? AkButtonKind.Primary : AkButtonKind.Secondary;
            return b;
        }

        private GraphicsPath FramePath(int grow)
        {
            int cut = (int)(14 * scale);
            return AkGeometry.Notch(new Rectangle(0, 0, Width + grow, Height + grow), cut, cut, 0);
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            if (scale <= 0f) return;
            using (GraphicsPath path = FramePath(1))
            {
                Region old = Region;
                Region = new Region(path);
                if (old != null) old.Dispose();
            }
        }

        // 按住标题栏拖动。
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || e.Y > (int)(40 * scale)) return;
            dragging = true;
            Capture = true;
            dragCursor = Cursor.Position;
            dragRaw = Location;
            Rectangle wa = Screen.FromRectangle(Bounds).WorkingArea;
            lockL = Math.Abs(Left - wa.Left) <= 1; lockR = Math.Abs(wa.Right - Right) <= 1;
            lockT = Math.Abs(Top - wa.Top) <= 1; lockB = Math.Abs(wa.Bottom - Bottom) <= 1;
            relL = relR = relT = relB = false;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!dragging) return;
            if ((Control.MouseButtons & MouseButtons.Left) == 0) { dragging = false; return; }
            Point cursor = Cursor.Position;
            Point raw = new Point(dragRaw.X + cursor.X - dragCursor.X, dragRaw.Y + cursor.Y - dragCursor.Y);
            dragCursor = cursor;
            Point next = raw;
            if (snap)
            {
                Rectangle wa = Screen.FromRectangle(new Rectangle(raw, Size)).WorkingArea;
                int ax, ay;
                next.X = FloatForm.SnapAxis(raw.X, Width, wa.Left, wa.Right, ref lockL, ref lockR, ref relL, ref relR, out ax);
                next.Y = FloatForm.SnapAxis(raw.Y, Height, wa.Top, wa.Bottom, ref lockT, ref lockB, ref relT, ref relB, out ay);
                raw = new Point(ax, ay);
            }
            dragRaw = raw;
            if (next != Location) Location = next;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            dragging = false;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            float s = scale;
            g.Clear(BackColor);
            GraphicsState saved = g.Save();
            PaintGlass(g);
            g.Restore(saved);
            int w = Width, hh = (int)(40 * s);
            using (SolidBrush head = new SolidBrush(Color.FromArgb(frost > 0 || wallpaper != null ? 150 : 255, 8, 13, 21))) g.FillRectangle(head, 0, 0, w, hh);
            using (SolidBrush dot = new SolidBrush(DsHud.Chiral)) g.FillRectangle(dot, 12 * s, 16 * s, 9 * s, 9 * s);
            using (Font title = Ui.Font("Microsoft YaHei UI", 10.5F, FontStyle.Bold))
                TextRenderer.DrawText(g, "DSH 截图", title, new Rectangle((int)(29 * s), 0, w / 2, hh), ForeColor, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            using (LinearGradientBrush lb = new LinearGradientBrush(new Rectangle(0, hh - Ui.S(3), Math.Max(1, w), Ui.S(3)), DsHud.Chiral, Color.FromArgb(20, DsHud.Chiral), 0f))
            using (Pen hair = new Pen(lb, 1F)) g.DrawLine(hair, 0, hh - 1, w, hh - 1);
            float gx = ((Environment.TickCount & int.MaxValue) % 3600) / 3600f * (w + 120) - 60;
            for (int i = 0; i < 6; i++)
                using (SolidBrush b = new SolidBrush(Color.FromArgb(230 - i * 38, 170, 225, 255)))
                    g.FillRectangle(b, gx - i * Ui.F(7f), hh - Ui.S(2), Ui.F(7f), Ui.S(2));
            using (SolidBrush tag = new SolidBrush(DsHud.Cargo))
            {
                g.FillRectangle(tag, 0, hh - Ui.S(3), Ui.S(28), Ui.S(3));
                g.FillRectangle(tag, Ui.S(32), hh - Ui.S(3), Ui.S(6), Ui.S(3));
            }
            using (Pen tick = new Pen(Color.FromArgb(60, DsHud.Chiral), 1F))
                for (int i = 6; Ui.S(i * 8) < w; i++) g.DrawLine(tick, Ui.S(i * 8), hh - (i % 5 == 1 ? Ui.S(5) : Ui.S(3)), Ui.S(i * 8), hh - Ui.S(2));

            DsHud.Brackets(g, new Rectangle((int)(8 * s), (int)(48 * s), (int)(344 * s), (int)(178 * s)), (int)(10 * s), DsHud.Chiral);

            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath path = FramePath(-1))
            using (Pen pen = new Pen(Color.FromArgb(36, 76, 118), 1F)) g.DrawPath(pen, path);
            using (Pen brand = new Pen(DsHud.Cargo, Ui.F(2f))) g.DrawLine(brand, 0, Height - Ui.S(3), 0, Height - 1 - (int)(14 * s));
        }

        private async Task DoSend()
        {
            string text = input.Text.Trim();
            if (text.Length == 0) { status.Text = "先说说想做什么"; input.Focus(); return; }
            if (!send.Enabled || Submit == null) return;
            send.Enabled = false;
            status.Text = "发送中…";
            string error = await Submit(text, shot);
            if (IsDisposed) return;
            if (error == null) { Close(); return; }
            status.Text = "发送失败：" + error;
            send.Enabled = true;
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            base.OnFormClosed(e);
            glint.Dispose();
            if (frostBitmap != null) frostBitmap.Dispose();
            if (wallpaper != null) wallpaper.Dispose();
            shot.Dispose();
        }
    }

    internal sealed class FloatForm : Form
    {
        private const string AppTitle = "DSH 悬浮窗";
        // 映射 @yunyoujun/ak-ui 语义 token（dark system 强度）。
        private static readonly Color Bg = Color.FromArgb(5, 8, 13);              // --ak-surface-canvas #111315
        private static readonly Color BgCard = Color.FromArgb(13, 21, 33);         // 石墨输入面
        private static readonly Color SurfaceInverse = Color.FromArgb(7, 11, 18); // --ak-surface-inverse 邻近色
        private static readonly Color HeaderBg = Color.FromArgb(8, 13, 21);       // --ak-surface-inverse #17191b
        private static readonly Color BorderColor = Color.FromArgb(32, 64, 98);    // 细边 / 分隔
        private static readonly Color TextMain = Color.FromArgb(230, 240, 248);    // --ak-text-primary #f8f8f5
        private static readonly Color TextMuted = Color.FromArgb(140, 166, 190);   // --ak-text-secondary 合成值
        private static readonly Color Accent = Color.FromArgb(238, 162, 46);       // --ak-signal-action #f1c644
        private static readonly Color AccentLight = Color.FromArgb(46, 160, 255);  // --ak-signal-info #4aabea
        private static readonly Color Green = Color.FromArgb(70, 196, 124);        // --ak-signal-success #46c47c
        private static readonly Color Red = Color.FromArgb(226, 66, 58);           // --ak-signal-danger #e33b3b
        private static readonly Color Amber = Color.FromArgb(238, 162, 46);        // action / warning
        private static readonly Color Orange = Color.FromArgb(255, 132, 34);        // --ak-terminal-accent #ff5e19

        private readonly BridgeClient bridge;
        private readonly bool startOpen;
        private readonly string settingsPath;
        private readonly JavaScriptSerializer serializer = new JavaScriptSerializer();
        private readonly DateTime appStart = DateTime.UtcNow;

        private Font fontNormal;
        private Font fontBold;
        private Font fontTitle;
        private Font fontSmall;
        private Font fontInput;
        private Font fontButton;
        private Font fontProgress;
        private Font fontReportTitle;
        private Font fontReportSub;

        // Header
        private Panel pnlHeader;
        private Label lblDot;
        private Label lblTitle;
        private AkButton btnResident;
        private AkButton btnLock;
        private AkButton btnSettings;
        private AkButton btnMode;
        private AkButton btnClose;
        private AkCombo cboSession;

        // Body
        private Panel pnlBody;
        private Panel pnlChat;
        private Label lblModel;
        private ModelMetaStrip lblModelMeta;
        private AkCombo cboModel;
        private Font fontModelMeta;
        private AkPanel chatFrame;
        private ChatView chatView;
        private RunProgressStrip progressPanel;
        private AkPanel pnlInput;
        private TextBox tbInput;
        private AkButton btnSend;
        private Label lblFoot;

        // Settings overlay
        private Panel pnlSettings;
        private Label lblSettingsTitle;
        private Label lblSettingsSub;
        private AkPanel pnlSnapCard;
        private Label lblSnapTitle;
        private Label lblSnapDesc;
        private AkSwitch swSnap;
        private AkPanel pnlOpacityCard;
        private Label lblOpacityTitle;
        private Label lblOpacityValue;
        private Label lblOpacityDesc;
        private AkSlider sliderOpacity;
        private Label lblGlassLabel;
        private Label lblGlassValue;
        private AkSlider sliderGlass;
        private AkPanel pnlReportIntervalCard;
        private Label lblReportIntervalTitle;
        private Label lblReportIntervalValue;
        private Label lblReportIntervalDesc;
        private AkSlider sliderReportInterval;
        private AkPanel pnlBgCard;
        private Label lblBgTitle;
        private Label lblBgStatus;
        private Label lblBgDesc;
        private BgThumbnail thumbBg;
        private AkButton btnBgUpload;
        private AkButton btnBgReset;
        private Label lblSettingsHint;
        private AkButton btnSettingsDone;

        // Progress report overlay
        private Panel pnlReport;
        private AkPanel pnlReportSummary;
        private Label lblReportHeader;
        private Label lblReportSub;
        private Label lblReportModel;
        private Label lblReportHealth;
        private Label lblReportTitle;
        private Label lblReportDetail;
        private Label lblReportNote;
        private AkButton btnReportRefresh;
        private AkButton btnReportClose;
        private ProgressReportTimeline reportTimeline;
        private Dictionary<string, object> lastProgressReport;
        private bool reportOpen = false;
        private string reportNotice = string.Empty;
        private DateTime reportNoticeUntil = DateTime.MinValue;

        private const int EdgeSnapDistance = 20;
        private const int EdgeReleaseDistance = 10;
        private bool dragging = false;
        private bool dragMoved = false;
        private Control dragCapture = null;
        private Point dragStartCursor;
        private Point dragStartLocation;
        private Rectangle dragWorkArea;
        private bool dragLockLeft = false;
        private bool dragLockRight = false;
        private bool dragLockTop = false;
        private bool dragLockBottom = false;
        private bool dragReleasedLeft = false;
        private bool dragReleasedRight = false;
        private bool dragReleasedTop = false;
        private bool dragReleasedBottom = false;

        // Pending
        private Panel pnlPending;
        private Label lblPendingTag;
        private Label lblPendingTitle;
        private Label lblPendingDetail;
        private FlowLayoutPanel flowOptions;
        private Panel pnlCustom;
        private Label lblCustomLabel;
        private TextBox tbCustom;
        private AkButton btnSubmit;
        private AkButton btnDelegate;

        // Tray / timers
        private NotifyIcon tray;
        private System.Windows.Forms.Timer pollTimer;
        private System.Windows.Forms.Timer saveTimer;
        private System.Windows.Forms.Timer progressAnimTimer;

        // State
        private bool resident = true;
        private bool positionLocked = false;
        private bool snapEnabled = true;
        private bool shotSnap = true;
        private int shotOpacity = DefaultWindowOpacity;
        private int shotGlass = DefaultGlassStrength;
        private bool settingsForShot = false;   // 设置页当前编辑：悬浮窗 / 截图页
        private AkButton btnTabFloat;
        private AkButton btnTabShot;
        private const int MinWindowOpacity = 45;
        private const int MaxWindowOpacity = 100;
        private const int DefaultWindowOpacity = 90;
        private const int DefaultGlassStrength = 60;
        private int opacityPercent = DefaultWindowOpacity;
        private bool syncingOpacity = false;
        private int glassStrength = DefaultGlassStrength;
        private bool syncingGlass = false;
        private const int MinReportIntervalMinutes = 1;
        private const int MaxReportIntervalMinutes = 60;
        private const int DefaultReportIntervalSeconds = 60;
        private int reportIntervalSeconds = DefaultReportIntervalSeconds;
        private bool syncingReportInterval = false;
        private string backgroundImagePath = string.Empty;
        private Image backgroundBitmap;
        private int lockedAnchorX = int.MinValue;
        private int lockedAnchorY = int.MinValue;
        // 所有模式共用的布局锚点：记录用户停放/拖动后的基准位置，展开和收起只做尺寸变换，
        // 不把“放大时为贴屏临时挪动的位置”当成新锚点，避免再收起时越挪越偏。
        private Rectangle toggleAnchor = Rectangle.Empty;
        private bool toggleAnchorValid = false;
        private Rectangle anchorWorkArea = Rectangle.Empty;
        private bool anchorSnapLeft = false;
        private bool anchorSnapRight = false;
        private bool anchorSnapTop = false;
        private bool anchorSnapBottom = false;
        private int savedX = -1;
        private int savedY = -1;
        private bool remoteSettingsApplied = false;
        private bool expanded = false;
        private bool connected = false;
        private DateTime lastOk = DateTime.MinValue;
        private bool forceExit = false;
        private bool polling = false;
        private bool sending = false;
        private bool answering = false;
        private bool loadingPosition = false;
        private long startedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        private int lastCommandSeq = 0;
        private bool baselined = false;
        private string footOverrideText = string.Empty;
        private DateTime footOverrideUntil = DateTime.MinValue;
        private bool footOverrideError = false;
        private string lastPollError = string.Empty;
        private DateTime lastPollErrorAt = DateTime.MinValue;

        private string currentPendingId = null;
        private string pendingKind = null;
        private Dictionary<string, object> currentPending = null;
        private readonly List<Dictionary<string, object>> pendingQuestions = new List<Dictionary<string, object>>();
        private readonly List<Dictionary<string, object>> pendingAnswers = new List<Dictionary<string, object>>();
        private int questionIndex = 0;

        private string activeSessionTitle = string.Empty;
        private string activeSessionId = string.Empty;
        private string runningStatus = string.Empty;
        private bool progressVisible = false;
        private string progressPhase = string.Empty;
        private string progressTool = string.Empty;
        private int progressStep = 0;
        private int progressToolsStarted = 0;
        private int progressToolsDone = 0;
        private int progressValue = 0;
        private bool progressDone = false;
        private long progressStartTick = 0;
        private int progressAnimPhase = 0;
        private string lastTranscriptSig = string.Empty;
        private string lastSessionListSig = string.Empty;
        private bool updatingSessionCombo = false;
        private bool switchingSession = false;
        private string activeModelKey = string.Empty;
        private string activeModelLabel = string.Empty;
        private string activeModelMeta = string.Empty;
        private string activeModelDetail = string.Empty;
        private string lastModelListSig = "\u0000";
        private bool updatingModelCombo = false;
        private bool switchingModel = false;

        private class SessionChoice
        {
            public readonly string Id;
            public readonly string Label;
            public SessionChoice(string id, string label) { Id = id; Label = label; }
            public override string ToString() { return Label; }
        }

        private class ModelChoice
        {
            public readonly string Key;
            public readonly string Provider;
            public readonly string ModelId;
            public readonly string Label;
            public readonly string Meta;
            public readonly string Detail;
            public ModelChoice(string key, string provider, string modelId, string label, string meta = "", string detail = "")
            {
                Key = key; Provider = provider; ModelId = modelId; Label = label; Meta = meta; Detail = detail;
            }
            public override string ToString() { return Label; }
        }

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr hWnd, string pszSubAppName, string pszSubIdList);
        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)]
        private struct NativeComboBoxInfo
        {
            public int cbSize;
            public NativeRect rcItem;
            public NativeRect rcButton;
            public int stateButton;
            public IntPtr hwndCombo;
            public IntPtr hwndItem;
            public IntPtr hwndList;
        }
        [DllImport("user32.dll")]
        private static extern bool GetComboBoxInfo(IntPtr hWnd, ref NativeComboBoxInfo info);
        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect rect);
        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

        private static string logFilePath = string.Empty;
        private static readonly object logLock = new object();

        internal static void InitLog(string directory)
        {
            try
            {
                string path = Path.Combine(directory, "widget.log");
                using (FileStream probe = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) { }
                logFilePath = path;
            }
            catch { logFilePath = string.Empty; }
        }

        internal static void Log(string message)
        {
            // 轻量本地日志：只记录窗口生命周期/命令，不记录消息内容或令牌。
            try
            {
                if (string.IsNullOrEmpty(logFilePath)) return;
                lock (logLock)
                {
                    string file = logFilePath;
                    FileInfo fi = new FileInfo(file);
                    if (fi.Exists && fi.Length > 256 * 1024)
                    {
                        string old = file + ".old";
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(file, old);
                    }
                    File.AppendAllText(file, DateTime.Now.ToString("MM-dd HH:mm:ss.fff") + " " + message + Environment.NewLine, new UTF8Encoding(false));
                }
            }
            catch { }
        }

        public FloatForm(string bridgePath, string settingsPath, bool startOpen)
        {
            this.bridge = new BridgeClient(bridgePath);
            this.settingsPath = settingsPath;
            this.startOpen = startOpen;
            Log("construct startOpen=" + startOpen);

            fontNormal = Ui.Font("Microsoft YaHei UI", 9F, FontStyle.Regular);
            fontBold = Ui.Font("Microsoft YaHei UI", 9.2F, FontStyle.Bold);
            fontTitle = Ui.Font("Microsoft YaHei UI", 10.2F, FontStyle.Bold);
            fontSmall = Ui.Font("Microsoft YaHei UI", 8.5F, FontStyle.Regular);
            fontInput = Ui.Font("Microsoft YaHei UI", 9.2F, FontStyle.Regular);
            fontButton = Ui.Font("Microsoft YaHei UI", 9.2F, FontStyle.Bold);
            fontProgress = Ui.Font("Microsoft YaHei UI", 8.2F, FontStyle.Bold);
            fontModelMeta = Ui.Font("Microsoft YaHei UI", 7.6F, FontStyle.Regular);
            fontReportTitle = Ui.Font("Microsoft YaHei UI", 11.2F, FontStyle.Bold);
            fontReportSub = Ui.Font("Microsoft YaHei UI", 8.2F, FontStyle.Bold);

            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = Bg;
            ForeColor = TextMain;
            Text = AppTitle;
            KeyPreview = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Width = Ui.S(300);
            Height = Ui.S(52);
            Opacity = 1.0;
            try { Icon = LoadSettings(); } catch { }
            BuildUi();
            LoadStateSettings();
            SetupTray();
            pollTimer = new System.Windows.Forms.Timer();
            pollTimer.Interval = 450;
            pollTimer.Tick += async delegate { await PollOnce(); };
            saveTimer = new System.Windows.Forms.Timer();
            saveTimer.Interval = 900;
            saveTimer.Tick += delegate { saveTimer.Stop(); SaveSettings(); };
            progressAnimTimer = new System.Windows.Forms.Timer();
            progressAnimTimer.Interval = 80;
            progressAnimTimer.Tick += delegate
            {
                progressAnimPhase = (progressAnimPhase + 1) % 100000;
                if (progressPanel != null) progressPanel.SetAnimation(progressAnimPhase);
                if (progressPanel != null && progressVisible)
                {
                    progressPanel.SetElapsed(CurrentProgressElapsedMs());
                }
                if (!expanded && progressVisible && pnlHeader != null) pnlHeader.Invalidate();
            };
            System.Windows.Forms.Timer glintTimer = new System.Windows.Forms.Timer();
            glintTimer.Interval = 50;
            glintTimer.Tick += delegate
            {
                if (cameraTab != null && !capturing && cameraTab.Opacity != Opacity) { cameraTab.Opacity = Opacity; SyncTaskTabs(); }
                if (Visible && WindowState == FormWindowState.Normal && pnlHeader != null)
                    pnlHeader.Invalidate(new Rectangle(0, pnlHeader.Height - Ui.S(6), pnlHeader.Width, Ui.S(6)), false);
            };
            glintTimer.Start();
            FormClosed += delegate { glintTimer.Dispose(); };
            Load += delegate { OnLoadWindow(); };
            Shown += delegate { SyncCameraTab(); };
            VisibleChanged += delegate { SyncCameraTab(); };
            Move += delegate { SyncCameraTab(); };
            SizeChanged += delegate { SyncCameraTab(); };
            Move += delegate { if (!loadingPosition && Visible && !dragging) { saveTimer.Stop(); saveTimer.Start(); } };
            FormClosing += OnClosingInternal;
            UpdateRegionAndBorder();
            LayoutAll();
        }

        // ---------- 截图 ----------
        private CameraTab cameraTab;
        private ShotAskForm shotAsk;
        private bool capturing;


        private void SyncCameraTab()
        {
            if (IsDisposed || Disposing || !IsHandleCreated) return;
            bool show = Visible && !capturing && WindowState == FormWindowState.Normal;
            if (!show) { if (cameraTab != null) cameraTab.Hide(); SyncTaskTabs(); return; }
            if (cameraTab == null)
            {
                cameraTab = new CameraTab();
                cameraTab.Owner = this;
                cameraTab.MouseClick += async delegate(object o, MouseEventArgs e) { if (e.Button == MouseButtons.Left) await CaptureAndAsk(); };
            }
            float s = Ui.K;
            Size size = new Size((int)(46 * s), (int)(40 * s));
            Rectangle area = Screen.FromControl(this).WorkingArea;
            int x = Left - size.Width + 1; // 压住 1px 窗框，无缝相连
            bool onRight = x < area.Left; // 左边放不下时换到右侧
            if (onRight) x = Right - 1;
            int y = Top + Math.Max(0, Math.Min((int)(52 * s), Height - size.Height));
            bool reshape = cameraTab.Size != size || cameraTab.OnRight != onRight || cameraTab.Region == null;
            cameraTab.OnRight = onRight;
            cameraTab.Bounds = new Rectangle(x, y, size.Width, size.Height);
            if (reshape) cameraTab.ApplyShape();
            if (cameraTab.Opacity != Opacity) cameraTab.Opacity = Opacity;
            if (!cameraTab.Visible) cameraTab.Show();
            SyncTaskTabs();
        }

        private async Task CaptureAndAsk()
        {
            if (capturing) return;
            if (shotAsk != null && !shotAsk.IsDisposed) shotAsk.Close(); // 重新截
            capturing = true;
            Screen screen = Screen.FromControl(this);
            double opacity = Opacity;
            Bitmap shot = null;
            string error = null;
            try
            {
                SyncCameraTab();
                Opacity = 0; // 悬浮窗自身不入镜
                await Task.Delay(220);
                Rectangle b = screen.Bounds;
                shot = new Bitmap(b.Width, b.Height, PixelFormat.Format24bppRgb);
                using (Graphics g = Graphics.FromImage(shot)) g.CopyFromScreen(b.Location, Point.Empty, b.Size);
            }
            catch (Exception ex)
            {
                if (shot != null) { shot.Dispose(); shot = null; }
                error = ex.Message;
            }
            finally
            {
                Opacity = opacity;
                capturing = false;
                SyncCameraTab();
            }
            if (shot == null) { SetFootOverride("截图失败：" + error, true, 5.0); return; }
            float s = Ui.K;
            shotAsk = new ShotAskForm(shot, s);
            shotAsk.Submit = SendShot;
            Rectangle area = screen.WorkingArea;
            int x = Left - shotAsk.Width - (int)(44 * s);
            if (x < area.Left) x = Right + (int)(44 * s);
            x = Math.Max(area.Left, Math.Min(x, area.Right - shotAsk.Width));
            int y = Math.Max(area.Top, Math.Min(Top, area.Bottom - shotAsk.Height));
            shotAsk.Location = new Point(x, y);
            shotAsk.SetScene(backgroundBitmap, screen.Bounds);
            ApplyShotStyle();
            shotAsk.Show();
        }

        // 返回 null 表示成功。优先以图片附件发送；失败（例如 Host 插件尚未重载）时改发临时文件路径。
        private void ApplyShotStyle()
        {
            if (shotAsk != null && !shotAsk.IsDisposed) shotAsk.ApplyStyle(shotOpacity, shotGlass, shotSnap);
        }

        private void SelectSettingsTab(bool forShot)
        {
            settingsForShot = forShot;
            UpdateSettingsUi();
        }

        private async Task<string> SendShot(string text, Bitmap shot)
        {
            byte[] jpeg = EncodeJpeg(shot, 2000);
            Dictionary<string, object> image = MakeDict("mediaType", "image/jpeg");
            image["data"] = Convert.ToBase64String(jpeg);
            image["name"] = "screenshot.jpg";
            Dictionary<string, object> payload = MakeDict("text", text);
            payload["image"] = image;
            Dictionary<string, object> res = await bridge.PostJsonAsync("/send", payload);
            if (res == null || !JsonHelp.Bool(res, "ok", false))
            {
                try
                {
                    string path = Path.Combine(Path.GetTempPath(), "dsh-shot-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".png");
                    shot.Save(path, ImageFormat.Png);
                    res = await bridge.PostJsonAsync("/send", MakeDict("text", text + "\n\n（请先读取这张截图：" + path + "）"));
                }
                catch (Exception ex) { return ex.Message; }
            }
            if (res != null && JsonHelp.Bool(res, "ok", false))
            {
                lastTranscriptSig = string.Empty;
                SetFootOverride("截图已发送给当前会话", false, 2.0);
                return null;
            }
            return res != null ? JsonHelp.Str(res, "error", "发送失败") : "无法连接 DSH";
        }

        private static byte[] EncodeJpeg(Bitmap source, int maxSide)
        {
            float k = Math.Min(1f, maxSide / (float)Math.Max(source.Width, source.Height));
            using (Bitmap scaled = new Bitmap(source, new Size((int)(source.Width * k), (int)(source.Height * k))))
            using (MemoryStream ms = new MemoryStream())
            using (EncoderParameters args = new EncoderParameters(1))
            {
                args.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 90L);
                foreach (ImageCodecInfo codec in ImageCodecInfo.GetImageEncoders())
                    if (codec.MimeType == "image/jpeg") { scaled.Save(ms, codec, args); break; }
                return ms.ToArray();
            }
        }

        // ---------- 任务书签 ----------
        private sealed class TaskEntry { public string Id; public string Title; public bool Running; public bool Seen; }
        private readonly List<TaskEntry> tasks = new List<TaskEntry>();
        private readonly List<TaskTab> taskTabs = new List<TaskTab>();
        private const int MaxTaskTabs = 6;

        private void UpdateTasks(Dictionary<string, object> state)
        {
            Dictionary<string, Dictionary<string, object>> rows = new Dictionary<string, Dictionary<string, object>>();
            foreach (object item in JsonHelp.List(state, "sessions"))
            {
                Dictionary<string, object> s = item as Dictionary<string, object>;
                if (s != null) rows[JsonHelp.Str(s, "id")] = s;
            }
            // 正在运行的任务，以及当前正在看的会话，各占一个书签；顺序按出现先后保持稳定。
            foreach (KeyValuePair<string, Dictionary<string, object>> row in rows)
                if ((JsonHelp.Bool(row.Value, "running", false) || row.Key == activeSessionId) && !tasks.Exists(delegate(TaskEntry x) { return x.Id == row.Key; }))
                    tasks.Add(new TaskEntry { Id = row.Key });
            for (int i = tasks.Count - 1; i >= 0; i--)
            {
                TaskEntry task = tasks[i];
                Dictionary<string, object> s;
                if (!rows.TryGetValue(task.Id, out s)) { tasks.RemoveAt(i); continue; }
                bool now = JsonHelp.Bool(s, "running", false);
                if (now) task.Seen = false;
                if (task.Id == activeSessionId) task.Seen = true;
                task.Running = now;
                task.Title = JsonHelp.Str(s, "title", "任务");
                if (!now && task.Seen && task.Id != activeSessionId) tasks.RemoveAt(i); // 看过的已完成任务收起
            }
            SyncTaskTabs();
        }

        private void SyncTaskTabs()
        {
            bool show = cameraTab != null && cameraTab.Visible && tasks.Count > 1;
            int count = show ? Math.Min(tasks.Count, MaxTaskTabs) : 0;
            while (taskTabs.Count < count)
            {
                TaskTab created = new TaskTab();
                created.Owner = this;
                created.MouseClick += async delegate(object o, MouseEventArgs e) { if (e.Button == MouseButtons.Left) await OpenTask(((TaskTab)o).SessionId); };
                taskTabs.Add(created);
            }
            float s = count > 0 ? Ui.K : 1f;
            for (int i = 0; i < taskTabs.Count; i++)
            {
                TaskTab tab = taskTabs[i];
                if (i >= count) { tab.Hide(); continue; }
                TaskEntry task = tasks[i];
                bool current = task.Id == activeSessionId;
                Size size = new Size((int)((current ? 52 : 46) * s), (int)(30 * s));
                bool onRight = cameraTab.OnRight;
                int x = onRight ? Right - 1 : Left - size.Width + 1;
                int y = cameraTab.Bottom - 1 + i * (size.Height - 1); // 书签之间压住 1px 边线，不留空隙
                bool reshape = tab.Size != size || tab.OnRight != onRight || tab.Region == null;
                tab.SessionId = task.Id;
                tab.OnRight = onRight;
                tab.Bounds = new Rectangle(x, y, size.Width, size.Height);
                tab.SetTask(task.Title, current, task.Running);
                if (reshape) tab.ApplyShape();
                if (tab.Opacity != Opacity) tab.Opacity = Opacity;
                if (!tab.Visible) tab.Show();
            }
        }

        private async Task OpenTask(string id)
        {
            if (!expanded) SetExpanded(true);
            if (id == activeSessionId || switchingSession) return;
            for (int i = 0; i < cboSession.Items.Count; i++)
            {
                SessionChoice choice = cboSession.Items[i] as SessionChoice;
                if (choice == null || choice.Id != id) continue;
                updatingSessionCombo = true;
                cboSession.SelectedIndex = i;
                updatingSessionCombo = false;
                await SessionComboChanged();
                SyncTaskTabs();
                return;
            }
        }

        private void BuildUi()
        {
            // ---------- Header ----------
            pnlHeader = new Panel();
            pnlHeader.Dock = DockStyle.Top;
            pnlHeader.Height = Ui.S(40);
            pnlHeader.BackColor = HeaderBg;
            Controls.Add(pnlHeader);
            pnlHeader.Paint += HeaderPaint;
            AttachDragSurface(pnlHeader);
            pnlHeader.DoubleClick += delegate { SetExpanded(!expanded); };

            lblDot = new Label();
            lblDot.AutoSize = false;
            lblDot.Text = "■";
            lblDot.Font = Ui.Font("Segoe UI Symbol", 7.5F, FontStyle.Regular);
            lblDot.ForeColor = TextMuted;
            lblDot.BackColor = HeaderBg;
            lblDot.Size = new Size(Ui.S(12), Ui.S(18));
            lblDot.Location = new Point(Ui.S(14), Ui.S(13));
            lblDot.TextAlign = ContentAlignment.MiddleCenter;
            AttachDragSurface(lblDot);
            lblDot.DoubleClick += delegate { SetExpanded(!expanded); };
            pnlHeader.Controls.Add(lblDot);

            lblTitle = new Label();
            lblTitle.AutoSize = false;
            lblTitle.AutoEllipsis = true;
            lblTitle.Font = fontTitle;
            lblTitle.ForeColor = TextMain;
            lblTitle.BackColor = HeaderBg;
            lblTitle.Location = new Point(Ui.S(32), Ui.S(9));
            lblTitle.Height = Ui.S(24);
            lblTitle.TextAlign = ContentAlignment.MiddleLeft;
            lblTitle.Text = AppTitle;
            AttachDragSurface(lblTitle);
            lblTitle.DoubleClick += delegate { SetExpanded(!expanded); };
            pnlHeader.Controls.Add(lblTitle);

            btnResident = MakeHeaderButton("常驻", Ui.S(42));
            btnResident.AccessibleName = "切换常驻";
            btnResident.Click += delegate
            {
                resident = !resident;
                UpdateResidentButton();
                SaveSettings();
                SetFootOverride(resident ? "已开启常驻：关闭窗口后留在托盘。" : "已关闭常驻：点 × 将退出小窗。", false, 2.5);
            };
            pnlHeader.Controls.Add(btnResident);

            btnLock = MakeHeaderButton("锁定", Ui.S(42));
            btnLock.AccessibleName = "锁定窗口位置";
            btnLock.Click += delegate
            {
                // 锁定/解锁都以当前实际位置作为新的布局基准，避免沿用旧锚点造成跳动。
                CaptureToggleAnchor();
                positionLocked = !positionLocked;
                if (positionLocked)
                {
                    lockedAnchorX = toggleAnchor.X;
                    lockedAnchorY = toggleAnchor.Y;
                }
                else
                {
                    lockedAnchorX = int.MinValue;
                    lockedAnchorY = int.MinValue;
                }
                UpdateLockButton();
                SaveSettings();
                SetFootOverride(positionLocked ? "已锁定位置：顶栏已禁止拖动，再点解锁。" : "已解锁位置：可拖动顶栏移动。", false, 2.5);
            };
            pnlHeader.Controls.Add(btnLock);

            btnSettings = MakeHeaderButton("⚙", Ui.S(28));
            btnSettings.AccessibleName = "设置";
            btnSettings.Font = Ui.Font("Segoe UI Symbol", 9.5F, FontStyle.Bold);
            btnSettings.Click += delegate { SetSettingsOpen(pnlSettings != null && !pnlSettings.Visible); };
            pnlHeader.Controls.Add(btnSettings);

            btnMode = MakeHeaderButton("□", Ui.S(26));
            btnMode.AccessibleName = "展开或折叠悬浮窗";
            btnMode.Font = Ui.Font("Segoe UI Symbol", 8.2F, FontStyle.Bold);
            btnMode.Click += delegate { SetExpanded(!expanded); };
            pnlHeader.Controls.Add(btnMode);

            btnClose = MakeHeaderButton("×", Ui.S(26));
            btnClose.AccessibleName = "关闭悬浮窗";
            btnClose.Font = Ui.Font("Segoe UI Symbol", 9F, FontStyle.Bold);
            btnClose.Click += delegate { HandleCloseRequest(); };
            pnlHeader.Controls.Add(btnClose);
            pnlHeader.Resize += delegate { LayoutHeader(); };

            // ---------- Body ----------
            pnlBody = new Panel();
            pnlBody.BackColor = Bg;
            pnlBody.Location = new Point(0, Ui.S(40));
            pnlBody.Size = new Size(Ui.S(300), Ui.S(12));
            Controls.Add(pnlBody);

            // Chat panel
            pnlChat = new Panel();
            pnlChat.BackColor = Bg;
            pnlChat.Dock = DockStyle.Fill;
            pnlBody.Controls.Add(pnlChat);

            cboSession = new AkCombo();
            cboSession.DropDownStyle = ComboBoxStyle.DropDownList;
            cboSession.FlatStyle = FlatStyle.Flat;
            cboSession.DrawMode = DrawMode.OwnerDrawFixed;
            cboSession.ItemHeight = Ui.S(23);
            cboSession.BackColor = Color.FromArgb(11, 19, 31);
            cboSession.ForeColor = TextMain;
            cboSession.Font = fontNormal;
            cboSession.Location = new Point(Ui.S(12), Ui.S(8));
            cboSession.Size = new Size(Ui.S(334), Ui.S(26));
            cboSession.IntegralHeight = false;
            cboSession.MaxDropDownItems = 10;
            cboSession.DropDownHeight = Ui.S(260);
            cboSession.TabStop = false;
            cboSession.TabStop = true;
            cboSession.TabIndex = 0;
            cboSession.AccessibleName = "会话选择";
            cboSession.DrawItem += SessionComboDrawItem;
            cboSession.HandleCreated += delegate
            {
                try { SetWindowTheme(cboSession.Handle, "DarkMode_Explorer", null); } catch { }
            };
            cboSession.SelectedIndexChanged += async delegate(object sender, EventArgs e) { await SessionComboChanged(); };
            pnlChat.Controls.Add(cboSession);

            lblModel = new Label();
            lblModel.AutoSize = false;
            lblModel.Font = fontSmall;
            lblModel.ForeColor = TextMuted;
            lblModel.BackColor = Bg;
            lblModel.Location = new Point(Ui.S(13), Ui.S(40));
            lblModel.Size = new Size(Ui.S(46), Ui.S(20));
            lblModel.Text = "模型";
            lblModel.TextAlign = ContentAlignment.MiddleLeft;
            pnlChat.Controls.Add(lblModel);

            cboModel = new AkCombo();
            cboModel.DropDownStyle = ComboBoxStyle.DropDownList;
            cboModel.FlatStyle = FlatStyle.Flat;
            cboModel.DrawMode = DrawMode.OwnerDrawFixed;
            cboModel.ItemHeight = Ui.S(23);
            cboModel.BackColor = Color.FromArgb(11, 19, 31);
            cboModel.ForeColor = TextMain;
            cboModel.Font = fontNormal;
            cboModel.Location = new Point(Ui.S(60), Ui.S(36));
            cboModel.Size = new Size(Ui.S(287), Ui.S(26));
            cboModel.IntegralHeight = false;
            cboModel.MaxDropDownItems = 12;
            cboModel.DropDownHeight = Ui.S(300);
            cboModel.TabStop = false;
            cboModel.TabStop = true;
            cboModel.TabIndex = 1;
            cboModel.AccessibleName = "模型选择";
            cboModel.DrawItem += ModelComboDrawItem;
            cboModel.DropDown += ModelComboDropDown;
            cboModel.HandleCreated += delegate
            {
                try { SetWindowTheme(cboModel.Handle, "DarkMode_Explorer", null); } catch { }
            };
            cboModel.SelectedIndexChanged += async delegate(object sender, EventArgs e) { await ModelComboChanged(); };
            pnlChat.Controls.Add(cboModel);

            lblModelMeta = new ModelMetaStrip();
            lblModelMeta.Font = fontModelMeta;
            lblModelMeta.ForeColor = Color.FromArgb(168, 178, 184);
            lblModelMeta.BackColor = Bg;
            lblModelMeta.Location = new Point(Ui.S(12), Ui.S(62));
            lblModelMeta.Size = new Size(Ui.S(314), Ui.S(17));
            lblModelMeta.Text = string.Empty;
            pnlChat.Controls.Add(lblModelMeta);

            chatFrame = new AkPanel();
            chatFrame.BackColor = SurfaceInverse;
            chatFrame.BorderColor = AkTokens.LineQuiet;
            chatFrame.AccentColor = Orange;
            chatFrame.RailWidth = 2;
            chatFrame.CutBottomRight = 10;
            chatFrame.Location = new Point(Ui.S(12), Ui.S(82));
            chatFrame.Size = new Size(Ui.S(336), Ui.S(302));
            chatFrame.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            pnlChat.Controls.Add(chatFrame);

            chatView = new ChatView(fontNormal, fontBold, SurfaceInverse, TextMain, TextMuted);
            chatView.Location = new Point(Ui.S(13), Ui.S(9));
            chatView.Size = new Size(Ui.S(312), Ui.S(284));
            chatView.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            chatView.TabIndex = 2;
            chatFrame.Controls.Add(chatView);

            progressPanel = new RunProgressStrip(fontProgress, fontSmall);
            progressPanel.Location = new Point(Ui.S(12), Ui.S(9));
            progressPanel.Size = new Size(Ui.S(312), Ui.S(28));
            progressPanel.Visible = false;
            progressPanel.Cursor = Cursors.Hand;
            progressPanel.AccessibleName = "运行进度（点击查看进展汇报）";
            progressPanel.AccessibleDescription = "点击打开当前模型的进展汇报";
            progressPanel.Click += delegate { SetReportOpen(!reportOpen); };
            chatFrame.Controls.Add(progressPanel);
            progressPanel.BringToFront();

            pnlInput = new AkPanel();
            pnlInput.BackColor = BgCard;
            pnlInput.BorderColor = Color.FromArgb(34, 70, 108);
            pnlInput.AccentColor = AccentLight;
            pnlInput.FocusAccent = Accent;
            pnlInput.CutBottomRight = 8;
            pnlInput.Location = new Point(Ui.S(12), Ui.S(350));
            pnlInput.Size = new Size(Ui.S(336), Ui.S(42));
            pnlInput.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            pnlChat.Controls.Add(pnlInput);

            tbInput = new TextBox();
            tbInput.Multiline = true;
            tbInput.AcceptsReturn = true;
            tbInput.WordWrap = true;
            tbInput.TabIndex = 3;
            tbInput.AccessibleName = "输入消息";
            tbInput.BorderStyle = BorderStyle.None;
            tbInput.BackColor = BgCard;
            tbInput.ForeColor = TextMain;
            tbInput.Font = fontInput;
            tbInput.Location = new Point(Ui.S(12), Ui.S(9));
            tbInput.Size = new Size(Ui.S(248), Ui.S(24));
            tbInput.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            tbInput.Enter += delegate { if (pnlInput != null) pnlInput.FocusedLook = true; };
            tbInput.Leave += delegate { if (pnlInput != null) pnlInput.FocusedLook = false; };
            tbInput.KeyDown += delegate (object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter && !e.Shift)
                {
                    e.SuppressKeyPress = true;
                    SendFromInput();
                }
            };
            tbInput.TextChanged += delegate { if (pnlChat != null) LayoutAll(); };
            pnlInput.Controls.Add(tbInput);

            btnSend = MakeButton("发送", Accent, Color.White, Ui.S(62), Ui.S(30), true);
            btnSend.TabIndex = 4;
            btnSend.AccessibleName = "发送消息";
            btnSend.Location = new Point(Ui.S(266), Ui.S(6));
            btnSend.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnSend.Click += delegate { SendFromInput(); };
            pnlInput.Controls.Add(btnSend);

            lblFoot = new Label();
            lblFoot.AutoSize = false;
            lblFoot.AutoEllipsis = true;
            lblFoot.Font = fontSmall;
            lblFoot.ForeColor = TextMuted;
            lblFoot.BackColor = Bg;
            lblFoot.Font = fontSmall;
            lblFoot.Location = new Point(Ui.S(14), Ui.S(400));
            lblFoot.Size = new Size(Ui.S(332), Ui.S(18));
            lblFoot.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            lblFoot.TextAlign = ContentAlignment.MiddleLeft;
            pnlChat.Controls.Add(lblFoot);

            // Pending panel
            pnlPending = new Panel();
            pnlPending.BackColor = Bg;
            pnlPending.Dock = DockStyle.Fill;
            pnlPending.Visible = false;
            pnlBody.Controls.Add(pnlPending);

            lblPendingTag = new Label();
            lblPendingTag.AutoSize = false;
            lblPendingTag.Font = fontReportTitle;
            lblPendingTag.TextAlign = ContentAlignment.MiddleLeft;
            lblPendingTag.ForeColor = Amber;
            lblPendingTag.BackColor = Bg;
            lblPendingTag.Location = new Point(Ui.S(14), Ui.S(8));
            lblPendingTag.Size = new Size(Ui.S(334), Ui.S(18));
            lblPendingTag.Text = "需要你的许可";
            pnlPending.Controls.Add(lblPendingTag);

            lblPendingTitle = new Label();
            lblPendingTitle.AutoSize = false;
            lblPendingTitle.AutoEllipsis = true;
            lblPendingTitle.Font = fontTitle;
            lblPendingTitle.ForeColor = TextMain;
            lblPendingTitle.BackColor = Bg;
            lblPendingTitle.Location = new Point(Ui.S(14), Ui.S(28));
            lblPendingTitle.Size = new Size(Ui.S(334), Ui.S(42));
            lblPendingTitle.Text = string.Empty;
            pnlPending.Controls.Add(lblPendingTitle);

            lblPendingDetail = new Label();
            lblPendingDetail.AutoSize = false;
            lblPendingDetail.AutoEllipsis = true;
            lblPendingDetail.Font = Ui.Font("Microsoft YaHei UI", 8.7F, FontStyle.Regular);
            lblPendingDetail.ForeColor = TextMuted;
            lblPendingDetail.BackColor = Bg;
            lblPendingDetail.Location = new Point(Ui.S(14), Ui.S(72));
            lblPendingDetail.Size = new Size(Ui.S(334), Ui.S(52));
            lblPendingDetail.Text = string.Empty;
            pnlPending.Controls.Add(lblPendingDetail);

            flowOptions = new FlowLayoutPanel();
            flowOptions.FlowDirection = FlowDirection.LeftToRight;
            flowOptions.WrapContents = true;
            flowOptions.AutoScroll = true;
            flowOptions.BackColor = Bg;
            flowOptions.Location = new Point(Ui.S(9), Ui.S(130));
            flowOptions.Size = new Size(Ui.S(344), Ui.S(136));
            flowOptions.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            pnlPending.Controls.Add(flowOptions);
            flowOptions.HandleCreated += delegate { try { SetWindowTheme(flowOptions.Handle, "DarkMode_Explorer", null); } catch { } };

            pnlCustom = new Panel();
            pnlCustom.BackColor = Bg;
            pnlCustom.Location = new Point(Ui.S(12), Ui.S(272));
            pnlCustom.Size = new Size(Ui.S(338), Ui.S(50));
            pnlCustom.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            pnlPending.Controls.Add(pnlCustom);

            lblCustomLabel = new Label();
            lblCustomLabel.AutoSize = true;
            lblCustomLabel.Font = fontSmall;
            lblCustomLabel.ForeColor = TextMuted;
            lblCustomLabel.BackColor = Bg;
            lblCustomLabel.Location = new Point(Ui.S(2), 0);
            lblCustomLabel.Text = "其他回答（可直接输入）";
            pnlCustom.Controls.Add(lblCustomLabel);

            AkPanel customBox = new AkPanel();
            customBox.BackColor = BgCard;
            customBox.BorderColor = Color.FromArgb(32, 64, 98);
            customBox.AccentColor = Color.FromArgb(28, 92, 160);
            customBox.CutBottomRight = 6;
            customBox.Location = new Point(0, Ui.S(18));
            customBox.Size = new Size(Ui.S(338), Ui.S(34));
            customBox.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            pnlCustom.Controls.Add(customBox);

            tbCustom = new TextBox();
            tbCustom.BorderStyle = BorderStyle.None;
            tbCustom.TabIndex = 0;
            tbCustom.AccessibleName = "自定义回答";
            tbCustom.BackColor = BgCard;
            tbCustom.ForeColor = TextMain;
            tbCustom.Font = fontInput;
            tbCustom.Location = new Point(Ui.S(9), Ui.S(7));
            tbCustom.Size = new Size(Ui.S(230), Ui.S(20));
            tbCustom.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            tbCustom.KeyDown += delegate (object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; SubmitCustomOrMulti(); }
            };
            customBox.Controls.Add(tbCustom);

            btnSubmit = MakeButton("发送回答", Accent, Color.White, Ui.S(90), Ui.S(28), true);
            btnSubmit.TabIndex = 1;
            btnSubmit.AccessibleName = "提交回答";
            btnSubmit.Location = new Point(Ui.S(244), Ui.S(3));
            btnSubmit.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnSubmit.Click += delegate { SubmitCustomOrMulti(); };
            customBox.Controls.Add(btnSubmit);

            btnDelegate = new AkButton();
            btnDelegate.Kind = AkButtonKind.Ghost;
            btnDelegate.Cut = 0;
            btnDelegate.Text = "在 DSH 中处理";
            btnDelegate.BackColor = Bg;
            btnDelegate.ForeColor = TextMuted;
            btnDelegate.Font = fontSmall;
            btnDelegate.Cursor = Cursors.Hand;
            btnDelegate.TabStop = false;
            btnDelegate.TabStop = true;
            btnDelegate.TabIndex = 2;
            btnDelegate.AccessibleName = "在 DSH 中处理";
            btnDelegate.Location = new Point(Ui.S(12), Ui.S(398));
            btnDelegate.Size = new Size(Ui.S(338), Ui.S(24));
            btnDelegate.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            btnDelegate.Click += async delegate { await DelegatePending(); };
            pnlPending.Controls.Add(btnDelegate);

            // ---------- Settings overlay ----------
            pnlSettings = new Panel();
            pnlSettings.BackColor = Bg;
            pnlSettings.Dock = DockStyle.Fill;
            pnlSettings.Visible = false;
            pnlBody.Controls.Add(pnlSettings);

            lblSettingsTitle = new Label();
            lblSettingsTitle.AutoSize = false;
            lblSettingsTitle.BackColor = Bg;
            lblSettingsTitle.ForeColor = TextMain;
            lblSettingsTitle.Font = fontReportTitle;
            lblSettingsTitle.Location = new Point(Ui.S(12), Ui.S(2));
            lblSettingsTitle.Size = new Size(Ui.S(120), Ui.S(31));
            lblSettingsTitle.Text = "设置";
            lblSettingsTitle.TextAlign = ContentAlignment.MiddleLeft;
            pnlSettings.Controls.Add(lblSettingsTitle);

            lblSettingsSub = new Label();
            lblSettingsSub.AutoSize = false;
            lblSettingsSub.BackColor = Bg;
            lblSettingsSub.ForeColor = TextMuted;
            lblSettingsSub.Font = fontSmall;
            lblSettingsSub.Location = new Point(Ui.S(13), Ui.S(33));
            lblSettingsSub.Size = new Size(Ui.S(150), Ui.S(17));
            lblSettingsSub.Text = "悬浮窗偏好";
            lblSettingsSub.TextAlign = ContentAlignment.MiddleLeft;
            pnlSettings.Controls.Add(lblSettingsSub);

            btnTabFloat = MakeButton("悬浮窗", BgCard, TextMain, Ui.S(92), Ui.S(30), false);
            btnTabFloat.Click += delegate { SelectSettingsTab(false); };
            pnlSettings.Controls.Add(btnTabFloat);
            btnTabShot = MakeButton("截图页", BgCard, TextMain, Ui.S(92), Ui.S(30), false);
            btnTabShot.Click += delegate { SelectSettingsTab(true); };
            pnlSettings.Controls.Add(btnTabShot);

            pnlSnapCard = new AkPanel();
            pnlSnapCard.BackColor = BgCard;
            pnlSnapCard.BorderColor = BorderColor;
            pnlSnapCard.AccentColor = AccentLight;
            pnlSnapCard.RailWidth = 2;
            pnlSnapCard.CutBottomRight = 8;
            pnlSnapCard.Location = new Point(Ui.S(12), Ui.S(50));
            pnlSnapCard.Size = new Size(Ui.S(336), Ui.S(94));
            pnlSettings.Controls.Add(pnlSnapCard);

            lblSnapTitle = new Label();
            lblSnapTitle.AutoSize = false;
            lblSnapTitle.BackColor = BgCard;
            lblSnapTitle.ForeColor = TextMain;
            lblSnapTitle.Font = Ui.Font("Microsoft YaHei UI", 10F, FontStyle.Bold);
            lblSnapTitle.Location = new Point(Ui.S(14), Ui.S(8));
            lblSnapTitle.Size = new Size(Ui.S(150), Ui.S(24));
            lblSnapTitle.Text = "贴边吸附";
            lblSnapTitle.TextAlign = ContentAlignment.MiddleLeft;
            pnlSnapCard.Controls.Add(lblSnapTitle);

            swSnap = new AkSwitch();
            swSnap.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            swSnap.BackColor = BgCard;
            swSnap.Text = "贴边吸附开关";
            swSnap.AccessibleName = "开启或关闭贴边吸附";
            swSnap.Location = new Point(Ui.S(258), Ui.S(8));
            swSnap.Size = new Size(Ui.S(66), Ui.S(26));
            swSnap.Click += delegate
            {
                if (settingsForShot)
                {
                    shotSnap = swSnap.Checked;
                    ApplyShotStyle();
                    UpdateSettingsUi();
                    SaveSettings();
                    SetFootOverride(shotSnap ? "截图页已开启贴边吸附。" : "截图页已关闭贴边吸附。", false, 2.5);
                    return;
                }
                snapEnabled = swSnap.Checked;
                UpdateSettingsUi();
                SaveSettings();
                SetFootOverride(snapEnabled ? "已开启贴边吸附：拖到屏幕边缘会自动贴合。" : "已关闭贴边吸附：悬浮窗可自由停放。", false, 2.5);
            };
            pnlSnapCard.Controls.Add(swSnap);

            lblSnapDesc = new Label();
            lblSnapDesc.AutoSize = false;
            lblSnapDesc.BackColor = BgCard;
            lblSnapDesc.ForeColor = TextMuted;
            lblSnapDesc.Font = fontSmall;
            lblSnapDesc.Location = new Point(Ui.S(14), Ui.S(34));
            lblSnapDesc.Size = new Size(Ui.S(308), Ui.S(54));
            lblSnapDesc.Text = "拖动悬浮窗靠近屏幕边缘时自动吸附；关闭后可自由停放。";
            lblSnapDesc.TextAlign = ContentAlignment.TopLeft;
            pnlSnapCard.Controls.Add(lblSnapDesc);

            pnlOpacityCard = new AkPanel();
            pnlOpacityCard.BackColor = BgCard;
            pnlOpacityCard.BorderColor = BorderColor;
            pnlOpacityCard.AccentColor = AccentLight;
            pnlOpacityCard.RailWidth = 2;
            pnlOpacityCard.CutBottomRight = 8;
            pnlOpacityCard.Location = new Point(Ui.S(12), Ui.S(148));
            pnlOpacityCard.Size = new Size(Ui.S(336), Ui.S(112));
            pnlSettings.Controls.Add(pnlOpacityCard);

            lblOpacityTitle = new Label();
            lblOpacityTitle.AutoSize = false;
            lblOpacityTitle.BackColor = BgCard;
            lblOpacityTitle.ForeColor = TextMain;
            lblOpacityTitle.Font = Ui.Font("Microsoft YaHei UI", 10F, FontStyle.Bold);
            lblOpacityTitle.Location = new Point(Ui.S(14), Ui.S(5));
            lblOpacityTitle.Size = new Size(Ui.S(180), Ui.S(22));
            lblOpacityTitle.Text = "窗口透明度";
            lblOpacityTitle.TextAlign = ContentAlignment.MiddleLeft;
            pnlOpacityCard.Controls.Add(lblOpacityTitle);

            lblOpacityValue = new Label();
            lblOpacityValue.AutoSize = false;
            lblOpacityValue.BackColor = BgCard;
            lblOpacityValue.ForeColor = AccentLight;
            lblOpacityValue.Font = Ui.Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
            lblOpacityValue.Location = new Point(Ui.S(230), Ui.S(5));
            lblOpacityValue.Size = new Size(Ui.S(92), Ui.S(22));
            lblOpacityValue.Text = "10%";
            lblOpacityValue.TextAlign = ContentAlignment.MiddleRight;
            pnlOpacityCard.Controls.Add(lblOpacityValue);

            sliderOpacity = new AkSlider();
            sliderOpacity.BackColor = BgCard;
            sliderOpacity.Text = "窗口透明度";
            sliderOpacity.AccessibleName = "窗口透明度滑块";
            sliderOpacity.AccessibleDescription = "当前透明度 10%，数值越大越通透";
            sliderOpacity.Location = new Point(Ui.S(12), Ui.S(25));
            sliderOpacity.Size = new Size(Ui.S(312), Ui.S(24));
            sliderOpacity.Minimum = 0;
            sliderOpacity.Maximum = 100 - MinWindowOpacity;
            sliderOpacity.Value = 100 - opacityPercent;
            sliderOpacity.ValueChanged += delegate
            {
                if (syncingOpacity) return;
                if (settingsForShot) { shotOpacity = ClampOpacity(100 - sliderOpacity.Value); ApplyShotStyle(); }
                else opacityPercent = ClampOpacity(100 - sliderOpacity.Value);
                ApplyOpacity();
                UpdateOpacityUi();
                SaveSettings();
                SetFootOverride((settingsForShot ? "截图页透明度：" : "窗口透明度：") + sliderOpacity.Value + "%", false, 2.0);
            };
            pnlOpacityCard.Controls.Add(sliderOpacity);

            lblOpacityDesc = new Label();
            lblOpacityDesc.AutoSize = false;
            lblOpacityDesc.BackColor = BgCard;
            lblOpacityDesc.ForeColor = TextMuted;
            lblOpacityDesc.Font = fontSmall;
            lblOpacityDesc.Location = new Point(Ui.S(14), Ui.S(90));
            lblOpacityDesc.Size = new Size(Ui.S(308), Ui.S(18));
            lblOpacityDesc.Text = "越大越通透；毛玻璃越强越模糊。";
            lblOpacityDesc.TextAlign = ContentAlignment.MiddleLeft;
            pnlOpacityCard.Controls.Add(lblOpacityDesc);

            lblGlassLabel = new Label();
            lblGlassLabel.AutoSize = false;
            lblGlassLabel.BackColor = BgCard;
            lblGlassLabel.ForeColor = TextMain;
            lblGlassLabel.Font = fontNormal;
            lblGlassLabel.Location = new Point(Ui.S(14), Ui.S(48));
            lblGlassLabel.Size = new Size(Ui.S(180), Ui.S(18));
            lblGlassLabel.Text = "毛玻璃强度";
            lblGlassLabel.TextAlign = ContentAlignment.MiddleLeft;
            pnlOpacityCard.Controls.Add(lblGlassLabel);

            lblGlassValue = new Label();
            lblGlassValue.AutoSize = false;
            lblGlassValue.BackColor = BgCard;
            lblGlassValue.ForeColor = AccentLight;
            lblGlassValue.Font = Ui.Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
            lblGlassValue.Location = new Point(Ui.S(230), Ui.S(48));
            lblGlassValue.Size = new Size(Ui.S(92), Ui.S(18));
            lblGlassValue.Text = "60%";
            lblGlassValue.TextAlign = ContentAlignment.MiddleRight;
            pnlOpacityCard.Controls.Add(lblGlassValue);

            sliderGlass = new AkSlider();
            sliderGlass.BackColor = BgCard;
            sliderGlass.Text = "毛玻璃强度";
            sliderGlass.AccessibleName = "毛玻璃强度滑块";
            sliderGlass.AccessibleDescription = "当前毛玻璃强度 60%，数值越大背景越模糊";
            sliderGlass.Location = new Point(Ui.S(12), Ui.S(65));
            sliderGlass.Size = new Size(Ui.S(312), Ui.S(24));
            sliderGlass.Minimum = 0;
            sliderGlass.Maximum = 100;
            sliderGlass.Value = glassStrength;
            sliderGlass.ValueChanged += delegate
            {
                if (syncingGlass) return;
                if (settingsForShot) { shotGlass = ClampGlassStrength(sliderGlass.Value); ApplyShotStyle(); }
                else glassStrength = ClampGlassStrength(sliderGlass.Value);
                ApplyOpacity();
                UpdateOpacityUi();
                SaveSettings();
                if (settingsForShot) SetFootOverride(shotGlass > 0 ? "截图页毛玻璃强度：" + shotGlass + "%" : "截图页已关闭毛玻璃效果。", false, 2.0);
                else SetFootOverride(glassStrength > 0 ? "毛玻璃强度：" + glassStrength + "%" : "已关闭毛玻璃效果：聊天背景恢复原图。", false, 2.0);
            };
            pnlOpacityCard.Controls.Add(sliderGlass);

            pnlReportIntervalCard = new AkPanel();
            pnlReportIntervalCard.BackColor = BgCard;
            pnlReportIntervalCard.BorderColor = BorderColor;
            pnlReportIntervalCard.AccentColor = AccentLight;
            pnlReportIntervalCard.RailWidth = 2;
            pnlReportIntervalCard.CutBottomRight = 8;
            pnlReportIntervalCard.Location = new Point(Ui.S(12), Ui.S(264));
            pnlReportIntervalCard.Size = new Size(Ui.S(336), Ui.S(84));
            pnlSettings.Controls.Add(pnlReportIntervalCard);

            lblReportIntervalTitle = new Label();
            lblReportIntervalTitle.AutoSize = false;
            lblReportIntervalTitle.BackColor = BgCard;
            lblReportIntervalTitle.ForeColor = TextMain;
            lblReportIntervalTitle.Font = Ui.Font("Microsoft YaHei UI", 10F, FontStyle.Bold);
            lblReportIntervalTitle.Location = new Point(Ui.S(14), Ui.S(6));
            lblReportIntervalTitle.Size = new Size(Ui.S(200), Ui.S(22));
            lblReportIntervalTitle.Text = "进展汇报间隔";
            lblReportIntervalTitle.TextAlign = ContentAlignment.MiddleLeft;
            pnlReportIntervalCard.Controls.Add(lblReportIntervalTitle);

            lblReportIntervalValue = new Label();
            lblReportIntervalValue.AutoSize = false;
            lblReportIntervalValue.BackColor = BgCard;
            lblReportIntervalValue.ForeColor = AccentLight;
            lblReportIntervalValue.Font = Ui.Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
            lblReportIntervalValue.Location = new Point(Ui.S(230), Ui.S(6));
            lblReportIntervalValue.Size = new Size(Ui.S(92), Ui.S(22));
            lblReportIntervalValue.Text = "1 分钟";
            lblReportIntervalValue.TextAlign = ContentAlignment.MiddleRight;
            pnlReportIntervalCard.Controls.Add(lblReportIntervalValue);

            sliderReportInterval = new AkSlider();
            sliderReportInterval.BackColor = BgCard;
            sliderReportInterval.Text = "进展汇报间隔";
            sliderReportInterval.AccessibleName = "进展汇报间隔滑块";
            sliderReportInterval.AccessibleDescription = "当前每 1 分钟自动汇报一次，范围 1 到 60 分钟";
            sliderReportInterval.Location = new Point(Ui.S(12), Ui.S(27));
            sliderReportInterval.Size = new Size(Ui.S(312), Ui.S(24));
            sliderReportInterval.Minimum = MinReportIntervalMinutes;
            sliderReportInterval.Maximum = MaxReportIntervalMinutes;
            sliderReportInterval.Value = reportIntervalSeconds / 60;
            sliderReportInterval.ValueChanged += delegate
            {
                if (syncingReportInterval) return;
                reportIntervalSeconds = ClampReportInterval(sliderReportInterval.Value * 60);
                UpdateReportIntervalUi();
                SaveSettings();
                SetFootOverride("进展汇报间隔：" + FormatReportInterval(reportIntervalSeconds), false, 2.0);
            };
            pnlReportIntervalCard.Controls.Add(sliderReportInterval);

            lblReportIntervalDesc = new Label();
            lblReportIntervalDesc.AutoSize = false;
            lblReportIntervalDesc.BackColor = BgCard;
            lblReportIntervalDesc.ForeColor = TextMuted;
            lblReportIntervalDesc.Font = fontSmall;
            lblReportIntervalDesc.Location = new Point(Ui.S(14), Ui.S(54));
            lblReportIntervalDesc.Size = new Size(Ui.S(308), Ui.S(22));
            lblReportIntervalDesc.Text = "间隔越短越及时，点进度条看汇报。";
            lblReportIntervalDesc.TextAlign = ContentAlignment.MiddleLeft;
            pnlReportIntervalCard.Controls.Add(lblReportIntervalDesc);

            pnlBgCard = new AkPanel();
            pnlBgCard.BackColor = BgCard;
            pnlBgCard.BorderColor = BorderColor;
            pnlBgCard.AccentColor = Accent;
            pnlBgCard.RailWidth = 2;
            pnlBgCard.CutBottomRight = 8;
            pnlBgCard.Location = new Point(Ui.S(12), Ui.S(352));
            pnlBgCard.Size = new Size(Ui.S(336), Ui.S(116));
            pnlSettings.Controls.Add(pnlBgCard);

            lblBgTitle = new Label();
            lblBgTitle.AutoSize = false;
            lblBgTitle.BackColor = BgCard;
            lblBgTitle.ForeColor = TextMain;
            lblBgTitle.Font = Ui.Font("Microsoft YaHei UI", 10F, FontStyle.Bold);
            lblBgTitle.Location = new Point(Ui.S(14), Ui.S(6));
            lblBgTitle.Size = new Size(Ui.S(200), Ui.S(24));
            lblBgTitle.Text = "聊天背景";
            lblBgTitle.TextAlign = ContentAlignment.MiddleLeft;
            pnlBgCard.Controls.Add(lblBgTitle);

            thumbBg = new BgThumbnail(Color.FromArgb(8, 13, 21), AkTokens.LineQuiet, fontSmall);
            thumbBg.Location = new Point(Ui.S(14), Ui.S(32));
            thumbBg.Size = new Size(Ui.S(74), Ui.S(50));
            pnlBgCard.Controls.Add(thumbBg);

            lblBgStatus = new Label();
            lblBgStatus.AutoSize = false;
            lblBgStatus.AutoEllipsis = true;
            lblBgStatus.BackColor = BgCard;
            lblBgStatus.ForeColor = TextMain;
            lblBgStatus.Font = fontNormal;
            lblBgStatus.Location = new Point(Ui.S(102), Ui.S(30));
            lblBgStatus.Size = new Size(Ui.S(220), Ui.S(20));
            lblBgStatus.Text = "当前：默认深色背景";
            lblBgStatus.TextAlign = ContentAlignment.MiddleLeft;
            pnlBgCard.Controls.Add(lblBgStatus);

            lblBgDesc = new Label();
            lblBgDesc.AutoSize = false;
            lblBgDesc.BackColor = BgCard;
            lblBgDesc.ForeColor = TextMuted;
            lblBgDesc.Font = fontSmall;
            lblBgDesc.Location = new Point(Ui.S(102), Ui.S(52));
            lblBgDesc.Size = new Size(Ui.S(220), Ui.S(18));
            lblBgDesc.Text = "支持 PNG/JPG/BMP/GIF";
            lblBgDesc.TextAlign = ContentAlignment.TopLeft;
            pnlBgCard.Controls.Add(lblBgDesc);

            btnBgUpload = MakeButton("选择图片…", BgCard, TextMain, Ui.S(150), Ui.S(30), false);
            btnBgUpload.AccessibleName = "选择聊天背景图片";
            btnBgUpload.Location = new Point(Ui.S(14), Ui.S(80));
            btnBgUpload.Size = new Size(Ui.S(150), Ui.S(28));
            btnBgUpload.Click += async delegate { await ChooseBackgroundAsync(); };
            pnlBgCard.Controls.Add(btnBgUpload);

            btnBgReset = MakeButton("恢复默认", BgCard, TextMain, Ui.S(150), Ui.S(30), false);
            btnBgReset.AccessibleName = "恢复默认聊天背景";
            btnBgReset.Location = new Point(Ui.S(172), Ui.S(80));
            btnBgReset.Size = new Size(Ui.S(150), Ui.S(28));
            btnBgReset.Click += async delegate { await ResetBackgroundAsync(); };
            pnlBgCard.Controls.Add(btnBgReset);

            lblSettingsHint = new Label();
            lblSettingsHint.AutoSize = false;
            lblSettingsHint.BackColor = Bg;
            lblSettingsHint.ForeColor = TextMuted;
            lblSettingsHint.Font = fontSmall;
            lblSettingsHint.Location = new Point(Ui.S(14), Ui.S(361));
            lblSettingsHint.Size = new Size(Ui.S(332), Ui.S(18));
            lblSettingsHint.Text = string.Empty;
            lblSettingsHint.Visible = false;
            lblSettingsHint.TextAlign = ContentAlignment.TopLeft;
            pnlSettings.Controls.Add(lblSettingsHint);

            btnSettingsDone = MakeButton("完成", Accent, Color.White, Ui.S(336), Ui.S(34), true);
            btnSettingsDone.AccessibleName = "完成设置";
            btnSettingsDone.Location = new Point(Ui.S(12), Ui.S(384));
            btnSettingsDone.Click += delegate { SetSettingsOpen(false); };
            pnlSettings.Controls.Add(btnSettingsDone);

            // ---------- Progress report overlay ----------
            pnlReport = new Panel();
            pnlReport.BackColor = Bg;
            pnlReport.Dock = DockStyle.Fill;
            pnlReport.Visible = false;
            pnlBody.Controls.Add(pnlReport);
            pnlReport.BringToFront();

            lblReportHeader = new Label();
            lblReportHeader.AutoSize = false;
            lblReportHeader.BackColor = Bg;
            lblReportHeader.ForeColor = TextMain;
            lblReportHeader.Font = fontReportTitle;
            lblReportHeader.Location = new Point(Ui.S(12), Ui.S(4));
            lblReportHeader.Size = new Size(Ui.S(160), Ui.S(26));
            lblReportHeader.Text = "进展汇报";
            lblReportHeader.TextAlign = ContentAlignment.MiddleLeft;
            pnlReport.Controls.Add(lblReportHeader);

            lblReportSub = new Label();
            lblReportSub.AutoSize = false;
            lblReportSub.BackColor = Bg;
            lblReportSub.ForeColor = TextMuted;
            lblReportSub.Font = fontSmall;
            lblReportSub.Location = new Point(Ui.S(13), Ui.S(29));
            lblReportSub.Size = new Size(Ui.S(164), Ui.S(18));
            lblReportSub.Text = "运行状态与最近进展";
            lblReportSub.TextAlign = ContentAlignment.MiddleLeft;
            pnlReport.Controls.Add(lblReportSub);

            btnReportRefresh = MakeButton("立即汇报", BgCard, AccentLight, Ui.S(100), Ui.S(28), false);
            btnReportRefresh.AccessibleName = "立即生成一次进展汇报";
            btnReportRefresh.Location = new Point(Ui.S(162), Ui.S(10));
            btnReportRefresh.Size = new Size(Ui.S(100), Ui.S(28));
            btnReportRefresh.Click += async delegate { await RefreshReportNow(); };
            pnlReport.Controls.Add(btnReportRefresh);

            btnReportClose = MakeButton("返回", BgCard, TextMain, Ui.S(54), Ui.S(28), false);
            btnReportClose.AccessibleName = "关闭进展汇报";
            btnReportClose.Location = new Point(Ui.S(270), Ui.S(10));
            btnReportClose.Size = new Size(Ui.S(54), Ui.S(28));
            btnReportClose.Click += delegate { SetReportOpen(false); };
            pnlReport.Controls.Add(btnReportClose);

            pnlReportSummary = new AkPanel();
            pnlReportSummary.BackColor = BgCard;
            pnlReportSummary.BorderColor = BorderColor;
            pnlReportSummary.AccentColor = AccentLight;
            pnlReportSummary.RailWidth = 2;
            pnlReportSummary.CutBottomRight = 10;
            pnlReportSummary.Location = new Point(Ui.S(12), Ui.S(52));
            pnlReportSummary.Size = new Size(Ui.S(336), Ui.S(156));
            pnlReport.Controls.Add(pnlReportSummary);

            lblReportModel = new Label();
            lblReportModel.AutoSize = false;
            lblReportModel.AutoEllipsis = true;
            lblReportModel.BackColor = BgCard;
            lblReportModel.ForeColor = AccentLight;
            lblReportModel.Font = fontReportSub;
            lblReportModel.Location = new Point(Ui.S(14), Ui.S(9));
            lblReportModel.Size = new Size(Ui.S(190), Ui.S(18));
            lblReportModel.Text = "当前模型";
            lblReportModel.TextAlign = ContentAlignment.MiddleLeft;
            pnlReportSummary.Controls.Add(lblReportModel);

            lblReportHealth = new Label();
            lblReportHealth.AutoSize = false;
            lblReportHealth.BackColor = BgCard;
            lblReportHealth.ForeColor = Green;
            lblReportHealth.Font = fontReportSub;
            lblReportHealth.Location = new Point(Ui.S(196), Ui.S(9));
            lblReportHealth.Size = new Size(Ui.S(126), Ui.S(18));
            lblReportHealth.Text = "● 等待任务";
            lblReportHealth.TextAlign = ContentAlignment.MiddleRight;
            pnlReportSummary.Controls.Add(lblReportHealth);

            lblReportTitle = new Label();
            lblReportTitle.AutoSize = false;
            lblReportTitle.AutoEllipsis = true;
            lblReportTitle.BackColor = BgCard;
            lblReportTitle.ForeColor = TextMain;
            lblReportTitle.Font = Ui.Font("Microsoft YaHei UI", 9.8F, FontStyle.Bold);
            lblReportTitle.Location = new Point(Ui.S(14), Ui.S(29));
            lblReportTitle.Size = new Size(Ui.S(308), Ui.S(24));
            lblReportTitle.Text = "暂无进展汇报";
            lblReportTitle.TextAlign = ContentAlignment.MiddleLeft;
            pnlReportSummary.Controls.Add(lblReportTitle);

            lblReportDetail = new Label();
            lblReportDetail.AutoSize = false;
            lblReportDetail.AutoEllipsis = true;
            lblReportDetail.BackColor = BgCard;
            lblReportDetail.ForeColor = TextMain;
            lblReportDetail.Font = fontSmall;
            lblReportDetail.Location = new Point(Ui.S(14), Ui.S(55));
            lblReportDetail.Size = new Size(Ui.S(308), Ui.S(42));
            lblReportDetail.Text = string.Empty;
            lblReportDetail.TextAlign = ContentAlignment.TopLeft;
            pnlReportSummary.Controls.Add(lblReportDetail);

            lblReportNote = new Label();
            lblReportNote.AutoSize = false;
            lblReportNote.AutoEllipsis = false;
            lblReportNote.BackColor = BgCard;
            lblReportNote.ForeColor = TextMuted;
            lblReportNote.Font = fontSmall;
            lblReportNote.Location = new Point(Ui.S(14), Ui.S(100));
            lblReportNote.Size = new Size(Ui.S(308), Ui.S(46));
            lblReportNote.Text = string.Empty;
            lblReportNote.TextAlign = ContentAlignment.TopLeft;
            pnlReportSummary.Controls.Add(lblReportNote);

            reportTimeline = new ProgressReportTimeline(fontBold, fontSmall, fontSmall);
            reportTimeline.Location = new Point(Ui.S(12), Ui.S(214));
            reportTimeline.Size = new Size(Ui.S(336), Ui.S(200));
            pnlReport.Controls.Add(reportTimeline);
        }

        private void HeaderPaint(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            int w = pnlHeader.Width;
            int hh = pnlHeader.Height;
            using (LinearGradientBrush lb = new LinearGradientBrush(new Rectangle(0, hh - Ui.S(3), Math.Max(1, w), Ui.S(3)), DsHud.Chiral, Color.FromArgb(20, DsHud.Chiral), 0f))
            using (Pen hair = new Pen(lb, 1F)) g.DrawLine(hair, 0, hh - 1, w, hh - 1);
            float glintX = ((Environment.TickCount & int.MaxValue) % 3600) / 3600f * (w + 120) - 60;
            for (int i = 0; i < 6; i++)
                using (SolidBrush glint = new SolidBrush(Color.FromArgb(230 - i * 38, 170, 225, 255)))
                    g.FillRectangle(glint, glintX - i * 7, hh - Ui.S(2), Ui.S(7), Ui.S(2));
            using (SolidBrush tag = new SolidBrush(DsHud.Cargo))
            {
                g.FillRectangle(tag, 0, hh - Ui.S(3), Ui.S(28), Ui.S(3));
                g.FillRectangle(tag, Ui.S(32), hh - Ui.S(3), Ui.S(6), Ui.S(3));
            }
            using (Pen tick = new Pen(Color.FromArgb(60, DsHud.Chiral), 1F))
            {
                for (int x = Ui.S(48); x < w; x += Ui.S(8)) g.DrawLine(tick, x, hh - (x % 40 == Ui.S(8) ? Ui.S(5) : Ui.S(3)), x, hh - Ui.S(2));
            }
            if (!expanded && progressVisible && w > 20)
            {
                int barY = pnlHeader.Height - Ui.S(6);
                int barH = Ui.S(3);
                Color pc = progressDone ? AkTokens.Success : AkTokens.Info;
                using (SolidBrush track = new SolidBrush(Color.FromArgb(22, 40, 62))) g.FillRectangle(track, 0, barY, w, barH);
                int fw = (int)Math.Round(w * (Math.Max(0, Math.Min(100, progressValue)) / 100f));
                if (fw > 0)
                {
                    using (SolidBrush fb = new SolidBrush(pc)) g.FillRectangle(fb, 0, barY, fw, barH);
                    if (!progressDone && fw > 16)
                    {
                        int bandW = Ui.S(46);
                        int span = fw + bandW;
                        int px = (progressAnimPhase * 7) % Math.Max(1, span) - bandW;
                        int bx = Math.Max(0, px);
                        int bw = Math.Min(fw, px + bandW) - bx;
                        if (bw > 0)
                        {
                            using (SolidBrush glow = new SolidBrush(Color.FromArgb(95, 255, 255, 255))) g.FillRectangle(glow, bx, barY, bw, barH);
                        }
                    }
                }
            }
        }

        private void SessionComboDrawItem(object sender, DrawItemEventArgs e)
        {
            ComboBox combo = sender as ComboBox;
            if (combo == null || e.Index < 0 || e.Index >= combo.Items.Count) return;
            bool edit = (e.State & DrawItemState.ComboBoxEdit) == DrawItemState.ComboBoxEdit;
            bool selected = (e.State & DrawItemState.Selected) == DrawItemState.Selected && !edit;
            Color back = edit ? AkTokens.Raised : (selected ? Color.FromArgb(10, 52, 100) : AkTokens.Panel);
            using (SolidBrush b = new SolidBrush(back)) e.Graphics.FillRectangle(b, e.Bounds);
            if (selected)
            {
                using (SolidBrush rail = new SolidBrush(AccentLight)) e.Graphics.FillRectangle(rail, e.Bounds.Left, e.Bounds.Top + Ui.S(2), Ui.S(3), e.Bounds.Height - Ui.S(4));
            }
            string text = combo.GetItemText(combo.Items[e.Index]);
            Color fg = selected ? AkTokens.Text : (edit ? TextMain : Color.FromArgb(194, 212, 230));
            Rectangle textRect = new Rectangle(e.Bounds.Left + (selected ? Ui.S(9) : Ui.S(8)), e.Bounds.Top, e.Bounds.Width - Ui.S(12), e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, text, combo.Font, textRect, fg, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        }

        private void ModelComboDrawItem(object sender, DrawItemEventArgs e)
        {
            ComboBox combo = sender as ComboBox;
            if (combo == null || e.Index < 0 || e.Index >= combo.Items.Count) return;
            bool edit = (e.State & DrawItemState.ComboBoxEdit) == DrawItemState.ComboBoxEdit;
            bool selected = (e.State & DrawItemState.Selected) == DrawItemState.Selected && !edit;
            Color back = edit ? AkTokens.Raised : (selected ? Color.FromArgb(10, 52, 100) : AkTokens.Panel);
            using (SolidBrush b = new SolidBrush(back)) e.Graphics.FillRectangle(b, e.Bounds);
            if (selected)
            {
                using (SolidBrush rail = new SolidBrush(AccentLight)) e.Graphics.FillRectangle(rail, e.Bounds.Left, e.Bounds.Top + Ui.S(2), Ui.S(3), e.Bounds.Height - Ui.S(4));
            }
            ModelChoice choice = combo.Items[e.Index] as ModelChoice;
            string label = choice != null ? choice.Label : combo.GetItemText(combo.Items[e.Index]);
            string meta = choice != null ? choice.Meta : string.Empty;
            int left = e.Bounds.Left + (selected ? Ui.S(9) : Ui.S(8));
            int right = e.Bounds.Right - Ui.S(7);
            Color fg = selected ? AkTokens.Text : (edit ? TextMain : Color.FromArgb(194, 212, 230));
            if (!edit && meta.Length > 0)
            {
                Size metaSize = TextRenderer.MeasureText(e.Graphics, meta, fontModelMeta, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                int metaWidth = Math.Min(metaSize.Width + Ui.S(2), Math.Max(0, right - left - Ui.S(48)));
                Rectangle metaRect = new Rectangle(right - metaWidth, e.Bounds.Top, metaWidth, e.Bounds.Height);
                TextRenderer.DrawText(e.Graphics, meta, fontModelMeta, metaRect, selected ? Color.FromArgb(176, 226, 240) : AccentLight,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                int nameWidth = Math.Max(0, metaRect.Left - Ui.S(6) - left);
                if (nameWidth > 0)
                {
                    Rectangle nameRect = new Rectangle(left, e.Bounds.Top, nameWidth, e.Bounds.Height);
                    TextRenderer.DrawText(e.Graphics, label, combo.Font, nameRect, fg, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                }
            }
            else
            {
                Rectangle textRect = new Rectangle(left, e.Bounds.Top, Math.Max(0, right - left), e.Bounds.Height);
                TextRenderer.DrawText(e.Graphics, label, combo.Font, textRect, fg, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            }
        }

        // Native combo popups grow rightwards from the control even when that crosses the
        // screen edge, which clips the price column in a right-docked widget. Re-anchor the
        // wider popup to the combo's right edge once Windows has created it.
        private void ModelComboDropDown(object sender, EventArgs e)
        {
            if (!IsHandleCreated) return;
            // Run after Windows finishes its own default popup placement for this message.
            BeginInvoke(new MethodInvoker(PositionModelDropDownList));
        }

        private void PositionModelDropDownList()
        {
            try
            {
                NativeComboBoxInfo info = new NativeComboBoxInfo();
                info.cbSize = Marshal.SizeOf(typeof(NativeComboBoxInfo));
                if (!GetComboBoxInfo(cboModel.Handle, ref info) || info.hwndList == IntPtr.Zero) return;
                NativeRect r;
                if (!GetWindowRect(info.hwndList, out r)) return;
                int width = Math.Max(cboModel.DropDownWidth, Ui.S(420));
                Screen screen = Screen.FromControl(this);
                int comboRight = cboModel.PointToScreen(new Point(cboModel.Width, 0)).X;
                int x = comboRight - width;
                if (x + width > screen.WorkingArea.Right) x = screen.WorkingArea.Right - width;
                if (x < screen.WorkingArea.Left) x = screen.WorkingArea.Left;
                SetWindowPos(info.hwndList, IntPtr.Zero, x, r.Top, width, r.Bottom - r.Top, 0x0014);
            }
            catch { }
        }

        private AkButton MakeHeaderButton(string text, int width)
        {
            AkButton b = new AkButton();
            b.Kind = AkButtonKind.Ghost;
            b.Cut = 3;
            b.Text = text;
            b.Width = width;
            b.Height = Ui.S(24);
            b.BackColor = HeaderBg;
            b.ForeColor = TextMuted;
            b.Font = Ui.Font("Microsoft YaHei UI", 7.8F, FontStyle.Bold);
            b.Cursor = Cursors.Hand;
            b.TabStop = true;
            b.TabIndex = 10;
            return b;
        }

        private AkButton MakeButton(string text, Color bg, Color fg, int width, int height, bool primary)
        {
            AkButton b = new AkButton();
            if (bg == Green) b.Kind = AkButtonKind.Success;
            else if (bg == Red) b.Kind = AkButtonKind.Danger;
            else if (primary && bg == Accent) b.Kind = AkButtonKind.Primary;
            else b.Kind = AkButtonKind.Secondary;
            b.Cut = primary ? 7 : 5;
            b.Text = text;
            b.Width = width;
            b.Height = height;
            b.BackColor = Bg;
            b.Font = fontButton;
            b.Margin = new Padding(Ui.S(3));
            return b;
        }

        private void LayoutHeader()
        {
            if (pnlHeader == null) return;
            int w = ClientSize.Width;
            btnClose.Location = new Point(w - Ui.S(30), Ui.S(8));
            btnMode.Location = new Point(w - Ui.S(58), Ui.S(8));
            if (expanded)
            {
                btnSettings.Visible = true;
                btnLock.Visible = true;
                btnSettings.Location = new Point(w - Ui.S(88), Ui.S(8));
                btnResident.Location = new Point(w - Ui.S(132), Ui.S(8));
                btnLock.Location = new Point(w - Ui.S(176), Ui.S(8));
                lblTitle.Location = new Point(Ui.S(32), Ui.S(9));
                lblTitle.Size = new Size(Math.Max(Ui.S(40), w - Ui.S(212)), Ui.S(24));
                lblTitle.Font = fontTitle;
            }
            else
            {
                // 收起态只保留常驻 / 展开 / 关闭，给标题和运行进度让出空间；
                // 锁定与毛玻璃设置在点开悬浮窗后即可操作。
                btnLock.Visible = false;
                btnSettings.Visible = false;
                btnResident.Location = new Point(w - Ui.S(106), Ui.S(8));
                lblTitle.Location = new Point(Ui.S(28), Ui.S(9));
                lblTitle.Size = new Size(Math.Max(Ui.S(60), w - Ui.S(136)), Ui.S(24));
                lblTitle.Font = fontBold;
            }
        }

        private void LayoutAll()
        {
            LayoutHeader();
            int w = ClientSize.Width;
            int h = ClientSize.Height;
            pnlBody.Location = new Point(0, Ui.S(40));
            pnlBody.Size = new Size(w, Math.Max(0, h - Ui.S(40)));
            cboSession.Location = new Point(Ui.S(12), Ui.S(8));
            cboSession.Size = new Size(Math.Max(Ui.S(120), w - Ui.S(24)), Ui.S(26));
            cboSession.DropDownWidth = cboSession.Width;
            lblModel.Location = new Point(Ui.S(12), Ui.S(43));
            lblModel.Size = new Size(Ui.S(46), Ui.S(20));
            cboModel.Location = new Point(Ui.S(60), Ui.S(39));
            cboModel.Size = new Size(Math.Max(Ui.S(120), w - Ui.S(60) - Ui.S(12)), Ui.S(26));
            // Wider popup keeps full model names readable alongside the rating/price column.
            cboModel.DropDownWidth = Math.Max(cboModel.Width, Ui.S(420));
            lblModelMeta.Location = new Point(Ui.S(12), cboModel.Bottom + Ui.S(5));
            lblModelMeta.Size = new Size(Math.Max(Ui.S(120), w - Ui.S(24)), Ui.S(18));
            int inputWidth = Math.Max(Ui.S(120), w - Ui.S(24));
            int textWidth = Math.Max(Ui.S(40), inputWidth - Ui.S(96));
            if (tbInput.Width != textWidth) tbInput.Width = textWidth;
            int textLines = 1;
            if (tbInput.IsHandleCreated)
            {
                int nativeLines = SendMessage(tbInput.Handle, 0x00BA, IntPtr.Zero, IntPtr.Zero).ToInt32(); // EM_GETLINECOUNT
                if (nativeLines > 0) textLines = nativeLines;
            }
            textLines = Math.Max(1, Math.Min(4, textLines));
            int lineHeight = Math.Max(Ui.S(20), fontInput.Height + Ui.S(4));
            int textHeight = textLines == 1 ? Ui.S(24) : Ui.S(24) + (textLines - 1) * lineHeight;
            int inputHeight = textHeight + Ui.S(18);
            int footY = Math.Max(Ui.S(40), pnlBody.Height - Ui.S(20));
            int inputTop = footY - Ui.S(6) - inputHeight;
            int frameTop = (lblModelMeta.Text.Length == 0 ? cboModel.Bottom : lblModelMeta.Bottom) + Ui.S(5);
            int frameHeight = Math.Max(Ui.S(50), inputTop - Ui.S(6) - frameTop);
            chatFrame.Location = new Point(Ui.S(12), frameTop);
            chatFrame.Size = new Size(Math.Max(Ui.S(120), w - Ui.S(24)), frameHeight);
            if (progressPanel != null)
            {
                progressPanel.Location = new Point(Ui.S(12), Ui.S(9));
                progressPanel.Size = new Size(Math.Max(Ui.S(100), chatFrame.Width - Ui.S(28)), Ui.S(28));
                progressPanel.Visible = progressVisible;
            }
            if (progressVisible)
            {
                chatView.Location = new Point(Ui.S(13), Ui.S(41));
                chatView.Size = new Size(Math.Max(Ui.S(100), chatFrame.Width - Ui.S(28)), Math.Max(Ui.S(36), chatFrame.Height - Ui.S(50)));
            }
            else
            {
                chatView.Location = new Point(Ui.S(13), Ui.S(9));
                chatView.Size = new Size(Math.Max(Ui.S(100), chatFrame.Width - Ui.S(28)), Math.Max(Ui.S(36), chatFrame.Height - Ui.S(18)));
            }
            pnlInput.Location = new Point(Ui.S(12), inputTop);
            pnlInput.Size = new Size(inputWidth, inputHeight);
            tbInput.Location = new Point(Ui.S(12), Ui.S(9));
            tbInput.Size = new Size(textWidth, textHeight);
            btnSend.Location = new Point(pnlInput.Width - Ui.S(74), Ui.S(6));
            lblFoot.Location = new Point(Ui.S(14), footY);
            lblFoot.Size = new Size(Math.Max(Ui.S(100), w - Ui.S(28)), Ui.S(18));
            pnlPending.Size = new Size(w, pnlBody.Height);
            LayoutPending();
            if (pnlSettings != null)
            {
                pnlSettings.Location = new Point(0, 0);
                pnlSettings.Size = new Size(w, Math.Max(0, pnlBody.Height));
                lblSettingsTitle.Location = new Point(Ui.S(12), Ui.S(2));
                lblSettingsSub.Location = new Point(Ui.S(13), Ui.S(33));
                int sw = Math.Max(Ui.S(180), w - Ui.S(24));
                btnTabFloat.Location = new Point(w - Ui.S(12) - Ui.S(188), Ui.S(10));
                btnTabShot.Location = new Point(w - Ui.S(12) - Ui.S(92), Ui.S(10));
                pnlSnapCard.Location = new Point(Ui.S(12), Ui.S(50));
                pnlSnapCard.Size = new Size(sw, Ui.S(94));
                swSnap.Location = new Point(sw - Ui.S(12) - Ui.S(66), Ui.S(8));
                lblSnapTitle.Location = new Point(Ui.S(14), Ui.S(8));
                lblSnapTitle.Size = new Size(Math.Max(Ui.S(80), sw - Ui.S(14) - Ui.S(78)), Ui.S(24));
                lblSnapDesc.Location = new Point(Ui.S(14), Ui.S(34));
                lblSnapDesc.Size = new Size(Math.Max(Ui.S(120), sw - Ui.S(28)), Ui.S(54));
                pnlOpacityCard.Location = new Point(Ui.S(12), Ui.S(148));
                pnlOpacityCard.Size = new Size(sw, Ui.S(112));
                lblOpacityTitle.Location = new Point(Ui.S(14), Ui.S(5));
                lblOpacityTitle.Size = new Size(Math.Max(Ui.S(80), sw - Ui.S(14) - Ui.S(110)), Ui.S(22));
                lblOpacityValue.Location = new Point(Math.Max(Ui.S(100), sw - Ui.S(14) - Ui.S(92)), Ui.S(5));
                lblOpacityValue.Size = new Size(Ui.S(92), Ui.S(22));
                sliderOpacity.Location = new Point(Ui.S(12), Ui.S(25));
                sliderOpacity.Size = new Size(Math.Max(Ui.S(120), sw - Ui.S(24)), Ui.S(24));
                lblOpacityDesc.Location = new Point(Ui.S(14), Ui.S(90));
                lblOpacityDesc.Size = new Size(Math.Max(Ui.S(120), sw - Ui.S(28)), Ui.S(18));
                lblGlassLabel.Location = new Point(Ui.S(14), Ui.S(48));
                lblGlassLabel.Size = new Size(Math.Max(Ui.S(80), sw - Ui.S(14) - Ui.S(110)), Ui.S(18));
                lblGlassValue.Location = new Point(Math.Max(Ui.S(100), sw - Ui.S(14) - Ui.S(92)), Ui.S(48));
                lblGlassValue.Size = new Size(Ui.S(92), Ui.S(18));
                sliderGlass.Location = new Point(Ui.S(12), Ui.S(65));
                sliderGlass.Size = new Size(Math.Max(Ui.S(120), sw - Ui.S(24)), Ui.S(24));
                pnlReportIntervalCard.Location = new Point(Ui.S(12), Ui.S(264));
                pnlReportIntervalCard.Size = new Size(sw, Ui.S(84));
                lblReportIntervalTitle.Location = new Point(Ui.S(14), Ui.S(6));
                lblReportIntervalTitle.Size = new Size(Math.Max(Ui.S(80), sw - Ui.S(14) - Ui.S(110)), Ui.S(22));
                lblReportIntervalValue.Location = new Point(Math.Max(Ui.S(100), sw - Ui.S(14) - Ui.S(92)), Ui.S(6));
                lblReportIntervalValue.Size = new Size(Ui.S(92), Ui.S(22));
                sliderReportInterval.Location = new Point(Ui.S(12), Ui.S(27));
                sliderReportInterval.Size = new Size(Math.Max(Ui.S(120), sw - Ui.S(24)), Ui.S(24));
                lblReportIntervalDesc.Location = new Point(Ui.S(14), Ui.S(54));
                lblReportIntervalDesc.Size = new Size(Math.Max(Ui.S(120), sw - Ui.S(28)), Ui.S(22));
                pnlBgCard.Location = new Point(Ui.S(12), Ui.S(352));
                pnlBgCard.Size = new Size(sw, Ui.S(116));
                lblBgTitle.Location = new Point(Ui.S(14), Ui.S(6));
                lblBgTitle.Size = new Size(Math.Max(Ui.S(80), sw - Ui.S(28)), Ui.S(24));
                lblBgStatus.Location = new Point(Ui.S(102), Ui.S(30));
                lblBgStatus.Size = new Size(Math.Max(Ui.S(80), sw - Ui.S(102) - Ui.S(14)), Ui.S(20));
                lblBgDesc.Location = new Point(Ui.S(102), Ui.S(52));
                lblBgDesc.Size = new Size(Math.Max(Ui.S(80), sw - Ui.S(102) - Ui.S(14)), Ui.S(18));
                int half = Math.Max(Ui.S(70), (sw - Ui.S(28) - Ui.S(8)) / 2);
                btnBgUpload.Location = new Point(Ui.S(14), Ui.S(80));
                btnBgUpload.Size = new Size(half, Ui.S(28));
                btnBgReset.Location = new Point(Ui.S(14) + half + Ui.S(8), Ui.S(80));
                btnBgReset.Size = new Size(Math.Max(Ui.S(70), sw - Ui.S(14) - (Ui.S(14) + half + Ui.S(8))), Ui.S(28));
                lblSettingsHint.Location = new Point(Ui.S(14), Ui.S(270));
                lblSettingsHint.Size = new Size(Math.Max(Ui.S(120), w - Ui.S(28)), Ui.S(84));
                btnSettingsDone.Location = new Point(Ui.S(12), Math.Max(Ui.S(384), pnlBody.Height - Ui.S(46)));
                btnSettingsDone.Size = new Size(Math.Max(Ui.S(120), w - Ui.S(24)), Ui.S(34));
            }
            if (pnlReport != null)
            {
                pnlReport.Location = new Point(0, 0);
                pnlReport.Size = new Size(w, Math.Max(0, pnlBody.Height));
                int rw = Math.Max(Ui.S(180), w - Ui.S(24));
                btnReportRefresh.Location = new Point(w - Ui.S(12) - Ui.S(54) - Ui.S(8) - Ui.S(100), Ui.S(10));
                btnReportRefresh.Size = new Size(Ui.S(100), Ui.S(28));
                btnReportClose.Location = new Point(w - Ui.S(12) - Ui.S(54), Ui.S(10));
                btnReportClose.Size = new Size(Ui.S(54), Ui.S(28));
                pnlReportSummary.Location = new Point(Ui.S(12), Ui.S(52));
                pnlReportSummary.Size = new Size(rw, Ui.S(156));
                lblReportModel.Location = new Point(Ui.S(14), Ui.S(9));
                lblReportModel.Size = new Size(Math.Max(Ui.S(80), rw - Ui.S(14) - Ui.S(14) - Ui.S(102)), Ui.S(18));
                lblReportHealth.Location = new Point(Math.Max(Ui.S(110), rw - Ui.S(14) - Ui.S(102)), Ui.S(9));
                lblReportHealth.Size = new Size(Ui.S(102), Ui.S(18));
                lblReportTitle.Location = new Point(Ui.S(14), Ui.S(29));
                lblReportTitle.Size = new Size(Math.Max(Ui.S(120), rw - Ui.S(28)), Ui.S(24));
                lblReportDetail.Location = new Point(Ui.S(14), Ui.S(56));
                lblReportDetail.Size = new Size(Math.Max(Ui.S(120), rw - Ui.S(28)), Ui.S(42));
                lblReportNote.Location = new Point(Ui.S(14), Ui.S(100));
                lblReportNote.Size = new Size(Math.Max(Ui.S(120), rw - Ui.S(28)), Ui.S(46));
                reportTimeline.Location = new Point(Ui.S(12), Ui.S(214));
                reportTimeline.Size = new Size(rw, Math.Max(Ui.S(80), pnlBody.Height - Ui.S(214) - Ui.S(10)));
            }
        }

        private void UpdateResidentButton()
        {
            btnResident.Text = "常驻";
            btnResident.Active = resident;
        }

        private void UpdateLockButton()
        {
            if (btnLock == null) return;
            btnLock.Active = positionLocked;
            btnLock.AccessibleName = positionLocked ? "取消锁定位置" : "锁定窗口位置";
        }

        private void UpdateSettingsUi()
        {
            if (swSnap != null) swSnap.Checked = settingsForShot ? shotSnap : snapEnabled;
            if (btnTabShot != null)
            {
                btnTabFloat.Active = !settingsForShot;
                btnTabShot.Active = settingsForShot;
                pnlBgCard.Visible = !settingsForShot;
                pnlReportIntervalCard.Visible = !settingsForShot;
                lblSettingsHint.Visible = settingsForShot;
                lblSettingsHint.Text = settingsForShot ? "截图页背景跟随悬浮窗的背景图；未设置背景图时，毛玻璃磨砂的是卡片身后的屏幕画面。" : string.Empty;
                lblSettingsSub.Text = settingsForShot ? "截图页偏好" : "悬浮窗偏好";
                lblSnapDesc.Text = settingsForShot ? "拖动截图页标题栏靠近屏幕边缘时自动吸附；关闭后可自由停放。" : "拖动悬浮窗靠近屏幕边缘时自动吸附；关闭后可自由停放。";
                lblOpacityTitle.Text = settingsForShot ? "截图页透明度" : "窗口透明度";
            }
            UpdateOpacityUi();
            UpdateReportIntervalUi();
            if (btnSettings != null)
            {
                bool open = pnlSettings != null && pnlSettings.Visible;
                btnSettings.Active = open;
                btnSettings.AccessibleName = open ? "关闭设置" : "打开设置";
            }
        }

        private static int ClampOpacity(int value)
        {
            return Math.Max(MinWindowOpacity, Math.Min(MaxWindowOpacity, value));
        }

        private static int ClampGlassStrength(int value)
        {
            return Math.Max(0, Math.Min(100, value));
        }

        private static int ClampReportInterval(int value)
        {
            int minutes = (int)Math.Floor(value / 60.0 + 0.5);
            minutes = Math.Max(MinReportIntervalMinutes, Math.Min(MaxReportIntervalMinutes, minutes));
            return minutes * 60;
        }

        private static string FormatReportInterval(int seconds)
        {
            return ClampReportInterval(seconds) / 60 + " 分钟";
        }

        private void UpdateReportIntervalUi()
        {
            reportIntervalSeconds = ClampReportInterval(reportIntervalSeconds);
            if (sliderReportInterval != null)
            {
                syncingReportInterval = true;
                try
                {
                    sliderReportInterval.Value = reportIntervalSeconds / 60;
                    sliderReportInterval.AccessibleDescription = "当前每 " + FormatReportInterval(reportIntervalSeconds) + "自动汇报一次，范围 " + MinReportIntervalMinutes + " 到 " + MaxReportIntervalMinutes + " 分钟";
                }
                finally { syncingReportInterval = false; }
            }
            if (lblReportIntervalValue != null) lblReportIntervalValue.Text = FormatReportInterval(reportIntervalSeconds);
        }

        private void ApplyOpacity()
        {
            opacityPercent = ClampOpacity(opacityPercent);
            double target = opacityPercent / 100.0;
            try
            {
                if (Math.Abs(Opacity - target) > 0.0005) Opacity = target;
            }
            catch { }
            if (chatView != null)
            {
                chatView.SetBackgroundFrost(glassStrength);
            }
        }

        private void UpdateOpacityUi()
        {
            int transparency = 100 - ClampOpacity(settingsForShot ? shotOpacity : opacityPercent);
            int frostShown = settingsForShot ? shotGlass : glassStrength;
            if (sliderOpacity != null)
            {
                syncingOpacity = true;
                try
                {
                    sliderOpacity.Maximum = 100 - MinWindowOpacity;
                    int next = Math.Max(sliderOpacity.Minimum, Math.Min(sliderOpacity.Maximum, transparency));
                    if (sliderOpacity.Value != next) sliderOpacity.Value = next;
                    sliderOpacity.AccessibleDescription = "当前透明度 " + transparency + "%，数值越大越通透";
                }
                finally { syncingOpacity = false; }
            }
            if (lblOpacityValue != null)
            {
                lblOpacityValue.Text = transparency + "%";
                lblOpacityValue.ForeColor = transparency > 0 ? AccentLight : TextMuted;
            }
            if (sliderGlass != null)
            {
                syncingGlass = true;
                try
                {
                    int next = ClampGlassStrength(frostShown);
                    if (sliderGlass.Value != next) sliderGlass.Value = next;
                    sliderGlass.AccessibleDescription = next > 0
                        ? "当前毛玻璃强度 " + next + "%，数值越大背景越模糊"
                        : "毛玻璃已关闭";
                }
                finally { syncingGlass = false; }
            }
            if (lblGlassValue != null)
            {
                lblGlassValue.Text = frostShown > 0 ? frostShown + "%" : "关";
                lblGlassValue.ForeColor = frostShown > 0 ? AccentLight : TextMuted;
            }
        }

        private void SetSettingsOpen(bool open)
        {
            if (pnlSettings == null) return;
            if (open && ((!expanded) || currentPendingId != null || !pnlChat.Visible)) open = false;
            if (open && reportOpen)
            {
                reportOpen = false;
                if (pnlReport != null) pnlReport.Visible = false;
            }
            bool changed = pnlSettings.Visible != open;
            pnlSettings.Visible = open;
            if (open)
            {
                pnlSettings.BringToFront();
                pnlSettings.Invalidate(true);
            }
            UpdateSettingsUi();
            if (!open && expanded && Visible && pnlChat.Visible)
            {
                try
                {
                    BeginInvoke(new MethodInvoker(delegate
                    {
                        if (Visible && expanded && pnlChat.Visible && (pnlSettings == null || !pnlSettings.Visible) && tbInput.CanFocus) tbInput.Focus();
                    }));
                }
                catch (ObjectDisposedException) { }
                catch (InvalidOperationException) { }
            }
            else if (open && changed && swSnap != null && swSnap.CanFocus)
            {
                try { swSnap.Focus(); } catch { }
            }
        }

        private void SetReportOpen(bool open)
        {
            if (pnlReport == null) return;
            if (open && ((!expanded) || currentPendingId != null || !pnlChat.Visible)) open = false;
            if (open && pnlSettings != null && pnlSettings.Visible) SetSettingsOpen(false);
            bool changed = reportOpen != open;
            reportOpen = open;
            pnlReport.Visible = open;
            if (open)
            {
                pnlReport.BringToFront();
                reportTimeline.ResetScroll();
                if (lastProgressReport != null) ApplyProgressReport(lastProgressReport);
                else ResetProgressReportUi();
                pnlReport.Invalidate(true);
            }
            else if (changed && expanded && Visible && pnlChat.Visible)
            {
                try
                {
                    BeginInvoke(new MethodInvoker(delegate
                    {
                        if (Visible && expanded && pnlChat.Visible && (pnlReport == null || !pnlReport.Visible) && tbInput.CanFocus) tbInput.Focus();
                    }));
                }
                catch (ObjectDisposedException) { }
                catch (InvalidOperationException) { }
            }
        }

        private static Color ReportHealthColor(string health)
        {
            switch (health)
            {
                case "ok": return Color.FromArgb(70, 196, 124);
                case "slow": return Color.FromArgb(238, 162, 46);
                case "stalled":
                case "ended": return Color.FromArgb(232, 86, 76);
                case "done": return Color.FromArgb(46, 160, 255);
                case "active": return Color.FromArgb(70, 196, 124);
                default: return TextMuted;
            }
        }

        private void ResetProgressReportUi()
        {
            if (lblReportModel == null) return;
            lblReportModel.Text = "当前模型 · 未选择";
            lblReportHealth.Text = "● 等待任务";
            lblReportHealth.ForeColor = TextMuted;
            lblReportTitle.Text = "暂无进展汇报";
            lblReportDetail.Text = "任务开始后，这里会显示当前模型的运行阶段与最近一次进展。";
            lblReportNote.Text = "点进度条可随时打开本页；汇报会自动记录。";
            lblReportNote.ForeColor = TextMuted;
            if (reportTimeline != null) reportTimeline.SetReport(null);
        }

        private void ApplyProgressReport(Dictionary<string, object> report)
        {
            lastProgressReport = report;
            if (lblReportModel == null) return;
            if (report == null) { ResetProgressReportUi(); return; }
            bool active = JsonHelp.Bool(report, "active", false);
            string health = JsonHelp.Str(report, "health", "idle");
            string healthText = JsonHelp.Str(report, "healthText", "等待任务");
            string model = JsonHelp.Str(report, "modelLabel", string.Empty);
            string title = JsonHelp.Str(report, "title", "暂无进展汇报");
            string detail = JsonHelp.Str(report, "detail", string.Empty);
            string note = JsonHelp.Str(report, "note", string.Empty);
            int interval = ClampReportInterval(JsonHelp.Int(report, "intervalSeconds", reportIntervalSeconds));

            lblReportModel.Text = model.Length > 0 ? model : "当前模型 · 未选择";
            lblReportHealth.Text = "● " + (healthText.Length > 0 ? healthText : "等待任务");
            lblReportHealth.ForeColor = ReportHealthColor(health);
            lblReportTitle.Text = title.Length > 0 ? title : "暂无进展汇报";
            if (detail.Length == 0)
            {
                detail = active ? "任务运行中，正在等待模型输出。" : "暂无进行中的任务。任务开始后会自动记录汇报。";
            }
            lblReportDetail.Text = detail;

            if (DateTime.UtcNow < reportNoticeUntil && reportNotice.Length > 0)
            {
                lblReportNote.Text = reportNotice;
                lblReportNote.ForeColor = Amber;
            }
            else if (note.Length > 0)
            {
                bool hasIntervalText = note.Contains("自动汇报") || note.Contains("汇报间隔");
                lblReportNote.Text = note + (hasIntervalText ? string.Empty : " · 每 " + FormatReportInterval(interval) + "自动汇报");
                lblReportNote.ForeColor = active ? TextMuted : Color.FromArgb(232, 86, 76);
            }
            else if (!active)
            {
                lblReportNote.Text = "本轮已结束 · 点“立即汇报”可重新生成当前快照";
                lblReportNote.ForeColor = TextMuted;
            }
            else
            {
                lblReportNote.Text = "每 " + FormatReportInterval(interval) + "自动汇报一次";
                lblReportNote.ForeColor = TextMuted;
            }
            reportTimeline.SetReport(JsonHelp.List(report, "items"));
            pnlReportSummary.Invalidate(true);
        }

        private async Task RefreshReportNow()
        {
            if (bridge == null || btnReportRefresh == null || !btnReportRefresh.Enabled) return;
            btnReportRefresh.Enabled = false;
            try
            {
                Dictionary<string, object> res = await bridge.PostJsonAsync("/progress-report", new Dictionary<string, object>());
                if (res == null || !res.ContainsKey("ok") || !Convert.ToBoolean(res["ok"]))
                {
                    reportNotice = "立即汇报失败：宿主没有返回记录";
                    reportNoticeUntil = DateTime.UtcNow.AddSeconds(4);
                }
                else
                {
                    reportNotice = "已生成一次手动汇报";
                    reportNoticeUntil = DateTime.UtcNow.AddSeconds(4);
                    SetFootOverride("已生成一次手动进展汇报", false, 2.0);
                }
            }
            catch (Exception ex)
            {
                reportNotice = "立即汇报失败：" + ex.Message;
                reportNoticeUntil = DateTime.UtcNow.AddSeconds(4);
                SetFootOverride("立即汇报失败", true, 3.0);
            }
            finally
            {
                btnReportRefresh.Enabled = true;
                if (reportOpen && lastProgressReport != null) ApplyProgressReport(lastProgressReport);
            }
        }

        private Icon LoadSettings()
        {
            Icon icon = MakeAppIcon();
            try
            {
                if (File.Exists(settingsPath))
                {
                    Dictionary<string, object> data = serializer.DeserializeObject(File.ReadAllText(settingsPath, Encoding.UTF8)) as Dictionary<string, object>;
                    if (data != null)
                    {
                        resident = JsonHelp.Bool(data, "resident", true);
                        positionLocked = JsonHelp.Bool(data, "locked", false);
                        snapEnabled = JsonHelp.Bool(data, "snapEnabled", true);
                        opacityPercent = ClampOpacity(JsonHelp.Int(data, "opacity", DefaultWindowOpacity));
                        if (data.ContainsKey("glassStrength"))
                        {
                            glassStrength = ClampGlassStrength(JsonHelp.Int(data, "glassStrength", DefaultGlassStrength));
                        }
                        else
                        {
                            glassStrength = JsonHelp.Bool(data, "glass", true) ? DefaultGlassStrength : 0;
                        }
                        ReadShotSettings(data);
                        int savedInterval = data.ContainsKey("reportInterval")
                            ? JsonHelp.Int(data, "reportInterval", DefaultReportIntervalSeconds)
                            : JsonHelp.Int(data, "reportIntervalSeconds", DefaultReportIntervalSeconds);
                        reportIntervalSeconds = ClampReportInterval(savedInterval);
                        backgroundImagePath = JsonHelp.Str(data, "backgroundImage", string.Empty);
                        savedX = JsonHelp.Int(data, "x", -1);
                        savedY = JsonHelp.Int(data, "y", -1);
                        if (positionLocked && savedX > -100000 && savedY > -100000)
                        {
                            lockedAnchorX = savedX;
                            lockedAnchorY = savedY;
                        }
                    }
                }
            }
            catch { }
            return icon;
        }

        private bool ReadShotSettings(Dictionary<string, object> data)
        {
            int opacity = ClampOpacity(JsonHelp.Int(data, "shotOpacity", shotOpacity));
            int glass = ClampGlassStrength(JsonHelp.Int(data, "shotGlass", shotGlass));
            bool snap = JsonHelp.Bool(data, "shotSnap", shotSnap);
            if (opacity == shotOpacity && glass == shotGlass && snap == shotSnap) return false;
            shotOpacity = opacity;
            shotGlass = glass;
            shotSnap = snap;
            return true;
        }

        private void LoadStateSettings()
        {
            // LoadSettings 已在构造中读取 resident/locked/snapEnabled/x/y；这里同步按钮与开关显示。
            UpdateResidentButton();
            UpdateLockButton();
            ApplyOpacity();
            UpdateSettingsUi();
            SetBackgroundPath(backgroundImagePath);
        }

        private void SetBackgroundPath(string pathValue)
        {
            string normalized = pathValue ?? string.Empty;
            Image loaded = null;
            if (normalized.Length > 0 && File.Exists(normalized))
            {
                try
                {
                    using (FileStream fs = new FileStream(normalized, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (Image src = Image.FromStream(fs))
                    {
                        loaded = new Bitmap(src);
                    }
                }
                catch { loaded = null; }
            }
            backgroundImagePath = normalized;
            if (chatView != null) chatView.SetBackgroundImage(loaded);
            if (thumbBg != null)
            {
                thumbBg.PreviewImage = loaded;
                thumbBg.Invalidate();
            }
            if (backgroundBitmap != null)
            {
                try { backgroundBitmap.Dispose(); } catch { }
            }
            backgroundBitmap = loaded;
            UpdateBackgroundUi();
        }

        private void UpdateBackgroundUi()
        {
            bool custom = backgroundImagePath.Length > 0;
            bool active = custom && backgroundBitmap != null;
            if (lblBgStatus != null)
            {
                lblBgStatus.Text = active ? "当前：自定义背景" : (custom ? "当前：图片不可用（默认）" : "当前：默认深色背景");
                lblBgStatus.ForeColor = active ? AkTokens.Info : TextMain;
            }
            if (btnBgReset != null) btnBgReset.Enabled = custom;
        }

        private async Task ChooseBackgroundAsync()
        {
            string selected = null;
            if (lblBgStatus != null) lblBgStatus.Text = "正在打开图片选择器…";
            SetFootOverride("请选择图片…", false, 2.0);
            try
            {
                using (OpenFileDialog dlg = new OpenFileDialog())
                {
                    dlg.Title = "选择悬浮窗背景图片";
                    dlg.Filter = "图片文件 (*.png;*.jpg;*.jpeg;*.bmp;*.gif)|*.png;*.jpg;*.jpeg;*.bmp;*.gif|所有文件 (*.*)|*.*";
                    dlg.CheckFileExists = true;
                    dlg.Multiselect = false;
                    if (dlg.ShowDialog(this) == DialogResult.OK) selected = dlg.FileName;
                }
            }
            catch (Exception ex)
            {
                if (lblBgStatus != null) lblBgStatus.Text = "打开失败：" + ex.Message;
                SetFootOverride("打开图片选择器失败：" + ex.Message, true, 5.0);
                return;
            }
            if (string.IsNullOrEmpty(selected) || IsDisposed || Disposing) return;
            if (btnBgUpload != null) btnBgUpload.Enabled = false;
            SetFootOverride("正在设置背景…", false, 2.0);
            try
            {
                Dictionary<string, object> res = await bridge.PostJsonAsync("/background", MakeDict("path", selected));
                if (IsDisposed || Disposing) return;
                if (res != null && JsonHelp.Bool(res, "ok", false))
                {
                    SetBackgroundPath(JsonHelp.Str(res, "backgroundImage"));
                    SetFootOverride("已更换聊天背景", false, 2.5);
                }
                else
                {
                    string err = res != null ? JsonHelp.Str(res, "error", "图片无法使用") : "无法连接 DSH";
                    SetFootOverride("背景设置失败：" + err, true, 5.0);
                }
            }
            catch (Exception ex)
            {
                Log("ChooseBackground error: " + ex);
                SetFootOverride("背景设置失败：" + ex.Message, true, 5.0);
            }
            finally
            {
                if (btnBgUpload != null && !IsDisposed && !Disposing) btnBgUpload.Enabled = true;
            }
        }

        private async Task ResetBackgroundAsync()
        {
            if (btnBgReset != null) btnBgReset.Enabled = false;
            SetFootOverride("正在恢复默认背景…", false, 2.0);
            try
            {
                Dictionary<string, object> res = await bridge.PostJsonAsync("/background", MakeDict("clear", true));
                if (IsDisposed || Disposing) return;
                if (res != null && JsonHelp.Bool(res, "ok", false))
                {
                    SetBackgroundPath(string.Empty);
                    SetFootOverride("已恢复默认背景", false, 2.5);
                }
                else
                {
                    string err = res != null ? JsonHelp.Str(res, "error", "无法恢复默认背景") : "无法连接 DSH";
                    SetFootOverride("恢复默认背景失败：" + err, true, 5.0);
                }
            }
            catch (Exception ex)
            {
                Log("ResetBackground error: " + ex);
                SetFootOverride("恢复默认背景失败：" + ex.Message, true, 5.0);
            }
            finally
            {
                if (!IsDisposed && !Disposing) UpdateBackgroundUi();
            }
        }

        private void SaveSettings()
        {
            SaveSettingsInternal(false);
        }

        private void SaveSettingsBlocking()
        {
            SaveSettingsInternal(true);
        }

        private void SaveSettingsInternal(bool waitForHost)
        {
            if (IsDisposed || forceExit) return;
            Dictionary<string, object> data = new Dictionary<string, object>();
            // 保存布局锚点而不是当前临时坐标：展开时为贴屏夹紧的位置不能覆盖用户停放的位置。
            Point persist = toggleAnchorValid ? toggleAnchor.Location : new Point(Left, Top);
            if (positionLocked && lockedAnchorX != int.MinValue) persist = new Point(lockedAnchorX, lockedAnchorY);
            data["x"] = persist.X;
            data["y"] = persist.Y;
            data["resident"] = resident;
            data["locked"] = positionLocked;
            data["snapEnabled"] = snapEnabled;
            data["opacity"] = opacityPercent;
            data["glassStrength"] = glassStrength;
            data["glass"] = glassStrength > 0;
            data["shotOpacity"] = shotOpacity;
            data["shotGlass"] = shotGlass;
            data["shotSnap"] = shotSnap;
            data["reportInterval"] = reportIntervalSeconds;
            data["backgroundImage"] = backgroundImagePath;
            try
            {
                string json = serializer.Serialize(data);
                Directory.CreateDirectory(Path.GetDirectoryName(settingsPath));
                File.WriteAllText(settingsPath, json, new UTF8Encoding(false));
            }
            catch { }
            // 实际运行中悬浮窗可能无法写 LocalAppData（沙箱权限），统一通过本地桥由 Host 持久化。
            try
            {
                if (waitForHost) bridge.PostJsonBlocking("/settings", data);
                else { Task<Dictionary<string, object>> ignored = bridge.PostJsonAsync("/settings", data); }
            }
            catch { }
        }

        private static Icon MakeAppIcon()
        {
            try
            {
                using (Bitmap bmp = new Bitmap(32, 32))
                {
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        using (GraphicsPath path = AkGeometry.Notch(new Rectangle(1, 1, 30, 30), 0, 0, 8))
                        using (SolidBrush brush = new SolidBrush(Color.FromArgb(8, 13, 21))) g.FillPath(brush, path);
                        using (SolidBrush strip = new SolidBrush(Orange)) g.FillRectangle(strip, 1, 1, 4, 27);
                        using (Font font = new Font("Consolas", 22F, FontStyle.Bold, GraphicsUnit.Pixel))
                        using (SolidBrush yellow = new SolidBrush(Accent))
                        {
                            StringFormat sf = new StringFormat();
                            sf.Alignment = StringAlignment.Center;
                            sf.LineAlignment = StringAlignment.Center;
                            g.DrawString("D", font, yellow, new RectangleF(4, -1, 26, 31), sf);
                        }
                    }
                    return Icon.FromHandle(bmp.GetHicon());
                }
            }
            catch { return SystemIcons.Application; }
        }

        private void SetupTray()
        {
            tray = new NotifyIcon();
            tray.Icon = Icon ?? SystemIcons.Application;
            tray.Text = AppTitle;
            tray.Visible = true;
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Renderer = new ToolStripProfessionalRenderer(new AkMenuColors());
            menu.ShowImageMargin = false;
            menu.BackColor = AkTokens.Raised;
            menu.ForeColor = AkTokens.Text;
            menu.Items.Add("打开悬浮窗", null, delegate { ShowFromTray(true); });
            menu.Items.Add("收起为细条", null, delegate { ShowFromTray(false); SetExpanded(false); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出悬浮窗", null, delegate { QuitFromTray(); });
            tray.ContextMenuStrip = menu;
            tray.DoubleClick += delegate { ShowFromTray(true); };
        }

        private void OnLoadWindow()
        {
            Log("OnLoadWindow startOpen=" + startOpen + " resident=" + resident);
            loadingPosition = true;
            if (savedX >= -100000 && savedY >= -100000 && savedX > -100000 && savedY > -100000 && IsPositionVisible(savedX, savedY))
            {
                Location = new Point(savedX, savedY);
            }
            else
            {
                PositionDefault(false);
            }
            loadingPosition = false;
            CaptureToggleAnchor();
            if (startOpen)
            {
                ShowFromTray(true);
            }
            else
            {
                Hide();
                // 首次 Show 过程中 WinForms 可能在 Load 之后重新把窗体显示出来；
                // 用 BeginInvoke 在消息循环启动后再隐藏一次，保证后台常驻启动时不弹窗。
                BeginInvoke((Action)delegate { if (!startOpen && currentPendingId == null) Hide(); });
            }
            pollTimer.Start();
            Log("OnLoadWindow done visible=" + Visible + " bounds=" + Bounds);
        }

        private bool IsPositionVisible(int x, int y)
        {
            if (x == -1 && y == -1) return false;
            Rectangle test = new Rectangle(x, y, Ui.S(120), Ui.S(40));
            foreach (Screen screen in Screen.AllScreens)
            {
                if (screen.WorkingArea.IntersectsWith(test)) return true;
            }
            return false;
        }

        private void CaptureToggleAnchor()
        {
            if (Width <= 0 || Height <= 0) return;
            Rectangle bounds = Bounds;
            toggleAnchor = bounds;
            toggleAnchorValid = true;
            Rectangle wa = Screen.FromRectangle(bounds).WorkingArea;
            anchorWorkArea = wa;
            anchorSnapLeft = Math.Abs(bounds.Left - wa.Left) <= 1;
            anchorSnapRight = !anchorSnapLeft && Math.Abs(bounds.Right - wa.Right) <= 1;
            anchorSnapTop = Math.Abs(bounds.Top - wa.Top) <= 1;
            anchorSnapBottom = !anchorSnapTop && Math.Abs(bounds.Bottom - wa.Bottom) <= 1;
        }

        private void PositionDefault(bool expandedMode)
        {
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            int w = expandedMode ? Ui.S(360) : Ui.S(300);
            int h = expandedMode ? Ui.S(562) : Ui.S(52);
            Location = new Point(wa.Right - w - Ui.S(24), wa.Bottom - h - Ui.S(24));
        }

        private void ClampToScreen()
        {
            Rectangle bounds = new Rectangle(Location.X, Location.Y, Width, Height);
            Screen screen = Screen.FromRectangle(bounds);
            Rectangle wa = screen.WorkingArea;
            int x = Location.X;
            int y = Location.Y;
            // 已贴边的窗口在展开/收起时保持齐边，其余情况仍保留 8px 安全边距。
            if (x + Width > wa.Right - Ui.S(8)) x = Math.Abs((x + Width) - wa.Right) <= 1 ? wa.Right - Width : wa.Right - Width - Ui.S(8);
            if (y + Height > wa.Bottom - Ui.S(8)) y = Math.Abs((y + Height) - wa.Bottom) <= 1 ? wa.Bottom - Height : wa.Bottom - Height - Ui.S(8);
            if (x < wa.Left + Ui.S(8)) x = Math.Abs(x - wa.Left) <= 1 ? wa.Left : wa.Left + Ui.S(8);
            if (y < wa.Top + Ui.S(8)) y = Math.Abs(y - wa.Top) <= 1 ? wa.Top : wa.Top + Ui.S(8);
            if (x != Location.X || y != Location.Y)
            {
                bool old = loadingPosition;
                loadingPosition = true;
                Location = new Point(x, y);
                loadingPosition = old;
            }
        }

        private static Rectangle SnapToWorkArea(Rectangle rect)
        {
            Rectangle wa = Screen.FromRectangle(rect).WorkingArea;
            int x = rect.X;
            int y = rect.Y;
            if (rect.Width <= wa.Width)
            {
                int left = Math.Abs(rect.Left - wa.Left);
                int right = Math.Abs(wa.Right - rect.Right);
                if (left <= EdgeSnapDistance && left <= right) x = wa.Left;
                else if (right <= EdgeSnapDistance) x = wa.Right - rect.Width;
            }
            if (rect.Height <= wa.Height)
            {
                int top = Math.Abs(rect.Top - wa.Top);
                int bottom = Math.Abs(wa.Bottom - rect.Bottom);
                if (top <= EdgeSnapDistance && top <= bottom) y = wa.Top;
                else if (bottom <= EdgeSnapDistance) y = wa.Bottom - rect.Height;
            }
            return new Rectangle(x, y, rect.Width, rect.Height);
        }

        private void SnapWindowToEdge()
        {
            if (!Visible || WindowState != FormWindowState.Normal) return;
            Rectangle snapped = SnapToWorkArea(Bounds);
            if (snapped.Location != Location)
            {
                Location = snapped.Location;
            }
            CaptureToggleAnchor();
            if (!loadingPosition)
            {
                saveTimer.Stop();
                saveTimer.Start();
            }
        }

        public void ShowFromTray(bool expandNow)
        {
            Log("ShowFromTray enter expandNow=" + expandNow + " visible=" + Visible + " expanded=" + expanded);
            try
            {
                // 必须先让窗口重新可见，再调整尺寸/布局；隐藏状态下先 SetExpanded 可能触发
                // 布局或句柄相关异常，导致 Show() 永远执行不到（关闭后无法重新打开）。
                if (!Visible)
                {
                    bool old = loadingPosition;
                    loadingPosition = true;
                    if (savedX == -1 && savedY == -1 && !IsPositionVisible(Left, Top)) PositionDefault(true);
                    Show();
                    loadingPosition = old;
                }
                SetExpanded(expandNow);
                WindowState = FormWindowState.Normal;
                TopMost = true;
                BringToFront();
                Activate();
                Log("ShowFromTray done visible=" + Visible + " expanded=" + expanded + " bounds=" + Bounds);
            }
            catch (Exception ex)
            {
                Log("ShowFromTray failed: " + ex);
                throw;
            }
        }

        private void QuitFromTray()
        {
            resident = false;
            SaveSettingsBlocking();
            forceExit = true;
            if (tray != null) tray.Visible = false;
            Close();
        }

        private void HandleCloseRequest()
        {
            if (currentPendingId != null)
            {
                // 有待处理请求时点 ×：交还 DSH 主界面处理，避免任务因小窗关闭而悬空。
                string id = currentPendingId;
                Task<Dictionary<string, object>> ignored = bridge.PostJsonAsync("/delegate", MakeDict("id", id));
            }
            if (resident)
            {
                Log("close request -> hide to tray");
                Hide();
            }
            else
            {
                Log("close request -> exit (not resident)");
                SaveSettingsBlocking();
                forceExit = true;
                if (tray != null) tray.Visible = false;
                Close();
            }
        }

        private void OnClosingInternal(object sender, FormClosingEventArgs e)
        {
            if (!forceExit)
            {
                e.Cancel = true;
                HandleCloseRequest();
                return;
            }
            try { SaveSettings(); } catch { }
            try { pollTimer.Stop(); } catch { }
            try { saveTimer.Stop(); } catch { }
            if (tray != null) { tray.Visible = false; tray.Dispose(); tray = null; }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            base.OnFormClosed(e);
            if (pollTimer != null) pollTimer.Dispose();
            if (saveTimer != null) saveTimer.Dispose();
            if (backgroundBitmap != null) { try { backgroundBitmap.Dispose(); backgroundBitmap = null; } catch { } }
        }

        private void AttachDragSurface(Control surface)
        {
            surface.MouseDown += HeaderMouseDown;
            surface.MouseMove += HeaderMouseMove;
            surface.MouseUp += HeaderMouseUp;
            surface.MouseCaptureChanged += HeaderMouseCaptureChanged;
        }

        private void BeginDragSnapState()
        {
            dragWorkArea = Screen.FromRectangle(Bounds).WorkingArea;
            dragLockLeft = Math.Abs(Bounds.Left - dragWorkArea.Left) <= 1;
            dragLockRight = Math.Abs(dragWorkArea.Right - Bounds.Right) <= 1;
            dragLockTop = Math.Abs(Bounds.Top - dragWorkArea.Top) <= 1;
            dragLockBottom = Math.Abs(dragWorkArea.Bottom - Bounds.Bottom) <= 1;
            dragReleasedLeft = false;
            dragReleasedRight = false;
            dragReleasedTop = false;
            dragReleasedBottom = false;
        }

        // 单轴吸附状态机：吸附瞬间把 raw 坐标对齐到边缘，之后向内拖动超过 EdgeReleaseDistance
        // 才脱离；脱离后继续向内离开 EdgeSnapDistance 或反向回到边缘后才重新吸附。
        private static bool ShouldSnapToEdge(int inwardDistance, ref bool locked, ref bool released)
        {
            if (locked)
            {
                if (inwardDistance > EdgeReleaseDistance)
                {
                    locked = false;
                    released = true;
                    return false;
                }
                return true;
            }
            if (released)
            {
                if (inwardDistance > EdgeSnapDistance)
                {
                    released = false;
                    return false;
                }
                // 脱离后若反向回到边缘，允许重新吸附；仍在向内区间则保持脱离。
                if (inwardDistance > 0) return false;
                released = false;
            }
            if (inwardDistance <= EdgeSnapDistance)
            {
                locked = true;
                return true;
            }
            return false;
        }

        // 单轴吸附：rawCoord 是可随鼠标自由移动的“期望坐标”；返回值是实际显示坐标，
        // adjustedRaw 是回写给下一次移动累计用的期望坐标。首次吸附时把期望坐标对齐到边缘，
        // 锁定期间只丢弃向外越界（overshoot）的累计量，保留向内拖动量用于脱离判定。
        internal static int SnapAxis(int rawCoord, int size, int areaStart, int areaEnd,
            ref bool lockNear, ref bool lockFar, ref bool releasedNear, ref bool releasedFar,
            out int adjustedRaw)
        {
            adjustedRaw = rawCoord;
            if (size > areaEnd - areaStart) return rawCoord;
            int snapped = rawCoord;
            bool wasNearLocked = lockNear;
            if (ShouldSnapToEdge(rawCoord - areaStart, ref lockNear, ref releasedNear))
            {
                if (!wasNearLocked || rawCoord < areaStart) adjustedRaw = areaStart;
                snapped = areaStart;
            }
            bool wasFarLocked = lockFar;
            if (ShouldSnapToEdge(areaEnd - (rawCoord + size), ref lockFar, ref releasedFar))
            {
                if (!wasFarLocked || rawCoord + size > areaEnd) adjustedRaw = areaEnd - size;
                snapped = areaEnd - size;
            }
            return snapped;
        }

        private Rectangle SnapDuringDrag(ref Rectangle raw)
        {
            Rectangle wa = Screen.FromRectangle(raw).WorkingArea;
            if (wa != dragWorkArea)
            {
                // 跨显示器时旧边缘的锁定状态不再适用。
                dragWorkArea = wa;
                dragLockLeft = false;
                dragLockRight = false;
                dragLockTop = false;
                dragLockBottom = false;
                dragReleasedLeft = false;
                dragReleasedRight = false;
                dragReleasedTop = false;
                dragReleasedBottom = false;
            }
            int adjustedX;
            int adjustedY;
            int x = SnapAxis(raw.X, raw.Width, wa.Left, wa.Right,
                ref dragLockLeft, ref dragLockRight, ref dragReleasedLeft, ref dragReleasedRight, out adjustedX);
            int y = SnapAxis(raw.Y, raw.Height, wa.Top, wa.Bottom,
                ref dragLockTop, ref dragLockBottom, ref dragReleasedTop, ref dragReleasedBottom, out adjustedY);
            raw = new Rectangle(adjustedX, adjustedY, raw.Width, raw.Height);
            return new Rectangle(x, y, raw.Width, raw.Height);
        }

        private void HeaderMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            if (positionLocked) return;
            dragging = true;
            dragMoved = false;
            dragCapture = sender as Control;
            dragStartCursor = Cursor.Position;
            dragStartLocation = Location;
            BeginDragSnapState();
            if (dragCapture != null) dragCapture.Capture = true;
        }

        private void HeaderMouseMove(object sender, MouseEventArgs e)
        {
            if (!dragging) return;
            if ((Control.MouseButtons & MouseButtons.Left) == 0)
            {
                EndDrag();
                return;
            }
            Point cursor = Cursor.Position;
            int dx = cursor.X - dragStartCursor.X;
            int dy = cursor.Y - dragStartCursor.Y;
            if (!dragMoved && dx == 0 && dy == 0) return;
            dragMoved = true;
            Rectangle raw = new Rectangle(dragStartLocation.X + dx, dragStartLocation.Y + dy, Width, Height);
            dragStartCursor = cursor;
            Rectangle snapped = snapEnabled ? SnapDuringDrag(ref raw) : raw;
            dragStartLocation = raw.Location;
            if (snapped.Location != Location) Location = snapped.Location;
        }

        private void HeaderMouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) EndDrag();
        }

        private void HeaderMouseCaptureChanged(object sender, EventArgs e)
        {
            if (dragging && dragCapture != null && !dragCapture.Capture) EndDrag();
        }

        private void EndDrag()
        {
            if (!dragging) return;
            dragging = false;
            Control surface = dragCapture;
            dragCapture = null;
            try { if (surface != null && surface.Capture) surface.Capture = false; } catch { }
            if (dragMoved)
            {
                dragMoved = false;
                CaptureToggleAnchor();
                saveTimer.Stop();
                saveTimer.Start();
            }
        }

        public void SetExpanded(bool value)
        {
            if (dragging) EndDrag();
            if (!value && pnlSettings != null && pnlSettings.Visible) SetSettingsOpen(false);
            if (!value && reportOpen)
            {
                reportOpen = false;
                if (pnlReport != null) pnlReport.Visible = false;
            }
            if (expanded == value && Visible && (value == false || Height > Ui.S(60))) return;
            expanded = value;
            Rectangle current = new Rectangle(Left, Top, Width, Height);
            Rectangle reference = toggleAnchorValid ? toggleAnchor : current;
            Rectangle next = ComputeAnchoredToggleBounds(
                reference, toggleAnchorValid, anchorWorkArea,
                anchorSnapLeft, anchorSnapRight, anchorSnapTop, anchorSnapBottom,
                expanded, positionLocked, lockedAnchorX, lockedAnchorY);
            Width = next.Width;
            Height = next.Height;
            Left = next.X;
            Top = next.Y;
            pnlBody.Visible = expanded;
            btnMode.Text = expanded ? "−" : "□";
            LayoutAll();
            // 收起时回到基准位置本身：如果放大时为了贴屏被临时夹紧过，这里不能再按放大后的边距
            // 二次夹紧，否则会与基准位置产生 4~8px 的永久位移。只有基准已离开可见区域才兜底夹紧。
            if (expanded || !toggleAnchorValid || !IsPositionVisible(next.X, next.Y)) ClampToScreen();
            UpdateRegionAndBorder();
            if (expanded)
            {
                pnlChat.Visible = currentPendingId == null;
                pnlPending.Visible = currentPendingId != null;
                if (currentPendingId != null) RenderPendingHeaderOnly();
                else RebuildChat(true);
            }
            UpdateHeaderTitle();
            if (IsHandleCreated && !IsDisposed)
            {
                try { BeginInvoke(new MethodInvoker(delegate { Invalidate(); if (pnlChat.Visible && Visible && (pnlSettings == null || !pnlSettings.Visible)) { Activate(); if (tbInput.CanFocus) tbInput.Focus(); } })); }
                catch (ObjectDisposedException) { }
                catch (InvalidOperationException) { }
            }
        }

        private static Rectangle ComputeAnchoredToggleBounds(
            Rectangle anchor, bool anchorValid, Rectangle workArea,
            bool snapLeft, bool snapRight, bool snapTop, bool snapBottom,
            bool toExpanded, bool locked, int lockedX, int lockedY)
        {
            int newWidth = toExpanded ? Ui.S(360) : Ui.S(300);
            int newHeight = toExpanded ? Ui.S(562) : Ui.S(52);
            if (locked)
            {
                // 锁定后固定左上角锚点：放大/缩小都回到锁定时记录的位置（若放大超出屏幕，再由 ClampToScreen 临时贴边）。
                int x = lockedX != int.MinValue ? lockedX : anchor.X;
                int y = lockedY != int.MinValue ? lockedY : anchor.Y;
                return new Rectangle(x, y, newWidth, newHeight);
            }
            if (anchorValid && workArea.Width > 0 && workArea.Height > 0)
            {
                // 未锁定时也使用持久化锚点：
                // - 普通悬浮位置固定顶栏左上角，不因夹紧而漂移；
                // - 真正吸附在工作区边缘时保留贴边方向，展开/收起仍齐边且可逆。
                int x = snapLeft ? workArea.Left : (snapRight ? workArea.Right - newWidth : anchor.X);
                int y = snapTop ? workArea.Top : (snapBottom ? workArea.Bottom - newHeight : anchor.Y);
                return new Rectangle(x, y, newWidth, newHeight);
            }
            return new Rectangle(anchor.X, anchor.Y, newWidth, newHeight);
        }

        private void RenderPendingHeaderOnly()
        {
            // 展开时如果已有待处理面板，只需保持其可见；状态由轮询更新。
            if (currentPending != null && pendingKind == "question") RenderCurrentQuestion();
        }

        private void UpdateRegionAndBorder()
        {
            int cut = Ui.S(expanded ? 14 : 8);
            using (GraphicsPath path = AkGeometry.Notch(new Rectangle(0, 0, Width + 1, Height + 1), cut, cut, 0))
            {
                Region old = Region;
                Region = new Region(path);
                if (old != null) old.Dispose();
            }
        }

        private static GraphicsPath RoundedPath(Rectangle rect, int radius)
        {
            GraphicsPath path = new GraphicsPath();
            int d = radius * 2;
            if (d > rect.Width) d = rect.Width;
            if (d > rect.Height) d = rect.Height;
            if (d <= 1) { path.AddRectangle(rect); return path; }
            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            int cut = Ui.S(expanded ? 14 : 8);
            using (GraphicsPath path = AkGeometry.Notch(new Rectangle(0, 0, Width - 1, Height - 1), cut, cut, 0))
            using (Pen pen = new Pen(Color.FromArgb(36, 76, 118), 1F))
            {
                e.Graphics.DrawPath(pen, path);
                using (Pen brand = new Pen(Orange, Ui.F(2f)))
                {
                    e.Graphics.DrawLine(brand, 0, Height - Ui.S(3), 0, Height - 1 - cut);
                }
            }
        }

        // ---------- 轮询与状态 ----------
        private async Task PollOnce()
        {
            if (polling || forceExit || IsDisposed) return;
            polling = true;
            try
            {
                Dictionary<string, object> state = await bridge.GetStateAsync();
                if (forceExit || IsDisposed) return;
                if (state == null)
                {
                    if (connected) Log("bridge disconnected");
                    connected = false;
                    if (!Visible) { lblDot.ForeColor = TextMuted; }
                    if ((DateTime.UtcNow - appStart).TotalSeconds > 8 && (lastOk == DateTime.MinValue || (DateTime.UtcNow - lastOk).TotalSeconds > 6))
                    {
                        Log("bridge unavailable for >6s, exiting");
                        forceExit = true;
                        if (tray != null) tray.Visible = false;
                        Close();
                        return;
                    }
                    ApplyProgress(null);
                    UpdateHeaderTitle();
                    UpdateFoot();
                    return;
                }
                if (!connected) Log("bridge connected");
                connected = true;
                lastPollError = string.Empty;
                lastOk = DateTime.UtcNow;
                ApplyState(state);
            }
            catch (Exception ex)
            {
                connected = false;
                string signature = ex.GetType().Name + ": " + ex.Message;
                if (signature != lastPollError || (DateTime.UtcNow - lastPollErrorAt).TotalSeconds > 5)
                {
                    lastPollError = signature;
                    lastPollErrorAt = DateTime.UtcNow;
                    Log("PollOnce error: " + ex);
                }
            }
            finally
            {
                polling = false;
            }
        }

        private void ApplyState(Dictionary<string, object> state)
        {
            if (!remoteSettingsApplied)
            {
                remoteSettingsApplied = true;
                Dictionary<string, object> settings = JsonHelp.Dict(state, "settings");
                if (settings != null)
                {
                    if (settings.ContainsKey("resident")) resident = JsonHelp.Bool(settings, "resident", resident);
                    if (settings.ContainsKey("locked")) positionLocked = JsonHelp.Bool(settings, "locked", positionLocked);
                    if (settings.ContainsKey("snapEnabled")) snapEnabled = JsonHelp.Bool(settings, "snapEnabled", snapEnabled);
                    if (settings.ContainsKey("x")) savedX = JsonHelp.Int(settings, "x", savedX);
                    if (settings.ContainsKey("y")) savedY = JsonHelp.Int(settings, "y", savedY);
                    if (positionLocked && lockedAnchorX == int.MinValue && savedX > -100000 && savedY > -100000)
                    {
                        lockedAnchorX = savedX;
                        lockedAnchorY = savedY;
                    }
                    UpdateResidentButton();
                    UpdateLockButton();
                    if (settings.ContainsKey("reportInterval") || settings.ContainsKey("reportIntervalSeconds"))
                    {
                        string intervalKey = settings.ContainsKey("reportInterval") ? "reportInterval" : "reportIntervalSeconds";
                        reportIntervalSeconds = ClampReportInterval(JsonHelp.Int(settings, intervalKey, reportIntervalSeconds));
                    }
                    UpdateSettingsUi();
                    bool anchorMatches = toggleAnchorValid && toggleAnchor.X == savedX && toggleAnchor.Y == savedY;
                    if (!anchorMatches && savedX > -100000 && savedY > -100000 && IsPositionVisible(savedX, savedY))
                    {
                        bool old = loadingPosition;
                        loadingPosition = true;
                        Location = new Point(savedX, savedY);
                        loadingPosition = old;
                        CaptureToggleAnchor();
                    }
                }
            }
            // 背景图可在运行期间由 Host 更新（例如 Web 面板或脚本设置），因此每次状态轮询都对齐一次。
            Dictionary<string, object> liveSettings = JsonHelp.Dict(state, "settings");
            if (liveSettings != null && liveSettings.ContainsKey("backgroundImage"))
            {
                string nextBackground = JsonHelp.Str(liveSettings, "backgroundImage", string.Empty);
                if (!string.Equals(nextBackground, backgroundImagePath, StringComparison.OrdinalIgnoreCase))
                {
                    SetBackgroundPath(nextBackground);
                }
            }
            if (liveSettings != null && liveSettings.ContainsKey("opacity"))
            {
                int nextOpacity = ClampOpacity(JsonHelp.Int(liveSettings, "opacity", opacityPercent));
                if (nextOpacity != opacityPercent)
                {
                    opacityPercent = nextOpacity;
                    ApplyOpacity();
                    UpdateOpacityUi();
                }
            }
            if (liveSettings != null && liveSettings.ContainsKey("glassStrength"))
            {
                int nextStrength = ClampGlassStrength(JsonHelp.Int(liveSettings, "glassStrength", glassStrength));
                if (nextStrength != glassStrength)
                {
                    glassStrength = nextStrength;
                    ApplyOpacity();
                    UpdateSettingsUi();
                }
            }
            else if (liveSettings != null && liveSettings.ContainsKey("glass"))
            {
                bool nextGlass = JsonHelp.Bool(liveSettings, "glass", glassStrength > 0);
                int nextStrength = nextGlass ? (glassStrength > 0 ? glassStrength : DefaultGlassStrength) : 0;
                if (nextStrength != glassStrength)
                {
                    glassStrength = nextStrength;
                    ApplyOpacity();
                    UpdateSettingsUi();
                }
            }

            if (liveSettings != null && ReadShotSettings(liveSettings))
            {
                ApplyShotStyle();
                UpdateSettingsUi();
            }
            if (liveSettings != null && (liveSettings.ContainsKey("reportInterval") || liveSettings.ContainsKey("reportIntervalSeconds")))
            {
                string intervalKey = liveSettings.ContainsKey("reportInterval") ? "reportInterval" : "reportIntervalSeconds";
                int nextInterval = ClampReportInterval(JsonHelp.Int(liveSettings, intervalKey, reportIntervalSeconds));
                if (nextInterval != reportIntervalSeconds)
                {
                    reportIntervalSeconds = nextInterval;
                    UpdateReportIntervalUi();
                }
            }

            // 命令（show / hide / quit）
            Dictionary<string, object> cmd = JsonHelp.Dict(state, "command");
            if (cmd != null)
            {
                int seq = JsonHelp.Int(cmd, "seq", 0);
                string action = JsonHelp.Str(cmd, "action");
                long at = 0;
                if (cmd.ContainsKey("at") && cmd["at"] != null) { try { at = Convert.ToInt64(cmd["at"]); } catch { at = 0; } }
                bool shouldRun = seq > lastCommandSeq;
                if (!baselined)
                {
                    shouldRun = shouldRun && seq > 0 && at >= startedAtMs - 1200;
                    baselined = true;
                }
                if (shouldRun)
                {
                    Log("command start seq=" + seq + " action=" + action);
                    try
                    {
                        if (action == "show") { ShowFromTray(true); lastCommandSeq = seq; }
                        else if (action == "hide") { Hide(); lastCommandSeq = seq; }
                        else if (action == "quit")
                        {
                            lastCommandSeq = seq;
                            resident = false;
                            SaveSettingsBlocking();
                            forceExit = true;
                            if (tray != null) tray.Visible = false;
                            Log("command quit -> closing");
                            Close();
                            return;
                        }
                        Log("command done seq=" + seq + " action=" + action + " visible=" + Visible);
                    }
                    catch (Exception ex)
                    {
                        // 不推进 lastCommandSeq，下一轮轮询自动重试。
                        Log("command failed seq=" + seq + " action=" + action + ": " + ex);
                    }
                }
                else if (seq > lastCommandSeq) lastCommandSeq = seq;
            }
            else
            {
                baselined = true;
            }

            // 会话信息
            Dictionary<string, object> session = JsonHelp.Dict(state, "activeSession");
            if (session != null)
            {
                activeSessionTitle = JsonHelp.Str(session, "title", "当前会话");
                activeSessionId = JsonHelp.Str(session, "id");
            }
            else
            {
                activeSessionTitle = string.Empty;
                activeSessionId = string.Empty;
            }
            runningStatus = JsonHelp.Str(state, "running");
            UpdateTasks(state);
            ApplyProgress(JsonHelp.Dict(state, "progress"));
            Dictionary<string, object> model = JsonHelp.Dict(state, "model");
            activeModelKey = model != null ? JsonHelp.Str(model, "key") : string.Empty;
            activeModelLabel = model != null ? JsonHelp.Str(model, "label") : string.Empty;
            activeModelMeta = model != null ? JsonHelp.Str(model, "metaText") : string.Empty;
            activeModelDetail = model != null ? JsonHelp.Str(model, "detailText") : string.Empty;
            if (lblModelMeta != null)
            {
                bool wasEmpty = lblModelMeta.Text.Length == 0;
                lblModelMeta.Text = activeModelDetail.Length > 0 ? activeModelDetail : activeModelMeta;
                if (wasEmpty != (lblModelMeta.Text.Length == 0))
                {
                    lblModelMeta.Visible = !wasEmpty;
                    LayoutAll();
                }
            }
            ApplyProgressReport(JsonHelp.Dict(state, "progressReport"));
            ApplySessionList(state);
            ApplyModelList(state);

            // 待处理许可 / 问题
            Dictionary<string, object> pending = JsonHelp.Dict(state, "pending");
            string newPendingId = pending != null ? JsonHelp.Str(pending, "id") : null;
            if (newPendingId != currentPendingId)
            {
                currentPendingId = newPendingId;
                currentPending = pending;
                if (pending != null)
                {
                    if (reportOpen) SetReportOpen(false);
                    SetupPending(pending);
                    if (!Visible)
                    {
                        ShowFromTray(true);
                    }
                    else
                    {
                        SetExpanded(true);
                        TopMost = true;
                        BringToFront();
                        Activate();
                    }
                }
                else
                {
                    pnlPending.Visible = false;
                    pnlChat.Visible = true;
                    pendingQuestions.Clear();
                    pendingAnswers.Clear();
                    questionIndex = 0;
                    lastTranscriptSig = string.Empty;
                }
            }
            // 同一 id 的请求内容由 Host 固定，轮询时保留按钮、焦点和已输入的回答。

            // 消息列表
            List<object> msgs = JsonHelp.List(state, "messages");
            StringBuilder sig = new StringBuilder();
            foreach (object item in msgs)
            {
                Dictionary<string, object> m = JsonHelp.AsDict(item);
                if (m == null) continue;
                sig.Append(JsonHelp.Str(m, "role")).Append('\u0001').Append(JsonHelp.Str(m, "text")).Append('\u0002');
            }
            string newSig = sig.ToString();
            if (newSig != lastTranscriptSig)
            {
                lastTranscriptSig = newSig;
                if (pnlChat.Visible) RebuildChatFromList(msgs);
            }
            UpdateHeaderTitle();
            UpdateFoot();
        }

        private void UpdateFoot()
        {
            if (DateTime.UtcNow < footOverrideUntil)
            {
                lblFoot.Text = footOverrideText;
                lblFoot.ForeColor = footOverrideError ? Red : TextMuted;
                return;
            }
            lblFoot.ForeColor = TextMuted;
            if (!connected)
            {
                lblFoot.Text = "正在连接 DSH…";
                return;
            }
            string title = activeSessionTitle.Length > 0 ? activeSessionTitle : "无活动会话";
            lblFoot.Text = "已连接 · " + title;
        }

        private static long NowMs()
        {
            return DateTime.UtcNow.Ticks / TimeSpan.TicksPerMillisecond;
        }

        private long CurrentProgressElapsedMs()
        {
            if (progressStartTick <= 0) return 0;
            return Math.Max(0, NowMs() - progressStartTick);
        }

        private void ApplyProgress(Dictionary<string, object> p)
        {
            bool visible = p != null;
            string phase = string.Empty;
            string tool = string.Empty;
            int step = 0;
            int toolsStarted = 0;
            int toolsDone = 0;
            int value = 0;
            bool done = false;
            long elapsed = 0;
            if (p != null)
            {
                phase = JsonHelp.Str(p, "phase", "thinking");
                done = phase == "done";
                tool = JsonHelp.Str(p, "tool", string.Empty);
                step = JsonHelp.Int(p, "step", 0);
                toolsStarted = JsonHelp.Int(p, "toolsStarted", 0);
                toolsDone = JsonHelp.Int(p, "toolsDone", 0);
                value = Math.Max(0, Math.Min(100, JsonHelp.Int(p, "value", 0)));
                try
                {
                    if (p.ContainsKey("elapsedMs") && p["elapsedMs"] != null) elapsed = Convert.ToInt64(p["elapsedMs"]);
                }
                catch { elapsed = 0; }
                if (elapsed < 0) elapsed = 0;
            }
            bool layoutChanged = visible != progressVisible;
            progressVisible = visible;
            progressPhase = phase;
            progressTool = tool;
            progressStep = step;
            progressToolsStarted = toolsStarted;
            progressToolsDone = toolsDone;
            progressValue = value;
            progressDone = done;
            progressStartTick = visible ? NowMs() - elapsed : 0;
            if (progressPanel != null)
            {
                if (visible)
                {
                    progressPanel.SetProgress(phase, tool, step, toolsStarted, toolsDone, value, done);
                    progressPanel.SetElapsed(elapsed);
                }
                progressPanel.Visible = visible;
            }
            if (visible)
            {
                if (progressAnimTimer != null && !progressAnimTimer.Enabled) progressAnimTimer.Start();
                if (layoutChanged) LayoutAll();
            }
            else
            {
                if (progressAnimTimer != null && progressAnimTimer.Enabled) progressAnimTimer.Stop();
                if (layoutChanged) LayoutAll();
            }
            UpdateHeaderTitle();
            if (progressPanel != null) progressPanel.Invalidate();
            if (pnlHeader != null) pnlHeader.Invalidate();
        }

        private void SetFootOverride(string text, bool isError, double seconds)
        {
            footOverrideText = text;
            footOverrideError = isError;
            footOverrideUntil = DateTime.UtcNow.AddSeconds(seconds);
            if (lblFoot != null) { lblFoot.Text = text; lblFoot.ForeColor = isError ? Red : TextMuted; }
        }

        private void UpdateHeaderTitle()
        {
            if (lblDot == null) return;
            Color dotColor;
            if (!connected) dotColor = TextMuted;
            else if (currentPendingId != null) dotColor = pendingKind == "approval" ? Amber : AccentLight;
            else if (runningStatus == "running") dotColor = AccentLight;
            else dotColor = Green;
            lblDot.ForeColor = dotColor;

            if (expanded)
            {
                lblTitle.Text = AppTitle;
            }
            else
            {
                if (!connected) lblTitle.Text = "DSH · 未连接";
                else if (currentPendingId != null)
                {
                    if (pendingKind == "approval") lblTitle.Text = "需要许可 · " + JsonHelp.Str(currentPending, "toolName", "工具");
                    else lblTitle.Text = "需要你的回答";
                }
                else if (runningStatus == "running")
                {
                    if (progressVisible && progressPhase == "tool")
                    {
                        string toolShort = progressTool.Length > 0 ? progressTool : "工具";
                        if (toolShort.Length > 8) toolShort = toolShort.Substring(0, 8) + "…";
                        lblTitle.Text = "运行 " + toolShort;
                    }
                    else if (progressVisible && progressStep > 0) lblTitle.Text = "运行中 · 第 " + progressStep + " 步";
                    else lblTitle.Text = "运行中…";
                }
                else lblTitle.Text = AppTitle;
            }
            // 更新托盘提示
            try
            {
                string tip = currentPendingId != null ? (pendingKind == "approval" ? "DSH 悬浮窗：等待许可" : "DSH 悬浮窗：等待回答") : AppTitle;
                if (tray != null) tray.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
            }
            catch { }
        }

        // ---------- 聊天面板 ----------
        private void ApplySessionList(Dictionary<string, object> state)
        {
            // 下拉展开时不动列表：悬停项就是原生 SelectedIndex，回写会把滚动位置拽回去。
            if (cboSession.DroppedDown) return;
            List<object> sessions = JsonHelp.List(state, "sessions");
            StringBuilder sig = new StringBuilder();
            foreach (object item in sessions)
            {
                Dictionary<string, object> s = JsonHelp.AsDict(item);
                if (s == null) continue;
                sig.Append(JsonHelp.Str(s, "id")).Append('\u0001')
                   .Append(JsonHelp.Str(s, "title")).Append('\u0001')
                   .Append(JsonHelp.Bool(s, "pinned", false) ? '1' : '0')
                   .Append(JsonHelp.Bool(s, "running", false) ? '1' : '0')
                   .Append('\u0002');
            }
            string newSig = sig.ToString();
            if (newSig != lastSessionListSig)
            {
                lastSessionListSig = newSig;
                updatingSessionCombo = true;
                cboSession.BeginUpdate();
                try
                {
                    cboSession.Items.Clear();
                    foreach (object item in sessions)
                    {
                        Dictionary<string, object> s = JsonHelp.AsDict(item);
                        if (s == null) continue;
                        string id = JsonHelp.Str(s, "id");
                        if (id.Length == 0) continue;
                        string title = JsonHelp.Str(s, "title", "未命名会话");
                        bool pinned = JsonHelp.Bool(s, "pinned", false);
                        bool running = JsonHelp.Bool(s, "running", false);
                        string label = (pinned ? "★ " : string.Empty) + title + (running ? " · 运行中" : string.Empty);
                        cboSession.Items.Add(new SessionChoice(id, label));
                    }
                }
                finally
                {
                    cboSession.EndUpdate();
                    updatingSessionCombo = false;
                }
            }
            SyncSessionSelection();
        }

        private void SyncSessionSelection()
        {
            if (cboSession == null || cboSession.DroppedDown) return;
            updatingSessionCombo = true;
            try
            {
                int target = -1;
                if (activeSessionId.Length > 0)
                {
                    for (int i = 0; i < cboSession.Items.Count; i++)
                    {
                        SessionChoice choice = cboSession.Items[i] as SessionChoice;
                        if (choice != null && choice.Id == activeSessionId) { target = i; break; }
                    }
                }
                if (cboSession.SelectedIndex != target) cboSession.SelectedIndex = target;
            }
            finally
            {
                updatingSessionCombo = false;
            }
        }

        private async Task SessionComboChanged()
        {
            if (updatingSessionCombo || switchingSession || IsDisposed || Disposing) return;
            SessionChoice choice = cboSession.SelectedItem as SessionChoice;
            if (choice == null || choice.Id.Length == 0) return;
            if (choice.Id == activeSessionId) return;
            switchingSession = true;
            cboSession.Enabled = false;
            if (cboModel != null) cboModel.Enabled = false;
            SetFootOverride("正在切换会话…", false, 2.0);
            try
            {
                Dictionary<string, object> res = await bridge.PostJsonAsync("/select-session", MakeDict("sessionId", choice.Id));
                if (IsDisposed || Disposing) return;
                if (res != null && JsonHelp.Bool(res, "ok", false))
                {
                    activeSessionId = choice.Id;
                    Dictionary<string, object> nextState = JsonHelp.Dict(res, "state");
                    if (nextState != null) ApplyState(nextState);
                    else SyncSessionSelection();
                    SetFootOverride("已切换到所选会话", false, 2.0);
                }
                else
                {
                    string err = res != null ? JsonHelp.Str(res, "error", "切换失败") : "无法连接 DSH";
                    SetFootOverride("切换失败：" + err, true, 5.0);
                    SyncSessionSelection();
                }
            }
            catch (Exception ex)
            {
                Log("SessionComboChanged error: " + ex);
                SetFootOverride("切换失败：" + ex.Message, true, 5.0);
                SyncSessionSelection();
            }
            finally
            {
                switchingSession = false;
                if (!IsDisposed && !Disposing)
                {
                    cboSession.Enabled = true;
                    if (cboModel != null) cboModel.Enabled = true;
                }
            }
        }

        private void ApplyModelList(Dictionary<string, object> state)
        {
            // 同上；收起后下一次轮询（450ms）自然补上最新列表。
            if (cboModel.DroppedDown) return;
            List<object> models = JsonHelp.List(state, "models");
            StringBuilder sig = new StringBuilder();
            foreach (object item in models)
            {
                Dictionary<string, object> m = JsonHelp.AsDict(item);
                if (m == null) continue;
                sig.Append(JsonHelp.Str(m, "key")).Append('\u0001')
                   .Append(JsonHelp.Str(m, "provider")).Append('\u0001')
                   .Append(JsonHelp.Str(m, "id")).Append('\u0001')
                   .Append(JsonHelp.Str(m, "label")).Append('\u0001')
                   .Append(JsonHelp.Str(m, "metaText")).Append('\u0001')
                   .Append(JsonHelp.Str(m, "detailText")).Append('\u0002');
            }
            string newSig = sig.ToString();
            if (newSig != lastModelListSig)
            {
                lastModelListSig = newSig;
                updatingModelCombo = true;
                cboModel.BeginUpdate();
                try
                {
                    cboModel.Items.Clear();
                    foreach (object item in models)
                    {
                        Dictionary<string, object> m = JsonHelp.AsDict(item);
                        if (m == null) continue;
                        string key = JsonHelp.Str(m, "key");
                        string provider = JsonHelp.Str(m, "provider");
                        string id = JsonHelp.Str(m, "id");
                        if (key.Length == 0 || provider.Length == 0 || id.Length == 0) continue;
                        string label = JsonHelp.Str(m, "label", JsonHelp.Str(m, "name", id));
                        int sep = label.LastIndexOf(" · ", StringComparison.Ordinal);
                        if (sep >= 0 && sep + 3 < label.Length) label = label.Substring(sep + 3);
                        cboModel.Items.Add(new ModelChoice(key, provider, id, label, JsonHelp.Str(m, "metaText"), JsonHelp.Str(m, "detailText")));
                    }
                    if (cboModel.Items.Count == 0) cboModel.Items.Add(new ModelChoice("", "", "", "暂无可用模型"));
                }
                finally
                {
                    cboModel.EndUpdate();
                    updatingModelCombo = false;
                }
            }
            SyncModelSelection();
        }

        private void SyncModelSelection()
        {
            if (cboModel == null || cboModel.DroppedDown) return;
            updatingModelCombo = true;
            try
            {
                int target = -1;
                if (activeModelKey.Length > 0)
                {
                    for (int i = 0; i < cboModel.Items.Count; i++)
                    {
                        ModelChoice choice = cboModel.Items[i] as ModelChoice;
                        if (choice != null && choice.Key == activeModelKey) { target = i; break; }
                    }
                    if (target < 0)
                    {
                        string label = activeModelLabel.Length > 0 ? activeModelLabel + "（当前不可用）" : activeModelKey + "（当前不可用）";
                        cboModel.Items.Insert(0, new ModelChoice(activeModelKey, "", "", label));
                        target = 0;
                    }
                }
                else
                {
                    for (int i = 0; i < cboModel.Items.Count; i++)
                    {
                        ModelChoice choice = cboModel.Items[i] as ModelChoice;
                        if (choice != null && choice.Key.Length == 0) { target = i; break; }
                    }
                }
                if (cboModel.SelectedIndex != target) cboModel.SelectedIndex = target;
            }
            finally
            {
                updatingModelCombo = false;
            }
        }

        private async Task ModelComboChanged()
        {
            if (updatingModelCombo || switchingModel || IsDisposed || Disposing) return;
            ModelChoice choice = cboModel.SelectedItem as ModelChoice;
            if (choice == null || choice.Key.Length == 0 || choice.Provider.Length == 0 || choice.ModelId.Length == 0) return;
            if (choice.Key == activeModelKey) return;
            switchingModel = true;
            cboModel.Enabled = false;
            if (cboSession != null) cboSession.Enabled = false;
            SetFootOverride("正在切换模型…", false, 2.0);
            try
            {
                Dictionary<string, object> payload = MakeDict("provider", choice.Provider);
                payload["model"] = choice.ModelId;
                Dictionary<string, object> res = await bridge.PostJsonAsync("/select-model", payload);
                if (IsDisposed || Disposing) return;
                if (res != null && JsonHelp.Bool(res, "ok", false))
                {
                    Dictionary<string, object> nextState = JsonHelp.Dict(res, "state");
                    if (nextState != null) ApplyState(nextState);
                    else SyncModelSelection();
                    SetFootOverride("已切换模型：" + choice.Label, false, 2.5);
                }
                else
                {
                    string err = res != null ? JsonHelp.Str(res, "error", "切换失败") : "无法连接 DSH";
                    SetFootOverride("切换模型失败：" + err, true, 5.0);
                    SyncModelSelection();
                }
            }
            catch (Exception ex)
            {
                Log("ModelComboChanged error: " + ex);
                SetFootOverride("切换模型失败：" + ex.Message, true, 5.0);
                SyncModelSelection();
            }
            finally
            {
                switchingModel = false;
                if (!IsDisposed && !Disposing)
                {
                    cboModel.Enabled = true;
                    if (cboSession != null) cboSession.Enabled = !switchingSession;
                    if (pnlChat.Visible && tbInput.CanFocus) tbInput.Focus();
                }
            }
        }

        private void RebuildChat(bool force)
        {
            if (chatView == null) return;
            List<ChatLine> lines = new List<ChatLine>();
            lines.Add(new ChatLine(string.Empty, "输入消息，开始和当前会话对话…", TextMuted, false, TextMuted));
            chatView.SetLines(lines);
        }

        private void RebuildChatFromList(List<object> msgs)
        {
            if (chatView == null) return;
            List<ChatLine> lines = new List<ChatLine>();
            if (msgs == null || msgs.Count == 0)
            {
                lines.Add(new ChatLine(string.Empty, "输入消息，开始和当前会话对话…", TextMuted, false, TextMuted));
            }
            else
            {
                foreach (object item in msgs)
                {
                    Dictionary<string, object> m = JsonHelp.AsDict(item);
                    if (m == null) continue;
                    string role = JsonHelp.Str(m, "role");
                    string text = JsonHelp.Str(m, "text");
                    if (text.Length == 0) continue;
                    if (role == "user") lines.Add(new ChatLine("你", text, AccentLight, true, TextMain));
                    else lines.Add(new ChatLine("DSH", text, Accent, true, TextMain));
                }
            }
            chatView.SetLines(lines);
        }

        private async void SendFromInput()
        {
            if (sending) return;
            string text = tbInput.Text.Trim();
            if (text.Length == 0) return;
            sending = true;
            btnSend.Enabled = false;
            SetFootOverride("发送中…", false, 1.5);
            Dictionary<string, object> res = await bridge.PostJsonAsync("/send", MakeDict("text", text));
            if (IsDisposed || Disposing) return;
            sending = false;
            btnSend.Enabled = true;
            if (res != null && JsonHelp.Bool(res, "ok", false))
            {
                tbInput.Text = string.Empty;
                SetFootOverride("已发送给当前会话", false, 2.0);
                lastTranscriptSig = string.Empty;
            }
            else
            {
                string err = res != null ? JsonHelp.Str(res, "error", "发送失败") : "无法连接 DSH";
                SetFootOverride("发送失败：" + err, true, 5.0);
            }
        }

        // ---------- 许可以及问题面板 ----------
        private void SetupPending(Dictionary<string, object> p)
        {
            pendingQuestions.Clear();
            pendingAnswers.Clear();
            questionIndex = 0;
            answering = false;
            string kind = JsonHelp.Str(p, "kind");
            pendingKind = kind;
            if (pnlSettings != null && pnlSettings.Visible) SetSettingsOpen(false);
            pnlChat.Visible = false;
            pnlPending.Visible = true;
            pnlPending.BringToFront();
            flowOptions.Controls.Clear();
            SetPendingEnabled(true);

            if (kind == "approval")
            {
                flowOptions.AutoScroll = false;
                lblPendingTag.Text = "需要你的许可";
                lblPendingTag.ForeColor = Amber;
                lblPendingTitle.Text = "工具：" + JsonHelp.Str(p, "toolName", "未知工具");
                lblPendingDetail.Text = DisplayReason(p);
                pnlCustom.Visible = false;
                flowOptions.Visible = true;
                flowOptions.Size = new Size(Math.Max(Ui.S(120), pnlPending.Width - Ui.S(18)), Ui.S(72));
                flowOptions.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
                int bw = Math.Max(Ui.S(90), (pnlPending.Width - Ui.S(36)) / 2);
                Button allow = MakeButton("允许一次", Green, Color.White, bw, Ui.S(42), true);
                allow.Click += async delegate(object s, EventArgs e) { await SubmitApproval("allowed-once"); };
                Button deny = MakeButton("拒绝", Red, Color.White, bw, Ui.S(42), true);
                deny.Click += async delegate(object s, EventArgs e) { await SubmitApproval("rejected"); };
                flowOptions.Controls.Add(allow);
                flowOptions.Controls.Add(deny);
                btnDelegate.Text = "在 DSH 中处理";
                LayoutPending();
            }
            else
            {
                flowOptions.AutoScroll = true;
                List<object> raw = JsonHelp.List(p, "questions");
                foreach (object item in raw)
                {
                    Dictionary<string, object> q = JsonHelp.AsDict(item);
                    if (q != null) pendingQuestions.Add(q);
                }
                pnlCustom.Visible = true;
                flowOptions.Visible = true;
                RenderCurrentQuestion();
            }
        }

        private string DisplayReason(Dictionary<string, object> p)
        {
            Dictionary<string, object> dr = JsonHelp.Dict(p, "displayReason");
            if (dr != null)
            {
                string zh = JsonHelp.Str(dr, "zh");
                if (zh.Length > 0) return zh;
                string zhCn = JsonHelp.Str(dr, "zh-CN");
                if (zhCn.Length > 0) return zhCn;
                string en = JsonHelp.Str(dr, "en");
                if (en.Length > 0) return en;
            }
            string reason = JsonHelp.Str(p, "reason");
            if (reason.Length > 0) return reason;
            return "该操作需要你确认后才会执行。";
        }

        private void RenderCurrentQuestion()
        {
            if (questionIndex < 0 || questionIndex >= pendingQuestions.Count) return;
            Dictionary<string, object> q = pendingQuestions[questionIndex];
            lblPendingTag.Text = "需要你的回答" + (pendingQuestions.Count > 1 ? "（" + (questionIndex + 1) + "/" + pendingQuestions.Count + "）" : string.Empty);
            lblPendingTag.ForeColor = AccentLight;
            string header = JsonHelp.Str(q, "header");
            string question = JsonHelp.Str(q, "question");
            List<object> options = JsonHelp.List(q, "options");
            lblPendingTitle.Text = (header.Length > 0 ? header + " · " : string.Empty) + question;
            lblPendingDetail.Text = JsonHelp.Str(q, "detail", options.Count > 0 ? "请选择下面的选项，或直接输入回答。" : "没有预设选项，请直接输入你的回答。");
            flowOptions.Controls.Clear();
            tbCustom.Text = string.Empty;
            tbCustom.Enabled = true;
            bool multi = JsonHelp.Bool(q, "multiSelect", false);
            int fullWidth = Math.Max(Ui.S(140), pnlPending.Width - Ui.S(24) - SystemInformation.VerticalScrollBarWidth);
            if (options.Count == 0)
            {
                flowOptions.Visible = false;
                lblCustomLabel.Text = "输入你的回答：";
                btnSubmit.Text = "发送回答";
            }
            else
            {
                flowOptions.Visible = true;
                if (multi)
                {
                    foreach (object item in options)
                    {
                        Dictionary<string, object> opt = JsonHelp.AsDict(item);
                        if (opt == null) continue;
                        string label = JsonHelp.Str(opt, "label");
                        AkCheck cb = new AkCheck();
                        cb.Text = label;
                        cb.Tag = label;
                        cb.AutoSize = false;
                        cb.Width = fullWidth;
                        cb.Height = OptionHeight(label, fullWidth - Ui.S(42));
                        cb.ForeColor = TextMain;
                        cb.BackColor = Bg;
                        cb.Font = fontNormal;
                        cb.Checked = false;
                        flowOptions.Controls.Add(cb);
                    }
                    lblCustomLabel.Text = "补充回答（可选，会与勾选项一起提交）";
                    btnSubmit.Text = "提交回答";
                }
                else
                {
                    foreach (object item in options)
                    {
                        Dictionary<string, object> opt = JsonHelp.AsDict(item);
                        if (opt == null) continue;
                        string label = JsonHelp.Str(opt, "label");
                        if (label.Length == 0) continue;
                        Button b = MakeButton(label, BgCard, TextMain, fullWidth, OptionHeight(label, fullWidth - Ui.S(20)), false);
                        b.TextAlign = ContentAlignment.MiddleLeft;
                        string captured = label;
                        b.Click += async delegate(object s, EventArgs e)
                        {
                            List<string> selected = new List<string>();
                            selected.Add(captured);
                            await RecordAndAdvance(selected, string.Empty);
                        };
                        flowOptions.Controls.Add(b);
                    }
                    lblCustomLabel.Text = "其他回答（可直接输入后点发送）";
                    btnSubmit.Text = "发送回答";
                }
            }
            btnDelegate.Enabled = true;
            btnDelegate.Text = "在 DSH 中处理";
            LayoutPending();
        }

        private int OptionHeight(string label, int textWidth)
        {
            int one = TextRenderer.MeasureText("中", fontButton).Height;
            int all = TextRenderer.MeasureText(label, fontButton, new Size(Math.Max(1, textWidth), 10000), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
            return all <= one * 3 / 2 ? Ui.S(36) : Math.Max(Ui.S(44), Math.Min(all, one * 3) + Ui.S(14));
        }

        private int LabelHeight(Label label, int width, int maxLines)
        {
            int one = TextRenderer.MeasureText("中", label.Font).Height;
            int all = TextRenderer.MeasureText(label.Text, label.Font, new Size(width, 10000), TextFormatFlags.WordBreak).Height;
            return Math.Max(one, Math.Min(all, one * maxLines)) + Ui.S(4);
        }

        // 页眉与设置/汇报页一致；正文按内容高度排布，输入区固定在底部，选项区占余下空间。
        private void LayoutPending()
        {
            if (pnlPending == null || pnlBody == null) return;
            int w = ClientSize.Width;
            int h = pnlBody.Height;
            int cw = Math.Max(Ui.S(160), w - Ui.S(24));
            lblPendingTag.SetBounds(Ui.S(12), Ui.S(2), cw, Ui.S(31));
            lblPendingTitle.SetBounds(Ui.S(12), Ui.S(38), cw, LabelHeight(lblPendingTitle, cw, 4));
            lblPendingDetail.SetBounds(Ui.S(12), lblPendingTitle.Bottom + Ui.S(4), cw, LabelHeight(lblPendingDetail, cw, 4));
            int top = lblPendingDetail.Bottom + Ui.S(10);
            btnDelegate.SetBounds(Ui.S(12), h - Ui.S(34), cw, Ui.S(26));
            int customTop = btnDelegate.Top - Ui.S(62);
            bool approval = pendingKind == "approval";
            bool noOptions = !approval && flowOptions.Controls.Count == 0;
            if (noOptions) customTop = Math.Min(customTop, top);
            pnlCustom.SetBounds(Ui.S(12), customTop, cw, Ui.S(54));
            int flowBottom = approval ? Math.Min(btnDelegate.Top - Ui.S(8), top + Ui.S(52)) : customTop - Ui.S(6);
            flowOptions.SetBounds(Ui.S(12), top, cw, Math.Max(Ui.S(40), flowBottom - top));
            if (!approval)
            {
                int total = flowOptions.Padding.Vertical;
                foreach (Control c in flowOptions.Controls) { c.Margin = new Padding(0, Ui.S(3), 0, Ui.S(3)); total += c.Height + c.Margin.Vertical; }
                int optionWidth = total > flowOptions.Height ? cw - SystemInformation.VerticalScrollBarWidth : cw;
                foreach (Control c in flowOptions.Controls) c.Width = optionWidth;
            }
        }

        private void SubmitCustomOrMulti()
        {
            if (answering) return;
            if (questionIndex < 0 || questionIndex >= pendingQuestions.Count) return;
            Dictionary<string, object> q = pendingQuestions[questionIndex];
            List<object> options = JsonHelp.List(q, "options");
            bool multi = JsonHelp.Bool(q, "multiSelect", false);
            List<string> selected = new List<string>();
            string custom = tbCustom.Text.Trim();
            if (options.Count > 0)
            {
                if (multi)
                {
                    foreach (Control c in flowOptions.Controls)
                    {
                        CheckBox cb = c as CheckBox;
                        if (cb != null && cb.Checked) selected.Add(Convert.ToString(cb.Tag));
                    }
                }
                if (selected.Count == 0 && custom.Length == 0)
                {
                    SetFootOverride(multi ? "请勾选至少一项，或输入补充回答。" : "请点击一个选项，或输入其他回答。", true, 3.0);
                    return;
                }
            }
            else
            {
                if (custom.Length == 0)
                {
                    SetFootOverride("请先输入回答内容。", true, 3.0);
                    return;
                }
            }
            List<string> capturedSelected = selected;
            string capturedCustom = custom;
            Task ignored = RecordAndAdvanceAsync(capturedSelected, capturedCustom);
        }

        private async Task RecordAndAdvance(List<string> selected, string custom)
        {
            await RecordAndAdvanceAsync(selected, custom);
        }

        private async Task RecordAndAdvanceAsync(List<string> selected, string custom)
        {
            if (answering || questionIndex < 0 || questionIndex >= pendingQuestions.Count) return;
            Dictionary<string, object> q = pendingQuestions[questionIndex];
            Dictionary<string, object> ans = new Dictionary<string, object>();
            ans["id"] = JsonHelp.Str(q, "id");
            ans["selected"] = selected;
            if (custom.Length > 0) ans["custom"] = custom;
            pendingAnswers.Add(ans);
            if (questionIndex + 1 < pendingQuestions.Count)
            {
                questionIndex += 1;
                RenderCurrentQuestion();
                return;
            }
            answering = true;
            SetPendingEnabled(false);
            SetFootOverride("正在提交回答…", false, 1.5);
            Dictionary<string, object> payload = new Dictionary<string, object>();
            payload["id"] = currentPendingId;
            payload["answers"] = pendingAnswers;
            Dictionary<string, object> res = await bridge.PostJsonAsync("/answer", payload);
            if (IsDisposed || Disposing || currentPendingId != (string)payload["id"]) return;
            if (res != null && JsonHelp.Bool(res, "ok", false))
            {
                // 等下一轮 state 清空 pending 面板
            }
            else
            {
                answering = false;
                pendingAnswers.RemoveAt(pendingAnswers.Count - 1);
                SetPendingEnabled(true);
                string err = res != null ? JsonHelp.Str(res, "error", "提交失败") : "无法连接 DSH";
                SetFootOverride("提交失败：" + err, true, 5.0);
            }
        }

        private async Task SubmitApproval(string outcome)
        {
            if (answering || currentPendingId == null) return;
            answering = true;
            SetPendingEnabled(false);
            SetFootOverride("正在提交决定…", false, 1.5);
            Dictionary<string, object> payload = new Dictionary<string, object>();
            payload["id"] = currentPendingId;
            payload["outcome"] = outcome;
            Dictionary<string, object> res = await bridge.PostJsonAsync("/approval", payload);
            if (IsDisposed || Disposing || currentPendingId != (string)payload["id"]) return;
            if (!(res != null && JsonHelp.Bool(res, "ok", false)))
            {
                answering = false;
                SetPendingEnabled(true);
                string err = res != null ? JsonHelp.Str(res, "error", "提交失败") : "无法连接 DSH";
                SetFootOverride("提交失败：" + err, true, 5.0);
            }
        }

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr handle);
        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr handle);
        [DllImport("user32.dll")]
        private static extern bool ShowWindowAsync(IntPtr handle, int command);

        private static bool FocusDsh(Dictionary<string, object> res)
        {
            // 只定位桥接宿主或其桌面父进程，不能按窗口标题猜测浏览器标签。
            foreach (string key in new string[] { "hostPid", "parentPid" })
            {
                int pid = JsonHelp.Int(res, key, 0);
                if (pid <= 0) continue;
                try
                {
                    using (System.Diagnostics.Process proc = System.Diagnostics.Process.GetProcessById(pid))
                    {
                        if (!string.Equals(proc.ProcessName, "DeepSeek Harness", StringComparison.OrdinalIgnoreCase)) continue;
                        IntPtr hwnd = proc.MainWindowHandle;
                        if (hwnd == IntPtr.Zero) continue;
                        if (IsIconic(hwnd)) ShowWindowAsync(hwnd, 9);
                        if (SetForegroundWindow(hwnd)) return true;
                    }
                }
                catch (Exception ex) { Log("DSH focus: " + ex.Message); }
            }
            return false;
        }

        private async Task DelegatePending()
        {
            if (answering || currentPendingId == null) return;
            answering = true;
            string id = currentPendingId;
            SetPendingEnabled(false);
            Dictionary<string, object> res = await bridge.PostJsonAsync("/delegate", MakeDict("id", id));
            if (IsDisposed || Disposing || (currentPendingId != null && id != currentPendingId)) return;
            if (!(res != null && JsonHelp.Bool(res, "ok", false)))
            {
                if (currentPendingId != id) return;
                answering = false;
                SetPendingEnabled(true);
                SetFootOverride("未确认转交，请检查当前会话或重试。", true, 4.0);
                return;
            }
            string title = JsonHelp.Str(res, "sessionTitle");
            if (title.Length == 0) title = JsonHelp.Str(res, "sessionId", "原会话");
            SetFootOverride("已转交，请在 DSH 查看：" + title, false, 10.0);
            if (JsonHelp.Int(res, "remaining", 0) == 0)
            {
                SetExpanded(false);
                if (!FocusDsh(res) && tray != null && tray.Visible)
                    tray.ShowBalloonTip(4000, "请打开 DSH 处理请求", title, ToolTipIcon.Info);
            }
        }

        private void SetPendingEnabled(bool enabled)
        {
            foreach (Control c in flowOptions.Controls) c.Enabled = enabled;
            tbCustom.Enabled = enabled;
            btnSubmit.Enabled = enabled;
            btnDelegate.Enabled = enabled;
        }

        private static Dictionary<string, object> MakeDict(string key, object value)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d[key] = value;
            return d;
        }
    }

    internal static class Program
    {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        private static void Main(string[] args)
        {
            bool createdNew = false;
            using (Mutex mutex = new Mutex(true, "Local\\DshFloatWidget_SingleInstance_v1", out createdNew))
            {
                if (!createdNew) return;
                try { SetProcessDPIAware(); } catch { }
            Ui.Init();
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string dataDir = Path.Combine(appData, "dsh-float-widget");
                try { Directory.CreateDirectory(dataDir); } catch { }
                FloatForm.InitLog(dataDir);
                string bridgePath = Path.Combine(dataDir, "bridge.json");
                string settingsPath = Path.Combine(dataDir, "widget.json");
                bool open = false;
                bool hidden = false;
                for (int i = 0; i < args.Length; i++)
                {
                    string arg = args[i];
                    if (arg == "--bridge" && i + 1 < args.Length) { bridgePath = args[++i]; }
                    else if (arg == "--open" || arg == "--show") open = true;
                    else if (arg == "--hidden" || arg == "--tray") hidden = true;
                }
                if (hidden) open = false;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                using (FloatForm form = new FloatForm(bridgePath, settingsPath, open))
                {
                    Application.Run(form);
                }
            }
        }
    }
}
