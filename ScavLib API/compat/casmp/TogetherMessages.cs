using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using ScavLib.compat.ccl;
using UnityEngine;

namespace ScavLib.compat.casmp
{
    /// <summary>Uses the CCL bridge between peers that have it and the native bridge for mixed rooms.</summary>
    internal static class TogetherMessages
    {
        private const string Hello = "sla.transport.v1";
        private static readonly Dictionary<uint, object> NativePeers = new Dictionary<uint, object>();
        private static readonly Dictionary<string, Action<JToken>> Loopback = new Dictionary<string, Action<JToken>>(StringComparer.Ordinal);
        private static CclTransport _ccl;
        private static bool _native;
        private static bool? _hostCcl;
        private static int _helloAttempts;
        private static float _nextHello;

        internal static Func<string, object, Action<JToken>, bool, bool> Request { get; private set; }
        internal static Func<string, object, bool, bool> SendToServer { get; private set; }
        internal static Func<uint, string, object, bool, bool> SendToClient { get; private set; }
        internal static Func<string, object, bool, bool, bool> Broadcast { get; private set; }
        internal static Action<string, Func<JToken, JToken>> RegisterRequest { get; private set; }
        internal static Action<string, Func<uint, JToken, JToken>> RegisterServer { get; private set; }
        internal static Action<string, Action<JToken>> RegisterClient { get; private set; }

        internal static bool AwaitingHostTransport => _native && NativeTogetherMessages.IsInstalled &&
            _hostCcl == null && _helloAttempts < 3 && _ccl != null;

        internal static void Initialize()
        {
            if (!TogetherSession.IsAvailable) return;
            try
            {
                if (CclContentBackend.ApiAssembly is Assembly assembly)
                    _ccl = new CclTransport(assembly);
            }
            catch (Exception ex) { Warn("CUCoreLib", ex); }
            try
            {
                NativeTogetherMessages.Initialize();
                NativeTogetherMessages.RegisterServer(Hello, ReceiveHello);
                _native = true;
            }
            catch (Exception ex) { Warn("native", ex); }
            if (!_native && _ccl == null) return;

            Request = (channel, payload, reply, reliable) => UseNativeHost
                ? NativeTogetherMessages.RequestServer(channel, payload, reply, reliable) : _ccl.Request(channel, payload, reply, reliable);
            SendToServer = (channel, payload, reliable) => UseNativeHost
                ? NativeTogetherMessages.SendToServer(channel, payload, reliable) : _ccl.SendUp(channel, payload, reliable);
            SendToClient = SendDown;
            Broadcast = SendToAll;
            RegisterRequest = (channel, handler) => RegisterServer(channel, (_, payload) => handler(payload));
            RegisterServer = (channel, handler) =>
            {
                if (_native)
                    NativeTogetherMessages.RegisterServer(channel, (peer, payload) =>
                    {
                        RememberNative(peer);
                        return handler(peer, payload);
                    });
                _ccl?.RegisterServer(channel, handler);
            };
            RegisterClient = (channel, handler) =>
            {
                Loopback.Add(channel, handler);
                if (_native) NativeTogetherMessages.RegisterClient(channel, handler);
                _ccl?.RegisterClient(channel, handler);
            };
            ScavLibPlugin.Log.LogInfo($"[ScavLib] Together transport: {(_ccl == null ? "SLA native" : "CUCoreLib" + (_native ? " with native mixed-room support" : ""))}.");
        }

        private static bool UseNativeHost => _ccl == null || (_native && _hostCcl == false);

        private static JToken ReceiveHello(uint peer, JToken payload)
        {
            if (payload?.Type != JTokenType.Boolean || TogetherSession.GetPlayer(peer) == null) return JValue.CreateNull();
            if (!(bool)payload || _ccl == null) RememberNative(peer);
            else NativePeers.Remove(peer);
            return new JValue(_ccl != null);
        }

        private static void RememberNative(uint peer)
        {
            if (TogetherSession.GetPlayer(peer) is object player) NativePeers[peer] = player;
        }

