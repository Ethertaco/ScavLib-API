using System;
using BepInEx.Bootstrap;

namespace ScavLib.content
{
    /// <summary>The current outcome of a content builder's registration request.</summary>
    public enum ContentRegistrationStatus
    {
        NotRequested,
        Pending,
        Registered,
        Failed
    }

    /// <summary>A snapshot of a builder's current registration result.</summary>
    public readonly struct ContentRegistrationResult
    {
        internal const string MissingOwnerError = "Provide the registering Mod's BepInEx GUID or plugin name.";

        public ContentRegistrationStatus Status { get; }
        public string Error { get; }
        public string Kind { get; }
        public string Id { get; }
        public string Owner { get; }
        public string Code { get; }
        public string Path { get; }
        public string Reason { get; }

        /// <summary>True if the request succeeded or is waiting for game setup.</summary>
        public bool Accepted => Status == ContentRegistrationStatus.Pending || Status == ContentRegistrationStatus.Registered;

        private ContentRegistrationResult(ContentRegistrationStatus status, string kind = null, string id = null,
            string owner = null, string code = null, string path = null, string reason = null)
        {
            Status = status;
            Kind = kind;
            Id = id;
            Owner = owner;
            Code = code;
            Path = path;
            Reason = reason;
            Error = reason == null ? null : $"Cannot register {kind} '{id ?? "<missing>"}' for '{owner ?? "<unknown>"}': {reason}";
        }

        internal static ContentRegistrationResult Pending => new ContentRegistrationResult(ContentRegistrationStatus.Pending);
        internal static ContentRegistrationResult Registered => new ContentRegistrationResult(ContentRegistrationStatus.Registered);

        internal ContentRegistrationResult ForContent(string kind, string id, string owner) =>
            new ContentRegistrationResult(Status, kind, id, owner, Code, Path, Reason);

        internal static ContentRegistrationResult Failed(string kind, string id, string owner, string reason,
            string path = "registration", string code = "RegistrationFailed", bool log = true)
        {
            var result = new ContentRegistrationResult(ContentRegistrationStatus.Failed, kind, id, owner, code, path,
                reason ?? "The definition could not be published.");
            if (log) ScavLibPlugin.Log?.LogError($"{result.Error} [{result.Code} at {result.Path}]");
            return result;
        }

        internal static bool IsValidId(string id) => !string.IsNullOrWhiteSpace(id) && id == id.Trim();

        internal static bool IsSimpleId(string value)
        {
            if (string.IsNullOrEmpty(value)) return false;
            foreach (char c in value)
                if (!(c >= 'a' && c <= 'z') && !(c >= 'A' && c <= 'Z') && !(c >= '0' && c <= '9') &&
                    c != '-' && c != '_' && c != '.') return false;
            return true;
        }

        internal static string ResolveOwner(string owner)
        {
            string id = owner?.Trim();
            if (string.IsNullOrEmpty(id) || Chainloader.PluginInfos.ContainsKey(id))
                return id;

            string match = null;
            foreach (var plugin in Chainloader.PluginInfos.Values)
            {
                if (!string.Equals(plugin.Metadata.Name, id, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(plugin.Metadata.GUID, id, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (match != null)
                    return id;
                match = plugin.Metadata.GUID;
            }
            return match ?? id;
        }
    }
}
