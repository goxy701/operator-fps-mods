using System;
using System.Collections.Generic;
using AttachmentSystem.Weapons;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.Rendering.HighDefinition;
using UltimateScopes;
using Object = UnityEngine.Object;

namespace OperatorFlatScopes;

internal enum SightModelAppearance
{
    Stock,
    Translucent,
    Hidden,
}

internal static class UnmagnifiedSightModels
{
    private const string GlassTint = "_Glass_Tint";
    private static ConfigEntry<SightModelAppearance> setting;
    private static ConfigEntry<bool> fadeHeld;
    private static ConfigEntry<int> opacity;
    private static int cachedOpacity = -1;
    private static ManualLogSource log;
    private static ADSFixed current;
    private static int currentFrame = -1;
    private static ADS lastAimedSight;
    private static ADS cachedSight;
    private static WeaponBase cachedWeapon;
    private static HWSReticleBrightness nativeSight;
    private static int checkReflexFrame = -1;
    private static Material reticleWithClearGlass;
    private static Color originalGlassTint;
    private static Il2CppArrayBase<ScopeInputSetter> scopes;
    private static WeaponBase scopeWeapon;
    private static ScopeController cachedPip;
    private static WeaponBase heldWeapon;
    private static WeaponAttachmentRoot heldRoot;
    private static int presentationFrame = -1;
    private static bool failed;
    private static readonly List<MeshState> meshes = new();
    private static readonly List<MeshState> pipMeshes = new();
    private static readonly List<MeshState> heldMeshes = new();
    private static readonly List<MeshState> rearMeshes = new();
    private static readonly List<Renderer> hidden = new();
    private static readonly List<MeshState> faded = new();
    private static readonly HashSet<Renderer> fadedRenderers = new();
    private static readonly Dictionary<(Material Source, int Opacity, bool BeforeNightVision), Material> transparent = new();
    private static readonly Il2CppSystem.Collections.Generic.List<Material> scratch = new();

    private sealed class MeshState
    {
        internal Renderer Renderer;
        internal Il2CppReferenceArray<Material> Original;
        internal Il2CppReferenceArray<Material> Fade;
        internal bool Magnifier;
        internal bool KeepVisibleInHidden;
        internal bool FoldedLens;
        internal int FadeOpacity;
        internal bool FadeBeforeNightVision;
    }

    internal static void Install(Harmony harmony, ConfigEntry<SightModelAppearance> appearance,
        ConfigEntry<bool> held, ConfigEntry<int> modelOpacity, ManualLogSource logger)
    {
        setting = appearance;
        fadeHeld = held;
        opacity = modelOpacity;
        log = logger;
        harmony.Patch(AccessTools.Method(typeof(ADSFixed), nameof(ADSFixed.Update)),
            prefix: new HarmonyMethod(typeof(UnmagnifiedSightModels), nameof(RestoreExpiredPresentation)),
            postfix: new HarmonyMethod(typeof(UnmagnifiedSightModels), nameof(SelectLocalSight)));
        harmony.Patch(AccessTools.Method(typeof(ADSFixed), "LateUpdate"),
            postfix: new HarmonyMethod(typeof(UnmagnifiedSightModels), nameof(BeginRender)) { priority = Priority.Last });
        harmony.Patch(AccessTools.DeclaredMethod(typeof(Weapon), "LateUpdate"),
            postfix: new HarmonyMethod(typeof(UnmagnifiedSightModels), nameof(DuringWeaponSwitch)) { priority = Priority.Last });
        harmony.Patch(AccessTools.Method(typeof(WeaponAttachmentRoot), nameof(WeaponAttachmentRoot.RebuildView)),
            postfix: new HarmonyMethod(typeof(UnmagnifiedSightModels), nameof(InvalidateAttachments)));
    }

    private static void SelectLocalSight(ADSFixed __instance)
    {
        if (failed || (setting.Value == SightModelAppearance.Stock && !fadeHeld.Value) || __instance.weapon == null ||
            __instance.playerNetworking == null || __instance.playerNetworking.c_activeWeapon != __instance.weapon ||
            !__instance.playerNetworking.isOwned)
            return;
        current = __instance;
        currentFrame = Time.frameCount;
    }