        private static bool SendDown(uint peer, string channel, object payload, bool reliable)
        {
            if (_native && (_ccl == null || (NativePeers.TryGetValue(peer, out var player) &&
                ReferenceEquals(player, TogetherSession.GetPlayer(peer)))))
                return NativeTogetherMessages.SendToClient(peer, channel, payload, reliable);
            return _ccl?.SendDown(peer, channel, payload, reliable) == true;
        }

        private static bool SendToAll(string channel, object payload, bool includeHost, bool reliable)
        {
            if (!TogetherSession.IsRunning || TogetherSession.IsRemoteClient) return false;
            bool sent = false;
            foreach (uint peer in TogetherSession.PlayerIds().ToArray())
                if (peer != 0) sent |= SendDown(peer, channel, payload, reliable);
            if (includeHost && Loopback.TryGetValue(channel, out var handler))
            {
                handler(payload as JToken ?? (payload == null ? JValue.CreateNull() : JToken.FromObject(payload)));
                sent = true;
            }
            return sent;
        }

        internal static void Tick()
        {
            if (!_native) return;
            NativeTogetherMessages.Tick();
            if (TogetherSession.IsRunning && !TogetherSession.IsRemoteClient)
            {
                if (NativePeers.Count != 0 && Time.frameCount % 120 == 0)
                    foreach (uint peer in NativePeers.Keys.ToArray())
                        if (!ReferenceEquals(NativePeers[peer], TogetherSession.GetPlayer(peer))) NativePeers.Remove(peer);
            }
            else if (_hostCcl == null && TogetherSession.IsRemoteClient && TogetherSession.IsConnected &&
                NativeTogetherMessages.IsInstalled && _helloAttempts < 12 && Time.unscaledTime >= _nextHello)
            {
                _helloAttempts++;
                _nextHello = Time.unscaledTime + (_helloAttempts < 3 ? .35f : 1.25f);
                NativeTogetherMessages.RequestServer(Hello, new JValue(_ccl != null), reply =>
                {
                    if (reply?.Type == JTokenType.Boolean) _hostCcl = (bool)reply;
                }, true);
            }
        }

        internal static void Reset()
        {
            NativePeers.Clear();
            _hostCcl = null;
            _helloAttempts = 0;
            _nextHello = 0f;
        }

        private static void Warn(string transport, Exception error) =>
            ScavLibPlugin.Log.LogWarning($"[ScavLib] Together {transport} message transport unavailable: {error.GetBaseException().Message}");

        private sealed class CclTransport
        {
            internal readonly Func<string, object, bool, bool> SendUp;
            internal readonly Func<uint, string, object, bool, bool> SendDown;
            internal readonly Func<string, object, Action<JToken>, bool, bool> Request;
            internal readonly Action<string, Func<uint, JToken, JToken>> RegisterServer;
            internal readonly Action<string, Action<JToken>> RegisterClient;

            internal CclTransport(Assembly assembly)
            {
                var bridge = assembly.GetType("CUCoreLib.Networking.MultiplayerBridge", throwOnError: true);
                SendUp = Bind<Func<string, object, bool, bool>>(bridge, "SendToServer", typeof(string), typeof(object), typeof(bool));
                SendDown = Bind<Func<uint, string, object, bool, bool>>(bridge, "SendToClient", typeof(uint), typeof(string), typeof(object), typeof(bool));
                RegisterServer = Bind<Action<string, Func<uint, JToken, JToken>>>(bridge, "RegisterServerHandler", typeof(string), typeof(Func<uint, JToken, JToken>));
                RegisterClient = Bind<Action<string, Action<JToken>>>(bridge, "RegisterClientHandler", typeof(string), typeof(Action<JToken>));
                Request = Bind<Func<string, object, Action<JToken>, bool, bool>>(bridge, "RequestServer", typeof(string), typeof(object), typeof(Action<JToken>), typeof(bool));
                if (assembly.GetName().Version.Minor == 1) CclLegacyFrames.Initialize(bridge);
            }

            private static T Bind<T>(Type type, string method, params Type[] signature) where T : Delegate =>
                TogetherSession.Bind<T>(AccessTools.DeclaredMethod(type, method, signature));
        }
    }
}
