using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using ScavLib.assets;
using ScavLib.world;
using UnityEngine;

namespace ScavLib.compat.casmp
{
    /// <summary>Synchronizes SLA placeables in a Together session.</summary>
    internal static class TogetherPlaceables
    {
        private const string Channel = "scavlib.placeables.world.v2";
        private const string ToggleChannel = "scavlib.placeables.toggle.v1";
        private const string HitChannel = "scavlib.placeables.hit.v1";
        private static Func<string, object, Action<JToken>, bool, bool> _request;
        private static Func<string, object, bool, bool> _send;
        private static Action<GameObject> _keepSimulating;
        private static Action<GameObject> _registerNative;
        private static MethodInfo _findNative, _findNativeById;
        private static PropertyInfo _nativeId;
        private static FieldInfo _idValue, _nativeObject;
        private static ConstructorInfo _makeNativeId;
        private static readonly HashSet<Body> HeatedPlayers = new HashSet<Body>();
        private static float _nextHealthSync;
        private static float _nextRequest;
        private static bool _waiting;
        private static int _attemptsWithoutReply;
        private static long _requestId;
        private static long _revision = -1;

        internal static void Initialize()
        {
            if (!TogetherSession.IsAvailable) return;
            var harmony = new Harmony("com.kanisuko.scavlib.together.placeables");
            try
            {
                var assembly = TogetherSession.Assembly;
                harmony.Patch(AccessTools.DeclaredMethod(TogetherSession.Net, "ShutdownReset"),
                    postfix: new HarmonyMethod(typeof(TogetherPlaceables), nameof(ResetWorldTransport)));
                var registry = assembly.GetType("Together.NetObjectRegistry", true);
                var registerNative = AccessTools.DeclaredMethod(registry, "SafeNewGO", new[] { typeof(GameObject) });
                if (registerNative != null) _registerNative = TogetherSession.Bind<Action<GameObject>>(registerNative);
                var info = assembly.GetType("Together.SyncInfo");
                var networkId = assembly.GetType("Together.knetid");
                if (info != null && networkId != null)
                {
                    _findNative = AccessTools.DeclaredMethod(registry, "GetSyncInfo", new[] { typeof(Component) });
                    _findNativeById = AccessTools.DeclaredMethod(registry, "TryGetSyncInfoLive", new[] { networkId, info.MakeByRefType() });
                    _nativeId = AccessTools.Property(info, "syncId");
                    _idValue = AccessTools.Field(networkId, "id");
                    _nativeObject = AccessTools.Field(info, "go");
                    _makeNativeId = AccessTools.Constructor(networkId, new[] { typeof(ushort) });
                }
                harmony.Patch(AccessTools.DeclaredMethod(registry, "ObjectShouldNotBeSynced"),
                    prefix: new HarmonyMethod(typeof(TogetherPlaceables), nameof(ExcludePlaceableProxy)));
                var traps = assembly.GetType("Together.ScavTraps");
                var nativeImpact = traps == null ? null :
                    AccessTools.DeclaredMethod(traps, "DamagingCrate_OnCollisionEnter2D_StolenWithFirstCheck");
                if (nativeImpact != null)
                    harmony.Patch(nativeImpact, prefix: new HarmonyMethod(typeof(TogetherPlaceables), nameof(UseAuthoritativePlaceableImpact)));
                var sleep = assembly.GetType("Together.ChunkSleep");
                var ignore = sleep == null ? null : AccessTools.DeclaredMethod(sleep, "Ignore", new[] { typeof(GameObject) });
                if (ignore != null) _keepSimulating = TogetherSession.Bind<Action<GameObject>>(ignore);
                if (TogetherMessages.Request == null) return;
                TogetherMessages.RegisterRequest(Channel, HandleRequest);
                _request = TogetherMessages.Request;
                TogetherTiles.Initialize(_request, TogetherMessages.RegisterRequest);
                InitializeToggleTransport();
                TogetherMessages.RegisterClient(HitChannel, HandleHit);
            }
            catch (Exception ex)
            {
                harmony.UnpatchSelf();
                ScavLibPlugin.Log.LogError($"[ScavLib] Together placeable support could not start: {ex.GetBaseException().Message}");
            }
        }

        private static bool UseAuthoritativePlaceableImpact(object __0, ref bool __result)
        {
            if (!(__0 is DamagingCrate crate) || !crate.TryGetComponent<PlacedWorldObject>(out var building) ||
                building.Definition?.Building?.ImpactDamage != true) return true;
            // SLA sends the resulting health and spent state from the host.
            __result = TogetherSession.IsRemoteClient;
            return false;
        }

        private static void InitializeToggleTransport()
        {
            try
            {
                TogetherMessages.RegisterServer(ToggleChannel, HandleToggle);
                _send = TogetherMessages.SendToServer;
            }
            catch (Exception ex)
            {
                ScavLibPlugin.Log.LogError($"[ScavLib] Together placeable interaction could not start: {ex.GetBaseException().Message}");
            }
        }

        internal static bool SendInteraction(string id, int count) => _send != null && TogetherSession.IsRemoteClient && TogetherSession.IsConnected &&
            _send(ToggleChannel, new JObject { ["id"] = id, ["count"] = count }, true);

        internal static void KeepSimulating(GameObject building)
        {
            if (TogetherSession.IsRunning) _keepSimulating?.Invoke(building);
        }

