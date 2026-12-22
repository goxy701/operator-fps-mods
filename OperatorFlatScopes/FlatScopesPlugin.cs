using System;
using System.Collections.Generic;
using AttachmentSystem.Weapons;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UltimateScopes;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;
using Object = UnityEngine.Object;
using RenderCameras = Il2CppSystem.Collections.Generic.List<UnityEngine.Camera>;
using RenderCallback = Il2CppSystem.Action<UnityEngine.Rendering.ScriptableRenderContext,
    Il2CppSystem.Collections.Generic.List<UnityEngine.Camera>>;

namespace OperatorFlatScopes;

[BepInPlugin(Id, "Clear Sights", "0.6.32")]
[BepInProcess("OPERATOR.exe")]
public sealed class FlatScopesPlugin : BasePlugin
{
    private const string Id = "local.operator.flatscopes";
    private const float MagnifiedAdsThreshold = 0.8f;

    private static ManualLogSource log;
    private static ConfigEntry<bool> enabled;
    private static ReflexReticleOverlay reflexOverlay;
    private static readonly HashSet<int> loggedStockOptics = new();
    private static Il2CppStructArray<RaycastHit> cameraHits;
    private static ScopeInputSetter aiming;
    private static int aimingFrame = -1;
    private static bool aimingUsesRelay;
    private static int appliedFrame = -1;
    private static Renderer framedLens;
    private static int sensorFrame = -1;
    private static float sensorFov, sensorAspect;
    private static bool failed;

    private static Camera viewCamera;
    private static Camera scopeCamera;
    private static Renderer scopeLens;
    private static float originalFov;
    private static Vector3 originalLocalPosition;
    private static Quaternion originalLocalRotation;
    private static bool restoreRotation;
    private static Matrix4x4 originalView;
    private static bool restoreCustomView;
    private static bool scopeCameraWasEnabled;
    private static bool lensWasEnabled;
    private static Weapon cachedWeapon;
    private static ADS cachedSight;
    private static AttachmentOptic cachedOptic;
    private static ScopeController cachedScope;
    private static int cachedSightFrame = -1;
    private static bool cachedRelay;
    private static Renderer nativeRelayReticle;
    private static HWSReticleBrightness relaySight;
    private static float reticleHeight;
    private static readonly List<Renderer> weaponSilhouette = new();
    private static ScopeInputSetter preparedRelay;
    private static ADS preparedFrontSight;
    private static HWSReticleBrightness preparedReticle;
    private static Texture2D preparedArtwork;
    private static int preparedRelayFrame = -1;
    private static readonly List<Renderer> suppressedRenderers = new();
    private static int suppressionFrame = -1;
    private static WeaponAttachment supportMount;
    private static readonly List<Renderer> opticRenderers = new();
    private static readonly List<Renderer> hiddenOpticRenderers = new();

    private static Canvas reticleCanvas;
    private static RawImage reticle;
    private static ScopeController loggedScope;
    private static float loggedMagnification;
    private Harmony harmony;
    private RenderCallback beginRender;
    private RenderCallback endRender;

    public override void Load()
    {
        log = Log;
        enabled = Config.Bind("Scopes", "Enabled", true,
            "Use one fullscreen view for conventional magnified optics in supported sessions.");
        var sightModels = Config.Bind("Scopes", "UnmagnifiedModels", SightModelAppearance.Stock,
            "Appearance of optic bodies and supports while aiming.");
        var fadeHeld = Config.Bind("Scopes", "FadeHeldOptics", false,
            "Use the shared body opacity for mounted optics and their supports while holding a weapon outside ADS.");
        var privateCoop = Config.Bind("Scopes", "PrivateCoop", false,
            "Allow Clear Sights in a private or friends-only PvE lobby after every player opts in and matches the same installed mods.");
        var allLobbies = Config.Bind("Scopes", "AllLobbies", false,
            "Enable local optics in public and private multiplayer. Confirm everyone uses the same mods yourself. Overrides PrivateCoop.");
        var sightOpacity = Config.Bind("Scopes", "UnmagnifiedOpacity", 60, new ConfigDescription(
            "Shared body opacity for held optics, translucent sights, magnifiers, and picture-in-picture scope housings.",
            new AcceptableValueRange<int>(1, 100)));
        reflexOverlay = new ReflexReticleOverlay(Log);
        harmony = new Harmony(Id);
        try
        {
            harmony.Patch(AccessTools.Method(typeof(ScopeInputSetter), "Update"),
                postfix: new HarmonyMethod(typeof(FlatScopesPlugin), nameof(ReadActiveOptic)));
            harmony.Patch(AccessTools.Method(typeof(ScopeController), "LateUpdate"),
                postfix: new HarmonyMethod(typeof(FlatScopesPlugin), nameof(RenderFlatScope)));

            beginRender = DelegateSupport.ConvertDelegate<RenderCallback>(
                new Action<ScriptableRenderContext, RenderCameras>(BeforeRender));
            endRender = DelegateSupport.ConvertDelegate<RenderCallback>(
                new Action<ScriptableRenderContext, RenderCameras>(AfterRender));
            RenderPipelineManager.beginContextRendering += beginRender;
            RenderPipelineManager.endContextRendering += endRender;
            UnmagnifiedSightModels.Install(harmony, sightModels, fadeHeld, sightOpacity, Log);
            PrivateCoop.Install(harmony, privateCoop, allLobbies, Log);
            ScopeSettingsMenu.Install(harmony, enabled, sightModels, fadeHeld, sightOpacity, privateCoop, allLobbies, Log);
        }
        catch
        {
            Unload();
            throw;
        }

        Log.LogInfo($"Clear Sights ready. Full-screen zoom {enabled.Value}, private co-op {privateCoop.Value}, all lobbies {allLobbies.Value}.");
    }

