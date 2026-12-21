using System;
using System.Collections.Generic;
using System.Diagnostics;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Mirror;
using UnityEngine;

namespace OperatorPerformance;

[BepInPlugin(Id, "Performance for OPERATOR", "0.3.8")]
[BepInProcess("OPERATOR.exe")]
public sealed class AttachmentCleanup : BasePlugin
{
    private const string Id = "local.operator.attachmentcleanup";
    private const int BatchSize = 8;
    private const int MaxDeferred = 24;
    private static readonly List<KeyValuePair<int, float>> deferred = new(MaxDeferred);
    private static BepInEx.Logging.ManualLogSource log;
    private Harmony harmony;

    public override void Load()
    {
        log = Log;
        harmony = new Harmony(Id);
        if (Config.Bind("Attachment cleanup", "Enabled", true,
                "Spread batches of expired attachment releases over adjacent offline cleanup sweeps.").Value)
            InstallCleanup();

        if (Config.Bind("Interface", "SkipHiddenMenuClipping", true,
                "Skip clipping for the local disabled PlayMenu canvas in all sessions.").Value)
            HiddenMenuClipping.Install(harmony, Log);

        if (Config.Bind("Picture in picture", "FitScopeRenderTarget", true,
                "Use a smaller native-format target for small conventional PiP lenses on your active weapon in all sessions.").Value)
            PipRenderTarget.Install(harmony, Log);
    }

    private void InstallCleanup()
    {
        var method = AccessTools.Method(typeof(LoadoutManager._UnloadSweep_d__69), "MoveNext");
        if (method == null)
        {
            Log.LogWarning("Cleanup hook unavailable on this game build. Using the original cleanup.");
            return;
        }

        harmony.Patch(method, prefix: new HarmonyMethod(typeof(AttachmentCleanup), nameof(BeforeSweep)),
            finalizer: new HarmonyMethod(typeof(AttachmentCleanup), nameof(AfterSweep)));
        Log.LogInfo("Offline attachment cleanup ready. Releases still use the game's reference checks.");
    }

    public override bool Unload()
    {
        harmony?.UnpatchSelf();
        PipRenderTarget.Dispose();
        return true;
    }

    internal static bool IsOfflineSession()
    {
        NetworkManagerVectorGames network = NetworkManagerVectorGames.instance;
        return network != null && network.OfflineTransport != null && Transport.active == network.OfflineTransport;
    }

    private static void BeforeSweep(LoadoutManager._UnloadSweep_d__69 __instance, out long __state)
    {
        __state = 0;
        float now = Time.unscaledTime;
        if (LoadoutManager.LoadingLoadout || __instance._resumeAt_5__4 > now)
            return;

        if (!IsOfflineSession())
            return;

        var banks = LoadoutManager._banks;
        var due = banks != null && banks.Length > 0 ? banks[0]?.DueAt : null;
        // The stock sweep can process this entire bank without a second enumeration.
        if (due == null || due.Count <= BatchSize)
            return;

        int eligible = 0;
        foreach (var entry in due)
        {
            if (!float.IsFinite(entry.Value) || entry.Value > now || ++eligible <= BatchSize)
                continue;
            deferred.Add(new KeyValuePair<int, float>(entry.Key, entry.Value));
            if (deferred.Count == MaxDeferred)
                break;
        }

        // Hide only deadlines for this call. The original coroutine still owns each release.
        foreach (var entry in deferred)
            due[entry.Key] = float.PositiveInfinity;

        if (deferred.Count != 0)
            __state = Stopwatch.GetTimestamp();
    }

    private static void AfterSweep(LoadoutManager._UnloadSweep_d__69 __instance, long __state, Exception __exception)
    {
        if (__state == 0 && deferred.Count == 0)
            return;

        var banks = LoadoutManager._banks;
        var due = banks != null && banks.Length > 0 ? banks[0]?.DueAt : null;
        if (due != null)
        {
            foreach (var entry in deferred)
            {
                if (due.TryGetValue(entry.Key, out float current) && float.IsPositiveInfinity(current))
                    due[entry.Key] = entry.Value;
            }
        }

        int deferredCount = deferred.Count;
        deferred.Clear();
        if (__exception == null && deferredCount > 0)
        {
            // The sweep normally backs off by the full unload delay. Drain this already-expired batch on its next tick.
            __instance._resumeAt_5__4 = MathF.Min(__instance._resumeAt_5__4, Time.unscaledTime + 0.9f);
        }

        if (__state != 0)
        {
            double milliseconds = (Stopwatch.GetTimestamp() - __state) * 1000.0 / Stopwatch.Frequency;
            if (deferredCount > 0 || milliseconds >= 2.0)
                log.LogInfo($"Attachment sweep took {milliseconds:0.00} ms with {deferredCount} expired entries left for the next tick.");
        }
    }
}