        internal static void RegisterNativeBuilding(GameObject building)
        {
            if (TogetherSession.IsRunning && !TogetherSession.IsRemoteClient) _registerNative?.Invoke(building);
        }

        internal static ushort? NativeBuildingId(BuildingEntity building)
        {
            var info = _findNative?.Invoke(null, new object[] { building });
            var id = info == null ? null : _nativeId?.GetValue(info);
            return id == null ? null : (ushort?)_idValue?.GetValue(id);
        }

        internal static BuildingEntity FindNativeBuilding(ushort id)
        {
            if (_findNativeById == null || _makeNativeId == null) return null;
            var args = new[] { _makeNativeId.Invoke(new object[] { id }), null };
            return _findNativeById.Invoke(null, args) is true && _nativeObject?.GetValue(args[1]) is GameObject go && go
                ? go.GetComponent<BuildingEntity>() : null;
        }

        internal static void QueueTemperatureSync(Body player)
        {
            if (TogetherSession.CanQueueHealth) HeatedPlayers.Add(player);
        }

        private static void SyncTemperatures()
        {
            if (HeatedPlayers.Count == 0 || Time.unscaledTime < _nextHealthSync) return;
            _nextHealthSync = Time.unscaledTime + 0.3f;
            // Coalesce multiple heaters that warmed the same player before Together sends its health packet.
            foreach (var player in HeatedPlayers) TogetherSession.QueueHealth(player);
            HeatedPlayers.Clear();
        }

        internal static void BroadcastHit(string definitionId, Vector2 position)
        {
            if (!TogetherSession.IsRunning || TogetherSession.IsRemoteClient) return;
            TogetherMessages.Broadcast?.Invoke(HitChannel, new JObject
            {
                ["definition"] = definitionId, ["depth"] = PlaceableRuntime.Depth, ["x"] = position.x, ["y"] = position.y
            }, false, true);
        }

        private static void HandleHit(JToken message)
        {
            if (!TogetherSession.IsRemoteClient || !PlaceableRuntime.IsReady || !(message is JObject hit) ||
                hit["depth"]?.Type != JTokenType.Integer || (long)hit["depth"] != PlaceableRuntime.Depth ||
                hit["definition"]?.Type != JTokenType.String ||
                !PlaceableRuntime.TryGetDefinition((string)hit["definition"], out var definition) ||
                !IsCoordinate(hit["x"]) || !IsCoordinate(hit["y"])) return;
            var clip = definition.Building?.HitSound;
            if (clip != null) WorldAudio.PlayLocal(clip, new Vector2((float)hit["x"], (float)hit["y"]));
        }

        private static bool IsCoordinate(JToken value) => value != null &&
            (value.Type == JTokenType.Float || value.Type == JTokenType.Integer) && PlaceableRuntime.IsFinite((float)value);

        private static bool ExcludePlaceableProxy(GameObject __0, ref bool __result)
        {
            if (__0 == null || !__0.TryGetComponent<PlacedWorldObject>(out _)) return true;
            __result = true;
            return false;
        }

        private static JToken HandleToggle(uint sender, JToken request)
        {
            if (!TogetherSession.IsRunning || TogetherSession.IsRemoteClient || !PlaceableRuntime.IsReady || !(request is JObject packet) ||
                packet["id"]?.Type != JTokenType.String || !Guid.TryParseExact((string)packet["id"], "N", out _) ||
                packet["count"]?.Type != JTokenType.Integer || !int.TryParse((string)packet["count"], out int count) || count < 0)
                return new JValue(false);
            var player = TogetherSession.GetRemoteBody(sender);
            return new JValue(player != null && PlaceableRuntime.TryUseOnAuthority((string)packet["id"], count, player));
        }

        private static JToken HandleRequest(JToken request)
        {
            if (!TogetherSession.IsRunning || TogetherSession.IsRemoteClient || !PlaceableRuntime.IsReady) return new JObject();
            return long.TryParse((string)request, out long seen) && seen == PlaceableRuntime.Revision
                ? new JObject() : PlaceableRuntime.Capture();
        }

        internal static void Tick()
        {
            if (TogetherSession.IsRunning && !TogetherSession.IsRemoteClient) SyncTemperatures();
            if (_request == null || !TogetherSession.IsRemoteClient || !TogetherSession.IsConnected || !PlaceableRuntime.IsReady ||
                Time.unscaledTime < _nextRequest || _attemptsWithoutReply >= 3) return;

            long requestId = ++_requestId;
            _nextRequest = Time.unscaledTime + 4f;
            _waiting = true;
            _attemptsWithoutReply++;
            if (!_request(Channel, _revision.ToString(System.Globalization.CultureInfo.InvariantCulture), response =>
            {
                if (requestId != _requestId) return;
                _waiting = false;
                _attemptsWithoutReply = 0;
                _nextRequest = Time.unscaledTime + 0.6f;
                _revision = PlaceableRuntime.ApplyReplica(response, _revision);
            }, true) && _waiting)
            {
                _attemptsWithoutReply--;
                _waiting = false;
                _nextRequest = Time.unscaledTime + 1f;
            }
        }

        private static void ResetWorldTransport()
        {
            ResetReplica();
            TogetherTiles.Reset();
        }

        internal static void ResetReplica()
        {
            HeatedPlayers.Clear();
            _nextHealthSync = 0f;
            _requestId++;
            _revision = -1;
            _attemptsWithoutReply = 0;
            _waiting = false;
            _nextRequest = 0f;
        }
    }
}
