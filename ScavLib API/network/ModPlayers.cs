using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using ScavLib.compat.casmp;
using ScavLib.status;

namespace ScavLib.network
{
    public readonly struct ModPlayerStatus
    {
        public string Id { get; }
        /// <summary>The native limb name, or null for a body status.</summary>
        public string Limb { get; }
        public StatusInstance Instance { get; }

        internal ModPlayerStatus(string id, string limb, StatusInstance instance)
        {
            Id = id;
            Limb = limb;
            Instance = instance;
        }
    }

    public readonly struct ModPlayerRequest
    {
        public uint SenderId { get; }
        public uint PlayerId { get; }
        /// <summary>The exact proposed native field change, when present.</summary>
        public ModBodyChange? Change { get; }
        /// <summary>The field being read. Both Field and Change are null for a status query.</summary>
        public ModBodyQuery? Field { get; }

        internal ModPlayerRequest(uint senderId, uint playerId, ModBodyChange? change, ModBodyQuery? field)
        {
            SenderId = senderId;
            PlayerId = playerId;
            Change = change;
            Field = field;
        }
    }

    /// <summary>Room-scoped player IDs and host-authoritative status and body access.</summary>
    public static class ModPlayers
    {
        public const uint HostId = 0;
        public static uint? LocalId => ModNetwork.IsHost || ModNetwork.IsClient ? TogetherSession.LocalPlayerId() : null;

        /// <summary>Returns a detached list of the player IDs visible in the current room.</summary>
        public static IReadOnlyList<uint> GetPlayerIds() => ModNetwork.IsHost || ModNetwork.IsClient
            ? TogetherSession.PlayerIds().OrderBy(id => id).ToArray() : Array.Empty<uint>();

        /// <summary>Reads all active SLA body and limb statuses on the host.</summary>
        public static bool TryGetStatuses(uint playerId, out IReadOnlyList<ModPlayerStatus> statuses)
        {
            statuses = Array.Empty<ModPlayerStatus>();
            if (!TryGetBody(playerId, out var body)) return false;
            statuses = ReadStatuses(body, owner: null);
            return true;
        }

        /// <summary>Applies a supported native body change on the host.</summary>
        public static bool TryApply(uint playerId, ModBodyChange change) =>
            TryGetBody(playerId, out var body) && Apply(body, change);

        /// <summary>Reads a supported native body or limb field from a live player on the host.</summary>
        public static bool TryReadField(uint playerId, ModBodyQuery field, out float value)
        {
            value = 0f;
            return TryGetBody(playerId, out var body) && field.TryRead(body, out value);
        }

        /// <summary>Registers an opt-in policy for queries of this mod's statuses and changes to native body fields.</summary>
        public static ModPlayerAccess RegisterAccess(string owner, string key, Func<ModPlayerRequest, bool> authorize) =>
            RegisterAccess(owner, key, authorize, allowPublicFields: false);

        /// <summary>Opts into named public-field requests in addition to the typed fields.</summary>
        public static ModPlayerAccess RegisterAccess(string owner, string key, Func<ModPlayerRequest, bool> authorize, bool allowPublicFields)
        {
            if (authorize == null) throw new ArgumentNullException(nameof(authorize));
            string address = ModData.Address(owner, key);
            string statusOwner = address.Substring(0, address.IndexOf(':'));
            return new ModPlayerAccess(ModNetwork.RegisterChannel(owner, key, (sender, request) =>
                Receive(statusOwner, authorize, allowPublicFields, sender, request)));
        }

        private static JToken Receive(string owner, Func<ModPlayerRequest, bool> authorize, bool allowPublicFields, uint sender, JToken request)
        {
            if (!(request is JObject packet) || !ModNetwork.TryPeerId(packet["player"], out uint playerId) ||
                !TogetherSession.HasPlayer(sender) || !TryGetBody(playerId, out var body)) return JValue.CreateNull();
            ModBodyChange? change = null;
            ModBodyQuery? field = null;
            if (packet["change"] != null)
            {
                if (!ModBodyChange.TryRead(packet["change"], out var parsed) || (!allowPublicFields && parsed.Target.IsPublicField))
                    return JValue.CreateNull();
                change = parsed;
            }
            if (packet["field"] != null)
            {
                if (change.HasValue || !ModBodyQuery.TryRead(packet["field"], out var parsed) || (!allowPublicFields && parsed.IsPublicField))
                    return JValue.CreateNull();
                field = parsed;
            }
            if (!authorize(new ModPlayerRequest(sender, playerId, change, field))) return JValue.CreateNull();
            if (change.HasValue) return Apply(body, change.Value) ? new JValue(true) : JValue.CreateNull();
            if (field.HasValue) return field.Value.TryRead(body, out float value) ? new JValue(value) : JValue.CreateNull();
            return new JArray(ReadStatuses(body, owner).Select(status => new JArray(status.Id, status.Limb,
                status.Instance.RemainingSeconds, status.Instance.Data)));
        }

