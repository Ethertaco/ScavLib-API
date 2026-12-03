using System;
using UnityEngine;
using UnityEngine.UI;

namespace ScavLib.assets
{
    /// <summary>Plays a shared clip on one world sprite or UI image using its own clock.</summary>
    public sealed class SpriteAnimationPlayer : MonoBehaviour
    {
        private SpriteRenderer _renderer;
        private Image _image;
        private Sprite _original;
        private bool _loop;
        private bool _unscaled;

        public SpriteAnimation Animation { get; private set; }
        public int FrameIndex { get; private set; } = -1;
        public double Elapsed { get; private set; }
        public bool IsPlaying { get; private set; }
        public bool IsPaused { get; private set; }
        public event Action<SpriteAnimationPlayer> Completed;

        public static SpriteAnimationPlayer Attach(SpriteRenderer target)
        {
            ModAssets.RequireGameThread();
            if (target == null) throw new ArgumentNullException(nameof(target));
            foreach (var player in target.GetComponents<SpriteAnimationPlayer>())
                if (player._renderer == target) return player;
            var result = target.gameObject.AddComponent<SpriteAnimationPlayer>();
            result._renderer = target;
            return result;
        }

        public static SpriteAnimationPlayer Attach(Image target)
        {
            ModAssets.RequireGameThread();
            if (target == null) throw new ArgumentNullException(nameof(target));
            foreach (var player in target.GetComponents<SpriteAnimationPlayer>())
                if (player._image == target) return player;
            var result = target.gameObject.AddComponent<SpriteAnimationPlayer>();
            result._image = target;
            return result;
        }

        /// <summary>Starts from frame zero. A completed one-shot leaves its last frame displayed.</summary>
        public void Play(SpriteAnimation animation, bool? loop = null, bool unscaledTime = false)
        {
            if (animation == null) throw new ArgumentNullException(nameof(animation));
            if (_renderer == null && _image == null) throw new InvalidOperationException("Attach the player to a sprite target.");
            if (Animation == null) _original = _renderer != null ? _renderer.sprite : _image.sprite;
            Animation = animation;
            _loop = loop ?? animation.Loop;
            _unscaled = unscaledTime;
            Elapsed = 0;
            IsPlaying = true;
            IsPaused = false;
            FrameIndex = -1;
            Display(0);
        }

        public void Pause()
        {
            if (!IsPlaying) return;
            IsPlaying = false;
            IsPaused = true;
        }

        public void Resume()
        {
            if (!IsPaused) return;
            IsPaused = false;
            IsPlaying = true;
        }

        /// <summary>Clears playback and optionally restores the sprite present before the first Play call.</summary>
        public void Stop(bool restoreOriginal = true)
        {
            if (restoreOriginal && Animation != null) WriteSprite(_original);
            Animation = null;
            FrameIndex = -1;
            Elapsed = 0;
            IsPlaying = IsPaused = false;
            _original = null;
        }

        private void Update()
        {
            if (!IsPlaying) return;
            if (_renderer == null && _image == null) { Stop(false); return; }
            Elapsed += _unscaled ? Time.unscaledDeltaTime : Time.deltaTime;
            if (_loop) Elapsed %= Animation.Duration;
            else if (Elapsed >= Animation.Duration)
            {
                Elapsed = Animation.Duration;
                Display(Animation.Frames.Count - 1);
                IsPlaying = false;
                Completed?.Invoke(this);
                return;
            }
            Display(Animation.FrameIndexAt(Elapsed, _loop));
        }

        private void Display(int index)
        {
            if (FrameIndex == index) return;
            FrameIndex = index;
            RestoreFrame();
        }

        // Native render paths may write their base sprite before drawing the current animation frame.
        internal void RestoreFrame()
        {
            if (Animation != null && FrameIndex >= 0)
                WriteSprite(Animation.Frames[FrameIndex].Sprite);
        }

        private void WriteSprite(Sprite sprite)
        {
            if (_renderer != null) _renderer.sprite = sprite;
            else if (_image != null) _image.sprite = sprite;
        }
    }
}
