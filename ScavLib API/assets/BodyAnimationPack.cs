using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ScavLib.content;
using UnityEngine;

namespace ScavLib.assets
{
    /// <summary>One named animation for either or both of the game's character rigs.</summary>
    public sealed class BodyAnimation
    {
        internal BodyAnimation(string id, AnimationClip body, AnimationClip arms, bool loop, float speed)
        {
            Id = id;
            BodyClip = body;
            ArmsClip = arms;
            Loop = loop;
            Speed = speed;
            Duration = Math.Max(body != null ? body.length : 0f, arms != null ? arms.length : 0f);
        }

        public string Id { get; }
        public AnimationClip BodyClip { get; }
        public AnimationClip ArmsClip { get; }
        public bool Loop { get; }
        public float Speed { get; }
        public float Duration { get; }
    }

    /// <summary>A registered set of native-rig animations, scoped to its mod.</summary>
    public sealed class BodyAnimationPack
    {
        internal BodyAnimationPack(string owner, string id, Dictionary<string, BodyAnimation> entries)
        {
            Owner = owner;
            Id = id;
            Animations = new ReadOnlyDictionary<string, BodyAnimation>(entries);
        }

        public string Owner { get; }
        public string Id { get; }
        public IReadOnlyDictionary<string, BodyAnimation> Animations { get; }
    }

    /// <summary>Declares a character animation pack using Unity clips or a JSON TextAsset inside a bundle.</summary>
    public sealed class BodyAnimationPackBuilder
    {
        private const string Kind = "bodyAnimationPack";
        private readonly string _id;
        private readonly string _owner;
        private readonly List<Entry> _entries = new List<Entry>();
        private ModBundle _bundle;
        private string _manifest;
        private BodyAnimationPack _registered;

        private BodyAnimationPackBuilder(string id, string owner) { _id = id; _owner = owner; }

        public static BodyAnimationPackBuilder Create(string id, string owner) => new BodyAnimationPackBuilder(id, owner);

        public BodyAnimationPackBuilder Add(string id, ModAsset<AnimationClip> body = null,
            ModAsset<AnimationClip> arms = null, bool loop = false, float speed = 1f)
        {
            _entries.Add(new Entry(id, body, arms, loop, speed));
            return this;
        }

        internal BodyAnimationPackBuilder FromBundle(ModBundle bundle, string manifest)
        {
            _bundle = bundle;
            _manifest = manifest;
            return this;
        }

        public ContentRegistrationResult RegistrationResult { get; private set; }

        public bool Register(out BodyAnimationPack pack)
        {
            ModAssets.RequireGameThread();
            pack = _registered;
            if (pack != null) return true;
            string owner = ContentRegistrationResult.ResolveOwner(_owner);
            var issues = Validate(owner, out var animations);
            if (issues.Count == 0 && BodyAnimations.ContainsQualified(owner + ":" + _id))
                issues.Add(("IdConflict", "id", $"Animation pack '{owner}:{_id}' is already registered."));
            if (issues.Count != 0)
            {
                var (code, path, message) = issues[0];
                RegistrationResult = ContentRegistrationResult.Failed(Kind, _id, owner, message, path, code);
                return false;
            }
            pack = _registered = new BodyAnimationPack(owner, _id, animations);
            BodyAnimations.Add(pack);
            RegistrationResult = ContentRegistrationResult.Registered.ForContent(Kind, _id, owner);
            return true;
        }

        public BodyAnimationPack Require()
        {
            if (Register(out var pack)) return pack;
            throw new InvalidOperationException(RegistrationResult.Error);
        }

        internal ContentPreflightDefinition SnapshotForPreflight()
        {
            ModAssets.RequireGameThread();
            var snapshot = new ContentPreflightDefinition(Kind, _id, _owner) { AlreadyAccepted = _registered != null };
            snapshot.WorldIssues = _registered != null ? Array.Empty<(string, string, string)>() :
                Validate(snapshot.Owner, out _).ToArray();
            return snapshot;
        }

