using BepInEx.Logging;
using HarmonyLib;
using Mirror;
using UnityEngine;
using UnityEngine.UI;

namespace OperatorPerformance;

internal static class HiddenMenuClipping
{
    private static ManualLogSource log;
    private static bool logged;

    internal static void Install(Harmony harmony, ManualLogSource logger)
    {
        log = logger;
        var method = AccessTools.Method(typeof(RectMask2D), nameof(RectMask2D.PerformClipping));
        if (method == null)
        {
            log.LogWarning("Menu clipping hook unavailable. Using stock clipping.");
            return;
        }

        harmony.Patch(method, prefix: new HarmonyMethod(typeof(HiddenMenuClipping), nameof(BeforeClipping)));
        log.LogInfo("Hidden menu clipping optimization ready for disconnected menus and offline play.");
    }

    private static bool BeforeClipping(RectMask2D __instance)
    {
        int targets = __instance.m_MaskableTargets.Count;
        if (targets < 128 || __instance.m_ClipTargets.Count != 0)
            return true;

        Canvas canvas = __instance.Canvas;
        if (canvas == null || canvas.isActiveAndEnabled || canvas.name != "MainCanvas")
            return true;

        if ((NetworkClient.active || NetworkServer.active) && !AttachmentCleanup.IsOfflineSession())
            return true;

        Transform parent = canvas.transform.parent;
        if (parent == null || parent.name != "PlayMenu")
            return true;

        // A different canvas in this hierarchy may still display the clipped graphics.
        foreach (var ancestor in __instance.GetComponentsInParent<Canvas>(false))
            if (ancestor.isActiveAndEnabled)
                return true;
        foreach (var descendant in __instance.GetComponentsInChildren<Canvas>(false))
            if (descendant.isActiveAndEnabled)
                return true;

        // Reapply clipping and softness when the menu becomes visible again.
        __instance.m_ForceClip = true;
        if (!logged)
        {
            logged = true;
            log.LogInfo($"Skipped a hidden menu clipping pass for {targets} widgets.");
        }
        return false;
    }

}
