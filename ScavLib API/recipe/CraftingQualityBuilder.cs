using System;
using System.Collections.Generic;
using System.Linq;
using ScavLib.content;
using ScavLib.i18n;

namespace ScavLib.recipe
{
    /// <summary>Names a mod-owned crafting quality for the game's recipe and item displays.</summary>
    public sealed class CraftingQualityBuilder
    {
        private readonly string _name;
        private readonly string _owner;
        private readonly string _fallback;
        private readonly Dictionary<string, string> _translations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private bool _invalidTranslation;

        private CraftingQualityBuilder(string name, string owner, string fallback)
        {
            _name = name;
            _owner = ContentRegistrationResult.ResolveOwner(owner);
            _fallback = fallback;
        }

        public static CraftingQualityBuilder Create(string name, string owner, string fallbackName) =>
            new CraftingQualityBuilder(name, owner, fallbackName);

        /// <summary>The stable ID to use in item, liquid and recipe definitions.</summary>
        public string Id => _owner + ":" + _name;

        public ContentRegistrationResult RegistrationResult { get; private set; }

        public CraftingQualityBuilder WithName(string language, string text)
        {
            if (RegistrationResult.Status == ContentRegistrationStatus.Registered)
                throw new InvalidOperationException("The crafting quality has already been registered.");
            if (string.IsNullOrWhiteSpace(language) || language.Trim() != language || string.IsNullOrWhiteSpace(text))
                _invalidTranslation = true;
            else _translations[language] = text;
            return this;
        }

        public bool Register() => Register(out _);

        public bool Register(out string error)
        {
            ContentReloadTransaction.RequirePublication();
            HotReload.RequireMainThread();
            if (RegistrationResult.Status != ContentRegistrationStatus.Registered)
            {
                var definition = SnapshotForPreflight();
                var issue = definition.CraftingQualityIssues.FirstOrDefault();
                if (issue.Message != null)
                    RegistrationResult = ContentRegistrationResult.Failed(definition.Kind, Id, _owner, issue.Message, issue.Path, issue.Code);
                else if (!LocaleManager.RegisterString(_owner, LocaleKey(Id), _translations, _fallback))
                    RegistrationResult = ContentRegistrationResult.Failed(definition.Kind, Id, _owner, "The quality name could not be registered.",
                        "name", "QualityNameConflict");
                else RegistrationResult = ContentRegistrationResult.Registered.ForContent(definition.Kind, Id, _owner);
            }
            error = RegistrationResult.Error;
            return RegistrationResult.Accepted;
        }

        internal ContentPreflightDefinition SnapshotForPreflight()
        {
            var issues = new List<(string Code, string Path, string Message)>();
            if (!ContentRegistrationResult.IsSimpleId(_owner)) issues.Add(("InvalidOwner", "owner", "Provide the owning Mod GUID."));
            if (!ContentRegistrationResult.IsSimpleId(_name)) issues.Add(("InvalidId", "id", "Use letters, digits, dots, hyphens or underscores in the local ID."));
            if (string.IsNullOrWhiteSpace(_fallback)) issues.Add(("InvalidQualityName", "name", "Provide a fallback display name."));
            if (_invalidTranslation) issues.Add(("InvalidQualityName", "translations", "Provide a language code and a non-empty display name."));
            string key = LocaleKey(Id);
            if (RegistrationResult.Status != ContentRegistrationStatus.Registered && LocaleManager.GetDeclaredStringOwner(key) is string owner)
                issues.Add(("QualityNameConflict", "name", $"The quality locale key '{key}' is already declared by '{owner}'."));
            return new ContentPreflightDefinition("crafting-quality", Id, _owner) { CraftingQualityIssues = issues.ToArray() };
        }

        private static string LocaleKey(string id) => "cq" + id;
    }
}
