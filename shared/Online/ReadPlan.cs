using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace TiaPortalSourceBridge.Online
{
    internal sealed partial class OnlineTools
    {
        internal OnlineProfile ReadProfile(Dictionary<string,object> args,string path)
        {
            // Portable installations may have no site-specific tag files. Never silently
            // substitute aliases, or turn a failed explicit profile load into raw access.
            if(!args.ContainsKey("profile_path") && !File.Exists(path) &&
               !Flag(args,"enable_simulation_writes") && !string.IsNullOrWhiteSpace(Text(args,"ip")) &&
               !string.IsNullOrWhiteSpace(Text(args,"transport")))
                return new OnlineProfile { Name="absolute-read-only",Ip=Text(args,"ip"),
                    Rack=0,Slot=1,Tags=new OnlineTag[0],AddressEvidence="operator_supplied_absolute_addresses" };
            if(!File.Exists(path))throw new ArgumentException("缺少点表。请明确提供有效 profile_path，或使用明确的 IP 和通信方式读取绝对地址。");
            var loaded=json.Deserialize<OnlineProfile>(File.ReadAllText(path,System.Text.Encoding.UTF8));
            ValidateProfile(loaded);
            return loaded;
        }

        private sealed class ReadItem { internal string Name; internal OnlineTag Tag; internal PlcAddress Address; }
        private sealed class ReadGroup { internal int StartIndex, EndIndex, Db, Offset, Length; internal byte Area; }
        private sealed class ReadPlan { internal ReadItem[] Items; internal ReadGroup[] Groups; }
        // Bounded per-session cache. Keys preserve requested spelling and order for response compatibility.
        private readonly Dictionary<string, ReadPlan> readPlans = new Dictionary<string, ReadPlan>(StringComparer.Ordinal);
        private ReadPlan Plan(string[] names)
        {
            string key = string.Concat(names.Select(n => n.Length + ":" + n));
            ReadPlan plan;
            if (readPlans.TryGetValue(key, out plan)) return plan;
            var items = names.Select(n => new ReadItem { Name = n, Tag = Resolve(n) }).ToArray();
            foreach (var item in items) item.Address = PlcAddress.ParseRead(item.Tag.Address, item.Tag.Type);
            items = items.OrderBy(v => v.Address.Area).ThenBy(v => v.Address.Db).ThenBy(v => v.Address.Offset).ToArray();
            var groups = new List<ReadGroup>();
            for (int i = 0; i < items.Length;)
            {
                int end = i + 1, start = items[i].Address.Offset, limit = start + items[i].Address.Size, db = items[i].Address.Db;
                byte area=items[i].Address.Area;
                // Never span address spaces or include unrequested gaps in I/Q/M.
                while (end < items.Length && items[end].Address.Area==area && items[end].Address.Db==db &&
                       items[end].Address.Offset <= limit && items[end].Address.Offset + items[end].Address.Size - start <= 200)
                { limit = Math.Max(limit, items[end].Address.Offset + items[end].Address.Size); end++; }
                groups.Add(new ReadGroup { StartIndex = i, EndIndex = end, Area = area, Db = db, Offset = start, Length = limit - start });
                i = end;
            }
            plan = new ReadPlan { Items = items, Groups = groups.ToArray() };
            if (readPlans.Count >= 32) readPlans.Clear();
            readPlans.Add(key, plan);
            return plan;
        }
        private Dictionary<string,object> ReadCore(string[] names, CancellationToken cancel)
        {
            var plan=Plan(names);var requests=plan.Items;
            var values=new Dictionary<string,object>();bool complete=true;
            string started=Stamp();
            foreach(var group in plan.Groups)
            {
                int i=group.StartIndex,end=group.EndIndex,start=group.Offset,db=group.Db,limit=start+group.Length;
                cancel.ThrowIfCancellationRequested();
                try
                {
                    byte[] bytes=connection.ReadArea(group.Area,db,start,limit-start);string timestamp=Stamp();
                    for(int j=i;j<end;j++)
                    {
                        var item=requests[j];
                        var address=item.Address;
                        object decoded=address.Decode(bytes,address.Offset-start);
                        bool finite=!(decoded is float) || (!float.IsNaN((float)decoded) && !float.IsInfinity((float)decoded));
                        var row=Map("value",finite?decoded:null,"quality",finite?"good":"bad",
                            "timestamp_utc",timestamp,"address",item.Tag.Address,"type",address.Type);
                        if(!finite){row["error"]="Non-finite REAL";complete=false;}
                        if(address.Type.Equals("Word",StringComparison.OrdinalIgnoreCase))
                        {
                            int word=Convert.ToInt32(decoded);
                            row["hex"]="16#"+word.ToString("X4");
                            row["bits_lsb_first"]=Enumerable.Range(0,16).Select(b=>(word>>b)&1).ToArray();
                        }
                        values[item.Name]=row;
                    }
                    lastRead=DateTime.UtcNow;
                }
                catch(Exception ex)
                {
                    complete=false;lastError=ex.Message;
                    for(int j=i;j<end;j++)values[requests[j].Name]=Map("value",null,"quality","bad","timestamp_utc",Stamp(),"address",requests[j].Tag.Address,"error",ex.Message);
                    // Protocol/transport errors must not leave a poisoned stream in service.
                    if(!(ex is IOException)||!ex.Message.StartsWith("ReadVar item error",StringComparison.Ordinal))
                    {Disconnect();for(int j=end;j<requests.Length;j++)values[requests[j].Name]=Map("value",null,"quality","bad","timestamp_utc",Stamp(),"error","Connection closed after communication failure.");break;}
                }
            }
            return Map("session_id",sessionId,"target",ip,"rack",rack,"slot",slot,"read_only",true,"started_utc",started,"completed_utc",Stamp(),"complete",complete,"atomic_across_groups",false,"values",values);
        }
        // Called under the same lock as sampling. No automatic connection or session switch.
        private object DiagnosticSample(Dictionary<string,object> args)
        {
            if (writesEnabled || string.IsNullOrEmpty(sessionId) || sessionId!=Text(args,"session_id") ||
                string.IsNullOrEmpty(ip) || !string.Equals(ip,Text(args,"expected_target"),StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("诊断需要匹配的只读会话和目标 IP。请核对 tia_online_status。");
            var read=Read(Names(args));
            return Result("已按指定会话采样。",read,!(bool)read["complete"]);
        }
    }
}
