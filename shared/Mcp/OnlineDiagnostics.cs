using System;
using System.Collections.Generic;
using System.IO;
using TiaPortalSourceBridge.Indexing;

namespace TiaPortalSourceBridge.Mcp
{
    internal sealed partial class McpServer
    {
        private Dictionary<string,object> DiagnoseOnline(Dictionary<string,object> args)
        {
            const string tool="tia_read_blocks_batch";
            string path=StringArg(args,"project_path"), owner=StringArg(args,"plc_name");
            if (!Path.IsPathRooted(path) || !File.Exists(path) || string.IsNullOrWhiteSpace(owner))
                throw new ArgumentException("请指定本机工程完整路径及索引中的 PLC 完整名称。");
            path=Path.GetFullPath(path);
            string version=PortalRoute.FromProject(path);
            CheckSnapshotProfile(tool,version);
            var request=new Dictionary<string,object>(args);
            request["format"]="readable";
            request["read_mode"]="cache";
            request["project_path"]=path;
            if (BlockReadNames(tool,request).Length>8)throw new ArgumentException("联合诊断最多 8 个块。");
            BlockReadMode(request);
            var store=new ProjectIndexStore(path,version);
            var sample=(Dictionary<string,object>)_online.Call("tia_online_diagnose",args);
            var values=(Dictionary<string,object>)sample["structuredContent"];
            object source;
            bool sourceOk=false;
            try
            {
                if(string.IsNullOrEmpty(store.Load().project_path_hash))
                    throw new InvalidOperationException("旧快照未绑定工程路径，请下次离线时刷新。");
                var reply=ReadCachedSnapshot(tool,request,store);
                source=reply["structuredContent"];
                sourceOk=!(bool)reply["isError"];
            }
            catch(Exception ex) { source=Dict("ok",false,"error",ex.Message,"write_baseline",false); }
            return ToolResult("变量来自指定的在线只读会话，程序来自工程快照。未验证二者版本一致，采样可能跨扫描周期。",
                !sourceOk || (bool)sample["isError"], Dict("project_path",path,"portal_version",version,"plc_name",owner,
                "read_only",true,"source_verified_against_cpu",false,"write_baseline",false,
                "source_available",sourceOk,"source",source,"sample",values));
        }
    }
}
