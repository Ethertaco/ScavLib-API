using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using ScavLib.status;
using UnityEngine;

namespace ScavLib.compat.casmp
{
    /// <summary>Replicates authoritative statuses and stat contributions to the player who owns the body.</summary>
    internal sealed class TogetherStatusSync
    {
        private const string Channel = "scavlib.body.status.v1";
        private static TogetherStatusSync _instance;

        private readonly Func<uint, string, object, bool, bool> _send;
        private readonly FieldInfo _players;
        private readonly FieldInfo _localPlayer;
        private readonly FieldInfo _body;
        private readonly FieldInfo _idValue;
        private readonly Type _netBodyType;
        private readonly PropertyInfo _syncBody;
        private readonly PropertyInfo _netId;
        private readonly FieldInfo _rules;
        private readonly FieldInfo _savePlayerState;
        private readonly HashSet<uint> _published = new HashSet<uint>();
        private ConditionalWeakTable<Dictionary<string, string>, JObject> _reconnects =
            new ConditionalWeakTable<Dictionary<string, string>, JObject>();
        private Body _replicaBody;
        private float _nextUpdate;
        private long _sequence;
        private long _receivedSequence;

        internal static void Initialize()
        {
            if (TogetherMessages.Request == null) return;

            var harmony = new Harmony("com.kanisuko.scavlib.ccl.together.status");
            try
            {
                var assembly = TogetherSession.Assembly;
                _instance = new TogetherStatusSync(harmony, assembly, TogetherSession.Net);
                ScavLibPlugin.Log.LogInfo("[ScavLib] Together custom status synchronization enabled.");
            }
            catch (Exception ex)
            {
                harmony.UnpatchSelf();
                ScavLibPlugin.Log.LogError($"[ScavLib] Together status synchronization could not start: {ex.GetBaseException().Message}");
            }
        }

        private TogetherStatusSync(Harmony harmony, Assembly together, Type net)
        {
            var player = together.GetType("Together.ScavPlayer", throwOnError: true);
            _players = RequireField(player, "ClientIdToPlayerDict");
            _localPlayer = RequireField(player, "LocalPlayer");
            _body = RequireField(player, "body");
            _idValue = RequireField(together.GetType("Together.knetid", throwOnError: true), "id");
            _netBodyType = together.GetType("Together.NetBody", throwOnError: true);
            _syncBody = AccessTools.Property(_netBodyType, "syncBody") ?? throw new MissingMemberException(_netBodyType.FullName, "syncBody");
            _netId = AccessTools.Property(_netBodyType, "netId") ?? throw new MissingMemberException(_netBodyType.FullName, "netId");
            _rules = RequireField(together.GetType("Together.Multiplayer", throwOnError: true), "rules");
            _savePlayerState = RequireField(_rules.FieldType, "SavePlayerState");

            _send = TogetherMessages.SendToClient;

            var savedState = together.GetType("Together.PlayerSavedState", throwOnError: true);
            harmony.Patch(AccessTools.Constructor(savedState, new[] { typeof(Body) }), postfix: Patch(nameof(CaptureOnDisconnect)));
            harmony.Patch(RequireMethod(savedState, "Apply", typeof(Body)), postfix: Patch(nameof(RestoreOnReconnect)));
            harmony.Patch(RequireMethod(net, "ShutdownReset"), postfix: Patch(nameof(ResetSession)));
            TogetherMessages.RegisterClient(Channel, Receive);
        }

        internal static void Tick()
        {
            if (_instance != null && TogetherSession.IsRunning && !TogetherSession.IsRemoteClient) _instance.Publish();
        }

