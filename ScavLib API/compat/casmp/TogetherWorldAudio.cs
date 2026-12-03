using System;
using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ScavLib.assets;
using ScavLib.content;
using UnityEngine;

namespace ScavLib.compat.casmp
{
    internal static class TogetherWorldAudio
    {
        private const string Channel = "scavlib.world-audio.v1";
        private static bool _available;

        internal static void Initialize()
        {
            if (TogetherMessages.Broadcast == null || TogetherMessages.RegisterClient == null) return;
            try
            {
                TogetherMessages.RegisterClient(Channel, Receive);
                _available = true;
            }
            catch (Exception ex) { ScavLibPlugin.Log.LogWarning($"[ScavLib] Together audio could not start: {ex.GetBaseException().Message}"); }
        }

        internal static void Broadcast(string owner, string id, Vector2 position, float volume, float pitch, float delay)
        {
            var world = WorldGeneration.world;
            if (!_available || !TogetherSession.IsRunning || TogetherSession.IsRemoteClient || !Ready(world)) return;
            var packet = new JArray(world.biomeDepth, owner, id, position.x, position.y, volume, pitch);
            if (delay > 0f) packet.Add(delay);
            TogetherMessages.Broadcast(Channel, packet, false, true);
        }

        private static void Receive(JToken message)
        {
            var world = WorldGeneration.world;
            if (!TogetherSession.IsRemoteClient || !Ready(world) || !(message is JArray row) || (row.Count != 7 && row.Count != 8) ||
                row[0].Type != JTokenType.Integer || !int.TryParse(row[0].ToString(Formatting.None), out int depth) ||
                depth != world.biomeDepth || row[1].Type != JTokenType.String || row[2].Type != JTokenType.String ||
                !Number(row[3], out float x) || !Number(row[4], out float y) ||
                !Number(row[5], out float volume) || !Number(row[6], out float pitch))
                return;
            string owner = (string)row[1];
            string id = (string)row[2];
            float delay = 0f;
            if (!ContentRegistrationResult.IsSimpleId(owner) || !ContentRegistrationResult.IsSimpleId(id) ||
                (row.Count == 8 && (!Number(row[7], out delay) || !WorldAudio.ValidDelay(delay))) ||
                !WorldAudio.Valid(new Vector2(x, y), volume, pitch)) return;
            if (ModAssets.TryGet<AudioClip>(owner, id, out var clip))
                WorldAudio.PlayLocalDelayed(clip, new Vector2(x, y), delay, volume, pitch);
        }

        private static bool Ready(WorldGeneration world) => world != null && world.worldExists && !world.generatingWorld;

        internal static bool Number(JToken token, out float value)
        {
            value = 0f;
            return (token.Type == JTokenType.Float || token.Type == JTokenType.Integer) &&
                float.TryParse(token.ToString(Formatting.None), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }
    }
}
