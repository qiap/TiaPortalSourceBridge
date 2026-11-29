using System;
using System.IO;
using System.Security.Cryptography;

namespace TiaPortalSourceBridge.Mcp
{
    internal static class RuntimeIntegrity
    {
        // Release packages carry the list of immutable runtime components. User configuration is editable.
        public static bool CheckStartup(string command)
        {
            if (command != "web" && command != "gui" && command != "dashboard" && command != "mcp-host" &&
                command != "online-host" && command != "mcp" && command != "mcp-project-worker" && command != "mcp-dashboard-client") return true;
            try
            {
                string bin = Path.GetDirectoryName(typeof(RuntimeIntegrity).Assembly.Location);
                const string suffix = @"\src\TiaPortalSourceBridge\bin\Release\net48";
                if (!bin.EndsWith(suffix,StringComparison.OrdinalIgnoreCase)) return true;
                string root = bin.Substring(0,bin.Length-suffix.Length);
                if (root.EndsWith(@"\engines\v21",StringComparison.OrdinalIgnoreCase))
                    root = Path.GetDirectoryName(Path.GetDirectoryName(root));
                return Verify(root);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("便携包校验失败：" + e.Message);
                return false;
            }
        }

        internal static bool Verify(string root)
        {
            string manifest = Path.Combine(root,"runtime-components.sha256");
            StreamReader reader;
            try { reader = File.OpenText(manifest); }
            catch (FileNotFoundException) { return true; } // Existing installations and source builds.
            using (reader)
            using (var sha = SHA256.Create())
            {
                int count=0;
                string line;
                while ((line=reader.ReadLine())!=null)
                {
                    if (line.Length < 67 || line.Substring(64,2) != "  ") throw new InvalidDataException("组件清单格式错误。");
                    string relative=line.Substring(66);
                    string file=Path.GetFullPath(Path.Combine(root,relative));
                    if (Path.IsPathRooted(relative) || !file.StartsWith(Path.GetFullPath(root).TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("组件路径无效。");
                    using (var input = File.OpenRead(file))
                    {
                        string hash = BitConverter.ToString(sha.ComputeHash(input)).Replace("-","");
                        if (!hash.Equals(line.Substring(0,64),StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("组件内容与发行包不一致：" + relative);
                    }
                    count++;
                }
                if (count==0) throw new InvalidDataException("组件清单为空。");
            }
            return true;
        }
    }
}