    public override bool Unload()
    {
        if (beginRender is not null)
            RenderPipelineManager.beginContextRendering -= beginRender;
        if (endRender is not null)
            RenderPipelineManager.endContextRendering -= endRender;
        harmony?.UnpatchSelf();
        ScopeSettingsMenu.Remove();
        RestoreCamera();
        RestoreSuppressedRenderers();
        UnmagnifiedSightModels.Dispose();
        reflexOverlay?.Dispose();
        if (reticleCanvas != null)
            Object.Destroy(reticleCanvas.gameObject);
        return true;
    }

    private static void ReadActiveOptic(ScopeInputSetter __instance)
    {
        if (appliedFrame != Time.frameCount && (viewCamera != null || hiddenOpticRenderers.Count > 0))
            RestoreCamera();
        if (suppressionFrame != Time.frameCount)
            RestoreSuppressedRenderers();
        if (failed || !enabled.Value)
            return;

        try
        {
            ADS sight = __instance.ads;
            PlayerNetworking player = __instance.PlayerNetworking;
            Weapon weapon = __instance.Weapon;
            if (sight == null || player == null || !player.isOwned || weapon == null ||
                player.c_activeWeapon != weapon)
                return;

            bool magnifier = sight.Flip?.IsMagnifier == true;
            bool canAim = CanDrawMagnifiedView(weapon, player);
            // Warm the artwork once, then leave a held, idle magnifier alone.
            if (magnifier && !canAim && preparedRelay == __instance && preparedArtwork != null &&
                weapon.ADS_Fixed?.CurrentAdsAmount <= 0.001f && !sight.Flip.InTransit)
                return;
            if (!magnifier && (!__instance.camEnabled || !canAim))
                return;
            if (!PrivateCoop.AllowsOptics())
                return;
            if (magnifier && !player.nvgsOn)
                PrepareMagnifier(__instance, weapon, sight, canAim);
            if (!__instance.camEnabled || !canAim)
                return;

            // The game can render a magnifier while its separate front sight owns ADS.
            bool relay = __instance.MagnifierInView();
            if (!MagnifierSettled(sight) || (magnifier && !relay))
                return;
            if (!relay && (!sight.IsInADS || !sight._enabled || sight.FlippedAway))
                return;
            aiming = __instance;
            aimingUsesRelay = relay;
            aimingFrame = Time.frameCount;
        }
        catch (Exception error)
        {
            FallBack(error);
        }
    }

    private static void PrepareMagnifier(ScopeInputSetter input, Weapon weapon, ADS sight, bool canAim)
    {
        var scope = input.ScopeCamera;
        if (scope?.ScopeSpecification is not { } spec || ScopeProjection.UsesStockDisplay(spec.name))
            return;
        if (weapon.ADS_Fixed == null)
            return;
        var activeSight = weapon.ADS_Fixed.ads ?? sight;
        if (preparedRelay != input || preparedFrontSight != activeSight ||
            (preparedReticle is not null && (preparedReticle == null || preparedReticle.ReticleRenderer == null)))
        {
            preparedRelay = input;
            preparedFrontSight = activeSight;
            preparedReticle = null;
            var attachment = FindOptic(input, weapon.transform) ?? FindOptic(sight, weapon.transform);
            if (attachment != null && !attachment.IsNVGOptic)
                preparedReticle = FindFrontReticle(weapon, attachment, activeSight);
        }

        if (preparedReticle == null || !preparedReticle.isActiveAndEnabled || preparedReticle.cADS == null ||
            (activeSight != sight && activeSight != preparedReticle.cADS))
            return;
        Texture2D artwork = reflexOverlay.Get(preparedReticle.ReticleRenderer, out bool pending);
        preparedArtwork = artwork;
        preparedRelayFrame = Time.frameCount;
        var lens = scope?.LensRenderer;
        bool aimingOrLeaving = canAim || weapon.ADS_Fixed.CurrentAdsAmount > 0.01f;
        if ((sight.Flip.InTransit || (aimingOrLeaving && sight.Flip.Aimable)) && (artwork != null || pending) &&
            lens != null && lens != preparedReticle.ReticleRenderer && !lens.forceRenderingOff)
        {
            // The animated housing can move through the view without drawing its stock PiP disk.
            SuppressRenderer(lens);
        }
    }

    private static void DrawUnmagnifiedRelay(Camera main)
    {
        var input = preparedRelay;
        if (preparedRelayFrame != Time.frameCount || preparedArtwork == null || preparedReticle == null ||
            input == null || main == null || input.Weapon == null || input.PlayerNetworking == null ||
            input.PlayerNetworking.nvgsOn || input.ads == null || !PrivateCoop.AllowsOptics())
            return;
        ADS front = preparedReticle.cADS;
        var native = preparedReticle.ReticleRenderer;
        var ads = input.Weapon.ADS_Fixed;
        if (front == null || native == null || !native.gameObject.activeInHierarchy ||
            ads == null || (ads.ads != null && ads.ads != front && ads.ads != input.ads))
            return;

        // ADS ownership and the stock renderer can switch before the zoomed frame exists.
        // Keep the front image until RenderFlatScope has actually taken over.
        if (!CanDrawMagnifiedView(input.Weapon, input.PlayerNetworking, input.ads.Flip?.InTransit == true) ||
            (input.ads.Flip is { Aimable: true, InTransit: false } && ads.CurrentAdsAmount < MagnifiedAdsThreshold) ||
            !ReflexInView(ads, main.transform, preparedReticle))
        {
            if (ads.CurrentAdsAmount > 0.001f || ads.IsAiming)
                SuppressRenderer(native);
            return;
        }
        // Leave the actual 1x shader in charge until the flip takes the front window away.
        if (input.ads.Flip is { Aimable: false, InTransit: false } && native.enabled && !native.forceRenderingOff)
            return;
        reticleHeight = reflexOverlay.ProjectedHeight(main, preparedArtwork, 1f);
        EnsureReticle();
        if (TryDrawReticle(preparedArtwork, main, front.SightForward, front.MarkerUp,
            reflexOverlay.Illumination(preparedReticle), 0f))
            SuppressRenderer(native);
    }

