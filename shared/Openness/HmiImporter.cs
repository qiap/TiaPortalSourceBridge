using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using System.Xml;
using TiaPortalSourceBridge.Mcp;
using TiaPortalSourceBridge.Configuration;

namespace TiaPortalSourceBridge.Openness
{
    internal sealed class HmiImporter
    {
        private readonly AppConfig _config;
        private readonly ReflectionApi _api;

        public HmiImporter(AppConfig config, ReflectionApi api)
        {
            _config = config;
            _api = api;
        }

        public ImportResult Import(HmiContext hmi, Action<Action> afterCommit = null, Action compile = null)
        {
            string root = HmiExporter.GetTargetDirectory(_config.SourceDirectory, hmi);
            string manifestPath = Path.Combine(root, "manifest.json");
            if (!File.Exists(manifestPath)) return new ImportResult();

            ExportManifest manifest = new JavaScriptSerializer().Deserialize<ExportManifest>(
                File.ReadAllText(manifestPath, Encoding.UTF8));
            if (manifest == null || manifest.Objects == null)
                throw new InvalidOperationException("HMI manifest.json 无效: " + manifestPath);

            string backupRoot = Path.Combine(Path.GetDirectoryName(_config.ConfigFilePath), "hmi-backups",
                "batch-cli-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N"));
            var before = new Dictionary<ManifestEntry, string>();
            Console.WriteLine("HMI 对象备份目录：" + backupRoot);
            return ManifestImport.Run(manifest.Objects, root, ImportOrder, e => "", _config.ContinueOnError,
                (entry, file) => {
                    string backup = before[entry];
                    object current = FindObject(hmi.Target, entry);
                    if ((backup == null) != (current == null) || (current != null &&
                        !HmiXmlIdentity.Equal(File.ReadAllText(backup), HmiOperations.ExportManifestXml(_api, current))))
                        throw new InvalidOperationException("HMI 对象自备份后已变化，请核对 " + entry.Name);
                    ImportEntry(hmi, entry, file, current != null);
                },
                (entry, file) => {
                    object existing = FindObject(hmi.Target, entry);
                    string original = existing == null ? null : HmiOperations.ExportManifestXml(_api, existing);
                    ValidateManifestObject(entry, File.ReadAllText(file), original);
                    before[entry] = original == null ? null : BackupRecord.Write(backupRoot, entry.Name, original,
                        _config.ProjectPath, hmi.DisplayName, entry.GroupPath, entry.Kind, entry.Name);
                }, compile,
                (entry, file) => {
                    object current = FindObject(hmi.Target, entry);
                    if (current == null) throw new InvalidDataException("HMI 回读找不到清单对象：" + entry.Name);
                    string actual = HmiOperations.ExportManifestXml(_api, current);
                    if (!HmiXmlIdentity.Equal(File.ReadAllText(file), actual))
                    {
                        Directory.CreateDirectory(backupRoot);
                        string evidence = Path.Combine(backupRoot, "readback-" + Guid.NewGuid().ToString("N") + ".txt");
                        File.WriteAllText(evidence, actual, new UTF8Encoding(false));
                        throw new InvalidDataException("HMI 回读与请求不一致，回读文件 " + evidence);
                    }
                }, afterCommit);
        }