        private static bool Apply(Body body, ModBodyChange change)
        {
            if (!change.Apply(body)) return false;
            try { TogetherSession.QueueHealth(body); }
            catch (Exception ex) { ModNetwork.LogFailure("player health update", ex); }
            return true;
        }

        /// <summary>Resolves a live native player body on the host for custom gameplay rules.</summary>
        public static bool TryGetBody(uint id, out Body body)
        {
            body = null;
            if (!ModNetwork.IsHost || !WorldGeneration.world || !WorldGeneration.world.worldExists ||
                WorldGeneration.world.generatingWorld) return false;
            var candidate = TogetherSession.GetPlayerBody(id);
            if (!candidate || !candidate.alive) return false;
            body = candidate;
            return true;
        }

        private static IReadOnlyList<ModPlayerStatus> ReadStatuses(Body body, string owner) => StatusRuntime.ReadActive(body, owner)
            .Select(entry => new ModPlayerStatus(entry.Id, entry.Limb, entry.Instance)).ToArray();
    }

    public sealed class ModPlayerAccess
    {
        private readonly ModChannel _channel;

        internal ModPlayerAccess(ModChannel channel) => _channel = channel;

        /// <summary>Reads one host field with the separately registered mod policy.</summary>
        public bool RequestField(uint playerId, ModBodyQuery field, Action<ModReplyStatus, float> complete)
        {
            if (complete == null) throw new ArgumentNullException(nameof(complete));
            return playerId <= ushort.MaxValue && field.IsValid && _channel.Request(
                new JObject { ["player"] = playerId, ["field"] = field.Write() }, reply =>
                {
                    float value = 0f;
                    var status = reply.Status;
                    if (status == ModReplyStatus.Received && !ModBodyChange.TryNumber(reply.Data, out value))
                        status = ModReplyStatus.Rejected;
                    complete(status, value);
                });
        }

        /// <summary>Requests active body and limb statuses owned by this mod, subject to the host policy.</summary>
        public bool RequestStatuses(uint playerId, Action<ModReplyStatus, IReadOnlyList<ModPlayerStatus>> complete)
        {
            if (complete == null) throw new ArgumentNullException(nameof(complete));
            return playerId <= ushort.MaxValue && _channel.Request(new JObject { ["player"] = playerId }, reply =>
            {
                var statuses = new List<ModPlayerStatus>();
                var status = reply.Status;
                if (status == ModReplyStatus.Received && !ReadStatuses(reply.Data, statuses))
                {
                    statuses.Clear();
                    status = ModReplyStatus.Rejected;
                }
                complete(status, statuses.AsReadOnly());
            });
        }

        /// <summary>Requests one native change. The registered policy and the host determine whether it is applied.</summary>
        public bool RequestChange(uint playerId, ModBodyChange change, Action<ModReplyStatus> complete)
        {
            if (complete == null) throw new ArgumentNullException(nameof(complete));
            return playerId <= ushort.MaxValue && change.IsValid && _channel.Request(new JObject
            {
                ["player"] = playerId,
                ["change"] = change.Write()
            }, reply => complete(reply.Status == ModReplyStatus.Received &&
                (reply.Data?.Type != JTokenType.Boolean || !(bool)reply.Data) ? ModReplyStatus.Rejected : reply.Status));
        }

        private static bool ReadStatuses(JToken value, List<ModPlayerStatus> statuses)
        {
            if (!(value is JArray rows)) return false;
            foreach (var token in rows)
            {
                if (!(token is JArray row) || row.Count != 4 || row[0].Type != JTokenType.String ||
                    (row[1].Type != JTokenType.Null && row[1].Type != JTokenType.String) ||
                    !ModBodyChange.TryNumber(row[2], out float time) || time <= 0 || !(row[3] is JObject data)) return false;
                statuses.Add(new ModPlayerStatus((string)row[0], (string)row[1], new StatusInstance(time, data)));
            }
            return true;
        }
    }
}
