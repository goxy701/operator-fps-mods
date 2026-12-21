using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Mirror;
using Steamworks;
using UnityEngine;
using VectorGames;

namespace OperatorFlatScopes;

internal static class PrivateCoop
{
    private const string LobbyFlag = "clearsights_coop";
    private const string MemberFlag = "clearsights_build";
    private const string ReadyFlag = "clearsights_ready";
    private static ConfigEntry<bool> enabled;
    private static ConfigEntry<bool> allLobbies;
    private static ManualLogSource log;
    private static string manifest;
    private static ELobbyType requestedType = ELobbyType.k_ELobbyTypePublic;
    private static CSteamID restrictedLobby;
    private static CSteamID advertisedLobby;
    private static CSteamID participatingLobby;
    private static string hostStamp;
    private static CSteamID verifiedLobby;
    private static float nextCheck;
    private static float verifiedUntil;
    private static bool failed;

    internal static void Install(Harmony harmony, ConfigEntry<bool> optIn, ConfigEntry<bool> multiplayer, ManualLogSource logger)
    {
        enabled = optIn;
        allLobbies = multiplayer;
        log = logger;
        harmony.Patch(AccessTools.DeclaredMethod(typeof(SteamLobby), "Update"),
            postfix: new HarmonyMethod(typeof(PrivateCoop), nameof(Refresh)));
        harmony.Patch(AccessTools.Method(typeof(SteamMatchmaking), nameof(SteamMatchmaking.CreateLobby)),
            postfix: new HarmonyMethod(typeof(PrivateCoop), nameof(RecordLobbyRequest)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(SteamLobby), "OnLobbyCreated"),
            postfix: new HarmonyMethod(typeof(PrivateCoop), nameof(RecordLobbyCreated)));
        harmony.Patch(AccessTools.Method(typeof(SteamMatchmaking), nameof(SteamMatchmaking.SetLobbyType)),
            postfix: new HarmonyMethod(typeof(PrivateCoop), nameof(RecordLobbyType)));
    }

    internal static bool AllowsOptics()
    {
        var network = NetworkManagerVectorGames.instance;
        var lobby = SteamLobby.singleton;
        if (network != null && network.OfflineTransport != null && Transport.active == network.OfflineTransport &&
            (lobby == null || !lobby.lobbyID.IsValid() || lobby.HostingSolo))
            return true;
        if (allLobbies.Value)
            return NetworkClient.isConnected && lobby != null && lobby.lobbyID.IsValid();
        return enabled.Value && Time.realtimeSinceStartup < verifiedUntil &&
            lobby != null && lobby.lobbyID == verifiedLobby && IsCoop() &&
            (!NetworkServer.active || IsRestricted(lobby.lobbyType));
    }

    private static bool IsCoop() => NetworkClient.isConnected && OperationsManager.singleton != null &&
        OperationsManager.IsPveMode(OperationsManager.singleton.NetworkCurrentGameMode);

    private static bool IsRestricted(ELobbyType type) => type is ELobbyType.k_ELobbyTypePrivate or ELobbyType.k_ELobbyTypeFriendsOnly;

    private static void RecordLobbyRequest(ELobbyType __0) => requestedType = __0;

    private static void RecordLobbyCreated(SteamLobby __instance, LobbyCreated_t __0, bool __1)
    {
        var created = new CSteamID(__0.m_ulSteamIDLobby);
        if (!__1 && __0.m_eResult == EResult.k_EResultOK && __instance.lobbyID == created)
        {
            RecordLobbyType(created, requestedType, true);
            requestedType = ELobbyType.k_ELobbyTypePublic;
        }
    }

    private static void RecordLobbyType(CSteamID __0, ELobbyType __1, bool __result)
    {
        if (!__result || SteamLobby.singleton?.lobbyID != __0)
            return;
        var updatedLobby = IsRestricted(__1) ? __0 : default;
        if (updatedLobby == restrictedLobby)
            return;
        verifiedUntil = 0;
        restrictedLobby = updatedLobby;
        if (restrictedLobby.IsValid())
            hostStamp = Guid.NewGuid().ToString("N");
        nextCheck = 0;
    }

