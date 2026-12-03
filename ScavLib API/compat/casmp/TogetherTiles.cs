using System;
using Newtonsoft.Json.Linq;
using ScavLib.world;
using UnityEngine;

namespace ScavLib.compat.casmp
{
    /// <summary>Transfers terrain and structure state in bounded pages over the session's message transport.</summary>
    internal static class TogetherTiles
    {
        private const string Channel = "scavlib.tiles.v1";
        private static Func<string, object, Action<JToken>, bool, bool> _request;
        private static float _next;
        private static long _revision;
        private static int _structureCursor;
        private static bool _legacyHost;
        private static long _requestId;
        private static int _misses;

        internal static void Initialize(Func<string, object, Action<JToken>, bool, bool> request,
            Action<string, Func<JToken, JToken>> register)
        {
            register(Channel, ReadPage);
            _request = request;
        }

        private static JToken ReadPage(JToken request)
        {
            if (request?.Type == JTokenType.Integer && long.TryParse(request.ToString(), out long legacy)) return TileRuntime.CapturePage(legacy);
            if (!(request is JObject body) || body["terrain"]?.Type != JTokenType.Integer ||
                body["structures"]?.Type != JTokenType.Integer || !long.TryParse(body["terrain"].ToString(), out long terrain) ||
                !int.TryParse(body["structures"].ToString(), out int structures)) return new JObject();
            return new JObject
            {
                ["terrain"] = TileRuntime.CapturePage(terrain),
                ["structures"] = StructureRuntime.CapturePage(structures)
            };
        }

        internal static void Tick()
        {
            if (_request == null || !TogetherSession.IsRemoteClient || !TogetherSession.IsConnected ||
                !TileRuntime.Ready || Time.unscaledTime < _next || _misses >= 3) return;
            var token = ++_requestId;
            _next = Time.unscaledTime + 4f;
            _misses++;
            object request = _legacyHost ? (object)_revision : new JObject { ["terrain"] = _revision, ["structures"] = _structureCursor };
            if (_request(Channel, request, value =>
            {
                if (token != _requestId) return;
                _misses = 0;
                long previous = _revision;
                int previousCursor = _structureCursor;
                if (value is JObject result)
                {
                    if (!result.HasValues) _legacyHost = true;
                    _revision = TileRuntime.ApplyPage(result["terrain"] ?? result, _revision);
                    _structureCursor = StructureRuntime.ApplyPage(result["structures"], _structureCursor);
                }
                _next = Time.unscaledTime + (_revision == previous && _structureCursor == previousCursor ? .65f : .15f);
            }, true)) return;
            _misses--;
            _next = Time.unscaledTime + 1f;
        }

        internal static void Reset()
        {
            _requestId++;
            _revision = 0;
            _structureCursor = 0;
            _legacyHost = false;
            _next = 0f;
            _misses = 0;
        }
    }
}
