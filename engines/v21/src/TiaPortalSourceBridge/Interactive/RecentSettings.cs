using System;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace TiaPortalSourceBridge.Interactive
{
    internal sealed class RecentSettings
    {
        public string LastProjectPath { get; set; }
        public string LastPlcName { get; set; }
        public string LastAction { get; set; }

        private string FilePath { get; set; }

        public RecentSettings()
        {
            LastProjectPath = "";
            LastPlcName = "";
            LastAction = "export";
        }

        public static RecentSettings Load(string toolDirectory)
        {
            string path = Path.Combine(toolDirectory, "recent.json");
            RecentSettings settings = null;
            if (File.Exists(path))
            {
                try
                {
                    using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var reader = new StreamReader(stream, Encoding.UTF8, true))
                        settings = new JavaScriptSerializer().Deserialize<RecentSettings>(reader.ReadToEnd());
                }
                catch
                {
                    settings = null;
                }
            }
            if (settings == null) settings = new RecentSettings();
            settings.FilePath = path;
            return settings;
        }

        public void Save()
        {
            string temp = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllText(temp, new JavaScriptSerializer().Serialize(this), new UTF8Encoding(true));
                    if (File.Exists(FilePath)) File.Replace(temp, FilePath, null);
                    else File.Move(temp, FilePath);
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }
}
