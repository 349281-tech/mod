using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Mirage;
using NuclearOption.Networking;
using NuclearOption.SavedMission;
using UnityEngine;

namespace F15PIPeregrineMod
{
    /// <summary>
    /// Ensures F15PIJeffEWController is attached to every spawned F-15PI Peregrine.
    /// Does NOT touch WeaponManager weapon selection or CountermeasureManager mode switching.
    /// </summary>
    [HarmonyPatch]
    internal static class F15PIJeffPatches
    {
        private static void EnsureJeffControllerOnPeregrine(Aircraft aircraft)
        {
            if (aircraft == null || !PeregrineRegistry.IsPeregrine(aircraft.definition))
                return;

            if (aircraft.GetComponentInChildren<F15PIJeffEWController>(true) == null)
                aircraft.gameObject.AddComponent<F15PIJeffEWController>();
        }

        [HarmonyPatch(typeof(Aircraft), "Awake")]
        [HarmonyPostfix]
        private static void Aircraft_Awake_Postfix(Aircraft __instance)
        {
            EnsureJeffControllerOnPeregrine(__instance);
        }

        [HarmonyPatch(typeof(WeaponManager), "OrganizeWeaponStations")]
        [HarmonyPostfix]
        private static void OrganizeWeaponStations_Postfix(Aircraft ___aircraft)
        {
            EnsureJeffControllerOnPeregrine(___aircraft);
        }

        [HarmonyPatch(typeof(Hardpoint), "SpawnMount")]
        [HarmonyPostfix]
        private static void Hardpoint_SpawnMount_Postfix(Aircraft aircraft, WeaponMount weaponMount, GameObject __result)
        {
            EnsureJeffControllerOnPeregrine(aircraft);
        }
    }

    /// <summary>
    /// AN/ALQ-255 JEFF (Jamming Electronic Force Field) Electronic Warfare, DRFM decoy duplication,
    /// and close-range automated BOL countermeasure controller bound strictly to Pylon_Pod_R on the F-15PI Peregrine.
    /// Standalone native port replicating all jamming, DRFM phantom, and BOL mechanics without external mod dependencies.
    /// </summary>
    public class F15PIJeffEWController : MonoBehaviour
    {
        public enum ThreatTier
        {
            None = 0,
            FighterRadar = 1,
            GroundOrNavalRadar = 2,
            InboundRadarMissile = 3
        }

        private struct ThreatEntry
        {
            public Unit Unit;
            public ThreatTier Tier;
            public float Score;
            public float Distance;
            public string SeekerType;
            public bool IsRadarGuidedMissile;
            public bool IsTargetingHost;
        }

        private struct GhostSlot
        {
            public F15PIJeffPhantomTarget Phantom;
            public Vector3 Offset;
            public float NextRelocateTime;
        }

        [Header("AN/ALQ-255 JEFF EW Pod & Scan")]
        public string podObjectName = "F15PI_JEFF_EW_Pod";
        public string podMountJsonKey = "AN_ALQ_255_JEFF";
        public string podMountKeyword = "JEFF";

        public float scanInterval = 0.25f;
        public float ewRangeMeters = 65000f;
        public float fighterScanConeDegrees = 65f;
        public float radarWarningMemorySeconds = 3.5f;

        [Header("Jamming & Power Management")]
        public bool ewActive = true;
        public int maxConcurrentJamTargets = 5;
        public float tier1MissileJamIntensity = 1.15f;
        public float tier2GroundRadarJamIntensity = 0.85f;
        public float tier3FighterJamIntensity = 0.55f;
        public float baseJamPowerDraw = 10f;
        public float perTargetPowerDraw = 4.5f;
        public float drfmPowerDraw = 8f;
        public float powerReserveRatio = 0.20f;
        public float maxSelfEcmBonus = 1.6f;

        [Header("DRFM Multiple-Target Duplication")]
        public bool enableDrfmGhosts = true;
        public int drfmGhostCount = 7;
        public float ghostMinOffsetMeters = 150f;
        public float ghostMaxOffsetMeters = 600f;
        public float ghostRelocateInterval = 0.85f;
        public float ghostCloseRangeRelocateInterval = 0.25f;
        public float drfmKeepAliveSeconds = 6.0f;

        [Header("Asymmetric Cluster & Terminal RF Seeker Seduction")]
        public float clusterCenterMinOffsetMeters = 250f;
        public float clusterCenterMaxOffsetMeters = 650f;
        public float clusterCenterMaxVertMeters = 150f;
        public float clusterDriftInterval = 3.2f;

        public bool enableRadarMissileSeduction = true;
        public float seductionBurnThroughMeters = 800f;
        public float seductionPullOffInterval = 0.95f;

        [Header("Close-Range Automated BOL / MAWS (< 2,500m)")]
        public bool autoCountermeasuresEnabled = true;
        public float closeRangeDefendMeters = 2500f;
        public float chaffBurstInterval = 0.45f;
        public float flareBurstInterval = 0.45f;
        public float closeRangeJamMultiplier = 1.45f;

        public bool HasPodEquipped { get; private set; }
        public bool IsSystemOnline { get; private set; }
        public bool IsActivelyJamming { get; private set; }
        public bool AutoDefenseTriggered { get; private set; }
        public int ActiveThreatsCount { get; private set; }
        public int InboundMissileCount { get; private set; }
        public int HighestThreatTier { get; private set; }
        public int ActiveGhostCount { get; private set; }
        public float LastPowerDrawn { get; private set; }
        public string StatusLabel { get; private set; } = "DORMANT";

        private Aircraft _aircraft;
        private PowerSupply _powerSupply;
        private MissileWarning _missileWarning;
        private Transform _podMountTransform;
        private Transform _bolEjectPort;

        private bool _initialized;
        private float _nextScanTime;
        private float _lastPodEvalTime = -10f;
        private float _lastThreatTrackTime = -100f;
        private float _lastChaffBurstTime = -10f;
        private float _lastFlareBurstTime = -10f;
        private float _appliedEcmBonus;
        private float _currentPowerDemand;
        private bool _closeRangeThreatActive;

        private Vector3 _clusterCenterOffset;
        private Vector3 _clusterCenterTarget;
        private float _clusterDriftAngleRad;
        private float _nextClusterDriftTime = -10f;
        private bool _hasClusterCenter;
        private int _seductionGhostCursor;

