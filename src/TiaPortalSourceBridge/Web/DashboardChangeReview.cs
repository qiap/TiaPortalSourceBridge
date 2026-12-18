using System;
using System.IO;
using System.Net;
using TiaPortalSourceBridge.Mcp;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace TiaPortalSourceBridge.Web
{
    internal sealed partial class WebServer
    {
        // Mounted inside HandleIo after the dashboard origin check, with CORS disabled.
        private bool HandleChangeReview(HttpListenerContext context,string path)
        {
            const string prefix="/api/io/change-review/";
            if(!path.StartsWith(prefix,StringComparison.Ordinal)) return false;
            var request=context.Request;
            var response=context.Response;
            response.Headers["Cache-Control"]="no-store";
            string action=path.Substring(prefix.Length);
            if(request.HttpMethod!="POST") {SendJson(response,405,new{error="只接受 POST。"});return true;}
            bool decision=action=="decision" || action=="policy";
            if(decision && (String.IsNullOrEmpty(request.Headers["Origin"]) || request.RemoteEndPoint==null ||
                 !IPAddress.IsLoopback(request.RemoteEndPoint.Address))) {
                SendJson(response,403,new{error="请在本机看板确认变更。"});return true;
            }
            try {
                if(request.ContentLength64<0 || request.ContentLength64>(action=="lad"?24*1024*1024:16384))
                    throw new ArgumentException("请求过大，请缩小范围。");
                var args=RequestJson().Deserialize<Map>(ReadBody(request));
                if(args==null) throw new ArgumentException("缺少请求。");
                if(action=="lad") { SendJson(response,200,McpServer.LadAnalysis(args));return true; }
                if(action=="sample") {
                    SendJson(response,200,new{before_xml=LadBuilder.Generate(McpServer.DemoLad(false),"V17"),
                        after_xml=LadBuilder.Generate(McpServer.DemoLad(true),"V17")});return true;
                }
                string project=Text(args,"project_path"),plc=Text(args,"plc_name");
                string root=ChangeReview.Root(_configPath),id=Text(args,"id"),fingerprint=Text(args,"fingerprint");
                if(!File.Exists(project) || String.IsNullOrWhiteSpace(plc) || !actionTargets.Verify(project,plc,Text(args,"target_token")))
                    throw new InvalidOperationException("工程或 PLC 已改变，请重新核对。");
                object result;
                if(action=="list") result=new {required=ChangeReview.Enabled(root,project,plc),items=ChangeReview.List(root,project,plc)};
                else if(action=="detail") {
                    var sources=ChangeReview.Sources(root,project,plc,id,fingerprint);
                    int index;
                    if(!Int32.TryParse(Text(args,"index"),out index)||index<0||index>=sources.Length)
                        throw new ArgumentException("请选择有效的方案对象。");
                    var source=sources[index];
                    var diff=SemanticDiff.Compare(source.before,source.after);
                    result=new {review=ChangeReview.Query(root,project,plc,id),index,source,semantic=diff};
                } else if(decision) {
                    object confirm,choice;
                    string key=action=="policy"?"required":"approve";
                    if(!args.TryGetValue("confirm",out confirm) || !Equals(confirm,true) ||
                       !args.TryGetValue(key,out choice) || !(choice is bool))
                        throw new InvalidOperationException("需要在看板明确确认本次决定。");
                    lock(selectionGate) {
                        if(action=="policy") {
                            ChangeReview.SetPolicy(root,project,plc,(bool)choice);
                            result=new {required=ChangeReview.Enabled(root,project,plc)};
                        } else result=ChangeReview.Decide(root,project,plc,id,fingerprint,(bool)choice);
                    }
                } else {SendJson(response,404,new{error="未知审查入口。"});return true;}
                SendJson(response,200,result);
            } catch(Exception ex) {SendJson(response,409,new {error=ex.Message});}
            return true;
        }
    }
}
