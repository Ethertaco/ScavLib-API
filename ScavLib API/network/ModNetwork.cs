using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using HarmonyLib;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ScavLib.compat.casmp;
using UnityEngine;

namespace ScavLib.network
{
    public enum ModReplyStatus { Received, Rejected, TimedOut, Disconnected }

    public readonly struct ModReply
    {
        public ModReplyStatus Status { get; }
        public JToken Data { get; }

        internal ModReply(ModReplyStatus status, JToken data = null)
        {
            Status = status;
            Data = data;
        }
    }

    /// <summary>Optional JSON messaging and host snapshots for mods on Together.</summary>
    public static partial class ModNetwork
    {
        /// <summary>Maximum UTF-8 size of a serialized SLA message, including its mod envelope.</summary>
        public const int MaxMessageBytes = 12 * 1024 * 1024 - 16 * 1024;
        private const string MessageRoute = "sla.mods.message.v1";
        private const string SnapshotRoute = "sla.mods.snapshot.v1";
        private const string ReplyRoute = "sla.mods.reply.v1";
        private const int PendingLimit = 16;
        private const float ReplyTimeout = 10f;
        private static readonly Dictionary<string, ModChannel> Channels = new Dictionary<string, ModChannel>();
        private static readonly Dictionary<string, ModSnapshot> Snapshots = new Dictionary<string, ModSnapshot>();
        private static readonly Dictionary<long, Pending> Requests = new Dictionary<long, Pending>();
        private static long _requestSequence;
        private static WorldGeneration _world;
        private static int _depth;
        private static long _view;
        private static float _nextPull;
        private static bool _pulling;

        public static bool IsAvailable { get; private set; }
        public static bool IsHost => IsAvailable && TogetherSession.IsRunning && !TogetherSession.IsRemoteClient;
        public static bool IsClient => IsAvailable && TogetherSession.IsRemoteClient && TogetherSession.IsConnected;

        /// <summary>Registers a channel on the game thread. Host handlers receive the peer ID supplied by Together.</summary>
        public static ModChannel RegisterChannel(string owner, string key,
            Func<uint, JToken, JToken> onHost = null, Action<JToken> onClient = null) =>
            RegisterChannel(owner, key, onHost, onClient, null, null);

        /// <summary>Registers a channel with an optional host policy for client-originated relays.</summary>
        public static ModChannel RegisterChannel(string owner, string key,
            Func<uint, JToken, JToken> onHost, Action<JToken> onClient,
            Func<ModRelayContext, JToken, bool> authorizeRelay, Action<uint, JToken> onRelayed)
        {
            string address = ModData.Address(owner, key);
            if (Channels.ContainsKey(address)) throw new InvalidOperationException($"Channel '{address}' is already registered.");
            var channel = new ModChannel(address, onHost, onClient, authorizeRelay, onRelayed);
            Channels.Add(address, channel);
            return channel;
        }

        /// <summary>Clients request the host's latest numbered snapshot after their world becomes ready.</summary>
        public static ModSnapshot RegisterSnapshot(string owner, string key, int version,
            Func<JToken> capture, Action<int, JToken> apply)
        {
            if (capture == null) throw new ArgumentNullException(nameof(capture));
            return AddSnapshot(owner, key, version, _ => capture(), apply, localized: false);
        }

        /// <summary>Captures a snapshot using the receiving peer and their requested language.</summary>
        public static ModSnapshot RegisterLocalizedSnapshot(string owner, string key, int version,
            Func<ModSnapshotContext, JToken> capture, Action<int, JToken> apply) =>
            AddSnapshot(owner, key, version, capture, apply, localized: true);

