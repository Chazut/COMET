using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;
using Comet.Core;
using HarmonyLib;
using SAIN.Models.Structs;
using SAIN.Preset.Shared.Enums;
using UnityEngine;

var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../"));
var paths = new[]
{
    root + "references/sain-4.5.1",
    root + "Client/bin/Release/netstandard2.1",
    "C:/Games/SPT-4.1/EscapeFromTarkov_Data/Managed",
    "C:/Games/SPT-4.1/BepInEx/core",
    "C:/Games/SPT-4.1/BepInEx/plugins",
    "C:/Games/SPT-4.1/BepInEx/plugins/spt",
};
AssemblyLoadContext.Default.Resolving += (_, name) =>
{
    var path = paths.Select(p => Path.Combine(p, name.Name + ".dll")).FirstOrDefault(File.Exists);
    return path == null ? null : AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
};
Audit.Run(root);

static class Audit
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Run(string root)
    {
        var probe = new Comet.IntegrationProbe.ProbeHarmony();
        Comet.IntegrationProbe.Plugin.Run(probe);
        Comet.IntegrationProbe.TranspilerAudit.CheckNativeCoverFallback();
        Comet.IntegrationProbe.TranspilerAudit.CheckPistolSwitchTimer();
        if (probe.Errors.Count > 0)
            throw new Exception(string.Join("\n", probe.Errors.Distinct()));
        CheckContactHooks(probe);
        var selectDoorLeg = typeof(Comet.Client.Plugin).GetMethod("SelectDoorLeg", BindingFlags.NonPublic | BindingFlags.Static)!;
        var pathType = selectDoorLeg.GetParameters()[2].ParameterType;
        var manual = selectDoorLeg.GetParameters()[0].ParameterType.Assembly.GetType(
            selectDoorLeg.GetParameters()[0].ParameterType.Namespace + ".BotPathDataManual", true)!;
        var goal = RuntimeHelpers.GetUninitializedObject(pathType);
        var old = RuntimeHelpers.GetUninitializedObject(pathType);
        // NavMeshPath has a Unity native finalizer; these are managed identity tokens only.
        GC.SuppressFinalize(goal);
        GC.SuppressFinalize(old);
        var active = RuntimeHelpers.GetUninitializedObject(manual);
        var queued = RuntimeHelpers.GetUninitializedObject(manual);
        var route = manual.GetProperty("NavMeshPath")!;
        route.SetValue(active, old);
        route.SetValue(queued, goal);
        object? Pick(object? pending, object? moving) => selectDoorLeg.Invoke(null, new[] { pending, moving, goal });
        if (!ReferenceEquals(Pick(queued, active), queued) || !ReferenceEquals(Pick(null, queued), queued)
            || Pick(null, active) != null || Pick(null, null) != null)
            throw new Exception("Door route ownership must follow the issued SAIN route across queue promotion.");
        route.SetValue(queued, old);
        if (Pick(queued, active) != null)
            throw new Exception("A recycled door buffer may no longer be claimed.");
        using var performanceManifest = JsonDocument.Parse(
            File.ReadAllText(root + "Client/obj/fault-boundaries/performance-manifest.json"));
        var nativeTimers = performanceManifest.RootElement.EnumerateArray()
            .Where(x => x.GetProperty("file").GetString() == "LiquidwarpFixesAdapter")
            .ToDictionary(x => x.GetProperty("method").GetString()!, x => x.GetProperty("module").GetString());
        foreach (var hook in new[] { "FixPathVision", "SavePathCache", "RestoreDeferredPathCache", "ClearPathCache",
            "FixEnemyActivity", "FixEnemyIdentity", "BeginGrenadePrediction", "EndGrenadePrediction",
            "FixGrenadePrediction", "FixGrenadeSegment", "FlushNativeFixes" })
            if (nativeTimers[hook] != "LiquidwarpFixes." + hook)
                throw new Exception("Missing native performance timer for " + hook);
        var smoothing = performanceManifest.RootElement.EnumerateArray()
            .Single(x => x.GetProperty("method").GetString() == "SmoothingElapsed");
        if (nativeTimers.ContainsKey("NativeFixScope") || nativeTimers.ContainsKey("CountNativeFix")
            || smoothing.GetProperty("module").GetString() != "NativeTiming.PoseStep"
            || smoothing.GetProperty("alternateModule").GetString() != "NativeTiming.LeanStep")
            throw new Exception("Shared helpers must be billed to their caller and pose/lean measured separately.");
        using var manifest = JsonDocument.Parse(
            File.ReadAllText(root + "Client/obj/fault-boundaries/integration-manifest.json")
        );
        IntegrationContract.ValidateHooks(
            probe.Hooks.Select(h => (h.Target, h.Kind, h.Callback)),
            manifest
                .RootElement.GetProperty("RequiredCallbacks")
                .EnumerateArray()
                .Select(v => v.GetString()!)
        );
        var dir = Path.Combine(root, "artifacts/i01");
        Directory.CreateDirectory(dir);
        File.WriteAllText(
            Path.Combine(dir, "registrations.json"),
            JsonSerializer.Serialize(
                probe.Hooks,
                new JsonSerializerOptions { WriteIndented = true }
            )
        );
        Console.WriteLine(
            $"I01 real-DLL registration audit: {probe.Hooks.Count} hooks, {probe.Hooks.Select(h => h.Target).Distinct().Count()} target methods; {probe.Transpilers} real-IL transpiler applications. No detours installed."
        );
        // Metadata preparation runs against the actual built client, without JITing Unity
        // callbacks on the .NET test host or executing any game action.
        var client = typeof(Comet.Client.Plugin).Assembly;
        var medOperation = typeof(EFT.Player.MedsController.MedsInHandsOperation);
        var onMedRemoved = Calls(medOperation.GetMethod("OnEffectRemoved")!).Select(m => m.Name).ToList();
        int dequeue = onMedRemoved.IndexOf("NeedDequeue");
        int repeat = onMedRemoved.IndexOf("HaveToContinue");
        if (dequeue < 0 || repeat <= dequeue || onMedRemoved.IndexOf("GoNextBodyPart") <= repeat
            || onMedRemoved.IndexOf("Finish") <= repeat
            || probe.Hooks.Count(h => h.Kind == "postfix" && h.Callback == "CheckFirstAidRepeat"
                && h.Target.EndsWith(".HaveToContinue()")) != 1
            || probe.Hooks.Count(h => h.Kind == "transpiler" && h.Callback == "RouteNativeFirstAidCheck"
                && h.Target.EndsWith(".DoFirstAid()")) != 1)
            throw new Exception("First-aid repeats must return through EFT's normal completion path after each application.");
        var shootData = typeof(SAIN.SAINComponent.Classes.SAINShootData);
        const BindingFlags nativeInstance = BindingFlags.NonPublic | BindingFlags.Instance;
        var directAim = Calls(shootData.GetMethod("AimAndShootAtEnemy", nativeInstance)!).Select(m => m.Name).ToList();
        int point = directAim.IndexOf("GetAimTarget");
        int ready = directAim.IndexOf("AimAtTarget");
        int trigger = directAim.IndexOf("ShootWhenAimComplete");
        if (point < 0 || ready <= point || trigger <= ready
            || !Calls(shootData.GetMethod("ShootWhenAimComplete", nativeInstance)!).Any(m => m.Name == "Shoot")
            || !probe.Hooks.Any(h => h.Callback == "OpeningAimPoint" && h.Target.Contains("SAINShootData.GetAimTarget"))
            || !probe.Hooks.Any(h => h.Callback == "OpeningTrigger" && h.Target.Contains("SAINShootData.ShootWhenAimComplete"))
            || !probe.Hooks.Any(h => h.Callback == "OpeningObservedShot" && h.Target.Contains("PlayerComponent.OnMakingShot")))
            throw new Exception("Opening shot must use native aim, native readiness and a real shot observation.");
        if (probe.Hooks.Count(h => h.Callback == "ObserveContactSound" && h.Target.Contains("EnemyHearing.UpdateHeardPosition")) != 1)
            throw new Exception("H01 and M14 must share one native hearing registration.");
        VerifyFeintHearing(client);
        VerifySiegeRoomLookup(client);
        VerifyDoorStateEvent();
        var plugin = typeof(Comet.Client.Plugin);
        const BindingFlags instance = BindingFlags.NonPublic | BindingFlags.Instance;
        var yieldThreat = plugin.GetMethod("YieldThreat", instance)!;
        var releaseThreat = plugin.GetMethod("ReleaseThreat", instance)!;
        var resetThreat = typeof(ThreatSelection).GetMethod(nameof(ThreatSelection.Reset))!;
        if (probe.Hooks.Count(h => h.Target.Contains("DogFightDecisionClass.CheckShallDogFight")
            && h.Kind == "transpiler" && h.Callback == "RouteCloseFightChecks") != 1)
            throw new Exception("Close-combat target and timing changes must share one patch on the native decision.");
        var nativeSelectionHooks = probe.Hooks.Where(h => h.Target.Contains("SAINEnemyController.SelectEnemy")).ToList();
        var dogFightHandoff = plugin.GetMethod("NativeDogFightSelected", BindingFlags.NonPublic | BindingFlags.Static)!;
        if (nativeSelectionHooks.Count != 1 || nativeSelectionHooks[0].Kind != "transpiler"
            || nativeSelectionHooks[0].Callback != "RouteThreatSelection" || !Calls(dogFightHandoff).Contains(yieldThreat)
            || Calls(dogFightHandoff).Contains(releaseThreat))
            throw new Exception("A07 must preserve the native selector and yield its cached choice without resetting target memory.");
        var selectThreatCalls = Calls(plugin.GetMethod("TrySelectThreat", BindingFlags.NonPublic | BindingFlags.Static)!).ToList();
        int yieldIndex = selectThreatCalls.IndexOf(yieldThreat);
        int cacheIndex = selectThreatCalls.FindIndex(m => m.Name == "CachedThreatUsable");
        if (yieldIndex < 0 || cacheIndex <= yieldIndex || Calls(yieldThreat).Contains(resetThreat)
            || !Calls(releaseThreat).Contains(resetThreat) || !Calls(releaseThreat).Contains(yieldThreat))
            throw new Exception("A07 must yield a single contact before consulting its cache and preserve memory until full release.");
        var stepInputs = Calls(plugin.GetMethod("CombatStepFrame", instance)!).ToArray();
        var leanInputs = Calls(plugin.GetMethod("LeanFrame", instance)!).Select(m => m.Name).ToList();
        if (stepInputs.Any(m => m.Name is "WeaponReady" or "get_HaveBullets" or "IsAmmoCompatible")
            || leanInputs.IndexOf("ContactGate") < 0
            || leanInputs.IndexOf("get_PlayerBones") <= leanInputs.IndexOf("ContactGate"))
            throw new Exception("Movement sampling must not query ammo, and M04 must reject the contact before reading the skeleton.");
        var readAmmo = plugin.GetMethod("TacticalAmmoCounts", BindingFlags.NonPublic | BindingFlags.Static)!;
        var chaseFrame = plugin.GetMethod("ChaseFrame", instance)!;
        var prefireCalls = Calls(plugin.GetMethod("PrefireFrame", instance)!).ToArray();
        if (!Calls(readAmmo).Any(m => m.Name == "get_BulletCount")
            || !Calls(readAmmo).Any(m => m.Name == "get_MaxBulletCount")
            || !Calls(chaseFrame).Contains(readAmmo)
            || prefireCalls.Count(m => m.Equals(chaseFrame)) != 1
            || prefireCalls.Any(m => m.Name == "GetCurrentMagazine"))
            throw new Exception("Corner pursuit and prefire must use the same native loaded-round count and capacity.");
        var planRoom = plugin.GetMethod("PlanRoomClear", instance)!;
        var selectRoom = plugin.GetMethod("EnsureDoorSession", instance)!;
        var stepRoom = Calls(plugin.GetMethod("StepDoorClear", instance)!).ToArray();
        if (!Calls(selectRoom).Contains(planRoom) || stepRoom.Contains(planRoom)
            || !stepRoom.Any(m => m.DeclaringType?.Name == "DoorRoomClear" && m.Name == "Choose")
            || !stepRoom.Any(m => m.Name == "PrepareClearGrenade"))
            throw new Exception("Room entry must plan once before approach and validate the native throw during execution.");
        var clearInputs = Calls(planRoom).Select(m => m.Name).ToHashSet();
        foreach (var input in new[] { "get_LastHeardPlace", "get_TimeSinceHeard", "get_TimeSinceLastKnownUpdated",
            "get_HaveGrenade", "get_HealthStatus", "Score" })
            if (!clearInputs.Contains(input))
                throw new Exception("Room entry is missing a native planning input: " + input);
        var closeFailure = plugin.GetMethod("CloseFailedDoorSession", instance)!;
        foreach (var name in new[] { "FinishDoor", "FinishDoorJump", "FinishDoorRun", "FinishDoorStep",
            "FinishDoorClear", "FinishDoorEntry", "EndDoorAmbush", "EndDoorSupport", "StepDoorResume" })
        {
            if (!Calls(plugin.GetMethod(name, instance)!).Contains(closeFailure))
                throw new Exception("Door failure outcome missing from the built client: " + name);
        }
        var exposureHook = typeof(Comet.Client.Plugin).GetMethod(
            "ApplyLocalExposure",
            BindingFlags.Static | BindingFlags.NonPublic
        )!;
        var exposureCalls = Calls(exposureHook).ToArray();
        if (
            !probe.Hooks.Any(h =>
                h.Callback == exposureHook.Name
                && h.Target.Contains("EnemyGainSightClass.CalcModifier")
            )
            || !exposureCalls.Any(m => m.Name == "EnterFault")
            || exposureCalls.TakeWhile(m => m.Name != "EnterFault").Any(m => m.Name == "get_IsAI")
        )
            throw new Exception(
                "The shipped sight hook must admit AI targets through the generated preflight."
            );
        var routes = probe.Hooks.Where(h => h.Callback == "RemixPathInstructions").ToArray();
        if (
            routes.Length != 8
            || !routes.Any(h => h.Target.Contains("PlayerDataExtensions.Update("))
            || probe.Hooks.Count(h => h.Callback == "RemixHearingTeardown") != 2
            || probe.Hooks.Count(h => h.Callback == "RemixCoverPathOrigin") != 2
        )
            throw new Exception("Incomplete Remix navigation/teardown coverage");
        foreach (string name in new[] { "CheckCreateNewCoverPoint", "RecheckCoverPoint" })
        {
            var target =
                typeof(SAIN.SAINComponent.SubComponents.CoverFinder.CoverAnalyzer).GetMethod(name)!;
            if (!Calls(target).Any(m => m.Name == "CheckColliderForCover"))
                throw new Exception("Cover no longer passes through the door filter: " + name);
        }
        var botManager = typeof(SAIN.Components.BotManagerComponent);
        foreach (
            var owner in new[]
            {
                botManager,
                typeof(SAIN.Components.BotController.BotSpawnController),
                typeof(SAIN.Components.BotController.SAINWeatherClass),
            }
        )
            if (owner.GetProperty("Instance")?.GetSetMethod(true) is not { IsStatic: true })
                throw new Exception("Missing owner-scoped native singleton setter: " + owner);
        Console.WriteLine(
            "Remix coverage: eight native path methods, both cover checks and hearing disposals, three singleton setters."
        );
        if (
            !probe.Hooks.Any(h =>
                h.Callback.Contains("CompatibleBullets") && h.Target.Contains("get_HaveBullets")
            )
        )
            throw new Exception("Wrong-caliber native ammo-count hook was not registered.");
        if (!probe.Hooks.Any(h => h.Kind == "prefix" && h.Callback == "BeforeGrenadeBroadcast" &&
                h.Target.Contains("GlobalEventDispatcher.ThrowGrenade(")))
            throw new Exception("First native grenade broadcast is not intercepted before delivery.");
        foreach (var (callback, getter) in new[] { ("OwnGrenadeUpdate", "get_NeedsCleanup"),
                     ("CompatibleBullets", "get_ChamberAmmoCount"), ("KeepOffEmptyMain", "get_EquipmentSlot") })
        {
            var methods = Calls(plugin.GetMethod(callback, BindingFlags.NonPublic | BindingFlags.Static)!)
                .Select(m => m.Name).ToList();
            if (methods.IndexOf(getter) < 0 || methods.IndexOf(getter) >= methods.IndexOf("EnterFault") ||
                methods.Contains("EnsureClearEvents"))
                throw new Exception("Idle callback did not take its cheap path: " + callback);
        }
        var magazineCheck = typeof(EFT.InventoryLogic.Magazine).GetMethod("IsAmmoCompatible")!;
        if (
            !Calls(magazineCheck).Any(m => m.Name == "CanAccept")
            || !Calls(magazineCheck).Any(m => m.Name == "get_Last")
        )
            throw new Exception("Native magazine/chamber next-cartridge contract changed.");
        Console.WriteLine(
            "Wrong-caliber integration: native HaveBullets hook and next-cartridge chamber contract verified."
        );
        // Use the installed EFT bodies, not a stub that accepts Pickup in every state.
        var movingPickup = typeof(EFT.MovePlayerState).GetMethod("Pickup")!;
        var idlePickup = typeof(EFT.IdlePlayerState).GetMethod("Pickup")!;
        if (Calls(movingPickup).Any() || !Calls(idlePickup).Any(m => m.Name == "OverrideState"))
            throw new Exception(
                "Native pickup state contract changed; review the movement-to-idle retry."
            );
        var animatedPickup = typeof(EFT.Player)
            .Assembly.GetType("EFT.PickUpState", true)!
            .GetMethod("ManualAnimatorMoveUpdate")!;
        if (
            !Calls(animatedPickup).Any(m => m.DeclaringType == typeof(Action) && m.Name == "Invoke")
        )
            throw new Exception(
                "Native pickup animation no longer invokes its inventory-ready callback."
            );
        Console.WriteLine(
            "Native pickup real-DLL audit: moving no-op, idle override and animation callback confirmed."
        );
        // Check the shipped callbacks, not only helper behavior against stubs.
        var fire = client
            .GetType("Comet.Client.TacticalSteeringFire", true)!
            .GetMethod("TryShoot", BindingFlags.Static | BindingFlags.NonPublic)!;
        foreach (
            var pair in new[]
            {
                ("CrossfireAction", "OnSteeringTicked"),
                ("Plugin", "SteerPostCombat"),
                ("Plugin", "ChaseSteering"),
                ("Plugin", "FeintSteering"),
                ("Plugin", "SteerRelocationHold"),
            }
        )
        {
            var callback = client
                .GetType("Comet.Client." + pair.Item1, true)!
                .GetMethod(
                    pair.Item2,
                    BindingFlags.Static
                        | BindingFlags.Instance
                        | BindingFlags.Public
                        | BindingFlags.NonPublic
                )!;
            if (!Calls(callback).Any(m => Equals(m, fire)))
                throw new Exception("Steering override omitted native firing: " + pair);
        }
        var feintUpdate = plugin.GetMethod("RefreshFeint", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var feintSteering = plugin.GetMethod("FeintSteering", BindingFlags.Static | BindingFlags.NonPublic)!;
        var magazineCalls = Calls(feintUpdate).Select(m => m.Name)
            .Where(n => n is "get_VisiblePathPoint" or "RequestMagazineCheck" or "CheckAmmo");
        var steeringCalls = Calls(feintSteering).Select(m => m.Name)
            .Where(n => n is "TryShoot" or "get_VisiblePathPoint" or "get_LookPoint" or "LookToPoint");
        if (!magazineCalls.SequenceEqual(new[] { "get_VisiblePathPoint", "RequestMagazineCheck", "CheckAmmo" })
            || !steeringCalls.SequenceEqual(new[] { "TryShoot", "get_LookPoint", "LookToPoint" }))
            throw new Exception("M14 must capture the SAIN path point before CheckAmmo and try native fire before watching it.");
        var postSteering = client.GetType("Comet.Client.PostCombatAction", true)!.GetMethod("OnSteeringTicked")!;
        if (!Calls(postSteering).Contains(plugin.GetMethod("SteerPostCombat", BindingFlags.Static | BindingFlags.NonPublic)))
            throw new Exception("Post-combat steering does not use the timed H04 owner.");
        var fireCalls = Calls(fire).Select(m => m.Name).ToArray();
        if (
            !fireCalls.Contains("ShootAnyVisibleEnemies")
            || !fireCalls.Contains("TrySuppressAnyEnemy")
        )
            throw new Exception("Native tactical fire bindings absent");
        Console.WriteLine(
            "Five shipped steering overrides preserve native multi-target firing; suppression bindings verified."
        );
        RuntimeHelpers.RunClassConstructor(
            client.GetType("Comet.Client.SourceCoverAccess", true)!.TypeHandle
        );
        Console.WriteLine(
            "zzap native cover arrival accessors: official SAIN bindings initialized."
        );
        foreach (
            var hook in new[]
            {
                "SeasonalCoverCandidate",
                "SeasonalCoverPosition",
                "SeasonalCoverSelection",
                "SeasonalCoverRetained",
                "SeasonalCoverMove",
            }
        )
            if (!probe.Hooks.Any(h => h.Callback.Contains(hook)))
                throw new Exception("Seasonal cover hook missing: " + hook);
        var nativeCoverType = typeof(SAIN.SAINComponent.Classes.SAINCoverClass);
        var nativePointType = typeof(SAIN.SAINComponent.SubComponents.CoverFinder.CoverPoint);
        var cover = RuntimeHelpers.GetUninitializedObject(nativeCoverType);
        var invalid = RuntimeHelpers.GetUninitializedObject(nativePointType);
        var valid = RuntimeHelpers.GetUninitializedObject(nativePointType);
        var inUse = nativeCoverType.GetProperty("CoverInUse")!;
        var moving = nativeCoverType.GetProperty("CoverPoint_MovingTo")!;
        inUse.SetValue(cover, invalid);
        moving.SetValue(cover, valid);
        var forget = client
            .GetType("Comet.Client.SourceCoverAccess", true)!
            .GetMethod("Forget", BindingFlags.Static | BindingFlags.NonPublic)!;
        forget.Invoke(null, new[] { cover, invalid });
        if (inUse.GetValue(cover) != null || !ReferenceEquals(moving.GetValue(cover), valid))
            throw new Exception("Seasonal release changed another native cover route");
        moving.SetValue(cover, invalid);
        forget.Invoke(null, new[] { cover, invalid });
        if (moving.GetValue(cover) != null)
            throw new Exception("Seasonal release retained invalid native movement target");
        Console.WriteLine(
            "Seasonal cover: five callbacks registered; shipped release method verified against real SAIN state/accessors (no Unity callbacks)."
        );
        var roleAdapter = client.GetType("Comet.Client.EnemyRoleCapture", true)!;
        var flags = BindingFlags.Static | BindingFlags.NonPublic;
        var roleCache = roleAdapter.GetField("identifications", flags)!.GetValue(null)!;
        var cacheType = roleCache.GetType();
        var key = RuntimeHelpers.GetUninitializedObject(typeof(EFT.Player));
        var value = RuntimeHelpers.GetUninitializedObject(cacheType.GetGenericArguments()[1]);
        cacheType.GetMethod("Add")!.Invoke(roleCache, new[] { key, value });
        roleAdapter.GetMethod("ClearRaid", flags)!.Invoke(null, null);
        if ((bool)cacheType.GetMethod("TryGetValue")!.Invoke(roleCache, new object?[] { key, null })!)
            throw new Exception("Finished raid still has an identification for a retained player");
        var travelUpdate = plugin.GetMethod("CoverTravelUpdate", flags)!;
        if (Calls(travelUpdate).Count(m => m.Name == "TravelFrame") != 1)
            throw new Exception("Cover travel must sample its decision inputs once per update");
        var capture = client.GetType("Comet.Client.ZzapUtilityCapture", true)!;
        var rankInputs = Calls(capture.GetMethod("Fill", flags)!).Select(m => m.Name).ToHashSet();
        if (!rankInputs.IsSupersetOf(new[] { "get_HaveGrenade", "get_PathLength", "get_BotDistanceFromLastKnown",
            "get_HealthStatus", "AssessHiddenGrenade" }))
            throw new Exception("The shipped client is missing native inputs for hidden grenade scoring.");
        var sightCalls = Calls(roleAdapter.GetMethod("Observe", flags)!)
            .Select(m => m.Name)
            .ToArray();
        if (
            !sightCalls.Contains("get_LastSquadSeenPlace")
            || !sightCalls.Contains("get_LastSeenPlace")
            || !sightCalls.Contains("get_IsVisible")
            || !sightCalls.Contains("get_IsAI")
        )
            throw new Exception(
                "Personal or squad visual role evidence is missing from the shipped client."
            );
        var raidClock = Calls(roleAdapter.GetMethod("RaidProgress", flags)!)
            .Select(m => m.Name)
            .ToArray();
        if (!raidClock.Contains("get_PastTime") || !raidClock.Contains("get_SessionTime"))
            throw new Exception("Role recognition no longer uses the game raid clock.");
        var moreBots = "C:/Games/SPT-4.1/BepInEx/plugins/MoreBotsPlugin/MoreBotsPlugin.dll";
        if (client.GetReferencedAssemblies().Any(a => a.Name == "MoreBotsPlugin"))
            throw new Exception("MoreBots became a hard dependency");
        if (File.Exists(moreBots))
        {
            var manager = AssemblyLoadContext
                .Default.LoadFromAssemblyPath(moreBots)
                .GetType("MoreBotsAPI.Components.FactionManager", true)!;
            if (
                manager.GetField("WildSpawnTypeFactionDict")?.FieldType
                != typeof(Dictionary<EFT.WildSpawnType, List<string>>)
            )
                throw new Exception("Installed MoreBots faction registry is incompatible.");
            Console.WriteLine(
                "Enemy roles: shipped SAIN visual evidence, EFT raid clock and installed MoreBots faction registry verified."
            );
        }
        var warmup = client.GetType("Comet.Client.DiagnosticWarmup", true)!;
        var prepare = warmup.GetMethod("Prepare", BindingFlags.Static | BindingFlags.NonPublic)!;
        const BindingFlags internalStatic = BindingFlags.Static | BindingFlags.NonPublic;
        var diagnostics = client.GetType("Comet.Client.Diagnostics", true)!;
        var settings = (Newtonsoft.Json.JsonSerializerSettings)diagnostics.GetField("SnapshotJson", internalStatic)!.GetValue(null)!;
        var resolver = settings.ContractResolver!;
        var report = prepare.Invoke(null, new object[] { client, resolver, false })!;
        object Read(string name) =>
            report
                .GetType()
                .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(report)!;
        int contracts = (int)Read("Contracts"),
            failed = (int)Read("Failed");
        var unavailable = ((IEnumerable<string>)Read("Unavailable")).ToArray();
        // EFT's unsealed delegate classes are accepted by Unity Mono, but rejected by
        // CoreCLR. Restrict the exception to the affected event-wiring methods.
        bool KnownHostLimitation(string s) =>
            s.Contains("delegate classes must be sealed")
            && (
                s.StartsWith("Comet.Client.Plugin.EnsureClearEvents:")
                || s.StartsWith("Comet.Client.Plugin.ClearRoomEvents:")
                || (s.StartsWith("Comet.Client.OpenLeafCarver.Register:") || s.StartsWith("Comet.Client.OpenLeafCarver.Dispose:"))
                    && s.Contains("'EFT.Interactive.WorldInteractiveObjectInteract'")
                || s.StartsWith("Comet.Client.Plugin+<>c__DisplayClass")
                    && s.Contains(".<EndRaid>b__")
            );
        if (
            contracts < 400
            || failed != unavailable.Length
            || unavailable.Any(s => !KnownHostLimitation(s))
        )
            throw new Exception(
                $"Client warmup incomplete: {contracts} contracts, {failed} failures: "
                    + string.Join("; ", unavailable)
            );
        Console.WriteLine(
            $"Actual client diagnostic metadata: {contracts} contracts, {failed} known CoreCLR/native-delegate limitations; {Read("Milliseconds"):F1} ms before raids. Mono JIT preparation requires the game."
        );
        int Readers(string name) =>
            (int)
                resolver
                    .GetType()
                    .GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic)!
                    .GetValue(resolver)!;
        if (Readers("WritersPrepared") < 400 || Readers("ReadersPrepared") == 0 || Readers("ReadersFallback") != 0)
            throw new Exception("Client typed writers or fallback readers not prepared");
        var contractsBuilt = resolver.GetType().GetProperty("ContractsBuilt", BindingFlags.Instance | BindingFlags.NonPublic)!;
        (long, int, int) Totals() => ((long)contractsBuilt.GetValue(resolver)!, Readers("ReadersPrepared"), Readers("WritersPrepared"));
        var beforeContact = Totals();
        var action = client.GetType("Comet.Client.EssentialReplay", true)!.GetMethod("ActionEvent", internalStatic)!;
        var json = (string)action.Invoke(null, new object[] { "raid", 1L, "M03", "performed", "CornerPeek", 10f, "p", "PMC", "b" })!;
        var choice = new VisibleChoice { Decision = VisibleTactic.Shoot, Candidates = { new Candidate { Decision = "Shoot", Score = 1 } } };
        var detailed = (string)diagnostics.GetMethod("Serialize", internalStatic)!.Invoke(null, new object[] { choice })!;
        if (!json.Contains("\"decision\":\"CornerPeek\"") || !detailed.Contains("\"score\":1.0") || Totals() != beforeContact)
            throw new Exception("First essential and detailed contact must reuse the pre-raid serializer metadata.");
        Console.WriteLine(
            $"Actual client diagnostic readers: {Readers("ReadersPrepared")} compiled, {Readers("ReadersFallback")} fallback; no payload getter executed."
        );
    }

    private static void VerifyDoorStateEvent()
    {
        using var stream = File.OpenRead(typeof(EFT.Interactive.Door).Assembly.Location);
        using var pe = new PEReader(stream);
        var metadata = pe.GetMetadataReader();
        TypeDefinitionHandle DoorType(string name) => metadata.TypeDefinitions.Single(h =>
        {
            var type = metadata.GetTypeDefinition(h);
            return metadata.StringComparer.Equals(type.Namespace, "EFT.Interactive") && metadata.StringComparer.Equals(type.Name, name);
        });
        var door = metadata.GetTypeDefinition(DoorType("WorldInteractiveObject"));
        var doorEvent = door.GetEvents().Select(metadata.GetEventDefinition)
            .Single(e => metadata.StringComparer.Equals(e.Name, "OnDoorStateChanged"));
        var accessors = doorEvent.GetAccessors();
        if (doorEvent.Type != DoorType("WorldInteractiveObjectInteract") || accessors.Adder.IsNil || accessors.Remover.IsNil)
            throw new Exception("The native door state event contract changed.");
    }

    private static void VerifyFeintHearing(Assembly client)
    {
        var type = client.GetType("Comet.Client.ContactHeardSound", true)!;
        var sample = Activator.CreateInstance(type)!;
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var record = type.GetMethod("Record", flags)!.CreateDelegate<Action<SAINHearingReport, float>>(sample);
        var approaching = type.GetMethod("IsCloserStep", flags)!.CreateDelegate<Func<float, Vector3, Vector3, bool>>(sample);
        var listener = new Vector3(10, 0, 0);
        var known = new Vector3(35, 0, 0);
        void Hear(SAINSoundType kind, Vector3 position, float at) =>
            record(new SAINHearingReport { soundType = kind, position = position }, at);
        var close = new Vector3(34.99f, 0, 0);
        Hear(SAINSoundType.FootStep, close, 10);
        if (!approaching(10, listener, known) || !approaching(14.999f, listener, known) || approaching(15, listener, known))
            throw new Exception("A single closer footstep counts for strictly less than five seconds.");
        Hear(SAINSoundType.Sprint, known, 15);
        if (approaching(15, listener, known))
            throw new Exception("Equal distance is not an approach.");
        Hear(SAINSoundType.Sprint, new Vector3(11, 30, 0), 16);
        if (approaching(16, listener, known))
            throw new Exception("Hearing distance must include elevation.");
        Hear(SAINSoundType.Sprint, close, 17);
        if (!approaching(17, listener, known))
            throw new Exception("A closer sprint must count too.");
        foreach (var kind in new[] { SAINSoundType.Door, SAINSoundType.Reload, SAINSoundType.Jump, SAINSoundType.Shot })
        {
            Hear(kind, listener, 18);
            if (approaching(18, listener, known))
                throw new Exception("A later " + kind + " must supersede the movement cue.");
        }
        Console.WriteLine("M14 hearing: first step, expiry, 3D range, sprint and replacement sounds verified.");
    }

    private static void VerifySiegeRoomLookup(Assembly client)
    {
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var field = typeof(Audio.SpatialSystem.SpatialAudioSystem).GetField("_audioRoomStorage", fields);
        if (field?.FieldType != typeof(Audio.SpatialSystem.AudioRoomStorage)
            || field.FieldType.GetField("_validSpatialAudioRooms", fields)?.FieldType != typeof(List<SpatialAudioRoom>))
            throw new Exception("The native validated-room registry changed.");

        foreach (var (type, method) in new[]
        {
            ("SiegeRoomCatalog", "Refresh"), ("SiegeRoomCatalog", "RoomAt"), ("SiegeBuilding", "Read"),
        })
        {
            var target = client.GetType("Comet.Client." + type, true)!
                .GetMethod(method, fields | BindingFlags.Static)!;
            if (!Calls(target).Any(m => m.DeclaringType?.Name == "PerformanceCapture" && m.Name == "Enter"))
                throw new Exception("Missing siege performance scope for " + target);
        }
        var reader = client.GetType("Comet.Client.SiegeBuilding", true)!.GetMethod("Read", fields | BindingFlags.Static)!;
        var exitChecks = Calls(reader).ToArray();
        if (exitChecks.Any(m => m.Name == "FindDoor" && m.DeclaringType == typeof(EFT.GameWorld))
            || !exitChecks.Any(m => m.Name == "Find" && m.DeclaringType?.Name == "LocalDoorLookup")
            || !exitChecks.Any(m => m.Name == "WalkableOpening"))
            throw new Exception("S11 must resolve named doors locally and validate doorless exterior passages.");
        Console.WriteLine("S11 real-DLL audit passed for local doors, doorless passages, the EFT registry and performance scopes.");
    }

    private static void CheckContactHooks(Comet.IntegrationProbe.ProbeHarmony probe)
    {
        if (probe.Hooks.Any(h => h.Target.Contains(".UpdateVisibleState("))
            || probe.Hooks.Single(h => h.Target.Contains(".ShallKnowEnemy(")).Callback != "ApplyKnownContactRules"
            || !probe.Hooks.Single(h => h.Callback == "CloseVisibleAdded").Target.Contains(".EnemyList.AddOrRemoveEnemy("))
            throw new Exception("Only native list transitions and one known-contact postfix should be hooked.");

        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
        var dispatch = typeof(Comet.Client.Plugin).GetMethod("ApplyKnownContactRules", flags)!;
        var rules = Calls(dispatch).Select(m => m.Name).Where(n => n is "CheckSearchedPlace" or "LeaveAvoidedContact");
        if (!rules.SequenceEqual(new[] { "CheckSearchedPlace", "LeaveAvoidedContact" }))
            throw new Exception("A native/search rejection must precede the avoidance rule.");

        var listOwner = typeof(SAIN.SAINComponent.Classes.EnemyClasses.SAINEnemyController);
        var subscription = Calls(listOwner.GetMethod("EnemyAdded", BindingFlags.NonPublic | BindingFlags.Instance)!)
            .Select(m => m.Name).ToList();
        var visible = subscription.IndexOf("get_VisibleEnemies");
        if (visible < 0 || !subscription.Skip(visible + 1).TakeWhile(n => n != "Subscribe").Contains("get_OnVisionChange"))
            throw new Exception("SAIN must bind this bot's visible list to its personal sight signal.");
        var filter = Calls(typeof(Comet.Client.Plugin).GetMethod("CloseVisibleAdded", flags)!)
            .TakeWhile(m => m.Name != "EnterFault").Select(m => m.Name).ToArray();
        if (!filter.Contains("get_VisibleEnemies") || !filter.Contains("get_IsVisible"))
            throw new Exception("Other lists and hidden contacts must be filtered before processing acquisitions.");

        // Drive the same SAIN signal fired by UpdateVisibleState, including a forced loss
        // and reacquisition within one frame. Check that the list callback is synchronous.
        var enemy = (SAIN.SAINComponent.Classes.EnemyClasses.Enemy)RuntimeHelpers.GetUninitializedObject(
            typeof(SAIN.SAINComponent.Classes.EnemyClasses.Enemy));
        var signal = new SAIN.SAINComponent.Classes.EnemyClasses.EnemyEvents.EnemyToggleEventTimeTracked(enemy, false);
        var events = new List<(int, bool)>();
        int step = 0;
        signal.OnToggle += (visible, observed) => {
            if (!ReferenceEquals(observed, enemy)) throw new Exception("Wrong contact");
            events.Add((step, visible));
        };
        bool[] samples = { false, false, true, true, false, true, true, false };
        for (; step < samples.Length; step++)
            signal.CheckToggle(samples[step], 10f);
        if (!events.SequenceEqual(new[] { (2, true), (4, false), (5, true), (7, false) }))
            throw new Exception("SAIN visibility transitions lost or duplicated.");
    }

    // Read the shipped IL directly. Harmony's copier tries to prepare Unity methods
    // on CoreCLR, where native game calls do not have executable managed bodies.
    private static IEnumerable<MethodBase> Calls(MethodInfo method)
    {
        var opcodes = typeof(OpCodes)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.FieldType == typeof(OpCode))
            .Select(f => (OpCode)f.GetValue(null)!)
            .ToDictionary(o => unchecked((ushort)o.Value));
        var il = method.GetMethodBody()?.GetILAsByteArray()
            ?? throw new Exception("No shipped IL: " + method);
        for (int at = 0; at < il.Length; )
        {
            ushort code = il[at++];
            if (code == 0xfe)
                code = (ushort)(0xfe00 | il[at++]);
            var op = opcodes[code];
            int start = at;
            int size = op.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget
                or OperandType.ShortInlineI
                or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(il, at),
                _ => 4,
            };
            at += size;
            if (at > il.Length)
                throw new Exception("Invalid shipped IL: " + method);
            if (op == OpCodes.Call || op == OpCodes.Callvirt)
                yield return method.Module.ResolveMethod(
                    BitConverter.ToInt32(il, start),
                    method.DeclaringType?.GetGenericArguments(),
                    method.GetGenericArguments()
                )!;
        }
    }
}

