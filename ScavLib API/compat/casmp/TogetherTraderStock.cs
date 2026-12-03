using System;
using HarmonyLib;

namespace ScavLib.compat.casmp
{
    internal static class TogetherTraderStock
    {
        private static Action<TraderScript> _publish;

        internal static void Initialize()
        {
            if (!TogetherSession.IsAvailable) return;
            try
            {
                var commit = TogetherSession.Assembly.GetType("Together.TraderCommit", true);
                _publish = TogetherSession.Bind<Action<TraderScript>>(AccessTools.DeclaredMethod(commit, "Publish",
                    new[] { typeof(TraderScript) }));
            }
            catch (Exception ex)
            {
                ScavLibPlugin.Log.LogError($"[ScavLib] Together trader refresh unavailable: {ex.GetBaseException().Message}");
            }
        }

        internal static bool Publish(TraderScript trader)
        {
            if (_publish == null || !TogetherSession.IsRunning || TogetherSession.IsRemoteClient) return false;
            _publish(trader);
            return true;
        }
    }
}