    private static void RenderFlatScope(ScopeController __instance)
    {
        if (failed || !enabled.Value || aimingFrame != Time.frameCount || aiming == null || aiming.ScopeCamera != __instance ||
            appliedFrame == Time.frameCount)
            return;

        try
        {
            Camera main = Camera.main;
            Camera secondary = __instance.DualRenderCamera;
            Renderer lens = __instance.LensRenderer;
            ScopeSpecification optic = __instance.ScopeSpecification;
            Weapon weapon = aiming.Weapon;
            if (main == null || secondary == null || main == secondary || secondary.targetTexture == null ||
                lens == null || !lens.enabled || optic == null ||
                weapon == null || !weapon.isOwned || !CanDrawMagnifiedView(weapon, aiming.PlayerNetworking) ||
                !MagnifierSettled(aiming.ads) ||
                !__instance.effectActive ||
                main.orthographic || main.targetTexture != null)
                return;

            if (aiming.PlayerNetworking.nvgsOn)
                return;
            bool thermal = optic.name.Contains("REAP", StringComparison.OrdinalIgnoreCase) ||
                optic.name.Contains("thermal", StringComparison.OrdinalIgnoreCase);
            if (thermal || aiming.ads?.ClipOn != null || weapon.ADS_Fixed?.ads?.ClipOn != null ||
                aiming.NVGScopeObjectiveLens != null || optic.name.Contains("PVS", StringComparison.OrdinalIgnoreCase))
            {
                FrameSensor(main, lens, weapon, thermal);
                return;
            }
            if (optic.MagnificationMax <= 1 || ScopeProjection.UsesStockDisplay(optic.name))
            {
                LogStockOptic(optic);
                return;
            }
            float magnification = __instance.CurrentMagnification;
            float stockFov = main.fieldOfView;
            float scopeFov = ScopeProjection.MagnifiedFov(stockFov, magnification);
            if (!float.IsFinite(scopeFov) || scopeFov < 1)
                return;

            ADS sight = weapon.ADS_Fixed != null && weapon.ADS_Fixed.ads != null ? weapon.ADS_Fixed.ads : aiming.ads;
            bool newSight = cachedWeapon != weapon || cachedSight != sight || cachedScope != __instance ||
                cachedSightFrame != Time.frameCount - 1;
            cachedSightFrame = Time.frameCount;
            if (newSight)
            {
                cachedWeapon = weapon;
                cachedSight = sight;
                cachedScope = __instance;
                cachedOptic = FindOptic(aiming, weapon.transform) ?? FindOptic(aiming.ads, weapon.transform);
            }

            AttachmentOptic attachment = cachedOptic;
            if (attachment != null && attachment.IsNVGOptic)
            {
                LogStockOptic(optic);
                return;
            }
            FlipSightBehavior flip = aiming.ads.Flip;
            bool relay = attachment != null &&
                (aimingUsesRelay || AttachmentOptic.IsRelayEngaged(attachment) ||
                    (flip != null && flip.IsMagnifier && flip.Aimable));
            if (newSight || cachedRelay != relay)
            {
                CacheOpticRenderers(weapon, attachment, sight, relay);
                cachedRelay = relay;
            }

            Texture2D reticleTexture = !relay ? optic.ReticleTexture :
                preparedRelayFrame == Time.frameCount && preparedRelay == aiming && preparedReticle == relaySight
                    ? preparedArtwork : reflexOverlay.Get(nativeRelayReticle as MeshRenderer, out _);
            if (reticleTexture == null || (!relay && reticleTexture.name == "EmptyReticle"))
                return;

            Transform eye = main.transform;
            if (weapon.ADS_Fixed.CurrentAdsAmount < MagnifiedAdsThreshold ||
                !(relay ? ReflexInView(weapon.ADS_Fixed, eye, relaySight) :
                    ScopeReticleInView(weapon.ADS_Fixed, eye, lens, optic, magnification,
                        !newSight && appliedFrame == Time.frameCount - 1)))
            {
                SuppressRenderer(lens);
                if (relay && nativeRelayReticle != null)
                    SuppressRenderer(nativeRelayReticle);
                return;
            }
            // The PiP camera has its own update cadence. Sample the live ADS marker for every optic.
            ADS marker = relay ? relaySight.cADS : aiming.ads;
            Vector3 direction = marker.SightForward;
            Vector3 opticUp = marker.MarkerUp;
            float directionDot = Vector3.Dot(eye.forward, direction);
            if (!float.IsFinite(directionDot) || directionDot <= 0f)
                return;
            reticleHeight = relay ? reflexOverlay.ProjectedHeight(main, reticleTexture, magnification) :
                main.pixelHeight * ScopeProjection.ReticleHeightFraction(optic.ReticleScale, optic.MagnificationMax > optic.MagnificationMin);
            if (!float.IsFinite(reticleHeight) || reticleHeight <= 0)
                return;

            bool lensPose = !weapon.IsReloading && directionDot >= 0.9f;
            Vector3 eyePosition = eye.position;
            Vector3 lensPosition = lens.bounds.center - direction * 0.015f;
            Vector3 renderPosition = lensPose
                ? ClearCameraPosition(eyePosition, lensPosition, aiming.PlayerNetworking.transform, weapon.transform)
                : eyePosition;
            Matrix4x4 defaultView = Matrix4x4.Scale(new Vector3(1f, 1f, -1f)) * eye.worldToLocalMatrix;
            EnsureReticle();
            RestoreCamera();
            viewCamera = main;
            scopeCamera = secondary;
            scopeLens = lens;
            originalFov = stockFov;
            originalLocalPosition = eye.localPosition;
            originalLocalRotation = eye.localRotation;
            originalView = main.worldToCameraMatrix;
            restoreCustomView = originalView != defaultView;
            scopeCameraWasEnabled = secondary.enabled;
            lensWasEnabled = lens.enabled;

            main.fieldOfView = scopeFov;
            // HDRP uses the camera transform position separately from the view matrix.
            if (renderPosition != eyePosition)
                eye.position = renderPosition;
            Matrix4x4 scopedView = originalView * Matrix4x4.Translate(eyePosition - renderPosition);
            // Preserve free reticle movement, then follow just enough to keep it in the high-zoom view.
            if (magnification >= 4f && lensPose && TryFrameReticle(scopedView, direction, scopeFov, main.aspect, out Quaternion correction))
            {
                var flipZ = Matrix4x4.Scale(new Vector3(1f, 1f, -1f));
                scopedView = flipZ * Matrix4x4.Rotate(correction) * flipZ * scopedView;
                eye.rotation *= Quaternion.Inverse(correction);
                restoreRotation = true;
            }
            main.worldToCameraMatrix = scopedView;
            Color illumination = relay ? reflexOverlay.Illumination(relaySight) : Color.white;
            float lowZoomFit = 0f;
            if (!relay && optic.MagnificationMax > optic.MagnificationMin)
            {
                float zoom = Mathf.InverseLerp(optic.MagnificationMin, optic.MagnificationMax, magnification);
                lowZoomFit = Mathf.Clamp01((0.75f - zoom) * 4f);
            }
            if (!TryDrawReticle(reticleTexture, main, direction, opticUp, illumination, lowZoomFit))
            {
                RestoreCamera();
                return;
            }
            secondary.enabled = false;
            lens.enabled = false;
            HideOpticGeometry();
            appliedFrame = Time.frameCount;

            if (loggedScope != __instance || Math.Abs(magnification - loggedMagnification) >= 0.5f)
            {
                CameraFPS limiter = aiming.cameraFPS;
                string stockLimit = limiter == null ? "unspecified" :
                    $"{limiter.fPSLimitType}, fixed {limiter.fixedFps:0.#}, max {limiter.maxFps:0.#}";
                log.LogInfo($"Flat scope {optic.name} {magnification:0.00}x, vertical FOV {stockFov:0.0} -> {scopeFov:0.0}, " +
                    $"PiP camera disabled for this render, {hiddenOpticRenderers.Count} optic renderers hidden, " +
                    $"mount {(supportMount != null ? supportMount.name : "none")}, " +
                    $"{Vector3.Distance(eyePosition, renderPosition) * 100f:0.0} cm camera offset, " +
                    $"original reticle {reticleTexture.name} ({reticleHeight:0}px canvas height), stock cadence {stockLimit}");
                loggedScope = __instance;
                loggedMagnification = magnification;
            }
        }
        catch (Exception error)
        {
            FallBack(error);
        }
    }

