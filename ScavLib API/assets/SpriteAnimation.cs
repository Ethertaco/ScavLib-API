using System;
using System.Collections.Generic;
using System.Linq;
using ScavLib.content;
using UnityEngine;

namespace ScavLib.assets
{
    /// <summary>An immutable sequence of sprites and their display durations, shared by independent players.</summary>
    public sealed class SpriteAnimation
    {
        private readonly double[] _frameEnds;

        internal SpriteAnimation(string owner, string id, bool loop, SpriteAnimationFrame[] frames)
        {
            Owner = owner;
            Id = id;
            Loop = loop;
            Frames = Array.AsReadOnly(frames);
            _frameEnds = new double[frames.Length];
            double duration = 0;
            long milliseconds = 0;
            bool imported = frames.Length != 0 && frames[0].Milliseconds > 0;
            for (int i = 0; i < frames.Length; i++)
            {
                if (imported)
                {
                    milliseconds += frames[i].Milliseconds;
                    duration = milliseconds / 1000d;
                }
                else duration += frames[i].Duration;
                _frameEnds[i] = duration;
            }
            Duration = duration;
        }

        public string Owner { get; }
        public string Id { get; }
        public bool Loop { get; }
        public double Duration { get; }
        public IReadOnlyList<SpriteAnimationFrame> Frames { get; }

        /// <summary>Samples an elapsed time in seconds. A one-shot holds its last frame after the end.</summary>
        public int FrameIndexAt(double seconds, bool? loop = null)
        {
            if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0)
                throw new ArgumentOutOfRangeException(nameof(seconds));
            if (loop ?? Loop) seconds %= Duration;
            else if (seconds >= Duration) return _frameEnds.Length - 1;
            int index = Array.BinarySearch(_frameEnds, seconds);
            // A boundary belongs to the next frame.
            return index >= 0 ? index + 1 : ~index;
        }

