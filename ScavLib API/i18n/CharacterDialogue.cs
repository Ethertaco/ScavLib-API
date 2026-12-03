using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ScavLib.i18n
{
    public static partial class LocaleManager
    {
        private const int EveryCharacter = -1;
        private static readonly Dictionary<string, string> DialogueOwners = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly Dictionary<(int Character, string Key), DialogueText> Dialogues =
            new Dictionary<(int, string), DialogueText>();
        private static readonly Dictionary<(int Character, string Key), (List<string> Original, List<string> Value)> InjectedDialogue =
            new Dictionary<(int, string), (List<string>, List<string>)>();

        /// <summary>Registers native dialogue variants for every character or a specific game character index.</summary>
        /// <remarks>Use a mod-qualified key for new dialogue, or the existing game key for an explicit override.</remarks>
        public static bool RegisterDialogue(string owner, string key, IReadOnlyList<string> fallback,
            IReadOnlyDictionary<string, IReadOnlyList<string>> translations = null, int character = EveryCharacter)
        {
            if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("Provide a dialogue key.", nameof(key));
            if (character < EveryCharacter) throw new ArgumentOutOfRangeException(nameof(character));
            var source = GetSource(owner);
            if (DialogueOwners.TryGetValue(key, out var claimant) && !SameOwner(claimant, owner))
            {
                WarnConflict(("dialogue", key), claimant, owner);
                return false;
            }

            var text = new DialogueText(source, CopyDialogue(fallback, nameof(fallback)));
            if (translations != null)
                foreach (var translation in translations)
                {
                    if (string.IsNullOrWhiteSpace(translation.Key))
                        throw new ArgumentException("Provide a language code for each translation.", nameof(translations));
                    text.Languages[translation.Key] = CopyDialogue(translation.Value, translation.Key);
                }
            if (!text.Languages.ContainsKey("EN") && text.Languages.TryGetValue("English", out var english))
                text.Languages["EN"] = english;
            DialogueOwners[key] = source.Owner;
            Dialogues[(character, key)] = text;
            if (Locale.currentLang != null)
            {
                TrackLanguage();
                InjectDialogues(LanguageChain(GetGameLanguageCode()));
            }
            return true;
        }

        private static string[] CopyDialogue(IReadOnlyList<string> lines, string parameter)
        {
            if (lines == null || lines.Count == 0 || lines.Any(string.IsNullOrWhiteSpace))
                throw new ArgumentException("Dialogue must contain at least one variant and every variant must contain text.", parameter);
            return lines.ToArray();
        }

        private static void InjectDialogues(string[] languages)
        {
            var characters = Locale.currentLang.character;
            if (characters == null) return;
            foreach (var entry in InjectedDialogue)
            {
                if (entry.Key.Character >= characters.Length) continue;
                var table = characters[entry.Key.Character];
                if (table == null || !table.TryGetValue(entry.Key.Key, out var current) || !ReferenceEquals(current, entry.Value.Value))
                    continue;
                if (entry.Value.Original == null) table.Remove(entry.Key.Key);
                else table[entry.Key.Key] = entry.Value.Original;
            }
            InjectedDialogue.Clear();

            // Apply each language in fallback order, then let declared keys resolve their own variants.
            foreach (var source in Sources.Values)
                foreach (string language in languages.Reverse())
                    foreach (var pack in source.PacksFor(language).Reverse())
                        foreach (var row in pack.Dialogue.OrderBy(row => row.Key.Character))
                            ApplyDialogue(characters, row.Key, slot => HasDeclaredDialogue(slot, row.Key.Key) ? null : row.Value);

            foreach (var row in Dialogues.OrderBy(row => row.Key.Character))
                ApplyDialogue(characters, row.Key, slot => ResolveDialogue(row.Value, row.Key, slot, languages));
        }

        private static bool HasDeclaredDialogue(int slot, string key) =>
            Dialogues.ContainsKey((slot, key)) || Dialogues.ContainsKey((EveryCharacter, key));

        private static void ApplyDialogue(Dictionary<string, List<string>>[] characters, (int Character, string Key) id,
            Func<int, string[]> resolve)
        {
            if (id.Character >= characters.Length) return;
            int first = id.Character == EveryCharacter ? 0 : id.Character;
            int end = id.Character == EveryCharacter ? characters.Length : first + 1;
            for (int slot = first; slot < end; slot++)
            {
                var table = characters[slot];
                var lines = resolve(slot);
                if (table == null || lines == null) continue;
                var entry = (slot, id.Key);
                table.TryGetValue(id.Key, out var before);
                if (InjectedDialogue.TryGetValue(entry, out var previous)) before = previous.Original;
                var value = new List<string>(lines);
                table[id.Key] = value;
                InjectedDialogue[entry] = (before, value);
            }
        }

        private static string[] ResolveDialogue(DialogueText text, (int Character, string Key) id, int slot, string[] languages)
        {
            foreach (string language in languages)
            {
                if (text.Source.Packs.TryGetValue(language, out var pack) &&
                    (pack.Dialogue.TryGetValue((slot, id.Key), out var translated) || pack.Dialogue.TryGetValue(id, out translated)))
                    return translated;
                if (text.Languages.TryGetValue(language, out var inline)) return inline;
            }
            return text.Fallback;
        }

        internal static Dictionary<(int Character, string Key), string[]> ReadDialogue(JObject root)
        {
            var result = new Dictionary<(int, string), string[]>();
            // Existing game-format packs address a character by their position in the array.
            if (root["character"] is JArray legacy)
                for (int slot = 0; slot < legacy.Count; slot++)
                    if (legacy[slot] is JObject table)
                        foreach (var row in table.Properties())
                            if (ReadVariants(row.Value) is string[] lines) result[(slot, row.Name)] = lines;

            var section = root.GetValue("dialogue", StringComparison.OrdinalIgnoreCase);
            if (section == null) return result;
            if (!(section is JObject blocks)) throw new JsonSerializationException("Locale field 'dialogue' must be an object.");
            foreach (var block in blocks.Properties())
            {
                int slot = EveryCharacter;
                if ((block.Name != "any" && (!int.TryParse(block.Name, NumberStyles.None, CultureInfo.InvariantCulture, out slot) || slot < 0)) ||
                    !(block.Value is JObject keys))
                    throw new JsonSerializationException($"Locale field 'dialogue.{block.Name}' must be an object under 'any' or a character index.");
                foreach (var row in keys.Properties())
                {
                    var lines = ReadVariants(row.Value);
                    if (string.IsNullOrWhiteSpace(row.Name) || lines == null)
                        throw new JsonSerializationException($"Locale field 'dialogue.{block.Name}.{row.Name}' needs one or more nonempty text variants.");
                    result[(slot, row.Name)] = lines;
                }
            }
            return result;
        }

        private static string[] ReadVariants(JToken value)
        {
            if (value.Type == JTokenType.String && !string.IsNullOrWhiteSpace((string)value)) return new[] { (string)value };
            if (!(value is JArray variants) || variants.Count == 0 ||
                variants.Any(line => line.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)line))) return null;
            return variants.Values<string>().ToArray();
        }

        internal static bool AddDialogueTemplate(string owner, JObject root, Dictionary<(int Character, string Key), string[]> existing)
        {
            bool changed = false;
            foreach (var row in Dialogues.Where(row => SameOwner(row.Value.Source.Owner, owner))
                .OrderBy(row => row.Key.Character).ThenBy(row => row.Key.Key, StringComparer.Ordinal))
            {
                if (existing.ContainsKey(row.Key)) continue;
                var dialogue = (JObject)root.GetValue("dialogue", StringComparison.OrdinalIgnoreCase);
                if (dialogue == null) root.Add("dialogue", dialogue = new JObject());
                string slot = row.Key.Character == EveryCharacter ? "any" : row.Key.Character.ToString(CultureInfo.InvariantCulture);
                var table = (JObject)dialogue[slot];
                if (table == null) dialogue.Add(slot, table = new JObject());
                table.Add(row.Key.Key, new JArray(ResolveDialogue(row.Value, row.Key, row.Key.Character, new[] { "EN" })));
                changed = true;
            }
            return changed;
        }

        private sealed class DialogueText
        {
            internal readonly Source Source;
            internal readonly string[] Fallback;
            internal readonly Dictionary<string, string[]> Languages = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);

            internal DialogueText(Source source, string[] fallback)
            {
                Source = source;
                Fallback = fallback;
            }
        }
    }
}
