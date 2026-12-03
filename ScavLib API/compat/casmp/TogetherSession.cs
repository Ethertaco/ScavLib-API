using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Bootstrap;
using HarmonyLib;
using UnityEngine;

namespace ScavLib.compat.casmp
{
    /// <summary>Identifies the active Casualties Together session independently of the content backend.</summary>
    internal static class TogetherSession
    {
        internal const string PluginGuid = "CasualtiesMP";
        internal static Assembly Assembly { get; private set; }
        internal static Type Net { get; private set; }
        internal static bool IsLoaded => Chainloader.PluginInfos.ContainsKey(PluginGuid);
        internal static bool IsAvailable => Net != null;
        internal static bool IsRunning => _running?.Invoke() == true;
        internal static bool IsRemoteClient => IsRunning && _client();
        internal static bool IsConnected => _connected?.Invoke() == true;
        private static Func<bool> _running;
        private static Func<bool> _client;
        private static Func<bool> _connected;
        private static FieldInfo _livingPlayers;
        private static FieldInfo _body;
        private static FieldInfo _clientPlayers;
        private static FieldInfo _localPlayer;
        private static FieldInfo _peerId;
        private static ConstructorInfo _makePeer;
        private static Type _netBody;
        private static MethodInfo _queueHealth;

        internal static void Initialize()
        {
            if (!Chainloader.PluginInfos.TryGetValue(PluginGuid, out var plugin) || plugin.Instance == null) return;
            try
            {
                var assembly = plugin.Instance.GetType().Assembly;
                var net = assembly.GetType("Together.Net", throwOnError: true);
                var running = Bind<Func<bool>>(AccessTools.PropertyGetter(net, "IsRunning"));
                var client = Bind<Func<bool>>(AccessTools.PropertyGetter(net, "IsClient"));
                var connected = Bind<Func<bool>>(AccessTools.PropertyGetter(net, "IsConnected"));
                _running = running;
                _client = client;
                _connected = connected;
                Assembly = assembly;
                Net = net;
                var player = assembly.GetType("Together.ScavPlayer");
                _livingPlayers = player?.GetField("AllLivingPlayers");
                _body = player?.GetField("body");
                _clientPlayers = player == null ? null : AccessTools.Field(player, "ClientIdToPlayerDict");
                _localPlayer = player == null ? null : AccessTools.Field(player, "LocalPlayer");
                var peer = assembly.GetType("Together.knetid");
                _makePeer = peer == null ? null : AccessTools.Constructor(peer, new[] { typeof(ushort) });
                _peerId = peer == null ? null : AccessTools.Field(peer, "id");
                _netBody = assembly.GetType("Together.NetBody");
                var medical = assembly.GetType("Together.MedicalSync");
                if (_netBody != null && medical != null)
                    _queueHealth = AccessTools.DeclaredMethod(medical, "Server_QueueSendCharacterHealth", new[] { _netBody, typeof(bool) });
            }
            catch (Exception ex)
            {
                ScavLibPlugin.Log.LogError($"[ScavLib] Together session detection is unavailable: {ex.GetBaseException().Message}");
            }
        }

        internal static Body GetRemoteBody(uint sender)
        {
            var peer = sender == 0 ? null : GetPlayer(sender);
            return peer != null && !ReferenceEquals(peer, _localPlayer?.GetValue(null)) ? (Body)_body?.GetValue(peer) : null;
        }

        internal static object GetPlayer(uint id) => id <= ushort.MaxValue && _makePeer != null &&
            _clientPlayers?.GetValue(null) is IDictionary players ? players[_makePeer.Invoke(new object[] { (ushort)id })] : null;

        internal static Body GetPlayerBody(uint id)
        {
            var player = GetPlayer(id);
            return player == null ? null : (Body)_body?.GetValue(player);
        }

        internal static bool HasPlayer(uint id) => GetPlayer(id) != null;

        internal static uint? LocalPlayerId()
        {
            var local = _localPlayer?.GetValue(null);
            if (local != null && _peerId != null && _clientPlayers?.GetValue(null) is IDictionary players)
                foreach (DictionaryEntry entry in players)
                    if (ReferenceEquals(entry.Value, local)) return (ushort)_peerId.GetValue(entry.Key);
            return null;
        }

        internal static IEnumerable<uint> PlayerIds()
        {
            if (_peerId != null && _clientPlayers?.GetValue(null) is IDictionary players)
                foreach (object key in players.Keys) yield return (ushort)_peerId.GetValue(key);
        }

        internal static bool CanQueueHealth => _queueHealth != null && IsRunning && !IsRemoteClient;

        internal static void QueueHealth(Body body)
        {
            if (!CanQueueHealth || !body || !(body.GetComponent(_netBody) is Component networkBody) || !networkBody) return;
            _queueHealth.Invoke(null, new object[] { networkBody, true });
        }

        internal static IEnumerable<Body> LivingBodies()
        {
            if (IsRunning && _body != null && _livingPlayers?.GetValue(null) is IEnumerable players)
            {
                foreach (var player in players)
                    if (player != null && _body.GetValue(player) is Body body && body != null) yield return body;
                yield break;
            }
            var local = PlayerCamera.main?.body;
            if (local != null) yield return local;
        }

        internal static T Bind<T>(MethodInfo method) where T : Delegate =>
            (T)(method ?? throw new MissingMethodException("A Together integration member is unavailable.")).CreateDelegate(typeof(T));
    }
}
