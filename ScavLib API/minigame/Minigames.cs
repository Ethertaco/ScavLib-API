using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using ScavLib.content;
using UnityEngine;
using UnityEngine.EventSystems;

namespace ScavLib.minigame
{
    /// <summary>Starts registered minigames through the game's single shared runner.</summary>
    public static class Minigames
    {
        private static readonly Dictionary<string, MinigameBuilder.Definition> Definitions =
            new Dictionary<string, MinigameBuilder.Definition>(StringComparer.OrdinalIgnoreCase);
        private static Adapter _active;
        private static MinigameSession _attached;
        private static MinigameBase _attachedRunner;

        public static MinigameSession Current => _active?.Session ?? _attached;
        internal static bool IsManaged(Minigame minigame) => minigame is Adapter;

        internal static ContentRegistrationResult Register(string id, MinigameBuilder.Definition definition)
        {
            if (Definitions.TryGetValue(id, out var existing))
                return ContentRegistrationResult.Failed("minigame", id, definition.Owner,
                    $"The ID is already registered by '{existing.Owner}'.");
            Definitions.Add(id, definition);
            return ContentRegistrationResult.Registered;
        }

        public static bool TryStart(string id, out MinigameSession session) => TryStart(id, null, out session);

        /// <summary>Starts an existing native minigame and attaches a session to that same instance.</summary>
        public static bool TryStartNative(Minigame instance, Item item, out MinigameSession session)
        {
            session = null;
            var runner = MinigameBase.main;
            var body = PlayerCamera.main?.body;
            if (instance == null || !runner || runner.currentMinigame != null || !runner.isActiveAndEnabled ||
                !body || !body.conscious || (instance.NeedsItem() && !item)) return false;
            runner.StartMinigame(instance, item);
            return TryAttach(instance, out session);
        }

        /// <summary>Attaches input and screen helpers to the specified running native instance.</summary>
        public static bool TryAttach(Minigame instance, out MinigameSession session)
        {
            session = null;
            var runner = MinigameBase.main;
            var body = PlayerCamera.main?.body;
            if (instance == null || !runner || !runner.handTransform || !body || !ReferenceEquals(runner.currentMinigame, instance)) return false;
            if (instance is Adapter adapter) { session = adapter.Session; return true; }
            if (_attached?.NativeMinigame != instance)
            {
                CloseAttached();
                _attached = new MinigameSession(instance.GetType().Name, runner, body, runner.currentItem, instance, attached: true);
                _attachedRunner = runner;
            }
            session = _attached;
            return true;
        }

        /// <summary>Returns false when the runner is busy or its player or required item is unavailable.</summary>
        public static bool TryStart(string id, Item item, out MinigameSession session)
        {
            session = null;
            if (_active != null || !Definitions.TryGetValue(id ?? "", out var definition) || (definition.NeedsItem && !item) ||
                !ScavLibPlugin.PatchStatus.TryGetValue(nameof(MinigameEndPatch), out bool patched) || !patched)
                return false;

            var runner = MinigameBase.main;
            var camera = PlayerCamera.main;
            if (!runner || runner.currentMinigame != null || !runner.isActiveAndEnabled ||
                !runner.minigameScreen || !runner.handTransform || !camera || !camera.body || !camera.body.conscious)
                return false;

            var adapter = new Adapter(id, definition, runner, camera.body, item);
            _active = adapter;
            try
            {
                runner.StartMinigame(adapter, item);
                if (!adapter.Started)
                {
                    if (ReferenceEquals(_active, adapter)) _active = null;
                    return false;
                }
                session = adapter.Session;
                adapter.FlushResult();
                return true;
            }
            catch (Exception ex)
            {
                adapter.RecordFailure(ex);
                adapter.FlushResult();
                return false;
            }
        }

        internal static void Tick()
        {
            if (_attached != null)
            {
                if (!_attachedRunner || !ReferenceEquals(_attachedRunner.currentMinigame, _attached.NativeMinigame)) CloseAttached();
            }
            var active = _active;
            if (active == null) return;
            if (!active.Runner || !ReferenceEquals(active.Runner.currentMinigame, active))
                active.Close(MinigameResult.Cancelled);
            else if (!active.Runner.isActiveAndEnabled || !active.Session.Player || !active.Session.Player.conscious ||
                (active.NeedsItem() && !active.Session.Item))
                active.Runner.EndMinigame();
            else
                active.FlushResult();
        }

        [HarmonyPatch(typeof(MinigameBase), "ActiveMinigameUpdate")]
        internal static class AttachedMinigameUpdatePatch
        {
            private static void Postfix(MinigameBase __instance)
            {
                var session = _attached;
                if (session == null || _attachedRunner != __instance ||
                    !ReferenceEquals(__instance.currentMinigame, session.NativeMinigame)) return;

                session.Advance(Time.deltaTime);
                session.ApplyGuide();
                session.ApplyHandSprite();
                if (session.PendingResult.HasValue) __instance.EndMinigame();
            }
        }