    private static void FrameSensor(Camera main, Renderer lens, Weapon weapon, bool thermal)
    {
        var ads = weapon.ADS_Fixed;
        bool tracking = framedLens == lens && sensorFrame == Time.frameCount - 1 && sensorAspect == main.aspect;
        if (ads.CurrentAdsAmount < (tracking ? 0.90f : 0.98f) || ads.ads != aiming.ads || !aiming.camEnabled ||
            !lens.gameObject.activeInHierarchy || lens.forceRenderingOff)
            return;

        var view = main.worldToCameraMatrix;
        Vector3 center = view.MultiplyPoint3x4(lens.bounds.center);
        if (center.z >= -main.nearClipPlane || Vector3.Dot(center.normalized, Vector3.back) < (tracking ? 0.96f : 0.985f) ||
            Vector3.Dot(main.transform.forward, aiming.ads.SightForward) < (tracking ? 0.93f : 0.96f))
            return;
        if (!tracking)
        {
            // World-axis bounds grow as the rifle turns. Measure the actual lens once per ADS.
            float diameter = lens.localToWorldMatrix.MultiplyVector(Vector3.up * lens.localBounds.size.y).magnitude;
            float height = diameter / (2f * center.magnitude * Mathf.Tan(main.fieldOfView * Mathf.Deg2Rad * 0.5f));
            float fov = ScopeProjection.SensorFov(main.fieldOfView, main.aspect, height, thermal);
            if (!float.IsFinite(fov) || fov >= main.fieldOfView)
                return;
            sensorFov = fov;
            sensorAspect = main.aspect;
            framedLens = lens;
        }
        sensorFrame = Time.frameCount;

        // Enlarge the finished lens, including its shader and live sensor feed. The secondary
        // camera already applies the selected power, so do not multiply it into this FOV.
        RestoreCamera();
        viewCamera = main;
        originalFov = main.fieldOfView;
        originalLocalPosition = main.transform.localPosition;
        originalView = view;
        restoreCustomView = view != Matrix4x4.Scale(new Vector3(1f, 1f, -1f)) * main.transform.worldToLocalMatrix;
        if (reticleCanvas != null)
            reticleCanvas.enabled = false;
        main.fieldOfView = sensorFov;
        main.worldToCameraMatrix = Matrix4x4.Rotate(Quaternion.FromToRotation(center, Vector3.back)) * view;
        appliedFrame = Time.frameCount;
    }

