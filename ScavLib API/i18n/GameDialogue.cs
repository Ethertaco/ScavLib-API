using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace ScavLib.i18n
{
    public readonly struct DialogueLine
    {
        public Talker Speaker { get; }
        public string Id { get; }
        public string Text { get; }

        internal DialogueLine(Talker speaker, string id, string text) { Speaker = speaker; Id = id; Text = text; }
    }

    /// <summary>Uses and observes the native dialogue system.</summary>
    public static class GameDialogue
    {
        private sealed class Observation { internal DialogueLine Line; }
        private sealed class Identifier { internal string Key; }
        private static readonly ConditionalWeakTable<Talker, Observation> Lines = new ConditionalWeakTable<Talker, Observation>();
        private static readonly ConditionalWeakTable<List<string>, Identifier> Ids = new ConditionalWeakTable<List<string>, Identifier>();
        private static readonly ConditionalWeakTable<Transform, Talker> Electronics = new ConditionalWeakTable<Transform, Talker>();
        private static DialogueLine _last;

        /// <summary>Reads the last accepted line, optionally restricted to one speaker.</summary>
        public static bool TryGetLast(out DialogueLine line, Talker speaker = null)
        {
            line = ReferenceEquals(speaker, null) ? _last : Lines.TryGetValue(speaker, out var stored) ? stored.Line : default;
            return line.Text != null;
        }

        /// <summary>Displays a native electronic line at a live object's position.</summary>
        public static bool TrySpeakElectronic(Transform device, string text, AudioClip voice = null)
        {
            var source = PlayerCamera.main?.body?.talker;
            if (!device || !device.gameObject.activeInHierarchy || !source || string.IsNullOrWhiteSpace(text)) return false;
            if (!Electronics.TryGetValue(device, out var speaker) || !speaker)
            {
                Electronics.Remove(device);
                // The player prefab can provide a text component directly without a separate text prefab.
                var template = source.text ? source.text : source.textPrefab?.GetComponent<TMPro.TextMeshPro>();
                if (!template) return false;
                var node = new GameObject("SLA electronic dialogue");
                node.transform.SetParent(device, false);
                speaker = node.AddComponent<Talker>();
                speaker.text = Object.Instantiate(template, node.transform, true);
                speaker.talkTimeMult = source.talkTimeMult;
                Electronics.Add(device, speaker);
            }
            speaker.StartCoroutine(SpeakAfterStart(speaker, text, voice));
            return true;
        }

        private static IEnumerator SpeakAfterStart(Talker speaker, string text, AudioClip voice)
        {
            yield return null;
            if (!speaker || !speaker.text) yield break;
            speaker.talkSoundCustom = voice;
            speaker.Talk(text);
        }

        [HarmonyPatch]
        internal static class ObserveDialogue
        {
            [HarmonyPostfix]
            [HarmonyPatch(typeof(Locale), nameof(Locale.GetCharacter), new[] { typeof(string), typeof(int) })]
            private static void RememberId(string __0, List<string> __result)
            {
                if (__result != null) Ids.GetOrCreateValue(__result).Key = __0;
            }

            [HarmonyPrefix]
            [HarmonyPatch(typeof(Talker), nameof(Talker.Talk), new[] { typeof(List<string>), typeof(Limb), typeof(bool), typeof(bool) })]
            private static void BeforeTalk(string ___currentString, float ___timeSinceTalked, out (string Text, float Time) __state) =>
                __state = (___currentString, ___timeSinceTalked);

            [HarmonyPostfix]
            [HarmonyPatch(typeof(Talker), nameof(Talker.Talk), new[] { typeof(List<string>), typeof(Limb), typeof(bool), typeof(bool) })]
            private static void AfterTalk(Talker __instance, List<string> __0, string ___currentString, float ___timeSinceTalked,
                bool __runOriginal, (string Text, float Time) __state)
            {
                if (!__runOriginal || string.IsNullOrEmpty(___currentString) || ___timeSinceTalked != 0f ||
                    (__state.Time == 0f && __state.Text == ___currentString)) return;
                string id = __0 != null && Ids.TryGetValue(__0, out var label) ? label.Key : null;
                Lines.GetOrCreateValue(__instance).Line = _last = new DialogueLine(__instance, id, ___currentString);
            }
        }
    }
}
