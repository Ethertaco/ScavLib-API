using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ScavLib.compat.casmp;
using UnityEngine;

namespace ScavLib.status
{
    internal static class StatusRuntime
    {
        private const string LimbsKey = "$limbs";
        private const string ModifiersKey = "$modifiers";
        private static readonly Dictionary<string, StatusEffect> Definitions = new Dictionary<string, StatusEffect>(StringComparer.Ordinal);
        private static readonly ConditionalWeakTable<Body, BodyState> States = new ConditionalWeakTable<Body, BodyState>();
        private static double _gameTime;

        private sealed class BodyState
        {
            public BodyState() { }
            internal readonly Dictionary<(string Id, string Limb), Entry> Statuses = new Dictionary<(string, string), Entry>();
            internal readonly Dictionary<(string Source, BodyStat Stat), BodyStatAdjustment> Modifiers =
                new Dictionary<(string, BodyStat), BodyStatAdjustment>();
        }

        private sealed class Entry
        {
            internal double Deadline;
            internal JObject Data;
        }

        internal readonly struct ActivePresentation
        {
            internal ActivePresentation(StatusEffect effect, Limb limb, float seconds, JObject data)
            {
                Effect = effect;
                Limb = limb;
                Seconds = seconds;
                Data = data;
            }

            internal StatusEffect Effect { get; }
            internal Limb Limb { get; }
            internal float Seconds { get; }
            internal JObject Data { get; }
        }

        internal static void TickClock(WorldGeneration world)
        {
            if (world == WorldGeneration.world && world.worldExists && !world.generatingWorld) _gameTime += Time.deltaTime;
        }

        internal static void Register(StatusEffect effect)
        {
            if (Definitions.ContainsKey(effect.Id)) throw new InvalidOperationException($"Status '{effect.Id}' is already registered.");
            Definitions.Add(effect.Id, effect);
        }

        internal static bool TryDefinition(string id, out StatusEffect definition) => Definitions.TryGetValue(id, out definition);

        internal static void RemoveRoomDefinition(StatusEffect definition)
        {
            if (Definitions.TryGetValue(definition.Id, out var current) && ReferenceEquals(current, definition))
                Definitions.Remove(definition.Id);
        }

        internal static bool CanChange(Body body, bool localAuthority = false) => body && body.alive &&
            (localAuthority && TogetherSession.IsRunning ? PlayerCamera.main?.body == body : !TogetherSession.IsRemoteClient);

        internal static bool ValidLimb(Limb limb) => limb && limb.body && !limb.dismembered && FindLimb(limb.body, limb.name) == limb;

        private static Limb FindLimb(Body body, string name)
        {
            if (body.limbs == null || string.IsNullOrEmpty(name)) return null;
            foreach (var limb in body.limbs)
                if (limb && !limb.dismembered && limb.name == name) return limb;
            return null;
        }

        internal static bool Extend(Body body, string id, string limb, float seconds, JObject data)
        {
            var statuses = States.GetOrCreateValue(body).Statuses;
            var key = (id, limb);
            if (!statuses.TryGetValue(key, out var entry) || entry.Deadline <= _gameTime)
                statuses[key] = entry = new Entry();
            entry.Deadline = Math.Max(entry.Deadline, _gameTime + seconds);
            if (data != null) entry.Data = (JObject)data.DeepClone();
            return true;
        }

        internal static bool Remove(Body body, string id, string limb) =>
            States.TryGetValue(body, out var state) && state.Statuses.Remove((id, limb));

        private static bool FindActive(Body body, string id, string limb, out Entry entry)
        {
            entry = null;
            return body && body.alive && States.TryGetValue(body, out var state) &&
                state.Statuses.TryGetValue((id, limb), out entry) && entry.Deadline > _gameTime;
        }

        internal static float Remaining(Body body, string id, string limb) =>
            FindActive(body, id, limb, out var entry) ? (float)(entry.Deadline - _gameTime) : 0f;

        internal static bool TryGet(Body body, string id, string limb, out StatusInstance instance)
        {
            instance = default;
            if (!FindActive(body, id, limb, out var entry)) return false;
            instance = new StatusInstance((float)(entry.Deadline - _gameTime), entry.Data);
            return true;
        }

        internal static bool SetData(Body body, string id, string limb, JObject data)
        {
            if (!FindActive(body, id, limb, out var entry)) return false;
            entry.Data = data == null ? null : (JObject)data.DeepClone();
            return true;
        }

        internal static void Clear(Body body)
        {
            if (!ReferenceEquals(body, null)) States.Remove(body);
        }