        private static ModSnapshot AddSnapshot(string owner, string key, int version,
            Func<ModSnapshotContext, JToken> capture, Action<int, JToken> apply, bool localized)
        {
            if (version < 1) throw new ArgumentOutOfRangeException(nameof(version));
            if (capture == null) throw new ArgumentNullException(nameof(capture));
            if (apply == null) throw new ArgumentNullException(nameof(apply));
            string address = ModData.Address(owner, key);
            if (Snapshots.ContainsKey(address)) throw new InvalidOperationException($"Snapshot '{address}' is already registered.");
            var snapshot = new ModSnapshot(address, version, capture, apply, localized);
            Snapshots.Add(address, snapshot);
            return snapshot;
        }

        internal static void Initialize()
        {
            if (TogetherMessages.SendToServer == null || TogetherMessages.SendToClient == null ||
                TogetherMessages.Broadcast == null || TogetherMessages.RegisterServer == null ||
                TogetherMessages.RegisterClient == null) return;
            var harmony = new Harmony("com.kanisuko.scavlib.modnetwork");
            try
            {
                harmony.Patch(AccessTools.DeclaredMethod(TogetherSession.Net, "ShutdownReset"),
                    postfix: new HarmonyMethod(typeof(ModNetwork), nameof(ResetSession)));
                TogetherMessages.RegisterServer(MessageRoute, (peer, packet) => DispatchHost(peer, packet, ReceiveHost));
                TogetherMessages.RegisterClient(MessageRoute, ReceiveClient);
                TogetherMessages.RegisterServer(SnapshotRoute, (peer, packet) => DispatchHost(peer, packet, ServeSnapshot));
                TogetherMessages.RegisterClient(SnapshotRoute, packet => ReadSnapshot(packet as JObject));
                TogetherMessages.RegisterClient(ReplyRoute, ReceiveReply);
                TogetherMessages.RegisterServer(RelayRoute, (peer, packet) => DispatchHost(peer, packet, ReceiveRelay));
                TogetherMessages.RegisterClient(RelayRoute, ReceiveRelayed);
                TogetherMessages.RegisterClient(ProgressRoute, ReceiveProgress);
                IsAvailable = true;
            }
            catch (Exception ex)
            {
                harmony.UnpatchSelf();
                ScavLibPlugin.Log.LogError($"[ScavLib] Mod multiplayer API unavailable: {ex}");
            }
        }

        internal static bool SendToHost(ModChannel channel, JToken data, bool reliable) =>
            IsClient && SendPacket(channel, data, packet => SendHostEnvelope(MessageRoute, packet, null, reliable));

        internal static bool SendToClient(ModChannel channel, uint peer, JToken data, bool reliable) =>
            IsHost && peer != 0 &&
            SendPacket(channel, data, packet => TogetherMessages.SendToClient(peer, MessageRoute, packet, reliable));

        internal static bool Broadcast(ModChannel channel, JToken data, bool reliable) =>
            IsHost && SendPacket(channel, data, packet => TogetherMessages.Broadcast(MessageRoute, packet, false, reliable));

        internal static bool Request(ModChannel channel, JToken data, Action<ModReply> complete, bool reliable)
        {
            if (complete == null) throw new ArgumentNullException(nameof(complete));
            return IsClient && SendPacket(channel, data, packet => SendRequest(MessageRoute, packet, complete, reliable));
        }

        internal static bool Publish(ModSnapshot snapshot, uint? peer = null)
        {
            if (!IsHost || !ReadyWorld()) return false;
            if (peer.HasValue && (peer.Value == ModPlayers.HostId || !TogetherSession.HasPlayer(peer.Value))) return false;
            if (snapshot.Localized && !peer.HasValue)
            {
                bool sent = false;
                foreach (uint target in TogetherSession.PlayerIds().Where(id => id != ModPlayers.HostId).ToArray())
                    sent |= Publish(snapshot, target);
                return sent;
            }
            uint destination = peer ?? ModPlayers.HostId;
            var packet = CaptureSnapshot(snapshot, destination, TogetherRoomSync.PeerLanguage(destination));
            return packet != null && Fits(packet) && (peer.HasValue ?
                TogetherMessages.SendToClient(peer.Value, SnapshotRoute, packet, true) :
                TogetherMessages.Broadcast(SnapshotRoute, packet, false, true));
        }

