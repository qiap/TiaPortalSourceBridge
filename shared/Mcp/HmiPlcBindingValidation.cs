using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;

namespace TiaPortalSourceBridge.Mcp
{
    // Offline evidence only. A connection-to-PLC map must come from the caller's
    // verified engineering context; classic Openness cannot enumerate integrated connections.
    internal static class HmiPlcBindingValidation
    {
        internal sealed class Field
        {
            internal string Name, Type;
            internal int Bit, Size;
            internal bool Accessible;
            internal List<Field> Children;
            internal bool IsArray;
        }
        internal sealed class Layout
        {
            internal string Name;
            internal int Number, Bits;
            internal bool Standard;
            internal readonly List<Field> Fields = new List<Field>();
        }
        internal static string DbName(XmlNode tag)
        {
            string symbol = HmiValidation.Value(tag, "LinkList/ControllerTag/Name");
            return symbol;
        }
        internal static int? DbNumber(XmlNode tag)
        {
            var m = Regex.Match(HmiValidation.Value(tag, "AttributeList/LogicalAddress"), @"^%?DB(\d+)\.DB[XBWD]\d+(?:\.[0-7])?$", RegexOptions.IgnoreCase);
            int number;
            return m.Success && int.TryParse(m.Groups[1].Value, out number) ? (int?)number : null;
        }
        internal static Layout ReadLayout(string xml, Func<string, string> loadType = null)
        {
            var doc = HmiValidation.Parse(xml);
            var db = doc.SelectSingleNode("/Document/SW.Blocks.GlobalDB");
            if (db == null) throw new InvalidOperationException("只支持可导出的全局 DB；实例 DB 尚不能核验。");
            var layout = new Layout { Name = HmiValidation.Value(db, "AttributeList/Name"), Number = int.Parse(HmiValidation.Value(db, "AttributeList/Number")),
                Standard = HmiValidation.Value(db, "AttributeList/MemoryLayout") == "Standard" };
            var sections = db.SelectNodes("AttributeList/Interface/*[local-name()='Sections']/*[local-name()='Section' and @Name='Static']");
            if (sections.Count != 1) throw new InvalidOperationException("无法唯一解析 DB 静态接口。");
            int offset = 0;
            var reader = new LayoutReader(layout, loadType);
            foreach (XmlNode member in sections[0].SelectNodes("*[local-name()='Member']")) reader.Read(member, layout.Name, ref offset, true, 0);
            layout.Bits = Align(offset, 16);
            return layout;
        }
        private static int Align(int bit, int boundary) { return checked((bit + boundary - 1) / boundary * boundary); }
        private static int Size(string type)
        {
            switch (type.ToLowerInvariant())
            {
                case "bool": return 1;
                case "byte": case "char": case "sint": case "usint": return 8;
                case "word": case "int": case "uint": case "date": case "s5time": return 16;
                case "dword": case "dint": case "udint": case "real": case "time": case "tod": case "time_of_day": return 32;
                case "lword": case "lint": case "ulint": case "lreal": return 64;
                default: return 0;
            }
        }
        private static readonly Regex ArrayType = new Regex(@"^Array\s*\[\s*(-?\d+)\s*\.\.\s*(-?\d+)\s*\]\s+of\s+(.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        internal static bool ArrayBounds(string type, out int lo, out int hi, out string element)
        {
            var match = ArrayType.Match(type);
            lo = hi = 0; element = match.Groups[3].Value.Trim();
            return match.Success && int.TryParse(match.Groups[1].Value, out lo) && int.TryParse(match.Groups[2].Value, out hi)
                && hi >= lo && (long)hi - lo < 100000;
        }
        private static string Canonical(string type)
        {
            int lo, hi; string element;
            return ArrayBounds(type, out lo, out hi, out element) ? "Array[" + lo + ".." + hi + "] of " + element : type;
        }
        private static bool Same(string a, string b)
        { return string.Equals(Canonical(a), Canonical(b), StringComparison.OrdinalIgnoreCase); }

        private sealed class LayoutReader
        {
            private readonly Layout layout;
            private readonly Func<string, string> loadType;
            private readonly Dictionary<string, XmlNode[]> definitions = new Dictionary<string, XmlNode[]>(StringComparer.Ordinal);
            internal LayoutReader(Layout layout, Func<string, string> loadType) { this.layout = layout; this.loadType = loadType; }

            private XmlNode[] Members(XmlNode declaration, string type)
            {
                bool udt = type.Length > 2 && type[0] == '"' && type[type.Length - 1] == '"';
                if (!udt && !Same(type, "Struct")) throw new InvalidOperationException("不支持的 PLC 成员类型：" + type);
                var children = declaration.SelectNodes("*[local-name()='Member'] | *[local-name()='Sections']/*[local-name()='Section' and @Name='None']/*[local-name()='Member']").Cast<XmlNode>().ToArray();
                if (children.Length > 0) return children;
                if (!udt || loadType == null) throw new InvalidOperationException("缺少 PLC 类型定义：" + type);
                string name = type.Substring(1, type.Length - 2);
                if (definitions.TryGetValue(name, out children)) return children;
                var def = HmiValidation.Parse(loadType(name)).SelectSingleNode("/Document/SW.Types.PlcStruct");
                if (def == null || HmiValidation.Value(def, "AttributeList/Name") != name)
                    throw new InvalidOperationException("PLC 数据类型身份不符：" + type);
                children = def.SelectNodes("AttributeList/Interface/*[local-name()='Sections']/*[local-name()='Section' and @Name='None']/*[local-name()='Member']").Cast<XmlNode>().ToArray();
                if (children.Length == 0) throw new InvalidOperationException("PLC 数据类型未导出成员：" + type);
                return definitions[name] = children;
            }
            internal Field Read(XmlNode member, string prefix, ref int bit, bool visible, int depth)
            {
                visible &= !member.SelectNodes("*[local-name()='AttributeList']/*[local-name()='BooleanAttribute' and (@Name='ExternalAccessible' or @Name='ExternalVisible')]")
                    .Cast<XmlNode>().Any(n => n.InnerText.Equals("false", StringComparison.OrdinalIgnoreCase));
                return Expand(member, prefix + "." + member.Attributes["Name"].Value, member.Attributes["Datatype"].Value, ref bit, visible, depth);
            }
            private Field Expand(XmlNode member, string name, string type, ref int bit, bool accessible, int depth)
            {
                if (depth > 32 || layout.Fields.Count >= 100000) throw new InvalidOperationException("DB 接口超过核验范围。");
                int width = Size(type);
                bit = Align(bit, width == 1 ? 1 : width == 8 ? 8 : 16);
                var field = new Field { Name = name, Type = type.Trim('"'), Bit = bit, Accessible = accessible };
                layout.Fields.Add(field);
                if (width > 0) bit = checked(bit + width);
                else
                {
                    int lo, hi; string element;
                    field.Children = new List<Field>();
                    if (ArrayBounds(type, out lo, out hi, out element))
                    {
                        field.IsArray = true;
                        for (long i = lo; i <= hi; i++) field.Children.Add(Expand(member, name + "[" + i + "]", element, ref bit, accessible, depth + 1));
                    }
                    else foreach (var child in Members(member, type)) field.Children.Add(Read(child, name, ref bit, accessible, depth + 1));
                    bit = Align(bit, 16);
                }
                field.Size = bit - field.Bit;
                return field;
            }
        }

        internal static bool AllowsLiveType(XmlNode tag)
        {
            string type = HmiValidation.Value(tag, "LinkList/DataType/Name");
            if (!Same(type, HmiValidation.Value(tag, "LinkList/HmiDataType/Name"))) return false;
            int lo, hi; string element;
            bool array = ArrayBounds(type, out lo, out hi, out element);
            if (!array && tag.SelectNodes("ObjectList/Hmi.Tag.TagStructureMember").Count > 0) return true;
            string scalar = array ? element : type;
            if (!new[] { "Bool", "Int", "DInt", "Real", "UInt", "UDInt" }.Contains(scalar, StringComparer.OrdinalIgnoreCase))
                return false;
            int length;
            long count = array ? (long)hi - lo + 1 : 1;
            return int.TryParse(HmiValidation.Value(tag, "AttributeList/Length"), out length) && length == count * ((Size(scalar) + 7) / 8);
        }

        private static string Shape(XmlNode tag, Field field)
        {
            if (!field.Accessible) return "PLC 成员不允许 HMI 访问：" + field.Name;
            var members = tag.SelectNodes("ObjectList/Hmi.Tag.TagStructureMember").Cast<XmlNode>().ToArray();
            if (field.IsArray)
            {
                int lo, hi; string element; int bytes;
                if (!ArrayBounds(field.Type, out lo, out hi, out element) || Size(element) == 0 || members.Length != 0 ||
                    !int.TryParse(HmiValidation.Value(tag, "AttributeList/Length"), out bytes) || bytes != ((long)hi - lo + 1) * ((Size(element) + 7) / 8))
                    return "数组的元素类型或 HMI 长度无法核验：" + field.Name;
                return null;
            }
            if (field.Children == null) return members.Length == 0 ? null : "标量存在额外结构成员：" + field.Name;
            if (members.Length != field.Children.Count) return "结构成员数量不符：" + field.Name;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var member in members)
            {
                string path = field.Name + "." + HmiValidation.Value(member, "AttributeList/Name");
                var matches = field.Children.Where(c => Same(c.Name, path)).ToArray();
                if (!seen.Add(path) || matches.Length != 1 || HmiValidation.Value(member,"AttributeList/LogicalAddress").Length != 0 ||
                    member.SelectSingleNode("LinkList/ControllerTag | LinkList/Connection") != null)
                    return "结构成员或地址覆盖无法核验：" + path;
                foreach (string link in new[] { "DataType", "HmiDataType" })
                {
                    string declared = HmiValidation.Value(member, "LinkList/" + link + "/Name");
                    if (declared.Length > 0 && !Same(declared, matches[0].Type)) return "结构成员类型不符：" + path;
                }
                string error = Shape(member, matches[0]); if (error != null) return error;
            }
            return null;
        }
        // For a direct static STRING on an instance DB, verify both live declarations.
        // Symbolic resolution does not require computing offsets of axis or multi-instance members.
        internal static string CheckInstanceString(XmlNode tag, XmlNode db, XmlNode fb)
        {
            int length;
            if (db == null || fb == null || db.Name != "SW.Blocks.InstanceDB" || fb.Name != "SW.Blocks.FB" ||
                HmiValidation.Value(db, "AttributeList/InstanceOfType") != "FB" ||
                HmiValidation.Value(db, "AttributeList/InstanceOfName") != HmiValidation.Value(fb, "AttributeList/Name") ||
                HmiValidation.Value(tag, "AttributeList/AddressAccessMode") != "Symbolic" ||
                HmiValidation.Value(tag, "AttributeList/LogicalAddress").Length != 0 ||
                tag.SelectSingleNode("ObjectList/Hmi.Tag.TagStructureMember") != null ||
                HmiValidation.TypePair(tag) != "String|WString" ||
                !int.TryParse(HmiValidation.Value(tag, "AttributeList/Length"), out length) || length < 1 || length > 254)
                return "实例 DB 字符串需要原生符号绑定、明确长度以及对应的 FB 声明。";
            string prefix = HmiValidation.Value(db, "AttributeList/Name") + ".";
            string symbol = DbName(tag);
            if (!symbol.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return "实例 DB 身份不符。";
            string name = symbol.Substring(prefix.Length);
            if (name.Length == 0 || name.IndexOfAny(new[] { '.', '[', ']' }) >= 0) return "仅支持实例 DB 的直接静态字符串。";
            foreach (var block in new[] { db, fb })
            {
                var members = block.SelectNodes("AttributeList/Interface/*[local-name()='Sections']/*[local-name()='Section' and @Name='Static']/*[local-name()='Member']")
                    .Cast<XmlNode>().Where(m => string.Equals(m.Attributes["Name"].Value, name, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (members.Length != 1) return "静态字段不存在或不唯一：" + symbol;
                var type = Regex.Match(members[0].Attributes["Datatype"].Value, @"^String\s*\[\s*(\d+)\s*\]$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                int max;
                if (!type.Success || !int.TryParse(type.Groups[1].Value, out max) || max != length)
                    return "HMI 长度与 PLC 声明的 String 长度不一致：" + symbol;
                if (members[0].SelectNodes("*[local-name()='AttributeList']/*[local-name()='BooleanAttribute' and (@Name='ExternalAccessible' or @Name='ExternalVisible' or @Name='ExternalWritable')]")
                    .Cast<XmlNode>().Any(a => !string.Equals(a.InnerText, "true", StringComparison.OrdinalIgnoreCase)))
                    return "实例字符串未开放 HMI 读写：" + symbol;
            }
            return null;
        }

        internal static string Check(XmlNode tag, Layout layout)
        {
            string type = HmiValidation.Value(tag, "LinkList/DataType/Name"), mode = HmiValidation.Value(tag, "AttributeList/AddressAccessMode");
            if (mode == "Symbolic")
            {
                string symbol = HmiValidation.Value(tag, "LinkList/ControllerTag/Name");
                // Do not remove arbitrary quotes: quoted identifiers containing dots need a proper parser.
                var matches = layout.Fields.Where(f => f.Name.Equals(symbol, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (matches.Length != 1) return "PLC 符号无法唯一核验：" + symbol;
                return Same(matches[0].Type, type) ? Shape(tag, matches[0]) : "PLC 符号类型不符或 HMI 不可访问：" + symbol;
            }
            if (tag.SelectSingleNode("ObjectList/Hmi.Tag.TagStructureMember") != null) return "绝对地址不支持结构成员覆盖。";
            if (mode != "Absolute" || !layout.Standard) return "绝对地址仅允许已核验标准访问 DB；优化 DB 不按推算偏移放行。";
            var match = Regex.Match(HmiValidation.Value(tag, "AttributeList/LogicalAddress"), @"^%?DB(\d+)\.DB([XBWD])(\d+)(?:\.([0-7]))?$", RegexOptions.IgnoreCase);
            if (!match.Success || int.Parse(match.Groups[1].Value) != layout.Number) return "DB 地址格式或 DB 号不匹配。";
            string unit = match.Groups[2].Value.ToUpperInvariant(); int offset = int.Parse(match.Groups[3].Value), width = Size(type);
            int expected = unit == "X" ? 1 : unit == "B" ? 8 : unit == "W" ? 16 : 32;
            if (type.Equals("String", StringComparison.OrdinalIgnoreCase) && unit == "X" && match.Groups[4].Value == "0")
            {
                var buffer = layout.Fields.FirstOrDefault(f => f.IsArray && f.Bit == (long)offset * 8 && f.Children.Count > 0 && Same(f.Children[0].Type, "Char"));
                if (buffer != null) return "PLC 声明为 " + buffer.Name + " (" + buffer.Type + ")，不能证明此字符缓冲区具有 S7 String 的长度头。";
            }
            if (width != expected || (unit == "X") != match.Groups[4].Success) return "地址宽度与变量类型不符。";
            long start = (long)offset * 8 + (match.Groups[4].Success ? int.Parse(match.Groups[4].Value) : 0);
            if (start + width > layout.Bits || offset > 2097151) return "地址超出 DB 已核验范围。";
            var overlaps = layout.Fields.Where(f => f.Children == null && f.Bit < start + width && f.Bit + f.Size > start).ToArray();
            if (overlaps.Length == 0 || overlaps.Any(f => !f.Accessible)) return "地址未指向可访问的 PLC 成员。";
            if (overlaps.Length == 1 && overlaps[0].Bit == start && overlaps[0].Size == width && overlaps[0].Type.Equals(type, StringComparison.OrdinalIgnoreCase)) return null;
            // Alarm words are intentionally raw unsigned views over packed Bool flags.
            if ((type == "Byte" || type == "Word" || type == "DWord") && overlaps.All(f => f.Type.Equals("Bool", StringComparison.OrdinalIgnoreCase)) && overlaps.Min(f => f.Bit) == start) return null;
            return "地址未对齐到同类型 PLC 成员，且不是 Bool 报警位组的无符号视图。";
        }
    }
}