        internal static void Prune(Body body)
        {
            if (!body.alive) { Clear(body); return; }
            if (!States.TryGetValue(body, out var state)) return;
            List<(string Id, string Limb)> expired = null;
            foreach (var pair in state.Statuses)
                if (pair.Value.Deadline <= _gameTime || (pair.Key.Limb != null && !FindLimb(body, pair.Key.Limb)))
                    (expired ??= new List<(string, string)>()).Add(pair.Key);
            if (expired != null)
                foreach (var key in expired) state.Statuses.Remove(key);
        }

        internal static bool SetModifier(Body body, string source, BodyStat stat, BodyStatAdjustment adjustment)
        {
            if (adjustment.Offset == 0f && adjustment.Multiplier == 1f) RemoveModifier(body, source, stat);
            else States.GetOrCreateValue(body).Modifiers[(source, stat)] = adjustment;
            return true;
        }

        internal static bool RemoveModifier(Body body, string source, BodyStat stat) =>
            States.TryGetValue(body, out var state) && state.Modifiers.Remove((source, stat));

        internal static bool GetAdjustment(Body body, BodyStat stat, out double offset, out double multiplier)
        {
            offset = 0;
            multiplier = 1;
            if (!body || !body.alive || !States.TryGetValue(body, out var state)) return false;
            foreach (var pair in state.Modifiers)
            {
                if (pair.Key.Stat != stat) continue;
                offset += pair.Value.Offset;
                multiplier = Combine(multiplier, pair.Value.Multiplier);
            }
            foreach (var pair in state.Statuses)
            {
                if (pair.Value.Deadline <= _gameTime || !Definitions.TryGetValue(pair.Key.Id, out var definition) ||
                    !definition.Adjustments.TryGetValue(stat, out var adjustment) ||
                    (pair.Key.Limb != null && !FindLimb(body, pair.Key.Limb))) continue;
                offset += adjustment.Offset;
                multiplier = Combine(multiplier, adjustment.Multiplier);
            }
            return offset != 0 || multiplier != 1;
        }

        private static double Combine(double factor, float next) => next == 0 ? 0 : Math.Min(double.MaxValue, factor * next);

        internal static float FiniteFloat(double value) => (float)Math.Max(-float.MaxValue, Math.Min(float.MaxValue, value));

        internal static void CollectPresentations(Body body, List<ActivePresentation> result, bool wounds)
        {
            result.Clear();
            if (!body || !body.alive || !States.TryGetValue(body, out var state)) return;
            foreach (var pair in state.Statuses)
            {
                if (pair.Value.Deadline <= _gameTime || !Definitions.TryGetValue(pair.Key.Id, out var effect)) continue;
                if (wounds ? effect.Wound == null || pair.Key.Limb == null : effect.Moodle == null) continue;
                Limb limb = null;
                if (pair.Key.Limb != null)
                {
                    limb = FindLimb(body, pair.Key.Limb);
                    if (!limb) continue;
                }
                result.Add(new ActivePresentation(effect, limb, (float)(pair.Value.Deadline - _gameTime), pair.Value.Data));
            }
        }

        // Regular snapshots store remaining game time. A live reconnect keeps the host's original deadlines.
        internal static JObject Capture(Body body) => Capture(body, SnapshotKind.Save);
        internal static JObject CaptureNetwork(Body body) => Capture(body, SnapshotKind.Network);

        internal static List<(string Id, string Limb, StatusInstance Instance)> ReadActive(Body body, string owner = null)
        {
            var result = new List<(string, string, StatusInstance)>();
            if (!body || !body.alive || !States.TryGetValue(body, out var state)) return result;
            foreach (var pair in state.Statuses)
            {
                float remaining = (float)(pair.Value.Deadline - _gameTime);
                if (remaining <= 0f || (pair.Key.Limb != null && !FindLimb(body, pair.Key.Limb)) ||
                    (owner != null && !pair.Key.Id.StartsWith(owner + ":", StringComparison.OrdinalIgnoreCase))) continue;
                result.Add((pair.Key.Id, pair.Key.Limb, new StatusInstance(remaining, pair.Value.Data)));
            }
            return result;
        }

        internal static JObject CaptureReconnect(Body body) => Capture(body, SnapshotKind.Reconnect);

        private enum SnapshotKind { Save, Network, Reconnect }

        private static bool Includes(StatusEffect effect, SnapshotKind kind) =>
            kind == SnapshotKind.Save ? effect.PersistsInSave : !effect.HasLocalAuthority;

