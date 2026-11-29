using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using TiaPortalSourceBridge.Configuration;
using TiaPortalSourceBridge.Mcp;

namespace TiaPortalSourceBridge.Openness
{
    internal sealed class PlcImporter
    {
        private readonly AppConfig _config;
        private readonly OpennessSession _session;
        private readonly ReflectionApi _api;
        private PlcContext _plc;
        private object _plcSoftware;

        public PlcImporter(AppConfig config, OpennessSession session)
        {
            _config = config;
            _session = session;
            _api = session.Api;
        }

        public ImportResult Import(PlcContext plc, Action<Action> afterCommit = null)
        {
            _plc = plc;
            _plcSoftware = plc.Software;
            ExportManifest manifest = ReadManifest();
            var blocks = new BlockOperations(_session, plc);
            var blockGroups = new Lazy<ILookup<string, string>>(() =>
                PlcManifestVerification.GroupIndex(blocks.GetCachedBlocks(true), item => item.UnitName));
            var typeGroups = new Lazy<ILookup<string, string>>(() =>
                PlcManifestVerification.GroupIndex(blocks.GetCachedTypes(true), item => item.UnitName));
            string backupRoot = Path.Combine(Path.GetDirectoryName(_config.ConfigFilePath), "block-backups",
                "batch-cli-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N"));
            var backups = new Dictionary<ManifestEntry, string>();
            Console.WriteLine("PLC 对象备份目录：" + backupRoot);
            Action compile = afterCommit == null ? (Action)(() => {
                var compiled = _session.CompilePlc(plc);
                Console.WriteLine(compiled.ToReport());
                if (compiled.ErrorCount != 0) throw new InvalidOperationException("导入后 PLC 编译失败。");
            }) : null;
            ImportResult result = ManifestImport.Run(manifest.Objects, _config.SourceDirectory, ImportOrder,
                e => e.UnitName, _config.ContinueOnError,
                (entry, file) => {
                    string backup = backups[entry];
                    object current = FindExact(entry);
                    if ((current == null) != (backup == null))
                        throw new InvalidOperationException("软件单元内对象自预检后已改变：" + entry.Name);
                    if (current != null)
                    {
                        string original = File.ReadAllText(backup);
                        string live = blocks.Export(current);
                        if (!PlcManifestVerification.MatchesXml(original, live))
                            throw new InvalidOperationException("软件单元内对象与备份不一致：" + backup);
                    }
                    if (PlcManifestVerification.IsXml(entry)) ImportXml(entry, file, current != null);
                    else ImportSource(entry, file);
                },
                (entry, file) => {
                    PlcManifestVerification.ValidateIdentity(entry, File.ReadAllText(file));
                    bool known = PlcManifestVerification.HasExactTarget(PlcManifestVerification.IsType(entry) ?
                        typeGroups.Value : blockGroups.Value, entry, entry.UnitName);
                    object existing = FindExact(entry);
                    if (known != (existing != null)) throw new InvalidOperationException("目标组与当前目录清单不一致：" + entry.Name);
                    backups[entry] = existing == null ? null : BackupRecord.Write(backupRoot, entry.Name,
                        blocks.Export(existing), _session.GetProjectPath(), plc.DisplayName, entry.GroupPath, entry.Kind, entry.Name, (entry.UnitName ?? "").Trim());
                }, compile,
                (entry, file) => {
                    object current = FindExact(entry);
                    if (current == null) throw new InvalidDataException("指定软件单元及组内未找到回读对象：" + entry.Name);
                    string actual = PlcManifestVerification.IsXml(entry) ? blocks.Export(current) :
                        blocks.ExportReadableSource(SoftwareUnitHelper.ResolveContainer(_api, plc, entry.UnitName), current, "." + entry.Format.ToLowerInvariant());
                    if (!PlcManifestVerification.MatchesReadback(entry, File.ReadAllText(file), actual))
                    {
                        Directory.CreateDirectory(backupRoot);
                        string evidence = Path.Combine(backupRoot, "readback-" + Guid.NewGuid().ToString("N") + ".txt");
                        File.WriteAllText(evidence, actual, new UTF8Encoding(false));
                        throw new InvalidDataException("PLC 回读与请求不符，回读文件 " + evidence);
                    }
                }, afterCommit, uniquePlcNames: true);
            result.ErrorLogPath = UpdateFailureLog(result, manifest);

