using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using ScavLib.assets;
using ScavLib.network;
using UnityEngine;

namespace ScavLib.compat.casmp
{
    /// <summary>Shares active visual playback using Together's existing body identities and SLA snapshots.</summary>
    internal sealed class TogetherBodyAnimations
    {
        private static TogetherBodyAnimations _instance;
        private readonly Type _netBody, _idType;
        private readonly PropertyInfo _body, _syncBody, _netId;
        private readonly FieldInfo _idValue;
        private readonly MethodInfo _findBody;
        private readonly ModSnapshot _snapshot;
        private readonly Dictionary<ushort, BodyAnimationPlayback> _replicas = new Dictionary<ushort, BodyAnimationPlayback>();
        private readonly Dictionary<ushort, RemoteClock> _pending = new Dictionary<ushort, RemoteClock>();
        private WorldGeneration _world;
        private int _depth;
        private bool _dirty;

        internal static void Initialize()
        {
            if (!ModNetwork.IsAvailable) return;
            try { _instance = new TogetherBodyAnimations(TogetherSession.Assembly); }
            catch (Exception ex)
            {
                ScavLibPlugin.Log.LogError($"[ScavLib] Together body animation synchronization unavailable: {ex.GetBaseException().Message}");
            }
        }

        private TogetherBodyAnimations(Assembly assembly)
        {
            _netBody = assembly.GetType("Together.NetBody", throwOnError: true);
            _idType = assembly.GetType("Together.knetid", throwOnError: true);
            _body = RequireProperty(_netBody, "body");
            _syncBody = RequireProperty(_netBody, "syncBody");
            _netId = RequireProperty(_netBody, "netId");
            _idValue = AccessTools.Field(_idType, "id") ?? throw new MissingFieldException(_idType.FullName, "id");
            _findBody = AccessTools.Method(_netBody, "GetNetBodyFromId", new[] { _idType }) ??
                throw new MissingMethodException(_netBody.FullName, "GetNetBodyFromId");
            _snapshot = ModNetwork.RegisterSnapshot("com.kanisuko.scavlib", "body-animation", 1, Capture, Apply);
        }

        private static PropertyInfo RequireProperty(Type type, string name) =>
            AccessTools.Property(type, name) ?? throw new MissingMemberException(type.FullName, name);

        internal static void Changed()
        {
            if (_instance != null && ModNetwork.IsHost) _instance._dirty = true;
        }

        internal static void Tick()
        {
            _instance?.Update();
        }

        private void Update()
        {
            if (ModNetwork.IsHost && _dirty)
            {
                var world = WorldGeneration.world;
                if (world && world.worldExists && !world.generatingWorld)
                {
                    _dirty = false;
                    _snapshot.Broadcast();
                }
            }
            if (_replicas.Count == 0 && _pending.Count == 0) return;
            RefreshClientView();
            if (_pending.Count == 0) return;
            foreach (var pair in _pending.ToArray())
                if (Time.unscaledTime >= pair.Value.Deadline || ApplyClock(pair.Key, pair.Value))
                    _pending.Remove(pair.Key);
        }

        private JToken Capture()
        {
            var rows = new JArray();
            foreach (var playback in BodyAnimations.Playbacks)
            {
                if (playback.Replica || !playback.Usable || playback.AtEnd) continue;
                var networkBody = playback.Body.GetComponent(_netBody);
                if (networkBody == null || _syncBody.GetValue(networkBody) == null) continue;
                ushort id = (ushort)_idValue.GetValue(_netId.GetValue(networkBody));
                rows.Add(new JArray(id, playback.Pack.Owner, playback.Pack.Id, playback.Animation.Id,
                    playback.Serial, playback.Speed, playback.Loop, playback.IsPaused, playback.Position));
            }
            return rows;
        }

        private void Apply(int version, JToken data)
        {
            RefreshClientView();
            if (_world == null || !(data is JArray rows)) return;
            _pending.Clear();
            var current = new HashSet<ushort>();
            foreach (var row in rows.OfType<JArray>())
            {
                if (row.Count != 9 || !ushort.TryParse((string)row[0], out ushort id) ||
                    !BodyAnimations.TryGet((string)row[1], (string)row[2], out var pack) ||
                    row[3].Type != JTokenType.String || !pack.Animations.TryGetValue((string)row[3], out var animation) ||
                    !long.TryParse((string)row[4], out long serial) || serial <= 0 || !Number(row[5]) ||
                    row[6].Type != JTokenType.Boolean || row[7].Type != JTokenType.Boolean || !Number(row[8])) continue;
                var speed = (float)row[5];
                var position = (double)row[8];
                if (!AssetCache.Finite(speed) || speed <= 0f || !(position >= 0d && position <= animation.Duration)) continue;
                var clock = new RemoteClock(pack, animation, serial, speed, (bool)row[6], (bool)row[7], position);
                current.Add(id);
                if (!ApplyClock(id, clock)) _pending[id] = clock;
            }
            foreach (var id in _replicas.Keys.Where(id => !current.Contains(id)).ToArray())
            {
                _replicas[id].Finish(false, false);
                _replicas.Remove(id);
            }
        }

        private static bool Number(JToken token) => token.Type == JTokenType.Integer || token.Type == JTokenType.Float;

        private bool ApplyClock(ushort id, RemoteClock clock)
        {
            var netBody = _findBody.Invoke(null, new[] { Activator.CreateInstance(_idType, id) });
            if (netBody == null || !(_body.GetValue(netBody) is Body body) || !body) return false;
            double position = clock.Position;
            if (!clock.Paused) position += (Time.timeAsDouble - clock.Received) * clock.Speed;
            if (clock.Loop) position %= clock.Animation.Duration;
            if (_replicas.TryGetValue(id, out var old) && old.Body != body) old.Finish(false, false);
            if (!clock.Loop && position >= clock.Animation.Duration) return true;
            var playback = BodyAnimations.Start(body, clock.Pack, clock.Animation, clock.Serial,
                clock.Loop, clock.Speed, position, clock.Paused, true);
            if (playback == null) return false;
            _replicas[id] = playback;
            return true;
        }

        private void RefreshClientView()
        {
            WorldGeneration world = ModNetwork.IsClient ? WorldGeneration.world : null;
            int depth = world ? world.biomeDepth : 0;
            if (ReferenceEquals(world, _world) && depth == _depth) return;
            foreach (var old in _replicas.Values) old.Finish(false, false);
            _replicas.Clear();
            _pending.Clear();
            _world = world;
            _depth = depth;
        }

        private readonly struct RemoteClock
        {
            internal RemoteClock(BodyAnimationPack pack, BodyAnimation animation, long serial, float speed,
                bool loop, bool paused, double position)
            {
                Pack = pack; Animation = animation; Serial = serial; Speed = speed; Loop = loop; Paused = paused; Position = position;
                Received = Time.timeAsDouble;
                Deadline = Time.unscaledTime + 8f;
            }

            internal BodyAnimationPack Pack { get; }
            internal BodyAnimation Animation { get; }
            internal long Serial { get; }
            internal float Speed { get; }
            internal bool Loop { get; }
            internal bool Paused { get; }
            internal double Position { get; }
            internal double Received { get; }
            internal float Deadline { get; }
        }
    }
}
