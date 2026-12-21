using System;
using AttachmentSystem.Characters;
using BepInEx.Logging;
using HarmonyLib;
using RootMotion.FinalIK;
using UnityEngine;

namespace OperatorPerformance;

internal static class GearPlacement
{
    private static IKSolver observed;
    private static IKSolver.UpdateDelegate completed;
    private static int placedFrame = -1;

    internal static void Install(Harmony harmony, ManualLogSource log)
    {
        var late = AccessTools.DeclaredMethod(typeof(GearSkinFollower), "LateUpdate");
        var enable = AccessTools.DeclaredMethod(typeof(GearSkinFollower), "OnEnable");
        var disable = AccessTools.DeclaredMethod(typeof(GearSkinFollower), "OnDisable");
        if (late == null || enable == null || disable == null)
        {
            log.LogWarning("Gear callbacks unavailable. Keeping stock equipment updates.");
            return;
        }
        completed = (Action)(() => placedFrame = Time.frameCount);
        // A newly attached item may have missed the last solver event. Rejoin after it subscribes.
        harmony.Patch(enable, postfix: new HarmonyMethod(typeof(GearPlacement), nameof(Disconnect)));
        harmony.Patch(disable, prefix: new HarmonyMethod(typeof(GearPlacement), nameof(Disconnect)));
        harmony.Patch(late, prefix: new HarmonyMethod(typeof(GearPlacement), nameof(NeedsPlacement)));
        log.LogInfo("Local gear placement check ready.");
    }

    private static bool NeedsPlacement(GearSkinFollower __instance)
    {
        // OnEnable subscribes Place to this solver. Keep every solver and arm-clearance
        // pass, including both updates when the pose changes twice in the same frame.
        var solver = __instance._solver;
        if (solver == null)
            return true;
        if (solver.Pointer == observed?.Pointer)
            return placedFrame != Time.frameCount;
        if (__instance._wearer == null || __instance._wearer != GameManager.myPlayerNetworking)
            return true;

        Detach();
        observed = solver;
        observed.OnPostUpdate += completed;
        return true;
    }

    private static void Disconnect(GearSkinFollower __instance)
    {
        if (observed != null && __instance._solver?.Pointer == observed.Pointer)
            Detach();
    }

    internal static void Detach()
    {
        if (observed != null)
            observed.OnPostUpdate -= completed;
        observed = null;
        placedFrame = -1;
    }
}
