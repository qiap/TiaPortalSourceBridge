using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using Microsoft.Win32;
using TiaPortalSourceBridge.Configuration;

namespace TiaPortalSourceBridge.Openness
{
    // Read-only. Group membership and an executable's firewall record are independent.
    internal sealed class OpennessTrust
    {
        internal const string Root = @"SOFTWARE\Siemens\Automation\Openness\";
        internal const string RelativeExe = @"src\TiaPortalSourceBridge\bin\Release\net48\TiaPortalSourceBridge.exe";
        public string version { get; private set; }
        public string executable { get; private set; }
        public string state { get; private set; }
        public bool matched { get { return state=="matched"; } }
        public string message { get; private set; }

        internal static string Subkey(string target)
        {
            var v=PortalVersions.Normalize(target);
            if (v==null) throw new ArgumentException("无法识别 Openness 版本。");
            return Root+(v=="V21" ? @"AllowList\" : v.Substring(1)+@".0\Whitelist\")+"TiaPortalSourceBridge.exe";
        }

        // A valid entry wins regardless of stale siblings. Never match a different binary by filename alone.
        internal static string Compare(string path, string stamp, string hash, IEnumerable<string[]> entries)
        {
            string result="missing";
            foreach (var entry in entries) {
                if (result=="missing") result="other_path";
                if (!string.Equals(entry[0],path,StringComparison.OrdinalIgnoreCase)) continue;
                if (!string.Equals(entry[2],hash,StringComparison.Ordinal)) {
                    if(result!="timestamp_changed")result="hash_changed";
                } else if (!string.Equals(entry[1],stamp,StringComparison.Ordinal)) result="timestamp_changed";
                else return "matched";
            }
            return result;
        }

        private static OpennessTrust Status(string target,string path,string status)
        {
            string text;
            switch(status) {
                case "matched": text="路径、文件指纹和修改时间一致。"; break;
                case "missing": text="没有登记此程序。"; break;
                case "other_path": text="仅找到其他目录的登记。"; break;
                case "hash_changed": text="文件指纹已变更。"; break;
                case "timestamp_changed": text="文件修改时间已变更。"; break;
                case "missing_exe": text="未找到对应引擎，请检查安装目录。"; break;
                case "not_detected": text="未检测到受支持的 Openness PublicAPI，请检查安装。"; break;
                default: text="无法核对白名单，请检查注册表读取权限及程序文件。"; break;
            }
            return new OpennessTrust { version=target, executable=path, state=status,message=text };
        }

        internal static OpennessTrust Inspect(string target,string path)
        {
            try {
                if (!File.Exists(path)) return Status(target,path,"missing_exe");
                var entries=new List<string[]>();
                using (var machine=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64))
                using (var app=machine.OpenSubKey(Subkey(target),false)) {
                    if (app!=null) foreach (var name in app.GetSubKeyNames())
                        using (var row=app.OpenSubKey(name,false)) {
                            if (row!=null) entries.Add(new[]{row.GetValue("Path") as string,row.GetValue("DateModified") as string,row.GetValue("FileHash") as string});
                        }
                }
                using (var stream=File.OpenRead(path))
                using (var sha=SHA256.Create()) {
                    string hash=Convert.ToBase64String(sha.ComputeHash(stream));
                    string time=File.GetLastWriteTimeUtc(path).ToString("yyyy/MM/dd HH:mm:ss.fff",CultureInfo.InvariantCulture);
                    return Status(target,path,Compare(path,time,hash,entries));
                }
            } catch (Exception ex) {
                Console.Error.WriteLine("[Openness] "+target+" 白名单检查失败 "+ex.GetType().Name);
                return Status(target,path,"unavailable");
            }
        }
        internal static OpennessTrust Current(string target)
        { return Inspect(target,Assembly.GetEntryAssembly().Location); }

        internal static List<OpennessTrust> Installed(string directory)
        {
            var rows=new List<OpennessTrust>();
            try {
                using (var machine=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64)) {
                    for(int major=16;major<=21;major++) {
                        using (var api=machine.OpenSubKey(Root+major+@".0\PublicAPI",false))
                            if(api==null) continue;
                        var folder=major==21 ? Path.Combine(directory,"engines","v21") : directory;
                        rows.Add(Inspect("V"+major,Path.Combine(folder,RelativeExe)));
                    }
                }
                if (rows.Count==0) rows.Add(Status("Openness","","not_detected"));
            } catch (Exception ex) {
                Console.Error.WriteLine("[Openness] 检查安装版本失败 "+ex.GetType().Name);
                rows.Add(Status("Openness","","unavailable"));
            }
            return rows;
        }
        internal string Hint()
        {
            return "[Openness] "+version+" "+message+" "+executable+
                (matched ? "" : " 请核对安装目录，必要时在看板「本机 MCP 服务」中注册白名单。首次连接请检查博途授权窗口。");
        }
    }
}
