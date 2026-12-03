using System;
using System.Collections;
using ScavLib.bootstrap;
using ScavLib.compat.casmp;
using UnityEngine;

namespace ScavLib.development
{
    internal static class DebugStartup
    {
        internal static void Begin()
        {
            var args = Environment.GetCommandLineArgs();
            if (Array.IndexOf(args, "-sla-quick-test") >= 0) DevelopmentHost.Run(TestPresentation());
            int index = Array.IndexOf(args, "-sla-dev-start");
            if (index < 0) return;
            string mode = index + 1 < args.Length ? args[index + 1].ToLowerInvariant() : "";
            if (mode != "world" && mode != "tutorial" && mode != "sandbox")
            {
                ScavLibPlugin.Log.LogWarning("[ScavLib] Use -sla-dev-start world, tutorial or sandbox.");
                return;
            }
            DevelopmentHost.Run(Enter(mode));
        }

        private static IEnumerator TestPresentation()
        {
            AudioListener.volume = 0f;
            Application.runInBackground = true;
            yield return null;
            Screen.SetResolution(1280, 720, FullScreenMode.Windowed);
            AudioListener.volume = 0f;
        }

        private static IEnumerator Enter(string mode)
        {
            float deadline = Time.realtimeSinceStartup + 30f;
            while (!PreRunScript.instance)
            {
                if (Time.realtimeSinceStartup >= deadline)
                {
                    ScavLibPlugin.Log.LogWarning("[ScavLib] Debug startup did not reach the main menu.");
                    yield break;
                }
                yield return null;
            }
            yield return null;

            if (TogetherSession.IsRunning || WorldGeneration.world)
            {
                ScavLibPlugin.Log.LogWarning("[ScavLib] Debug startup skipped because a session has already started.");
                yield break;
            }
            if (SaveSystem.HasSave())
            {
                ScavLibPlugin.Log.LogWarning("[ScavLib] Debug startup skipped because a single-player save exists.");
                yield break;
            }

            var menu = PreRunScript.instance;
            if (!menu) yield break;
            if (mode != "world") menu.StartTutorial();
            else
            {
                // StartRun checks the tutorial flag synchronously before scheduling the scene load.
                const string tutorialFlag = "didbasiccourse";
                bool hadFlag = PlayerPrefs.HasKey(tutorialFlag);
                int previous = PlayerPrefs.GetInt(tutorialFlag);
                try
                {
                    PlayerPrefs.SetInt(tutorialFlag, 1);
                    menu.StartRun();
                }
                finally
                {
                    if (hadFlag) PlayerPrefs.SetInt(tutorialFlag, previous);
                    else PlayerPrefs.DeleteKey(tutorialFlag);
                }
            }
            ScavLibPlugin.Log.LogInfo($"[ScavLib] Debug startup requested the native {mode}.");
            if (mode != "sandbox") yield break;

            deadline = Time.realtimeSinceStartup + 60f;
            while (!TutorialHandler.main || !PlayerCamera.main || !PlayerCamera.main.body ||
                !WorldGeneration.world || !WorldGeneration.world.worldExists || WorldGeneration.world.generatingWorld)
            {
                if (Time.realtimeSinceStartup >= deadline)
                {
                    ScavLibPlugin.Log.LogWarning("[ScavLib] The native sandbox did not reach the tutorial world.");
                    yield break;
                }
                yield return null;
            }
            yield return null;
            var tutorial = TutorialHandler.main;
            int course = TutorialHandler.availableCourses.FindIndex(entry => entry.localeName == "sandbox");
            if (!tutorial || course < 0 || TogetherSession.IsRunning) yield break;
            tutorial.selectedCourse = course;
            tutorial.StartSelectedCourse();
        }
    }
}
