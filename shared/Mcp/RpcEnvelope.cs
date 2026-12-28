using System;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace TiaPortalSourceBridge.Mcp
{
    // Correlation only. Dispatch still requires a complete, valid request decoded
    // by the host. Never deserialize the arguments just to identify a frame.
    internal static class RpcEnvelope
    {
        internal static bool IsNotification(Dictionary<string,object> request)
        {
            object method;
            return request != null && !request.ContainsKey("id") &&
                request.TryGetValue("method",out method) && method is string;
        }

        internal static bool ShouldReplyToRejection(string line, out object id)
        {
            bool notification;
            TryReadId(line, out id, out notification);
            return !notification;
        }

        private static void Space(string text, ref int at)
        {
            while (at < text.Length && char.IsWhiteSpace(text[at])) at++;
        }

        // Skip a string, including escaped quotes. Return the first position after it.
        private static int EndString(string text, int at)
        {
            while (++at < text.Length) {
                if (text[at] == '"') return at + 1;
                if (text[at] == '\\') at++;
            }
            return text.Length;
        }

        // Stop at the top-level delimiter, even when a large, deeply nested
        // params/result precedes id. Constant stack space, no payload copies.
        private static int EndValue(string text, int at)
        {
            int depth = 0;
            while (at < text.Length) {
                char c = text[at];
                if (c == '"') { at = EndString(text,at); continue; }
                if (depth == 0 && (c == ',' || c == '}')) break;
                if (c == '{' || c == '[') depth++;
                else if (c == '}' || c == ']') depth--;
                at++;
            }
            return at;
        }

        // Used for reordered members and escaped ids, and to correlate a host
        // rejection when its business parser hits a recursion limit. Only decode
        // member names and the id scalar. A present null id is not a notification.
        internal static bool TryReadId(string text, out object id, out bool notification)
        {
            id = null;
            notification = false;
            int at = text.Length > 0 && text[0] == '\uFEFF' ? 1 : 0;
            Space(text,ref at);
            if (at >= text.Length || text[at++] != '{') return false;
            bool hasMethod = false;
            var json = new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024 };
            try {
                while (at < text.Length) {
                    Space(text,ref at);
                    if (at >= text.Length || text[at] != '"') return false;
                    int key = at;
                    at = EndString(text,at);
                    // Even a fully Unicode-escaped "method" occupies only 38 chars.
                    string name = at-key > 38 ? "" : json.Deserialize<string>(text.Substring(key,at-key));
                    Space(text,ref at);
                    if (at >= text.Length || text[at++] != ':') return false;
                    Space(text,ref at);
                    if (at >= text.Length) return false;
                    int value = at;
                    at = EndValue(text,at);
                    if (at >= text.Length) return false;
                    if (name == "id") {
                        char first = text[value];
                        if (first != '"' && first != '-' && first != 'n' && (first < '0' || first > '9')) return false;
                        id = json.DeserializeObject(text.Substring(value,at-value));
                        return true;
                    }
                    if (name == "method" && text[value] == '"') hasMethod = true;
                    if (text[at++] == '}') { notification = hasMethod; break; }
                }
            } catch (ArgumentException) { /* malformed envelope */ }
            catch (InvalidOperationException) { /* invalid scalar */ }
            return false;
        }
    }
}
