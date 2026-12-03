using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using ScavLib.compat.ccl;
using ScavLib.i18n;
using ScavLib.item.patches;
using ScavLib.network;
using UnityEngine;

namespace ScavLib.compat.casmp
{
    /// <summary>Negotiates SLA room data over the selected bridge without changing Together's introduction packets.</summary>
    internal sealed class TogetherRoomSync
    {
        private const string Owner = "com.kanisuko.scavlib";
        private const int WireVersion = 1;
        private const int PageLength = 8 * 1024;
        private const float CheckDeadline = 12f;
        private static TogetherRoomSync _instance;
        private readonly FieldInfo _playerTable, _localPlayer, _peerId;
        private readonly MethodInfo _chat;
        private readonly Action<GameObject, bool> _stripReplicaContainer;
        private readonly ModChannel _hello, _pull;
        private readonly Dictionary<uint, Peer> _peers = new Dictionary<uint, Peer>();
        private RoomModEntry[] _localMods;
        private string _package, _digest;
        private bool _packageFailed, _hosting, _connected, _waiting, _checked, _terminal, _unverified;
        private long _generation;
        private float _nextAttempt, _deadline, _nextPeerPoll;
        private Download _download;
        private RoomCompatibilityReport _clientNotice;

        internal static void Initialize()
        {
            if (!ModNetwork.IsAvailable) return;
            var harmony = new Harmony(Owner + ".together.room");
            try { _instance = new TogetherRoomSync(harmony, TogetherSession.Assembly); }
            catch (Exception ex)
            {
                harmony.UnpatchSelf();
                ScavLibPlugin.Log.LogError($"[ScavLib] Together room compatibility unavailable: {ex.GetBaseException().Message}");
            }
        }

        private TogetherRoomSync(Harmony harmony, Assembly together)
        {
            var players = together.GetType("Together.ScavPlayer", true);
            _playerTable = RequireField(players, "ClientIdToPlayerDict");
            _localPlayer = RequireField(players, "LocalPlayer");
            _peerId = RequireField(together.GetType("Together.knetid", true), "id");
            _chat = AccessTools.Method(together.GetType("Together.Chat"), "LogMessage",
                new[] { typeof(string), typeof(string), typeof(bool).MakeByRefType() });
            var spawn = AccessTools.DeclaredMethod(together.GetType("Together.SyncInfo", true), "InstantiateResource",
                new[] { typeof(string), typeof(Vector2).MakeByRefType() });
            harmony.Patch(spawn, prefix: new HarmonyMethod(typeof(TogetherRoomSync), nameof(SpawnRoomItem)) { priority = Priority.First });
            var containerFix = together.GetType("KrokV5Optimization.FixContainerBroke");
            var strip = containerFix == null ? null : AccessTools.DeclaredMethod(containerFix, "Strip",
                new[] { typeof(GameObject), typeof(bool) });
            if (strip != null) _stripReplicaContainer = TogetherSession.Bind<Action<GameObject, bool>>(strip);
            _hello = ModNetwork.RegisterChannel(Owner, "room-hello", onHost: ReceiveHello);
            _pull = ModNetwork.RegisterChannel(Owner, "room-content-page", onHost: ServePage);
        }

        private static FieldInfo RequireField(Type type, string field) => AccessTools.Field(type, field) ??
            throw new MissingFieldException(type.FullName, field);

        internal static void Tick() => _instance?.Update();

        internal static void Reset() => _instance?.Clear();

        internal static string PeerLanguage(uint id)
        {
            if (id == ModPlayers.HostId) return LocaleManager.GetGameLanguageCode();
            return _instance != null && _instance._peers.TryGetValue(id, out var peer) &&
                ReferenceEquals(peer.Player, TogetherSession.GetPlayer(id)) ? peer.Language : "EN";
        }

        internal static void SetPeerLanguage(uint id, string value)
        {
            if (_instance != null && _instance._peers.TryGetValue(id, out var peer) &&
                ReferenceEquals(peer.Player, TogetherSession.GetPlayer(id))) peer.Language = ModSnapshotContext.NormalizeLanguage(value);
        }

        internal static bool WaitingForRoomContent => _instance != null && ModNetwork.IsClient && !_instance._terminal &&
            (!_instance._connected || _instance._download != null || Time.unscaledTime < _instance._deadline);

