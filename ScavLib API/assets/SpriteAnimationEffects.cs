using System;
using System.Collections.Generic;
using ScavLib.compat.casmp;
using ScavLib.world;
using UnityEngine;

namespace ScavLib.assets
{
    internal readonly struct SpriteEffectSite
    {
        internal readonly Vector2 Position;
        internal readonly float Angle;
        internal readonly int Layer;
        internal readonly int SortingLayer;
        internal readonly int SortingOrder;

        internal SpriteEffectSite(Vector2 position, float angle, int layer, int sortingLayer, int sortingOrder)
        {
            Position = position;
            Angle = angle;
            Layer = layer;
            SortingLayer = sortingLayer;
            SortingOrder = sortingOrder;
        }
    }

    internal static class SpriteAnimationEffects
    {
        private static readonly HashSet<GameObject> Active = new HashSet<GameObject>();

        internal static void Trigger(SpriteAnimation animation, SpriteRenderer source)
        {
            if (animation == null || !PlaceableRuntime.IsReady || !PlaceableRuntime.IsAuthority) return;
            var site = new SpriteEffectSite(source.transform.position, source.transform.eulerAngles.z,
                source.gameObject.layer, source.sortingLayerID, Mathf.Clamp(source.sortingOrder, short.MinValue, short.MaxValue - 1) + 1);
            try
            {
                Play(animation, site);
                TogetherSpriteEffects.Broadcast(animation, site);
            }
            catch (Exception ex)
            {
                ScavLibPlugin.Log.LogWarning($"[ScavLib] Could not play sprite effect '{animation.Owner}:{animation.Id}': {ex.GetBaseException().Message}");
            }
        }

        internal static void Play(SpriteAnimation animation, SpriteEffectSite site)
        {
            // The view is independent of the trap, which may already be consumed when this event arrives.
            var effect = new GameObject(animation.Id + " sprite effect") { layer = site.Layer };
            effect.transform.SetParent(WorldGeneration.world.transform, false);
            effect.transform.SetPositionAndRotation(site.Position, Quaternion.Euler(0f, 0f, site.Angle));
            var renderer = effect.AddComponent<SpriteRenderer>();
            renderer.sortingLayerID = site.SortingLayer;
            renderer.sortingOrder = site.SortingOrder;
            var player = SpriteAnimationPlayer.Attach(renderer);
            player.Completed += Remove;
            Active.Add(effect);
            player.Play(animation, loop: false);
        }

        private static void Remove(SpriteAnimationPlayer player)
        {
            Active.Remove(player.gameObject);
            UnityEngine.Object.Destroy(player.gameObject);
        }

        internal static void Clear()
        {
            foreach (var effect in Active)
                if (effect != null)
                {
                    effect.SetActive(false);
                    UnityEngine.Object.Destroy(effect);
                }
            Active.Clear();
        }
    }
}
