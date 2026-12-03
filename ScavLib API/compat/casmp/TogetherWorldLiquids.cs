using System;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using ScavLib.network;
using ScavLib.world;
using UnityEngine;

namespace ScavLib.compat.casmp
{
    /// <summary>Transfers the host's sparse liquid state and authorizes local drinking on the owning peer.</summary>
    internal static class TogetherWorldLiquids
    {
        private static ModChannel _channel;
        private static long _epoch = -1, _cursor, _view;
        private static bool _waiting, _drinking;
        private static float _nextRequest;

        internal static void Initialize()
        {
            if (!ModNetwork.IsAvailable || !WorldLiquidRuntime.Available) return;
            _channel = ModNetwork.RegisterChannel("com.kanisuko.scavlib", "world-liquids", Receive);
            var harmony = new Harmony("com.kanisuko.scavlib.together.fluid-grid");
            try
            {
                var chunks = TogetherSession.Assembly.GetType("Together.WorldChunkSync", throwOnError: true);
                var pack = AccessTools.DeclaredMethod(chunks, "_Server_PackFluidChunk");
                var receive = AccessTools.DeclaredMethod(chunks, "ClientReceiver_WorldFluidTilemapChunk");
                if (pack == null || receive == null) throw new MissingMethodException(chunks.FullName, "fluid chunk transport");
                harmony.Patch(pack,
                    prefix: new HarmonyMethod(AccessTools.DeclaredMethod(typeof(NativeFluidRuntime), nameof(NativeFluidRuntime.HideMirrors))) { priority = Priority.First },
                    finalizer: new HarmonyMethod(AccessTools.DeclaredMethod(typeof(NativeFluidRuntime), nameof(NativeFluidRuntime.ShowMirrors))) { priority = Priority.Last });
                harmony.Patch(receive, postfix: new HarmonyMethod(AccessTools.DeclaredMethod(typeof(NativeFluidRuntime), nameof(NativeFluidRuntime.RestoreMirrors))));
                NativeFluidRuntime.NetworkMirrorReady = true;
            }
            catch (Exception ex)
            {
                harmony.UnpatchSelf();
                ScavLibPlugin.Log.LogWarning($"[ScavLib] Together fluid grid adapter could not start: {ex.GetBaseException().Message}");
            }
        }

        internal static void Tick()
        {
            if (_channel == null || !ModNetwork.IsClient || !WorldLiquidRuntime.HasDefinitions ||
                _waiting || Time.unscaledTime < _nextRequest) return;
            long view = _view;
            var query = new JArray("page", WorldLiquidRuntime.Depth, _epoch, _cursor);
            _waiting = true;
            _nextRequest = Time.unscaledTime + 1f;
            if (!_channel.Request(query, reply =>
            {
                if (view != _view) return;
                _waiting = false;
                if (reply.Status != ModReplyStatus.Received) return;
                bool changed = WorldLiquidRuntime.ApplyPage(reply.Data, ref _epoch, ref _cursor);
                _nextRequest = Time.unscaledTime + (changed ? .05f : .45f);
            })) _waiting = false;
        }

        internal static void Reset()
        {
            _view++;
            _epoch = -1;
            _cursor = 0;
            _nextRequest = 0f;
            _waiting = _drinking = false;
        }

        internal static void RequestDrink(Vector2Int position, Body body)
        {
            if (_channel == null || _drinking || !ModNetwork.IsClient) return;
            long view = _view;
            _drinking = true;
            var query = new JArray("drink", WorldLiquidRuntime.Depth, position.x, position.y);
            if (!_channel.Request(query, reply =>
            {
                if (view != _view) return;
                _drinking = false;
                if (body != PlayerCamera.main?.body || reply.Status != ModReplyStatus.Received ||
                    !(reply.Data is JArray result) || result.Count != 2 || result[0].Type != JTokenType.String ||
                    !WorldLiquidRuntime.TryGetDefinition((string)result[0], out var definition) ||
                    (result[1].Type != JTokenType.Float && result[1].Type != JTokenType.Integer)) return;
                float amount = (float)result[1];
                if (amount <= Mathf.Min(200f, definition.Capacity)) WorldLiquidRuntime.ApplyDrink(definition, amount, body);
            })) _drinking = false;
        }

        private static JToken Receive(uint peer, JToken value)
        {
            if (!WorldLiquidRuntime.Ready || !(value is JArray request) || request.Count != 4 ||
                request[0].Type != JTokenType.String || !WorldLiquidRuntime.Integer(request[1], out long depth) ||
                depth != WorldLiquidRuntime.Depth) return null;
            switch ((string)request[0])
            {
                case "page":
                    if (WorldLiquidRuntime.Integer(request[2], out long epoch) &&
                        WorldLiquidRuntime.Integer(request[3], out long cursor) && cursor >= 0)
                        return WorldLiquidRuntime.CapturePage(epoch, cursor);
                    return null;
                case "drink":
                    if (!WorldLiquidRuntime.TryPosition(request, 2, out var position)) return null;
                    float amount = WorldLiquidRuntime.DrawRemoteDrink(position, TogetherSession.GetRemoteBody(peer), out string id);
                    return amount > 0f ? new JArray(id, amount) : null;
                default:
                    return null;
            }
        }
    }
}