    internal static bool ReflexInView(ADSFixed ads, Transform eye, HWSReticleBrightness front)
    {
        if (ads == null || eye == null || front == null || front.cADS == null || front.ReticleRenderer == null)
            return false;
        var window = front.ReticleRenderer.bounds;
        Vector3 offset = window.center - eye.position;
        Vector3 axis = front.cADS.SightForward;
        // A pressed ADS key can outlive the shouldered pose against a wall or door.
        float radius = Mathf.Min(window.extents.magnitude, 0.035f);
        return Vector3.Dot(eye.forward, axis) > 0.96f && Vector3.Dot(offset, axis) > 0f &&
            radius > 0f && Vector3.Cross(offset, axis).sqrMagnitude <= radius * radius;
    }

    private static bool ScopeReticleInView(ADSFixed ads, Transform eye, Renderer lens, ScopeSpecification optic, float power, bool acquired)
    {
        Vector3 offset = lens.transform.position - eye.position;
        Vector3 axis = lens.transform.forward;
        float distance = Vector3.Dot(offset, axis);
        if (!(distance > 0f) || Vector3.Dot(eye.forward, axis) < 0.96f)
            return false;

        // Once acquired, allow the same sway as a magnifier. Re-enter through the smaller pupil.
        float pupil = optic.GetExitPupilRadius(power) + optic.EyePupilRadiusMeters;
        if (acquired)
            pupil = Mathf.Max(pupil, 0.035f);
        else if (ads.CurrentAdsAmount >= 0.99f)
            pupil = Mathf.Max(pupil, Mathf.Min(lens.bounds.extents.magnitude, 0.025f));
        return pupil > 0f && (offset - axis * distance).sqrMagnitude <= pupil * pupil;
    }

    private static bool TryFrameReticle(Matrix4x4 view, Vector3 direction, float fov, float aspect, out Quaternion correction)
    {
        correction = Quaternion.identity;
        Vector3 aim = view.MultiplyVector(direction);
        if (aim.z >= -0.001f || !float.IsFinite(aspect) || aspect <= 0f)
            return false;

        float depth = -aim.z;
        float limitY = 0.78f * Mathf.Tan(fov * 0.5f * Mathf.Deg2Rad) * depth;
        float limitX = limitY * aspect;
        if (Mathf.Abs(aim.x) <= limitX && Mathf.Abs(aim.y) <= limitY)
            return false;

        var edge = new Vector3(Mathf.Clamp(aim.x, -limitX, limitX), Mathf.Clamp(aim.y, -limitY, limitY), depth);
        correction = Quaternion.FromToRotation(new Vector3(aim.x, aim.y, depth), edge);
        return true;
    }

    private static bool CanDrawMagnifiedView(Weapon weapon, PlayerNetworking player, bool flipping = false)
    {
        if (weapon == null || player == null || player.c_activeWeapon != weapon || weapon.IsReloading ||
            player.CurrentTargetWeaponSlot != player.CurrentWeaponSlot || player.WeaponSwitchAnimationPending ||
            player.Body?.Equipment?._weaponSwitchAnimationWeapon != null)
            return false;
        var ads = weapon.ADS_Fixed;
        return ads != null && ((ads.IsAiming && ads.ads?.IsInADS == true) ||
            (flipping && (ads._keyboardAimIntent || ads._controllerAimHeld) && ads.CurrentAdsAmount > 0.01f));
    }

    private static bool MagnifierSettled(ADS sight) =>
        sight?.Flip is not { IsMagnifier: true } flip || (!flip.InTransit && flip.Aimable);

    private static Vector3 ClearCameraPosition(Vector3 eye, Vector3 lens, Transform player, Transform weapon)
    {
        Vector3 displacement = lens - eye;
        float distance = displacement.magnitude;
        if (!float.IsFinite(distance) || distance < 0.001f || distance > 0.5f)
            return eye;

        cameraHits ??= new Il2CppStructArray<RaycastHit>(16);
        Vector3 direction = displacement / distance;
        int count = Physics.RaycastNonAlloc(eye, direction, cameraHits, distance, Physics.DefaultRaycastLayers,
            QueryTriggerInteraction.Ignore);
        if (count == cameraHits.Length)
            return eye;

        float clearDistance = distance;
        for (int i = 0; i < count; i++)
        {
            RaycastHit hit = cameraHits[i];
            Transform obstacle = hit.transform;
            if (obstacle != null && !obstacle.IsChildOf(player) && !obstacle.IsChildOf(weapon))
                clearDistance = MathF.Min(clearDistance, MathF.Max(0f, hit.distance - 0.02f));
        }
        return eye + direction * clearDistance;
    }

