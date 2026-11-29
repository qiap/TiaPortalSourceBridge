using System;
using System.Linq;
using System.IO;
using System.Web.Script.Serialization;

namespace TiaPortalSourceBridge.Mcp
{
    internal sealed class PortalToolProfiles
    {
        public string[] ToolProfiles { get; set; }
        internal static bool Allows(string[] selected, string profile)
        {
            return string.IsNullOrWhiteSpace(profile) || profile.Equals("core",StringComparison.OrdinalIgnoreCase) ||
                selected==null || selected.Length==0 || selected.Any(p=>string.Equals(p,"all",StringComparison.OrdinalIgnoreCase) ||
                string.Equals(p,profile,StringComparison.OrdinalIgnoreCase));
        }
        internal static void RequireSnapshot(string path,string name)
        {
            var options=new JavaScriptSerializer().Deserialize<PortalToolProfiles>(File.ReadAllText(path));
            string profile=(name=="tia_read_block" || name=="tia_read_blocks_batch")?"plc":"index";
            if (options==null || !Allows(options.ToolProfiles,profile))
                throw new InvalidOperationException("V21 配置已禁用该快照工具：" + name);
        }
    }
}
