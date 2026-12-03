using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ScavLib.i18n
{
    /// <summary>Exports the registered text of one Mod into a game-readable language file.</summary>
    public static class TranslationTemplateGenerator
    {
        /// <summary>Adds missing fallback strings while preserving all existing translations.</summary>
        /// <exception cref="InvalidDataException">The existing file could not be read as a locale template.</exception>
        public static void ExportTemplate(string owner, string outputPath)
        {
            if (string.IsNullOrWhiteSpace(owner)) throw new ArgumentException("Provide the Mod GUID.", nameof(owner));
            string path = Path.GetFullPath(outputPath);
            string original = File.Exists(path) ? File.ReadAllText(path) : null;
            JObject result;
            Dictionary<(string Section, string Key), string> existing;
            Dictionary<(int Character, string Key), string[]> dialogue;
            try
            {
                result = original == null ? new JObject() : Parse(original);
                existing = LocaleManager.ReadStrings(result);
                dialogue = LocaleManager.ReadDialogue(result);
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException($"Cannot merge locale file '{path}': {ex.Message}", ex);
            }

            bool changed = LocaleManager.AddDialogueTemplate(owner, result, dialogue);
            foreach (var row in LocaleManager.TemplateEntries(owner))
            {
                if (existing.ContainsKey((row.Section, row.Key)) ||
                    (row.Section == "items" && LocaleManager.IsItemDescription(owner, row.Key) && existing.ContainsKey(("other", row.Key))))
                    continue;

                var section = (JObject)result.GetValue(row.Section, StringComparison.OrdinalIgnoreCase);
                if (section == null) result.Add(row.Section, section = new JObject());
                if (section.Property(row.Key) != null) continue;
                section.Add(row.Key, row.Value);
                changed = true;
            }
            if (!changed) return;

            // Stage beside the destination so replacement happens on the same volume.
            string directory = Path.GetDirectoryName(path);
            Directory.CreateDirectory(directory);
            string temporary = Path.Combine(directory, "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllText(temporary, result.ToString(Formatting.Indented) + Environment.NewLine, new UTF8Encoding(false));
                if (original == null) File.Move(temporary, path);
                else
                {
                    if (!string.Equals(original, File.ReadAllText(path), StringComparison.Ordinal))
                        throw new IOException($"Locale file '{path}' changed during export. Run the export again.");
                    File.Replace(temporary, path, null);
                }
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }

        internal static JObject Parse(string json)
        {
            using (var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None })
            {
                try
                {
                    var root = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                    while (reader.Read())
                        if (reader.TokenType != JsonToken.Comment) throw new JsonReaderException("Unexpected content after the locale object.");
                    return root;
                }
                catch (JsonException ex)
                {
                    throw new JsonReaderException($"At line {Math.Max(1, reader.LineNumber)}, position {reader.LinePosition}: {ex.Message}", ex);
                }
            }
        }
    }
}
