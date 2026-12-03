using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using ScavLib.compat.casmp;
using ScavLib.content;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace ScavLib.assets
{
    /// <summary>Plays registered visual clips on the game's body and arms animators.</summary>
    public static class BodyAnimations
    {
        private static readonly Dictionary<string, BodyAnimationPack> Packs = new Dictionary<string, BodyAnimationPack>(StringComparer.Ordinal);
        private static readonly Dictionary<Body, BodyAnimationPlayback> Active = new Dictionary<Body, BodyAnimationPlayback>();
        private static long _serial;

        internal static bool ContainsQualified(string id) => Packs.ContainsKey(id);
        internal static void Add(BodyAnimationPack pack) => Packs.Add(pack.Owner + ":" + pack.Id, pack);
        internal static IEnumerable<BodyAnimationPlayback> Playbacks => Active.Values;

        public static bool TryGet(string owner, string id, out BodyAnimationPack pack)
        {
            ModAssets.RequireGameThread();
            return Packs.TryGetValue(ContentRegistrationResult.ResolveOwner(owner) + ":" + id, out pack);
        }

        public static bool TryGetPlayback(Body body, out BodyAnimationPlayback playback)
        {
            ModAssets.RequireGameThread();
            playback = null;
            return body != null && Active.TryGetValue(body, out playback);
        }

        /// <summary>Starts a visual animation in single player or on the Together host.</summary>
        public static bool TryPlay(Body body, BodyAnimationPack pack, string id, out BodyAnimationPlayback playback,
            bool? loop = null, float? speed = null)
        {
            ModAssets.RequireGameThread();
            playback = null;
            if (TogetherSession.IsRemoteClient || pack == null || id == null ||
                !pack.Animations.TryGetValue(id, out var animation)) return false;
            float rate = speed ?? animation.Speed;
            if (!AssetCache.Finite(rate) || rate <= 0f) return false;
            playback = Start(body, pack, animation, ++_serial, loop ?? animation.Loop, rate, 0d, false, false);
            if (playback == null) return false;
            TogetherBodyAnimations.Changed();
            return true;
        }

        internal static BodyAnimationPlayback Start(Body body, BodyAnimationPack pack, BodyAnimation animation,
            long serial, bool loop, float speed, double elapsed, bool paused, bool replica)
        {
            if (body == null || !IsPatched ||
                (animation.BodyClip == null && animation.ArmsClip == null) ||
                (animation.BodyClip != null && body.bodyAnimator == null) ||
                (animation.ArmsClip != null && body.armsAnimator == null)) return null;
            if (Active.TryGetValue(body, out var old))
            {
                if (replica && old.Replica && old.Serial == serial)
                {
                    old.ApplyClock(elapsed, paused);
                    return old;
                }
                old.Finish(false, false);
            }

            var playback = new BodyAnimationPlayback(body, pack, animation, serial, loop, speed, elapsed, paused, replica);
            Active.Add(body, playback);
            return playback;
        }

        private static bool IsPatched => ScavLibPlugin.PatchStatus.TryGetValue(nameof(BodyAnimationVisualPatch), out bool patched) && patched;

        internal static void Remove(BodyAnimationPlayback playback) => Active.Remove(playback.Body);

        internal static void Tick()
        {
            if (Active.Count == 0) return;
            foreach (var playback in Active.Values.Where(p => !p.Usable || p.AtEnd).ToArray())
                playback.Finish(playback.Usable && playback.AtEnd, !playback.Replica);
        }

        internal static void Sample(Body body)
        {
            if (Active.TryGetValue(body, out var playback)) playback.Sample();
        }
    }

    /// <summary>The running clock and controls for one body animation. Together clients observe a read-only player.</summary>
    public sealed class BodyAnimationPlayback
    {
        private readonly WorldGeneration _world = WorldGeneration.world;
        private readonly int _depth = WorldGeneration.world != null ? WorldGeneration.world.biomeDepth : 0;
        private PlayableGraph _graph;
        private RigTrack _body, _arms;
        private double _elapsed;
        private double _startedAt;
        private bool _stopped;

        internal BodyAnimationPlayback(Body body, BodyAnimationPack pack, BodyAnimation animation, long serial,
            bool loop, float speed, double elapsed, bool paused, bool replica)
        {
            Body = body; Pack = pack; Animation = animation; Serial = serial; Loop = loop; Speed = speed; Replica = replica;
            ApplyClock(elapsed, paused);
        }

        public Body Body { get; }
        public BodyAnimationPack Pack { get; }
        public BodyAnimation Animation { get; }
        public bool Loop { get; }
        public float Speed { get; }
        public bool IsPlaying => !_stopped;
        public bool IsPaused { get; private set; }
        public double Elapsed => Position;
        public event Action<BodyAnimationPlayback> Completed;

        internal long Serial { get; }
        internal bool Replica { get; }
        internal bool Usable => Body && Body.isActiveAndEnabled && _world == WorldGeneration.world &&
            (_world == null || _world.biomeDepth == _depth);
        internal bool AtEnd => !Loop && Clock >= Animation.Duration;

        private double Clock => _stopped || IsPaused ? _elapsed : _elapsed + (Time.timeAsDouble - _startedAt) * Speed;
        internal double Position => Loop ? Clock % Animation.Duration : Math.Min(Clock, Animation.Duration);

        internal void ApplyClock(double elapsed, bool paused)
        {
            _elapsed = elapsed;
            _startedAt = Time.timeAsDouble;
            IsPaused = paused;
        }

        public bool Pause() => SetPaused(true);
        public bool Resume() => SetPaused(false);

        private bool SetPaused(bool paused)
        {
            ModAssets.RequireGameThread();
            if (_stopped || Replica || TogetherSession.IsRemoteClient || paused == IsPaused) return false;
            ApplyClock(Position, paused);
            TogetherBodyAnimations.Changed();
            return true;
        }

        public bool Stop()
        {
            ModAssets.RequireGameThread();
            if (_stopped || Replica || TogetherSession.IsRemoteClient) return false;
            Finish(false, true);
            return true;
        }

        internal void Finish(bool completed, bool publish)
        {
            if (_stopped) return;
            _elapsed = Position;
            _stopped = true;
            IsPaused = false;
            StopGraph();
            BodyAnimations.Remove(this);
            if (publish) TogetherBodyAnimations.Changed();
            var callback = Completed;
            Completed = null;
            if (!completed || callback == null) return;
            try { callback(this); }
            catch (Exception ex) { ScavLibPlugin.Log.LogError($"[ScavLib] Body animation completion failed: {ex}"); }
        }

        internal void Sample()
        {
            if (!Usable || !Body.standing || !Body.conscious || !CanSample(Body.bodyAnimator, Animation.BodyClip) ||
                !CanSample(Body.armsAnimator, Animation.ArmsClip))
            {
                StopGraph();
                return;
            }
            try
            {
                if (!_graph.IsValid())
                {
                    _graph = PlayableGraph.Create("SLA " + Pack.Id + "/" + Animation.Id);
                    _graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                    _body = RigTrack.Add(_graph, Body.bodyAnimator, Animation.BodyClip);
                    _arms = RigTrack.Add(_graph, Body.armsAnimator, Animation.ArmsClip);
                    _graph.Play();
                }
                double position = Position;
                _body?.SetTime(position);
                _arms?.SetTime(position);
                bool bodyEvents = _body?.SuppressEvents() ?? false;
                bool armsEvents = _arms?.SuppressEvents() ?? false;
                try { _graph.Evaluate(0f); }
                finally
                {
                    _body?.RestoreEvents(bodyEvents);
                    _arms?.RestoreEvents(armsEvents);
                }
            }
            catch (Exception ex)
            {
                Finish(false, !Replica);
                ScavLibPlugin.Log.LogError($"[ScavLib] Cannot sample body animation '{Pack.Owner}:{Pack.Id}/{Animation.Id}': {ex}");
            }
        }

        private static bool CanSample(Animator animator, AnimationClip clip) => clip == null ||
            (animator && animator.isActiveAndEnabled && animator.isInitialized);

        private void StopGraph()
        {
            if (!_graph.IsValid()) return;
            _graph.Destroy();
            _body?.RestorePose();
            _arms?.RestorePose();
            _body = _arms = null;
        }

        private sealed class RigTrack
        {
            private readonly Animator _target;
            private readonly AnimationClipPlayable _clip;
            private readonly float _length;
            private readonly Pose[] _pose;

            private RigTrack(PlayableGraph graph, Animator animator, AnimationClip clip)
            {
                _target = animator;
                _pose = animator.GetComponentsInChildren<Transform>(true).Select(transform => new Pose(transform)).ToArray();
                _length = clip.length;
                _clip = AnimationClipPlayable.Create(graph, clip);
                _clip.SetSpeed(0d);
                _clip.SetApplyFootIK(false);
                _clip.SetApplyPlayableIK(false);
                AnimationPlayableOutput.Create(graph, animator.name, animator).SetSourcePlayable(_clip);
            }

            internal static RigTrack Add(PlayableGraph graph, Animator animator, AnimationClip clip) =>
                clip == null ? null : new RigTrack(graph, animator, clip);

            internal void SetTime(double position) => _clip.SetTime(Math.Min(position, _length));

            internal bool SuppressEvents()
            {
                bool previous = _target.fireEvents;
                _target.fireEvents = false;
                return previous;
            }

            internal void RestoreEvents(bool enabled) => _target.fireEvents = enabled;

            internal void RestorePose()
            {
                foreach (var pose in _pose) pose.Restore();
            }

            private readonly struct Pose
            {
                private readonly Transform _transform;
                private readonly Vector3 _position, _scale;
                private readonly Quaternion _rotation;

                internal Pose(Transform transform)
                {
                    _transform = transform;
                    _position = transform.localPosition;
                    _scale = transform.localScale;
                    _rotation = transform.localRotation;
                }

                internal void Restore()
                {
                    if (!_transform) return;
                    _transform.localPosition = _position;
                    _transform.localScale = _scale;
                    _transform.localRotation = _rotation;
                }
            }
        }
    }

    // Sample before the native body reads the rig to position its visible limbs.
    [HarmonyPatch(typeof(Body), "HandleVisuals")]
    internal static class BodyAnimationVisualPatch
    {
        [HarmonyPrefix]
        private static void Prefix(Body __instance) => BodyAnimations.Sample(__instance);
    }
}
