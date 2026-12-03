using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ScavLib.content;
using TMPro;
using UnityEngine;

namespace ScavLib.i18n
{
    /// <summary>Registers Mod-owned text and overlays the selected language onto the game.</summary>
    public static partial class LocaleManager
    {
        private static readonly Dictionary<string, Source> Sources = new Dictionary<string, Source>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<(string Section, string Key), string> Owners = new Dictionary<(string, string), string>();
        private static readonly Dictionary<(string Section, string Key), (string Owner, string Before, string Applied)> Injected =
            new Dictionary<(string, string), (string, string, string)>();
        private static readonly HashSet<string> ReportedConflicts = new HashSet<string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, (string Owner, string Value)> RoomFallback =
            new Dictionary<string, (string, string)>(StringComparer.Ordinal);
        private static readonly string[] Sections = { "items", "buildings", "moodles", "other", "tutorial" };
        private static readonly HashSet<string> Reserved = new HashSet<string>(Sections.Concat(
            new[] { "character", "dialogue", "notes", "pdaNotes", "pauseQuotes", "_comment" }), StringComparer.OrdinalIgnoreCase);
        private static object _languageTable;

        internal static IEnumerable<string> ItemIds => Sources.Values.SelectMany(source => source.ItemIds);

        /// <summary>Loads the Mod's packs from its lang directory, keeping each language separate.</summary>
        public static void AutoRegister(string owner, string modFolderPath)
            => DiscoverPacks(owner, modFolderPath);

        internal static void DiscoverStandalonePacks(params string[] roots)
        {
            foreach (string root in roots)
            {
                if (!Directory.Exists(root)) continue;
                foreach (string directory in Directory.GetDirectories(root).OrderBy(path => path, StringComparer.Ordinal))
                {
                    string owner = Path.GetFileName(directory);
                    var packs = GetSource(owner).LoosePacks;
                    foreach (string file in Directory.GetFiles(directory, "*.json").OrderBy(path => path, StringComparer.Ordinal))
                        ReadPack(owner, packs, Path.GetFileNameWithoutExtension(file), file, () => File.ReadAllText(file));
                }
            }
            PerformInjection();
            LocalePatches.SyncModItemInstances();
        }

        private static void ReadPack(string owner, Dictionary<string, Pack> packs, string code, string origin, Func<string> read)
        {
            if (packs.ContainsKey(code)) return;
            try { packs.Add(code, new Pack(TranslationTemplateGenerator.Parse(read()))); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is ArgumentException)
            {
                ScavLibPlugin.Log?.LogWarning($"[ScavLib.i18n] Could not load '{origin}' for '{owner}': {ex.Message}");
            }
        }