        private static bool SendPacket(ModChannel channel, JToken data, Func<JObject, bool> send)
        {
            try
            {
                var packet = new JObject { ["address"] = channel.Address, ["data"] = ModData.Encode(data) };
                return Fits(packet) && send(packet);
            }
            catch (Exception ex)
            {
                LogFailure(channel.Address, ex);
                return false;
            }
        }

        private static bool SendRequest(string route, JToken packet, Action<ModReply> complete, bool reliable)
        {
            if (Requests.Count >= PendingLimit) return false;
            long id = ++_requestSequence;
            Requests.Add(id, new Pending(complete));
            try
            {
                if (SendHostEnvelope(route, packet, id, reliable)) return true;
            }
            catch (Exception ex) { LogFailure(route, ex); }
            Requests.Remove(id);
            return false;
        }

        private static bool SendHostEnvelope(string route, JToken value, long? id, bool reliable)
        {
            var envelope = new JObject { ["value"] = value };
            if (id.HasValue) envelope["request"] = id.Value;
            return Fits(envelope) && TogetherMessages.SendToServer(route, envelope, reliable);
        }

        // Keep request lifetimes under SLA's control on both transports.
        private static JToken DispatchHost(uint peer, JToken packet, Func<uint, JToken, JToken> receive)
        {
            if (!IsHost || peer == 0 || !(packet is JObject envelope) || envelope["value"] == null || !Fits(packet)) return null;
            long id = 0;
            if (envelope["request"] != null && !ReadRequestId(envelope["request"], out id)) return null;
            var response = receive(peer, envelope["value"]) as JObject;
            if (id == 0) return null;
            response = response ?? new JObject { ["ok"] = false };
            response["request"] = id;
            if (!Fits(response)) response = new JObject { ["request"] = id, ["ok"] = false };
            TogetherMessages.SendToClient(peer, ReplyRoute, response, true);
            return null;
        }

        private static void ReceiveReply(JToken packet)
        {
            if (!IsClient || !(packet is JObject response) || !ReadRequestId(response["request"], out long id) ||
                response["ok"]?.Type != JTokenType.Boolean || !Fits(packet)) return;
            Finish(id, (bool)response["ok"] ? new ModReply(ModReplyStatus.Received, response["data"]) :
                new ModReply(ModReplyStatus.Rejected));
        }

        private static bool ReadRequestId(JToken value, out long id)
        {
            id = 0;
            return value?.Type == JTokenType.Integer && long.TryParse(value.ToString(), out id) && id > 0;
        }

        private static JToken ReceiveHost(uint peer, JToken packet)
        {
            if (!IsHost || peer == 0 || !TryChannel(packet, out var channel, out var value) || channel.OnHost == null)
                return new JObject { ["ok"] = false };
            try
            {
                var response = new JObject { ["ok"] = true, ["data"] = ModData.Encode(channel.OnHost(peer, value)) };
                if (Fits(response)) return response;
            }
            catch (Exception ex) { LogFailure(channel.Address, ex); }
            return new JObject { ["ok"] = false };
        }

        private static void ReceiveClient(JToken packet)
        {
            if (!IsClient || !TryChannel(packet, out var channel, out var value)) return;
            try { channel.OnClient?.Invoke(value); }
            catch (Exception ex) { LogFailure(channel.Address, ex); }
        }

        private static bool TryChannel(JToken packet, out ModChannel channel, out JToken value)
        {
            channel = null;
            value = null;
            if (!(packet is JObject fields) || fields["address"]?.Type != JTokenType.String ||
                !Channels.TryGetValue((string)fields["address"], out channel) || !Fits(packet)) return false;
            try { value = ModData.Decode(fields["data"]); }
            catch (JsonException) { return false; }
            return value != null;
        }