        internal static bool WaitsForRoomItem(string id) => WaitingForRoomContent && !RoomContent.IsReady &&
            CclContentBackend.TryGetSharedItemSnapshot(id, out _, out _);

        internal static void StripReplicaContainer(GameObject instance)
        {
            if (instance != null && TogetherSession.IsRemoteClient) _instance?._stripReplicaContainer?.Invoke(instance, true);
        }

        private void Update()
        {
            if (ModNetwork.IsHost)
            {
                if (_connected) Clear();
                _hosting = true;
                if (Time.unscaledTime >= _nextPeerPoll)
                {
                    _nextPeerPoll = Time.unscaledTime + .25f;
                    CheckPeers();
                }
                return;
            }

            if (!ModNetwork.IsClient)
            {
                if (_connected || _hosting) Clear();
                return;
            }
            if (_hosting) Clear();
            if (!_connected)
            {
                _connected = true;
                _deadline = Time.unscaledTime + CheckDeadline;
                Report(new RoomCompatibilityReport(0, RoomPeerCheck.AwaitingPeer));
            }
            if (!_checked && !_unverified && Time.unscaledTime >= _deadline)
            {
                _unverified = true;
                Report(new RoomCompatibilityReport(0, RoomPeerCheck.Unavailable));
            }
            if (_clientNotice != null && WorldGeneration.world && WorldGeneration.world.worldExists &&
                !WorldGeneration.world.generatingWorld && PlayerCamera.main && PlayerCamera.main.body)
            {
                Announce(_clientNotice);
                _clientNotice = null;
            }

            if (_terminal || _waiting || Time.unscaledTime < _nextAttempt) return;
            if (_download != null)
            {
                if (_download.Sealed) ApplyDownload();
                else RequestPage();
            }
            else if (!TogetherMessages.AwaitingHostTransport) RequestHello();
        }

        private void CheckPeers()
        {
            var active = new HashSet<uint>();
            var local = _localPlayer.GetValue(null);
            if (!(_playerTable.GetValue(null) is IDictionary table)) return;
            foreach (DictionaryEntry entry in table)
            {
                if (entry.Value == null || ReferenceEquals(entry.Value, local)) continue;
                uint id = (ushort)_peerId.GetValue(entry.Key);
                if (id == 0) continue;
                active.Add(id);
                var peer = TrackPeer(id, entry.Value);
                if (!peer.Responded && !peer.Unavailable && Time.unscaledTime >= peer.Deadline)
                {
                    peer.Unavailable = true;
                    Report(new RoomCompatibilityReport(id, RoomPeerCheck.Unavailable));
                }
            }
            foreach (uint id in _peers.Keys.Where(id => !active.Contains(id)).ToArray())
            {
                _peers.Remove(id);
                RoomModCompatibility.Forget(id);
            }
        }

        private Peer TrackPeer(uint id, object player)
        {
            if (_peers.TryGetValue(id, out var existing) && ReferenceEquals(existing.Player, player)) return existing;
            var peer = new Peer(player, Time.unscaledTime + CheckDeadline);
            _peers[id] = peer;
            Report(new RoomCompatibilityReport(id, RoomPeerCheck.AwaitingPeer));
            return peer;
        }

        private object FindPeer(uint id)
        {
            if (!(_playerTable.GetValue(null) is IDictionary table)) return null;
            foreach (DictionaryEntry entry in table)
                if ((ushort)_peerId.GetValue(entry.Key) == id) return entry.Value;
            return null;
        }

        private JToken ReceiveHello(uint id, JToken payload)
        {
            if (!ReadHello(payload, out var remote) || FindPeer(id) is not object player) return new JObject();
            var local = _localMods ?? (_localMods = RoomModCompatibility.Capture());
            if (local.Length > RoomModCompatibility.ManifestLimit) return new JObject();
            var peer = TrackPeer(id, player);
            if (payload["language"]?.Type == JTokenType.String) peer.Language = ModSnapshotContext.NormalizeLanguage((string)payload["language"]);
            if (!peer.Responded)
            {
                peer.Responded = true;
                Report(RoomModCompatibility.Compare(id, local, remote));
            }
            if (_package == null && !_packageFailed && RoomContent.HasCatalog)
            {
                try
                {
                    _package = RoomContent.Capture();
                    _digest = Digest(_package);
                }
                catch (Exception ex)
                {
                    _packageFailed = true;
                    ModNetwork.LogFailure("build room package", ex);
                }
            }
            return new JObject
            {
                ["schema"] = WireVersion,
                ["mods"] = RoomModCompatibility.Write(local),
                ["size"] = _packageFailed ? 0 : _package?.Length ?? -1,
                ["digest"] = _digest
            };
        }