    private static void LogStockOptic(ScopeSpecification optic)
    {
        if (loggedStockOptics.Add(optic.GetInstanceID()))
            log.LogInfo($"Stock render preserved for {optic.name}.");
    }

    internal static AttachmentOptic FindOptic(Component sight, Transform weaponRoot)
    {
        if (sight == null)
            return null;
        for (Transform node = sight.transform; node != null; node = node.parent)
        {
            Component component = node.GetComponent(Il2CppType.Of<AttachmentOptic>());
            if (component != null)
                return component.Cast<AttachmentOptic>();
            if (node == weaponRoot)
                break;
        }
        return null;
    }

    internal static void InvalidateAttachments(WeaponAttachmentRoot root)
    {
        if (framedLens != null && framedLens.transform.IsChildOf(root.transform))
            framedLens = null;
        if (cachedWeapon != null && root.transform.IsChildOf(cachedWeapon.transform))
        {
            cachedSightFrame = -1;
        }
        if (preparedRelay != null && preparedRelay.transform.IsChildOf(root.transform))
        {
            preparedRelay = null;
            preparedRelayFrame = -1;
        }
    }

    private static void CacheOpticRenderers(Weapon weapon, AttachmentOptic optic, ADS sight, bool relay)
    {
        opticRenderers.Clear();
        nativeRelayReticle = null;
        relaySight = null;
        reticleHeight = 0f;
        supportMount = null;
        Transform weaponRoot = weapon.transform;
        weaponSilhouette.Clear();
        if (!relay)
            foreach (var renderer in weapon.GetComponentsInChildren<Renderer>(true))
            {
                var owner = renderer != null ? FindMount(renderer.transform, weaponRoot) : null;
                if (owner?.AttachmentType is WeaponAttachmentSlot.SlotType.UpperReceiver or WeaponAttachmentSlot.SlotType.LowerReceiver or
                    WeaponAttachmentSlot.SlotType.Barrel or WeaponAttachmentSlot.SlotType.HandGuard or WeaponAttachmentSlot.SlotType.DustCover or
                    WeaponAttachmentSlot.SlotType.FrontSight or WeaponAttachmentSlot.SlotType.RearSight or WeaponAttachmentSlot.SlotType.GasBlock)
                    weaponSilhouette.Add(renderer);
            }
        if (optic != null)
            AddOpticRenderers(optic, weaponRoot);
        if (!relay)
            return;

        HWSReticleBrightness front = FindFrontReticle(weapon, optic, sight);
        if (front != null)
        {
            relaySight = front;
            nativeRelayReticle = front.ReticleRenderer;
            AttachmentOptic frontOptic = FindOptic(front, weaponRoot);
            if (frontOptic != null && frontOptic != optic)
                AddOpticRenderers(frontOptic, weaponRoot);
        }
    }

    internal static HWSReticleBrightness FindFrontReticle(WeaponBase weapon, AttachmentOptic relay, ADS sight)
    {
        HWSReticleBrightness closest = null;
        Vector3 origin = relay.transform.position;
        Vector3 forward = sight.SightForward;
        float bestDistance = float.PositiveInfinity;
        foreach (HWSReticleBrightness candidate in weapon.GetComponentsInChildren<HWSReticleBrightness>(false))
        {
            if (candidate == null || !candidate.isActiveAndEnabled || candidate.ReticleRenderer == null ||
                candidate.ReticleRenderer.sharedMaterial == null)
                continue;

            if (candidate.cADS == sight)
                return candidate;

            Vector3 offset = candidate.transform.position - origin;
            float depth = Vector3.Dot(offset, forward);
            if (depth <= 0 || depth >= bestDistance || (offset - depth * forward).sqrMagnitude > 0.0064f)
                continue;

            closest = candidate;
            bestDistance = depth;
        }
        return closest;
    }

    internal static WeaponAttachment FindMount(Transform part, Transform weaponRoot)
    {
        for (Transform node = part; node != null && node != weaponRoot; node = node.parent)
        {
            Component component = node.GetComponent(Il2CppType.Of<WeaponAttachment>());
            if (component != null)
                return component.Cast<WeaponAttachment>();
        }
        return null;
    }

    internal static bool IsOpticSupport(WeaponAttachment attachment) => attachment != null && !IsProtectedOpticMount(attachment) &&
        attachment.Category is AttachmentCategory.OpticMount or AttachmentCategory.ScopeRing or
            AttachmentCategory.SightMount or AttachmentCategory.MagnifierMount or AttachmentCategory.Riser;

    internal static bool IsProtectedOpticMount(WeaponAttachment attachment)
    {
        if (attachment == null || attachment.Category is not (AttachmentCategory.OpticMount or AttachmentCategory.SightMount))
            return false;
        var system = attachment.WeaponSystem;
        if (IsAkOrSvd(system))
            return true;
        if (attachment.AttachmentType is not (WeaponAttachmentSlot.SlotType.ProprietaryRailMount or
            WeaponAttachmentSlot.SlotType.ProprietaryRailMount2 or WeaponAttachmentSlot.SlotType.ProprietaryRailMount3 or
            WeaponAttachmentSlot.SlotType.ProprietaryRailMount4 or WeaponAttachmentSlot.SlotType.ProprietaryRailMount5 or
            WeaponAttachmentSlot.SlotType.RearSight or WeaponAttachmentSlot.SlotType.DustCover))
            return false;
        var root = attachment.GetComponentInParent<WeaponAttachmentRoot>();
        return (root != null && IsAkOrSvd(root.WeaponFamily)) || attachment.WeaponModName() is
            "AKMN Side Rail Mount" or "AK Dovetail Rail" or "AK Rear Sight Rail" or "AK-303 Front Biased Mount" or
            "CRC 2U073" or "Zenitco B 13 Dovetail" or "SVD Side Rail";
    }

