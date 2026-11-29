using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Xml;
using System.Text.RegularExpressions;
using TiaPortalSourceBridge.Mcp;
using TiaPortalSourceBridge.Web;

namespace TiaPortalSourceBridge.Openness
{
    internal static class PlcManifestVerification
    {
        internal static bool IsXml(ManifestEntry entry) { return String.Equals(entry.Format, "XML", StringComparison.OrdinalIgnoreCase); }
        internal static bool IsType(ManifestEntry entry) { return String.Equals(entry.Kind, "Type", StringComparison.OrdinalIgnoreCase); }

        internal static ILookup<string, string> GroupIndex(IEnumerable<CachedBlockEntry> entries, Func<CachedBlockEntry, string> unit)
        {
            return entries.ToLookup(e => (unit(e) ?? "") + "\0" + e.Name, e => e.GroupPath ?? "", StringComparer.OrdinalIgnoreCase);
        }

        internal static bool HasExactTarget(ILookup<string, string> groups, ManifestEntry entry, string unit)
        {
            string[] candidates = groups[(unit ?? "").Trim() + "\0" + entry.Name].ToArray();
            if (candidates.Length > 1 || (candidates.Length == 1 && !String.Equals(candidates[0],
                PathTools.NormalizeGroupPath(entry.GroupPath), StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("工程内同名对象有歧义或组路径与清单不一致：" + entry.Name);
            return candidates.Length == 1;
        }

        internal static void ValidateIdentity(ManifestEntry entry, string source)
        {
            if (!IsType(entry) && !String.Equals(entry.Kind, "Block", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("当前 PLC 清单需要 Block 或 Type 对象：" + entry.Name);
            if (IsXml(entry))
            {
                XmlDocument doc = BlockOperations.ParsePlcObject(source);
                XmlNode obj = doc.SelectSingleNode("/Document/*[starts-with(local-name(),'SW.')]");
                XmlNode name = obj.SelectSingleNode("AttributeList/Name");
                bool kindMatches = IsType(entry) ? obj.Name.StartsWith("SW.Types.", StringComparison.Ordinal) : obj.Name.StartsWith("SW.Blocks.", StringComparison.Ordinal);
                if (!kindMatches || name == null || !String.Equals(name.InnerText.Trim(), entry.Name, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("清单名称或类型与 XML 声明不一致：" + entry.Name);
                return;
            }
            string format = (entry.Format ?? "").ToLowerInvariant();
            if ((IsType(entry) ? format != "udt" : !new[] { "scl", "db", "awl" }.Contains(format)) ||
                !SourceDeclaresOnly(source, entry.Name, format))
                throw new InvalidDataException("源码应包含与清单名称及格式对应的单个导出对象：" + entry.Name);
        }

        private static bool SourceDeclaresOnly(string source, string name, string format)
        {
            MatchCollection matches = BlockOperations.SourceHeaderRegex.Matches(source);
            if (matches.Count != 1) return false;
            string keyword = matches[0].Value.TrimStart().Split((char[])null, StringSplitOptions.RemoveEmptyEntries)[0].ToUpperInvariant();
            if (format == "udt" ? keyword != "TYPE" : format == "db" ? keyword != "DATA_BLOCK" :
                (keyword == "TYPE" || keyword == "DATA_BLOCK")) return false;
            return String.Equals(name,
                matches[0].Groups[1].Success ? matches[0].Groups[1].Value : matches[0].Groups[2].Value,
                StringComparison.OrdinalIgnoreCase);
        }

        internal static bool MatchesReadback(ManifestEntry entry, string expected, string actual)
        {
            if (!IsXml(entry))
                return expected.Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd('\n') ==
                    actual.Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd('\n');
            return MatchesXml(expected, actual);
        }

        internal static bool MatchesXml(string expected, string actual)
        {
            var comparison = SemanticDiff.Compare(expected, actual);
            if (comparison.status == "structural") return comparison.changes.Count == 0;
            // V21 also exports named value types. Retain their complete object payload if the semantic model has no grammar.
            var expectedObject = ReadRawObject(expected);
            var actualObject = ReadRawObject(actual);
            return String.Equals(expectedObject, actualObject, StringComparison.Ordinal);
        }

        private static string ReadRawObject(string xml)
        {
            var doc = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
            using (var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
                doc.Load(reader);
            return doc.SelectSingleNode("/Document/*[starts-with(local-name(),'SW.')]").OuterXml;
        }

    }
}