        private readonly List<ThreatEntry> _threatList = new List<ThreatEntry>(32);
        private readonly Dictionary<int, float> _recentRwrEmitters = new Dictionary<int, float>(32);
        private readonly List<int> _staleRwrKeys = new List<int>(16);
        private readonly List<GhostSlot> _ghostSlots = new List<GhostSlot>(8);
        private readonly Dictionary<int, float> _missileSeductionNextTime = new Dictionary<int, float>(16);
        private readonly List<int> _staleMissileKeys = new List<int>(8);

        private Action<Aircraft.OnRadarWarning> _rwrHandler;

        private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static readonly FieldInfo FiMwsKnownMissiles = typeof(MissileWarning).GetField("knownMissiles", AnyInstance);
        private static readonly FieldInfo FiRadarActivated = typeof(Radar).GetField("activated", AnyInstance);
        private static readonly FieldInfo FiRadarDetectedTargets = typeof(Radar).GetField("detectedTargets", AnyInstance);
        private static readonly MethodInfo MiClientLocalJam = typeof(Unit).GetMethod("UserCode_RpcJam_569024588", AnyInstance);

        private void Start()
        {
            TryBindHostAircraft();
            _nextScanTime = Time.time + 0.35f;
        }

        private void OnDisable() => ShutdownSystems();

        private void OnDestroy()
        {
            if (_aircraft != null && _rwrHandler != null)
            {
                _aircraft.onRadarWarning -= _rwrHandler;
                _rwrHandler = null;
            }
            ShutdownSystems();
        }

        private void Update()
        {
            if (!_initialized)
            {
                TryBindHostAircraft();
                if (!_initialized) return;
            }

            if (_aircraft == null || _aircraft.disabled)
            {
                ShutdownSystems();
                return;
            }

            float now = Time.time;
            if (now >= _nextScanTime)
            {
                _nextScanTime = now + Mathf.Max(0.05f, scanInterval);
                RunEwScanCycle(now);
            }

            if (HasPodEquipped && ewActive && enableDrfmGhosts && _ghostSlots.Count > 0)
                MaintainGhostOffsets(now);
        }

        private void FixedUpdate()
        {
            if (!_initialized || _aircraft == null) return;

            if (HasPodEquipped && ewActive && enableDrfmGhosts && _ghostSlots.Count > 0)
                SyncPhantomKinematics();

            if (!HasPodEquipped || !ewActive || _currentPowerDemand <= 0f)
            {
                LastPowerDrawn = 0f;
                return;
            }

            if (_powerSupply != null)
            {
                float chargeRatio = _powerSupply.GetCharge();
                if (chargeRatio > powerReserveRatio)
                    LastPowerDrawn = _powerSupply.DrawPower(_currentPowerDemand);
                else
                    LastPowerDrawn = 0f;
            }
        }

        private void TryBindHostAircraft()
        {
            if (_initialized) return;
            _aircraft = GetComponent<Aircraft>() ?? GetComponentInParent<Aircraft>();
            if (_aircraft == null) return;

            _powerSupply = _aircraft.GetPowerSupply();
            _missileWarning = _aircraft.GetMissileWarningSystem();
            CacheSubComponents(_aircraft.transform);

            if (_rwrHandler == null)
            {
                _rwrHandler = OnAircraftRadarWarning;
                _aircraft.onRadarWarning += _rwrHandler;
            }

            EvaluatePodEquipped();
            _initialized = true;
        }

        private void CacheSubComponents(Transform root)
        {
            _podMountTransform = null;
            _bolEjectPort = null;
            foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
            {
                if (t == null) continue;
                if (_podMountTransform == null && string.Equals(t.name, "Mount_Pylon_Pod_R", StringComparison.OrdinalIgnoreCase))
                    _podMountTransform = t;
                else if (_bolEjectPort == null && string.Equals(t.name, "JEFF_BOL_EjectPort", StringComparison.OrdinalIgnoreCase))
                    _bolEjectPort = t;
            }
        }

        private void OnAircraftRadarWarning(Aircraft.OnRadarWarning evt)
        {
            if (!HasPodEquipped || !ewActive || (!evt.detected && !evt.isTarget)) return;
            Unit emitter = evt.emitter != null ? evt.emitter : (evt.radar != null ? evt.radar.GetAttachedUnit() : null);
            if (emitter == null) return;
            _recentRwrEmitters[emitter.GetInstanceID()] = Time.time + radarWarningMemorySeconds;
            if (evt.isTarget) _lastThreatTrackTime = Time.time;
        }

