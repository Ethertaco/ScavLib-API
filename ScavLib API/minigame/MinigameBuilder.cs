using System;
using System.Collections.Generic;
using ScavLib.content;
using UnityEngine.EventSystems;

namespace ScavLib.minigame
{
    /// <summary>Registers a playable definition that shares the game's minigame screen and controls.</summary>
    public sealed class MinigameBuilder
    {
        private readonly string _id;
        private readonly string _owner;
        private string _guideKey = "";
        private Minigame.HandSpriteType _hand;
        private bool _needsItem;
        private bool _canExit = true;
        private Action<MinigameSession> _start;
        private Action<MinigameSession, IReadOnlyList<RaycastResult>> _update;
        private Action<MinigameSession, float> _physicsUpdate;
        private Action<MinigameSession, MinigameResult> _end;

        private MinigameBuilder(string id, string owner)
        {
            _id = id;
            _owner = owner;
        }

        public static MinigameBuilder Create(string id, string owner) => new MinigameBuilder(id, owner);
        public MinigameBuilder WithGuide(string localeKey) { _guideKey = localeKey ?? ""; return this; }
        public MinigameBuilder WithHand(Minigame.HandSpriteType hand) { _hand = hand; return this; }
        public MinigameBuilder RequiresItem(bool required = true) { _needsItem = required; return this; }
        public MinigameBuilder CanExit(bool canExit) { _canExit = canExit; return this; }
        public MinigameBuilder OnStart(Action<MinigameSession> callback) { _start = callback; return this; }
        public MinigameBuilder OnUpdate(Action<MinigameSession, IReadOnlyList<RaycastResult>> callback) { _update = callback; return this; }
        public MinigameBuilder OnPhysicsUpdate(Action<MinigameSession, float> callback) { _physicsUpdate = callback; return this; }
        public MinigameBuilder OnEnd(Action<MinigameSession, MinigameResult> callback) { _end = callback; return this; }

        public ContentRegistrationResult Register()
        {
            if (!ContentRegistrationResult.IsValidId(_id))
                return ContentRegistrationResult.Failed("minigame", _id, _owner, "Provide a valid minigame ID.");
            if (string.IsNullOrWhiteSpace(_owner))
                return ContentRegistrationResult.Failed("minigame", _id, _owner, ContentRegistrationResult.MissingOwnerError);
            if (_start == null && _update == null && _physicsUpdate == null)
                return ContentRegistrationResult.Failed("minigame", _id, _owner, "Supply a start, update or physics callback.");
            if (!Enum.IsDefined(typeof(Minigame.HandSpriteType), _hand))
                return ContentRegistrationResult.Failed("minigame", _id, _owner, "The selected hand sprite type is invalid.");

            return Minigames.Register(_id, new Definition(_owner, _guideKey, _hand, _needsItem,
                _canExit, _start, _update, _physicsUpdate, _end));
        }

        internal sealed class Definition
        {
            internal readonly string Owner;
            internal readonly string GuideKey;
            internal readonly Minigame.HandSpriteType Hand;
            internal readonly bool NeedsItem;
            internal readonly bool CanExit;
            internal readonly Action<MinigameSession> Start;
            internal readonly Action<MinigameSession, IReadOnlyList<RaycastResult>> Update;
            internal readonly Action<MinigameSession, float> PhysicsUpdate;
            internal readonly Action<MinigameSession, MinigameResult> End;

            internal Definition(string owner, string guideKey, Minigame.HandSpriteType hand, bool needsItem, bool canExit,
                Action<MinigameSession> start, Action<MinigameSession, IReadOnlyList<RaycastResult>> update,
                Action<MinigameSession, float> physicsUpdate, Action<MinigameSession, MinigameResult> end)
            {
                Owner = owner;
                GuideKey = guideKey;
                Hand = hand;
                NeedsItem = needsItem;
                CanExit = canExit;
                Start = start;
                Update = update;
                PhysicsUpdate = physicsUpdate;
                End = end;
            }
        }
    }
}