    private static void BeginRender(ADSFixed __instance)
    {
        if (failed || __instance != current || currentFrame != Time.frameCount)
            return;
        var player = current.playerNetworking;
        var weapon = current.weapon;
        if (weapon == null || player == null || player.c_activeWeapon != weapon)
            return;

        if (player.Body?.Equipment?._weaponSwitchAnimationWeapon != null)
            return;

        var sight = current.ads;
        bool aiming = current.IsAiming || ((current._keyboardAimIntent || current._controllerAimHeld) &&
            current.CurrentAdsAmount > 0.01f);
        if (aiming)
        {
            if (sight != null && !sight.FlippedAway)
                lastAimedSight = sight;
            else if (lastAimedSight != null && lastAimedSight.adsFixed == current)
                sight = lastAimedSight;
            if (setting.Value != SightModelAppearance.Stock && sight != null)
                RenderSightModels(weapon, sight, player, false);
            return;
        }
        lastAimedSight = null;

        bool hideLeavingReticle = setting.Value != SightModelAppearance.Stock && cachedWeapon == weapon && cachedSight != null &&
            (current.CurrentAdsAmount > 0.01f || current._animSmoothBlend > 0.01f);
        if (!fadeHeld.Value && !hideLeavingReticle)
            return;
        Restore();
        try
        {
            if (!PrivateCoop.AllowsOptics())
                return;
            int selectedOpacity = GetOpacity();
            if (fadeHeld.Value && selectedOpacity < 100)
                RenderHeldModels(weapon, selectedOpacity);
            if (hideLeavingReticle)
                HideNativeReticles();
        }
        catch (Exception error)
        {
            RestoreAfterError(error);
        }
    }

    private static void InvalidateAttachments(WeaponAttachmentRoot __instance)
    {
        NativeScopeDisplay.Invalidate(__instance);
        if (scopeWeapon != null && __instance.transform.IsChildOf(scopeWeapon.transform))
            scopeWeapon = null;
        FlatScopesPlugin.InvalidateAttachments(__instance);
        if (__instance == heldRoot)
            heldWeapon = null;
        if (cachedWeapon != null && __instance.transform.IsChildOf(cachedWeapon.transform))
            cachedSight = null;
    }

    private static void RenderHeldModels(WeaponBase weapon, int selectedOpacity)
    {
        if (heldWeapon != weapon)
        {
            if (heldWeapon != null && cachedWeapon != weapon)
                ReleaseMaterials();
            heldWeapon = weapon;
            heldRoot = weapon.GetComponentInChildren<WeaponAttachmentRoot>(true);
            heldMeshes.Clear();
            var root = weapon.transform;
            var reticles = FindReticles(weapon);
            foreach (var input in GetScopes(weapon))
                if (input?.ScopeCamera?.LensRenderer != null)
                    reticles.Add(input.ScopeCamera.LensRenderer);

            var visited = new HashSet<Renderer>();
            foreach (var part in weapon.GetComponentsInChildren<WeaponAttachment>(true))
            {
                if (IsRearIron(part))
                    AddRearMeshes(part, root, heldMeshes);
                else if (part != null && (part.Category is AttachmentCategory.Sight or AttachmentCategory.Scope or AttachmentCategory.Magnifier ||
                    FlatScopesPlugin.IsOpticSupport(part)))
                    AddModelMeshes(part, root, reticles, visited, heldMeshes, preserveOptics: true);
            }
        }
        RenderTranslucentCasings(heldMeshes, selectedOpacity);
    }

    private static void DuringWeaponSwitch(Weapon __instance)
    {
        if (failed || setting.Value == SightModelAppearance.Stock || __instance.isDropped)
            return;
        var ads = __instance.ADS_Fixed;
        var player = ads?.playerNetworking;
        if (player == null || !player.isOwned || player.Body?.Equipment?._weaponSwitchAnimationWeapon != __instance)
            return;
        var sight = cachedWeapon == __instance && cachedSight != null ? cachedSight : ads.ads;
        RenderSightModels(__instance, sight, player, true);
    }

