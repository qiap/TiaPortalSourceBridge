using System;

namespace TiaPortalSourceBridge.Mcp
{
    internal sealed partial class McpServer
    {
        private static string GetToolProfile(string name)
        {
            if (name == "tia_list_process_library" || name == "tia_read_process_library" || name == "tia_render_process_template")
                return "process_library";
            if (name == "tia_connection_status" || name == "tia_list_connections" || name == "tia_disconnect_all"
                || name == "tia_disconnect" || name == "tia_connect" || name == "tia_list_open_projects"
                || name == "tia_list_plcs" || name == "tia_save_project")
                return "core";
            if (name == "tia_read_document" || name == "tia_read_documents_batch"
                || name == "tia_import_document" || name == "tia_import_documents_batch")
                return "simaticsd";
            if (name == "tia_list_software_units")
                return "units";
            if (name == "tia_query_cross_references")
                return "xref";
            if (name == "tia_generate_graph" || name == "tia_read_graph_model" || name == "tia_update_graph"
                || name == "tia_write_graph" || name == "tia_read_graph" || name == "tia_patch_graph")
                return "graph";
            if (name == "tia_read_unified_hmi" || name == "tia_compile_unified_hmi")
                return "unified";
            if (name == "tia_generate_hmi_configuration" || name == "tia_read_hmi_configuration" || name == "tia_write_hmi_configuration"
                || name == "tia_compile_hmi" || name == "tia_list_hmi_text_lists" || name == "tia_read_hmi_text_list"
                || name == "tia_import_hmi_text_list" || IsAlarmTool(name))
                return "hmi";
            if (name == "tia_read_hardware_configuration" || name == "tia_apply_hardware_configuration"
                || name == "tia_compile_hardware_configuration" || name == "tia_search_hardware_catalog")
                return "hardware";
            if (name == "tia_export_aml" || name == "tia_import_aml")
                return "cax";
            if (name.StartsWith("tia_simulation_", StringComparison.Ordinal))
                return "simulation";
            if (name.StartsWith("tia_online_", StringComparison.Ordinal))
                return "online";
            if (IsIndexTool(name))
                return "index";
            return "plc";
        }

    }
}
