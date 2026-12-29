// Compile with src/DshFloatWidget.cs and /main:PendingRefresh. No real bridge or desktop capture.
using System;
using System.Reflection;
using System.Windows.Forms;
using System.Web.Script.Serialization;
using System.IO;

class PendingRefresh
{
    static Form form;
    const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    static object Field(string key) { return form.GetType().GetField(key, Flags).GetValue(form); }
    static void Poll(string pending, string detail)
    {
        string json = "{\"ok\":true,\"pending\":" + pending + ",\"model\":{\"detailText\":\"" + detail + "\"}}";
        form.GetType().GetMethod("ApplyState", Flags).Invoke(form, new object[] { new JavaScriptSerializer().DeserializeObject(json) });
    }
    [STAThread] static void Main(string[] args)
    {
        DshFloatWidget.Ui.Init();
        string dir = Directory.CreateDirectory(Path.Combine(args[0], Guid.NewGuid().ToString("N"))).FullName;
        using (form = new DshFloatWidget.FloatForm(Path.Combine(dir, "bridge.json"), Path.Combine(dir, "widget.json"), true))
        {
            string a = "{\"id\":\"a\",\"kind\":\"approval\",\"toolName\":\"test\"}";
            Poll(a, "评分 61");
            Control flow = (Control)Field("flowOptions");
            Control first = flow.Controls[0];
            first.Enabled = false;
            for (int i = 0; i < 30; i++) Poll(a, "输入$1/输出$2");
            if (flow.Controls.Count != 2 || first != flow.Controls[0] || first.Enabled) throw new Exception("buttons rebuilt or re-enabled");
            Poll(a.Replace("\"a\"", "\"b\""), "");
            if (first == flow.Controls[0] || !flow.Controls[0].Enabled || ((Control)Field("lblModelMeta")).Text.Length != 0) throw new Exception("new request or hidden metadata");
            string q = "{\"id\":\"q\",\"kind\":\"question\",\"questions\":[{\"id\":\"1\",\"question\":\"test?\"}]}";
            Poll(q, "");
            Control input = (Control)Field("tbCustom");
            input.Text = "draft";
            for (int i = 0; i < 30; i++) Poll(q, "");
            if (input.Text != "draft") throw new Exception("draft lost");
            Poll("null", "");
            if (Field("currentPendingId") != null) throw new Exception("pending not cleared");
            Console.WriteLine("PASS: stable approval, new id, hidden metadata, question draft, cleared pending");
        }
    }
}
