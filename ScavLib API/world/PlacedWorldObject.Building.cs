using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;
using ScavLib.assets;
using ScavLib.compat.casmp;
using UnityEngine;

namespace ScavLib.world
{
    public sealed partial class PlacedWorldObject
    {
        private BuildingPose _publishedPose;
        private SpriteAnimationPlayer _animationPlayer;
        private float _heatElapsed;

        /// <summary>The optional building body. Apply movement and forces on the world authority.</summary>
        public Rigidbody2D Rigidbody { get; private set; }

        /// <summary>Whether this building has already delivered its one falling impact.</summary>
        public bool ImpactSpent { get; internal set; }

        internal void InitializeImpact(bool spent)
        {
            ImpactSpent = spent;
            if (!spent && PlaceableRuntime.IsAuthority && Definition.Building?.ImpactDamage == true)
                gameObject.AddComponent<DamagingCrate>().type = 1;
        }

        private bool HasRequiredSupport() => InitialPlacement?.FreeStanding == true || Definition.CanMove ||
            PlaceableRuntime.HasSupport(Anchor, Surface);

        private void InitializeBuildingPhysics()
        {
            // Together can deactivate distant native building proxies. SLA supplies their simulation.
            if (_building != null && (Definition.CanMove || Definition.Building?.Heat != null))
                TogetherPlaceables.KeepSimulating(gameObject);
            if (!(Definition.Building?.Rigidbody is BuildingRigidbody settings)) return;
            var body = gameObject.AddComponent<Rigidbody2D>();
            body.mass = settings.Mass;
            body.constraints = settings.Constraints;
            body.bodyType = !PlaceableRuntime.IsAuthority && Definition.CanMove ? RigidbodyType2D.Kinematic : settings.Type;
            body.gravityScale = PlaceableRuntime.IsAuthority ? settings.GravityScale : 0f;
            body.useFullKinematicContacts = body.bodyType == RigidbodyType2D.Kinematic;
            Rigidbody = body;
            if (_building != null) _building.ignoreBodyOptimize = true;
        }

        internal BuildingPose CapturePose() => Definition.CanMove && Rigidbody != null ? new BuildingPose
        {
            X = Rigidbody.position.x,
            Y = Rigidbody.position.y,
            Angle = Rigidbody.rotation,
            VelocityX = Rigidbody.velocity.x,
            VelocityY = Rigidbody.velocity.y,
            AngularVelocity = Rigidbody.angularVelocity
        } : null;

        internal void RestorePose(BuildingPose pose)
        {
            if (pose == null || Rigidbody == null || !Definition.CanMove) return;
            var position = new Vector2(pose.X, pose.Y);
            transform.SetPositionAndRotation(position, Quaternion.Euler(0f, 0f, pose.Angle));
            Rigidbody.position = position;
            Rigidbody.rotation = pose.Angle;
            if (!PlaceableRuntime.IsAuthority) return;
            Rigidbody.velocity = new Vector2(pose.VelocityX, pose.VelocityY);
            Rigidbody.angularVelocity = pose.AngularVelocity;
            _publishedPose = pose;
        }

        private void UpdateBuildingPhysics()
        {
            if (Definition.CanMove && Rigidbody != null &&
                (_publishedPose == null || _publishedPose.DiffersFrom(Rigidbody)))
            {
                _publishedPose = CapturePose();
                PlaceableRuntime.Changed();
            }

            if (!(Definition.Building?.Heat is BuildingHeat heat)) return;
            if (heat.OnlyWhileOn && !IsOn) { _heatElapsed = 0f; return; }
            _heatElapsed += Time.fixedDeltaTime;
            if (_heatElapsed < 0.2f) return;
            float step = heat.DegreesPerSecond * _heatElapsed;
            _heatElapsed = 0f;
            Vector2 center = transform.position;
            foreach (var player in TogetherSession.LivingBodies())
            {
                if (!player.alive || player.temperature >= heat.TargetTemperature ||
                    ((Vector2)player.transform.position - center).sqrMagnitude > heat.Radius * heat.Radius)
                    continue;
                player.temperature = Mathf.MoveTowards(player.temperature, heat.TargetTemperature, step);
                TogetherPlaceables.QueueTemperatureSync(player);
            }
        }