    private static void RenderSightModels(WeaponBase weapon, ADS sight, PlayerNetworking player, bool transitioning)
    {
        Restore();
        try
        {
            if (!PrivateCoop.AllowsOptics() || sight == null)
                return;

            if (cachedWeapon != weapon || cachedSight != sight)
                InspectSight(weapon, sight);

            bool hideSight = setting.Value == SightModelAppearance.Hidden;
            int selectedOpacity = GetOpacity();
            // A clip-on and the day optic can be separate attachments. Fade both casings
            // with the same lens exclusions used when held, even during ADS transitions.
            if (selectedOpacity < 100 && NativeScopeDisplay.Required(weapon, sight))
                RenderHeldModels(weapon, selectedOpacity);
            if (hideSight || selectedOpacity == 0)
            {
                foreach (var rear in rearMeshes)
                    if (HideForRender(rear.Renderer))
                        presentationFrame = Time.frameCount;
            }
            else if (selectedOpacity < 100)
                RenderTranslucentCasings(rearMeshes, selectedOpacity);
            bool activeMagnifier = false;
            if (!transitioning)
            {
                ScopeInputSetter activeScope = null;
                foreach (var scope in GetScopes(weapon))
                {
                    if (HasScopeImage(scope) && (scope.ads == sight || scope.MagnifierInView()))
                    {
                        activeScope = scope;
                        break;
                    }
                }
                if (activeScope != null)
                {
                    activeMagnifier = activeScope.MagnifierInView() ||
                        FlatScopesPlugin.FindMount(activeScope.transform, weapon.transform)?.Category == AttachmentCategory.Magnifier;
                    if (selectedOpacity < 100)
                        RenderPipHousing(weapon.transform, activeScope, selectedOpacity);
                    if (!activeMagnifier)
                        return;
                }
            }

            if (nativeSight == null && (transitioning || meshes.Count == 0))
                return;

            Renderer reticle = player.nvgsOn && nativeSight?.ReticleRendererNVG != null
                ? nativeSight.ReticleRendererNVG : nativeSight?.ReticleRenderer;
            var material = reticle != null ? reticle.sharedMaterial : null;

            if (!transitioning && !activeMagnifier && !player.nvgsOn && nativeSight != null)
                checkReflexFrame = Time.frameCount;
            if (transitioning)
            {
                // A hologram attached to the moving weapon can fill the screen as it passes the eye.
                HideNativeReticles();
            }
            else if (!player.nvgsOn && material != null && material.HasProperty(GlassTint))
            {
                // The native holographic shader draws its own tinted window on the reticle mesh.
                originalGlassTint = material.GetColor(GlassTint);
                if (originalGlassTint.a != 0f)
                {
                    reticleWithClearGlass = material;
                    var clearGlass = originalGlassTint;
                    clearGlass.a = 0f;
                    material.SetColor(GlassTint, clearGlass);
                }
            }

            foreach (var mesh in meshes)
            {
                var renderer = mesh.Renderer;
                if ((activeMagnifier && mesh.Magnifier) || renderer == null || !renderer.enabled ||
                    !renderer.gameObject.activeInHierarchy || renderer.forceRenderingOff)
                    continue;
                bool preserveOptics = nativeSight == null || mesh.KeepVisibleInHidden;
                bool hasNativeReticle = nativeSight?.ReticleRenderer != null || nativeSight?.ReticleRendererNVG != null;
                int modelOpacity = hideSight && hasNativeReticle && !mesh.Magnifier && !mesh.KeepVisibleInHidden ? 0 : selectedOpacity;
                // The holster path also clears the projection of a folded magnifier.
                if (modelOpacity == 0 || (mesh.FoldedLens && transitioning && modelOpacity < 100))
                {
                    HideForRender(renderer);
                }
                else if (modelOpacity < 100)
                    ApplyFade(mesh, modelOpacity, preserveOptics);
            }
            if (faded.Count > 0 || hidden.Count > 0 || reticleWithClearGlass != null)
                presentationFrame = Time.frameCount;
        }
        catch (Exception error)
        {
            RestoreAfterError(error);
        }
    }

    private static bool HasScopeImage(ScopeInputSetter input) =>
        input != null && input.isActiveAndEnabled && input.camEnabled && input.ScopeCamera?.effectActive == true;

    private static Il2CppArrayBase<ScopeInputSetter> GetScopes(WeaponBase weapon)
    {
        if (scopeWeapon != weapon)
        {
            scopes = weapon.GetComponentsInChildren<ScopeInputSetter>(true);
            scopeWeapon = weapon;
        }
        return scopes;
    }

