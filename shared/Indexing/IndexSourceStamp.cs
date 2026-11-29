using System;
using System.Globalization;
using System.IO;
using TiaPortalSourceBridge.Openness;

namespace TiaPortalSourceBridge.Indexing
{
    internal sealed partial class LiveIndexSource
    {
        internal static string StampValues(object consistent, object modified, object iface, object code)
        {
            if (!object.Equals(consistent,true) || !(modified is DateTime) || !(iface is DateTime) || !(code is DateTime)) return "";
            long m=((DateTime)modified).Ticks, i=((DateTime)iface).Ticks, c=((DateTime)code).Ticks;
            if (m==0 || i==0 || c==0) return "";
            return m.ToString(CultureInfo.InvariantCulture)+"|"+i.ToString(CultureInfo.InvariantCulture)+"|"+c.ToString(CultureInfo.InvariantCulture);
        }
        internal static string SourceStamp(ReflectionApi api, object item, bool block)
        {
            try
            {
                object consistent = api.Get(item, "IsConsistent", false);
                if (!object.Equals(consistent, true)) return "";
                object modified = api.Get(item, "ModifiedDate", false), iface = api.Get(item, "InterfaceModifiedDate", false);
                return StampValues(consistent, modified, iface, block ? api.Get(item, "CodeModifiedDate", false) : modified);
            }
            catch (System.Reflection.TargetInvocationException) { return ""; }
        }
        private string VerifiedExport(IndexEntry entry, object item, Func<string> export)
        {
            string text = export();
            // Read the stamp from the same object after Openness returns, not from the catalog cache.
            if (!string.IsNullOrEmpty(entry.source_stamp) && entry.source_stamp != SourceStamp(Api,item,entry.kind=="plc.block"))
                throw new IOException("目录扫描后对象已变更或修改时间无法核实，请更新目录：" + entry.name);
            return text;
        }
    }
}
