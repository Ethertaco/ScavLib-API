using System;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using ScavLib.bootstrap;
using ScavLib.mods;
using TrapLib.Patches;

namespace TrapLib;

/// <summary>
/// ScavLib feature-module entry point for the trap framework. Discovered
/// reflectively by <c>ScavLibModuleHost</c> via the <c>ScavLib*.dll</c> glob,
/// which is why the assembly is named <c>ScavLib.Traps.dll</c> and this type
/// is <c>public</c> with a parameterless ctor.
///
/// <para>Replaces the original <c>TrapLibPlugin.Awake</c>: the trap library is
/// no longer its own BepInEx plugin, so all bootstrap work (log/flag seeding,
/// patch application, lifecycle registration) moves here and runs during
/// <c>ScavLibPlugin.Awake</c> — well before any <c>TrapBase.Start</c> can run.</para>
/// </summary>
public sealed class TrapsModule : IScavLibModule
{
    public string Name => "Traps";

    /// <summary>Feature layer: core infrastructure is 0; traps sit above it.</summary>
    public int Order => 100;

    public void Init(ScavLibModuleContext ctx)
    {
        TrapLibPlugin.Log = ctx.Log;
        // ── 2. Apply attribute-based patches in THIS assembly only.
        // PatchAll(Assembly) — not PatchAll() — so we never sweep up
        // ScavLib core patch types that the host already applied. ──
        try
        {
            ctx.Harmony.PatchAll(Assembly.GetExecutingAssembly());
        }
        catch (Exception ex)
        {
            ctx.ReportStatus("Traps_Patches", false, ex.Message);
            ctx.Log.LogError($"[Traps] PatchAll failed: {ex}");
        }

        try
        {
            BuildingEntityPatch.Apply(ctx.Harmony);
        }
        catch (Exception ex)
        {
            ctx.ReportStatus("Traps_BuildingEntityPatch", false, ex.Message);
            ctx.Log.LogError($"[Traps] BuildingEntityPatch.Apply failed: {ex}");
        }

        // ── 3. Register with ScavLib's lifecycle. TrapDistributor's
        // OnLayerLoaded / OnWorldDestroyed get auto-subscribed to the
        // EventBus by ModRegistry — no manual EventBus.Register needed. ──
        ModRegistry.Register(
            new ModInfo(
                "Traps",
                "1.1.2",
                "Custom trap framework: world-gen integration, zone effects, MP-aware.",
                "MLSLi (vertigo)"),
            new TrapDistributor());

        // i18n: TrapLib itself ships zero CN entries — every translation comes
        // from downstream trap mods either through TrapConfig.FullNameCn
        // (legacy fallback handled by TrapLocale.Resolve) or via
        // LocaleManager.RegisterItem / RegisterString. No AutoRegister call
        // is needed at the framework level.

        ctx.ReportStatus("Traps", true);
        ctx.Log.LogInfo("Traps module loaded.");
    }
}

/// <summary>Shared logging for the Traps module.</summary>
internal static class TrapLibPlugin
{
    internal static ManualLogSource Log;
}