        /// <summary>Finds language packs in lang, locale, locales and matching embedded resource groups.</summary>
        /// <remarks>Files take precedence over the embedded copy of the same language.</remarks>
        public static int DiscoverPacks(string owner, string modFolderPath, Assembly assembly = null, string resourcePrefix = null)
        {
            var source = GetSource(owner);
            var packs = new Dictionary<string, Pack>(StringComparer.OrdinalIgnoreCase);

            var folders = new[] { "lang", "locale", "locales" };
            if (modFolderPath != null)
                foreach (string folder in folders)
                {
                    var directory = Path.Combine(modFolderPath, folder);
                    if (!Directory.Exists(directory)) continue;
                    foreach (string file in Directory.EnumerateFiles(directory, "*.json").OrderBy(path => path, StringComparer.Ordinal))
                        ReadPack(owner, packs, Path.GetFileNameWithoutExtension(file), file, () => File.ReadAllText(file));
                }
            if (assembly != null)
                foreach (string name in assembly.GetManifestResourceNames().OrderBy(value => value, StringComparer.Ordinal))
                {
                    if (!name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
                    var segments = name.Split('.');
                    if (segments.Length < 3 || (resourcePrefix == null ? !folders.Contains(segments[segments.Length - 3], StringComparer.OrdinalIgnoreCase) :
                        !name.StartsWith(resourcePrefix.TrimEnd('.') + ".", StringComparison.Ordinal))) continue;
                    ReadPack(owner, packs, segments[segments.Length - 2], name, () =>
                    {
                        using (var reader = new StreamReader(assembly.GetManifestResourceStream(name))) return reader.ReadToEnd();
                    });
                }

            source.Packs = packs;
            PerformInjection();
            LocalePatches.SyncModItemInstances();
            return packs.Count;
        }

        public static string GetGameLanguageCode()
        {
            var code = Locale.currentLangName;
            if (string.IsNullOrWhiteSpace(code)) code = PlayerPrefs.GetString("locale", "EN");
            return string.IsNullOrWhiteSpace(code) ? "EN" : code;
        }

        /// <summary>Registers a Mod-owned UI or other game locale key using the supplied fallback.</summary>
        public static bool RegisterString(string owner, string key, string fallback) =>
            RegisterString(owner, key, null, fallback);

        /// <summary>Registers a Mod-owned string with optional translations supplied in code.</summary>
        public static bool RegisterString(string owner, string key, IReadOnlyDictionary<string, string> translations, string fallback = "")
        {
            if (ContentReloadTransaction.RegistrationBatch is ContentReloadBatch batch)
            {
                if (!string.Equals(ContentRegistrationResult.ResolveOwner(owner), batch.Owner, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"locale.{key}.owner: Expected '{batch.Owner}'.");
                batch.AddText(key, translations, fallback);
                return true;
            }
            return RegisterText(GetSource(owner), ("other", key), translations, fallback);
        }

        /// <summary>Resolves a mod's text for a language without changing the game's current language.</summary>
        public static string GetTextForLanguage(string owner, string key, string language, string fallback = null) =>
            !string.IsNullOrWhiteSpace(owner) && !string.IsNullOrWhiteSpace(language) && Sources.TryGetValue(owner, out var source) &&
            TryResolve(source, ("other", key), LanguageChain(language), out string value) ? value : fallback;

        /// <summary>Adds a string to a native language table with the same owner and language fallback rules.</summary>
        public static bool RegisterSectionString(string owner, GameLocaleSection section, string key,
            IReadOnlyDictionary<string, string> translations, string fallback = "")
        {
            if (!Enum.IsDefined(typeof(GameLocaleSection), section)) throw new ArgumentOutOfRangeException(nameof(section));
            var address = section == GameLocaleSection.Tutorial ? ("other", "tut" + key) : (section.ToString().ToLowerInvariant(), key);
            return RegisterText(GetSource(owner), address, translations, fallback);
        }

        internal static JObject CaptureRoomText(string owner, string key)
        {
            if (!Sources.TryGetValue(owner, out var source)) return null;
            var result = new JObject();
            var name = ("other", key);
            foreach (string language in source.Packs.Keys.Concat(source.LoosePacks.Keys).Concat(source.Text.TryGetValue(name, out var text)
                ? text.Languages.Keys : Enumerable.Empty<string>()).Append("EN").Distinct(StringComparer.OrdinalIgnoreCase))
                if (TryResolve(source, name, LanguageChain(language), out string value)) result.Add(language, value);
            return result.Count == 0 ? null : result;
        }

        internal static Action InstallRoomText(string owner, string key, string value)
        {
            if (RoomFallback.ContainsKey(key)) return () => { };
            RoomFallback.Add(key, (owner, value));
            return () => RoomFallback.Remove(key);
        }

        internal static bool DeclareString(string owner, string key, string fallback)
        {
            var source = GetSource(owner);
            return source.Text.ContainsKey(("other", key)) || RegisterText(source, ("other", key), null, fallback);
        }

        internal static void RegisterItem(string owner, string id, IReadOnlyDictionary<string, string> names,
            IReadOnlyDictionary<string, string> descriptions, string fallbackName, string fallbackDescription)
        {
            var source = GetSource(owner);
            source.ItemIds.Add(id);
            source.ItemDescriptions.Add(id + "dsc");
            RegisterText(source, ("items", id), names, fallbackName);
            RegisterText(source, ("items", id + "dsc"), descriptions, fallbackDescription);
        }

        internal static void RegisterLiquid(string owner, string id, bool localeFromItem, IReadOnlyDictionary<string, string> names,
            IReadOnlyDictionary<string, string> descriptions, string fallbackName, string fallbackDescription)
        {
            var source = GetSource(owner);
            if (!localeFromItem || names.Count != 0)
                RegisterText(source, (localeFromItem ? "items" : "other", id), names, fallbackName);
            RegisterText(source, ("other", id + "dsc"), descriptions, fallbackDescription);
        }

        private static bool RegisterText(Source source, (string Section, string Key) key,
            IReadOnlyDictionary<string, string> translations, string fallback)
        {
            if (string.IsNullOrWhiteSpace(key.Key)) throw new ArgumentException("Provide a locale key.", nameof(key));
            if (Owners.TryGetValue(key, out var owner) && !SameOwner(owner, source.Owner))
            {
                WarnConflict(key, owner, source.Owner);
                return false;
            }

            Owners[key] = source.Owner;
            source.Text[key] = new Text(translations, fallback);
            TrackLanguage();
            if (Locale.currentLang != null && TryResolve(source, key, LanguageChain(GetGameLanguageCode()), out var value))
                Inject(source.Owner, key, value);
            return true;
        }

        public static void PerformInjection()
        {
            if (Locale.currentLang == null) return;
            TrackLanguage();
            foreach (var entry in Injected)
            {
                var target = Target(entry.Key.Section);
                if (target == null || !target.TryGetValue(entry.Key.Key, out var value) || value != entry.Value.Applied) continue;
                if (entry.Value.Before == null) target.Remove(entry.Key.Key);
                else target[entry.Key.Key] = entry.Value.Before;
            }
            Injected.Clear();

            var languages = LanguageChain(GetGameLanguageCode());
            foreach (var source in Sources.Values)
            {
                var packs = languages.SelectMany(source.PacksFor).ToArray();
                foreach (var key in source.Text.Keys.Concat(packs.SelectMany(pack => pack.Text.Keys)).Distinct())
                    if (TryResolve(source, key, languages, out var value)) Inject(source.Owner, key, value);

                if (packs.Length == 0) continue;
                var complex = new JObject();
                var merge = new JsonMergeSettings { MergeArrayHandling = MergeArrayHandling.Replace };
                foreach (var pack in packs.Reverse()) complex.Merge(pack.Complex, merge);
                InjectPauseQuotes(complex["pauseQuotes"], Locale.currentLang.pauseQuotes);
            }
            InjectDialogues(languages);
            var other = Target("other");
            if (other == null) return;
            foreach (var entry in network.RoomContent.RemoteLocale)
            {
                if (other.ContainsKey(entry.Key)) continue;
                var translations = network.RoomDefinition.ReadTranslations(entry.Text);
                foreach (string language in languages)
                    if (translations.TryGetValue(language, out string text))
                    {
                        Inject(entry.Owner, ("other", entry.Key), text);
                        break;
                    }
            }
            foreach (var entry in RoomFallback)
                if (!other.ContainsKey(entry.Key)) Inject(entry.Value.Owner, ("other", entry.Key), entry.Value.Value);
        }

        internal static bool TryGetItemText(string key, out string value)
        {
            value = null;
            return Injected.TryGetValue(("items", key), out var text) && (value = text.Applied) != null;
        }

        internal static IEnumerable<(string Section, string Key, string Value)> TemplateEntries(string owner)
        {
            if (!Sources.TryGetValue(owner ?? "", out var source)) yield break;
            var languages = LanguageChain("EN");
            var keys = source.Text.Keys.Concat(source.PacksFor("EN").SelectMany(pack => pack.Text.Keys));
            foreach (var key in keys.Distinct().OrderBy(key => key.Section, StringComparer.Ordinal).ThenBy(key => key.Key, StringComparer.Ordinal))
            {
                if (Owners.TryGetValue(key, out var declared) && !SameOwner(declared, owner)) continue;
                if (key.Section == "other" && source.ItemDescriptions.Contains(key.Key) && !source.Text.ContainsKey(key)) continue;
                if (TryResolve(source, key, languages, out var value)) yield return (key.Section, key.Key, value);
            }
        }

        internal static bool IsItemDescription(string owner, string key) =>
            Sources.TryGetValue(owner, out var source) && source.ItemDescriptions.Contains(key);

        internal static Dictionary<(string Section, string Key), string> ReadStrings(JObject root)
        {
            var result = new Dictionary<(string, string), string>();
            foreach (var section in root.Properties())
            {
                string name = Sections.FirstOrDefault(candidate => candidate.Equals(section.Name, StringComparison.OrdinalIgnoreCase));
                if (name != null)
                {
                    if (!(section.Value is JObject dictionary))
                        throw new JsonSerializationException($"Locale section '{section.Name}' must be a JSON object.");
                    AddStrings(name == "tutorial" ? "other" : name, dictionary.Properties(), name == "tutorial" ? "tut" : "", result);
                }
                else if (!Reserved.Contains(section.Name))
                {
                    AddStrings("other", new[] { section }, "", result);
                }
            }
            return result;
        }

        private static void AddStrings(string section, IEnumerable<JProperty> properties, string prefix,
            Dictionary<(string, string), string> entries)
        {
            foreach (var property in properties)
            {
                string key = prefix + property.Name;
                if (property.Value is JObject child)
                    AddStrings(section, child.Properties(), key + ".", entries);
                else if (property.Value.Type == JTokenType.String)
                    entries[(section, key)] = (string)property.Value;
            }
        }

        private static void TrackLanguage()
        {
            if (ReferenceEquals(_languageTable, Locale.currentLang)) return;
            _languageTable = Locale.currentLang;
            Injected.Clear();
            InjectedDialogue.Clear();
        }

        private static void Inject(string owner, (string Section, string Key) key, string value)
        {
            bool declared = Owners.TryGetValue(key, out var claimant);
            if (declared && !SameOwner(claimant, owner))
            {
                WarnConflict(key, claimant, owner);
                return;
            }

            var target = Target(key.Section);
            if (target == null) return;
            target.TryGetValue(key.Key, out var before);
            if (Injected.TryGetValue(key, out var previous))
            {
                if (!SameOwner(previous.Owner, owner) && !declared)
                {
                    WarnConflict(key, previous.Owner, owner);
                    return;
                }
                if (before == previous.Applied) before = previous.Before;
            }

            target[key.Key] = value;
            Injected[key] = (owner, before, value);
        }

        private static Dictionary<string, string> Target(string section)
        {
            var language = Locale.currentLang;
            if (language == null) return null;
            switch (section)
            {
                case "items": return language.main;
                case "buildings": return language.buildings;
                case "moodles": return language.moodles;
                default: return language.other;
            }
        }

        private static string[] LanguageChain(string language) => new[] { language, language.Split('-')[0], "EN" }
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        private static bool TryResolve(Source source, (string Section, string Key) key, string[] languages, out string value)
        {
            source.Text.TryGetValue(key, out var declared);
            if (declared?.Reloaded is string reloaded)
            {
                value = reloaded;
                return true;
            }
            foreach (var language in languages)
            {
                foreach (var pack in source.PacksFor(language))
                    if (pack.Text.TryGetValue(key, out value) ||
                        (key.Section == "items" && source.ItemDescriptions.Contains(key.Key) && pack.Text.TryGetValue(("other", key.Key), out value)))
                        return true;
                if (declared != null && declared.Languages.TryGetValue(language, out value)) return true;
            }
            value = declared?.Fallback;
            return value != null;
        }

        internal static bool TryGetReloadText(string owner, string section, string key, out string value, out Action<string> apply)
        {
            value = null;
            apply = null;
            var id = (section, key);
            if (!Owners.TryGetValue(id, out var registered) || !SameOwner(ContentRegistrationResult.ResolveOwner(registered), owner) ||
                !Sources.TryGetValue(registered, out var source) || !source.Text.TryGetValue(id, out var text))
                return false;
            value = text.Reloaded;
            apply = next => text.Reloaded = next;
            return true;
        }

        internal static string GetDeclaredStringOwner(string key) =>
            Owners.TryGetValue(("other", key), out var owner) ? owner : null;

        internal static void CheckReloadOwner(string owner, string key)
        {
            if (Owners.TryGetValue(("other", key), out var existing) && !SameOwner(owner, existing))
                throw new InvalidOperationException($"locale.{key}: The key belongs to '{existing}'.");
        }

        internal static void CaptureReload(ContentReloadTransaction transaction, string owner)
        {
            transaction.Capture(Owners);
            transaction.Capture(Sources);
            if (!Sources.TryGetValue(owner, out var source)) return;
            transaction.Capture(source.Text);
            transaction.Capture(source.ItemIds);
            transaction.Capture(source.ItemDescriptions);
        }

        internal static void RetireReloadText(string owner, string section, string key)
        {
            var address = (section, key);
            if (!Owners.TryGetValue(address, out var found) || !SameOwner(owner, found) || !Sources.TryGetValue(found, out var source)) return;
            source.Text.Remove(address);
            Owners.Remove(address);
        }

        internal static void RetireReloadItemText(string owner, string id)
        {
            if (Sources.TryGetValue(owner, out var source))
            {
                source.ItemIds.Remove(id);
                source.ItemDescriptions.Remove(id + "dsc");
            }
            if (liquid.CustomLiquidRegistry.GetOwner(id) == null) RetireReloadText(owner, "items", id);
            RetireReloadText(owner, "items", id + "dsc");
        }

        private static bool SameOwner(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

        private static void WarnConflict((string Section, string Key) key, string owner, string rejected)
        {
            string message = $"Locale key '{key.Section}.{key.Key}' belongs to '{owner}'; ignored claim by '{rejected}'.";
            if (ReportedConflicts.Add(message)) ScavLibPlugin.Log?.LogWarning($"[ScavLib.i18n] {message}");
        }

        private static Source GetSource(string owner)
        {
            ContentReloadTransaction.RequirePublication();
            if (string.IsNullOrWhiteSpace(owner)) throw new ArgumentException("Provide the Mod GUID.", nameof(owner));
            if (!Sources.TryGetValue(owner, out var source)) Sources.Add(owner, source = new Source(owner));
            return source;
        }

        private sealed class Source
        {
            internal readonly string Owner;
            internal readonly Dictionary<(string Section, string Key), Text> Text = new Dictionary<(string, string), Text>();
            internal readonly HashSet<string> ItemIds = new HashSet<string>(StringComparer.Ordinal);
            internal readonly HashSet<string> ItemDescriptions = new HashSet<string>(StringComparer.Ordinal);
            internal Dictionary<string, Pack> Packs = new Dictionary<string, Pack>(StringComparer.OrdinalIgnoreCase);
            internal readonly Dictionary<string, Pack> LoosePacks = new Dictionary<string, Pack>(StringComparer.OrdinalIgnoreCase);

            internal Source(string owner) => Owner = owner;

            internal IEnumerable<Pack> PacksFor(string language)
            {
                if (LoosePacks.TryGetValue(language, out var loose)) yield return loose;
                if (Packs.TryGetValue(language, out var pack)) yield return pack;
            }
        }

        private sealed class Text
        {
            internal readonly Dictionary<string, string> Languages = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            internal readonly string Fallback;
            internal string Reloaded;

            internal Text(IReadOnlyDictionary<string, string> translations, string fallback)
            {
                if (translations != null)
                    foreach (var entry in translations)
                        if (entry.Value != null) Languages[entry.Key] = entry.Value;
                if (!Languages.ContainsKey("EN") && Languages.TryGetValue("English", out var english)) Languages["EN"] = english;
                Fallback = fallback;
            }
        }

        private sealed class Pack
        {
            internal readonly Dictionary<(string Section, string Key), string> Text;
            internal readonly Dictionary<(int Character, string Key), string[]> Dialogue;
            internal readonly JObject Complex = new JObject();

            internal Pack(JObject root)
            {
                Text = ReadStrings(root);
                Dialogue = ReadDialogue(root);
                if (root.TryGetValue("pauseQuotes", out var data)) Complex["pauseQuotes"] = data.DeepClone();
            }
        }

        private static void InjectPauseQuotes(JToken source, object target)
        {
            // The Demo stores one list. The full game looks up quotes by category.
            if (target is List<string> flat)
            {
                if (source is JArray quotes) AppendDistinctQuotes(flat, quotes);
                else if (source is JObject groups)
                    foreach (var group in groups.Properties())
                        if (group.Value is JArray lines) AppendDistinctQuotes(flat, lines);
            }
            else if (target is Dictionary<string, List<string>> categorized)
            {
                if (source is JArray quotes) AppendCategorizedQuotes(categorized, "normal", quotes);
                else if (source is JObject groups)
                    foreach (var group in groups.Properties())
                        if (group.Value is JArray lines) AppendCategorizedQuotes(categorized, group.Name, lines);
            }
        }

        private static void AppendCategorizedQuotes(Dictionary<string, List<string>> categories, string key, JArray quotes)
        {
            if (!categories.TryGetValue(key, out var list)) categories.Add(key, list = new List<string>());
            AppendDistinctQuotes(list, quotes);
        }

        private static void AppendDistinctQuotes(List<string> target, JArray quotes)
        {
            foreach (var quote in quotes)
            {
                string value = quote.ToString();
                if (!target.Contains(value)) target.Add(value);
            }
        }

        public static void RefreshAllUI()
        {
            foreach (var ui in UnityEngine.Object.FindObjectsOfType<UILocalizer>())
                if (ui.TryGetComponent<TextMeshProUGUI>(out var text))
                {
                    string translated = Locale.GetOther(ui.key);
                    text.text = ui.upper ? translated.ToUpper() : translated;
                }
        }
    }

    public enum GameLocaleSection { Items, Buildings, Moodles, Other, Tutorial }
}