        private List<(string Code, string Path, string Message)> Validate(string owner, out Dictionary<string, BodyAnimation> animations)
        {
            var issues = new List<(string, string, string)>();
            animations = new Dictionary<string, BodyAnimation>(StringComparer.Ordinal);
            if (!ContentRegistrationResult.IsSimpleId(_id))
                issues.Add(("InvalidId", "id", "Provide an ASCII pack ID using letters, digits, dots, underscores or hyphens."));
            if (!ContentRegistrationResult.IsSimpleId(owner))
                issues.Add(("InvalidOwner", "owner", "Provide the registering mod's ASCII GUID."));
            if (_bundle != null && _entries.Count != 0)
                issues.Add(("MixedAnimationSources", "animations", "Use a bundle manifest or add the clips in code."));
            if (issues.Count != 0) return issues;
            var entries = _bundle == null ? _entries : ReadManifest(issues);
            if (entries.Count == 0 && issues.Count == 0)
                issues.Add(("MissingAnimation", "animations", "Provide at least one named animation."));
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in entries)
            {
                string path = $"animations.{entry.Id}";
                if (!ContentRegistrationResult.IsSimpleId(entry.Id))
                {
                    issues.Add(("InvalidId", path, "Use an ASCII animation ID with letters, digits, dots, underscores or hyphens."));
                    continue;
                }
                if (!ids.Add(entry.Id))
                {
                    issues.Add(("IdConflict", path, $"The pack already declares '{entry.Id}'."));
                    continue;
                }
                int originalCount = issues.Count;
                if (!AssetCache.Finite(entry.Speed) || entry.Speed <= 0f)
                    issues.Add(("InvalidSpeed", path + ".speed", "Use a positive finite playback speed."));
                if (entry.Body == null && entry.Arms == null)
                    issues.Add(("MissingClip", path, "Supply a body clip, an arms clip, or both."));
                var body = LoadClip(entry.Body, path + ".body", issues);
                var arms = LoadClip(entry.Arms, path + ".arms", issues);
                if (issues.Count == originalCount) animations.Add(entry.Id, new BodyAnimation(entry.Id, body, arms, entry.Loop, entry.Speed));
            }
            return issues;
        }

        private static AnimationClip LoadClip(ModAsset<AnimationClip> source, string path,
            List<(string, string, string)> issues)
        {
            if (source == null) return null;
            if (!source.TryLoad(out var clip, out string error))
                issues.Add(("MissingClip", path, error));
            else if (clip.legacy || clip.humanMotion || clip.length <= 0f || !AssetCache.Finite(clip.length))
                issues.Add(("InvalidClip", path, "Provide a non-legacy generic Unity AnimationClip with positive length."));
            return clip;
        }

        private List<Entry> ReadManifest(List<(string, string, string)> issues)
        {
            var entries = new List<Entry>();
            if (!_bundle.Asset<TextAsset>(_id + ".manifest", _manifest).TryLoad(out var manifest, out string error))
            {
                issues.Add(("MissingManifest", "manifest", error));
                return entries;
            }

            JObject data;
            try { data = JObject.Parse(manifest.text, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error }); }
            catch (JsonException ex)
            {
                issues.Add(("InvalidManifest", "manifest", ex.Message));
                return entries;
            }
            foreach (var property in data.Properties())
            {
                string path = $"animations.{property.Name}";
                if (!(property.Value is JObject entry))
                {
                    issues.Add(("InvalidAnimation", path, "Supply an object with body or arms clip paths."));
                    continue;
                }
                int originalCount = issues.Count;
                var body = BundleClip(property.Name, entry["body"], "body", path, issues);
                var arms = BundleClip(property.Name, entry["arms"], "arms", path, issues);
                var loop = entry["loop"];
                var speed = entry["speed"];
                if (loop != null && loop.Type != JTokenType.Boolean)
                    issues.Add(("InvalidLoop", path + ".loop", "Use a JSON boolean."));
                if (speed != null && speed.Type != JTokenType.Float && speed.Type != JTokenType.Integer)
                    issues.Add(("InvalidSpeed", path + ".speed", "Use a positive JSON number."));
                if (issues.Count != originalCount) continue;
                float rate = 1f;
                if (speed != null && !float.TryParse(speed.ToString(Formatting.None),
                    System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out rate))
                    rate = float.NaN;
                entries.Add(new Entry(property.Name, body, arms, loop != null && (bool)loop, rate));
            }
            return entries;
        }

        private ModAsset<AnimationClip> BundleClip(string id, JToken value, string track, string path,
            List<(string, string, string)> issues)
        {
            if (value == null) return null;
            if (value.Type == JTokenType.String && !string.IsNullOrWhiteSpace((string)value))
                return _bundle.Asset<AnimationClip>($"{_id}.{id}.{track}", (string)value);
            issues.Add(("InvalidClip", path + "." + track, "Use the clip's asset name inside the bundle."));
            return null;
        }

        private readonly struct Entry
        {
            internal Entry(string id, ModAsset<AnimationClip> body, ModAsset<AnimationClip> arms, bool loop, float speed)
            {
                Id = id; Body = body; Arms = arms; Loop = loop; Speed = speed;
            }

            internal string Id { get; }
            internal ModAsset<AnimationClip> Body { get; }
            internal ModAsset<AnimationClip> Arms { get; }
            internal bool Loop { get; }
            internal float Speed { get; }
        }
    }
}
