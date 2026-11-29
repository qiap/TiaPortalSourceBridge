using System;
using System.Diagnostics;
using System.Net;
using System.Threading;
using System.Windows.Forms;
using TiaPortalSourceBridge.Interactive;
using TiaPortalSourceBridge.Configuration;

namespace TiaPortalSourceBridge.Web
{
    internal sealed partial class WebServer
    {
        private int projectPickerOpen;

        private static string PickProject(string previous)
        {
            using (var owner = new Form())
            {
                owner.ShowInTaskbar = false;
                owner.TopMost = true;
                owner.Opacity = 0;
                owner.Show();
                return InteractiveLauncher.ChooseProject(previous, owner);
            }
        }

        internal static string RunProjectPicker(bool interactive, string previous, Func<string,string> select)
        {
            if (!interactive) throw new InvalidOperationException("当前服务没有交互桌面，请手动填写工程路径。");
            Exception error = null;
            string selected = "";
            var picker = new Thread(delegate() {
                try { selected = select(previous) ?? ""; }
                catch (Exception ex) { error = ex; }
            });
            picker.IsBackground = true;
            picker.SetApartmentState(ApartmentState.STA);
            picker.Start();
            picker.Join();
            if (error != null) throw new InvalidOperationException("无法打开文件选择框，请手动填写工程路径。", error);
            return selected;
        }

        private void HandleDashboardLookup(HttpListenerContext ctx, string route, string rootDir)
        {
            var req = ctx.Request;
            var res = ctx.Response;
            res.Headers.Remove("Access-Control-Allow-Origin");
            res.Headers["Cache-Control"] = "no-store";
            if (req.RemoteEndPoint == null || !IPAddress.IsLoopback(req.RemoteEndPoint.Address) || !IsDashboardOrigin(req))
            {
                SendJson(res,403,new {error="请从本机看板操作。"});
                return;
            }
            bool browse = route == "/api/project/browse";
            if (req.HttpMethod != (browse ? "POST" : "GET")) { SendJson(res,405,new {error="请求方法无效。"}); return; }
            string project = RecentSettings.Load(rootDir).LastProjectPath;
            if (string.IsNullOrWhiteSpace(project)) project = _config.ProjectPath;
            if (browse)
            {
                if (Interlocked.CompareExchange(ref projectPickerOpen,1,0) != 0) { SendJson(res,409,new {error="文件选择框已经打开。"}); return; }
                try
                {
                    bool desktop;
                    using (var process = Process.GetCurrentProcess()) desktop = Environment.UserInteractive && process.SessionId != 0;
                    string selected = RunProjectPicker(desktop, project, PickProject);
                    SendJson(res,200,new {cancelled=selected.Length == 0,path=selected});
                }
                catch (InvalidOperationException ex) { SendJson(res,400,new {error=ex.Message}); }
                finally { Interlocked.Exchange(ref projectPickerOpen,0); }
                return;
            }
            string owner = GetQueryParam(req,"plc_name");
            if (string.IsNullOrWhiteSpace(owner) || !PathsEqual(project,GetQueryParam(req,"project_path")) || !actionTargets.Verify(project,owner,GetQueryParam(req,"target_token")))
            { SendJson(res,409,new {error="工程或 PLC 已变化，请重新检索。"}); return; }
            int offset;
            if (!int.TryParse(GetQueryParam(req,"offset"),out offset) || offset < 0) { SendJson(res,400,new {error="分页位置无效。"}); return; }
            try
            {
                var page = ReadIndex(project,store => store.Declarations(owner,GetQueryParam(req,"id"),GetQueryParam(req,"hash"),offset));
                SendJson(res,200,page);
            }
            catch (Exception ex) { SendJson(res,409,new {error=ex.Message}); }
        }
    }
}
