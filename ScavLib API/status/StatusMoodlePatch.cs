using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using ScavLib.assets;
using ScavLib.compat.ccl;
using UnityEngine;
using UnityEngine.UI;

namespace ScavLib.status
{
    [HarmonyPatch(typeof(MoodleManager), "AddAllMoodles")]
    [HarmonyAfter(CclContentBackend.PluginGuid)]
    internal static class StatusMoodlePatch
    {
        private static readonly FieldInfo CutsceneActive = AccessTools.Field(typeof(WorldGeneration), "cutsceneActive");
        private static readonly ConditionalWeakTable<MoodleManager, BarState> Bars =
            new ConditionalWeakTable<MoodleManager, BarState>();

        private static void Prefix(MoodleManager __instance, Body ___body)
        {
            var bar = Bars.GetValue(__instance, _ => new BarState());
            bar.Side.Clear();
            bar.Current.Clear();
            var world = WorldGeneration.world;
            if (world == null || (bool?)CutsceneActive?.GetValue(world) == true ||
                __instance.backgroundIcons == null || __instance.backgroundIcons.Length == 0)
            {
                bar.Previous.Clear();
                return;
            }

            if (bar.Body != ___body) bar.Previous.Clear();
            bar.Body = ___body;
            StatusRuntime.CollectPresentations(___body, bar.Active, wounds: false);
            foreach (var status in bar.Active)
            {
                var effect = status.Effect;
                var moodle = effect.Moodle.Resolve(bar.Body, status.Limb, status.Seconds, status.Data);
                string key = effect.IconKey;
                string title = moodle.Title;
                if (status.Limb)
                {
                    key += "limb/" + status.Limb.name + "/";
                    title += " (" + status.Limb.shortName + ")";
                }
                Render(__instance, bar, new Presentation(key, title, moodle, effect.Intensity));
            }
            bar.Active.Clear();
            foreach (var notice in MoodleNotices.Active(___body))
                Render(__instance, bar, new Presentation(notice.Id, notice.Moodle.Title, notice.Moodle, 0));
        }

        private static void Postfix(MoodleManager __instance)
        {
            if (!Bars.TryGetValue(__instance, out var bar)) return;
            var previous = bar.Previous;
            bar.Previous = bar.Current;
            bar.Current = previous;
            bar.Current.Clear();
        }

        private static void Render(MoodleManager manager, BarState bar, Presentation entry)
        {
            if (entry.Moodle.Sidebar) bar.Side.Add(entry);
            else AddMoodle(manager, bar, entry);
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var count = AccessTools.Field(typeof(MoodleManager), "moodleCount");
            var main = AccessTools.Field(typeof(MoodleManager), "mainCount");
            for (int i = 0; i < code.Count - 4; i++)
            {
                if (code[i].opcode != OpCodes.Ldarg_0 || !Equals(code[i + 1].operand, count) ||
                    code[i + 2].opcode != OpCodes.Ldarg_0 || !Equals(code[i + 3].operand, main) ||
                    code[i + 4].opcode != OpCodes.Sub) continue;
                var load = new CodeInstruction(OpCodes.Ldarg_0);
                load.labels.AddRange(code[i].labels);
                code[i].labels.Clear();
                // The original summary must count custom secondary icons along with its own.
                code.InsertRange(i, new[] { load, CodeInstruction.Call(typeof(StatusMoodlePatch), nameof(RenderSide)) });
                break;
            }
            return code;
        }

        private static void RenderSide(MoodleManager manager)
        {
            if (!Bars.TryGetValue(manager, out var bar)) return;
            foreach (var entry in bar.Side) AddMoodle(manager, bar, entry);
        }

        private static void AddMoodle(MoodleManager manager, BarState bar, Presentation entry)
        {
            var moodle = entry.Moodle;
            string key = entry.Id;
            Sprite sprite = moodle.Icon;
            var animation = moodle.Animation;
            double started = Time.unscaledTimeAsDouble;
            if (animation != null)
            {
                if (bar.Previous.TryGetValue(key, out var playback) && playback.Animation == animation)
                    started = playback.Started;
                sprite = animation.Frames[animation.FrameIndexAt(Time.unscaledTimeAsDouble - started)].Sprite;
            }
            if (!sprite) return;

            // The native bar reads the dictionary once when building its Image.
            int child = manager.moodles.childCount;
            bool hadIcon = manager.icons.TryGetValue(key, out var previous);
            manager.icons[key] = sprite;
            try
            {
                manager.AddMoodle(Math.Min(moodle.Severity ?? entry.Intensity, manager.backgroundIcons.Length - 1),
                    key, entry.Title, moodle.Description, critical: moodle.Glow, chippedOnly: moodle.ChippedOnly);
            }
            finally
            {
                if (hadIcon) manager.icons[key] = previous;
                else manager.icons.Remove(key);
            }

            if (animation != null && manager.moodles.childCount > child)
            {
                // The bar replaces its GameObjects twice per second. Carry playback time across those replacements.
                bar.Current[key] = (animation, started);
                var image = manager.moodles.GetChild(child).GetChild(0).GetComponent<Image>();
                image.gameObject.AddComponent<StatusMoodleAnimation>().Bind(image, animation, started);
            }
        }

        private readonly struct Presentation
        {
            internal readonly string Id, Title;
            internal readonly StatusMoodle Moodle;
            internal readonly int Intensity;

            internal Presentation(string id, string title, StatusMoodle moodle, int intensity)
            { Id = id; Title = title; Moodle = moodle; Intensity = intensity; }
        }

        private sealed class BarState
        {
            internal Body Body;
            internal readonly List<StatusRuntime.ActivePresentation> Active = new List<StatusRuntime.ActivePresentation>();
            internal readonly List<Presentation> Side = new List<Presentation>();
            internal Dictionary<string, (SpriteAnimation Animation, double Started)> Previous =
                new Dictionary<string, (SpriteAnimation, double)>(StringComparer.Ordinal);
            internal Dictionary<string, (SpriteAnimation Animation, double Started)> Current =
                new Dictionary<string, (SpriteAnimation, double)>(StringComparer.Ordinal);
        }
    }

    internal sealed class StatusMoodleAnimation : MonoBehaviour
    {
        private Image _image;
        private SpriteAnimation _animation;
        private double _started;

        internal void Bind(Image image, SpriteAnimation animation, double started)
        {
            _image = image;
            _animation = animation;
            _started = started;
        }

        private void LateUpdate()
        {
            var frame = _animation.FrameIndexAt(Time.unscaledTimeAsDouble - _started);
            var sprite = _animation.Frames[frame].Sprite;
            if (!sprite || sprite == _image.sprite) return;
            _image.sprite = sprite;
            _image.SetNativeSize();
        }
    }

    [HarmonyPatch(typeof(WorldGeneration), "Update")]
    internal static class StatusClockPatch
    {
        private static void Postfix(WorldGeneration __instance) => StatusRuntime.TickClock(__instance);
    }

    [HarmonyPatch(typeof(Body), "FixedUpdate")]
    internal static class DeadBodyStatusPatch
    {
        private static void Postfix(Body __instance)
        {
            StatusRuntime.Prune(__instance);
        }
    }
}
