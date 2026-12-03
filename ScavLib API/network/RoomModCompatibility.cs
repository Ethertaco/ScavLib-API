using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx;
using BepInEx.Bootstrap;
using Newtonsoft.Json.Linq;
using ScavLib.assets;
using ScavLib.compat.casmp;

namespace ScavLib.network
{
    public enum RoomModSide { Unspecified, HostOnly, ClientOnly, Both }
    public enum RoomPeerCheck { AwaitingPeer, Checked, Unavailable }
    public enum RoomModIssueKind { Missing, VersionMismatch, SideConflict }

    /// <summary>A required endpoint's installed version and the range declared by the mod.</summary>
    public sealed class RoomModIssue
    {
        internal RoomModIssue(RoomModIssueKind kind, string guid, string endpoint, Version installed, RoomModEntry declaration)
        {
            Kind = kind;
            Guid = guid;
            Endpoint = endpoint;
            Installed = installed;
            Minimum = declaration.Minimum;
            Before = declaration.Before;
        }

        public RoomModIssueKind Kind { get; }
        public string Guid { get; }
        public string Endpoint { get; }
        public Version Installed { get; }
        public Version Minimum { get; }
        public Version Before { get; }

        internal string Requirement => Minimum == null && Before == null ? "any installed version" :
            string.Join(" and ", new[] { Minimum == null ? null : $">= {Minimum}", Before == null ? null : $"< {Before}" }
                .Where(value => value != null));

        public override string ToString() => Kind == RoomModIssueKind.SideConflict ?
            $"{Guid} declares different sides on the host and client." :
            $"{Endpoint} {Guid}: {(Installed == null ? "missing" : $"found {Installed}")}, requires {Requirement}.";
    }

    public sealed class RoomModEntry
    {
        internal RoomModEntry(string guid, Version version, RoomModSide side, Version minimum, Version before)
        {
            Guid = guid;
            Version = version;
            Side = side;
            Minimum = minimum;
            Before = before;
        }

        public string Guid { get; }
        public Version Version { get; }
        public RoomModSide Side { get; }
        public Version Minimum { get; }
        public Version Before { get; }
    }

    public sealed class RoomCompatibilityReport
    {
        internal RoomCompatibilityReport(uint peerId, RoomPeerCheck status, RoomModEntry[] remote = null, RoomModIssue[] issues = null)
        {
            PeerId = peerId;
            Status = status;
            RemoteMods = Array.AsReadOnly(remote ?? Array.Empty<RoomModEntry>());
            Issues = Array.AsReadOnly(issues ?? Array.Empty<RoomModIssue>());
        }

        /// <summary>On the client, peer zero represents the host.</summary>
        public uint PeerId { get; }
        public RoomPeerCheck Status { get; }
        public IReadOnlyList<RoomModEntry> RemoteMods { get; }
        public IReadOnlyList<RoomModIssue> Issues { get; }

        public override string ToString()
        {
            string peer = PeerId == 0 ? "Host" : $"Client {PeerId}";
            switch (Status)
            {
                case RoomPeerCheck.AwaitingPeer: return $"{peer}: waiting for the SLA mod manifest.";
                case RoomPeerCheck.Unavailable: return $"{peer}: unable to verify the SLA mod manifest.";
                default: return Issues.Count == 0 ? $"{peer}: mod requirements match." :
                    $"{peer}: {Issues.Count} mod requirement(s) differ. " + string.Join(" ", Issues);
            }
        }
    }

    /// <summary>Declares per-room mod requirements and exposes the result of checking each peer.</summary>
    public static class RoomModCompatibility
    {
        private static readonly Dictionary<string, RoomModEntry> Declarations =
            new Dictionary<string, RoomModEntry>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<uint, RoomCompatibilityReport> Reports = new Dictionary<uint, RoomCompatibilityReport>();
        internal const int ManifestLimit = 512;

        /// <summary>Declares which endpoints require the plugin, with an inclusive minimum and exclusive upper version.</summary>
        public static void Declare(BaseUnityPlugin plugin, RoomModSide side, Version minimum = null, Version before = null)
        {
            if (plugin == null) throw new ArgumentNullException(nameof(plugin));
            Declare(plugin.Info.Metadata.GUID, side, minimum, before);
        }

        public static void Declare(string owner, RoomModSide side, Version minimum = null, Version before = null)
        {
            ModAssets.RequireGameThread();
            if (TogetherSession.IsRunning) throw new InvalidOperationException("Declare mod requirements before starting a Together room.");
            if (!ValidGuid(owner) || !Chainloader.PluginInfos.ContainsKey(owner))
                throw new ArgumentException("Use the GUID of a loaded BepInEx plugin.", nameof(owner));
            if (side < RoomModSide.HostOnly || side > RoomModSide.Both || (minimum != null && before != null && minimum >= before))
                throw new ArgumentException("Choose a required side and an increasing version range.");
            Declarations[owner] = new RoomModEntry(owner, null, side, minimum, before);
        }

        public static IReadOnlyList<RoomCompatibilityReport> GetReports()
        {
            ModAssets.RequireGameThread();
            return Reports.Values.OrderBy(report => report.PeerId).ToArray();
        }

        public static event Action<RoomCompatibilityReport> ReportChanged;

        internal static bool ValidGuid(string guid) => guid != null && guid.Length <= 100 &&
            content.ContentRegistrationResult.IsSimpleId(guid);