        private JToken ServePage(uint id, JToken payload)
        {
            if (_package == null || !_peers.TryGetValue(id, out var peer) || !peer.Responded ||
                !ReferenceEquals(peer.Player, FindPeer(id)) ||
                !(payload is JArray row) || row.Count != 2 || row[0].Type != JTokenType.String ||
                (string)row[0] != _digest || !ReadInt(row[1], out int page) || page < 0 || page > (_package.Length - 1) / PageLength)
                return JValue.CreateNull();
            int offset = page * PageLength;
            return new JValue(_package.Substring(offset, Math.Min(PageLength, _package.Length - offset)));
        }

        private void RequestHello()
        {
            var local = _localMods ?? (_localMods = RoomModCompatibility.Capture());
            if (local.Length > RoomModCompatibility.ManifestLimit)
            {
                _terminal = true;
                Report(new RoomCompatibilityReport(0, RoomPeerCheck.Unavailable));
                return;
            }
            var hello = new JObject
            {
                ["schema"] = WireVersion,
                ["mods"] = RoomModCompatibility.Write(local),
                ["language"] = LocaleManager.GetGameLanguageCode()
            };
            Request(_hello, hello, reply =>
            {
                if (reply.Status != ModReplyStatus.Received || !ReadHello(reply.Data, out var host)) return;
                if (!_checked)
                {
                    _checked = true;
                    Report(RoomModCompatibility.Compare(0, host, local));
                }
                if (!ReadInt(reply.Data["size"], out int size) || size < -1 || size > RoomContent.MaxPackageLength)
                {
                    FailContent("Invalid room content size.");
                    return;
                }
                if (size == -1) return;
                if (size == 0 || reply.Data["digest"]?.Type != JTokenType.String ||
                    ((string)reply.Data["digest"]).Length != 44)
                {
                    FailContent("The host could not provide its room content.");
                    return;
                }
                _download = new Download((string)reply.Data["digest"], size);
                _nextAttempt = 0;
                RoomContent.SetProgress(RoomContentStage.Downloading, total: size);
            });
        }

        private void RequestPage()
        {
            var current = _download;
            Request(_pull, new JArray(current.Digest, current.Text.Length / PageLength), reply =>
            {
                if (reply.Status != ModReplyStatus.Received)
                {
                    if (++current.Retries >= 3) FailContent("Room content download timed out.");
                    return;
                }
                int expected = Math.Min(PageLength, current.Size - current.Text.Length);
                if (reply.Data?.Type != JTokenType.String || ((string)reply.Data).Length != expected)
                {
                    FailContent("Received an incomplete room content page.");
                    return;
                }
                current.Text.Append((string)reply.Data);
                current.Retries = 0;
                _nextAttempt = 0;
                RoomContent.SetProgress(RoomContentStage.Downloading, current.Text.Length, current.Size);
            });
        }

        private void ApplyDownload()
        {
            if (!RoomContent.HasCatalog) return;
            long generation = _generation;
            string data = _download.Text.ToString();
            string digest = _download.Digest;
            try
            {
                RoomContent.SetProgress(RoomContentStage.Applying, data.Length, data.Length);
                if (generation != _generation) return;
                if (Digest(data) != digest) throw new InvalidDataException("The room content checksum differs.");
                RoomContent.Apply(data);
                if (generation != _generation) return;
                _terminal = true;
                _download = null;
                RoomContent.SetProgress(RoomContentStage.Ready, data.Length, data.Length);
                ScavLibPlugin.Log.LogInfo("[ScavLib] Together room content is ready.");
            }
            catch (Exception ex) { FailContent(ex.Message); }
        }