        internal static SpriteAnimation FromUniformFrames(float framesPerSecond, Sprite[] frames) =>
            new SpriteAnimation(null, null, true, frames.Select(frame => new SpriteAnimationFrame(frame, 1f / framesPerSecond)).ToArray());
    }

    public readonly struct SpriteAnimationFrame
    {
        internal SpriteAnimationFrame(Sprite sprite, float duration) { Sprite = sprite; Duration = duration; Milliseconds = 0; }
        internal SpriteAnimationFrame(Sprite sprite, int milliseconds)
        {
            Sprite = sprite;
            Duration = milliseconds / 1000f;
            Milliseconds = milliseconds;
        }
        public Sprite Sprite { get; }
        public float Duration { get; }
        internal int Milliseconds { get; }
    }

    /// <summary>Registers frame sequences by the author's Mod GUID and a local animation ID.</summary>
    public sealed class SpriteAnimationBuilder
    {
        private readonly string _id;
        private readonly string _owner;
        private readonly List<(Sprite Sprite, ModAsset<Sprite> Asset, float Seconds)> _frames =
            new List<(Sprite, ModAsset<Sprite>, float)>();
        private bool? _loop;
        private Func<(SpriteAnimationFrame[] Frames, bool Loop)> _import;
        private (SpriteAnimationFrame[] Frames, bool Loop)? _imported;
        private SpriteAnimation _registered;

        private SpriteAnimationBuilder(string id, string owner) { _id = id; _owner = owner; }

        public static SpriteAnimationBuilder Create(string id, string owner) => new SpriteAnimationBuilder(id, owner);

        public SpriteAnimationBuilder Frame(Sprite sprite, float seconds)
        {
            _frames.Add((sprite, null, seconds));
            return this;
        }

        public SpriteAnimationBuilder FrameAsset(ModAsset<Sprite> sprite, float seconds)
        {
            _frames.Add((null, sprite ?? throw new ArgumentNullException(nameof(sprite)), seconds));
            return this;
        }

        /// <summary>Appends uniformly timed sprites in the supplied order.</summary>
        public SpriteAnimationBuilder FramesAt(float framesPerSecond, params Sprite[] frames)
        {
            float duration = AssetCache.Finite(framesPerSecond) && framesPerSecond > 0f ?
                1f / framesPerSecond : float.NaN;
            if (frames != null)
                foreach (var frame in frames) Frame(frame, duration);
            return this;
        }

        public SpriteAnimationBuilder Loop(bool enabled = true) { _loop = enabled; return this; }

        internal SpriteAnimationBuilder Import(Func<(SpriteAnimationFrame[] Frames, bool Loop)> read)
        {
            _import = read;
            return this;
        }

        public ContentRegistrationResult RegistrationResult { get; private set; }

        public bool Register(out SpriteAnimation animation)
        {
            ModAssets.RequireGameThread();
            if (_registered != null) { animation = _registered; return true; }
            string owner = ContentRegistrationResult.ResolveOwner(_owner);
            var issue = Validate(owner).FirstOrDefault();
            animation = null;
            if (issue.Code == null && SpriteAnimations.Contains(owner, _id))
                issue = ("IdConflict", "id", $"Animation '{owner}:{_id}' is already registered.");
            if (issue.Code != null)
            {
                RegistrationResult = ContentRegistrationResult.Failed("spriteAnimation", _id, owner,
                    issue.Message, issue.Path, issue.Code);
                return false;
            }

            var frames = _imported?.Frames ?? new SpriteAnimationFrame[_frames.Count];
            for (int i = 0; i < _frames.Count; i++)
            {
                var frame = _frames[i];
                Sprite sprite = frame.Sprite;
                if (frame.Asset != null) frame.Asset.TryLoad(out sprite, out _);
                frames[i] = new SpriteAnimationFrame(sprite, frame.Seconds);
            }
            animation = _registered = new SpriteAnimation(owner, _id, _loop ?? _imported?.Loop ?? true, frames);
            SpriteAnimations.Add(animation);
            foreach (var frame in _frames) frame.Asset?.PublishLoaded();
            RegistrationResult = ContentRegistrationResult.Registered.ForContent("spriteAnimation", _id, owner);
            return true;
        }

        public SpriteAnimation Require()
        {
            if (Register(out var animation)) return animation;
            throw new InvalidOperationException(RegistrationResult.Error);
        }

        internal ContentPreflightDefinition SnapshotForPreflight()
        {
            ModAssets.RequireGameThread();
            var snapshot = new ContentPreflightDefinition("spriteAnimation", _id, _owner) { AlreadyAccepted = _registered != null };
            snapshot.WorldIssues = Validate(snapshot.Owner).ToArray();
            if (_registered == null)
                snapshot.AssetReferences = _frames.Select((frame, index) => (frame.Asset, Index: index))
                    .Where(frame => frame.Asset != null)
                    .Select(frame => (frame.Asset.Owner, frame.Asset.Id, $"frames[{frame.Index}].id", (object)frame.Asset)).ToArray();
            return snapshot;
        }

        private IEnumerable<(string Code, string Path, string Message)> Validate(string owner)
        {
            if (!ContentRegistrationResult.IsSimpleId(_id))
                yield return ("InvalidId", "id", "Provide an ASCII animation ID using letters, digits, dots, underscores or hyphens.");
            if (!ContentRegistrationResult.IsSimpleId(owner))
                yield return ("InvalidOwner", "owner", "Provide the registering mod's ASCII GUID.");
            if (_registered != null)
            {
                for (int i = 0; i < _registered.Frames.Count; i++)
                    if (_registered.Frames[i].Sprite == null)
                        yield return ("MissingSprite", $"frames[{i}].sprite", "The registered sprite is unavailable.");
                yield break;
            }
            if (_import != null)
            {
                if (_frames.Count != 0)
                    yield return ("MixedAnimationSources", "frames", "Use one Aseprite timeline or a manually declared frame sequence.");
                AssetIssue issue = null;
                try { _imported = _imported ?? _import(); }
                catch (AssetIssue ex) { issue = ex; }
                if (issue != null) yield return (issue.Code, issue.Path, issue.Message);
                yield break;
            }
            if (_frames.Count == 0) yield return ("MissingSprite", "frames", "Provide one or more animation frames.");
            var assets = new Dictionary<(string, string), ModAsset<Sprite>>();
            for (int i = 0; i < _frames.Count; i++)
            {
                var frame = _frames[i];
                string path = $"frames[{i}]";
                if (!AssetCache.Finite(frame.Seconds) || frame.Seconds <= 0f)
                    yield return ("InvalidDuration", path + ".duration", "Frame duration must be finite and positive.");
                if (frame.Asset == null)
                {
                    if (frame.Sprite == null) yield return ("MissingSprite", path + ".sprite", "Provide an available sprite.");
                    continue;
                }
                var issue = frame.Asset.Check();
                if (issue != null) yield return (issue.Code, path + "." + issue.Path, issue.Message);
                var key = (frame.Asset.Owner, frame.Asset.Id);
                if (assets.TryGetValue(key, out var first) && !ReferenceEquals(first, frame.Asset))
                    yield return ("IdConflict", path + ".id", $"A different sprite also uses '{key.Owner}:{key.Id}'.");
                assets[key] = frame.Asset;
            }
        }
    }

    public static class SpriteAnimations
    {
        private static readonly Dictionary<(string Owner, string Id), SpriteAnimation> Definitions =
            new Dictionary<(string, string), SpriteAnimation>();

        public static bool TryGet(string owner, string id, out SpriteAnimation animation)
        {
            ModAssets.RequireGameThread();
            return Definitions.TryGetValue((ContentRegistrationResult.ResolveOwner(owner), id), out animation);
        }

        internal static bool Contains(string owner, string id) => Definitions.ContainsKey((owner, id));

        internal static bool ContainsQualified(string id)
        {
            int split = id.IndexOf(':');
            return split >= 0 && Contains(id.Substring(0, split), id.Substring(split + 1));
        }

        internal static void Add(SpriteAnimation definition) => Definitions.Add((definition.Owner, definition.Id), definition);
    }
}
