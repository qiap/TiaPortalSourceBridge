using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace TiaPortalSourceBridge.Openness
{
    internal sealed class BackupRecord
    {
        public int Version { get; set; }
        public string ProjectPath { get; set; }
        public string Plc { get; set; }
        public string GroupPath { get; set; }
        public string UnitName { get; set; }
        public string Kind { get; set; }
        public string Name { get; set; }
        public string CreatedAtUtc { get; set; }
        public string Sha256 { get; set; }

        public static string Write(string root, string label, string xml, string project, string plc,
            string group, string kind, string name, string unitName = null)
        {
            const string metadataSuffix = ".meta.json";
            string key = Guid.NewGuid().ToString("N");
            string prefix = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff") + "-";
            string file = prefix + PathTools.SafeName(label) + "-" + key + ".xml";
            // Reserve the sidecar length before writing either file. A long label must
            // not create an apparently restorable XML without identity and hash metadata.
            int available = 259 - Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar).Length - 1 - metadataSuffix.Length;
            if (file.Length > available) file = key + ".xml";
            if (file.Length > available)
                throw new PathTooLongException("备份目录过长，请使用更短的目录。未创建备份。");
            Directory.CreateDirectory(root);
            string path = Path.Combine(root, file);
            var record = new BackupRecord
            {
                Version = 1, ProjectPath = Path.GetFullPath(project), Plc = plc,
                GroupPath = PathTools.NormalizeGroupPath(group), UnitName = unitName, Kind = kind, Name = name,
                CreatedAtUtc = DateTime.UtcNow.ToString("o"), Sha256 = Hash(xml)
            };
            // Both files must be durable before the caller changes the engineering object.
            string metadata = new JavaScriptSerializer().Serialize(record);
            File.WriteAllText(path, xml, new UTF8Encoding(false));
            File.WriteAllText(path + metadataSuffix, metadata, new UTF8Encoding(false));
            return path;
        }

        public static BackupRecord Read(string path, string xml, string project, string plc)
        {
            string metadataPath = path + ".meta.json";
            if (!File.Exists(metadataPath)) return null; // Legacy XML backups remain usable.
            BackupRecord record = new JavaScriptSerializer().Deserialize<BackupRecord>(File.ReadAllText(metadataPath, Encoding.UTF8));
            if (record == null || record.Version != 1 || record.GroupPath == null
                || string.IsNullOrWhiteSpace(record.ProjectPath) || string.IsNullOrWhiteSpace(record.Plc)
                || string.IsNullOrWhiteSpace(record.Kind) || string.IsNullOrWhiteSpace(record.Name))
                throw new InvalidOperationException("备份元数据无效。");
            if (!string.Equals(record.Sha256, Hash(xml), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("备份 XML 内容与指纹不一致，拒绝恢复。");
            if (!string.Equals(Path.GetFullPath(record.ProjectPath), Path.GetFullPath(project), StringComparison.OrdinalIgnoreCase)
                || !string.Equals(record.Plc, plc, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("备份所属工程或 PLC 与当前目标不一致，拒绝恢复。");
            return record;
        }

        internal void CheckUnit(string targetUnit)
        {
            // Legacy metadata predates Software Units. New unit-bound records require an explicit matching target.
            if (UnitName != null && !String.Equals(UnitName, (targetUnit ?? "").Trim(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("备份的软件单元与选择的目标不一致：" + UnitName);
        }

        private static string Hash(string xml)
        {
            using (SHA256 hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(xml))).Replace("-", "");
        }
    }
}
