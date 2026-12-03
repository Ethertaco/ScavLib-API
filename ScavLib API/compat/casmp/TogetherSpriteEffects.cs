using System;
using Newtonsoft.Json.Linq;
using ScavLib.assets;
using ScavLib.content;
using ScavLib.world;
using UnityEngine;

namespace ScavLib.compat.casmp
{
    internal static class TogetherSpriteEffects
    {
        private const string Channel = "scavlib.sprite-effects.v1";
        private static bool _available;

        internal static void Initialize()
        {
            if (TogetherMessages.Broadcast == null || TogetherMessages.RegisterClient == null) return;
            try
            {
                TogetherMessages.RegisterClient(Channel, Receive);
                _available = true;
            }
            catch (Exception ex)
            {
                ScavLibPlugin.Log.LogWarning($"[ScavLib] Together sprite effects could not start: {ex.GetBaseException().Message}");
            }
        }

        internal static void Broadcast(SpriteAnimation animation, SpriteEffectSite site)
        {
            if (!_available || !TogetherSession.IsRunning || TogetherSession.IsRemoteClient) return;
            TogetherMessages.Broadcast(Channel, new JArray(PlaceableRuntime.Depth, animation.Owner, animation.Id,
                site.Position.x, site.Position.y, site.Angle, site.Layer, site.SortingLayer, site.SortingOrder), false, true);
        }

        private static void Receive(JToken message)
        {
            if (!TogetherSession.IsRemoteClient || !PlaceableRuntime.IsReady || !(message is JArray row) || row.Count != 9 ||
                row[0].Type != JTokenType.Integer || !int.TryParse(row[0].ToString(), out int depth) || depth != PlaceableRuntime.Depth ||
                row[1].Type != JTokenType.String || row[2].Type != JTokenType.String ||
                !TogetherWorldAudio.Number(row[3], out float x) || !TogetherWorldAudio.Number(row[4], out float y) ||
                !TogetherWorldAudio.Number(row[5], out float angle) || !AssetCache.Finite(x) || !AssetCache.Finite(y) ||
                !AssetCache.Finite(angle) || !TryInteger(row[6], out int layer) || layer < 0 || layer > 31 ||
                !TryInteger(row[7], out int sortingLayer) || !TryInteger(row[8], out int sortingOrder) ||
                sortingOrder < short.MinValue || sortingOrder > short.MaxValue)
                return;
            string owner = (string)row[1];
            string id = (string)row[2];
            if (ContentRegistrationResult.IsSimpleId(owner) && ContentRegistrationResult.IsSimpleId(id) &&
                SpriteAnimations.TryGet(owner, id, out var animation))
                SpriteAnimationEffects.Play(animation, new SpriteEffectSite(new Vector2(x, y), angle, layer, sortingLayer, sortingOrder));
        }

        private static bool TryInteger(JToken token, out int value)
        {
            value = 0;
            return token.Type == JTokenType.Integer && int.TryParse(token.ToString(), out value);
        }
    }
}