namespace Comet.IntegrationProbe
{
    public sealed class ProbeHook(Type owner, string name)
    {
        public Type Owner = owner;
        public int priority;
        public string[]? before,
            after;
        public string Name = name;
    }

    public sealed record HookRecord(string Target, string Kind, string Callback);

    public sealed class ProbeHarmony
    {
        public List<HookRecord> Hooks = new();
        public List<string> Errors = new();
        public int Transpilers;
        private readonly Dictionary<(MethodBase, Type), Type> stateTypes = new();
        private readonly Dictionary<(MethodBase, Type), string> stateProducers = new();

        public static void AddLayer(Type type, List<string> brains, int priority)
        {
            if (!type.IsSubclassOf(typeof(SAIN.Layers.SAINLayer)))
                throw new Exception("Unknown COMET layer");
        }

        public void Patch(
            MethodBase original,
            ProbeHook? prefix = null,
            ProbeHook? postfix = null,
            ProbeHook? transpiler = null,
            ProbeHook? finalizer = null
        )
        {
            if (original == null)
                throw new Exception("Missing native method");
            void Add(ProbeHook? hook, string kind)
            {
                if (hook == null)
                    return;
                var owner = hook.Owner == typeof(Plugin) ? typeof(Comet.Client.Plugin) : hook.Owner;
                var callback = owner.GetMethod(
                    hook.Name,
                    BindingFlags.Static
                        | BindingFlags.Instance
                        | BindingFlags.Public
                        | BindingFlags.NonPublic
                ) ?? throw new Exception("Missing callback " + hook.Name);
                CheckSignature(original, callback, kind);
                if (kind == "transpiler")
                {
                    TranspilerAudit.Check(
                        original,
                        typeof(Plugin).GetMethod(
                            hook.Name,
                            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic
                        )!
                    );
                    Transpilers++;
                }
                if (callback.GetParameters().FirstOrDefault(p => p.Name == "__state") is { } state)
                {
                    if (kind == "prefix" && state.ParameterType.IsByRef)
                    {
                        if (
                            stateProducers.TryGetValue((original, owner), out var producer)
                            && producer != hook.Name
                        )
                            Errors.Add(
                                $"Shared Harmony __state producer on {original}: {producer} / {hook.Name}"
                            );
                        stateProducers[(original, owner)] = hook.Name;
                    }
                    var stateType = state.ParameterType.IsByRef
                        ? state.ParameterType.GetElementType()!
                        : state.ParameterType;
                    if (
                        stateTypes.TryGetValue((original, owner), out var prior)
                        && prior != stateType
                    )
                        Errors.Add(
                            $"Conflicting Harmony __state on {original}: {prior} / {stateType}"
                        );
                    stateTypes[(original, owner)] = stateType;
                }
                Hooks.Add(
                    new(
                        original.DeclaringType!.FullName
                            + "."
                            + original.Name
                            + "("
                            + string.Join(
                                ",",
                                original.GetParameters().Select(p => p.ParameterType.FullName)
                            )
                            + ")",
                        kind,
                        owner == typeof(Comet.Client.Plugin)
                            ? hook.Name
                            : owner.FullName + "." + hook.Name
                    )
                );
            }
            Add(prefix, "prefix");
            Add(postfix, "postfix");
            Add(transpiler, "transpiler");
            Add(finalizer, "finalizer");
        }

