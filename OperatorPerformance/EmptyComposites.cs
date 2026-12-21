using System;
using BepInEx.Logging;
using HarmonyLib;
using Il2CppInterop.Runtime;
using UnityEngine;
using UnityEngine.Rendering;
using CameraEvent = Il2CppSystem.Action<UnityEngine.Rendering.ScriptableRenderContext, UnityEngine.Camera>;

namespace OperatorPerformance;

internal static class EmptyComposites
{
    private static CameraEvent begin, end;
    private static Camera view;
    private static int frame = -1;
    private static ManualLogSource log;
    private static bool failed;

    internal static void Install(Harmony harmony, ManualLogSource logger)
    {
        log = logger;
        try
        {
            harmony.Patch(AccessTools.DeclaredMethod(typeof(ReticleLatePostProcess), "IsActive"),
                postfix: new HarmonyMethod(typeof(EmptyComposites), nameof(CheckReticle)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(ScopeLateCompositePostProcess), "IsActive"),
                postfix: new HarmonyMethod(typeof(EmptyComposites), nameof(CheckLayers)));
            begin = DelegateSupport.ConvertDelegate<CameraEvent>(new Action<ScriptableRenderContext, Camera>(Begin));
            end = DelegateSupport.ConvertDelegate<CameraEvent>(new Action<ScriptableRenderContext, Camera>(End));
            RenderPipelineManager.beginCameraRendering += begin;
            RenderPipelineManager.endCameraRendering += end;
            log.LogInfo("Empty main-view composite checks ready.");
        }
        catch (Exception error) { FallBack(error); }
    }

    // BeforeContext schedules the layers. Never infer their absence from a previous frame,
    // the player's ADS input or an unexecuted render graph.
    private static void Begin(ScriptableRenderContext context, Camera camera)
    {
        view = null;
        if (failed || camera == null || camera.cameraType != CameraType.Game ||
            camera.targetTexture != null || camera != Camera.main)
            return;
        frame = Time.frameCount;
        view = camera;
    }

    private static void End(ScriptableRenderContext context, Camera camera) => view = null;

    private static void CheckReticle(ref bool __result)
    {
        if (!__result || view == null || frame != Time.frameCount)
            return;
        try
        {
            if (ReticleLateDraw.scheduledCamera == null && ReticleLateDraw.scheduled?.Count == 0)
                __result = false;
        }
        catch (Exception error) { FallBack(error); }
    }

    private static void CheckLayers(ref bool __result)
    {
        if (!__result || view == null || frame != Time.frameCount)
            return;
        try
        {
            // Use the same predicates as the two native RenderLayer passes. Either layer
            // needs the original composite. Preserve an already prepared image too.
            if (CameraUILateDraw.LayersFor(view) == 0 && CameraUILateDraw.drawnFrame != frame &&
                ScopeLateComposite.preparedFrame != frame && !ScopeLateComposite.AnyVisible(view))
                __result = false;
        }
        catch (Exception error) { FallBack(error); }
    }

    private static void FallBack(Exception error)
    {
        failed = true;
        view = null;
        log.LogWarning($"Keeping stock composites for this session. {error.Message}");
    }

    internal static void Dispose()
    {
        view = null;
        if (begin != null) RenderPipelineManager.beginCameraRendering -= begin;
        if (end != null) RenderPipelineManager.endCameraRendering -= end;
    }
}
