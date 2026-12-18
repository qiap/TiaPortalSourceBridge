using System;

namespace TiaPortalSourceBridge.Openness
{
    internal static class PlcAccess
    {
        internal static string State(OpennessSession session, PlcContext plc)
        {
            try
            {
                if (plc.DeviceItem == null) return "Unknown";
                var api = session.Api;
                object provider = api.InvokeGenericNoArguments(plc.DeviceItem, "GetService",
                    api.RequireType("Siemens.Engineering.Online.OnlineProvider"));
                if (provider != null)
                {
                    string state = Convert.ToString(api.Get(provider, "State", true));
                    if (state == "Offline" || state == "Online") return state;
                }
            }
            catch (Exception) { /* Older or unavailable providers must never authorize a background export. */ }
            return "Unknown";
        }

        internal static bool OnlineError(Exception error)
        {
            for (; error != null; error = error.InnerException)
                if (error.Message.IndexOf("in online mode", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    error.Message.Contains("在线模式") || error.Message.Contains("在线状态下")) return true;
            return false;
        }
    }

    internal sealed class OnlineExportBlocked : InvalidOperationException
    {
        internal OnlineExportBlocked() : base("当前 PLC 在线，已跳过源文件导出，保留既有快照。") {}
    }
}
