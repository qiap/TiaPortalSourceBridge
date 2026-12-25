using System;
using System.Collections.Generic;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Principal;
using TiaPortalSourceBridge.Mcp;

namespace TiaPortalSourceBridge.Web
{
    internal sealed class OpennessUserStatus
    {
        public string user {get;set;}
        public string group {get;set;}
        public bool? token_member {get;set;}
        public bool? account_member {get;set;}
        public string message {get;set;}

        [DllImport("Netapi32.dll",CharSet=CharSet.Unicode)]
        private static extern int NetUserGetLocalGroups(string server,string user,int level,int flags,out IntPtr buffer,int max,out int count,out int total);
        [DllImport("Netapi32.dll")]
        private static extern int NetApiBufferFree(IntPtr buffer);

        internal static OpennessUserStatus Current()
        {
            var result=new OpennessUserStatus{group="Siemens TIA Openness"};
            using (var identity=WindowsIdentity.GetCurrent())
            {
                result.user=identity.Name;
                try
                {
                    var sid=(SecurityIdentifier)new NTAccount(Environment.MachineName,result.group).Translate(typeof(SecurityIdentifier));
                    result.token_member=new WindowsPrincipal(identity).IsInRole(sid);
                }
                catch(IdentityNotMappedException) { result.message="未找到本机 Siemens TIA Openness 组。"; return result; }
                catch(SystemException ex) { result.message="无法验证当前登录令牌："+ex.Message;return result; }
            }
            IntPtr buffer=IntPtr.Zero;
            try
            {
                string prefix=Environment.MachineName+@"\";
                string account=result.user.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)?result.user.Substring(prefix.Length):result.user;
                int count,total;
                if (NetUserGetLocalGroups(null,account,0,1,out buffer,-1,out count,out total)==0 && count==total)
                {
                    result.account_member=false;
                    for(int i=0;i<count;i++)
                    {
                        string name=Marshal.PtrToStringUni(Marshal.ReadIntPtr(buffer,i*IntPtr.Size));
                        if (string.Equals(name,result.group,StringComparison.OrdinalIgnoreCase)) {result.account_member=true;break;}
                    }
                }
            }
            finally { if (buffer!=IntPtr.Zero) NetApiBufferFree(buffer); }
            result.message=result.account_member==true && result.token_member==false?"已加入组，注销并重新登录 Windows 后生效。":
                result.token_member==true && result.account_member==false?"当前登录令牌仍有效，账户组成员关系已移除。":
                result.token_member==true?"当前登录已具备组权限。":result.account_member==false?"当前用户未加入该组。":"当前登录缺少组权限，账户成员关系待核实。";
            return result;
        }
    }

    internal sealed partial class WebServer
    {
        private readonly string mcpControlToken=Guid.NewGuid().ToString("N");
        private readonly object mcpCommands=new object();
        private OpennessUserStatus mcpUser;
        private DateTime mcpUserTime;
        private bool HandleMcpControl(HttpListenerContext context,string path)
        {
            if(path!="/api/mcp-control" && path!="/api/mcp-control/start" && path!="/api/mcp-control/stop") return false;
            var response=context.Response;
            var request=context.Request;
            response.Headers.Remove("Access-Control-Allow-Origin");
            response.Headers["Cache-Control"]="no-store";
            if(!IsDashboardOrigin(request)) { SendJson(response,403,new{error="请从本机看板操作。"});return true; }
            bool change=path!="/api/mcp-control";
            if(request.HttpMethod!=(change?"POST":"GET")) { SendJson(response,405,new{error="请求方式不正确。"});return true; }
            lock(mcpCommands)
            {
                try
                {
                    var host=DashboardHostControl.Status(_configPath);
                    if(change)
                    {
                        if(request.Headers["X-Mcp-Control"]!=mcpControlToken) {SendJson(response,403,new{error="控制会话已变化，请刷新。"});return true;}
                        if(path.EndsWith("/stop",StringComparison.Ordinal))
                        {
                            bool previous=host.paused;
                            if (host.state!="running" || host.generation!=request.Headers["X-Mcp-Generation"])
                                throw new InvalidOperationException("MCP 状态已变化，请刷新。");
                            DashboardHostControl.Pause(_configPath,true);
                            try { DashboardHostControl.Stop(_configPath,request.Headers["X-Mcp-Generation"],host); }
                            catch { if(!previous) DashboardHostControl.Pause(_configPath,false);throw; }
                        }
                        else
                        {
                            if(host.state!="stopped") throw new InvalidOperationException("已有 MCP 实例处于运行或退出状态，请刷新。");
                            DashboardHostControl.Pause(_configPath,false);
                            McpHostProcess.StartIfNeeded(_configPath);
                        }
                        host=DashboardHostControl.Status(_configPath);
                        if(path.EndsWith("/start",StringComparison.Ordinal) && host.state!="running")
                            throw new InvalidOperationException("尚未确认本配置的 MCP 就绪。请刷新状态或查看 last-mcp-host.log。");
                    }
                    if(mcpUser==null || DateTime.UtcNow-mcpUserTime>TimeSpan.FromSeconds(15))
                    { mcpUser=OpennessUserStatus.Current();mcpUserTime=DateTime.UtcNow; }
                    var trust=Openness.OpennessTrust.Installed(System.IO.Path.GetDirectoryName(_configPath));
                    SendJson(response,200,new{host=host,windows=mcpUser,openness_trust=trust,control_token=mcpControlToken});
                }
                catch(Exception ex) { SendJson(response,409,new{error=ex.GetBaseException().Message}); }
            }
            return true;
        }
    }
}