        internal static void ValidateManifestObject(ManifestEntry entry, string xml, string original)
        {
            var doc = HmiValidation.Parse(xml);
            var objects = doc.SelectNodes("/Document/*[starts-with(local-name(),'Hmi.')]");
            if (objects.Count != 1 || !String.Equals(entry.Format, "XML", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("每个 HMI 清单条目需要一个 XML 对象：" + entry.Name);
            XmlNode obj = objects[0];
            if (entry.Kind == "HmiScreenGlobalElements" || entry.Kind == "HmiScreenOverview")
            {
                if (original == null || entry.Name != entry.Kind.Substring(3) || !String.IsNullOrEmpty(entry.GroupPath) ||
                    HmiValidation.Parse(original).SelectSingleNode("/Document/*[starts-with(local-name(),'Hmi.')]").Name != obj.Name)
                    throw new InvalidDataException("无法核实目标 HMI 系统画面身份：" + entry.Name);
                return;
            }
            string rootType = entry.Kind == "HmiTag" ? "Hmi.Tag.Tag" : HmiOperations.Kinds.Select(k => k[1])
                .SingleOrDefault(k => "Hmi" + k.Split('.').Last() == entry.Kind);
            string name = HmiValidation.Value(obj, "AttributeList/Name");
            if (name.Length == 0 && entry.Kind == "HmiScreenSlidein") name = HmiValidation.Value(obj, "AttributeList/SlideinType");
            if (rootType != obj.Name || !String.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("HMI 清单名称或类型与 XML 不一致：" + entry.Name);
        }

        private object FindObject(object target, ManifestEntry entry)
        {
            if (entry.Kind == "HmiScreenGlobalElements") return _api.Get(target, "ScreenGlobalElements", true);
            if (entry.Kind == "HmiScreenOverview") return _api.Get(target, "ScreenOverview", true);
            object collection = ResolveComposition(target, entry, false);
            if (collection == null) return null;
            try
            {
                object item = _api.Invoke(collection, "Find", entry.Name);
                if (item != null) return item;
            }
            catch (MissingMethodException) { }
            return _api.Items(collection).SingleOrDefault(item => {
                string name = _api.GetString(item, "Name");
                if (String.IsNullOrWhiteSpace(name)) name = _api.GetString(item, "SlideinType");
                return String.Equals(String.IsNullOrWhiteSpace(name) ? entry.Kind : name, entry.Name, StringComparison.OrdinalIgnoreCase);
            });
        }

        private void ImportEntry(HmiContext hmi, ManifestEntry entry, string file, bool existed)
        {
            object options = _api.EnumValue("Siemens.Engineering.ImportOptions", existed ? "Override" : "None");
            if (entry.Kind == "HmiScreenGlobalElements")
            {
                _api.Invoke(hmi.Target, "ImportScreenGlobalElements", new FileInfo(file), options);
            }
            else if (entry.Kind == "HmiScreenOverview")
            {
                _api.Invoke(hmi.Target, "ImportScreenOverview", new FileInfo(file), options);
            }
            else
            {
                object composition = ResolveComposition(hmi.Target, entry, true);
                _api.Invoke(composition, "Import", new FileInfo(file), options);
            }
        }

        private object ResolveComposition(object target, ManifestEntry entry, bool create)
        {
            if (entry.Kind == "HmiScreen") return FolderComposition(target, "ScreenFolder", "Screens", entry.GroupPath, create);
            if (entry.Kind == "HmiScreenTemplate") return FolderComposition(target, "ScreenTemplateFolder", "ScreenTemplates", entry.GroupPath, create);
            if (entry.Kind == "HmiScreenPopup") return FolderComposition(target, "ScreenPopupFolder", "ScreenPopups", entry.GroupPath, create);
            if (entry.Kind == "HmiVBScript") return FolderComposition(target, "VBScriptFolder", "VBScripts", entry.GroupPath, create);
            if (entry.Kind == "HmiTagTable") return FolderComposition(target, "TagFolder", "TagTables", entry.GroupPath, create);
            if (entry.Kind == "HmiTag")
            {
                IList<string> parts = PathTools.SplitGroupPath(entry.GroupPath);
                if (parts.Count == 0) throw new InvalidOperationException("HMI Tag 缺少变量表路径: " + entry.Name);
                string tableName = parts[parts.Count - 1];
                string folderPath = string.Join("/", parts.Take(parts.Count - 1));
                object tables = FolderComposition(target, "TagFolder", "TagTables", folderPath, create);
                object table = tables == null ? null : _api.Invoke(tables, "Find", tableName);
                if (table == null && !create) return null;
                if (table == null) throw new InvalidOperationException("找不到 HMI 变量表: " + entry.GroupPath);
                return _api.Get(table, "Tags", true);
            }
            if (entry.Kind == "HmiScreenSlidein") return _api.Get(_api.Get(target, "ScreenSlideinFolder", true), "ScreenSlideins", true);
            if (entry.Kind == "HmiTextList") return _api.Get(target, "TextLists", true);
            if (entry.Kind == "HmiGraphicList") return _api.Get(target, "GraphicLists", true);
            if (entry.Kind == "HmiCycle") return _api.Get(target, "Cycles", true);
            if (entry.Kind == "HmiConnection") return _api.Get(target, "Connections", true);
            throw new InvalidOperationException("不支持的 HMI 对象类型: " + entry.Kind);
        }

        private object FolderComposition(object target, string rootProperty, string itemProperty, string groupPath, bool create)
        {
            object folder = _api.Get(target, rootProperty, true);
            foreach (string name in PathTools.SplitGroupPath(groupPath))
            {
                object folders = _api.Get(folder, "Folders", true);
                object child = _api.Items(folders).FirstOrDefault(x =>
                    string.Equals(_api.GetString(x, "Name"), name, StringComparison.OrdinalIgnoreCase));
                if (child == null && !create) return null;
                if (child == null) child = _api.Invoke(folders, "Create", name);
                folder = child;
            }
            return _api.Get(folder, itemProperty, true);
        }

        private static int ImportOrder(ManifestEntry entry)
        {
            if (entry.Kind == "HmiConnection" || entry.Kind == "HmiCycle") return 0;
            if (entry.Kind == "HmiTagTable" || entry.Kind == "HmiTag") return 1;
            if (entry.Kind == "HmiVBScript" || entry.Kind == "HmiTextList" || entry.Kind == "HmiGraphicList") return 2;
            if (entry.Kind == "HmiScreenTemplate") return 3;
            return 4;
        }


    }
}
