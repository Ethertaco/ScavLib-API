using System;
using System.Collections;
using ScavLib.development;
using UnityEngine;

namespace ScavLib.bootstrap
{
    /// <summary>Runs services that need a tick across Unity scenes.</summary>
    internal sealed class DevelopmentHost : MonoBehaviour
    {
        private static DevelopmentHost _instance;

        internal static void Spawn()
        {
            EnsureHost();
            DebugStartup.Begin();
        }

        private static DevelopmentHost EnsureHost()
        {
            if (_instance) return _instance;
            var instance = new GameObject("ScavLibDevelopmentHost");
            DontDestroyOnLoad(instance);
            return _instance = instance.AddComponent<DevelopmentHost>();
        }

        internal static Coroutine Run(IEnumerator routine)
        {
            if (routine == null) throw new ArgumentNullException(nameof(routine));
            content.HotReload.RequireMainThread();
            return EnsureHost().StartCoroutine(routine);
        }

        internal static void Stop(Coroutine routine)
        {
            content.HotReload.RequireMainThread();
            if (_instance && routine != null) _instance.StopCoroutine(routine);
        }

        private void Update()
        {
            minigame.Minigames.Tick();
            save.ModSave.Tick();
            content.HotReload.Tick();
            compat.casmp.TogetherMessages.Tick();
            network.ModNetwork.Tick();
            config.RoomSettings.Tick();
            config.ModRunSettings.Tick();
            compat.casmp.TogetherRoomSync.Tick();
            assets.BodyAnimations.Tick();
            compat.casmp.TogetherBodyAnimations.Tick();
            RuntimeWatches.Tick();
        }

        private void OnGUI() => RuntimeWatches.Draw();
    }
}