    internal static void CheckLensPose()
    {
        if (failed || currentFrame != Time.frameCount || current == null || current.weapon == null ||
            current.playerNetworking?.c_activeWeapon != current.weapon || opacity.Value >= 100 ||
            !PrivateCoop.AllowsOptics())
            return;
        bool aiming = current.IsAiming;
        if (!fadeHeld.Value && (!aiming || setting.Value == SightModelAppearance.Stock))
            return;

        // Test the final pose after the scope controller has updated. Its camera can start
        // before the lens reaches the eye. Leave it running behind the clear housing.
        bool seated = aiming && current.CurrentAdsAmount >= 0.98f && current.ads?.IsInADS == true;
        foreach (var input in GetScopes(current.weapon))
        {
            if (input == null || input.ScopeCamera?.LensRenderer is not { } lens || lens == null ||
                !lens.enabled || !lens.gameObject.activeInHierarchy)
                continue;
            if (seated && HasScopeImage(input) && input.ScopeCamera.DualRenderCamera?.targetTexture != null)
                continue;
            FlatScopesPlugin.SuppressRenderer(lens);
        }
    }

    private static int GetOpacity()
    {
        int selected = opacity.Value;
        if (cachedOpacity != selected)
        {
            ReleaseMaterials();
            cachedOpacity = selected;
        }
        return selected;
    }

    private static void RestoreAfterError(Exception error)
    {
        Restore();
        failed = true;
        log.LogWarning($"Optic models restored after a rendering error. {error}");
    }

    internal static void CheckReflexPose(Camera camera)
    {
        // ADSFixed.LateUpdate can run before the weapon pose driver places the sight.
        if (checkReflexFrame != Time.frameCount || current == null || current.weapon != cachedWeapon ||
            nativeSight == null || current.playerNetworking?.nvgsOn != false)
            return;
        if (!current.IsAiming || cachedWeapon.IsReloading ||
            !FlatScopesPlugin.ReflexInView(current, camera.transform, nativeSight))
            HideNativeReticles();
    }

    private static void HideNativeReticles()
    {
        HideForRender(nativeSight?.ReticleRenderer);
        HideForRender(nativeSight?.ReticleRendererNVG);
        if (hidden.Count > 0)
            presentationFrame = Time.frameCount;
    }

    private static void RenderPipHousing(Transform root, ScopeInputSetter input, int modelOpacity)
    {
        var scope = input.ScopeCamera;
        if (cachedPip != scope)
        {
            cachedPip = scope;
            pipMeshes.Clear();
            var optic = FlatScopesPlugin.FindOptic(input, root) ?? FlatScopesPlugin.FindOptic(input.ads, root);
            if (optic == null || optic.transform == root)
                return;
            var mount = FlatScopesPlugin.FindMount(optic.transform, root);
            var keep = FindReticles(optic.GetComponentInParent<WeaponBase>());
            if (scope.LensRenderer != null)
                keep.Add(scope.LensRenderer);
            if (mount != null && mount.Category is AttachmentCategory.Magnifier or AttachmentCategory.Scope)
            {
                AddModelMeshes(mount, root, keep, new HashSet<Renderer>(), pipMeshes, preserveOptics: true);
            }
            else
            {
                foreach (var renderer in optic.GetComponentsInChildren<Renderer>(true))
                {
                    if (!IsCasing(renderer, keep) || FlatScopesPlugin.FindMount(renderer.transform, root) != mount)
                        continue;
                    pipMeshes.Add(new MeshState { Renderer = renderer });
                }
            }
        }
        RenderTranslucentCasings(pipMeshes, modelOpacity);
    }

    private static void RenderTranslucentCasings(List<MeshState> casings, int modelOpacity)
    {
        foreach (var mesh in casings)
        {
            var renderer = mesh.Renderer;
            if (renderer != null && renderer.enabled && renderer.gameObject.activeInHierarchy && !renderer.forceRenderingOff)
                ApplyFade(mesh, modelOpacity, true);
        }
    }

    private static void ApplyFade(MeshState mesh, int modelOpacity, bool preserveOptics)
    {
        if (fadedRenderers.Contains(mesh.Renderer) || !PrepareFade(mesh, modelOpacity, preserveOptics))
            return;
        fadedRenderers.Add(mesh.Renderer);
        faded.Add(mesh);
        mesh.Renderer.sharedMaterials = mesh.Fade;
        presentationFrame = Time.frameCount;
    }

