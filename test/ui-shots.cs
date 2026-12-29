// UI screenshot harness: feeds fake state into FloatForm and captures every surface.
// Never touches the real bridge, mutex or widget.json.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace DshFloatWidgetShots
{
    internal static class Shots
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        static Form form;
        static Type type;
        static string outDir;

        static object Call(string name, params object[] args)
        {
            return type.GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).Invoke(form, args);
        }

        static object Field(string name)
        {
            return type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(form);
        }

        static void Pump(int ms)
        {
            DateTime end = DateTime.UtcNow.AddMilliseconds(ms);
            while (DateTime.UtcNow < end) { Application.DoEvents(); Thread.Sleep(15); }
        }

        static void Snap(string name, Rectangle r)
        {
            Pump(450);
            using (Bitmap b = new Bitmap(r.Width, r.Height))
            {
                using (Graphics g = Graphics.FromImage(b)) g.CopyFromScreen(r.Location, Point.Empty, r.Size);
                b.Save(Path.Combine(outDir, name + ".png"), ImageFormat.Png);
            }
        }

        static void Dump(params string[] names) { foreach (string n in names) { Control c = (Control)Field(n); File.AppendAllText(Path.Combine(outDir, "dump.txt"), n + " " + c.Bounds + " vis=" + c.Visible + "\r\n"); } }
        static void Snap(string name) { Snap(name, form.Bounds); }

        static void State(string json)
        {
            string common = "\"ok\":true,\"activeSession\":{\"id\":\"s1\",\"title\":\"优化悬浮窗界面风格\"},"
                + "\"sessions\":[{\"id\":\"s1\",\"title\":\"优化悬浮窗界面风格\",\"running\":true,\"pinned\":true},{\"id\":\"s2\",\"title\":\"整理发布说明\",\"running\":true}],"
                + "\"model\":{\"key\":\"a/b\",\"label\":\"DeepSeek-V4.1-Flash\",\"detailText\":\"评分 52.3 · 输入 ¥1.00 / 输出 ¥4.00\"},"
                + "\"models\":[{\"key\":\"a/b\",\"provider\":\"a\",\"id\":\"b\",\"label\":\"DeepSeek-V4.1-Flash\",\"detailText\":\"评分 52.3 · 输入 ¥1.00 / 输出 ¥4.00\"}]";
            string body = "{" + common + (json.Length > 0 ? "," + json : "") + "}";
            Call("ApplyState", new JavaScriptSerializer().DeserializeObject(body));
        }

        [STAThread]
        static void Main(string[] args)
        {
            SetProcessDPIAware(); DshFloatWidget.Ui.Init();
            outDir = args[0];
            Directory.CreateDirectory(outDir);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            Assembly asm = typeof(Shots).Assembly;
            type = asm.GetType("DshFloatWidget.FloatForm") ?? Array.Find(asm.GetTypes(), t => t.Name == "FloatForm");
            string tmp = Path.Combine(outDir, "_data");
            if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
            Directory.CreateDirectory(tmp);
            // 每次重置为默认外观（透明度 10%、毛玻璃 60%），既保证截图参数一致，也让设置页展示默认值。
            File.WriteAllText(Path.Combine(tmp, "widget.json"), "{\"opacity\":90,\"glassStrength\":60,\"shotOpacity\":90,\"shotGlass\":60,\"resident\":false}");
            form = (Form)Activator.CreateInstance(type, new object[] { Path.Combine(tmp, "bridge.json"), Path.Combine(tmp, "widget.json"), true });
            Form back = new Form { FormBorderStyle = FormBorderStyle.None, BackColor = Color.FromArgb(128, 128, 128), StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(0, 0, 1300, 900), TopMost = true, ShowInTaskbar = false };
            back.Show();
            form.Show();
            ((System.Windows.Forms.Timer)Field("pollTimer")).Stop();
            type.GetField("connected", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(form, true);
            form.Location = new Point(160, 80);

            string msgs = "\"messages\":[{\"role\":\"user\",\"text\":\"帮我把整体风格统一一下\"},{\"role\":\"assistant\",\"text\":\"好的，我先逐个界面截图，再对照设计规范找不一致的地方。\"}]";
            string progress = "\"running\":\"running\",\"progress\":{\"phase\":\"执行工具\",\"tool\":\"pwsh\",\"step\":4,\"toolsStarted\":6,\"toolsDone\":5,\"percent\":62,\"elapsedMs\":83000}";
            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            string report = "\"progressReport\":{\"active\":true,\"health\":\"ok\",\"healthText\":\"推进中\",\"modelLabel\":\"DeepSeek-V4.1-Flash\",\"title\":\"执行工具 pwsh\",\"detail\":\"第 4 步，已完成 5 个工具调用。\",\"intervalSeconds\":60,\"items\":[{\"at\":" + (nowMs - 60000) + ",\"kind\":\"tool\",\"title\":\"执行工具\",\"detail\":\"pwsh 读取源码\",\"health\":\"ok\"},{\"at\":" + (nowMs - 90000) + ",\"kind\":\"start\",\"title\":\"开始任务\",\"detail\":\"收到用户消息\",\"health\":\"done\"}]}";

            State("\"messages\":[]");
            Call("SetExpanded", true);
            form.Location = new Point(160, 80);
            Snap("01-empty");
            State(msgs + "," + progress + "," + report);
            Snap("02-chat-running");
            Call("SetReportOpen", true);
            Snap("03-report");
            Call("SetReportOpen", false);
            Call("SetSettingsOpen", true);
            Snap("04-settings");
            Call("SelectSettingsTab", true);
            Snap("05-settings-shot");
            Call("SelectSettingsTab", false);
            Call("SetSettingsOpen", false);
            State(msgs + ",\"pending\":{\"id\":\"p1\",\"kind\":\"approval\",\"type\":\"approval\",\"toolName\":\"pwsh\",\"reason\":\"需要写入工作区之外的目录。\"}");
            Snap("06-approval");
            State(msgs);
            State(msgs + ",\"pending\":{\"id\":\"p2\",\"kind\":\"question\",\"type\":\"question\",\"questions\":[{\"header\":\"范围\",\"question\":\"要优化哪些界面？\",\"options\":[{\"label\":\"全部界面\"},{\"label\":\"只改设置页\"}]}]}");
            Snap("07-question"); Dump("pnlPending","pnlCustom","flowOptions","btnDelegate");
            State(msgs);
            State(msgs + ",\"pending\":{\"id\":\"p3\",\"kind\":\"question\",\"type\":\"question\",\"questions\":[{\"question\":\"要保留哪些元素？\",\"multiSelect\":true,\"options\":[{\"label\":\"地图底纹\"},{\"label\":\"节点动画\"}]}]}");
            Snap("08-multi");
            State(msgs);
            State(msgs + "," + progress);
            // 不再截取窗口外的桌面区域（收起条与侧边书签属于独立置顶窗体）；本套只验证小窗自身。

            string longQ = "\"pending\":{\"id\":\"p4\",\"kind\":\"question\",\"type\":\"question\",\"questions\":[{\"header\":\"界面范围与视觉风格\",\"question\":\"这次整体优化应该覆盖哪些界面，并且是否需要同时统一按钮、滑条、开关与复选框的视觉语言？\",\"options\":[{\"label\":\"全部界面，包括聊天、设置、汇报、审批、提问以及截图提问窗口\"},{\"label\":\"只改设置页和汇报页，其它保持现状不变\"},{\"label\":\"只修裁切问题\"},{\"label\":\"先出方案再决定\"}]}]}";
            State(msgs);
            Call("SetExpanded", true);
            State(msgs + "," + longQ);
            Snap("12-long-question"); Dump("pnlPending","pnlCustom","flowOptions","btnDelegate");
            State(msgs);
            State(msgs + "," + longQ.Replace("p4", "p5").Replace("\"options\"", "\"multiSelect\":true,\"options\""));
            Snap("13-long-multi");
            State(msgs);
            State(msgs + ",\"pending\":{\"id\":\"p6\",\"kind\":\"question\",\"type\":\"question\",\"questions\":[{\"header\":\"补充\",\"question\":\"还有什么要求？\",\"options\":[]}]}");
            Snap("14-no-option");
            State(msgs);
            State(msgs + ",\"models\":[{\"key\":\"a\",\"provider\":\"p\",\"id\":\"m\",\"label\":\"Anthropic / claude-opus-5-6-thinking-very-long-model-name-preview\"}],\"model\":{\"key\":\"a\",\"label\":\"Anthropic / claude-opus-5-6-thinking-very-long-model-name-preview\"}");
            ((TextBox)Field("tbInput")).Text = "第一行输入内容\r\n第二行\r\n第三行\r\n第四行很长很长很长很长很长很长很长很长很长很长很长很长";
            Pump(200);
            Snap("15-long-input");

            Type askType = Array.Find(asm.GetTypes(), t => t.Name == "ShotAskForm");
            Bitmap shot = new Bitmap(640, 360);
            using (Graphics g = Graphics.FromImage(shot)) g.Clear(Color.FromArgb(60, 70, 90));
            Form ask = (Form)Activator.CreateInstance(askType, new object[] { shot, DshFloatWidget.Ui.K });
            ask.StartPosition = FormStartPosition.Manual;
            ask.Location = new Point(700, 80);
            ask.TopMost = true;
            ask.Show();
            Snap("11-shot-ask", ask.Bounds);
            Environment.Exit(0);
        }
    }
}