            if (result.FailureCount == 0 && _config.SaveProjectAfterImport)
            {
                _session.SaveProject();
                Console.WriteLine("TIA Portal 项目已保存。");
            }
            else if (result.FailureCount > 0 && _config.SaveProjectAfterImport)
            {
                Console.WriteLine("存在导入失败项，MVP 不自动保存部分成功的结果；请在 TIA Portal 中检查后手动保存或关闭项目放弃更改。");
            }

            return result;
        }

        private object FindExact(ManifestEntry entry)
        {
            object container = SoftwareUnitHelper.ResolveContainer(_api, _plc, entry.UnitName);
            bool type = PlcManifestVerification.IsType(entry);
            object group = EnsureGroup(_api.Get(container, type ? "TypeGroup" : "BlockGroup", true), entry.GroupPath, false);
            if (group == null) return null;
            object items = _api.Get(group, type ? "Types" : "Blocks", true);
            try { return _api.Invoke(items, "Find", entry.Name); }
            catch (MissingMethodException)
            {
                return _api.Items(items).SingleOrDefault(item => String.Equals(_api.GetString(item, "Name"), entry.Name, StringComparison.OrdinalIgnoreCase));
            }
        }

        private void ImportXml(ManifestEntry entry, string file, bool existed)
        {
            object container = SoftwareUnitHelper.ResolveContainer(_api, _plc, entry.UnitName);
            bool isType = string.Equals(entry.Kind, "Type", StringComparison.OrdinalIgnoreCase);
            object root = _api.Get(container, isType ? "TypeGroup" : "BlockGroup", true);
            object targetGroup = EnsureGroup(root, entry.GroupPath);
            object composition = _api.Get(targetGroup, isType ? "Types" : "Blocks", true);
            object options = _api.EnumValue("Siemens.Engineering.ImportOptions", existed ? "Override" : "None");
            if (_api.TryRequireType("Siemens.Engineering.SW.SWImportOptions") != null)
            {
                object swOpts = _api.CombineEnumFlags("Siemens.Engineering.SW.SWImportOptions",
                    new[] { "IgnoreStructuralChanges", "IgnoreMissingReferencedObjects" });
                _api.Invoke(composition, "Import", new FileInfo(file), options, swOpts);
            }
            else
            {
                _api.Invoke(composition, "Import", new FileInfo(file), options);
            }
        }

        private void ImportSource(ManifestEntry entry, string file)
        {
            string temporaryFile = CopyWithUtf8Bom(file);
            object externalSource = null;
            try
            {
                object container = SoftwareUnitHelper.ResolveContainer(_api, _plc, entry.UnitName);
                object externalGroup = _api.Get(container, "ExternalSourceGroup", false)
                    ?? _api.Get(_plcSoftware, "ExternalSourceGroup", true);
                object sources = _api.Get(externalGroup, "ExternalSources", true);
                string temporaryName = "CodexImport_" + Guid.NewGuid().ToString("N");
                externalSource = _api.Invoke(sources, "CreateFromFile", temporaryName, temporaryFile);
                object option = _api.EnumValueBySimpleName("None", "GenerateBlockOption", "GenerateBlockOptions");

                object root = string.Equals(entry.Kind, "Type", StringComparison.OrdinalIgnoreCase)
                    ? _api.Get(container, "TypeGroup", true)
                    : _api.Get(container, "BlockGroup", true);
                object targetGroup = EnsureGroup(root, entry.GroupPath);

                if (string.IsNullOrWhiteSpace(entry.GroupPath) && string.IsNullOrWhiteSpace(entry.UnitName))
                {
                    try { _api.Invoke(externalSource, "GenerateBlocksFromSource", option); }
                    catch (MissingMethodException) { _api.Invoke(externalSource, "GenerateBlocksFromSource"); }
                }
                else
                {
                    _api.Invoke(externalSource, "GenerateBlocksFromSource", targetGroup, option);
                }
            }
            finally
            {
                if (externalSource != null)
                {
                    try { _api.Invoke(externalSource, "Delete"); }
                    catch { }
                }
                try { File.Delete(temporaryFile); }
                catch { }
            }
        }