    private static bool IsOpticalSurface(string name) => name.Contains("reticle", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("sight picture", StringComparison.OrdinalIgnoreCase) || name.Contains("display", StringComparison.OrdinalIgnoreCase);

    private static bool HideForRender(Renderer renderer)
    {
        if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy)
            return false;
        hidden.Add(renderer);
        renderer.enabled = false;
        return true;
    }

    internal static bool IsRearIron(WeaponAttachment part)
    {
        if (part == null || part.Category != AttachmentCategory.IronSight)
            return false;
        return part.AttachmentType switch
        {
            WeaponAttachmentSlot.SlotType.RearSight => true,
            WeaponAttachmentSlot.SlotType.Picatinny => part.GetComponentInChildren<ADS>(true) != null,
            WeaponAttachmentSlot.SlotType.ProprietaryRailMount => part.WeaponModName() == "STACCATO Rear Iron Sight",
            _ => false
        };
    }

    private static void AddRearMeshes(WeaponAttachment part, Transform root, List<MeshState> destination)
    {
        // A carry handle can have a separate optic attached. Only include the iron's own geometry.
        foreach (var renderer in part.GetComponentsInChildren<Renderer>(true))
            if ((renderer.TryCast<MeshRenderer>() != null || renderer.TryCast<SkinnedMeshRenderer>() != null) &&
                FlatScopesPlugin.FindMount(renderer.transform, root) == part)
                destination.Add(new MeshState { Renderer = renderer });
    }

    private static void InspectSight(WeaponBase weapon, ADS sight)
    {
        if (cachedWeapon != weapon)
            ReleaseMaterials();
        cachedWeapon = weapon;
        cachedSight = sight;
        nativeSight = null;
        meshes.Clear();
        pipMeshes.Clear();
        cachedPip = null;
        GetScopes(weapon);
        var root = weapon.transform;
        var parts = weapon.GetComponentsInChildren<WeaponAttachment>(true);
        rearMeshes.Clear();
        foreach (var part in parts)
            if (IsRearIron(part))
                AddRearMeshes(part, root, rearMeshes);
        var optic = FlatScopesPlugin.FindOptic(sight, root);
        var attachment = FlatScopesPlugin.FindMount(sight.transform, root);
        if (optic?.IsNVGOptic == true || attachment == null)
            return;

        var scopeMount = attachment;
        while (IsNestedOpticPart(scopeMount))
            scopeMount = FlatScopesPlugin.FindMount(scopeMount.transform.parent, root);
        if (scopeMount?.Category != AttachmentCategory.Scope)
            scopeMount = null;
        bool magnifierSight = attachment.Category == AttachmentCategory.Magnifier;
        if (attachment.Category != AttachmentCategory.Sight && !magnifierSight && scopeMount == null)
            return;

        var reticles = FindReticles(weapon, sight, attachment);
        var visited = new HashSet<Renderer>();
        if (magnifierSight && optic != null)
        {
            nativeSight ??= FlatScopesPlugin.FindFrontReticle(weapon, optic, sight);
            var front = nativeSight != null ? FlatScopesPlugin.FindMount(nativeSight.transform, root) : null;
            if (front != null && front.Category == AttachmentCategory.Sight)
                AddModelMeshes(front, root, reticles, visited, meshes);
        }
        else if (attachment != scopeMount)
            AddModelMeshes(attachment, root, reticles, visited, meshes, preserveOptics: nativeSight == null);
        if (scopeMount != null)
        {
            foreach (var scope in scopes)
                if (scope?.ScopeCamera?.LensRenderer != null)
                    reticles.Add(scope.ScopeCamera.LensRenderer);
            int start = meshes.Count;
            AddModelMeshes(scopeMount, root, reticles, visited, meshes, preserveOptics: true);
            for (int i = start; i < meshes.Count; i++)
                meshes[i].KeepVisibleInHidden = true;
        }
        foreach (var part in parts)
            if (part != null && part.Category == AttachmentCategory.Magnifier)
                AddModelMeshes(part, root, reticles, visited, meshes, magnifier: true);
        var lenses = new HashSet<Renderer>();
        foreach (var scope in scopes)
            if (scope?.ScopeCamera?.LensRenderer != null)
                lenses.Add(scope.ScopeCamera.LensRenderer);
        foreach (var mesh in meshes)
            mesh.FoldedLens = mesh.Magnifier && lenses.Contains(mesh.Renderer);
    }