    private static bool IsAkOrSvd(WeaponAttachmentSlot.WeaponSystemCompatibility system) =>
        system is WeaponAttachmentSlot.WeaponSystemCompatibility.AKM or WeaponAttachmentSlot.WeaponSystemCompatibility.AK74m or
            WeaponAttachmentSlot.WeaponSystemCompatibility.MicroDraco or WeaponAttachmentSlot.WeaponSystemCompatibility.AKS74U or
            WeaponAttachmentSlot.WeaponSystemCompatibility.Saiga12 or WeaponAttachmentSlot.WeaponSystemCompatibility.Svd;

    private static void AddOpticRenderers(AttachmentOptic optic, Transform weaponRoot)
    {
        WeaponAttachment attachment = FindMount(optic.transform, weaponRoot);
        Component root = attachment != null && attachment.Category is AttachmentCategory.Sight or AttachmentCategory.Scope or
            AttachmentCategory.Magnifier ? attachment : optic;
        foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>(true))
        {
            if (renderer == null)
                continue;
            var owner = FindMount(renderer.transform, weaponRoot);
            if (!IsProtectedOpticMount(owner) && (owner == null || owner.AttachmentType is not (
                WeaponAttachmentSlot.SlotType.DustCover or WeaponAttachmentSlot.SlotType.Magazine or
                WeaponAttachmentSlot.SlotType.Ammunition or WeaponAttachmentSlot.SlotType.MagExtension)))
                opticRenderers.Add(renderer);
        }

        if (attachment == null)
            return;

        WeaponAttachment mount = FindMount(attachment.transform.parent, weaponRoot);
        if (!IsOpticSupport(mount))
            return;

