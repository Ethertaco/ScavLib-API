using System;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ScavLib.content;

namespace ScavLib
{
    internal static class ModData
    {
        internal static string Address(string owner, string key)
        {
            string guid = ContentRegistrationResult.ResolveOwner(owner);
            if (!Valid(guid) || !Valid(key))
                throw new ArgumentException("Use a mod GUID and a key with letters, digits, periods, hyphens or underscores.");
            return guid.ToLowerInvariant() + ":" + key;
        }

        private static bool Valid(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length > 100) return false;
            foreach (char c in value)
                if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') ||
                    c == '.' || c == '-' || c == '_')) return false;
            return true;
        }

        // Native saves are compressed as ASCII. A JSON string also survives readers that infer dates.
        internal static string Encode(JToken value)
        {
            using (var output = new StringWriter())
            using (var writer = new JsonTextWriter(output) { StringEscapeHandling = StringEscapeHandling.EscapeNonAscii })
            {
                (value ?? JValue.CreateNull()).WriteTo(writer);
                writer.Flush();
                return output.ToString();
            }
        }

        internal static JToken Decode(JToken value)
        {
            if (value?.Type != JTokenType.String) return null;
            using (var reader = new JsonTextReader(new StringReader((string)value))
            {
                DateParseHandling = DateParseHandling.None,
                MaxDepth = 64
            })
            {
                var result = JToken.ReadFrom(reader);
                if (reader.Read()) throw new JsonReaderException("Unexpected content after the mod data.");
                return result;
            }
        }
    }
}