    private static HashSet<Renderer> FindReticles(WeaponBase weapon, ADS sight = null, WeaponAttachment attachment = null)
    {
        var reticles = new HashSet<Renderer>();
        if (weapon == null)
            return reticles;
        foreach (var candidate in weapon.GetComponentsInChildren<HWSReticleBrightness>(true))
        {
            if (candidate == null)
                continue;
            if (candidate.ReticleRenderer != null)
                reticles.Add(candidate.ReticleRenderer);
            if (candidate.ReticleRendererNVG != null)
                reticles.Add(candidate.ReticleRendererNVG);
            if (sight != null && candidate.cADS == sight)
                nativeSight = candidate;
            else if (nativeSight == null && attachment?.Category == AttachmentCategory.Sight &&
                FlatScopesPlugin.FindMount(candidate.transform, weapon.transform) == attachment)
                nativeSight = candidate;
        }
        return reticles;
    }

    private static bool IsNestedOpticPart(WeaponAttachment owner) => owner != null &&
        (owner.Category is AttachmentCategory.Sight or AttachmentCategory.IronSight or AttachmentCategory.OpticAccessory ||
         FlatScopesPlugin.IsOpticSupport(owner) || WeaponAttachmentSlot.IsScopeRingTopCap(owner.AttachmentType));

    private static bool IsCasing(Renderer renderer, HashSet<Renderer> opticalRenderers) =>
        renderer != null && !opticalRenderers.Contains(renderer) &&
        (renderer.TryCast<MeshRenderer>() != null || renderer.TryCast<SkinnedMeshRenderer>() != null);

    private static void AddModelMeshes(WeaponAttachment attachment, Transform root, HashSet<Renderer> reticles,
        HashSet<Renderer> visited, List<MeshState> destination, bool magnifier = false, bool preserveOptics = false)
    {
        // Only walk optic supports. Stop at the receiver, handguard, or other structural attachment.
        for (var part = attachment; part != null; part = FlatScopesPlugin.FindMount(part.transform.parent, root))
        {
            foreach (var renderer in part.GetComponentsInChildren<Renderer>(true))
            {
                if (!IsCasing(renderer, reticles))
                    continue;
                var owner = FlatScopesPlugin.FindMount(renderer.transform, root);
                while (owner != part && (owner?.Category == AttachmentCategory.OpticAccessory ||
                    (preserveOptics && part == attachment && IsNestedOpticPart(owner)) ||
                    (owner != null && WeaponAttachmentSlot.IsScopeRingTopCap(owner.AttachmentType))))
                    owner = FlatScopesPlugin.FindMount(owner.transform.parent, root);
                if (owner == part && visited.Add(renderer))
                    destination.Add(new MeshState { Renderer = renderer, Magnifier = magnifier });
            }
            if (!FlatScopesPlugin.IsOpticSupport(FlatScopesPlugin.FindMount(part.transform.parent, root)))
                break;
        }
    }

    private static bool PrepareFade(MeshState mesh, int modelOpacity, bool preserveOptics = false)
    {
        scratch.Clear();
        mesh.Renderer.GetSharedMaterials(scratch);
        if (scratch.Count == 0)
            return false;
        bool beforeNightVision = NvgLensFollower.HasActiveLenses;
        bool unchanged = mesh.FadeOpacity == modelOpacity && mesh.FadeBeforeNightVision == beforeNightVision &&
            mesh.Original != null && mesh.Original.Length == scratch.Count;
        for (int i = 0; unchanged && i < scratch.Count; i++)
            unchanged = mesh.Original[i] == scratch[i];
        if (unchanged)
            return mesh.Fade != null;

        mesh.Original = new Il2CppReferenceArray<Material>(scratch.Count);
        mesh.Fade = new Il2CppReferenceArray<Material>(scratch.Count);
        mesh.FadeOpacity = modelOpacity;
        mesh.FadeBeforeNightVision = beforeNightVision;
        bool changed = false;
        bool unsupported = false;
        for (int i = 0; i < scratch.Count; i++)
        {
            var material = scratch[i];
            mesh.Original[i] = material;
            if (material == null)
                continue;
            if (preserveOptics && (IsOpticalSurface(material.name) ||
                material.shader?.name.StartsWith("Ultimate Scope Shaders/", StringComparison.Ordinal) == true))
            {
                mesh.Fade[i] = material;
                continue;
            }
            var clone = GetTransparent(material, modelOpacity, beforeNightVision);
            if (clone == null)
            {
                unsupported |= !preserveOptics;
                mesh.Fade[i] = material;
                continue;
            }
            mesh.Fade[i] = clone;
            changed = true;
        }
        if (!changed || unsupported)
            mesh.Fade = null;
        return mesh.Fade != null;
    }