        supportMount ??= mount;
        foreach (Renderer renderer in mount.GetComponentsInChildren<Renderer>(true))
        {
            if (renderer == null)
                continue;

            WeaponAttachment owner = FindMount(renderer.transform, weaponRoot);
            if (owner == mount || (owner != null && WeaponAttachmentSlot.IsScopeRingTopCap(owner.AttachmentType)))
                opticRenderers.Add(renderer);
        }
    }

    private static void HideOpticGeometry()
    {
        foreach (Renderer renderer in opticRenderers)
            HideRenderer(renderer);
        HideRenderer(nativeRelayReticle);
    }

    private static void HideRenderer(Renderer renderer)
    {
        if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy)
            return;
        hiddenOpticRenderers.Add(renderer);
        renderer.enabled = false;
    }

    private static void EnsureReticle()
    {
        if (reticleCanvas != null && reticle != null)
            return;

        var root = new GameObject("OPERATOR Flat Scope Reticle");
        Object.DontDestroyOnLoad(root);
        Canvas canvas = root.AddComponent(Il2CppType.Of<Canvas>()).Cast<Canvas>();
        reticleCanvas = canvas;
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 50;
        canvas.enabled = false;

        reticle = CreateCenteredImage(root, "Optic Reticle");
    }

    private static RawImage CreateCenteredImage(GameObject root, string name)
    {
        var child = new GameObject(name);
        child.transform.SetParent(root.transform, false);
        RawImage image = child.AddComponent(Il2CppType.Of<RawImage>()).Cast<RawImage>();
        image.raycastTarget = false;
        var center = new Vector2(0.5f, 0.5f);
        image.rectTransform.anchorMin = center;
        image.rectTransform.anchorMax = center;
        image.rectTransform.pivot = center;
        image.rectTransform.anchoredPosition = Vector2.zero;
        return image;
    }

    private static bool TryDrawReticle(Texture2D texture, Camera camera, Vector3 direction, Vector3 opticUp, Color illumination, float lowZoomFit)
    {
        // Project a direction directly. Adding it to a large map coordinate loses subpixel precision.
        Matrix4x4 view = camera.worldToCameraMatrix;
        Vector3 aim = view.MultiplyVector(direction);
        Rect viewport = camera.pixelRect;
        float focal = viewport.height * 0.5f / Mathf.Tan(camera.fieldOfView * 0.5f * Mathf.Deg2Rad);
        Vector2 screen = viewport.center + new Vector2(aim.x, aim.y) * (focal / -aim.z);
        reticleCanvas.enabled = aim.z < -0.001f && viewport.Contains(screen);
        if (!reticleCanvas.enabled)
            return false;

        reticle.texture = texture;
        reticle.color = illumination;
        RectTransform rect = reticle.rectTransform;
        Vector3 up = view.MultiplyVector(opticUp);
        float roll = Mathf.Atan2(-up.x, up.y);
        float height = reticleHeight;
        float aspect = (float)texture.width / texture.height;
        float bottom = 0f;
        if (lowZoomFit > 0f)
        {
            GetWeaponScreenBounds(view, viewport.center, focal, camera.nearClipPlane, screen.x, out float weaponWidth, out float weaponTop);
            float sin = Mathf.Abs(Mathf.Sin(roll));
            float rotatedAspect = aspect * Mathf.Abs(Mathf.Cos(roll)) + sin;
            float maxWidth = Mathf.Min(camera.pixelHeight * 0.10f, weaponWidth);
            height = Mathf.Lerp(height, Mathf.Min(height, Mathf.Max(maxWidth, 1f) / rotatedAspect), lowZoomFit);
            // Crop the lower marks around the original pivot, keeping the aiming point in place.
            float halfHeight = height * 0.5f;
            float space = screen.y - weaponTop - height * aspect * sin * 0.5f - 2f;
            float visibleBelowCenter = Mathf.Clamp(space, Mathf.Min(4f, halfHeight), halfHeight);
            bottom = lowZoomFit * (halfHeight - visibleBelowCenter) / height;
        }
        reticle.uvRect = new Rect(0f, bottom, 1f, 1f - bottom);
        rect.pivot = new Vector2(0.5f, (0.5f - bottom) / (1f - bottom));
        rect.anchoredPosition = new Vector2(screen.x - Screen.width * 0.5f, screen.y - Screen.height * 0.5f);
        rect.sizeDelta = new Vector2(height * aspect, height * (1f - bottom));
        rect.localRotation = Quaternion.Euler(0f, 0f, roll * Mathf.Rad2Deg);
        return true;
    }

    private static void GetWeaponScreenBounds(Matrix4x4 view, Vector2 center, float focal, float near, float aimX, out float width, out float top)
    {
        width = 0f;
        top = float.NegativeInfinity;
        foreach (var renderer in weaponSilhouette)
        {
            if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy)
                continue;
            Bounds bounds = renderer.localBounds;
            Matrix4x4 toView = view * renderer.localToWorldMatrix;
            Vector2 min = new(float.PositiveInfinity, float.PositiveInfinity);
            Vector2 max = new(float.NegativeInfinity, float.NegativeInfinity);
            for (int corner = 0; corner < 8; corner++)
            {
                Vector3 offset = new((corner & 1) == 0 ? -bounds.extents.x : bounds.extents.x,
                    (corner & 2) == 0 ? -bounds.extents.y : bounds.extents.y,
                    (corner & 4) == 0 ? -bounds.extents.z : bounds.extents.z);
                Vector3 point = toView.MultiplyPoint3x4(bounds.center + offset);
                if (point.z >= -near)
                    continue;
                Vector2 pixel = center + new Vector2(point.x, point.y) * (focal / -point.z);
                min = Vector2.Min(min, pixel);
                max = Vector2.Max(max, pixel);
            }
            width = Mathf.Max(width, max.x - min.x);
            if (aimX >= min.x && aimX <= max.x)
                top = Mathf.Max(top, max.y);
        }
        if (width <= 0f)
            width = Screen.height * 0.08f;
    }

    private static void BeforeRender(ScriptableRenderContext context, RenderCameras cameras)
    {
        UnmagnifiedSightModels.RestoreExpiredPresentation();
        if (suppressionFrame != Time.frameCount)
            RestoreSuppressedRenderers();
        if (appliedFrame == Time.frameCount && viewCamera != null && aiming != null && MagnifierSettled(aiming.ads) &&
            CanDrawMagnifiedView(aiming.Weapon, aiming.PlayerNetworking) && !aiming.PlayerNetworking.nvgsOn &&
            enabled.Value && PrivateCoop.AllowsOptics())
            return;
        RestoreCamera();
        if (reticleCanvas != null)
            reticleCanvas.enabled = false;
        var main = Camera.main;
        if (main != null && cameras?.Contains(main) == true)
        {
            try
            {
                UnmagnifiedSightModels.CheckLensPose();
                UnmagnifiedSightModels.CheckReflexPose(main);
                if (!failed && enabled.Value)
                    DrawUnmagnifiedRelay(main);
            }
            catch (Exception error) { FallBack(error); }
        }
    }

    private static void AfterRender(ScriptableRenderContext context, RenderCameras cameras)
    {
        UnmagnifiedSightModels.RestoreAfterRender();
        if (viewCamera != null && cameras?.Contains(viewCamera) == true)
            RestoreCamera();
    }

    private static void RestoreCamera()
    {
        if (viewCamera != null)
        {
            viewCamera.transform.localPosition = originalLocalPosition;
            if (restoreRotation)
                viewCamera.transform.localRotation = originalLocalRotation;
            if (restoreCustomView)
                viewCamera.worldToCameraMatrix = originalView;
            else
                viewCamera.ResetWorldToCameraMatrix();
            viewCamera.fieldOfView = originalFov;
        }
        foreach (Renderer renderer in hiddenOpticRenderers)
        {
            if (renderer != null)
                renderer.enabled = true;
        }
        hiddenOpticRenderers.Clear();
        if (scopeCamera != null)
            scopeCamera.enabled = scopeCameraWasEnabled;
        if (scopeLens != null)
            scopeLens.enabled = lensWasEnabled;
        viewCamera = null;
        restoreRotation = false;
        scopeCamera = null;
        scopeLens = null;
    }

    private static void RestoreSuppressedRenderers()
    {
        foreach (Renderer renderer in suppressedRenderers)
            if (renderer != null)
                renderer.forceRenderingOff = false;
        suppressedRenderers.Clear();
        suppressionFrame = -1;
    }

    internal static void SuppressRenderer(Renderer renderer)
    {
        if (renderer.forceRenderingOff)
            return;
        renderer.forceRenderingOff = true;
        suppressedRenderers.Add(renderer);
        suppressionFrame = Time.frameCount;
    }

    private static void FallBack(Exception error)
    {
        failed = true;
        RestoreCamera();
        RestoreSuppressedRenderers();
        if (reticleCanvas != null)
            reticleCanvas.enabled = false;
        log.LogError($"Flat scopes disabled for this session. Stock optics restored. {error}");
    }
}
