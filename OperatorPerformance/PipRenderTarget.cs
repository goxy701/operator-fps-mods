using System;
using AttachmentSystem.Weapons;
using OperatorFlatScopes;
using BepInEx.Logging;
using HarmonyLib;
using UltimateScopes;
using UnityEngine;
using Object = UnityEngine.Object;

namespace OperatorPerformance;

internal static class PipRenderTarget
{
    private const int StockSize = 1024;
    private const int FitSize = 672;
    private const int SmallSize = 512;
    private const int LargeSize = 800;
    // Keep at least 1.35 source pixels per projected lens pixel.
    private const float Oversample = 1.35f;
    private static ManualLogSource log;
    private static int textureProperty;
    private static RenderTexture original;
    private static RenderTexture fitted;
    private static RenderTexture small;
    private static RenderTexture large;
    private static int minimumTier;
    private static ScopeController lastOptic;
    private static int lastHeight;
    private static bool loggedSmall, loggedLarge;
    private static ScopeController active;
    private static ScopeController aiming;
    private static int aimingFrame = -1;
    private static ScopeController keepFullSize;
    private static bool failed;
    private static bool logged;

    internal static void Install(Harmony harmony, ManualLogSource logger)
    {
        log = logger;
        textureProperty = Shader.PropertyToID("_ScopeRenderTexture");
        harmony.Patch(AccessTools.Method(typeof(WeaponAttachmentRoot), nameof(WeaponAttachmentRoot.RebuildView)),
            postfix: new HarmonyMethod(typeof(NativeScopeDisplay), nameof(NativeScopeDisplay.Invalidate)));
        AddHook(harmony, typeof(LoadoutManager), nameof(LoadoutManager.Initialize), nameof(Prepare));
        AddHook(harmony, typeof(ScopeInputSetter), "Update", nameof(FindActiveOptic), Priority.Last);
        AddHook(harmony, typeof(ScopeController), "LateUpdate", nameof(UseScreenFit), Priority.Last);
        AddHook(harmony, typeof(ScopeController), nameof(ScopeController.DisableEffect), nameof(ReleaseOptic));
    }

    private static void AddHook(Harmony harmony, Type type, string originalMethod, string callback, int priority = Priority.Normal)
    {
        var method = AccessTools.Method(type, originalMethod);
        if (method != null)
            harmony.Patch(method, postfix: new HarmonyMethod(typeof(PipRenderTarget), callback) { priority = priority });
    }

    private static void Prepare(LoadoutManager __instance)
    {
        if (failed || fitted != null)
            return;

        var source = __instance.ScopeTexture;
        if (source == null || source.width != StockSize || source.height != StockSize ||
            source.dimension != UnityEngine.Rendering.TextureDimension.Tex2D)
            return;

        fitted = CreateTarget(source, FitSize);
        if (fitted == null)
            return;
        original = source;
        small = CreateTarget(source, SmallSize);
        large = CreateTarget(source, LargeSize);
        log.LogInfo($"Scope targets prepared during loadout initialization. Standard {FitSize}, small {(small == null ? 0 : SmallSize)}, large {(large == null ? 0 : LargeSize)}.");
    }

    private static RenderTexture CreateTarget(RenderTexture source, int size)
    {
        var descriptor = source.descriptor;
        descriptor.width = size;
        descriptor.height = size;
        var target = new RenderTexture(descriptor)
        {
            name = "OPERATOR screen-fit scope",
            // Unity's scene asset sweep runs before the first optic uses this target.
            hideFlags = HideFlags.DontUnloadUnusedAsset,
            filterMode = source.filterMode,
            wrapMode = source.wrapMode,
            anisoLevel = source.anisoLevel,
        };
        if (target.Create())
            return target;
        Object.Destroy(target);
        return null;
    }