        /// <summary>
        /// Strictly verifies whether Pylon_Pod_R carries the AN/ALQ-255 JEFF EW Pod.
        /// Remains completely dormant if Pylon_Pod_R is empty.
        /// </summary>
        private void EvaluatePodEquipped()
        {
            bool hasCustomJeff = false;
            bool checkedInLoadout = false;

            WeaponManager wm = _aircraft.weaponManager;
            Loadout lo = _aircraft.loadout;
            if (wm?.hardpointSets != null && lo?.weapons != null)
            {
                int len = Math.Min(wm.hardpointSets.Length, lo.weapons.Count);
                for (int i = 0; i < len; i++)
                {
                    string setName = wm.hardpointSets[i]?.name ?? string.Empty;
                    if (setName.IndexOf("Pod R", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        setName.IndexOf("JEFF", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        checkedInLoadout = true;
                        hasCustomJeff = IsCustomJeffMount(lo.weapons[i]);
                        if (hasCustomJeff) break;
                    }
                }
            }

            if (!checkedInLoadout || !hasCustomJeff)
            {
                if (_podMountTransform == null) CacheSubComponents(_aircraft.transform);
                if (_podMountTransform != null)
                {
                    foreach (Transform ch in _podMountTransform.GetComponentsInChildren<Transform>(true))
                    {
                        if (ch != null && ch.gameObject.activeInHierarchy &&
                            (string.Equals(ch.name, podObjectName, StringComparison.OrdinalIgnoreCase) ||
                             ch.name.IndexOf("JEFF", StringComparison.OrdinalIgnoreCase) >= 0))
                        {
                            hasCustomJeff = true;
                            break;
                        }
                    }
                }
            }

            if (hasCustomJeff && _bolEjectPort == null)
                CacheSubComponents(_aircraft.transform);

            HasPodEquipped = hasCustomJeff;
        }

        private bool IsCustomJeffMount(WeaponMount m)
        {
            if (m == null) return false;
            if (!string.IsNullOrEmpty(m.jsonKey) &&
                string.Equals(m.jsonKey, podMountJsonKey, StringComparison.OrdinalIgnoreCase))
                return true;
            if (!string.IsNullOrEmpty(m.mountName) && m.mountName.IndexOf(podMountKeyword, StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            if (m.name.IndexOf(podMountKeyword, StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            if (m.info != null &&
                ((!string.IsNullOrEmpty(m.info.shortName) && m.info.shortName.IndexOf(podMountKeyword, StringComparison.OrdinalIgnoreCase) >= 0) ||
                 (!string.IsNullOrEmpty(m.info.weaponName) && m.info.weaponName.IndexOf(podMountKeyword, StringComparison.OrdinalIgnoreCase) >= 0)))
                return true;
            if (m.prefab != null)
            {
                foreach (Transform t in m.prefab.GetComponentsInChildren<Transform>(true))
                    if (t != null && (string.Equals(t.name, podObjectName, StringComparison.OrdinalIgnoreCase) || t.name.IndexOf("JEFF", StringComparison.OrdinalIgnoreCase) >= 0))
                        return true;
            }
            return false;
        }

        private void RunEwScanCycle(float now)
        {
            if (now - _lastPodEvalTime >= 1.0f)
            {
                _lastPodEvalTime = now;
                EvaluatePodEquipped();
            }

            if (!HasPodEquipped || !ewActive)
            {
                StatusLabel = HasPodEquipped ? "EW STBY" : "DORMANT";
                ShutdownSystems();
                return;
            }

            IsSystemOnline = true;
            float chargeRatio = _powerSupply != null ? Mathf.Clamp01(_powerSupply.GetCharge()) : 1f;
            float powerBudgetScale = chargeRatio <= powerReserveRatio ? 0f : Mathf.Clamp01((chargeRatio - powerReserveRatio) / Mathf.Max(0.05f, 1f - powerReserveRatio));

            PruneStaleRwrMemory(now);
            ScanAndPrioritizeThreats(now);

            ExecutePrioritizedJamming(powerBudgetScale);
            ExecuteCloseRangeBolDefense(now);
            ManageDrfmGhosts(now, powerBudgetScale);
            ExecuteRadarMissileSeduction(now, powerBudgetScale);
            UpdatePowerDemand(powerBudgetScale);
            UpdateStatusSummary(chargeRatio);
        }

        private void PruneStaleRwrMemory(float now)
        {
            if (_recentRwrEmitters.Count == 0) return;
            _staleRwrKeys.Clear();
            foreach (var kvp in _recentRwrEmitters)
                if (now > kvp.Value) _staleRwrKeys.Add(kvp.Key);
            for (int i = 0; i < _staleRwrKeys.Count; i++)
                _recentRwrEmitters.Remove(_staleRwrKeys[i]);
        }

        private void ScanAndPrioritizeThreats(float now)
        {
            _threatList.Clear();
            InboundMissileCount = 0;
            _closeRangeThreatActive = false;

            FactionHQ hostHq = _aircraft.NetworkHQ;
            PersistentID hostId = _aircraft.persistentID;
            Vector3 hostPos = _aircraft.transform.position;
            float maxRangeSq = ewRangeMeters * ewRangeMeters;

            HashSet<int> visitedIds = new HashSet<int>();
            if (_missileWarning != null && FiMwsKnownMissiles != null)
            {
                if (FiMwsKnownMissiles.GetValue(_missileWarning) is IList mwsList)
                {
                    for (int i = 0; i < mwsList.Count; i++)
                    {
                        if (mwsList[i] is Unit u && u != null && !u.disabled && visitedIds.Add(u.GetInstanceID()))
                            EvaluateCandidateUnit(u, hostHq, hostId, hostPos, maxRangeSq, true, now);
                    }
                }
            }

            if (UnitRegistry.allUnits != null)
            {
                for (int i = 0; i < UnitRegistry.allUnits.Count; i++)
                {
                    Unit candidate = UnitRegistry.allUnits[i];
                    if (candidate == null || candidate == _aircraft || candidate.disabled) continue;
                    if (!visitedIds.Add(candidate.GetInstanceID())) continue;
                    if (F15PIJeffPhantomHelper.IsPhantomUnit(candidate)) continue;
                    EvaluateCandidateUnit(candidate, hostHq, hostId, hostPos, maxRangeSq, false, now);
                }
            }

            _threatList.Sort((a, b) =>
            {
                int tierCmp = ((int)b.Tier).CompareTo((int)a.Tier);
                return tierCmp != 0 ? tierCmp : b.Score.CompareTo(a.Score);
            });

            ActiveThreatsCount = _threatList.Count;
            HighestThreatTier = _threatList.Count > 0 ? (int)_threatList[0].Tier : 0;
        }

        private void EvaluateCandidateUnit(Unit unit, FactionHQ hostHq, PersistentID hostId, Vector3 hostPos, float maxRangeSq, bool fromMws, float now)
        {
            FactionHQ candidateHq = unit.NetworkHQ;
            if (candidateHq == null || (hostHq != null && candidateHq == hostHq)) return;

            Vector3 delta = unit.transform.position - hostPos;
            float distSq = delta.sqrMagnitude;
            if (distSq > maxRangeSq && !fromMws) return;

            float dist = Mathf.Sqrt(Mathf.Max(distSq, 1f));
            if (unit is Missile m)
            {
                bool targetsHost = fromMws || (m.targetID.IsValid && m.targetID == hostId);
                if (!targetsHost) return;

                InboundMissileCount++;
                if (dist <= closeRangeDefendMeters) _closeRangeThreatActive = true;

                string seekerType = m.GetSeekerType() ?? string.Empty;
                bool isRfSeeker = seekerType.IndexOf("ARH", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                  seekerType.IndexOf("SARH", StringComparison.OrdinalIgnoreCase) >= 0;

                _threatList.Add(new ThreatEntry
                {
                    Unit = m,
                    Tier = (isRfSeeker || string.IsNullOrEmpty(seekerType)) ? ThreatTier.InboundRadarMissile : ThreatTier.None,
                    Score = 3000f + Mathf.Max(0f, ewRangeMeters - dist) * 0.05f,
                    Distance = dist,
                    SeekerType = seekerType,
                    IsRadarGuidedMissile = isRfSeeker,
                    IsTargetingHost = true
                });
                _lastThreatTrackTime = now;
                return;
            }

            Radar radarObj = unit.radar as Radar;
            bool hasActiveRadar = radarObj != null && FiRadarActivated != null && (bool)FiRadarActivated.GetValue(radarObj);
            bool recentRwr = _recentRwrEmitters.ContainsKey(unit.GetInstanceID());
            if (!hasActiveRadar && !recentRwr) return;

            bool checkIsTarget = unit.CheckIsTarget(_aircraft) || (radarObj != null && radarObj.CheckIsTarget(_aircraft));
            bool radarSeesHost = false;
            if (radarObj != null && FiRadarDetectedTargets?.GetValue(radarObj) is IList detected && detected.Contains(_aircraft))
                radarSeesHost = true;

            if (checkIsTarget || radarSeesHost || recentRwr)
                _lastThreatTrackTime = now;

            if (!(unit is Aircraft))
            {
                if (checkIsTarget || radarSeesHost || recentRwr)
                {
                    _threatList.Add(new ThreatEntry
                    {
                        Unit = unit,
                        Tier = ThreatTier.GroundOrNavalRadar,
                        Score = 2000f + (checkIsTarget ? 400f : 0f) + Mathf.Max(0f, ewRangeMeters - dist) * 0.03f,
                        Distance = dist,
                        SeekerType = "SAM/RADAR",
                        IsTargetingHost = checkIsTarget || radarSeesHost
                    });
                }
            }
            else
            {
                Vector3 toHost = (-delta).normalized;
                float angleDeg = Vector3.Angle(unit.transform.forward, toHost);
                if (checkIsTarget || radarSeesHost || recentRwr || angleDeg <= fighterScanConeDegrees)
                {
                    _threatList.Add(new ThreatEntry
                    {
                        Unit = unit,
                        Tier = ThreatTier.FighterRadar,
                        Score = 1000f + (checkIsTarget ? 300f : 0f) + Mathf.Max(0f, fighterScanConeDegrees - angleDeg) * 2f + Mathf.Max(0f, ewRangeMeters - dist) * 0.02f,
                        Distance = dist,
                        SeekerType = "A2A RADAR",
                        IsTargetingHost = checkIsTarget || radarSeesHost
                    });
                }
            }
        }

        private void ExecutePrioritizedJamming(float powerBudgetScale)
        {
            if (powerBudgetScale <= 0f)
            {
                IsActivelyJamming = false;
                ApplySelfEcmDelta(0f);
                return;
            }

            int jammedCount = 0;
            bool hostIsServer = _aircraft.IsServer;

            for (int i = 0; i < _threatList.Count && jammedCount < maxConcurrentJamTargets; i++)
            {
                ThreatEntry entry = _threatList[i];
                if (entry.Unit == null || entry.Tier == ThreatTier.None) continue;

                float intensity = entry.Tier == ThreatTier.InboundRadarMissile
                    ? tier1MissileJamIntensity * (entry.Distance <= closeRangeDefendMeters ? closeRangeJamMultiplier : 1f)
                    : (entry.Tier == ThreatTier.GroundOrNavalRadar ? tier2GroundRadarJamIntensity : tier3FighterJamIntensity);

                float rangeFactor = Mathf.Clamp(1.1f - (entry.Distance / ewRangeMeters) * 0.65f, 0.35f, 1.15f);
                float effectiveJam = intensity * rangeFactor * powerBudgetScale;

                var args = new Unit.JamEventArgs { jammingUnit = _aircraft, jamAmount = effectiveJam };
                if (hostIsServer)
                    entry.Unit.Jam(args);
                else if (MiClientLocalJam != null)
                    MiClientLocalJam.Invoke(entry.Unit, new object[] { args });

                jammedCount++;
            }

            IsActivelyJamming = jammedCount > 0;
            float desiredSelfEcm = IsActivelyJamming
                ? maxSelfEcmBonus * powerBudgetScale * (_closeRangeThreatActive ? 1.25f : 1f)
                : 0.25f * powerBudgetScale;
            ApplySelfEcmDelta(desiredSelfEcm);
        }

        private void ApplySelfEcmDelta(float targetBonus)
        {
            if (_aircraft == null) return;
            float delta = targetBonus - _appliedEcmBonus;
            if (Mathf.Abs(delta) >= 0.001f)
            {
                _aircraft.AddECMIntensity(delta);
                _appliedEcmBonus = targetBonus;
            }
        }

        private void ExecuteCloseRangeBolDefense(float now)
        {
            if (!autoCountermeasuresEnabled) { AutoDefenseTriggered = false; return; }

            bool needChaff = false, needFlare = false, anyClose = false;
            for (int i = 0; i < _threatList.Count; i++)
            {
                ThreatEntry t = _threatList[i];
                if (!t.IsTargetingHost || t.Unit == null || t.Distance > closeRangeDefendMeters || !(t.Unit is Missile))
                    continue;
                anyClose = true;
                if (t.SeekerType.IndexOf("IR", StringComparison.OrdinalIgnoreCase) >= 0) needFlare = true;
                else if (t.IsRadarGuidedMissile) needChaff = true;
                else { needChaff = true; needFlare = true; }
            }

            AutoDefenseTriggered = anyClose;
            if (!anyClose) return;

            if (needChaff && now - _lastChaffBurstTime >= chaffBurstInterval)
            {
                F15PIJeffPhantomHelper.FireSilentBolDecoy(_aircraft, true, _bolEjectPort);
                _lastChaffBurstTime = now;
            }
            if (needFlare && now - _lastFlareBurstTime >= flareBurstInterval)
            {
                F15PIJeffPhantomHelper.FireSilentBolDecoy(_aircraft, false, _bolEjectPort);
                _lastFlareBurstTime = now;
            }
        }

        private void ManageDrfmGhosts(float now, float powerBudgetScale)
        {
            bool trackedRecently = (now - _lastThreatTrackTime) <= drfmKeepAliveSeconds;
            bool shouldSpawn = enableDrfmGhosts && HasPodEquipped && ewActive && powerBudgetScale > 0f && trackedRecently;
            if (!shouldSpawn || !_aircraft.IsServer)
            {
                DestroyAllGhosts();
                return;
            }

            int desiredCount = Mathf.Clamp(drfmGhostCount, 6, 8);
            if (_ghostSlots.Count == 0 || !_hasClusterCenter)
                UpdateClusterCenterDrift(now, immediateSnap: true);

            while (_ghostSlots.Count > desiredCount)
            {
                int last = _ghostSlots.Count - 1;
                if (_ghostSlots[last].Phantom != null) F15PIJeffPhantomHelper.DestroyPhantom(_ghostSlots[last].Phantom);
                _ghostSlots.RemoveAt(last);
            }

            for (int i = _ghostSlots.Count; i < desiredCount; i++)
            {
                F15PIJeffPhantomTarget phantom = F15PIJeffPhantomHelper.SpawnPhantom(_aircraft, i + 1);
                if (phantom == null) break;
                _ghostSlots.Add(new GhostSlot
                {
                    Phantom = phantom,
                    Offset = GenerateRandomGhostOffset(i, desiredCount),
                    NextRelocateTime = now + UnityEngine.Random.Range(0.15f, ghostRelocateInterval)
                });
            }
            ActiveGhostCount = _ghostSlots.Count;
        }

        private void ExecuteRadarMissileSeduction(float now, float powerBudgetScale)
        {
            if (!enableRadarMissileSeduction || !HasPodEquipped || !ewActive || powerBudgetScale <= 0f || _ghostSlots.Count == 0 || !_aircraft.IsServer)
                return;

            for (int i = 0; i < _threatList.Count; i++)
            {
                ThreatEntry t = _threatList[i];
                if (!t.IsTargetingHost || !(t.Unit is Missile m)) continue;
                if (!string.IsNullOrEmpty(t.SeekerType) && t.SeekerType.IndexOf("IR", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                if (!t.IsRadarGuidedMissile && !string.IsNullOrEmpty(t.SeekerType)) continue;
                if (t.Distance <= seductionBurnThroughMeters) continue;

                int missileId = m.GetInstanceID();
                if (_missileSeductionNextTime.TryGetValue(missileId, out float nextPull) && now < nextPull) continue;

                F15PIJeffPhantomTarget decoy = SelectSeductionDecoyPhantom();
                if (decoy == null) break;

                if (F15PIJeffPhantomHelper.SeduceRadarMissileToPhantom(m, decoy))
                {
                    _missileSeductionNextTime[missileId] = now + seductionPullOffInterval;
                    _lastThreatTrackTime = now;
                }
            }

            if (_missileSeductionNextTime.Count > 0)
            {
                _staleMissileKeys.Clear();
                foreach (var kvp in _missileSeductionNextTime)
                    if (now - kvp.Value > 12f) _staleMissileKeys.Add(kvp.Key);
                for (int i = 0; i < _staleMissileKeys.Count; i++)
                    _missileSeductionNextTime.Remove(_staleMissileKeys[i]);
            }
        }

        private F15PIJeffPhantomTarget SelectSeductionDecoyPhantom()
        {
            if (_ghostSlots.Count == 0 || _aircraft == null) return null;
            Vector3 hostPos = _aircraft.transform.position;
            F15PIJeffPhantomTarget fallback = null;
            for (int attempt = 0; attempt < _ghostSlots.Count; attempt++)
            {
                int idx = (_seductionGhostCursor + attempt) % _ghostSlots.Count;
                F15PIJeffPhantomTarget cand = _ghostSlots[idx].Phantom;
                if (cand == null) continue;
                if (fallback == null) fallback = cand;
                if ((cand.transform.position - hostPos).sqrMagnitude >= 180f * 180f)
                {
                    _seductionGhostCursor = (idx + 1) % _ghostSlots.Count;
                    return cand;
                }
            }
            _seductionGhostCursor = (_seductionGhostCursor + 1) % _ghostSlots.Count;
            return fallback;
        }

        private void UpdateClusterCenterDrift(float now, bool immediateSnap)
        {
            if (!_hasClusterCenter || now >= _nextClusterDriftTime)
            {
                _clusterDriftAngleRad = !_hasClusterCenter
                    ? UnityEngine.Random.Range(0f, Mathf.PI * 2f)
                    : _clusterDriftAngleRad + UnityEngine.Random.Range(65f, 155f) * (UnityEngine.Random.value < 0.5f ? -1f : 1f) * Mathf.Deg2Rad;

                float centerDist = UnityEngine.Random.Range(clusterCenterMinOffsetMeters, Mathf.Max(clusterCenterMinOffsetMeters + 25f, clusterCenterMaxOffsetMeters));
                float centerVert = UnityEngine.Random.Range(-clusterCenterMaxVertMeters, clusterCenterMaxVertMeters);
                _clusterCenterTarget = new Vector3(Mathf.Cos(_clusterDriftAngleRad) * centerDist, centerVert, Mathf.Sin(_clusterDriftAngleRad) * centerDist);

                if (_aircraft != null)
                {
                    float minCenterY = Mathf.Max(45f, _aircraft.transform.position.y - 120f);
                    if (_aircraft.transform.position.y + _clusterCenterTarget.y < minCenterY)
                        _clusterCenterTarget.y = minCenterY - _aircraft.transform.position.y;
                }

                _nextClusterDriftTime = now + Mathf.Max(0.5f, clusterDriftInterval * UnityEngine.Random.Range(0.8f, 1.25f));
                if (!_hasClusterCenter || immediateSnap)
                {
                    _clusterCenterOffset = _clusterCenterTarget;
                    _hasClusterCenter = true;
                }
            }
            _clusterCenterOffset = Vector3.MoveTowards(_clusterCenterOffset, _clusterCenterTarget, 145f * Time.deltaTime);
        }

        private void MaintainGhostOffsets(float now)
        {
            UpdateClusterCenterDrift(now, immediateSnap: false);
            float interval = _closeRangeThreatActive ? ghostCloseRangeRelocateInterval : ghostRelocateInterval;
            for (int i = 0; i < _ghostSlots.Count; i++)
            {
                GhostSlot slot = _ghostSlots[i];
                if (slot.Phantom == null) continue;
                if (now >= slot.NextRelocateTime)
                {
                    slot.Offset = GenerateRandomGhostOffset(i, _ghostSlots.Count);
                    slot.NextRelocateTime = now + Mathf.Max(0.1f, interval * UnityEngine.Random.Range(0.75f, 1.25f));
                    _ghostSlots[i] = slot;
                }
            }
        }

        private Vector3 GenerateRandomGhostOffset(int index, int totalCount)
        {
            float sectorAngle = ((float)index / Mathf.Max(1, totalCount)) * Mathf.PI * 2f + UnityEngine.Random.Range(-0.35f, 0.35f);
            float radius = UnityEngine.Random.Range(ghostMinOffsetMeters, Mathf.Max(ghostMinOffsetMeters + 25f, ghostMaxOffsetMeters));
            float vert = UnityEngine.Random.Range(-0.28f, 0.38f) * radius;
            float horiz = Mathf.Sqrt(Mathf.Max(0f, radius * radius - vert * vert));
            Vector3 worldOffset = _clusterCenterOffset + new Vector3(Mathf.Cos(sectorAngle) * horiz, vert, Mathf.Sin(sectorAngle) * horiz);

            Vector3 candWorld = _aircraft.transform.position + worldOffset;
            float minSafeY = Mathf.Max(45f, _aircraft.transform.position.y - 120f);
            if (candWorld.y < minSafeY) worldOffset.y += minSafeY - candWorld.y;
            return worldOffset;
        }

        private void SyncPhantomKinematics()
        {
            if (_aircraft == null) return;
            Vector3 hostPos = _aircraft.transform.position;
            Quaternion hostRot = _aircraft.transform.rotation;
            Vector3 hostVel = _aircraft.rb != null ? _aircraft.rb.velocity : Vector3.zero;
            float hostRcs = _aircraft.RCS;

            for (int i = 0; i < _ghostSlots.Count; i++)
                if (_ghostSlots[i].Phantom != null)
                    _ghostSlots[i].Phantom.SyncKinematics(hostPos + _ghostSlots[i].Offset, hostRot, hostVel, hostRcs);
        }

        private void DestroyAllGhosts()
        {
            for (int i = _ghostSlots.Count - 1; i >= 0; i--)
                if (_ghostSlots[i].Phantom != null) F15PIJeffPhantomHelper.DestroyPhantom(_ghostSlots[i].Phantom);
            _ghostSlots.Clear();
            ActiveGhostCount = 0;
        }

        private void UpdatePowerDemand(float powerBudgetScale)
        {
            if (!HasPodEquipped || !ewActive || powerBudgetScale <= 0f) { _currentPowerDemand = 0f; return; }
            float demand = 0f;
            if (IsActivelyJamming) demand += baseJamPowerDraw + Mathf.Min(_threatList.Count, maxConcurrentJamTargets) * perTargetPowerDraw;
            if (_ghostSlots.Count > 0) demand += drfmPowerDraw;
            _currentPowerDemand = demand;
        }

        private void UpdateStatusSummary(float chargeRatio)
        {
            if (chargeRatio <= powerReserveRatio) StatusLabel = "CAP RESERVE";
            else if (AutoDefenseTriggered) StatusLabel = "BOL ACTIVE";
            else if (_ghostSlots.Count > 0 && IsActivelyJamming) StatusLabel = "DRFM+JAM";
            else if (IsActivelyJamming) StatusLabel = "JAMMING";
            else StatusLabel = "JEFF RDY";
        }

        private void ShutdownSystems()
        {
            IsSystemOnline = false;
            IsActivelyJamming = false;
            AutoDefenseTriggered = false;
            ActiveThreatsCount = 0;
            InboundMissileCount = 0;
            HighestThreatTier = 0;
            LastPowerDrawn = 0f;
            _currentPowerDemand = 0f;
            _threatList.Clear();
            _missileSeductionNextTime.Clear();
            _hasClusterCenter = false;
            ApplySelfEcmDelta(0f);
            DestroyAllGhosts();
        }
    }

    public class F15PIJeffPhantomTarget : Unit, IRadarReturn
    {
        private UnitDefinition _ownedDefinition;
        private Rigidbody _phantomRb;
        private bool _cleanedUp;

        [NonSerialized]
        public float SimulatedEcmIntensity;

        public override void Awake()
        {
            if (definition != null) RCS = definition.radarSize;
            if (_phantomRb == null)
            {
                _phantomRb = GetComponent<Rigidbody>();
                if (_phantomRb != null) SetRB(_phantomRb);
            }
        }

        public void InitializePhantom(Aircraft hostAircraft, UnitDefinition clonedDef, PersistentID id, Rigidbody body)
        {
            _ownedDefinition = clonedDef;
            _phantomRb = body;
            SetRB(body);
            definition = clonedDef;
            persistentID = id;
            unitName = !string.IsNullOrEmpty(hostAircraft.unitName) ? hostAircraft.unitName : "F-15PI";
            RCS = Mathf.Max(0.05f, hostAircraft.RCS);
            maxRadius = hostAircraft.maxRadius;
            disabled = false;
            unitState = UnitState.Active;
            HQ = new NetworkBehaviorSyncvar(hostAircraft.NetworkHQ);

            transform.SetPositionAndRotation(hostAircraft.transform.position, hostAircraft.transform.rotation);
            if (hostAircraft.rb != null && body != null)
            {
                body.velocity = hostAircraft.rb.velocity;
                speed = hostAircraft.rb.velocity.magnitude;
            }
        }

        public void SyncKinematics(Vector3 worldPos, Quaternion rot, Vector3 velocity, float hostRcs)
        {
            if (disabled) return;
            transform.SetPositionAndRotation(worldPos, rot);
            if (_phantomRb != null) { _phantomRb.position = worldPos; _phantomRb.rotation = rot; _phantomRb.velocity = velocity; }
            speed = velocity.magnitude;
            RCS = Mathf.Max(0.05f, hostRcs);
            radarAlt = Mathf.Max(0f, worldPos.GlobalY());
        }

        public override void CheckRadarAlt() => radarAlt = Mathf.Max(0f, transform.position.GlobalY());

        public float GetRadarReturn(Vector3 source, Radar radar, Unit emitter, float dist, float clutter, RadarParams radarParams, bool triggerWarning)
        {
            if (disabled) return 0f;
            Vector3 direction = FastMath.NormalizedDirection(source, transform.position);
            return radarParams.GetSignalStrength(direction, dist, rb, RCS, clutter, SimulatedEcmIntensity);
        }

        public float GetECMIntensity() => SimulatedEcmIntensity;

        public void TeardownPhantom()
        {
            if (_cleanedUp) return;
            _cleanedUp = true;
            disabled = true;
            unitState = UnitState.Destroyed;
            try { base.UnitDisabled(false, true); } catch { }
            try
            {
                if (NetworkHQ != null && NetworkManagerNuclearOption.i != null && NetworkManagerNuclearOption.i.Server.Active)
                    NetworkHQ.factionRadarReturn.Remove(persistentID);
                foreach (FactionHQ hq in FactionRegistry.GetAllHQs())
                    hq?.trackingDatabase.Remove(persistentID);
            }
            catch { }
            UnitRegistry.persistentUnitLookup.Remove(persistentID);
            if (_ownedDefinition != null) { Destroy(_ownedDefinition); _ownedDefinition = null; }
        }

        protected override void OnDestroy() => TeardownPhantom();
    }

    public static class F15PIJeffPhantomHelper
    {
        private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static readonly FieldInfo FiFlarePrefab = typeof(FlareEjector).GetField("flarePrefab", AnyInstance);
        private static readonly FieldInfo FiFlarePoints = typeof(FlareEjector).GetField("ejectionPoints", AnyInstance);
        private static readonly FieldInfo FiFlareVel = typeof(FlareEjector).GetField("ejectionVelocity", AnyInstance);
        private static readonly FieldInfo FiFlareVar = typeof(FlareEjector).GetField("ejectionVelocityVariance", AnyInstance);
        private static readonly FieldInfo FiFlareSound = typeof(FlareEjector).GetField("ejectionSound", AnyInstance);
        private static readonly FieldInfo FiFlareVol = typeof(FlareEjector).GetField("ejectionVolume", AnyInstance);

        private static readonly FieldInfo FiChaffPrefab = typeof(ChaffEjector).GetField("chaffPrefab", AnyInstance);
        private static readonly FieldInfo FiChaffPoints = typeof(ChaffEjector).GetField("ejectionPoints", AnyInstance);
        private static readonly FieldInfo FiChaffVel = typeof(ChaffEjector).GetField("ejectionVelocity", AnyInstance);
        private static readonly FieldInfo FiChaffVar = typeof(ChaffEjector).GetField("ejectionVelocityVariance", AnyInstance);
        private static readonly FieldInfo FiChaffSound = typeof(ChaffEjector).GetField("ejectionSound", AnyInstance);
        private static readonly FieldInfo FiChaffVol = typeof(ChaffEjector).GetField("ejectionVolume", AnyInstance);

        private static readonly FieldInfo FiSeekerTargetUnit = typeof(MissileSeeker).GetField("targetUnit", AnyInstance);
        private static readonly FieldInfo FiArhKnownPos = typeof(ARHSeeker).GetField("knownPos", AnyInstance);
        private static readonly FieldInfo FiArhKnownVel = typeof(ARHSeeker).GetField("knownVel", AnyInstance);
        private static readonly FieldInfo FiSarhKnownPos = typeof(SARHSeeker).GetField("knownPos", AnyInstance);
        private static readonly FieldInfo FiSarhKnownVel = typeof(SARHSeeker).GetField("knownVel", AnyInstance);
        private static readonly FieldInfo FiSarhTargetTf = typeof(SARHSeeker).GetField("targetTransform", AnyInstance);

        private static GameObject _emptyPhantomStub;
        private static GameObject _cachedFlarePrefab;
        private static GameObject _cachedChaffPrefab;
        private static AudioClip _cachedBolClip;
        private static float _cachedBolVol = 0.45f;
        private static int _bolPointCycle;

        public static F15PIJeffPhantomTarget SpawnPhantom(Aircraft hostAircraft, int slotIndex)
        {
            if (hostAircraft == null || hostAircraft.disabled || hostAircraft.NetworkHQ == null || hostAircraft.definition == null)
                return null;
            if (NetworkManagerNuclearOption.i == null || !NetworkManagerNuclearOption.i.Server.Active)
                return null;

            GameObject go = new GameObject($"F15PI_JEFF_DRFM_{slotIndex}");
            go.SetActive(false);
            go.AddComponent<NetworkIdentity>();
            Rigidbody body = go.AddComponent<Rigidbody>();
            body.isKinematic = true;
            body.useGravity = false;
            body.detectCollisions = false;

            UnitDefinition clonedDef = CloneRadarDefinition(hostAircraft.definition, hostAircraft.RCS);
            F15PIJeffPhantomTarget phantom = go.AddComponent<F15PIJeffPhantomTarget>();
            PersistentID phantomId = UnitRegistry.GetNextIndex();
            phantom.InitializePhantom(hostAircraft, clonedDef, phantomId, body);
            phantom.SimulatedEcmIntensity = 1.15f;

            StripVisualAndCollisionComponents(go);

            go.SetActive(true);
            UnitRegistry.persistentUnitLookup[phantomId] = new PersistentUnit(phantom, phantomId);
            hostAircraft.NetworkHQ.factionRadarReturn.Add(phantomId);
            return phantom;
        }

        private static GameObject GetOrCreateEmptyPhantomStub()
        {
            if (_emptyPhantomStub == null)
            {
                _emptyPhantomStub = new GameObject("F15PI_JEFF_PhantomStub");
                _emptyPhantomStub.SetActive(false);
                UnityEngine.Object.DontDestroyOnLoad(_emptyPhantomStub);
            }
            return _emptyPhantomStub;
        }

        private static UnitDefinition CloneRadarDefinition(UnitDefinition src, float currentRcs)
        {
            UnitDefinition def = src is AircraftDefinition
                ? ScriptableObject.CreateInstance<AircraftDefinition>()
                : ScriptableObject.CreateInstance<UnitDefinition>();
            def.name = src.name + "_JEFF_DRFM";
            def.unitName = src.unitName;
            def.bogeyName = src.bogeyName;
            def.code = src.code;
            def.typeIdentity = src.typeIdentity;
            def.roleIdentity = src.roleIdentity;
            def.mapIcon = src.mapIcon;
            def.friendlyIcon = src.friendlyIcon;
            def.hostileIcon = src.hostileIcon;
            def.mapOrient = src.mapOrient;
            def.iconSize = src.iconSize;
            def.mapIconSize = src.mapIconSize;
            def.radarSize = Mathf.Max(0.05f, currentRcs);
            def.visibleRange = 0f;
            def.iconRange = src.iconRange;
            def.length = src.length;
            def.width = src.width;
            def.height = src.height;
            def.value = src.value;
            def.armorTier = src.armorTier;
            def.unitPrefab = GetOrCreateEmptyPhantomStub();
            def.dontAutomaticallyAddToEncyclopedia = true;

            if (def is AircraftDefinition acDef && src is AircraftDefinition srcAc)
            {
                acDef.aircraftInfo = srcAc.aircraftInfo;
                acDef.aircraftParameters = srcAc.aircraftParameters;
            }
            return def;
        }

        private static void StripVisualAndCollisionComponents(GameObject go)
        {
            Renderer[] renderers = go.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                if (renderers[i] != null)
                {
                    renderers[i].enabled = false;
                    UnityEngine.Object.Destroy(renderers[i]);
                }
            }
            MeshFilter[] filters = go.GetComponentsInChildren<MeshFilter>(true);
            for (int i = 0; i < filters.Length; i++)
                if (filters[i] != null) UnityEngine.Object.Destroy(filters[i]);
            Collider[] colliders = go.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < colliders.Length; i++)
            {
                if (colliders[i] != null)
                {
                    colliders[i].enabled = false;
                    UnityEngine.Object.Destroy(colliders[i]);
                }
            }
        }

        public static void DestroyPhantom(F15PIJeffPhantomTarget phantom)
        {
            if (phantom == null) return;
            phantom.TeardownPhantom();
            UnityEngine.Object.Destroy(phantom.gameObject);
        }

        public static bool IsPhantomUnit(Unit unit) => unit is F15PIJeffPhantomTarget;

        public static bool SeduceRadarMissileToPhantom(Missile missile, F15PIJeffPhantomTarget phantom)
        {
            if (missile == null || missile.disabled || phantom == null || phantom.disabled ||
                NetworkManagerNuclearOption.i == null || !NetworkManagerNuclearOption.i.Server.Active)
                return false;

            Vector3 decoyVel = phantom.rb != null ? phantom.rb.velocity : Vector3.zero;
            GlobalPosition decoyPos = phantom.GlobalPosition();
            missile.SetTarget(phantom);
            missile.SetAimpoint(decoyPos, decoyVel);

            MissileSeeker seeker = missile.GetComponent<MissileSeeker>();
            if (seeker != null)
            {
                FiSeekerTargetUnit?.SetValue(seeker, phantom);
                if (seeker is ARHSeeker arh)
                {
                    FiArhKnownPos?.SetValue(arh, decoyPos);
                    FiArhKnownVel?.SetValue(arh, decoyVel);
                }
                else if (seeker is SARHSeeker sarh)
                {
                    FiSarhKnownPos?.SetValue(sarh, decoyPos);
                    FiSarhKnownVel?.SetValue(sarh, decoyVel);
                    FiSarhTargetTf?.SetValue(sarh, phantom.transform);
                }
                if (seeker.proximityFuse && phantom.rb != null)
                    missile.SetProxyFuse(phantom.transform, phantom.rb);
            }
            return true;
        }

        public static bool FireSilentBolDecoy(Aircraft hostAircraft, bool isChaff, Transform explicitPort)
        {
            if (hostAircraft == null || hostAircraft.disabled || NetworkSceneSingleton<Spawner>.i == null)
                return false;

            EnsureDecoyPrefabs(hostAircraft);
            GameObject prefab = isChaff ? (_cachedChaffPrefab ?? _cachedFlarePrefab) : (_cachedFlarePrefab ?? _cachedChaffPrefab);
            if (prefab == null) return false;

            Transform launchTf = explicitPort;
            Vector3 inheritedVel = hostAircraft.rb != null ? hostAircraft.rb.velocity : Vector3.zero;
            float ejectVel = 22f;
            float ejectVar = 0.15f;

            if (isChaff)
            {
                ChaffEjector ce = hostAircraft.GetComponentInChildren<ChaffEjector>(true);
                if (ce != null)
                {
                    if (FiChaffVel != null) ejectVel = (float)FiChaffVel.GetValue(ce);
                    if (FiChaffVar != null) ejectVar = (float)FiChaffVar.GetValue(ce);
                    if (launchTf == null) launchTf = PickEjectionTransform(FiChaffPoints?.GetValue(ce) as Array, ref inheritedVel);
                }
            }
            else
            {
                FlareEjector fe = hostAircraft.GetComponentInChildren<FlareEjector>(true);
                if (fe != null)
                {
                    if (FiFlareVel != null) ejectVel = (float)FiFlareVel.GetValue(fe);
                    if (FiFlareVar != null) ejectVar = (float)FiFlareVar.GetValue(fe);
                    if (launchTf == null) launchTf = PickEjectionTransform(FiFlarePoints?.GetValue(fe) as Array, ref inheritedVel);
                }
            }

            if (launchTf == null) launchTf = hostAircraft.transform;

            for (int i = 0; i < 2; i++)
            {
                Vector3 dir = i == 0
                    ? (launchTf.forward - hostAircraft.transform.up * 0.25f).normalized
                    : (-hostAircraft.transform.forward + (i % 2 == 0 ? 0.35f : -0.35f) * hostAircraft.transform.right - hostAircraft.transform.up * 0.25f).normalized;
                float spd = ejectVel + UnityEngine.Random.Range(-1f, 1f) * ejectVar * ejectVel;
                Vector3 launchVel = inheritedVel + dir * spd;

                GameObject decoy = NetworkSceneSingleton<Spawner>.i.SpawnLocal(prefab, Datum.origin);
                if (decoy == null) continue;
                decoy.transform.position = launchTf.position;

                RadarChaff chaffComp = decoy.GetComponent<RadarChaff>();
                if (chaffComp != null)
                {
                    chaffComp.LaunchChaff(hostAircraft, launchTf, launchVel);
                    continue;
                }
                IRFlare flareComp = decoy.GetComponent<IRFlare>();
                if (flareComp != null)
                    flareComp.LaunchFlare(hostAircraft, launchTf, launchVel);
            }

            if (_cachedBolClip != null) AudioSource.PlayClipAtPoint(_cachedBolClip, launchTf.position, _cachedBolVol);
            return true;
        }

        private static Transform PickEjectionTransform(Array points, ref Vector3 inheritedVel)
        {
            if (points == null || points.Length == 0) return null;
            object elem = points.GetValue((_bolPointCycle++) % points.Length);
            if (elem == null) return null;
            Type t = elem.GetType();
            Transform tf = t.GetField("transform", AnyInstance)?.GetValue(elem) as Transform;
            UnitPart part = t.GetField("part", AnyInstance)?.GetValue(elem) as UnitPart;
            if (part != null && part.rb != null) inheritedVel = part.rb.velocity;
            return tf;
        }

        private static void EnsureDecoyPrefabs(Aircraft hostAircraft)
        {
            if (_cachedFlarePrefab == null)
            {
                FlareEjector fe = hostAircraft.GetComponentInChildren<FlareEjector>(true) ?? Resources.FindObjectsOfTypeAll<FlareEjector>().FirstOrDefault();
                if (fe != null)
                {
                    _cachedFlarePrefab = FiFlarePrefab?.GetValue(fe) as GameObject;
                    _cachedBolClip ??= FiFlareSound?.GetValue(fe) as AudioClip;
                    if (FiFlareVol?.GetValue(fe) is float fv) _cachedBolVol = fv;
                }
            }
            if (_cachedChaffPrefab == null)
            {
                ChaffEjector ce = hostAircraft.GetComponentInChildren<ChaffEjector>(true) ?? Resources.FindObjectsOfTypeAll<ChaffEjector>().FirstOrDefault();
                if (ce != null)
                {
                    _cachedChaffPrefab = FiChaffPrefab?.GetValue(ce) as GameObject;
                    _cachedBolClip ??= FiChaffSound?.GetValue(ce) as AudioClip;
                }
            }
        }
    }
}
