using System;
using System.Collections;
using ScavLib.bootstrap;
using ScavLib.compat.casmp;
using UnityEngine;

namespace ScavLib.assets
{
    /// <summary>Plays gameplay sounds through the game's positional mixer.</summary>
    public static class WorldAudio
    {
        /// <summary>Plays a clip on this machine only, including for a local effect on a Together client.</summary>
        public static AudioSource PlayLocal(AudioClip clip, Vector2 position, float volume = 1f, float pitch = 1f)
        {
            ModAssets.RequireGameThread();
            if (clip == null || !Valid(position, volume, pitch) || TogetherSession.IsRunning && Camera.main == null)
                return null;
            try { return Sound.Play(clip, position, pitchShift: false, volume: volume, pitch: pitch); }
            catch (Exception ex)
            {
                ScavLibPlugin.Log.LogWarning($"[ScavLib] Could not play '{clip.name}': {ex.GetBaseException().Message}");
                return null;
            }
        }

        /// <summary>Plays a registered clip on the world authority and sends the event to Together peers.</summary>
        /// <remarks>Each peer resolves the same mod and asset ID from its installed mod. The audio file stays local.</remarks>
        public static AudioSource Play(ModAsset<AudioClip> sound, Vector2 position, float volume = 1f, float pitch = 1f)
        {
            ModAssets.RequireGameThread();
            if (sound == null || TogetherSession.IsRemoteClient || !Valid(position, volume, pitch) ||
                !sound.IsPublished || !sound.TryLoad(out var clip, out _))
                return null;
            var played = PlayLocal(clip, position, volume, pitch);
            Broadcast(sound, position, volume, pitch, 0f);
            return played;
        }

        /// <summary>Plays through the native positional mixer after a delay on this machine.</summary>
        public static bool PlayLocalDelayed(AudioClip clip, Vector2 position, float delaySeconds, float volume = 1f,
            float pitch = 1f, Action<AudioSource> started = null)
        {
            ModAssets.RequireGameThread();
            if (!clip || !Valid(position, volume, pitch) || !ValidDelay(delaySeconds)) return false;
            if (delaySeconds == 0f)
            {
                var source = PlayLocal(clip, position, volume, pitch);
                if (source) NotifyStarted(started, source);
                return source != null;
            }
            var world = WorldGeneration.world;
            DevelopmentHost.Run(PlayAfter(clip, position, delaySeconds, volume, pitch, started, world, world ? world.biomeDepth : -1));
            return true;
        }

        /// <summary>Schedules a registered sound on the world authority and Together recipients.</summary>
        public static bool PlayDelayed(ModAsset<AudioClip> sound, Vector2 position, float delaySeconds, float volume = 1f,
            float pitch = 1f, Action<AudioSource> started = null)
        {
            ModAssets.RequireGameThread();
            if (sound == null || TogetherSession.IsRemoteClient || !sound.IsPublished ||
                !sound.TryLoad(out var clip, out _) || !PlayLocalDelayed(clip, position, delaySeconds, volume, pitch, started))
                return false;
            Broadcast(sound, position, volume, pitch, delaySeconds);
            return true;
        }

        private static IEnumerator PlayAfter(AudioClip clip, Vector2 position, float delay, float volume, float pitch,
            Action<AudioSource> started, WorldGeneration world, int depth)
        {
            yield return new WaitForSecondsRealtime(delay);
            if (!ReferenceEquals(WorldGeneration.world, world) ||
                (!ReferenceEquals(world, null) && (!world || world.generatingWorld || world.biomeDepth != depth))) yield break;
            var source = PlayLocal(clip, position, volume, pitch);
            if (source) NotifyStarted(started, source);
        }

        private static void NotifyStarted(Action<AudioSource> started, AudioSource source)
        {
            try { started?.Invoke(source); }
            catch (Exception ex) { ScavLibPlugin.Log.LogError($"[ScavLib] Audio start callback failed: {ex}"); }
        }

        private static void Broadcast(ModAsset<AudioClip> sound, Vector2 position, float volume, float pitch, float delay)
        {
            try { TogetherWorldAudio.Broadcast(sound.Owner, sound.Id, position, volume, pitch, delay); }
            catch (Exception ex)
            {
                ScavLibPlugin.Log.LogWarning($"[ScavLib] Could not send audio '{sound.Owner}:{sound.Id}': {ex.GetBaseException().Message}");
            }
        }

        internal static bool ValidDelay(float delaySeconds) => delaySeconds >= 0f && delaySeconds <= 300f;

        internal static bool Valid(Vector2 position, float volume, float pitch) =>
            AssetCache.Finite(position.x) && AssetCache.Finite(position.y) &&
            volume >= 0f && volume <= 1f && pitch > 0f && pitch <= 3f;
    }
}
