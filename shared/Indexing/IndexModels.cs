using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace TiaPortalSourceBridge.Indexing
{
    internal sealed class IndexEntry
    {
        public string id { get; set; }
        public string kind { get; set; }
        public string owner { get; set; }
        public string group { get; set; }
        public string unit_name { get; set; }
        public string object_namespace { get; set; }
        public string name { get; set; }
        public string language { get; set; }
        public string number { get; set; }
        public string state { get; set; }
        public string content_hash { get; set; }
        public string indexed_utc { get; set; }
        public string error { get; set; }
        public string fingerprint { get; set; }
        public string source_stamp { get; set; }
        public string freshness { get; set; }
        public IndexEntry() { state = "catalog_only"; freshness = "not_read"; unit_name = object_namespace = content_hash = indexed_utc = error = fingerprint = source_stamp = ""; }
        internal IndexEntry WithQueryState(string effectiveState)
        {
            var copy = (IndexEntry)MemberwiseClone();
            copy.state = effectiveState;
            return copy;
        }
        internal static IndexEntry Create(string kind, string owner, string group, string name, string language = "", string number = "", string unitName = "", string objectNamespace = "", string sourceStamp = "")
        {
            string unitPart = string.IsNullOrEmpty(unitName) ? "" : "\n" + unitName;
            return new IndexEntry
            {
                id = IndexJson.Hash(kind + "\n" + owner + "\n" + group + "\n" + name + unitPart),
                kind = kind,
                owner = owner,
                group = group,
                unit_name = unitName ?? "",
                object_namespace = objectNamespace ?? "",
                name = name,
                language = language,
                number = number,
                source_stamp = sourceStamp ?? ""
            };
        }
    }
    internal sealed class IndexFact
    {
        public string kind { get; set; }
        public string location { get; set; }
        public string text { get; set; }
    }
    internal sealed class IndexReference
    {
        public string relation { get; set; }
        public string target { get; set; }
        public string location { get; set; }
        public string evidence { get; set; }
    }
    internal sealed class IndexBinding
    {
        public string symbol { get; set; }
        public string address { get; set; }
    }
    internal sealed class IndexMapping
    {
        public string source { get; set; }
        public string target { get; set; }
        public string location { get; set; }
    }
    internal sealed class IndexContent
    {
        public string hash { get; set; }
        public string search_text { get; set; }
        public string parser { get; set; }
        public string object_name { get; set; }
        public string source_version { get; set; }
        public List<IndexFact> facts { get; set; }
        public List<IndexReference> references { get; set; }
        public List<string> warnings { get; set; }
        public List<string> definitions { get; set; }
        public List<IndexBinding> bindings { get; set; }
        public List<IndexMapping> mappings { get; set; }
        public IndexContent() { bindings = new List<IndexBinding>(); mappings = new List<IndexMapping>(); facts = new List<IndexFact>(); references = new List<IndexReference>(); warnings = new List<string>(); definitions = new List<string>(); parser = "structure-v1"; }
    }
    internal sealed class IndexCatalog
    {
        public int schema { get; set; }
        public string project_file { get; set; }
        public string project_path_hash { get; set; }
        public string portal_version { get; set; }
        public string built_utc { get; set; }
        public int added { get; set; }
        public int removed { get; set; }
        public int retained { get; set; }
        public List<IndexEntry> objects { get; set; }
        public List<string> warnings { get; set; }
        public IndexCatalog() { schema = 1; objects = new List<IndexEntry>(); warnings = new List<string>(); }
    }
    internal sealed class IndexDirty
    {
        public bool all { get; set; }
        public List<string> names { get; set; }
        // ids is the union of pending invalidations. Only the most recent writer
        // can publish readbacks, and only for its own subset.
        public List<string> ids { get; set; }
        public List<string> publish_ids { get; set; }
        public string reason { get; set; }
        public string revision { get; set; }
        public IndexDirty() { names = new List<string>(); ids = new List<string>(); publish_ids = new List<string>(); }
    }
    internal static class IndexJson
    {
        internal static JavaScriptSerializer Serializer() { return new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024, RecursionLimit = 128 }; }
        internal static string Hash(string value)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-", "").ToLowerInvariant();
        }
        internal static Dictionary<string, object> Map(object value) { return (Dictionary<string, object>)Serializer().DeserializeObject(Serializer().Serialize(value)); }
        internal static string Text(Dictionary<string, object> map, string key) { object value; return map.TryGetValue(key, out value) ? Convert.ToString(value) : ""; }
    }
}
