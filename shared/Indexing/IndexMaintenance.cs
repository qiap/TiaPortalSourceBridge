using System;
using System.Collections.Generic;
using System.IO;

namespace TiaPortalSourceBridge.Indexing
{
    internal sealed class IndexMaintenanceSettings
    {
        public bool enabled { get; set; }
        public int idle_seconds { get; set; }
        public int catalog_seconds { get; set; }

        public IndexMaintenanceSettings() { enabled=true; idle_seconds=5; catalog_seconds=30; }

        internal void Validate()
        {
            if (idle_seconds<1 || idle_seconds>3600) throw new ArgumentException("空闲时间应为 1 至 3600 秒。");
            if (catalog_seconds<5 || catalog_seconds>86400) throw new ArgumentException("目录核对间隔应为 5 至 86400 秒。");
        }

        internal static IndexMaintenanceSettings Parse(Dictionary<string,object> row)
        {
            object enabled,idle,interval;
            if(row==null || !row.TryGetValue("enabled",out enabled) || !(enabled is bool) ||
                !row.TryGetValue("idle_seconds",out idle) || !(idle is int) ||
                !row.TryGetValue("catalog_seconds",out interval) || !(interval is int))
                throw new ArgumentException("请提供自动核查开关、空闲秒数和目录核对间隔。");
            var settings=new IndexMaintenanceSettings { enabled=(bool)enabled,idle_seconds=(int)idle,catalog_seconds=(int)interval };
            settings.Validate();
            return settings;
        }
    }

    internal sealed class IndexCheckStatus
    {
        public string state { get; set; }
        public int pending { get; set; }
        public double last_ms { get; set; }
        public string last_utc { get; set; }
        public string message { get; set; }
        public string scope { get; set; }
    }

    internal sealed partial class ProjectIndexStore
    {
        // Per-project settings and worker status use independent atomic files.
        // Reading a dashboard must not create a catalog or acquire a TIA session.
        private string SettingsFile { get { return Path.Combine(Root,"maintenance-settings.json"); } }
        private string CheckStatusFile { get { return Path.Combine(Root,"maintenance-status.json"); } }

        internal IndexMaintenanceSettings ReadSettings()
        {
            if(!File.Exists(SettingsFile))return new IndexMaintenanceSettings();
            return IndexMaintenanceSettings.Parse(IndexJson.Serializer().Deserialize<Dictionary<string,object>>(ReadShared(SettingsFile)));
        }
        internal void SaveSettings(IndexMaintenanceSettings settings)
        {
            settings.Validate();
            Atomic(SettingsFile,IndexJson.Serializer().Serialize(settings));
        }
        internal IndexCheckStatus ReadCheckStatus()
        {
            if(!File.Exists(CheckStatusFile))return new IndexCheckStatus {state="pending",pending=-1};
            var data=IndexJson.Serializer().Deserialize<IndexCheckStatus>(ReadShared(CheckStatusFile));
            if(data==null || string.IsNullOrWhiteSpace(data.state))throw new InvalidDataException("未能读取自动核查结果。");
            return data;
        }
        internal void SaveCheckStatus(IndexCheckStatus status)
        {
            Atomic(CheckStatusFile,IndexJson.Serializer().Serialize(status));
        }
    }
}
