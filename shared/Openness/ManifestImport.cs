using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace TiaPortalSourceBridge.Openness
{
    internal sealed class UnconfirmedImportException : IOException
    {
        internal UnconfirmedImportException(ManifestEntry entry, Exception inner) :
            base("导入结果待核对，批次已停止。对象 " + entry.Name + "，文件 " + entry.RelativePath + "。 " + inner.Message, inner) { }
    }

    // Used by the legacy CLI PLC and HMI importers in both engineering engines.
    internal static class ManifestImport
    {
        private sealed class Source
        {
            internal ManifestEntry Entry;
            internal string Path;
            internal byte[] Hash;
        }

        internal static ImportResult Run(IList<ManifestEntry> entries, string root, Func<ManifestEntry, int> order,
            Func<ManifestEntry, string> unit, bool continueOnError, Action<ManifestEntry, string> import,
            Action<ManifestEntry, string> preflight = null, Action compile = null, Action<ManifestEntry, string> readBack = null,
            Action<Action> afterCommit = null, bool uniquePlcNames = false)
        {
            if (entries == null || entries.Any(e => e == null || String.IsNullOrWhiteSpace(e.Name)
                || String.IsNullOrWhiteSpace(e.Kind) || String.IsNullOrWhiteSpace(e.RelativePath)))
                throw new InvalidDataException("导入清单缺少对象名称、类型或路径。");
            var result = new ImportResult();
            var targets = new List<Source>();
            var files = new List<Source>();
            var applied = new List<Source>();
            var identities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            foreach (var entry in entries.OrderBy(order).ThenBy(e => e.GroupPath).ThenBy(e => e.Name))
            {
                string identity = String.Join("\0", (unit(entry) ?? "").Trim(), entry.Kind,
                    uniquePlcNames ? "" : PathTools.NormalizeGroupPath(entry.GroupPath), entry.Name);
                if (!identities.Add(identity)) throw new InvalidDataException("导入清单重复指定同一个目标对象：" + entry.Name);
                string path = Path.GetFullPath(Path.Combine(root, entry.RelativePath));
                if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("导入文件超出源码目录。");
                targets.Add(new Source { Entry = entry, Path = path });
            }
            foreach (var target in targets)
            {
                try
                {
                    using (var stream = File.OpenRead(target.Path))
                    using (var sha = SHA256.Create())
                    {
                        if (preflight != null) preflight(target.Entry, target.Path);
                        target.Hash = sha.ComputeHash(stream);
                        files.Add(target);
                    }
                }
                catch (IOException ex)
                {
                    LocalFailure(result, target.Entry, ex);
                    if (!continueOnError) return result;
                }
            }

            foreach (var file in files)
            {
                try
                {
                    // Hold the same file read-only through the native invocation, including external-source generation.
                    using (var stream = File.OpenRead(file.Path))
                    using (var sha = SHA256.Create())
                    {
                        if (!file.Hash.SequenceEqual(sha.ComputeHash(stream))) throw new IOException("导入文件在预检后已变化。");
                        try { import(file.Entry, file.Path); }
                        catch (Exception ex) { throw new UnconfirmedImportException(file.Entry, ex); }
                    }
                    applied.Add(file);
                    result.SuccessCount++;
                    Console.WriteLine("[导入] " + file.Entry.RelativePath);
                }
                catch (UnconfirmedImportException) { throw; }
                catch (IOException ex)
                {
                    LocalFailure(result, file.Entry, ex);
                    if (!continueOnError) break;
                }
            }
            if (applied.Count > 0 && (compile != null || readBack != null))
            {
                Action verify = () => {
                    var current = applied[0];
                    try
                    {
                        if (compile != null) compile();
                        if (readBack != null) foreach (var file in applied)
                        {
                            current = file;
                            using (var stream = File.OpenRead(file.Path))
                            using (var sha = SHA256.Create())
                            {
                                if (!file.Hash.SequenceEqual(sha.ComputeHash(stream)))
                                    throw new IOException("无法以已变化的源文件核对工程。");
                                readBack(file.Entry, file.Path);
                            }
                        }
                    }
                    catch (Exception ex) { throw new UnconfirmedImportException(current.Entry, ex); }
                };
                if (afterCommit == null) verify();
                else afterCommit(verify);
            }
            return result;
        }

        private static void LocalFailure(ImportResult result, ManifestEntry entry, Exception error)
        {
            result.FailureCount++;
            result.Failures.Add(new ImportFailure { Entry = entry, FirstError = error.ToString() });
            Console.Error.WriteLine("[导入前检查失败] " + entry.RelativePath + " " + error.Message);
        }
    }
}