        private object EnsureGroup(object root, string groupPath, bool create = true)
        {
            object current = root;
            foreach (string name in PathTools.SplitGroupPath(groupPath))
            {
                object groups = _api.Get(current, "Groups", true);
                object next = _api.Items(groups).FirstOrDefault(g =>
                    string.Equals(_api.GetString(g, "Name"), name, StringComparison.OrdinalIgnoreCase));
                if (next == null && !create) return null;
                if (next == null)
                {
                    next = _api.Invoke(groups, "Create", name);
                }
                current = next;
            }
            return current;
        }

        private ExportManifest ReadManifest()
        {
            string path = Path.Combine(_config.SourceDirectory, "manifest.json");
            if (!File.Exists(path))
            {
                throw new FileNotFoundException("找不到 manifest.json。为避免把 XML 导入错误的对象组，MVP 只导入由 export 命令生成并保留 manifest 的目录。", path);
            }

            JavaScriptSerializer serializer = new JavaScriptSerializer();
            ExportManifest manifest = serializer.Deserialize<ExportManifest>(File.ReadAllText(path, Encoding.UTF8));
            if (manifest == null || manifest.Objects == null)
            {
                throw new InvalidOperationException("manifest.json 无效。");
            }
            return manifest;
        }

        private static string CopyWithUtf8Bom(string source)
        {
            string extension = Path.GetExtension(source);
            string destination = Path.Combine(Path.GetTempPath(), "TiaPortalSourceBridge_" + Guid.NewGuid().ToString("N") + extension);
            string text;
            using (StreamReader reader = new StreamReader(source, Encoding.UTF8, true))
            {
                text = reader.ReadToEnd();
            }
            File.WriteAllText(destination, text, new UTF8Encoding(true));
            return destination;
        }

        private string UpdateFailureLog(ImportResult result, ExportManifest manifest)
        {
            string directory = Path.GetDirectoryName(_config.ConfigFilePath);
            string path = Path.Combine(directory, "last-import-errors.log");
            if (result.FailureCount == 0)
            {
                try { if (File.Exists(path)) File.Delete(path); }
                catch { }
                return "";
            }

            StringBuilder text = new StringBuilder();
            text.AppendLine(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            text.AppendLine("Project: " + _config.ProjectPath);
            text.AppendLine("PLC source: " + _config.SourceDirectory);
            text.AppendLine("Manifest objects: " + (manifest.Objects == null ? 0 : manifest.Objects.Count));
            text.AppendLine("Succeeded: " + result.SuccessCount);
            text.AppendLine("Failed: " + result.FailureCount);
            text.AppendLine();

            for (int i = 0; i < result.Failures.Count; i++)
            {
                ImportFailure failure = result.Failures[i];
                ManifestEntry entry = failure.Entry;
                text.AppendLine("[" + (i + 1) + "] " + entry.RelativePath);
                text.AppendLine("Kind=" + entry.Kind + "; Name=" + entry.Name + "; Language=" + entry.Language + "; Format=" + entry.Format);
                text.AppendLine("First attempt:");
                text.AppendLine(failure.FirstError);
                text.AppendLine();
            }

            try
            {
                File.WriteAllText(path, text.ToString(), new UTF8Encoding(true));
                Console.Error.WriteLine("失败详情已写入: " + path);
                return path;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("无法写入导入失败日志: " + ex.Message);
                return "";
            }
        }

        private static int ImportOrder(ManifestEntry entry)
        {
            if (string.Equals(entry.Kind, "Type", StringComparison.OrdinalIgnoreCase)) return 0;
            if (IsDataBlock(entry)) return 3;
            if (!string.Equals(entry.Format, "XML", StringComparison.OrdinalIgnoreCase)) return 1;
            return 2;
        }

        private static bool IsDataBlock(ManifestEntry entry)
        {
            return string.Equals(entry.Kind, "Block", StringComparison.OrdinalIgnoreCase)
                && (string.Equals(entry.Format, "DB", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(entry.Language, "DB", StringComparison.OrdinalIgnoreCase));
        }


    }
}