        private static JToken ServeSnapshot(uint peer, JToken request)
        {
            JToken address = request is JObject fields ? fields["address"] : request;
            if (!IsHost || !ReadyWorld() || address?.Type != JTokenType.String ||
                !Snapshots.TryGetValue((string)address, out var snapshot)) return new JObject { ["ok"] = false };
            string language = request is JObject row && row["language"]?.Type == JTokenType.String
                ? ModSnapshotContext.NormalizeLanguage((string)row["language"]) : TogetherRoomSync.PeerLanguage(peer);
            TogetherRoomSync.SetPeerLanguage(peer, language);
            var data = CaptureSnapshot(snapshot, peer, language);
            var packet = new JObject { ["ok"] = data != null, ["data"] = data };
            return Fits(packet) ? packet : new JObject { ["ok"] = false };
        }

        private static JObject CaptureSnapshot(ModSnapshot snapshot, uint peer, string language)
        {
            try
            {
                return new JObject
                {
                    ["address"] = snapshot.Address,
                    ["version"] = snapshot.Version,
                    ["sequence"] = ++snapshot.Sequence,
                    ["layer"] = WorldGeneration.world.biomeDepth,
                    ["value"] = ModData.Encode(snapshot.Capture(new ModSnapshotContext(peer, language)))
                };
            }
            catch (Exception ex)
            {
                LogFailure(snapshot.Address, ex);
                return null;
            }
        }

        private static bool ReadSnapshot(JObject packet, ModSnapshot expected = null)
        {
            if (!ReadyClientWorld() || packet?["address"]?.Type != JTokenType.String ||
                !Snapshots.TryGetValue((string)packet["address"], out var snapshot) ||
                (expected != null && expected != snapshot) || !Fits(packet) ||
                !TryReadInt(packet["layer"], out int layer) || layer != WorldGeneration.world.biomeDepth ||
                !TryReadInt(packet["version"], out int version) || version < 1 ||
                packet["sequence"]?.Type != JTokenType.Integer ||
                !long.TryParse(packet["sequence"].ToString(), out long sequence) || sequence <= snapshot.LastSequence) return false;
            try
            {
                JToken value = ModData.Decode(packet["value"]);
                if (value == null) return false;
                UpdateView();
                long view = _view;
                snapshot.Apply(version, value);
                if (_view != view) return false;
                snapshot.LastSequence = sequence;
                snapshot.AppliedView = view;
                return true;
            }
            catch (Exception ex) { LogFailure(snapshot.Address, ex); }
            return false;
        }

        internal static void Tick()
        {
            if (Requests.Count != 0)
                foreach (long id in Requests.Where(x => x.Value.Deadline <= Time.unscaledTime).Select(x => x.Key).ToArray())
                    Finish(id, new ModReply(ModReplyStatus.TimedOut));

            if (!ReadyClientWorld() || Snapshots.Count == 0) return;
            UpdateView();
            if (_pulling || Time.unscaledTime < _nextPull) return;
            _nextPull = Time.unscaledTime + 0.25f;
            var snapshot = Snapshots.Values.FirstOrDefault(entry => entry.AppliedView != _view && entry.NextTry <= Time.unscaledTime);
            if (snapshot == null) return;

            long view = _view;
            snapshot.NextTry = Time.unscaledTime + 2f;
            _pulling = true;
            if (!Refresh(snapshot, _ => { if (view == _view) _pulling = false; })) _pulling = false;
        }

        private static void UpdateView()
        {
            var world = WorldGeneration.world;
            if (world != _world || _depth != world.biomeDepth)
            {
                _world = world;
                _depth = world.biomeDepth;
                _view++;
                _pulling = false;
                _nextPull = 0;
                foreach (var entry in Snapshots.Values) entry.NextTry = 0;
            }
        }

        private static void ResetSession()
        {
            config.RoomSettings.Reset();
            TogetherRoomSync.Reset();
            _world = null;
            _view++;
            _pulling = false;
            _nextPull = 0;
            foreach (var snapshot in Snapshots.Values)
            {
                snapshot.Sequence = 0;
                snapshot.LastSequence = 0;
                snapshot.NextTry = 0;
            }
            foreach (long id in Requests.Keys.ToArray()) Finish(id, new ModReply(ModReplyStatus.Disconnected));
        }

