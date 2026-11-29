using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using TiaPortalSourceBridge.Configuration;
using TiaPortalSourceBridge.Indexing;
using TiaPortalSourceBridge.Mcp;
using TiaPortalSourceBridge.Openness;

namespace TiaPortalSourceBridge.Web
{
    internal sealed partial class WebServer
    {
        private static string[] NativeProgrammingLanguages(string version)
        {
            string sdk=OpennessSdk.FindInstalled(version);
            if(string.IsNullOrEmpty(sdk))return new string[0];
            if(version=="V21")sdk=Path.Combine(Path.GetDirectoryName(sdk),"Siemens.Engineering.Step7.dll");
            var type=Assembly.ReflectionOnlyLoadFrom(sdk).GetType("Siemens.Engineering.SW.Blocks.ProgrammingLanguage",true);
            return type.GetFields(BindingFlags.Static|BindingFlags.Public).Select(f=>f.Name).ToArray();
        }
        private bool HandleProgrammingPreferences(HttpListenerContext context,string path)
        {
            if(path!="/api/io/programming-preferences")return false;
            var request=context.Request;var response=context.Response;
            response.Headers["Cache-Control"]="no-store";
            try {
                if(request.HttpMethod=="POST") {
                    if(request.ContentLength64<0||request.ContentLength64>8192){SendJson(response,413,new{error="偏好请求过大。"});return true;}
                    var args=RequestJson().Deserialize<Dictionary<string,object>>(ReadBody(request));
                    if(args==null||!args.ContainsKey("revision"))throw new ArgumentException("缺少编程偏好版本，请重新读取。");
                    var p=ProgrammingPreferences.Save(_configPath,Text(args,"language"),Text(args,"placement"),Text(args,"revision"));
                    SendJson(response,200,new{preferences=p});
                } else if(request.HttpMethod=="GET") {
                    string project=GetQueryParam(request,"project_path"),plc=GetQueryParam(request,"plc_name"),version="";
                    string[] native=new string[0],observed=new string[0];
                    var warnings=new List<string>();
                    if(!string.IsNullOrWhiteSpace(project)||!string.IsNullOrWhiteSpace(plc)) {
                        if(string.IsNullOrWhiteSpace(plc)||!File.Exists(project)||!actionTargets.Verify(project,plc,GetQueryParam(request,"target_token")))
                            throw new InvalidOperationException("当前工程或 PLC 已切换，请重新读取。");
                        version=PortalVersions.FromProjectPath(project);
                        if(!string.IsNullOrEmpty(version)) {
                            try {native=NativeProgrammingLanguages(version);} catch(Exception e){warnings.Add("SDK 语言元数据读取失败："+e.GetBaseException().Message);}
                            try {
                                var index=new ProjectIndexStore(project,version);
                                if(index.Exists)observed=index.Load().objects.Where(e=>e.kind=="plc.block"&&e.owner==plc&&!string.IsNullOrWhiteSpace(e.language))
                                    .Select(e=>e.language).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s=>s,StringComparer.Ordinal).ToArray();
                            } catch(Exception e){warnings.Add("工程索引语言读取失败："+e.GetBaseException().Message);}
                        }
                    }
                    var references=ProgrammingPreferences.ReferenceLanguages;
                    var nonLanguages=ProgrammingPreferences.NonLanguages;
                    var choices=references.Concat(native).Concat(observed).Distinct(StringComparer.OrdinalIgnoreCase).Except(nonLanguages,StringComparer.OrdinalIgnoreCase)
                        .Select(s=>new{id=s,in_sdk=native.Contains(s,StringComparer.OrdinalIgnoreCase),in_project=observed.Contains(s,StringComparer.OrdinalIgnoreCase)}).ToArray();
                    SendJson(response,200,new{preferences=ProgrammingPreferences.Read(_configPath),choices,version,sdk_available=native.Length>0,warnings});
                } else {SendJson(response,405,new{error="请使用 GET 或 POST。"});}
            } catch(Exception e){SendJson(response,e is ArgumentException?400:409,new{error=e.Message});}
            return true;
        }
    }
}