        private static void CheckSignature(MethodBase original, MethodInfo hook, string kind)
        {
            if (kind == "transpiler")
                return;
            Type Element(Type t) => t.IsByRef ? t.GetElementType()! : t;
            foreach (var p in hook.GetParameters())
            {
                string name = p.Name!;
                Type? source = null;
                if (name == "__instance")
                    source = original.DeclaringType;
                else if (name == "__result")
                    source = (original as MethodInfo)?.ReturnType;
                else if (name.StartsWith("___"))
                    source = ProbeAccess
                        .Field(original.DeclaringType, name.Substring(3))
                        ?.FieldType;
                else if (name.StartsWith("__") && int.TryParse(name.Substring(2), out int index))
                    source = original.GetParameters().ElementAtOrDefault(index)?.ParameterType;
                else if (name.StartsWith("__"))
                    continue; // Harmony state, exception, original method and runOriginal.
                else
                    source = original
                        .GetParameters()
                        .SingleOrDefault(v => v.Name == name)
                        ?.ParameterType;
                if (source == null || !Element(p.ParameterType).IsAssignableFrom(Element(source)))
                    throw new Exception(
                        $"{hook.Name}: {name} ({p.ParameterType}) cannot bind {original.DeclaringType}.{original.Name} ({source})"
                    );
                if (p.ParameterType.IsByRef && Element(p.ParameterType) != Element(source))
                    throw new Exception($"{hook.Name}: ref {name} type mismatch");
            }
        }
    }
}
