using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Xml;
using TiaPortalSourceBridge.Mcp;
using TiaPortalSourceBridge.Openness;

// Run the real ListTagTables / ReadTagTable paths with SDK-shaped objects and count costly SDK calls.
internal static class TagTableCacheChecks
{
    private enum ExportOptions { WithDefaults }
    private enum ImportOptions { Override }
    private sealed class Tags : IEnumerable
    {
        internal int Enumerations;
        public int Count { get { return 32; } }
        public IEnumerator GetEnumerator() { Enumerations++; return Enumerable.Range(0, Count).GetEnumerator(); }
    }

    private sealed class Constants : IEnumerable
    {
        public IEnumerator GetEnumerator() { return Enumerable.Range(0, 2).GetEnumerator(); }
    }

    private sealed class Table
    {
        internal string Label;
        internal string Payload;
        internal int NameReads;
        public string Name { get { NameReads++; return Label; } }
        public Tags Tags { get; private set; }
        public Constants UserConstants { get { return new Constants(); } }
        internal Table(string name, string payload) { Label = name; Payload = payload; Tags = new Tags(); }
        public void Export(FileInfo file, ExportOptions options) { File.WriteAllText(file.FullName, Payload); }
    }

    private sealed class Tables : List<Table>
    {
        public void Import(FileInfo file, ImportOptions options)
        {
            var xml = new XmlDocument();
            xml.Load(file.FullName);
            string name = xml.SelectSingleNode("//SW.Tags.PlcTagTable/AttributeList/Name").InnerText;
            Add(new Table(name, "imported"));
        }
    }

    private sealed class Group
    {
        internal int Scans;
        internal readonly Tables Rows = new Tables();
        public Tables TagTables { get { Scans++; return Rows; } }
        public string Name { get; set; }
        public List<Group> Groups { get; private set; }
        internal Group() { Groups = new List<Group>(); }
    }

    private sealed class Software
    {
        public Group TagTableGroup { get; private set; }
        public string Name { get; set; }
        internal Provider Provider = new Provider();
        internal Software() { TagTableGroup = new Group(); }
        public T GetService<T>() where T : class { return Provider as T; }
    }

    private sealed class Provider
    {
        public Provider UnitGroup { get { return this; } }
        public List<Software> Units { get; private set; }
        internal Provider() { Units = new List<Software>(); }
    }

    internal static void Run(Action<bool, string> check, bool measureOnly)
    {
        var api = (ReflectionApi)FormatterServices.GetUninitializedObject(typeof(ReflectionApi));
        var types = new ConcurrentDictionary<string, Type>();
        types["Siemens.Engineering.ExportOptions"] = typeof(ExportOptions);
        types["Siemens.Engineering.ImportOptions"] = typeof(ImportOptions);
        types["Siemens.Engineering.SW.Units.PlcUnitProvider"] = typeof(Provider);
        typeof(ReflectionApi).GetField("_typeCache", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(api, types);
        var session = (OpennessSession)FormatterServices.GetUninitializedObject(typeof(OpennessSession));
        typeof(OpennessSession).GetProperty("Api").GetSetMethod(true).Invoke(session, new object[] { api });
        var software = new Software();
        var root = software.TagTableGroup;
        var plc = new PlcContext(software, "PLC", new string[0]);
        var ops = new BlockOperations(session, plc);
        for (int i = 0; i < 64; i++) root.Rows.Add(new Table("Table" + i, "xml:" + i));
        var rows = ops.ListTagTables().ToList();
        check(rows.Count == 64 && (int)api.Get(rows[0], "tag_count", true) == 32 &&
            (int)api.Get(rows[0], "constant_count", true) == 2, "tag inventory and fallback count");
        foreach (var table in root.Rows)
            check(ops.ReadTagTable(table.Label, "") == table.Payload, "normal tag read/export");
        int nameReads = root.Rows.Sum(t => t.NameReads);
        int tagEnumerations = root.Rows.Sum(t => t.Tags.Enumerations);
        Console.WriteLine("Tag tables (64 tables, 32 tags each): tree scans={0}, table name reads={1}, tag enumerations={2}", root.Scans, nameReads, tagEnumerations);
        if (measureOnly) return;
        check(root.Scans == 1 && nameReads == 64 && tagEnumerations == 0, "warm table lookup and O(1) SDK counts");
        var child = new Group { Name = "Station" };
        root.Groups.Add(child);
        child.Rows.Add(new Table("new", "added"));
        int before = root.Scans;
        check(ops.ReadTagTable(" NEW ", "station") == "added" && root.Scans == before + 1, "refresh once on miss");
        root.Rows.Add(new Table("new", "root copy"));
        ops.ListTagTables().ToArray();
        try { ops.ReadTagTable("new", ""); check(false, "ambiguous table accepted"); }
        catch (InvalidOperationException e) { check(e.Message.Contains("多个同名") && e.Message.Contains("Station"), "ambiguity lists groups"); }
        check(ops.ReadTagTable("new", "/") == "root copy", "explicit root table");
        before = root.Scans;
        try { ops.ReadTagTable("absent", ""); check(false, "missing table accepted"); }
        catch (InvalidOperationException e) { check(e.Message.Contains("找不到 PLC 变量表") && before + 1 == root.Scans, "single miss rescan"); }

        var v21Read = typeof(BlockOperations).GetMethod("ReadTagTable");
        if (v21Read.GetParameters().Length > 2)
        {
            var unit = new Software { Name = "Unit1" };
            unit.TagTableGroup.Rows.Add(new Table("Table0", "unit copy"));
            software.Provider.Units.Add(unit);
            check((string)v21Read.Invoke(ops, new object[] { "Table0", "/", "Unit1", false }) == "unit copy", "unit isolated from PLC root");
            check((string)v21Read.Invoke(ops, new object[] { "Table0", "/", "unit1", false }) == "unit copy" &&
                unit.TagTableGroup.Scans == 1, "case-insensitive unit hit");
            check(ops.ReadTagTable("Table0", "") == "xml:0" && root.Scans == before + 1, "unit reads retain root cache");
        }

        try { ops.ImportTagTable("", "", ""); check(false, "invalid import accepted"); }
        catch (InvalidOperationException) { }
        before = root.Scans;
        check(ops.ReadTagTable("Table0", "") == "xml:0" && root.Scans == before + 1, "failed import invalidates table cache");
        ops.ImportTagTable("<Document><SW.Tags.PlcTagTable><AttributeList><Name>Added</Name></AttributeList></SW.Tags.PlcTagTable></Document>", "", "");
        before = root.Scans;
        check(ops.ReadTagTable("Table0", "") == "xml:0" && root.Scans == before + 1 &&
            ops.ReadTagTable("Added", "") == "imported", "successful import invalidates table cache");
    }
}