        private static JObject Capture(Body body, SnapshotKind kind)
        {
            var data = new JObject();
            if (!body || !body.alive || !States.TryGetValue(body, out var state)) return data;
            var limbs = new JObject();
            foreach (var pair in state.Statuses)
            {
                if (pair.Value.Deadline <= _gameTime || !Definitions.TryGetValue(pair.Key.Id, out var definition) ||
                    !Includes(definition, kind)) continue;
                JObject target = data;
                if (pair.Key.Limb != null)
                {
                    if (!FindLimb(body, pair.Key.Limb)) continue;
                    if (!(limbs[pair.Key.Limb] is JObject limbData)) limbs[pair.Key.Limb] = limbData = new JObject();
                    target = limbData;
                }
                bool permanent = double.IsPositiveInfinity(pair.Value.Deadline);
                var remaining = new JValue(kind == SnapshotKind.Reconnect ? pair.Value.Deadline : pair.Value.Deadline - _gameTime);
                bool hasData = pair.Value.Data?.HasValues == true;
                if (permanent || hasData)
                {
                    var row = permanent ? new JObject { ["permanent"] = true } : new JObject { ["time"] = remaining };
                    if (hasData) row["data"] = ModData.Encode(pair.Value.Data);
                    target[pair.Key.Id] = row;
                }
                else target[pair.Key.Id] = remaining;
            }
            if (limbs.HasValues) data[LimbsKey] = limbs;
            if (state.Modifiers.Count != 0)
            {
                var modifiers = new JArray();
                foreach (var pair in state.Modifiers)
                    modifiers.Add(new JArray(pair.Key.Source, (int)pair.Key.Stat, pair.Value.Offset, pair.Value.Multiplier));
                data[ModifiersKey] = modifiers;
            }
            return data;
        }

        internal static void Restore(Body body, JObject data) => Restore(body, data, SnapshotKind.Save);
        internal static void RestoreNetwork(Body body, JObject data) => Restore(body, data, SnapshotKind.Network);

        internal static void RestoreReconnect(Body body, JObject data) => Restore(body, data, SnapshotKind.Reconnect);

        private static void Restore(Body body, JObject data, SnapshotKind kind)
        {
            if (kind == SnapshotKind.Network && body && States.TryGetValue(body, out var previous))
            {
                foreach (var key in previous.Statuses.Keys.ToArray())
                    if (!Definitions.TryGetValue(key.Id, out var effect) || !effect.HasLocalAuthority) previous.Statuses.Remove(key);
                previous.Modifiers.Clear();
            }
            else Clear(body);
            if (!body || !body.alive || data?.HasValues != true) return;
            var state = States.GetOrCreateValue(body);
            RestoreEntries(state, data, null, kind);
            if (data[LimbsKey] is JObject limbs)
                foreach (var limb in limbs.Properties())
                    if (FindLimb(body, limb.Name) && limb.Value is JObject entries)
                        RestoreEntries(state, entries, limb.Name, kind);
            if (data[ModifiersKey] is JArray modifiers)
            {
                foreach (var value in modifiers)
                {
                    if (!(value is JArray row) || row.Count != 4 || row[0].Type != JTokenType.String ||
                        row[1].Type != JTokenType.Integer || !Number(row[1], out double stat) || stat < 0 || stat > (int)BodyStat.AveragePain ||
                        !Number(row[2], out double offset) || !Number(row[3], out double multiplier) || multiplier < 0)
                        continue;
                    state.Modifiers[((string)row[0], (BodyStat)(int)stat)] = new BodyStatAdjustment((float)offset, (float)multiplier);
                }
            }
        }

        private static void RestoreEntries(BodyState state, JObject data, string limb, SnapshotKind kind)
        {
            foreach (var pair in data.Properties())
            {
                if (!Definitions.TryGetValue(pair.Name, out var effect) || !Includes(effect, kind)) continue;
                var extended = pair.Value as JObject;
                bool permanent = extended?["permanent"] is JValue value && value.Type == JTokenType.Boolean && (bool)value;
                double deadline = double.PositiveInfinity;
                if (!permanent)
                {
                    if (!Number(extended == null ? pair.Value : extended["time"], out double time) || time <= 0) continue;
                    deadline = kind == SnapshotKind.Reconnect ? time : _gameTime + time;
                }
                if (deadline <= _gameTime) continue;
                JObject instanceData = null;
                if (extended != null)
                {
                    try { if (extended["data"] != null) instanceData = ModData.Decode(extended["data"]) as JObject; }
                    catch (JsonException) { continue; }
                }
                state.Statuses[(pair.Name, limb)] = new Entry { Deadline = deadline, Data = instanceData };
            }
        }

        private static bool Number(JToken token, out double value)
        {
            value = 0;
            return (token?.Type == JTokenType.Float || token?.Type == JTokenType.Integer) &&
                double.TryParse(token.ToString(Formatting.None), NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
                value >= -float.MaxValue && value <= float.MaxValue;
        }
    }
}
