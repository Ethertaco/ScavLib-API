using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ScavLib.minigame
{
    public enum MinigameResult { Completed, Failed, Cancelled, Interrupted }
    public enum MinigameGestureKind { Press, Hold, Drag, Release }

    public readonly struct MinigameGesture
    {
        public MinigameGestureKind Kind { get; }
        public Vector2 Position { get; }
        public Vector2 Delta { get; }
        public Vector2 PressPosition { get; }
        public float HeldSeconds { get; }

        internal MinigameGesture(MinigameGestureKind kind, Vector2 position, Vector2 delta, Vector2 pressPosition, float heldSeconds)
        { Kind = kind; Position = position; Delta = delta; PressPosition = pressPosition; HeldSeconds = heldSeconds; }
    }

    /// <summary>Local player, screen, and state for one run of a registered minigame.</summary>
    public sealed class MinigameSession
    {
        private readonly MinigameBase _runner;
        private readonly Image _handImage;
        private List<MinigameTimer> _timers;
        private double _elapsed;
        private Sprite _handOverride;
        private readonly bool _attached;
        private Transform _ownedScreen;
        private Vector2 _previousHand, _pressPosition;
        private float _pressTime;
        private bool _pressed;

        internal MinigameSession(string id, MinigameBase runner, Body player, Item item, Minigame minigame, bool attached = false)
        {
            Id = id;
            _runner = runner;
            _handImage = runner.handTransform.GetComponent<Image>();
            Player = player;
            Item = item;
            NativeMinigame = minigame;
            _attached = attached;
            if (attached) Screen = runner.spawnedMiniGame;
        }

        public string Id { get; }
        public Body Player { get; }
        public Item Item { get; }
        public Minigame NativeMinigame { get; }
        public event Action<MinigameGesture> Gesture;
        public event Action<MinigameSession> Updated;
        public event Action<MinigameSession, MinigameResult> Ended;
        public object State { get; set; }
        public float Elapsed => (float)_elapsed;
        public MinigameResult? Result { get; internal set; }
        public Transform Screen { get; private set; }
        public Vector2 HandPosition => _runner ? _runner.handPos : Vector2.zero;
        public Vector2 HandVelocity => _runner ? _runner.handVelocity : Vector2.zero;
        public float HandShake => _runner ? _runner.handShakeForce : 0f;
        public Vector2 HandScreenPosition => _runner ? (Vector2)_runner.handTransform.position : Vector2.zero;
        public bool HandPressed => _runner && _runner.handStartedClicking;
        public bool HandHeld => _runner && _runner.handClicking;
        public bool HandReleased => _runner && _runner.handStoppedClicking;

        internal MinigameResult? PendingResult { get; private set; }
        internal bool IsRunning => !Result.HasValue && !PendingResult.HasValue;
        internal Minigame.HandSpriteType? HandOverride { get; private set; }
        internal float? RotationOverride { get; private set; }
        internal bool? ExitOverride { get; private set; }
        private string _guideOverride;

        /// <summary>Updates the original interaction settings for this session. Null inherits the minigame's setting.</summary>
        public void ConfigureInteraction(Minigame.HandSpriteType? hand = null, float? rotation = null, bool? canExit = null,
            float? shake = null, string guide = null)
        {
            EnsureRunning();
            if (hand.HasValue && !Enum.IsDefined(typeof(Minigame.HandSpriteType), hand.Value))
                throw new ArgumentOutOfRangeException(nameof(hand));
            if (rotation.HasValue) ValidateAmount(rotation.Value, nameof(rotation), allowNegative: true);
            if (shake.HasValue) ValidateAmount(shake.Value, nameof(shake));
            HandOverride = hand;
            RotationOverride = rotation;
            ExitOverride = canExit;
            if (guide == null && _guideOverride != null) _runner.guideText.text = Locale.GetOther(NativeMinigame.GuideLocaleString());
            _guideOverride = guide;
            _runner.handShakeForce = shake ?? WorldGeneration.GetRunSettingFloat("minigamehandshake");
            ApplyGuide();
            _runner.UpdateHandSprite(reset: true);
        }

        internal void ApplyGuide()
        {
            if (_guideOverride != null) _runner.guideText.text = _guideOverride;
        }

        public Sprite GetHandSprite(int index) => index >= 0 && _runner && index < _runner.handSprites.Length
            ? _runner.handSprites[index] : null;

        internal void NotifyEnded(MinigameResult result)
        {
            Result = result;
            var handlers = Ended;
            Updated = null;
            Ended = null;
            Gesture = null;
            if (handlers == null) return;
            foreach (Action<MinigameSession, MinigameResult> handler in handlers.GetInvocationList())
                try { handler(this, result); }
                catch (Exception ex) { ScavLibPlugin.Log.LogError($"[ScavLib] Minigame '{Id}' end callback failed: {ex}"); }
        }

        /// <summary>Creates a countdown on the native game clock. Optionally ends the session at expiry.</summary>
        public MinigameTimer CreateTimer(float duration, MinigameResult? onExpiry = null)
        {
            EnsureRunning();
            if (onExpiry.HasValue && !Enum.IsDefined(typeof(MinigameResult), onExpiry.Value))
                throw new ArgumentOutOfRangeException(nameof(onExpiry));
            var timer = new MinigameTimer(this, duration, onExpiry);
            if (_timers == null) _timers = new List<MinigameTimer>();
            _timers.Add(timer);
            return timer;
        }

        /// <summary>Creates a progress counter for this run. It can complete the session at its target.</summary>
        public MinigameProgress CreateProgress(float target, bool completeSession = false)
        {
            EnsureRunning();
            return new MinigameProgress(this, target, completeSession);
        }

        private void EnsureRunning()
        {
            if (!IsRunning) throw new InvalidOperationException("The minigame session has ended or is closing.");
        }

        internal void Advance(float seconds)
        {
            if (!IsRunning) return;
            _elapsed += seconds;
            TrackGesture();
            if (Updated != null)
                foreach (Action<MinigameSession> handler in Updated.GetInvocationList())
                    try { handler(this); }
                    catch (Exception ex) { ScavLibPlugin.Log.LogError($"[ScavLib] Minigame '{Id}' update callback failed: {ex}"); }
            if (_timers == null) return;
            MinigameResult? expired = null;
            foreach (var timer in _timers)
                if (timer.Advance(seconds) && !expired.HasValue) expired = timer.ExpiryResult;
            if (expired.HasValue) RequestEnd(expired.Value);
        }

        private void TrackGesture()
        {
            if (Gesture == null) return;
            Vector2 position = HandScreenPosition;
            Vector2 delta = position - _previousHand;
            _previousHand = position;
            MinigameGestureKind kind;
            if (HandPressed)
            {
                _pressed = true;
                _pressPosition = position;
                _pressTime = Elapsed;
                kind = MinigameGestureKind.Press;
            }
            else if (HandReleased && _pressed)
            {
                _pressed = false;
                kind = MinigameGestureKind.Release;
            }
            else if (HandHeld && _pressed)
            {
                float threshold = EventSystem.current ? EventSystem.current.pixelDragThreshold : 5f;
                kind = (position - _pressPosition).sqrMagnitude >= threshold * threshold ? MinigameGestureKind.Drag : MinigameGestureKind.Hold;
            }
            else return;

            var gesture = new MinigameGesture(kind, position, delta, _pressPosition, Elapsed - _pressTime);
            foreach (Action<MinigameGesture> handler in Gesture.GetInvocationList())
                try { handler(gesture); }
                catch (Exception ex) { ScavLibPlugin.Log.LogError($"[ScavLib] Minigame '{Id}' gesture handler failed: {ex}"); }
        }

        /// <summary>Queries the native hand's current UI hits in front-to-back order.</summary>
        public IReadOnlyList<RaycastResult> RaycastHand(bool includeOutsideScreen = false)
        {
            var hits = new List<RaycastResult>();
            var events = EventSystem.current;
            if (!IsRunning || !events) return hits;
            var pointer = new PointerEventData(events) { position = HandScreenPosition };
            events.RaycastAll(pointer, hits);
            if (Screen && Screen.TryGetComponent<GraphicRaycaster>(out var localRaycaster) && !localRaycaster.isActiveAndEnabled)
                localRaycaster.Raycast(pointer, hits);
            if (!includeOutsideScreen && Screen)
                hits.RemoveAll(hit => !hit.gameObject || !hit.gameObject.transform.IsChildOf(Screen));
            return hits;
        }

        internal static void ValidateAmount(float value, string parameter, bool allowNegative = false)
        {
            if (float.IsNaN(value) || float.IsInfinity(value) || (!allowNegative && value < 0f))
                throw new ArgumentOutOfRangeException(parameter, value, allowNegative ? "Use a finite number." : "Use a finite, nonnegative number.");
        }

        /// <summary>Attaches a prefab, including one loaded from an asset bundle, to the native runner.</summary>
        public GameObject CreateScreen(GameObject prefab)
        {
            if (!prefab) throw new ArgumentNullException(nameof(prefab));
            var instance = UnityEngine.Object.Instantiate(prefab, ScreenParent(), false);
            return UseScreen(instance);
        }

        /// <summary>Creates a stretched UI root inside the current native minigame screen.</summary>
        public RectTransform CreateEmptyScreen(string name)
        {
            var parent = ScreenParent();
            var instance = new GameObject(name, typeof(RectTransform));
            var rect = (RectTransform)instance.transform;
            rect.SetParent(parent, false);
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            UseScreen(instance);
            return rect;
        }

        private Transform ScreenParent()
        {
            if (Result.HasValue || !_runner || !_runner.minigameScreen)
                throw new InvalidOperationException("The minigame screen is unavailable.");
            return _runner.minigameScreen;
        }

        private GameObject UseScreen(GameObject instance)
        {
            CloseOwnedScreen();
            _ownedScreen = Screen = instance.transform;
            if (_attached) Screen.SetAsLastSibling();
            else
            {
                Screen.SetSiblingIndex(0);
                _runner.spawnedMiniGame = Screen;
            }
            return instance;
        }

        internal void CloseOwnedScreen()
        {
            if (_ownedScreen) UnityEngine.Object.Destroy(_ownedScreen.gameObject);
            _ownedScreen = null;
        }

        public GameObject CreateResourceScreen(string resourcePath) =>
            CreateScreen(Resources.Load<GameObject>(resourcePath));

        /// <summary>Overrides the hand art. Passing null restores the selected native hand type.</summary>
        public void SetHandSprite(Sprite sprite)
        {
            if (Result.HasValue || !_runner) return;
            _handOverride = sprite;
            if (sprite) ApplyHandSprite();
            else _runner.UpdateHandSprite(reset: true);
        }

        public bool Complete() => RequestEnd(MinigameResult.Completed);
        public bool Fail() => RequestEnd(MinigameResult.Failed);
        public bool Cancel() => RequestEnd(MinigameResult.Cancelled);

        private bool RequestEnd(MinigameResult result)
        {
            if (!IsRunning) return false;
            PendingResult = result;
            return true;
        }

        internal void ApplyHandSprite()
        {
            if (_handImage && _handOverride) _handImage.sprite = _handOverride;
        }
    }
}
