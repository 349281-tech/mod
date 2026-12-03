using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Mirage;
using NuclearOption.SavedMission;
using UnityEngine;

namespace F15PIPeregrineMod
{
    internal static class PeregrineRegistry
    {
        public static AircraftDefinition DonorDefinition;
        public static AircraftDefinition PeregrineDefinition;
        private static readonly Dictionary<int, float> SpawnTimes = new Dictionary<int, float>();

        public static void MarkSpawned(Aircraft ac)
        {
            if (ac != null) SpawnTimes[ac.GetInstanceID()] = Time.timeSinceLevelLoad;
        }

        public static bool IsInSpawnGrace(Aircraft ac, float seconds = 2.5f)
        {
            if (ac == null) return false;
            return SpawnTimes.TryGetValue(ac.GetInstanceID(), out float t) && (Time.timeSinceLevelLoad - t) < seconds;
        }

        public static bool IsPeregrine(AircraftDefinition def)
        {
            if (def == null) return false;
            if (PeregrineDefinition != null && def == PeregrineDefinition) return true;
            return string.Equals(def.jsonKey, Plugin.PeregrineJsonKey, StringComparison.OrdinalIgnoreCase)
                || string.Equals(def.code, Plugin.PeregrineCode, StringComparison.OrdinalIgnoreCase)
                || string.Equals(def.unitName, Plugin.PeregrineName, StringComparison.OrdinalIgnoreCase);
        }
    }