    private static Material GetTransparent(Material source, int modelOpacity, bool beforeNightVision)
    {
        var key = (source, modelOpacity, beforeNightVision);
        if (transparent.TryGetValue(key, out var existing))
            return existing;

        Material clone = null;
        // The PSO's inner tube is the unlit second material on the same mesh as the casing.
        bool innerTube = source.name.StartsWith("scope_pso6x36 ", StringComparison.OrdinalIgnoreCase) &&
            source.shader?.name == "HDRP/Unlit";
        string colorProperty = innerTube ? "_UnlitColor" : "_BaseColor";
        if (source.HasProperty("_SurfaceType") && source.HasProperty(colorProperty))
        {
            clone = new Material(source) { name = $"{source.name} (Clear Sights {modelOpacity}%)" };
            HDMaterial.SetSurfaceType(clone, true);
            // The stock NVG lens draws in the default transparent queue and samples earlier scene color.
            if (beforeNightVision)
                HDMaterial.SetRenderingPass(clone, HDMaterial.RenderingPass.BeforeRefraction);
            clone.SetFloat("_BlendMode", 0f);
            if (clone.HasProperty("_EnableBlendModePreserveSpecularLighting"))
                clone.SetFloat("_EnableBlendModePreserveSpecularLighting", 0f);
            Color color = clone.GetColor(colorProperty);
            color.a *= modelOpacity / 100f;
            clone.SetColor(colorProperty, color);
            if (!HDMaterial.ValidateMaterial(clone))
            {
                Object.Destroy(clone);
                clone = null;
            }
        }
        transparent.Add(key, clone);
        return clone;
    }

    internal static void RestoreExpiredPresentation()
    {
        if (presentationFrame >= 0 && presentationFrame != Time.frameCount)
            Restore();
    }

    internal static void RestoreAfterRender()
    {
        // The scope and main view can render in separate contexts within one frame.
        if (presentationFrame != Time.frameCount)
            Restore();
    }

    private static void Restore()
    {
        presentationFrame = -1;
        if (reticleWithClearGlass != null)
            reticleWithClearGlass.SetColor(GlassTint, originalGlassTint);
        reticleWithClearGlass = null;
        foreach (var mesh in faded)
            if (mesh.Renderer != null)
                mesh.Renderer.sharedMaterials = mesh.Original;
        faded.Clear();
        fadedRenderers.Clear();
        foreach (var renderer in hidden)
            if (renderer != null)
                renderer.enabled = true;
        hidden.Clear();
    }

    internal static void Dispose()
    {
        Restore();
        ReleaseMaterials();
        meshes.Clear();
        pipMeshes.Clear();
        heldMeshes.Clear();
        rearMeshes.Clear();
        scopes = null;
        scopeWeapon = null;
        heldWeapon = null;
        heldRoot = null;
        cachedPip = null;
        cachedSight = null;
        cachedWeapon = null;
        lastAimedSight = null;
        current = null;
    }

    private static void ReleaseMaterials()
    {
        foreach (var mesh in rearMeshes)
        {
            mesh.Original = null;
            mesh.Fade = null;
        }
        foreach (var mesh in meshes)
        {
            mesh.Original = null;
            mesh.Fade = null;
        }
        foreach (var mesh in pipMeshes)
        {
            mesh.Original = null;
            mesh.Fade = null;
        }
        foreach (var mesh in heldMeshes)
        {
            mesh.Original = null;
            mesh.Fade = null;
        }
        foreach (var material in transparent.Values)
            if (material != null)
                Object.Destroy(material);
        transparent.Clear();
    }
}
