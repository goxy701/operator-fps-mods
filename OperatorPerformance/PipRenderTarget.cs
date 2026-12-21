using System;
using BepInEx.Logging;
using HarmonyLib;
using UltimateScopes;
using UnityEngine;
using Object = UnityEngine.Object;

namespace OperatorPerformance;

internal static class PipRenderTarget
{
    private const int StockSize = 1024;
    private const int FitSize = 640;
    // Keep at least 1.35 source pixels per projected lens pixel.
    private const float MaxLensPixels = FitSize / 1.35f;
    private static ManualLogSource log;
    private static int textureProperty;
    private static RenderTexture original;
    private static RenderTexture fitted;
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

        var descriptor = source.descriptor;
        descriptor.width = FitSize;
        descriptor.height = FitSize;
        fitted = new RenderTexture(descriptor)
        {
            name = "OPERATOR screen-fit scope",
            // Unity's scene asset sweep runs before the first optic uses this target.
            hideFlags = HideFlags.DontUnloadUnusedAsset,
            filterMode = source.filterMode,
            wrapMode = source.wrapMode,
            anisoLevel = source.anisoLevel,
        };
        if (!fitted.Create())
        {
            Dispose();
            return;
        }
        original = source;
        log.LogInfo($"Prepared a {FitSize}x{FitSize} scope target during loadout initialization.");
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
            IsElectronic(scope.ScopeSpecification.name))
            return;
        aiming = scope;
        aimingFrame = Time.frameCount;
    }

    private static bool IsElectronic(string name) =>
        name.Contains("thermal", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("reap", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("nvg", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("ecoti", StringComparison.OrdinalIgnoreCase);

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
            Camera main = Camera.main;
            if (camera == null || main == null || __instance.LensRenderer == null || keepFullSize == __instance ||
                (!camera.enabled && active != __instance) ||
                (camera.targetTexture != original && camera.targetTexture != fitted))
                return;

            float pixels = ScopeFOVHelper.GetRendererViewportHeight(main, __instance.LensRenderer) * main.pixelHeight;
            if (!float.IsFinite(pixels) || pixels <= 0 || pixels > MaxLensPixels)
            {
                if (active == __instance)
                {
                    ReleaseOptic(__instance);
                    keepFullSize = __instance;
                }
                return;
            }

            if (camera.targetTexture == fitted)
                return;

            active = __instance;
            __instance.SetOutputRenderTexture(fitted);
            if (Shader.GetGlobalTexture(textureProperty) == original)
                Shader.SetGlobalTexture(textureProperty, fitted);
            if (!logged)
            {
                logged = true;
                log.LogInfo($"Stock PiP cadence at {FitSize}x{FitSize} for a {pixels:0}px lens, with the stock HDR format and reticle.");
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

        if (active.DualRenderCamera != null && active.DualRenderCamera.targetTexture == fitted)
            active.SetOutputRenderTexture(original);
        if (Shader.GetGlobalTexture(textureProperty) == fitted)
            Shader.SetGlobalTexture(textureProperty, original);
        active = null;
    }

    internal static void Dispose()
    {
        if (active != null)
            ReleaseOptic(active);
        if (fitted != null)
        {
            fitted.hideFlags = HideFlags.None;
            fitted.Release();
            Object.Destroy(fitted);
            fitted = null;
        }
        original = null;
    }
}