        private void Publish()
        {
            if (Time.unscaledTime < _nextUpdate) return;
            _nextUpdate = Time.unscaledTime + 1f;

            var players = (IDictionary)_players.GetValue(null);
            var local = _localPlayer.GetValue(null);
            var current = new HashSet<uint>();
            var notices = MoodleNotices.CaptureRoom();
            foreach (DictionaryEntry entry in players)
            {
                if (ReferenceEquals(entry.Value, local)) continue;
                uint peerId = (ushort)_idValue.GetValue(entry.Key);
                var body = (Body)_body.GetValue(entry.Value);
                int? bodyId = GetBodyId(body);
                if (!bodyId.HasValue) continue;
                JObject statuses = StatusRuntime.CaptureNetwork(body);
                bool hasUpdates = statuses.HasValues || notices.HasValues;
                if (!hasUpdates && !_published.Contains(peerId)) continue;

                if (!_send(peerId, Channel, new JObject
                {
                    ["body"] = bodyId.Value,
                    ["sequence"] = ++_sequence,
                    ["statuses"] = statuses,
                    ["notices"] = notices
                }, true) || hasUpdates)
                    current.Add(peerId);
            }
            _published.Clear();
            _published.UnionWith(current);
        }

        private void Receive(JToken payload)
        {
            if (!TogetherSession.IsRemoteClient || !(payload is JObject packet) || !(packet["statuses"] is JObject statuses) ||
                !long.TryParse((string)packet["sequence"], out long sequence) || sequence <= _receivedSequence ||
                !int.TryParse((string)packet["body"], out int bodyId))
                return;

            var local = _localPlayer.GetValue(null);
            var body = local == null ? null : (Body)_body.GetValue(local);
            if (GetBodyId(body) != bodyId) return;
            if (!ReferenceEquals(_replicaBody, body))
            {
                StatusRuntime.Clear(_replicaBody);
                MoodleNotices.ApplyRoom(_replicaBody, null);
            }
            _replicaBody = body;
            _receivedSequence = sequence;
            StatusRuntime.RestoreNetwork(body, statuses);
            MoodleNotices.ApplyRoom(body, packet["notices"] as JArray);
        }

        private int? GetBodyId(Body body)
        {
            if (body == null) return null;
            var networkBody = body.GetComponent(_netBodyType);
            if (networkBody == null || _syncBody.GetValue(networkBody) == null) return null;
            return (ushort)_idValue.GetValue(_netId.GetValue(networkBody));
        }

        // Together copies this struct and keeps its current MindMemory object with the disconnect snapshot.
        private static void CaptureOnDisconnect(Body body, Dictionary<string, string> ___MindMemory)
        {
            var sync = _instance;
            if (sync != null && ___MindMemory != null && (bool)sync._savePlayerState.GetValue(sync._rules.GetValue(null)))
            {
                sync._reconnects.Add(___MindMemory, StatusRuntime.CaptureReconnect(body));
                save.ModSave.RememberReconnect(body, ___MindMemory);
            }
        }

        private static void RestoreOnReconnect(Body body, Dictionary<string, string> ___MindMemory)
        {
            var sync = _instance;
            if (sync != null && ___MindMemory != null && (bool)sync._savePlayerState.GetValue(sync._rules.GetValue(null)))
            {
                if (sync._reconnects.TryGetValue(___MindMemory, out var snapshot))
                    StatusRuntime.RestoreReconnect(body, snapshot);
                save.ModSave.RestoreReconnect(body, ___MindMemory);
            }
        }

        private static void ResetSession()
        {
            var sync = _instance;
            if (sync == null) return;
            sync._published.Clear();
            sync._reconnects = new ConditionalWeakTable<Dictionary<string, string>, JObject>();
            sync._nextUpdate = 0f;
            sync._sequence = 0;
            sync._receivedSequence = 0;
            StatusRuntime.Clear(sync._replicaBody);
            MoodleNotices.ApplyRoom(sync._replicaBody, null);
            sync._replicaBody = null;
            save.ModSave.ResetReconnects();
        }

        private static FieldInfo RequireField(Type type, string name) =>
            AccessTools.Field(type, name) ?? throw new MissingFieldException(type.FullName, name);

        private static MethodInfo RequireMethod(Type type, string name, params Type[] args) =>
            AccessTools.DeclaredMethod(type, name, args) ?? throw new MissingMethodException(type.FullName, name);

        private static HarmonyMethod Patch(string name) => new HarmonyMethod(typeof(TogetherStatusSync), name);
    }
}