    private static void Refresh(SteamLobby __instance)
    {
        bool verify = enabled.Value && !allLobbies.Value;
        if (failed || (!verify && advertisedLobby == default && participatingLobby == default))
            return;
        float now = Time.realtimeSinceStartup;
        if (now < nextCheck)
            return;
        nextCheck = now + 0.25f;
        verifiedUntil = 0;

        try
        {
            var lobby = __instance.lobbyID;
            if (!lobby.IsValid() || __instance.HostingSolo)
            {
                advertisedLobby = default;
                participatingLobby = default;
                restrictedLobby = default;
                return;
            }
            // Steam can acknowledge the restricted lobby before Mirror connects its local client.
            if (!NetworkClient.isConnected)
                return;
            var self = SteamUser.GetSteamID();
            var owner = SteamMatchmaking.GetLobbyOwner(lobby);
            if (!owner.IsValid())
                return;
            bool hosting = owner == self && NetworkServer.active;
            bool authorize = hosting && verify && restrictedLobby == lobby && IsRestricted(__instance.lobbyType);
            string hostFlag = SteamMatchmaking.GetLobbyData(lobby, LobbyFlag) ?? "";
            string ownerPrefix = owner + ":";
            string expected = ownerPrefix + hostStamp;
            if (authorize && hostFlag != expected)
            {
                SteamMatchmaking.DeleteLobbyData(lobby, ReadyFlag);
                if (SteamMatchmaking.SetLobbyData(lobby, LobbyFlag, expected))
                    advertisedLobby = lobby;
                return;
            }
            if (hosting && !authorize && hostFlag.StartsWith(ownerPrefix, StringComparison.Ordinal))
            {
                SteamMatchmaking.DeleteLobbyData(lobby, ReadyFlag);
                if (SteamMatchmaking.DeleteLobbyData(lobby, LobbyFlag))
                    advertisedLobby = default;
            }
            if (!verify || !hostFlag.StartsWith(ownerPrefix, StringComparison.Ordinal) || (hosting && !authorize))
            {
                if (participatingLobby == lobby)
                    SteamMatchmaking.SetLobbyMemberData(lobby, MemberFlag, "");
                participatingLobby = default;
                return;
            }

            manifest ??= BuildManifest();
            string build = hostFlag + ":" + manifest;
            if (SteamMatchmaking.GetLobbyMemberData(lobby, self, MemberFlag) != build)
                SteamMatchmaking.SetLobbyMemberData(lobby, MemberFlag, build);
            participatingLobby = lobby;
            int members = SteamMatchmaking.GetNumLobbyMembers(lobby);
            bool matches = members > 0 && (!hosting || NetworkServer.connections.Count == members);
            for (int i = 0; matches && i < members; i++)
            {
                var member = SteamMatchmaking.GetLobbyMemberByIndex(lobby, i);
                matches = member.IsValid() && SteamMatchmaking.GetLobbyMemberData(lobby, member, MemberFlag) == build;
            }
            string hostReady = SteamMatchmaking.GetLobbyData(lobby, ReadyFlag);
            if (hosting && matches && hostReady != build)
                SteamMatchmaking.SetLobbyData(lobby, ReadyFlag, build);
            if (hosting && !matches && !string.IsNullOrEmpty(hostReady))
                SteamMatchmaking.DeleteLobbyData(lobby, ReadyFlag);
            if (matches && (hosting || hostReady == build))
            {
                verifiedLobby = lobby;
                verifiedUntil = now + 0.5f;
            }
        }
        catch (Exception error)
        {
            failed = true;
            log.LogWarning($"Clear Sights co-op verification disabled for this launch. {error.Message}");
        }
    }

    private static string BuildManifest()
    {
        var entries = new StringBuilder();
        using var hash = SHA256.Create();
        foreach (var plugin in IL2CPPChainloader.Instance.Plugins.Values.OrderBy(item => item.Metadata.GUID, StringComparer.Ordinal))
        {
            using var file = File.OpenRead(plugin.Location);
            entries.Append(plugin.Metadata.GUID).Append(' ').Append(Convert.ToHexString(hash.ComputeHash(file))).Append('\n');
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(entries.ToString())));
    }
}
