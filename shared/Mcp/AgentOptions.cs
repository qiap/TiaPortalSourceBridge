using System;
using System.IO;
using System.Collections.Generic;

namespace TiaPortalSourceBridge.Mcp
{
    // Catalog selection is local to each stdio client, including clients of the same pipe host.
    // It can narrow the published roster. It never grants permissions or enables disabled tools.
    internal sealed class AgentOptions
    {
        internal static AgentOptions Default = new AgentOptions(false, null);
        internal readonly bool Compact;
        internal readonly string Version;
        internal const string Field = "_tiaBridgeCatalog";

        internal AgentOptions(bool compact, string version) { Compact = compact; Version = version; }

        internal const string SettingsFile = "mcp-client-catalog.txt";

        internal static AgentOptions Parse(string value)
        {
            string[] parts=value.Split(':');
            if (parts.Length!=2 || (parts[0]!="full" && parts[0]!="compact"))
                throw new ArgumentException("工具清单仅支持 full 或 compact，版本为 auto 或 V16 至 V21。");
            return new AgentOptions(parts[0]=="compact",parts[1]=="auto"?null:PortalRoute.Exact(parts[1]));
        }
        internal string Setting { get { return (Compact?"compact":"full") + ":" + (Version??"auto"); } }
        internal static AgentOptions Load(string configPath)
        {
            string file=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(configPath)),SettingsFile);
            var info=new FileInfo(file);
            if (!info.Exists) return new AgentOptions(false,null);
            if (info.Length>64 || (info.Attributes & FileAttributes.ReparsePoint)!=0)
                throw new InvalidDataException("MCP 清单配置文件无效。");
            return Parse(File.ReadAllText(file).Trim());
        }

        internal static bool Configure(string[] args, bool native21, string configPath)
        {
            try {
                bool? compact = null;
                string version = null;
                for (int i = 1; i < args.Length; i++) {
                    var arg = args[i];
                    if (arg == "--profile") {
                        if (compact.HasValue || ++i == args.Length || (args[i] != "compact" && args[i] != "full"))
                            throw new ArgumentException("--profile 仅支持 full 或 compact。");
                        compact = args[i] == "compact";
                    } else if (arg == "--portal-version") {
                        if (version != null || ++i == args.Length) throw new ArgumentException("--portal-version 需要唯一版本。");
                        version = PortalRoute.Exact(args[i]);
                    } else if (arg.StartsWith("--profile=",StringComparison.Ordinal) || arg.StartsWith("--portal-version=",StringComparison.Ordinal)) {
                        throw new ArgumentException("请将参数和值分开，例如 --profile compact --portal-version V17。");
                    } else if (arg == "--config" || arg == "--project") i++;
                }
                Default = args[0].Equals("mcp-client",StringComparison.OrdinalIgnoreCase) && !compact.HasValue && version==null
                    ? Load(configPath) : new AgentOptions(compact == true,version);
                if (native21) PortalRoute.RequireMatch(Default.Version,"V21");
                return true;
            } catch (Exception e) { Console.Error.WriteLine(e.Message); return false; }
        }

        // The pipe carries one JSON object per line. Leave arguments (including XML, signatures
        // and JSON numbers) byte-for-byte intact, without parsing large submissions twice.
        internal static string Relay(string line)
        {
            if (!Default.Compact && Default.Version == null) return line;
            var input = line.TrimStart('\uFEFF',' ','\t','\r');
            if (input.Length < 2 || input[0] != '{' || input.Substring(1).TrimStart().StartsWith("}",StringComparison.Ordinal)) return line;
            return "{\"" + Field + "\":\"" + Default.Setting + "\"," + input.Substring(1);
        }

        internal static AgentOptions Request(Dictionary<string,object> request)
        {
            object raw;
            if (!request.TryGetValue(Field,out raw)) return Default;
            var selected=Parse(Convert.ToString(raw));
            PortalRoute.RequireMatch(Default.Version,selected.Version);
            return new AgentOptions(Default.Compact || selected.Compact, selected.Version ?? Default.Version);
        }
    }
}