        private static void Finish(long id, ModReply reply)
        {
            if (!Requests.TryGetValue(id, out var pending)) return;
            Requests.Remove(id);
            try { pending.Complete(reply); }
            catch (Exception ex) { LogFailure("request callback", ex); }
        }

        private static bool ReadyWorld() => WorldGeneration.world && WorldGeneration.world.worldExists &&
            !WorldGeneration.world.generatingWorld;

        private static bool ReadyClientWorld() => IsClient && ReadyWorld() && PlayerCamera.main && PlayerCamera.main.body;

        private static bool Fits(JToken packet) =>
            Encoding.UTF8.GetByteCount(packet.ToString(Formatting.None)) <= MaxMessageBytes;

        private static bool TryReadInt(JToken value, out int number)
        {
            number = 0;
            return value?.Type == JTokenType.Integer && int.TryParse(value.ToString(), out number);
        }

        internal static void LogFailure(string address, Exception ex) =>
            ScavLibPlugin.Log.LogWarning($"[ScavLib] Mod multiplayer '{address}': {ex}");

        private sealed class Pending
        {
            internal readonly Action<ModReply> Complete;
            internal readonly float Deadline = Time.unscaledTime + ReplyTimeout;

            internal Pending(Action<ModReply> complete) => Complete = complete;
        }
    }

    /// <summary>A registered mod channel. Clients send to the host, and the host sends to clients.</summary>
    public sealed partial class ModChannel
    {
        internal readonly string Address;
        internal readonly Func<uint, JToken, JToken> OnHost;
        internal readonly Action<JToken> OnClient;

        internal ModChannel(string address, Func<uint, JToken, JToken> onHost, Action<JToken> onClient,
            Func<ModRelayContext, JToken, bool> authorizeRelay, Action<uint, JToken> onRelayed)
        {
            Address = address;
            OnHost = onHost;
            OnClient = onClient;
            AuthorizeRelay = authorizeRelay;
            OnRelayed = onRelayed;
        }

        public bool SendToHost(JToken data, bool reliable = true) => ModNetwork.SendToHost(this, data, reliable);
        public bool SendToClient(uint peerId, JToken data, bool reliable = true) => ModNetwork.SendToClient(this, peerId, data, reliable);
        public bool Broadcast(JToken data, bool reliable = true) => ModNetwork.Broadcast(this, data, reliable);

        /// <summary>Accepted requests complete once with a reply, rejection, timeout or disconnect.</summary>
        public bool Request(JToken data, Action<ModReply> complete, bool reliable = true)
        {
            if (complete == null) throw new ArgumentNullException(nameof(complete));
            return ModNetwork.Request(this, data, reply =>
            {
                if (reply.Status == ModReplyStatus.Received)
                {
                    JToken value = null;
                    try { value = ModData.Decode(reply.Data); }
                    catch (JsonException) { }
                    reply = value == null ? new ModReply(ModReplyStatus.Rejected) : new ModReply(ModReplyStatus.Received, value);
                }
                complete(reply);
            }, reliable);
        }
    }

    /// <summary>A host-authoritative data snapshot. The host can publish new values while the room is open.</summary>
    public sealed partial class ModSnapshot
    {
        internal readonly string Address;
        internal readonly int Version;
        internal readonly Func<ModSnapshotContext, JToken> Capture;
        internal readonly Action<int, JToken> Apply;
        internal readonly bool Localized;
        internal long Sequence;
        internal long LastSequence;
        internal long AppliedView = -1;
        internal float NextTry;

        internal ModSnapshot(string address, int version, Func<ModSnapshotContext, JToken> capture, Action<int, JToken> apply, bool localized)
        {
            Address = address;
            Version = version;
            Capture = capture;
            Apply = apply;
            Localized = localized;
        }

        public bool Broadcast() => ModNetwork.Publish(this);
    }
}