        internal static RoomModEntry[] Capture()
        {
            return Chainloader.PluginInfos.Values.Where(plugin => ValidGuid(plugin.Metadata.GUID))
                .Select(plugin =>
                {
                    var metadata = plugin.Metadata;
                    Declarations.TryGetValue(metadata.GUID, out var declaration);
                    return new RoomModEntry(metadata.GUID, metadata.Version, declaration?.Side ?? RoomModSide.Unspecified,
                        declaration?.Minimum, declaration?.Before);
                }).OrderBy(entry => entry.Guid, StringComparer.OrdinalIgnoreCase).ToArray();
        }

        internal static JArray Write(IEnumerable<RoomModEntry> entries) => new JArray(entries.Select(entry =>
            new JArray(entry.Guid, entry.Version.ToString(), (int)entry.Side, entry.Minimum?.ToString(), entry.Before?.ToString())));

        internal static bool TryRead(JToken value, out RoomModEntry[] entries)
        {
            entries = null;
            if (!(value is JArray list) || list.Count > ManifestLimit) return false;
            var parsed = new List<RoomModEntry>(list.Count);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in list)
            {
                if (!(item is JArray row) || row.Count != 5 || row[0].Type != JTokenType.String ||
                    !ValidGuid((string)row[0]) || !seen.Add((string)row[0]) ||
                    !ReadVersion(row[1], out var installed) || installed == null ||
                    row[2].Type != JTokenType.Integer || !int.TryParse(row[2].ToString(), out int side) || side < 0 || side > 3 ||
                    !ReadVersion(row[3], out var minimum) || !ReadVersion(row[4], out var before) ||
                    (side == 0 && (minimum != null || before != null)) || (minimum != null && before != null && minimum >= before))
                    return false;
                parsed.Add(new RoomModEntry((string)row[0], installed, (RoomModSide)side, minimum, before));
            }
            entries = parsed.ToArray();
            return true;
        }

        private static bool ReadVersion(JToken token, out Version version)
        {
            version = null;
            if (token.Type == JTokenType.Null) return true;
            return token.Type == JTokenType.String && ((string)token).Length <= 45 && Version.TryParse((string)token, out version);
        }

        internal static RoomCompatibilityReport Compare(uint peerId, RoomModEntry[] host, RoomModEntry[] client)
        {
            var hosts = host.ToDictionary(entry => entry.Guid, StringComparer.OrdinalIgnoreCase);
            var clients = client.ToDictionary(entry => entry.Guid, StringComparer.OrdinalIgnoreCase);
            var issues = new List<RoomModIssue>();
            foreach (string guid in hosts.Keys.Union(clients.Keys, StringComparer.OrdinalIgnoreCase).OrderBy(id => id, StringComparer.OrdinalIgnoreCase))
            {
                hosts.TryGetValue(guid, out var onHost);
                clients.TryGetValue(guid, out var onClient);
                var fromHost = onHost?.Side ?? RoomModSide.Unspecified;
                var fromClient = onClient?.Side ?? RoomModSide.Unspecified;
                if (fromHost != RoomModSide.Unspecified && fromClient != RoomModSide.Unspecified && fromHost != fromClient)
                    issues.Add(new RoomModIssue(RoomModIssueKind.SideConflict, guid, null, null, onHost));
                CheckEndpoint(issues, guid, "host", onHost?.Version, RoomModSide.HostOnly, onHost, onClient);
                CheckEndpoint(issues, guid, "client", onClient?.Version, RoomModSide.ClientOnly, onHost, onClient);
            }
            return new RoomCompatibilityReport(peerId, RoomPeerCheck.Checked, peerId == 0 ? host : client, issues.ToArray());
        }

        private static void CheckEndpoint(List<RoomModIssue> issues, string guid, string endpoint, Version installed,
            RoomModSide side, RoomModEntry host, RoomModEntry client)
        {
            foreach (var requirement in new[] { host, client })
            {
                if (requirement == null || (requirement.Side != side && requirement.Side != RoomModSide.Both)) continue;
                if (installed == null)
                    AddIssue(issues, RoomModIssueKind.Missing, guid, endpoint, null, requirement);
                else if ((requirement.Minimum != null && installed < requirement.Minimum) ||
                    (requirement.Before != null && installed >= requirement.Before))
                    AddIssue(issues, RoomModIssueKind.VersionMismatch, guid, endpoint, installed, requirement);
            }
        }

        private static void AddIssue(List<RoomModIssue> issues, RoomModIssueKind kind, string guid, string endpoint,
            Version installed, RoomModEntry requirement)
        {
            if (!issues.Any(issue => issue.Kind == kind && issue.Guid == guid && issue.Endpoint == endpoint &&
                issue.Minimum == requirement.Minimum && issue.Before == requirement.Before))
                issues.Add(new RoomModIssue(kind, guid, endpoint, installed, requirement));
        }

        internal static void Set(RoomCompatibilityReport report)
        {
            Reports[report.PeerId] = report;
            if (report.Issues.Count != 0)
                ScavLibPlugin.Log.LogWarning($"[ScavLib] Together {report}");
            else if (report.Status != RoomPeerCheck.AwaitingPeer)
                ScavLibPlugin.Log.LogInfo($"[ScavLib] Together {report}");
            if (ReportChanged == null) return;
            foreach (Action<RoomCompatibilityReport> subscriber in ReportChanged.GetInvocationList())
            {
                try { subscriber(report); }
                catch (Exception ex) { ModNetwork.LogFailure("room compatibility report", ex); }
            }
        }

        internal static void Forget(uint peerId) => Reports.Remove(peerId);
        internal static void Clear() => Reports.Clear();
    }
}
