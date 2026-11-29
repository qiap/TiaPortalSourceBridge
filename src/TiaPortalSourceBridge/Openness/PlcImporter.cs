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

        public PlcImporter(AppConfig config, OpennessSession session)
        {
            _config = config;
            _session = session;
        }

        public ImportResult Import(PlcContext plc)
        {
            ExportManifest manifest = ReadManifest();
            var blocks = new BlockOperations(_session, plc);
            var blockGroups = new Lazy<ILookup<string, string>>(() =>
                PlcManifestVerification.GroupIndex(blocks.GetCachedBlocks(true), item => ""));
            var typeGroups = new Lazy<ILookup<string, string>>(() =>
                PlcManifestVerification.GroupIndex(blocks.GetCachedTypes(true), item => ""));
            string backupRoot = Path.Combine(Path.GetDirectoryName(_config.ConfigFilePath), "block-backups",
                "batch-cli-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N"));
            Console.WriteLine("工程块备份目录：" + backupRoot);
            ImportResult result = ManifestImport.Run(manifest.Objects, _config.SourceDirectory, ImportOrder,
                e => "", _config.ContinueOnError,
                (entry, file) => {
                    string expected = File.ReadAllText(file);
                    string backup;
                    object imported;
                    if (!PlcManifestVerification.IsXml(entry)) backup = blocks.ImportSource(expected, entry.Format, entry.Name, entry.GroupPath, backupRoot, true, out imported, true, true);
                    else if (PlcManifestVerification.IsType(entry)) backup = blocks.ImportType(expected, entry.GroupPath, backupRoot, true);
                    else backup = blocks.Import(expected, entry.GroupPath, backupRoot, true, out imported, false, true, true);
                    Console.WriteLine("  " + entry.Name + "：" + backup);
                },
                (entry, file) => {
                    PlcManifestVerification.ValidateIdentity(entry, File.ReadAllText(file));
                    PlcManifestVerification.HasExactTarget(PlcManifestVerification.IsType(entry) ?
                        typeGroups.Value : blockGroups.Value, entry, "");
                },
                () => {
                    CompileSummary summary = _session.CompilePlc(plc);
                    Console.WriteLine(summary.ToReport());
                    if (summary.ErrorCount > 0) throw new InvalidOperationException("导入后 PLC 编译出错，请核对工程及备份 " + backupRoot);
                },
                (entry, file) => {
                    string actual = blocks.ReadManifestObject(entry);
                    if (!PlcManifestVerification.MatchesReadback(entry, File.ReadAllText(file), actual))
                    {
                        Directory.CreateDirectory(backupRoot);
                        string evidence = Path.Combine(backupRoot, "readback-" + Guid.NewGuid().ToString("N") + ".txt");
                        File.WriteAllText(evidence, actual, new UTF8Encoding(false));
                        throw new InvalidDataException("导入后源码与回读不一致，回读文件 " + evidence);
                    }
                }, uniquePlcNames: true);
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