        private void Request(ModChannel channel, JToken data, Action<ModReply> receive)
        {
            long generation = _generation;
            _nextAttempt = Time.unscaledTime + 1f;
            _waiting = channel.Request(data, reply =>
            {
                if (generation != _generation || !ModNetwork.IsClient) return;
                _waiting = false;
                receive(reply);
            });
        }

        private void FailContent(string message)
        {
            var download = _download;
            _terminal = true;
            _download = null;
            RoomContent.SetProgress(RoomContentStage.Failed, download?.Text.Length ?? 0, download?.Size ?? 0, message);
            ScavLibPlugin.Log.LogWarning($"[ScavLib] Together room content: {message}");
            Chat("Room content could not be loaded. See the ScavLib log.");
        }

        private void Report(RoomCompatibilityReport report)
        {
            RoomModCompatibility.Set(report);
            if (report.PeerId == 0) _clientNotice = report;
            else Announce(report);
        }

        private void Announce(RoomCompatibilityReport report)
        {
            if (report.Status != RoomPeerCheck.Unavailable && report.Issues.Count == 0) return;
            if (report.PeerId == 0)
            {
                foreach (var issue in report.Issues.Where(issue => issue.Endpoint == "client").Take(4))
                {
                    if (issue.Kind == RoomModIssueKind.Missing) Chat($"Install required mod {issue.Guid} ({issue.Requirement}). You can continue playing.");
                    else if (issue.Kind == RoomModIssueKind.VersionMismatch)
                        Chat($"Required mod {issue.Guid} needs {issue.Requirement}. You have {issue.Installed}. You can continue playing.");
                }
            }
            Chat($"Together mod check for {(report.PeerId == 0 ? "host" : $"client {report.PeerId}")}: " +
                (report.Status == RoomPeerCheck.Unavailable ? "unable to verify." : $"{report.Issues.Count} difference(s).") +
                " Use /scavlib room for details.");
        }

        private void Chat(string message)
        {
            try { _chat?.Invoke(null, new object[] { "SLA", message, false }); }
            catch (Exception ex) { ModNetwork.LogFailure("room compatibility notice", ex); }
        }

        private void Clear()
        {
            _generation++;
            _hosting = _connected = _waiting = _checked = _terminal = _packageFailed = _unverified = false;
            _nextAttempt = _nextPeerPoll = 0;
            _localMods = null;
            _package = _digest = null;
            _download = null;
            _clientNotice = null;
            _peers.Clear();
            RoomModCompatibility.Clear();
            RoomContent.ClearRemote();
            RoomContent.SetProgress(RoomContentStage.Idle);
        }

        private static bool ReadHello(JToken value, out RoomModEntry[] entries)
        {
            entries = null;
            return value is JObject data && ReadInt(data["schema"], out int schema) && schema == WireVersion &&
                RoomModCompatibility.TryRead(data["mods"], out entries);
        }

        private static bool ReadInt(JToken value, out int number)
        {
            number = 0;
            return value?.Type == JTokenType.Integer && int.TryParse(value.ToString(), out number);
        }

        private static string Digest(string data)
        {
            using (var hash = SHA256.Create())
                return Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(data)));
        }

        private static bool SpawnRoomItem(string __0, ref Vector2 __1, ref GameObject __result)
        {
            if (RoomContent.TryGetItem(__0, out var item) && UtilsCreatePatch.TrySpawnAt(__0, item, __1, Quaternion.identity, out __result))
            {
                StripReplicaContainer(__result);
                return false;
            }

            // Together retries missing replicas. Wait for SLA's definition before creating the CCL fallback.
            return !WaitsForRoomItem(__0);
        }

        private sealed class Peer
        {
            internal Peer(object player, float deadline) { Player = player; Deadline = deadline; }
            internal readonly object Player;
            internal readonly float Deadline;
            internal string Language = "EN";
            internal bool Responded, Unavailable;
        }

        private sealed class Download
        {
            internal Download(string digest, int size)
            {
                Digest = digest;
                Size = size;
                Text = new StringBuilder(size);
            }
            internal readonly string Digest;
            internal readonly int Size;
            internal readonly StringBuilder Text;
            internal int Retries;
            internal bool Sealed => Text.Length == Size;
        }
    }
}
