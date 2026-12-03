using System;
using ScavLib.assets;
using UnityEngine;

namespace ScavLib.world
{
    public sealed partial class PlacedWorldObject
    {
        private PlaceableTrapPhase _trapPhase;
        private bool _changingTrap;

        /// <summary>The phase of a timed trap. For an armed or recovering trap, RemainingSeconds displays its timer.</summary>
        public PlaceableTrapPhase? TrapPhase => Definition?.Trap != null ? _trapPhase : (PlaceableTrapPhase?)null;

        /// <summary>Arms a trap that permits scripted triggers. This runs on the world authority.</summary>
        public bool TryTrigger(Body actor = null) =>
            CanChangeTrap() && ArmTrap(PlaceableTrapTrigger.Manual, actor);

        /// <summary>Cancels an armed trap on the world authority and returns it to its ready state.</summary>
        public bool TryDisarm() => CanChangeTrap() && DisarmTrap();

        private bool CanChangeTrap() => !_retired && !_changingTrap && Definition?.Trap != null &&
            (!Health.HasValue || Health.Value > 0f) && PlaceableRuntime.IsReady && PlaceableRuntime.IsAuthority &&
            PlaceableRuntime.HasSupport(Anchor, Surface);

        private bool CanUseTrap()
        {
            var trap = Definition.Trap;
            return _trapPhase == PlaceableTrapPhase.Ready && ActivationCount < int.MaxValue && trap.Allows(PlaceableTrapTrigger.Use) ||
                _trapPhase == PlaceableTrapPhase.Armed && trap.DisarmOnUse;
        }

        private bool ArmTrap(PlaceableTrapTrigger trigger, Body actor)
        {
            var trap = Definition.Trap;
            if (_trapPhase != PlaceableTrapPhase.Ready || !trap.Allows(trigger) || ActivationCount == int.MaxValue)
                return false;

            ActivationCount++;
            ChangeTrapPhase(PlaceableTrapPhase.Armed, trap.Delay);
            if (Definition.Building?.ArmedSound is ModAsset<AudioClip> armedSound)
                WorldAudio.Play(armedSound, transform.position);
            RunTrapEffect(trap.Armed == null ? null : () => trap.Armed(this, actor), "Arming");
            if (trap.Delay == 0f && CanChangeTrap()) ResolveTrap();
            return true;
        }

        private bool DisarmTrap()
        {
            if (_trapPhase != PlaceableTrapPhase.Armed) return false;
            ChangeTrapPhase(PlaceableTrapPhase.Ready, 0f);
            var effect = Definition.Trap.Disarmed;
            RunTrapEffect(effect == null ? null : () => effect(this), "Disarm");
            return true;
        }

        private void AdvanceTrap()
        {
            if (_trapPhase != PlaceableTrapPhase.Armed && _trapPhase != PlaceableTrapPhase.Recovering) return;
            RemainingSeconds = Mathf.Max(0f, RemainingSeconds - Time.fixedDeltaTime);
            if (RemainingSeconds > 0f || !PlaceableRuntime.IsAuthority) return;
            if (_trapPhase == PlaceableTrapPhase.Armed) ResolveTrap();
            else ChangeTrapPhase(PlaceableTrapPhase.Ready, 0f);
        }

        private void ResolveTrap()
        {
            var trap = Definition.Trap;
            // Commit the phase before running mod code, which may save or remove this instance.
            if (!trap.Rearm) ChangeTrapPhase(PlaceableTrapPhase.Spent, 0f);
            else if (trap.Recovery > 0f) ChangeTrapPhase(PlaceableTrapPhase.Recovering, trap.Recovery);
            else ChangeTrapPhase(PlaceableTrapPhase.Ready, 0f);
            if (Definition.Building?.TriggerSound is ModAsset<AudioClip> triggerSound)
                WorldAudio.Play(triggerSound, transform.position);
            SpriteAnimationEffects.Trigger(Definition.Building?.TriggerAnimation, _renderer);
            RunTrapEffect(() => trap.Elapsed(this), "Timed");
            if (!trap.Rearm && !_retired) Remove();
        }

        private void RunTrapEffect(Action effect, string name)
        {
            if (effect == null) return;
            _changingTrap = true;
            try { effect(); }
            catch (Exception ex) { ScavLibPlugin.Log.LogError($"{name} trap effect '{Definition.Id}' failed: {ex}"); }
            finally { _changingTrap = false; }
        }

        private void ChangeTrapPhase(PlaceableTrapPhase phase, float remaining)
        {
            _trapPhase = phase;
            RemainingSeconds = remaining;
            UpdateSprite();
            PlaceableRuntime.Changed();
        }
    }
}