        private void PlayBuildingHit()
        {
            if (Definition.Building?.HitSoundAsset is ModAsset<AudioClip> named)
            {
                WorldAudio.Play(named, transform.position);
                return;
            }
            var clip = Definition.Building?.HitSound;
            if (clip == null) return;
            Vector2 position = transform.position;
            try
            {
                WorldAudio.PlayLocal(clip, position);
                TogetherPlaceables.BroadcastHit(Definition.Id, position);
            }
            catch (Exception ex) { ScavLibPlugin.Log.LogWarning($"[ScavLib] Hit sound for '{Definition.Id}' failed: {ex.Message}"); }
        }

        private bool ShowBuildingAnimation()
        {
            var animation = Definition.Building?.Animation;
            if (animation == null || (animation.OnlyWhileOn && !IsOn))
                return false;
            if (_animationPlayer == null) _animationPlayer = SpriteAnimationPlayer.Attach(_renderer);
            if (_animationPlayer.Animation != animation.Clip) _animationPlayer.Play(animation.Clip);
            return true;
        }
    }

    [HarmonyPatch(typeof(DamagingCrate), "OnCollisionEnter2D")]
    internal static class PlaceableImpactPatch
    {
        private static bool Prefix(DamagingCrate __instance) =>
            !__instance.TryGetComponent<PlacedWorldObject>(out var building) ||
            building.Definition?.Building?.ImpactDamage != true ||
            !building.ImpactSpent && PlaceableRuntime.IsAuthority;

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var ragdoll = AccessTools.DeclaredMethod(typeof(Body), nameof(Body.Ragdoll));
            var finish = AccessTools.DeclaredMethod(typeof(PlaceableImpactPatch), nameof(FinishImpact));
            foreach (var instruction in instructions)
            {
                if (!instruction.Calls(ragdoll))
                {
                    yield return instruction;
                    continue;
                }
                // The native code reaches Ragdoll only after it has delivered the wound.
                yield return new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(instruction);
                yield return new CodeInstruction(OpCodes.Call, finish);
            }
        }

        private static void FinishImpact(Body body, DamagingCrate crate)
        {
            body.Ragdoll();
            if (!crate.TryGetComponent<PlacedWorldObject>(out var building) || building.Definition?.Building?.ImpactDamage != true)
                return;
            building.ImpactSpent = true;
            PlaceableRuntime.Changed();
            TogetherSession.QueueHealth(body);
        }
    }

    internal sealed class BuildingPose
    {
        public float X;
        public float Y;
        public float Angle;
        public float VelocityX;
        public float VelocityY;
        public float AngularVelocity;

        internal bool IsValid => PlaceableRuntime.IsFinite(X) && PlaceableRuntime.IsFinite(Y) &&
            PlaceableRuntime.IsFinite(Angle) && PlaceableRuntime.IsFinite(VelocityX) &&
            PlaceableRuntime.IsFinite(VelocityY) && PlaceableRuntime.IsFinite(AngularVelocity);

        internal bool DiffersFrom(Rigidbody2D body)
        {
            Vector2 position = body.position;
            Vector2 velocity = body.velocity;
            return Mathf.Abs(X - position.x) > 0.01f || Mathf.Abs(Y - position.y) > 0.01f ||
                Mathf.Abs(Mathf.DeltaAngle(Angle, body.rotation)) > 0.5f ||
                Mathf.Abs(VelocityX - velocity.x) > 0.02f || Mathf.Abs(VelocityY - velocity.y) > 0.02f ||
                Mathf.Abs(AngularVelocity - body.angularVelocity) > 0.5f;
        }
    }
}