    [HarmonyPatch(typeof(Encyclopedia), "AfterLoad", new Type[0])]
    internal static class EncyclopediaAfterLoadPatch
    {
        [HarmonyPrefix]
        private static void Prefix(Encyclopedia __instance)
        {
            Plugin.Instance?.TryRegisterWithEncyclopedia(__instance, isBeforeAfterLoad: true);
        }

        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Encyclopedia __instance)
        {
            Plugin.Instance?.OnAfterLoadPostfix(__instance);
        }
    }

    [HarmonyPatch(typeof(Aircraft), "OnStartServer")]
    internal static class AircraftStartServerPatch
    {
        [HarmonyPostfix]
        private static void Postfix(Aircraft __instance)
        {
            if (__instance != null && PeregrineRegistry.IsPeregrine(__instance.definition))
            {
                PeregrineRegistry.MarkSpawned(__instance);
                Plugin.ConfigureSpawnedPeregrine(__instance);
            }
        }
    }

    [HarmonyPatch(typeof(Aircraft), "OnStartClient")]
    internal static class AircraftStartClientPatch
    {
        [HarmonyPostfix]
        private static void Postfix(Aircraft __instance)
        {
            if (__instance != null && PeregrineRegistry.IsPeregrine(__instance.definition))
            {
                PeregrineRegistry.MarkSpawned(__instance);
                Plugin.ConfigureSpawnedPeregrine(__instance);
            }
        }
    }

    [HarmonyPatch(typeof(Aircraft), "SetComplexPhysics")]
    internal static class AircraftSetComplexPhysicsPatch
    {
        [HarmonyPostfix]
        private static void Postfix(Aircraft __instance)
        {
            if (__instance != null && PeregrineRegistry.IsPeregrine(__instance.definition))
            {
                Plugin.ConfigureSpawnedPeregrine(__instance);
                Plugin.ApplyPeregrineCenterOfMass(__instance, logDetails: true);
                Plugin.IgnoreInternalAircraftCollisions(__instance.gameObject, logSummary: true);
            }
        }
    }

    [HarmonyPatch(typeof(Aircraft), "SetSimplePhysics")]
    internal static class AircraftSetSimplePhysicsPatch
    {
        [HarmonyPostfix]
        private static void Postfix(Aircraft __instance)
        {
            if (__instance != null && PeregrineRegistry.IsPeregrine(__instance.definition))
            {
                Plugin.ConfigureSpawnedPeregrine(__instance);
                Plugin.ApplyPeregrineCenterOfMass(__instance);
                Plugin.IgnoreInternalAircraftCollisions(__instance.gameObject);
            }
        }
    }

    [HarmonyPatch(typeof(UnitPart), "ModifyMass")]
    internal static class UnitPartModifyMassPatch
    {
        [HarmonyPostfix]
        private static void Postfix(UnitPart __instance)
        {
            if (__instance == null) return;
            Aircraft ac = __instance.parentUnit as Aircraft ?? __instance.GetComponentInParent<Aircraft>();
            if (ac != null && PeregrineRegistry.IsPeregrine(ac.definition))
                Plugin.ApplyPeregrineCenterOfMass(ac);
        }
    }

    [HarmonyPatch(typeof(Turbojet), "FixedUpdate")]
    internal static class TurbojetFixedUpdatePatch
    {
        [HarmonyPostfix]
        private static void Postfix(Turbojet __instance)
        {
            if (__instance == null) return;
            F15PITwinEngineSync sync = __instance.GetComponentInParent<F15PITwinEngineSync>();
            if (sync != null) sync.SyncTwinEngines();
        }
    }

    [HarmonyPatch(typeof(Cockpit), "Cockpit_OnAircraftInitialize")]
    internal static class CockpitInitPatch
    {
        [HarmonyPostfix]
        private static void Postfix(Cockpit __instance)
        {
            if (__instance == null) return;
            Aircraft ac = __instance.GetComponentInParent<Aircraft>()
                ?? Traverse.Create(__instance).Field("aircraft").GetValue<Aircraft>();
            if (ac == null || !PeregrineRegistry.IsPeregrine(ac.definition)) return;

            foreach (TacScreen ts in __instance.GetComponentsInChildren<TacScreen>(true))
            {
                if (ts == null) continue;
                ts.enabled = false;
                ts.gameObject.SetActive(false);
            }
            Transform visModel = Plugin.FindChildRecursive(ac.transform, "F15PI_Model");
            Transform visRoot = ac.transform.Find("F15PI_VisualRoot");
            F15PICockpitAnimator anim = ac.GetComponent<F15PICockpitAnimator>() ?? ac.GetComponentInChildren<F15PICockpitAnimator>(true);
            anim?.EnsureViewPointReady();
            F15PICockpitAnimator.SuppressDonorCockpitVisuals(ac, __instance, visRoot);
            Plugin.DisableDonorVisualsAndColliders(ac.gameObject, visModel, immediate: false, logSummary: false);
            Plugin.RefreshLocalCockpitCamera(ac, forceSwitch: false);
        }
    }

    [HarmonyPatch(typeof(StatusDisplay), "Initialize", new Type[] { typeof(Aircraft) })]
    internal static class StatusDisplayInitializePatch
    {
        [HarmonyPrefix]
        private static void Prefix(StatusDisplay __instance, Aircraft aircraft)
        {
            if (__instance == null || aircraft == null || !PeregrineRegistry.IsPeregrine(aircraft.definition))
                return;
            Plugin.ConfigurePeregrineStatusDisplay(__instance, aircraft);
        }
    }

    [HarmonyPatch(typeof(Airbase), "GetAvailableAircraft")]
    internal static class AirbaseGetAvailableAircraftPatch
    {
        [HarmonyPostfix]
        private static void Postfix(Airbase __instance, ref List<AircraftDefinition> __result)
        {
            if (__instance == null || __result == null || PeregrineRegistry.PeregrineDefinition == null) return;
            if (!Plugin.AirbaseSupportsPeregrine(__instance)) return;
            if (!__result.Contains(PeregrineRegistry.PeregrineDefinition))
                __result.Add(PeregrineRegistry.PeregrineDefinition);
        }
    }

    [HarmonyPatch(typeof(Hangar), "Awake")]
    internal static class HangarAwakePatch
    {
        [HarmonyPostfix]
        private static void Postfix(Hangar __instance)
        {
            if (Plugin.IsSuitableHangar(__instance))
                Plugin.EnsurePeregrineInHangar(__instance);
        }
    }

    [HarmonyPatch(typeof(Airbase), "AddHangar")]
    internal static class AirbaseAddHangarPatch
    {
        [HarmonyPostfix]
        private static void Postfix(Hangar hangar)
        {
            if (Plugin.IsSuitableHangar(hangar))
                Plugin.EnsurePeregrineInHangar(hangar);
        }
    }

    [HarmonyPatch(typeof(Hangar), "GetAvailableAircraft")]
    internal static class HangarGetAvailableAircraftPatch
    {
        [HarmonyPostfix]
        private static void Postfix(Hangar __instance, ref AircraftDefinition[] __result)
        {
            if (__instance == null || PeregrineRegistry.PeregrineDefinition == null) return;
            if (!Plugin.IsSuitableHangar(__instance))
            {
                if (__result != null && __result.Contains(PeregrineRegistry.PeregrineDefinition))
                    __result = __result.Where(a => !PeregrineRegistry.IsPeregrine(a)).ToArray();
                return;
            }
            Plugin.EnsurePeregrineInHangar(__instance);
            if (__result != null && !__result.Contains(PeregrineRegistry.PeregrineDefinition))
                __result = __result.AddToArray(PeregrineRegistry.PeregrineDefinition);
        }
    }

    [HarmonyPatch(typeof(Hangar), "CanSpawnAircraft")]
    internal static class HangarCanSpawnAircraftPatch
    {
        [HarmonyPostfix]
        private static void Postfix(Hangar __instance, AircraftDefinition __0, ref bool __result)
        {
            if (__instance == null || __0 == null || !PeregrineRegistry.IsPeregrine(__0)) return;
            if (!Plugin.IsSuitableHangar(__instance))
            {
                __result = false;
                return;
            }
            Plugin.EnsurePeregrineInHangar(__instance);
            if (__instance.Available) __result = true;
        }
    }

    [HarmonyPatch(typeof(AircraftSelectionMenu), "Refresh", new Type[] { typeof(Airbase) })]
    internal static class AircraftSelectionMenuRefreshPatch
    {
        [HarmonyPrefix]
        [HarmonyPriority(Priority.Last)]
        private static void Prefix()
        {
            if (Encyclopedia.i != null && PeregrineRegistry.PeregrineDefinition != null && PeregrineRegistry.DonorDefinition != null)
                F15PICockpitAndWeapons.SyncDonorWeaponsToPeregrine(Encyclopedia.i, PeregrineRegistry.PeregrineDefinition, PeregrineRegistry.DonorDefinition);
        }

        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(AircraftSelectionMenu __instance, Airbase airbase)
        {
            if (Encyclopedia.i != null && PeregrineRegistry.PeregrineDefinition != null && PeregrineRegistry.DonorDefinition != null)
                F15PICockpitAndWeapons.SyncDonorWeaponsToPeregrine(Encyclopedia.i, PeregrineRegistry.PeregrineDefinition, PeregrineRegistry.DonorDefinition);

            if (__instance == null || airbase == null || PeregrineRegistry.PeregrineDefinition == null) return;
            if (!Plugin.AirbaseSupportsPeregrine(airbase)) return;

            try
            {
                List<AircraftDefinition> sel = Traverse.Create(__instance).Field("aircraftSelection").GetValue<List<AircraftDefinition>>();
                if (sel != null && !sel.Contains(PeregrineRegistry.PeregrineDefinition))
                {
                    if (airbase.CurrentHQ == null ||
                        airbase.CurrentHQ.restrictedAircraft == null ||
                        !airbase.CurrentHQ.restrictedAircraft.Contains(PeregrineRegistry.PeregrineDefinition.jsonKey))
                    {
                        sel.Add(PeregrineRegistry.PeregrineDefinition);
                    }
                }
            }
            catch { }
        }
    }

    [HarmonyPatch(typeof(AircraftSelectionMenu), "CanFlyAircraft")]
    internal static class AircraftSelectionMenuCanFlyAircraftPatch
    {
        [HarmonyPostfix]
        private static void Postfix(AircraftSelectionMenu __instance, AircraftDefinition __0, ref bool __result)
        {
            if (__instance == null || __0 == null || !PeregrineRegistry.IsPeregrine(__0)) return;
            try
            {
                Airbase airbase = Traverse.Create(__instance).Field("airbase").GetValue<Airbase>();
                __result = airbase != null && Plugin.AirbaseSupportsPeregrine(airbase);
            }
            catch { }
        }
    }

    [HarmonyPatch(typeof(Canopy), "OpenHinges")]
    internal static class CanopyOpenHingesPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(Canopy __instance)
        {
            Aircraft ac = __instance != null ? __instance.GetComponentInParent<Aircraft>() : null;
            if (ac == null || !PeregrineRegistry.IsPeregrine(ac.definition)) return true;
            F15PIControlSurfaces ctrl = ac.GetComponent<F15PIControlSurfaces>() ?? ac.GetComponentInChildren<F15PIControlSurfaces>(true);
            if (ctrl != null) ctrl.TriggerMenuOrHangarCanopyOpen();
            return false;
        }
    }

    [HarmonyPatch(typeof(Canopy), "Eject")]
    internal static class CanopyEjectPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(Canopy __instance)
        {
            Aircraft ac = __instance != null ? __instance.GetComponentInParent<Aircraft>() : null;
            if (ac == null || !PeregrineRegistry.IsPeregrine(ac.definition)) return true;
            F15PIControlSurfaces ctrl = ac.GetComponent<F15PIControlSurfaces>() ?? ac.GetComponentInChildren<F15PIControlSurfaces>(true);
            if (ctrl != null) ctrl.TriggerAirborneCanopyJettison();
            return false;
        }
    }

    [HarmonyPatch(typeof(Aircraft), "UserCode_RpcJettisonCanopy_1196305304")]
    internal static class AircraftRpcJettisonCanopyPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(Aircraft __instance)
        {
            if (__instance == null || !PeregrineRegistry.IsPeregrine(__instance.definition)) return true;
            F15PIControlSurfaces ctrl = __instance.GetComponent<F15PIControlSurfaces>() ?? __instance.GetComponentInChildren<F15PIControlSurfaces>(true);
            if (ctrl == null) return true;

            try { Traverse.Create(__instance).Field("ejected").SetValue(true); } catch { }
            if (ctrl.IsSlowOrStationaryGroundBailout())
            {
                ctrl.TriggerGroundBailoutCanopyOpen();
                if (__instance.NetworkHQ != null && __instance.NetworkHQ.AnyNearAirbase(__instance.transform.position, out var _))
                    return false;
            }
            else
            {
                ctrl.TriggerAirborneCanopyJettison();
                try { Traverse.Create(__instance).Field("onEject").GetValue<Action>()?.Invoke(); } catch { }
            }

            if (GameManager.IsLocalAircraft(__instance) && !MissionHelper.CanRespawn)
                GameManager.FinishGame(GameResolution.Defeat);
            return false;
        }
    }

    internal static class F15PILiveryRuntime
    {
        public static void ApplyToAircraft(Aircraft aircraft, LiveryKey key)
        {
            if (aircraft == null || !PeregrineRegistry.IsPeregrine(aircraft.definition))
                return;

            F15PILiveryController ctrl = aircraft.GetComponentInChildren<F15PILiveryController>(true)
                                      ?? aircraft.gameObject.AddComponent<F15PILiveryController>();
            ctrl.CacheSkinSlots();
            if (ctrl.desertRaamMaterial == null && Plugin.DesertRaamSkinMat != null)
                ctrl.desertRaamMaterial = Plugin.DesertRaamSkinMat;
            if (ctrl.modEagleGreyMaterial == null && Plugin.ModEagleGreySkinMat != null)
                ctrl.modEagleGreyMaterial = Plugin.ModEagleGreySkinMat;
            if (ctrl.haveGlassVMaterial == null && Plugin.HaveGlassVSkinMat != null)
                ctrl.haveGlassVMaterial = Plugin.HaveGlassVSkinMat;

            int idx = (key.Type == LiveryKey.KeyType.Builtin) ? Mathf.Clamp(key.Index, 0, Plugin.LiveryDefinitions.Length - 1) : 0;
            ctrl.ApplyLivery(idx);
        }
    }

    [HarmonyPatch(typeof(LoadoutSelector), "GetLiveryOptions", new Type[] { typeof(List<(LiveryKey key, string label)>), typeof(AircraftDefinition), typeof(string), typeof(bool) })]
    internal static class LoadoutSelectorGetLiveryOptionsPatch
    {
        [HarmonyPostfix]
        private static void Postfix(List<(LiveryKey key, string label)> resultsList, AircraftDefinition aircraft)
        {
            if (resultsList == null || aircraft == null || !PeregrineRegistry.IsPeregrine(aircraft))
                return;

            resultsList.RemoveAll(opt => opt.key.Type == LiveryKey.KeyType.Builtin);
            int insertIdx = 0;
            foreach (var def in Plugin.LiveryDefinitions)
                resultsList.Insert(insertIdx++, (new LiveryKey(def.index), def.displayName));
        }
    }

    [HarmonyPatch(typeof(LoadoutSelector), "LoadDefaults", new Type[0])]
    internal static class LoadoutSelectorLoadDefaultsPatch
    {
        [HarmonyPostfix]
        private static void Postfix(LoadoutSelector __instance)
        {
            if (__instance == null) return;
            try
            {
                Aircraft ac = Traverse.Create(__instance).Field("aircraft").GetValue<Aircraft>();
                if (ac == null || !PeregrineRegistry.IsPeregrine(ac.definition)) return;

                var dd = Traverse.Create(__instance).Field("liveryDropdown").GetValue<TMPro.TMP_Dropdown>();
                if (dd != null && dd.options != null && dd.options.Count > 0)
                {
                    int clamped = Mathf.Clamp(dd.value, 0, dd.options.Count - 1);
                    if (dd.value != clamped)
                    {
                        dd.SetValueWithoutNotify(clamped);
                        dd.RefreshShownValue();
                    }
                }
                ac.SetLiveryKey(__instance.CurrentLivery, loadIfUnspawned: true);
            }
            catch { }
        }
    }

    [HarmonyPatch(typeof(Aircraft), "Awake")]
    internal static class AircraftAwakeLiveryPatch
    {
        [HarmonyPostfix]
        private static void Postfix(Aircraft __instance)
        {
            if (__instance != null && PeregrineRegistry.IsPeregrine(__instance.definition))
                F15PILiveryRuntime.ApplyToAircraft(__instance, __instance.NetworkLiveryKey);
        }
    }

    [HarmonyPatch(typeof(Aircraft), "SetLiveryKey", new Type[] { typeof(LiveryKey), typeof(bool) })]
    internal static class AircraftSetLiveryKeyPatch
    {
        [HarmonyPostfix]
        private static void Postfix(Aircraft __instance, LiveryKey liveryKey)
        {
            if (__instance != null && PeregrineRegistry.IsPeregrine(__instance.definition))
                F15PILiveryRuntime.ApplyToAircraft(__instance, liveryKey);
        }
    }

    [HarmonyPatch(typeof(LiveryBehaviour), "SetKey", new Type[] { typeof(LiveryKey) })]
    internal static class LiveryBehaviourSetKeyPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(LiveryBehaviour __instance, LiveryKey key)
        {
            try
            {
                Aircraft ac = Traverse.Create(__instance).Field("aircraft").GetValue<Aircraft>();
                if (ac != null && PeregrineRegistry.IsPeregrine(ac.definition))
                {
                    ac.NetworkLiveryKey = key;
                    F15PILiveryRuntime.ApplyToAircraft(ac, key);
                    return false;
                }
            }
            catch { }
            return true;
        }
    }

    [HarmonyPatch(typeof(HardpointSet), "BlockedByOtherHardpoint", new Type[] { typeof(Loadout) })]
    internal static class HardpointSetCftExclusionPatch
    {
        [HarmonyPostfix]
        private static void Postfix(HardpointSet __instance, Loadout loadout, ref bool __result)
        {
            if (__result || __instance == null || loadout == null) return;
            if (F15PICockpitAndWeapons.IsCftHardpointBlocked(__instance, loadout))
                __result = true;
        }
    }

    [HarmonyPatch(typeof(LoadoutSelector), "UpdateWeapons", new Type[] { typeof(bool) })]
    internal static class LoadoutSelectorCftExclusionPatch
    {
        [HarmonyPostfix]
        private static void Postfix(LoadoutSelector __instance, bool respawnWeapons)
        {
            if (__instance == null) return;
            try
            {
                Traverse lsTr = Traverse.Create(__instance);
                Aircraft ac = lsTr.Field("aircraft").GetValue<Aircraft>();
                if (ac == null || !PeregrineRegistry.IsPeregrine(ac.definition)) return;

                if (F15PICockpitAndWeapons.EnforceCftLongMissileExclusion(ac))
                {
                    if (lsTr.Field("weaponSelectors").GetValue() is List<WeaponSelector> selectors && ac.loadout?.weapons != null)
                    {
                        for (int i = 0; i < selectors.Count && i < ac.loadout.weapons.Count; i++)
                        {
                            if (selectors[i] == null) continue;
                            selectors[i].SetValue(ac.loadout.weapons[i]);
                            selectors[i].SetInteractable(ac.loadout);
                        }
                    }
                    if (respawnWeapons && ac.weaponManager != null)
                        ac.weaponManager.SpawnWeapons();
                }
            }
            catch { }
        }
    }

    [HarmonyPatch(typeof(WeaponManager), "SpawnWeapons")]
    internal static class WeaponManagerSpawnWeaponsVisibilityPatch
    {
        [HarmonyPrefix]
        private static void Prefix(WeaponManager __instance)
        {
            if (__instance == null) return;
            Aircraft ac = __instance.GetComponentInParent<Aircraft>();
            if (ac != null && PeregrineRegistry.IsPeregrine(ac.definition))
                F15PICockpitAndWeapons.EnforceCftLongMissileExclusion(ac);
        }

        [HarmonyPostfix]
        private static void Postfix(WeaponManager __instance)
        {
            if (__instance == null) return;
            Aircraft ac = __instance.GetComponentInParent<Aircraft>();
            if (ac == null || !PeregrineRegistry.IsPeregrine(ac.definition)) return;
            Transform visModel = Plugin.FindChildRecursive(ac.transform, "F15PI_Model");
            Plugin.DisableDonorVisualsAndColliders(ac.gameObject, visModel, immediate: false, logSummary: false);
            Plugin.ForceShowPeregrineHardpointOrdnance(ac);
            Plugin.ApplyPeregrineCenterOfMass(ac, logDetails: true);
            Plugin.IgnoreInternalAircraftCollisions(ac.gameObject);
        }
    }

    [HarmonyPatch(typeof(Hardpoint), "SpawnMount", new Type[] { typeof(Aircraft), typeof(WeaponMount) })]
    internal static class HardpointSpawnMountVisibilityPatch
    {
        [HarmonyPostfix]
        private static void Postfix(Hardpoint __instance, Aircraft __0, WeaponMount __1, GameObject __result)
        {
            Aircraft ac = __0 ?? (__instance?.part?.parentUnit as Aircraft) ?? (__instance?.transform != null ? __instance.transform.GetComponentInParent<Aircraft>() : null);
            if (ac == null || !PeregrineRegistry.IsPeregrine(ac.definition)) return;

            if (__instance != null)
            {
                if (__instance.bayDoors != null && __instance.bayDoors.Length > 0)
                    __instance.bayDoors = Array.Empty<BayDoor>();
                __instance.doorOpenDuration = 0f;
                if (__instance.Pylon != null) { __instance.Pylon.enabled = false; __instance.Pylon.forceRenderingOff = true; }
                if (__instance.Plug != null) { __instance.Plug.enabled = false; __instance.Plug.forceRenderingOff = true; }
            }

            if (Plugin.IsForbiddenDonorMount(__1, __result != null ? __result.name : null))
            {
                Plugin.Log?.LogInfo($"[F15PI Hardpoint] Stripping injected donor internal/tailhook mount '{__1?.jsonKey ?? __1?.name ?? __result?.name}' on '{__instance?.transform?.name}'.");
                if (__result != null)
                    Plugin.StripForbiddenObject(__result, immediate: false);
                if (__instance != null)
                    Plugin.FiHpSpawnedPrefab?.SetValue(__instance, null);
                return;
            }

            Transform mountsRoot = ac.transform.Find("F15PI_HardpointMounts");
            if (mountsRoot != null)
            {
                mountsRoot.gameObject.SetActive(true);
                mountsRoot.localScale = Vector3.one;
            }

            if (__result != null)
            {
                F15PICockpitAndWeapons.AlignSpawnedWeaponFlush(ac, __instance, __1, __result);
                __result.SetActive(true);
                foreach (Renderer r in __result.GetComponentsInChildren<Renderer>(true))
                {
                    if (r == null) continue;
                    if (!r.gameObject.activeSelf) r.gameObject.SetActive(true);
                    if (r is MeshRenderer || r is SkinnedMeshRenderer)
                    {
                        r.enabled = true;
                        r.forceRenderingOff = false;
                    }
                }
            }
        }
    }

    [HarmonyPatch(typeof(AeroPart), "OnCollisionEnter", new Type[] { typeof(Collision) })]
    internal static class AeroPartOnCollisionEnterGuardPatch
    {
        private static readonly HashSet<int> LoggedSelfCols = new HashSet<int>();

        [HarmonyPrefix]
        private static bool Prefix(AeroPart __instance, Collision collision)
        {
            if (__instance == null || collision == null || collision.collider == null) return true;
            Aircraft ac = __instance.parentUnit as Aircraft;
            if (ac == null || !PeregrineRegistry.IsPeregrine(ac.definition)) return true;

            Collider other = collision.collider;
            UnitPart otherUp = other.GetComponentInParent<UnitPart>();
            Aircraft otherAc = other.GetComponentInParent<Aircraft>() ?? (otherUp != null ? otherUp.parentUnit as Aircraft : null);
            bool sameAircraft = (otherAc == ac) || (other.transform.IsChildOf(ac.transform)) || (otherUp != null && otherUp.parentUnit == ac);
            if (sameAircraft)
            {
                foreach (Collider ownCol in __instance.GetComponentsInChildren<Collider>(true))
                {
                    if (ownCol != null && !(ownCol is WheelCollider))
                        Physics.IgnoreCollision(ownCol, other, true);
                }
                if (LoggedSelfCols.Add(__instance.GetInstanceID() ^ other.GetInstanceID()))
                    Plugin.Log?.LogInfo($"[F15PI SelfCol] Ignored internal collision between '{__instance.name}' and '{other.name}'.");
                return false;
            }

            if (PeregrineRegistry.IsInSpawnGrace(ac, 2.0f) && ac.radarAlt > 2.0f)
            {
                Plugin.Log?.LogInfo($"[F15PI SpawnColGuard] Ignored initial air-spawn collision on '{__instance.name}' vs '{other.name}' (alt={ac.radarAlt:F1}m).");
                return false;
            }

            string low = __instance.name.ToLowerInvariant();
            if (low.Contains("tail") || low.Contains("stab") || low.Contains("elev") || low.Contains("rudder") ||
                low.Contains("engine") || low.Contains("nozzle") || low.Contains("intake"))
            {
                float imp = collision.impulse.magnitude;
                float m = __instance.rb != null ? __instance.rb.mass : __instance.mass;
                Plugin.Log?.LogWarning(
                    $"[F15PI PartCol] '{__instance.name}' (m={m:F1}kg, hp={__instance.hitPoints:F1}) hit '{other.name}' " +
                    $"impulse={imp:F1} N*s, speed={ac.speed:F1}m/s, radarAlt={ac.radarAlt:F2}m.");
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(UnitPart), "TakeDamage", new Type[] { typeof(float), typeof(float), typeof(float), typeof(float), typeof(float), typeof(PersistentID) })]
    internal static class UnitPartTakeDamageDiagPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(UnitPart __instance, float pierceDamage, float blastDamage, float amountAffected, float fireDamage, float impactDamage, PersistentID dealerID)
        {
            if (__instance == null) return true;
            Aircraft ac = __instance.parentUnit as Aircraft;
            if (ac == null || !PeregrineRegistry.IsPeregrine(ac.definition)) return true;

            bool isSelf = dealerID == ac.persistentID;
            bool isNoneDealer = !dealerID.IsValid;
            string low = __instance.name.ToLowerInvariant();
            bool isEngineOrTail = low.Contains("engine") || low.Contains("nozzle") || low.Contains("intake") ||
                                  low.Contains("tail") || low.Contains("stab") || low.Contains("elev") || low.Contains("rudder");
            if (isEngineOrTail || (isSelf && fireDamage > 0f))
            {
                float locZ = ac.transform.InverseTransformPoint(__instance.transform.position).z;
                Plugin.Log?.LogWarning(
                    $"[F15PI DamageDiag] part='{__instance.name}' (z={locZ:F2}m, m={__instance.mass:F1}kg, hp={__instance.hitPoints:F1}) " +
                    $"pierce={pierceDamage:F2}, blast={blastDamage:F2}, fire={fireDamage:F2}, impact={impactDamage:F2}, " +
                    $"selfDealer={isSelf}, validDealer={dealerID.IsValid}, speed={ac.speed:F1}m/s, radarAlt={ac.radarAlt:F2}m.");
            }

            if (isSelf && fireDamage > 0f && pierceDamage <= 0.01f && blastDamage <= 0.01f && impactDamage <= 0.01f)
            {
                Plugin.Log?.LogInfo($"[F15PI ExhaustGuard] Blocked self exhaust/fire thermal damage ({fireDamage:F2}) on '{__instance.name}'.");
                return false;
            }
            if ((isSelf || isNoneDealer) && PeregrineRegistry.IsInSpawnGrace(ac, 2.5f) && ac.radarAlt > 1.5f && pierceDamage <= 0.01f && blastDamage <= 0.01f)
            {
                Plugin.Log?.LogInfo($"[F15PI SpawnDmgGuard] Blocked phantom spawn damage on '{__instance.name}' (fire={fireDamage:F2}, impact={impactDamage:F2}).");
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(UnitPart), "ApplyDamage", new Type[] { typeof(float), typeof(float), typeof(float), typeof(float) })]
    internal static class UnitPartApplyDamageDiagPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(UnitPart __instance, ref float netPierceDamage, ref float netBlastDamage, ref float netFireDamage, ref float netImpactDamage)
        {
            if (__instance == null) return true;
            Aircraft ac = __instance.parentUnit as Aircraft;
            if (ac == null || !PeregrineRegistry.IsPeregrine(ac.definition)) return true;

            string low = __instance.name.ToLowerInvariant();
            bool isEngineOrTail = low.Contains("engine") || low.Contains("nozzle") || low.Contains("intake") ||
                                  low.Contains("tail") || low.Contains("stab") || low.Contains("elev") || low.Contains("rudder");
            if (isEngineOrTail && PeregrineRegistry.IsInSpawnGrace(ac, 2.5f) && ac.radarAlt > 1.5f && netPierceDamage <= 0.01f && netBlastDamage <= 0.01f)
                return false;

            return true;
        }

        [HarmonyPostfix]
        private static void Postfix(UnitPart __instance, float netPierceDamage, float netBlastDamage, float netFireDamage, float netImpactDamage)
        {
            if (__instance == null) return;
            Aircraft ac = __instance.parentUnit as Aircraft;
            if (ac == null || !PeregrineRegistry.IsPeregrine(ac.definition)) return;

            F15PIDamageController dmgCtrl = ac.GetComponent<F15PIDamageController>();
            dmgCtrl?.NotifyPartHit(__instance);

            if ((__instance == ac.cockpit || __instance == dmgCtrl?.coreFuselagePart) && __instance.hitPoints <= 0f)
            {
                if (GameManager.IsLocalAircraft(ac) && !F15PIDamageController.IsAircraftEjected(ac))
                {
                    try { ac.StartEjectionSequence(); }
                    catch { }
                }
            }
        }
    }

    [HarmonyPatch(typeof(AeroPart), "ApplyDamage", new Type[] { typeof(float), typeof(float), typeof(float), typeof(float) })]
    internal static class AeroPartApplyDamageProtectionPatch
    {
        [HarmonyPostfix]
        private static void Postfix(AeroPart __instance)
        {
            if (__instance == null) return;
            Aircraft ac = __instance.parentUnit as Aircraft;
            if (ac == null || !PeregrineRegistry.IsPeregrine(ac.definition)) return;

            F15PIDamageController dmgCtrl = ac.GetComponent<F15PIDamageController>();
            bool isProtected = (dmgCtrl != null && dmgCtrl.IsCoreProtectedPart(__instance))
                            || __instance == ac.cockpit
                            || __instance.gameObject == ac.gameObject;
            if (isProtected)
            {
                if (__instance.Joints != null)
                {
                    foreach (PartJoint pj in __instance.Joints)
                    {
                        if (pj == null) continue;
                        pj.breakForce = float.PositiveInfinity;
                        pj.breakTorque = float.PositiveInfinity;
                        if (pj.joint != null)
                        {
                            pj.joint.breakForce = float.PositiveInfinity;
                            pj.joint.breakTorque = float.PositiveInfinity;
                        }
                    }
                }
            }
            dmgCtrl?.NotifyPartHit(__instance);
        }
    }

    [HarmonyPatch(typeof(AeroPart), "Detach", new Type[] { typeof(Vector3), typeof(Vector3) })]
    internal static class AeroPartDetachDiagPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(AeroPart __instance, Vector3 velocity, Vector3 relativePos)
        {
            if (__instance == null) return true;
            Aircraft ac = __instance.parentUnit as Aircraft;
            if (ac == null || !PeregrineRegistry.IsPeregrine(ac.definition)) return true;

            F15PIDamageController dmgCtrl = ac.GetComponent<F15PIDamageController>();
            bool isProtected = (dmgCtrl != null && dmgCtrl.IsCoreProtectedPart(__instance))
                            || __instance == ac.cockpit
                            || __instance.gameObject == ac.gameObject;
            if (isProtected && !F15PIDamageController.IsAircraftEjected(ac))
            {
                // Never allow core cockpit or center fuselage sub-parts to detach into static floating debris
                return false;
            }

            dmgCtrl?.NotifyPartHit(__instance);
            float locZ = ac.transform.InverseTransformPoint(__instance.transform.position).z;
            Plugin.Log?.LogWarning(
                $"[F15PI Damage] '{__instance.name}' detached at z={locZ:F2}m, m={__instance.mass:F1}kg, hp={__instance.hitPoints:F1}, " +
                $"speed={ac.speed:F1}m/s, radarAlt={ac.radarAlt:F2}m.");
            return true;
        }
    }

    [HarmonyPatch(typeof(UnitPart), "OnJointBreak", new Type[] { typeof(float) })]
    internal static class UnitPartJointBreakDiagPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(UnitPart __instance, float breakForce)
        {
            if (__instance == null) return true;
            Aircraft ac = __instance.parentUnit as Aircraft;
            if (ac == null || !PeregrineRegistry.IsPeregrine(ac.definition)) return true;

            F15PIDamageController dmgCtrl = ac.GetComponent<F15PIDamageController>();
            bool isProtected = (dmgCtrl != null && dmgCtrl.IsCoreProtectedPart(__instance))
                            || __instance == ac.cockpit
                            || __instance.gameObject == ac.gameObject;
            if (isProtected && !F15PIDamageController.IsAircraftEjected(ac))
                return false;

            return true;
        }
    }

    /// <summary>
    /// Enforces F-15EX Quadruplex Digital Fly-By-Wire (DFBW) characteristics on top of stock ControlsFilter.FlyByWire:
    /// - Asymmetric stabilator travel: -32 deg TE up (inputs.pitch &lt; 0) / +15 deg TE down (inputs.pitch &gt; 0 -> 15/32 cap)
    /// - -3.0G negative load-factor limiter (+9.0G cap handled by gLimitPositive)
    /// - Continuous automatic pitch trim across fuel burn and transonic/supersonic Mach transitions
    /// - Low-speed (&lt; 185 kt / 95.2 m/s, gear/flaps down) DFBW pitch-rate/AoA demand &amp; flare authority down to 140-155 kt.
    /// </summary>
    [HarmonyPatch(typeof(ControlsFilter.FlyByWire), "Filter", new Type[] { typeof(Aircraft), typeof(ControlInputs), typeof(Vector3), typeof(bool) })]
    internal static class ControlsFilterFlyByWirePatch
    {
        [HarmonyPostfix]
        private static void Postfix(ControlsFilter.FlyByWire __instance, Aircraft aircraft, ControlInputs inputs, Vector3 localAngularVelocity, bool stabilityAssist)
        {
            if (aircraft == null || inputs == null || !PeregrineRegistry.IsPeregrine(aircraft.definition)) return;

            // Note: In Nuclear Option FlyByWire &amp; ControlSurface, inputs.pitch &lt; 0 = NOSE UP (-32 deg TE up), inputs.pitch &gt; 0 = NOSE DOWN (+15 deg TE down)
            float speed = aircraft.speed;
            bool lowSpeedApproach = speed < 95.2f || aircraft.gearDeployed; // 185 kt = 95.17 m/s

            // 1. Asymmetric +15 deg TE down cap on nose-down commands (15/32 = 0.46875 of full 32 deg range)
            const float MaxNoseDownPitchRatio = 15f / 32f;
            if (inputs.pitch > 0f)
                inputs.pitch = Mathf.Min(inputs.pitch * MaxNoseDownPitchRatio * 1.15f, MaxNoseDownPitchRatio);

            // 2. -3.0G negative load-factor limiter during forward-stick / pushover maneuvers
            if (aircraft.rb != null && speed > 40f && inputs.pitch > 0f)
            {
                float centripetalG = -speed * localAngularVelocity.x / 9.81f; // positive localAngularVelocity.x = nose-down -> negative G
                float gravG = Vector3.Dot(aircraft.transform.up, Vector3.up);
                float estLoadG = centripetalG + gravG;
                if (estLoadG < -2.4f)
                {
                    float gExcess = Mathf.Clamp01((-2.4f - estLoadG) / 0.6f); // ramps 0 -> 1 between -2.4G and -3.0G
                    inputs.pitch = Mathf.Lerp(inputs.pitch, Mathf.Min(inputs.pitch, 0.04f), gExcess);
                }
            }

            // 3. Continuous DFBW Auto-Trim across Mach transitions & fuel burn when in flight
            if (stabilityAssist && aircraft.rb != null && speed > 95.2f && aircraft.radarAlt > 2.0f)
            {
                float sos = Mathf.Max(260f, LevelInfo.GetSpeedOfSound(aircraft.GlobalPosition().y));
                float mach = speed / sos;
                float transonicTuckTrim = -0.025f * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.85f, 1.25f, mach));
                float fuelRatio = Mathf.Clamp01(aircraft.GetFuelLevel());
                float fuelBurnTrim = 0.015f * (1f - fuelRatio);
                inputs.pitch = Mathf.Clamp(inputs.pitch + transonicTuckTrim + fuelBurnTrim, -1f, MaxNoseDownPitchRatio);
            }

            // 4. Dedicated DFBW Approach / Landing Control Law (< 185 kt or Gear Down): full -32 deg/+15 deg flare authority down to 140-155 kt
            if (lowSpeedApproach && stabilityAssist && speed > 35f && aircraft.radarAlt > 0.8f)
            {
                Vector3 localVel = aircraft.transform.InverseTransformDirection(aircraft.rb != null ? aircraft.rb.velocity : aircraft.transform.forward * speed);
                float aoaDeg = Mathf.Atan2(localVel.y, localVel.z) * -Mathf.Rad2Deg;
                float approachBlend = Mathf.Clamp01(1f - Mathf.InverseLerp(72f, 95.2f, speed));
                if (aircraft.gearDeployed) approachBlend = Mathf.Max(approachBlend, 0.60f);

                // Preserve crisp pitch-rate/AoA demand all the way through 140-155 kt (72-80 m/s) flare while guarding stall > 28 deg
                if (aoaDeg < 28f)
                    inputs.pitch = Mathf.Clamp(inputs.pitch * Mathf.Lerp(1.0f, 1.32f, approachBlend), -1f, MaxNoseDownPitchRatio);

                // Continuous automatic nose-up trim compensation during flaps/gear approach when pilot isn't pushing nose down
                if (aircraft.gearDeployed && Mathf.Abs(__instance.GetRawPitch()) < 0.25f && aoaDeg < 15f)
                    inputs.pitch = Mathf.Clamp(inputs.pitch - 0.055f * approachBlend, -1f, MaxNoseDownPitchRatio);
            }
        }
    }

    /// <summary>
    /// Shapes AI landing flare for the F-15PI Peregrine:
    /// At &lt;= 18 m (~60 ft) radar altitude during stabilized approach (~148 kt / 76 m/s),
    /// retards throttles smoothly, damps roll toward wings-level, and rotates cleanly to ~9.5 deg nose-up touchdown attitude (main wheels first).
    /// </summary>
    [HarmonyPatch(typeof(AIPilotLandingState), "StabilizedApproach", new Type[] { typeof(bool) })]
    internal static class AIPilotLandingStateFlarePatch
    {
        private static readonly FieldInfo FiAircraft = typeof(PilotBaseState).GetField("aircraft", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiControls = typeof(PilotBaseState).GetField("controlInputs", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiTouchdownTime = typeof(AIPilotLandingState).GetField("touchdownTime", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        [HarmonyPostfix]
        private static void Postfix(AIPilotLandingState __instance, bool checkMode)
        {
            if (checkMode || __instance == null) return;
            Aircraft aircraft = FiAircraft?.GetValue(__instance) as Aircraft;
            if (aircraft == null || aircraft.rb == null || !PeregrineRegistry.IsPeregrine(aircraft.definition)) return;

            AircraftParameters parms = aircraft.GetAircraftParameters();
            if (parms != null && parms.verticalLanding) return;

            float touchdownTime = FiTouchdownTime != null ? (float)FiTouchdownTime.GetValue(__instance) : 99f;
            float alt = aircraft.radarAlt;
            if (alt <= 0.25f || alt > 18.0f || touchdownTime > 5.5f || aircraft.speed < 45f) return;

            ControlInputs inputs = FiControls?.GetValue(__instance) as ControlInputs ?? aircraft.GetInputs();
            if (inputs == null) return;

            float flareFrac = Mathf.Clamp01(1f - Mathf.InverseLerp(0.4f, 18.0f, alt));
            inputs.throttle = Mathf.Lerp(inputs.throttle, 0.02f, flareFrac);

            float pitchDeg = Mathf.Asin(Mathf.Clamp(aircraft.transform.forward.y, -1f, 1f)) * Mathf.Rad2Deg;
            float pitchRateUpDeg = -aircraft.transform.InverseTransformDirection(aircraft.rb.angularVelocity).x * Mathf.Rad2Deg;
            float targetPitchDeg = Mathf.Lerp(4.5f, 9.5f, flareFrac); // ~9.5 deg nose-up main-wheel touchdown flare
            float pitchErrDeg = targetPitchDeg - pitchDeg;
            float noseUpCmd = Mathf.Clamp(pitchErrDeg * 0.072f - pitchRateUpDeg * 0.026f, -0.25f, 0.78f);

            // Nose UP in Nuclear Option corresponds to negative inputs.pitch
            inputs.pitch = Mathf.Clamp(Mathf.Lerp(inputs.pitch, -noseUpCmd, 0.35f + 0.65f * flareFrac), -0.90f, 0.28f);

            // Gently level wings toward horizon so main gear bogies touch down squarely together
            float bankDeg = Mathf.Asin(Mathf.Clamp(-aircraft.transform.right.y, -1f, 1f)) * Mathf.Rad2Deg;
            inputs.roll = Mathf.Clamp(inputs.roll * (1f - 0.5f * flareFrac) - bankDeg * 0.022f * flareFrac, -0.45f, 0.45f);
        }
    }
}
