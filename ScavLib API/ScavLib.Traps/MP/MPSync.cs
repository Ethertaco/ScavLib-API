using System;
using System.Collections;
using System.Collections.Generic;
using ScavLib.compat.casmp;
using UnityEngine;

namespace TrapLib.MP;

/// <summary>World authority and player helpers for traps.</summary>
public static class MPSync
{
    /// <summary>True when running single-player or as the Together host.</summary>
    public static bool IsServerOrSP => !IsClient;

    /// <summary>True when the local game is a remote Together client.</summary>
    public static bool IsClient => TogetherSession.IsRemoteClient;

    /// <summary>Returns living Together player bodies or the local single-player body.</summary>
    public static IEnumerable<Body> AllPlayerBodies => TogetherSession.LivingBodies();

    [Obsolete("The multiplayer session is detected automatically.")]
    public static void Refresh() { }

    [Obsolete("Together manages native health synchronization.")]
    public static void QueueHealthSync(Body body) { }

    /// <summary>Runs a delayed action while the component exists and the local game owns the world.</summary>
    public static void RunAfterDelay(MonoBehaviour host, float delay, Action action)
    {
        if (host != null) host.StartCoroutine(SafeDelayedAction(delay, action));
    }

    private static IEnumerator SafeDelayedAction(float delay, Action action)
    {
        yield return new WaitForSeconds(delay);
        if (IsClient) yield break;
        try { action?.Invoke(); }
        catch (Exception ex)
        {
            TrapLibPlugin.Log?.LogWarning($"[MPSync] Delayed action failed: {ex.Message}");
        }
    }
}