        private static void CloseAttached()
        {
            if (_attached == null) return;
            _attached.CloseOwnedScreen();
            var closing = _attached;
            _attached = null;
            _attachedRunner = null;
            closing.NotifyEnded(closing.PendingResult ?? EndReason(closing));
        }

        private static MinigameResult EndReason(MinigameSession session) =>
            !session.Player || !session.Player.conscious || (session.NativeMinigame.NeedsItem() && !session.Item)
                ? MinigameResult.Interrupted : MinigameResult.Cancelled;

        [HarmonyPatch]
        internal static class MinigameInteractionPatch
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.DeclaredMethod(typeof(MinigameBase), "UpdateHandSprite");
                yield return AccessTools.DeclaredMethod(typeof(MinigameBase), "UpdateHandVisuals");
                yield return AccessTools.DeclaredMethod(typeof(MinigameBase), "ActiveMinigameUpdate");
                yield return AccessTools.DeclaredMethod(typeof(PlayerCamera), nameof(PlayerCamera.HandleInput));
            }

            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                foreach (var code in instructions)
                {
                    if (code.operand is MethodInfo method && method.DeclaringType == typeof(Minigame) &&
                        (method.Name == "HandType" || method.Name == "CanExit" || method.Name == "HandRotOffset"))
                    {
                        code.opcode = OpCodes.Call;
                        code.operand = AccessTools.DeclaredMethod(typeof(MinigameInteractionPatch), method.Name);
                    }
                    yield return code;
                }
            }

            private static MinigameSession For(Minigame native) =>
                Current is MinigameSession session && ReferenceEquals(session.NativeMinigame, native) ? session : null;

            private static Minigame.HandSpriteType HandType(Minigame native) => For(native)?.HandOverride ?? native.HandType();
            private static bool CanExit(Minigame native) => For(native)?.ExitOverride ?? native.CanExit();
            private static float HandRotOffset(Minigame native) => For(native)?.RotationOverride ?? native.HandRotOffset();
        }

        [HarmonyPatch(typeof(MinigameBase), nameof(MinigameBase.EndMinigame))]
        internal static class MinigameEndPatch
        {
            private static void Prefix(MinigameBase __instance, out Adapter __state) =>
                __state = __instance.currentMinigame as Adapter;

            private static void Postfix(MinigameBase __instance, Adapter __state)
            {
                if (__state != null) __state.Close(EndReason(__state.Session));
                if (_attachedRunner == __instance) CloseAttached();
            }
        }

        private sealed class Adapter : Minigame
        {
            private readonly MinigameBuilder.Definition _definition;
            internal readonly MinigameSession Session;
            internal readonly MinigameBase Runner;
            internal bool Started { get; private set; }
            private bool _faulted;

            internal Adapter(string id, MinigameBuilder.Definition definition, MinigameBase runner, Body player, Item item)
            {
                _definition = definition;
                Runner = runner;
                Session = new MinigameSession(id, runner, player, item, this);
            }

            public override HandSpriteType HandType() => _definition.Hand;
            public override string GuideLocaleString() => _definition.GuideKey;
            public override bool NeedsItem() => _definition.NeedsItem;
            public override bool CanExit() => _definition.CanExit;
            public override void Start()
            {
                Started = true;
                Invoke(() => _definition.Start?.Invoke(Session));
            }
            public override void PhysicsUpdate(float deltaTime)
            {
                if (_definition.PhysicsUpdate != null) Invoke(() => _definition.PhysicsUpdate(Session, deltaTime));
            }

            public override void Update(List<RaycastResult> uiCasts)
            {
                if (_faulted || !Session.IsRunning) return;
                Session.Advance(Time.deltaTime);
                Session.ApplyGuide();
                Session.ApplyHandSprite();
                if (_definition.Update != null) Invoke(() => _definition.Update(Session, uiCasts));
            }

            private void Invoke(Action callback)
            {
                if (!Session.IsRunning || _faulted) return;
                try { callback(); }
                catch (Exception ex) { RecordFailure(ex); }
            }

            internal void RecordFailure(Exception error)
            {
                _faulted = true;
                ScavLibPlugin.Log.LogError($"[ScavLib] Minigame '{Session.Id}' failed: {error}");
            }

            internal void FlushResult()
            {
                if (!_faulted && !Session.PendingResult.HasValue) return;
                if (Runner && ReferenceEquals(Runner.currentMinigame, this))
                    Runner.EndMinigame();
                else
                    Close(MinigameResult.Cancelled);
            }

            internal void Close(MinigameResult fallback)
            {
                if (Session.Result.HasValue) return;
                Session.CloseOwnedScreen();
                if (ReferenceEquals(_active, this)) _active = null;
                MinigameResult result = _faulted ? MinigameResult.Failed : Session.PendingResult ?? fallback;
                Session.NotifyEnded(result);
                try { _definition.End?.Invoke(Session, result); }
                catch (Exception ex) { RecordFailure(ex); }
            }
        }
    }
}