    private static void FindActiveOptic(ScopeInputSetter __instance)
    {
        if (failed || fitted == null)
            return;

        var sight = __instance.ads;
        var player = __instance.PlayerNetworking;
        if (sight == null || sight.ClipOn != null ||
            player == null || !player.isOwned || player.nvgsOn ||
            __instance.Weapon == null || player.c_activeWeapon != __instance.Weapon)
            return;

        var scope = __instance.ScopeCamera;
        if (scope == null || !scope.effectActive || scope.ScopeSpecification == null ||
            __instance.NVGScopeObjectiveLens != null || __instance.Weapon.ADS_Fixed?.ads?.ClipOn != null ||
            ScopeProjection.UsesStockDisplay(scope.ScopeSpecification.name) ||
            NativeScopeDisplay.Required(__instance.Weapon, sight))
            return;
        aiming = scope;
        aimingFrame = Time.frameCount;
    }

    private static void UseScreenFit(ScopeController __instance)
    {
        if (failed || fitted == null)
            return;

        try
        {
            if (aimingFrame != Time.frameCount || aiming != __instance)
            {
                ReleaseOptic(__instance);
                return;
            }

            Camera camera = __instance.DualRenderCamera;
            if (camera == null || !camera.enabled || keepFullSize == __instance)
                return;
            Renderer lens = __instance.LensRenderer;
            if (lens == null || !lens.enabled || lens.forceRenderingOff)
                return;
            Camera main = Camera.main;
            if (main == null)
                return;
            var current = camera.targetTexture;
            if (current == null || (current != original && current != fitted && current != small && current != large))
                return;

            int height = main.pixelHeight;
            float pixels = ScopeFOVHelper.GetRendererViewportHeight(main, lens) * height;
            if (!float.IsFinite(pixels) || pixels <= 0f)
            {
                ReleaseOptic(__instance);
                return;
            }
            if (active != null && active != __instance)
                ReleaseOptic(active);

            // Reuse this optic's last fit on re-aim. Sway must not churn render targets.
            if (lastOptic != __instance || lastHeight != height)
            {
                lastOptic = __instance;
                lastHeight = height;
                minimumTier = 0;
            }
            float required = pixels * Oversample;
            var target = small != null && minimumTier <= SmallSize && required <= SmallSize ? small :
                minimumTier <= FitSize && required <= FitSize ? fitted :
                large != null && required <= LargeSize ? large : original;
            if (target == original)
            {
                ReleaseOptic(__instance);
                keepFullSize = __instance;
                return;
            }
            if (current == target)
                return;

            active = __instance;
            minimumTier = target.width;
            __instance.SetOutputRenderTexture(target);
            if (Shader.GetGlobalTexture(textureProperty) == current)
                Shader.SetGlobalTexture(textureProperty, target);
            if (target == small ? !loggedSmall : target == large ? !loggedLarge : !logged)
            {
                if (target == small) loggedSmall = true;
                else if (target == large) loggedLarge = true;
                else logged = true;
                log.LogInfo($"Stock PiP cadence at {target.width}x{target.height} for a {pixels:0}px lens, with the stock HDR format and reticle.");
            }
        }
        catch (Exception error)
        {
            failed = true;
            ReleaseOptic(__instance);
            log.LogWarning($"PiP screen fit disabled after a scope error. {error.Message}");
        }
    }

    private static void ReleaseOptic(ScopeController __instance)
    {
        if (keepFullSize == __instance)
            keepFullSize = null;
        if (active == null || active != __instance)
            return;

        var current = active.DualRenderCamera?.targetTexture;
        if (current != null && (current == fitted || current == small || current == large))
            active.SetOutputRenderTexture(original);
        var global = Shader.GetGlobalTexture(textureProperty);
        if (global != null && (global == fitted || global == small || global == large))
            Shader.SetGlobalTexture(textureProperty, original);
        active = null;
    }

    internal static void Dispose()
    {
        if (active != null)
            ReleaseOptic(active);
        foreach (var target in new[] { small, fitted, large })
        {
            if (target == null)
                continue;
            target.hideFlags = HideFlags.None;
            target.Release();
            Object.Destroy(target);
        }
        original = small = fitted = large = null;
        active = aiming = keepFullSize = lastOptic = null;
        minimumTier = 0;
    }
}
