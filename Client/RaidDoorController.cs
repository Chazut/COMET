using EFT;
using UnityEngine;

namespace Comet.Client;

public sealed partial class Plugin
{
    // EFT announces this instance when initializing its NavMesh links. Both consumers
    // use the same fallback for custom maps and late attachment, only once players exist.
    private BotDoorsController? raidDoorController;
    private float nextDoorControllerSearch;

    private BotDoorsController? ResolveRaidDoorController()
    {
        if (raidDoorController != null) return raidDoorController;
        if (!CanSearchForDoorController || Time.time < nextDoorControllerSearch) return null;
        nextDoorControllerSearch = Time.time + 5f;
        return raidDoorController = FindRaidDoorController();
    }

    private static BotDoorsController? FindRaidDoorController()
    {
        return UnityEngine.Object.FindObjectOfType<BotDoorsController>();
    }

    private static void NativeDoorsReady(BotDoorsController __instance)
    {
        if (Instance is { } plugin) plugin.raidDoorController = __instance;
    }

    private void ClearRaidDoorController()
    {
        raidDoorController = null;
        nextDoorControllerSearch = 0f;
    }
}
