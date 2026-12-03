using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace F15PIPeregrineMod
{
    /// <summary>
    /// Audio-only DCS-style "Jester" WSO voice controller for the F-15PI Peregrine,
    /// mirroring the F-4 Phantom mod's architecture (strictly local-player-only, 2D cockpit ICS audio,
    /// priority queue, cooldowns, stitched clock/altitude/threat callouts, and optional subtitles).
    /// </summary>
    public sealed class F15PIJesterVoiceController : MonoBehaviour
    {
        private struct QueuedCallout
        {
            public string[] Tags;
            public WsoMood Mood;
            public WsoPriority Priority;
            public float ExpiresAt;
            public string EventKey;
            public float Cooldown;
        }

        private readonly struct TestCalloutSpec
        {
            public readonly WsoMood Mood;
            public readonly string[] Tags;

            public TestCalloutSpec(WsoMood mood, params string[] tags)
            {
                Mood = mood;
                Tags = tags;
            }
        }

        private static F15PIJesterVoiceController activeLocalController;

        private static readonly TestCalloutSpec[] WsoTestCycle = new[]
        {
            new TestCalloutSpec(WsoMood.Calm,     "flow_startup"),
            new TestCalloutSpec(WsoMood.Calm,     "flow_gear_up"),
            new TestCalloutSpec(WsoMood.Calm,     "flow_scope_hot"),
            new TestCalloutSpec(WsoMood.Calm,     "contact_bandit", "clock_11", "alt_high"),
            new TestCalloutSpec(WsoMood.Calm,     "ack"),
            new TestCalloutSpec(WsoMood.Calm,     "wpn_fox3"),
            new TestCalloutSpec(WsoMood.Calm,     "bda_splash"),
            new TestCalloutSpec(WsoMood.Calm,     "bda_hit"),
            new TestCalloutSpec(WsoMood.Tense,    "spike"),
            new TestCalloutSpec(WsoMood.Tense,    "jeff_jam"),
            new TestCalloutSpec(WsoMood.Tense,    "six_warning"),
            new TestCalloutSpec(WsoMood.Panicked, "missile_launch"),
            new TestCalloutSpec(WsoMood.Panicked, "sam_launch"),
            new TestCalloutSpec(WsoMood.Tense,    "evade_defend"),
            new TestCalloutSpec(WsoMood.Calm,     "threat_clear"),
            new TestCalloutSpec(WsoMood.Panicked, "multi_launch"),
            new TestCalloutSpec(WsoMood.Panicked, "evade_break_left"),
            new TestCalloutSpec(WsoMood.Panicked, "evade_break_right"),
            new TestCalloutSpec(WsoMood.Panicked, "hit_react"),
            new TestCalloutSpec(WsoMood.Panicked, "sys_engine_fire"),
            new TestCalloutSpec(WsoMood.Panicked, "warn_pull_up"),
            new TestCalloutSpec(WsoMood.Panicked, "warn_eject"),
            new TestCalloutSpec(WsoMood.Wounded,  "wounded_pain"),
            new TestCalloutSpec(WsoMood.Calm,     "warn_bingo"),
            new TestCalloutSpec(WsoMood.Calm,     "flow_gear_down"),
            new TestCalloutSpec(WsoMood.Calm,     "flow_touchdown")
        };

        private Aircraft aircraft;
        private F15PIJeffEWController jeffCtrl;
        private MissileWarning missileWarning;
        private WeaponManager weaponManager;
        private AudioSource radioSource;
        private AudioHighPassFilter hpFilter;
        private AudioLowPassFilter lpFilter;
        private AudioDistortionFilter distFilter;
        private AudioClip currentTxClip;

        private readonly List<QueuedCallout> pendingQueue = new List<QueuedCallout>();
        private readonly Dictionary<string, float> eventCooldowns = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<Missile, float> trackedMissiles = new Dictionary<Missile, float>();
        private readonly Dictionary<Missile, float> activePlayerMissiles = new Dictionary<Missile, float>();
        private readonly HashSet<PersistentID> alertedMidDefendMissiles = new HashSet<PersistentID>();
        private readonly HashSet<PersistentID> alertedCountermeasureMissiles = new HashSet<PersistentID>();
        private readonly HashSet<PersistentID> alertedBreakMissiles = new HashSet<PersistentID>();
        private readonly HashSet<PersistentID> announcedTargets = new HashSet<PersistentID>();

        private int[] prevStationAmmo = Array.Empty<int>();
        private bool hadOffensiveOrdnance;
        private bool wasInitializedLocal;
        private bool wasAirborne;
        private bool playedStartup;
        private bool playedGearUp;
        private bool playedGearDown;
        private bool playedScopeHot;
        private bool playedWinchester;
        private bool playedBingo;
        private bool playedRtb;
        private bool hasEjected;
        private bool prevWasStalled;
        private bool prevWounded;
        private bool radarDisabledByEvent;
        private bool prevCanopyLost;
        private bool prevJeffJamming;
        private bool awaitingMissCheck;
        private float spawnTime;
        private float airborneTime;
        private float overGDuration;
        private float lastRadarScanCheck = -100f;
        private float lastMissTriggerEligibleAt = -100f;
        private float lastSpikeTime = -100f;
        private float lastHitTime = -100f;
        private float lastHeavyHitTime = -100f;
        private float lastWeaponFiredTime = -100f;
        private float lastPlayerKillTime = -100f;
        private float lastThreatClearedTime = -100f;
        private float cockpitDamageAccum;
        private float wsoWoundSeverity;
        private int prevKnownMissileCount;
        private int testCycleIndex;

        private WsoPriority currentPlayingPriority;
        private float currentPlayingEndTime = -1f;
        private string currentSubtitle = string.Empty;
        private WsoMood currentSubtitleMood;
        private float subtitleHideTime = -1f;
        private Texture2D subtitleBgTex;
        private GUIStyle subtitleBgStyle;
        private GUIStyle subtitleTextStyle;

        public static void NotifyLocalPlayerKill(PersistentUnit killedUnit)
        {
            if (activeLocalController != null)
                activeLocalController.HandlePlayerKill(killedUnit);
        }

        public static void NotifyLocalTargetLocked(Aircraft ownerAircraft, Unit lockedTarget)
        {
            if (activeLocalController != null && ownerAircraft != null && activeLocalController.aircraft == ownerAircraft)
                activeLocalController.HandlePlayerTargetLocked(lockedTarget);
        }

        public void NotifyDamageHit(UnitPart hitPart, float totalDamage, float fireDamage)
        {
            if (!IsLocalPlayerActive() || Time.time - spawnTime < 2f || totalDamage <= 1.2f)
                return;

            lastHitTime = Time.time;

            string partName = hitPart != null ? (hitPart.name ?? string.Empty) : string.Empty;
            string lowPart = partName.ToLowerInvariant();

            if (lowPart.Contains("cockpit") || lowPart.Contains("canopy") || lowPart.Contains("nose") || lowPart.Contains("fuselage"))
            {
                cockpitDamageAccum = Mathf.Clamp01(cockpitDamageAccum + totalDamage / 180f);
                if (totalDamage >= 14f)
                    wsoWoundSeverity = Mathf.Clamp01(wsoWoundSeverity + totalDamage / 95f);
            }

            if (fireDamage >= 1.2f ||
                ((lowPart.Contains("engine") || lowPart.Contains("turbojet") || lowPart.Contains("nozzle")) &&
                 (fireDamage > 0.35f || totalDamage > 22f)))
            {
                lastHeavyHitTime = Time.time;
                Enqueue("sys_engine_fire", WsoPriority.High, 16f, "sys_engine_fire", 1.8f);
                return;
            }

            if (totalDamage >= 18f)
                lastHeavyHitTime = Time.time;

            if (totalDamage >= 5f)
                Enqueue("hit_react", WsoPriority.High, 5.5f, "hit_react", 1.6f);
        }

        private void Awake()
        {
            aircraft = GetComponent<Aircraft>();
            jeffCtrl = GetComponent<F15PIJeffEWController>();
        }

        private void Start()
        {
            if (aircraft == null) aircraft = GetComponent<Aircraft>();
            if (jeffCtrl == null) jeffCtrl = GetComponent<F15PIJeffEWController>();
            spawnTime = Time.time;
            TryInitializeLocalAudio();
        }

        private void OnDestroy()
        {
            if (activeLocalController == this)
                activeLocalController = null;

            UnhookAircraftEvents();
            if (currentTxClip != null)
            {
                Destroy(currentTxClip);
                currentTxClip = null;
            }
            if (subtitleBgTex != null)
            {
                Destroy(subtitleBgTex);
                subtitleBgTex = null;
            }
        }

        private bool IsLocalPlayerActive()
        {
            if (aircraft == null || aircraft.disabled || hasEjected)
                return false;
            if (!PeregrineRegistry.IsPeregrine(aircraft.definition))
                return false;
            if (Plugin.EnableWsoVoice != null && !Plugin.EnableWsoVoice.Value)
                return false;
            if (GameManager.gameState == GameState.Encyclopedia || GameManager.gameState == GameState.Editor)
                return false;
            if (GameManager.GetLocalAircraft(out Aircraft localAircraft))
                return localAircraft == aircraft;
            if (SceneSingleton<CombatHUD>.i != null)
                return SceneSingleton<CombatHUD>.i.aircraft == aircraft;
            return false;
        }

        private void TryInitializeLocalAudio()
        {
            if (wasInitializedLocal || !IsLocalPlayerActive())
                return;

            wasInitializedLocal = true;
            activeLocalController = this;
            F15PIWsoVoiceLibrary.EnsureLoaded();

            var radioObj = new GameObject("F15PI_WSO_Radio");
            radioObj.transform.SetParent(transform, worldPositionStays: false);
            radioSource = radioObj.AddComponent<AudioSource>();
            radioSource.spatialBlend = 0f;
            radioSource.playOnAwake = false;
            radioSource.loop = false;
            radioSource.priority = 32;
            try
            {
                if (SoundManager.i != null && SoundManager.i.InterfaceMixer != null)
                    radioSource.outputAudioMixerGroup = SoundManager.i.InterfaceMixer;
            }
            catch { }

            hpFilter = radioObj.AddComponent<AudioHighPassFilter>();
            hpFilter.cutoffFrequency = 300f;
            hpFilter.highpassResonanceQ = 0.85f;

            lpFilter = radioObj.AddComponent<AudioLowPassFilter>();
            lpFilter.cutoffFrequency = 3400f;
            lpFilter.lowpassResonanceQ = 0.85f;

            distFilter = radioObj.AddComponent<AudioDistortionFilter>();
            distFilter.distortionLevel = 0.06f;

            SyncAudioSettings();
            HookAircraftEvents();
            SnapshotWeaponStations();
        }

        private void HookAircraftEvents()
        {
            if (aircraft == null) return;
            aircraft.onRadarWarning += HandleRadarWarning;
            aircraft.onSetGear += HandleSetGear;
            aircraft.OnTouchdown += HandleTouchdown;
            aircraft.onEject += HandleEjected;
            aircraft.OnRearmUnit += HandleRearmed;
            aircraft.onRegisterMissile += HandlePlayerMissileRegistered;
            aircraft.onDeregisterMissile += HandlePlayerMissileDeregistered;

            missileWarning = aircraft.GetMissileWarningSystem() ?? aircraft.GetComponent<MissileWarning>();
            if (missileWarning != null)
            {
                missileWarning.onMissileWarning += HandleOnMissileWarning;
                missileWarning.offMissileWarning += HandleOffMissileWarning;
            }
            if (aircraft.radar != null)
            {
                aircraft.radar.onDetectTarget += HandleRadarDetectTarget;
                aircraft.radar.onDisabled += HandleRadarDisabled;
            }
            weaponManager = aircraft.weaponManager;
            if (weaponManager != null)
                weaponManager.OnWeaponsLoaded += SnapshotWeaponStations;
        }

        private void UnhookAircraftEvents()
        {
            if (aircraft != null)
            {
                aircraft.onRadarWarning -= HandleRadarWarning;
                aircraft.onSetGear -= HandleSetGear;
                aircraft.OnTouchdown -= HandleTouchdown;
                aircraft.onEject -= HandleEjected;
                aircraft.OnRearmUnit -= HandleRearmed;
                aircraft.onRegisterMissile -= HandlePlayerMissileRegistered;
                aircraft.onDeregisterMissile -= HandlePlayerMissileDeregistered;
            }
            if (missileWarning != null)
            {
                missileWarning.onMissileWarning -= HandleOnMissileWarning;
                missileWarning.offMissileWarning -= HandleOffMissileWarning;
            }
            if (aircraft != null && aircraft.radar != null)
            {
                aircraft.radar.onDetectTarget -= HandleRadarDetectTarget;
                aircraft.radar.onDisabled -= HandleRadarDisabled;
            }
            if (weaponManager != null)
                weaponManager.OnWeaponsLoaded -= SnapshotWeaponStations;
        }

        private void Update()
        {
            if (!wasInitializedLocal)
            {
                TryInitializeLocalAudio();
                if (!wasInitializedLocal)
                    return;
            }

            if (!IsLocalPlayerActive())
            {
                if (radioSource != null && radioSource.isPlaying)
                    radioSource.Stop();
                return;
            }

            activeLocalController = this;
            if (GameplayUI.GameIsPaused)
                return;

            SyncAudioSettings();
            HandleDebugHotkeys();

            float dt = Time.deltaTime;
            float elapsed = Time.time - spawnTime;
            if (aircraft.radarAlt > 8f && aircraft.speed > 45f)
            {
                wasAirborne = true;
                airborneTime += dt;
            }

            if (elapsed > 2.2f)
            {
                UpdateSortieFlow(elapsed);
                UpdateWeaponUsage();
                UpdateMissTracking();
                UpdateThreatTracking();
                UpdateTargetAwareness();
                UpdateJeffAwareness();
                UpdateFlightAndDamageStates(dt);
            }

            PumpQueue();
        }

        private void HandleDebugHotkeys()
        {
            if (Plugin.WsoReloadKey != null && Plugin.WsoReloadKey.Value != KeyCode.None && Input.GetKeyDown(Plugin.WsoReloadKey.Value))
            {
                F15PIWsoVoiceLibrary.Reload();
                ShowTransientCaption("Reloaded Jester WSO clips: " + F15PIWsoVoiceLibrary.GetMoodSummary(), ComputeCurrentMood(), 3.5f);
            }

            if (Plugin.WsoTestKey != null && Plugin.WsoTestKey.Value != KeyCode.None && Input.GetKeyDown(Plugin.WsoTestKey.Value))
            {
                if (!F15PIWsoVoiceLibrary.HasAnyClips)
                {
                    ShowTransientCaption("No Jester WSO voice clips loaded (check F15PI_WSO_Voices)", WsoMood.Calm, 3f);
                    return;
                }
                TestCalloutSpec spec = WsoTestCycle[testCycleIndex % WsoTestCycle.Length];
                testCycleIndex++;
                PlayNow(spec.Tags, spec.Mood, WsoPriority.Normal, "test_cycle", 0f);
            }
        }

        private void SyncAudioSettings()
        {
            if (radioSource == null) return;
            radioSource.volume = Plugin.WsoVoiceVolume != null ? Mathf.Clamp(Plugin.WsoVoiceVolume.Value, 0f, 1.5f) : 0.95f;
            bool filterOn = Plugin.WsoRadioFilter == null || Plugin.WsoRadioFilter.Value;
            if (hpFilter != null) hpFilter.enabled = filterOn;
            if (lpFilter != null) lpFilter.enabled = filterOn;
            if (distFilter != null) distFilter.enabled = filterOn;
        }

        private void UpdateSortieFlow(float elapsed)
        {
            if (!playedStartup && elapsed >= 2.4f)
            {
                playedStartup = true;
                Enqueue("flow_startup", WsoPriority.Ambient, 30f, "flow_startup", 6f);
            }
            if (!playedGearUp && elapsed >= 4f && aircraft.radarAlt > 12f &&
                (aircraft.gearState == LandingGear.GearState.Retracting || aircraft.gearState == LandingGear.GearState.LockedRetracted))
            {
                playedGearUp = true;
                Enqueue("flow_gear_up", WsoPriority.Ambient, 20f, "flow_gear_up", 6f);
            }
            if (!playedScopeHot && (playedGearUp || elapsed >= 8f) && aircraft.radar != null && aircraft.radar.activated && !radarDisabledByEvent)
            {
                playedScopeHot = true;
                Enqueue("flow_scope_hot", WsoPriority.Ambient, 20f, "flow_scope_hot", 8f);
            }
        }

        private void UpdateJeffAwareness()
        {
            if (jeffCtrl == null)
                jeffCtrl = GetComponent<F15PIJeffEWController>();

            bool isJamming = jeffCtrl != null && jeffCtrl.HasPodEquipped && jeffCtrl.IsSystemOnline && jeffCtrl.IsActivelyJamming;
            if (isJamming && !prevJeffJamming && trackedMissiles.Count > 0)
            {
                Enqueue("jeff_jam", WsoPriority.High, 18f, "jeff_jam", 3.5f);
            }
            prevJeffJamming = isJamming;
        }

        private void UpdateWeaponUsage()
        {
            List<WeaponStation> stations = aircraft.weaponStations;
            if (stations == null) return;
            if (prevStationAmmo.Length != stations.Count)
            {
                SnapshotWeaponStations();
                return;
            }

            bool anyRemaining = false;
            for (int i = 0; i < stations.Count; i++)
            {
                WeaponStation st = stations[i];
                if (st == null) continue;
                WeaponInfo info = st.WeaponInfo;
                int ammo = st.Ammo;
                int prev = prevStationAmmo[i];

                if (info != null && !info.gun && !info.cargo && !info.troops && !info.sling && !info.jammer)
                {
                    if (st.FullAmmo > 0) hadOffensiveOrdnance = true;
                    if (ammo > 0) anyRemaining = true;
                }

                if (ammo < prev)
                {
                    prevStationAmmo[i] = ammo;
                    string tag = ClassifyWeaponTag(info);
                    if (!string.IsNullOrEmpty(tag))
                    {
                        float cd = tag == "wpn_guns" ? 8f : 3f;
                        Enqueue(tag, WsoPriority.Normal, cd, tag, 3f);
                    }
                    lastWeaponFiredTime = Time.time;
                }
                else if (ammo > prev)
                {
                    prevStationAmmo[i] = ammo;
                }
            }

            if (!playedWinchester && hadOffensiveOrdnance && !anyRemaining && Time.time - spawnTime > 6f)
            {
                playedWinchester = true;
                Enqueue("bda_winchester", WsoPriority.Normal, 30f, "bda_winchester", 6f);
            }
        }

        private void SnapshotWeaponStations()
        {
            List<WeaponStation> stations = aircraft?.weaponStations;
            if (stations == null)
            {
                prevStationAmmo = Array.Empty<int>();
                return;
            }
            prevStationAmmo = new int[stations.Count];
            for (int i = 0; i < stations.Count; i++)
                prevStationAmmo[i] = stations[i] != null ? stations[i].Ammo : 0;
        }

        private static string ClassifyWeaponTag(WeaponInfo info)
        {
            if (info == null) return null;
            if (info.gun) return "wpn_guns";
            if (info.bomb || info.glideBomb || info.nuclear) return "wpn_pickle";
            if (!info.missile) return null;

            string text = ((info.weaponName ?? "") + " " + (info.shortName ?? "") + " " + (info.name ?? "")).ToLowerInvariant();
            if (text.Contains("arad") || text.Contains("shrike") || text.Contains("harm") || text.Contains("anti-rad") || text.Contains("arm"))
                return "wpn_magnum";
            if (text.Contains("mmr") || text.Contains("irm") || text.Contains("sidewinder") || text.Contains("aim-9") || text.Contains("aam-1"))
                return "wpn_fox2";
            if (text.Contains("scimitar") || text.Contains("scythe") || text.Contains("amraam") || text.Contains("aim-120") ||
                text.Contains("aam-4") || text.Contains("aam-36") || text.Contains("meteor") || info.overHorizon)
                return "wpn_fox3";
            if (text.Contains("sparrow") || text.Contains("aim-7") || text.Contains("aam-2") || text.Contains("aam"))
                return "wpn_fox1";
            if (text.Contains("agm") || text.Contains("ashm") || text.Contains("tusko") || text.Contains("maverick") || text.Contains("lynx") || text.Contains("pab"))
                return "wpn_rifle";
            return null;
        }

        private void UpdateMissTracking()
        {
            if (awaitingMissCheck && activePlayerMissiles.Count <= 0 && Time.time >= lastMissTriggerEligibleAt)
            {
                awaitingMissCheck = false;
                if (Time.time - lastPlayerKillTime > 2.5f && (missileWarning == null || missileWarning.knownMissiles.Count == 0))
                    Enqueue("bda_miss", WsoPriority.Normal, 24f, "bda_miss", 4.5f);
            }
        }

        private void UpdateThreatTracking()
        {
            if (missileWarning == null)
                missileWarning = aircraft.GetMissileWarningSystem() ?? aircraft.GetComponent<MissileWarning>();
            if (missileWarning == null)
                return;

            List<Missile> knownMissiles = missileWarning.knownMissiles;
            int count = knownMissiles?.Count ?? 0;
            if (count >= 2 && prevKnownMissileCount < 2)
                Enqueue("multi_launch", WsoPriority.Critical, 7f, "multi_launch", 2.5f);
            prevKnownMissileCount = count;

            if (knownMissiles != null)
            {
                for (int i = 0; i < knownMissiles.Count; i++)
                {
                    Missile ms = knownMissiles[i];
                    if (ms == null || ms.disabled) continue;

                    if (!trackedMissiles.ContainsKey(ms))
                    {
                        trackedMissiles[ms] = Time.time;
                        CallMissileLaunch(ms);
                        continue;
                    }

                    float dist = Vector3.Distance(ms.transform.position, aircraft.transform.position);
                    float age = Time.time - trackedMissiles[ms];
                    if (dist < 4400f && dist > 2400f && age > 2.2f && alertedMidDefendMissiles.Add(ms.persistentID))
                        Enqueue("evade_defend", WsoPriority.High, 10f, "evade_defend", 2.5f);

                    if (dist < 2400f && alertedCountermeasureMissiles.Add(ms.persistentID) && !TryEnqueueCountermeasure(ms) &&
                        dist < 2100f && alertedBreakMissiles.Add(ms.persistentID))
                    {
                        EnqueueBreakEvade(ms);
                    }

                    if (dist < 1450f && alertedBreakMissiles.Add(ms.persistentID))
                        EnqueueBreakEvade(ms);
                }
            }

            if (trackedMissiles.Count <= 0)
                return;

            var toRemove = new List<Missile>();
            foreach (var kvp in trackedMissiles)
            {
                if (kvp.Key == null || kvp.Key.disabled || (knownMissiles != null && !knownMissiles.Contains(kvp.Key)))
                    toRemove.Add(kvp.Key);
            }
            foreach (Missile ms in toRemove)
            {
                trackedMissiles.Remove(ms);
                if (ms != null)
                {
                    alertedMidDefendMissiles.Remove(ms.persistentID);
                    alertedCountermeasureMissiles.Remove(ms.persistentID);
                    alertedBreakMissiles.Remove(ms.persistentID);
                }
            }

            if (trackedMissiles.Count == 0 && Time.time - lastHitTime > 3.5f && Time.time - lastThreatClearedTime > 8f)
            {
                lastThreatClearedTime = Time.time;
                Enqueue("threat_clear", WsoPriority.Normal, 8f, "threat_clear", 4f);
            }
        }

        private void CallMissileLaunch(Missile ms)
        {
            bool isSam = true;
            if (UnitRegistry.TryGetUnit(ms.ownerID, out Unit owner) && owner is Aircraft)
                isSam = false;

            string baseTag = isSam ? "sam_launch" : "missile_launch";
            EnqueueCallout(new[] { baseTag }, ComputeCurrentMood(), WsoPriority.Critical, "msl_" + ms.persistentID.Id, 4f, 3f);
        }

        private bool TryEnqueueCountermeasure(Missile ms)
        {
            if (IsEventOnCooldown("evade_cm"))
                return false;

            if (ms.seekerMode == Missile.SeekerMode.passive && F15PIWsoVoiceLibrary.HasTagInAnyMood("evade_flare"))
            {
                Enqueue("evade_flare", WsoPriority.Critical, 8f, "evade_cm", 2.5f);
                return true;
            }
            if ((ms.seekerMode == Missile.SeekerMode.activeLock || ms.seekerMode == Missile.SeekerMode.activeSearch) &&
                F15PIWsoVoiceLibrary.HasTagInAnyMood("evade_chaff"))
            {
                Enqueue("evade_chaff", WsoPriority.Critical, 8f, "evade_cm", 2.5f);
                return true;
            }
            return false;
        }

        private void EnqueueBreakEvade(Missile ms)
        {
            string tag = aircraft.transform.InverseTransformPoint(ms.transform.position).x >= 0f ? "evade_break_right" : "evade_break_left";
            Enqueue(tag, WsoPriority.Critical, 6.5f, "evade_break", 2.5f);
        }

        private void UpdateTargetAwareness()
        {
            if (Time.time - lastRadarScanCheck < 1.5f)
                return;
            lastRadarScanCheck = Time.time;

            if (aircraft.weaponManager != null)
            {
                List<Unit> targets = aircraft.weaponManager.GetTargetList();
                if (targets != null)
                {
                    for (int i = 0; i < targets.Count; i++)
                    {
                        Unit target = targets[i];
                        if (target != null && !target.disabled && announcedTargets.Add(target.persistentID))
                            AnnounceContact(target, allowSixWarning: true);
                    }
                }
            }

            if (aircraft.NetworkHQ == null)
                return;

            foreach (var kvp in aircraft.NetworkHQ.trackingDatabase)
            {
                if (announcedTargets.Contains(kvp.Key))
                    continue;

                TrackingInfo info = kvp.Value;
                if (info != null && info.TryGetUnit(out Unit unit) && unit != null && !unit.disabled &&
                    unit.NetworkHQ != null && unit.NetworkHQ != aircraft.NetworkHQ)
                {
                    float dist = Vector3.Distance(unit.transform.position, aircraft.transform.position);
                    if (unit is Aircraft && dist < 11000f)
                    {
                        announcedTargets.Add(kvp.Key);
                        AnnounceContact(unit, allowSixWarning: true);
                        break;
                    }
                    if (!(unit is Aircraft) && dist < 8500f && IsAirDefenseUnit(unit))
                    {
                        announcedTargets.Add(kvp.Key);
                        AnnounceContact(unit, allowSixWarning: false);
                        break;
                    }
                }
            }
        }

        private void AnnounceContact(Unit enemy, bool allowSixWarning)
        {
            if (enemy == null || enemy.disabled)
                return;

            float dist = Vector3.Distance(enemy.transform.position, aircraft.transform.position);
            if (enemy is Aircraft)
            {
                string clockTag = ComputeClockTag(enemy.transform.position);
                if (allowSixWarning && dist < 4200f && (clockTag == "clock_05" || clockTag == "clock_06" || clockTag == "clock_07"))
                {
                    EnqueueCallout(new[] { "six_warning", clockTag }, ComputeCurrentMood(), WsoPriority.High, "six_warn", 10f, 3f);
                    return;
                }

                string altTag = ComputeAltitudeOrProximityTag(enemy.transform.position, 3000f);
                EnqueueCallout(new[] { "contact_bandit", clockTag, altTag }, ComputeCurrentMood(), WsoPriority.Normal, "contact_air", 12f, 4f);
            }
            else if (IsAirDefenseUnit(enemy))
            {
                string clockTag = ComputeClockTag(enemy.transform.position);
                EnqueueCallout(new[] { "contact_sam", clockTag }, ComputeCurrentMood(), WsoPriority.Normal, "contact_sam", 16f, 4f);
            }
        }

        private static bool IsAirDefenseUnit(Unit u)
        {
            if (u == null) return false;
            if (u.radar != null) return true;
            string name = (u.unitName ?? u.definition?.unitName ?? u.definition?.jsonKey ?? string.Empty).ToLowerInvariant();
            return name.Contains("sam") || name.Contains("aaa") || name.Contains("spaa") ||
                   name.Contains("boltstrike") || name.Contains("stratolance") || name.Contains("anvil") ||
                   name.Contains("radar");
        }

        private void UpdateFlightAndDamageStates(float dt)
        {
            if (!playedBingo && wasAirborne && aircraft.fuelLevel > 0.01f && aircraft.fuelLevel < 0.22f)
            {
                playedBingo = true;
                Enqueue("warn_bingo", WsoPriority.High, 60f, "warn_bingo", 6f);
            }

            if (!playedRtb && wasAirborne && (playedBingo || playedWinchester) && aircraft.speed > 60f && aircraft.NetworkHQ != null)
            {
                Airbase airbase = aircraft.NetworkHQ.GetNearestAirbase(aircraft.transform.position);
                if (airbase != null &&
                    Vector3.Distance(airbase.transform.position, aircraft.transform.position) < 9000f &&
                    Vector3.Dot(aircraft.transform.forward, (airbase.transform.position - aircraft.transform.position).normalized) > 0.65f)
                {
                    playedRtb = true;
                    Enqueue("flow_rtb", WsoPriority.Ambient, 45f, "flow_rtb", 6f);
                }
            }

            bool lowEnergyStall = wasAirborne && aircraft.radarAlt > 120f && aircraft.speed < 62f && aircraft.speed > 15f;
            if (lowEnergyStall && !prevWasStalled)
                Enqueue("sys_comp_stall", WsoPriority.High, 15f, "sys_comp_stall", 3f);
            prevWasStalled = lowEnergyStall;

            bool isWounded = wsoWoundSeverity >= 0.45f || cockpitDamageAccum >= 0.68f;
            if (isWounded && !prevWounded)
                Enqueue("wounded_pain", WsoPriority.Critical, 18f, "wounded_pain", 3.5f);
            else if (isWounded && (missileWarning == null || missileWarning.knownMissiles.Count == 0) && F15PIWsoVoiceLibrary.HasTagInAnyMood("wounded_breathe"))
                Enqueue("wounded_breathe", WsoPriority.Ambient, 22f, "wounded_breathe", 3f);
            prevWounded = isWounded;

            bool canopyGone = cockpitDamageAccum >= 0.55f;
            if (canopyGone && !prevCanopyLost)
                Enqueue("sys_canopy_gone", WsoPriority.High, 30f, "sys_canopy_gone", 6f);
            prevCanopyLost = canopyGone;

            if (aircraft.gForce > 7.8f)
            {
                overGDuration += dt;
                if (overGDuration > 0.9f)
                    Enqueue("warn_over_g", WsoPriority.High, 16f, "warn_over_g", 2.5f);
            }
            else
            {
                overGDuration = 0f;
            }

            float descentRate = aircraft.rb != null ? -aircraft.rb.velocity.y : 0f;
            bool gearDown = aircraft.gearState == LandingGear.GearState.LockedExtended || aircraft.gearState == LandingGear.GearState.Extending;
            if (wasAirborne && !gearDown && aircraft.radarAlt > 5f && aircraft.radarAlt < 90f && descentRate > 28f && aircraft.speed > 75f)
                Enqueue("warn_pull_up", WsoPriority.Critical, 8f, "warn_pull_up", 2f);

            float detachedRatio = aircraft.partDamageTracker != null ? aircraft.partDamageTracker.GetDetachedRatio() : 0f;
            if (wasAirborne && (detachedRatio > 0.42f || (isWounded && detachedRatio > 0.28f)))
                Enqueue("warn_eject", WsoPriority.Critical, 18f, "warn_eject", 3f);
        }

        private void HandleRadarWarning(Aircraft.OnRadarWarning source)
        {
            if (!IsLocalPlayerActive() || source.emitter == null || (aircraft.NetworkHQ != null && source.emitter.NetworkHQ == aircraft.NetworkHQ))
                return;

            lastSpikeTime = Time.time;
            if (Time.time - spawnTime < 3f)
                return;

            if (source.isTarget)
                EnqueueCallout(new[] { "spike" }, ComputeCurrentMood(), WsoPriority.High, "spike_lock", 11f, 3f);
            else if (ComputeCurrentMood() <= WsoMood.Tense)
                EnqueueCallout(new[] { "spike" }, ComputeCurrentMood(), WsoPriority.Normal, "spike_search", 26f, 3.5f);
        }

        private void HandleOnMissileWarning(MissileWarning.OnMissileWarning e)
        {
            if (IsLocalPlayerActive() && e.missile != null && !trackedMissiles.ContainsKey(e.missile))
            {
                trackedMissiles[e.missile] = Time.time;
                CallMissileLaunch(e.missile);
            }
        }

        private void HandleOffMissileWarning(MissileWarning.OffMissileWarning e)
        {
            if (e.missile != null)
            {
                trackedMissiles.Remove(e.missile);
                alertedMidDefendMissiles.Remove(e.missile.persistentID);
                alertedCountermeasureMissiles.Remove(e.missile.persistentID);
                alertedBreakMissiles.Remove(e.missile.persistentID);
            }
        }

        private void HandleRadarDetectTarget(Unit target)
        {
            if (IsLocalPlayerActive() && target != null && !target.disabled &&
                (aircraft.NetworkHQ == null || target.NetworkHQ != aircraft.NetworkHQ) &&
                Vector3.Distance(target.transform.position, aircraft.transform.position) <= 18000f &&
                announcedTargets.Add(target.persistentID))
            {
                AnnounceContact(target, allowSixWarning: true);
            }
        }

        private void HandleRadarDisabled(TargetDetector _)
        {
            radarDisabledByEvent = true;
            if (IsLocalPlayerActive())
                Enqueue("sys_avionics_out", WsoPriority.High, 20f, "sys_avionics_out", 4f);
        }

        private void HandleSetGear(Aircraft.OnSetGear e)
        {
            if (!IsLocalPlayerActive())
                return;

            if (!playedGearUp && airborneTime > 0.5f &&
                (e.gearState == LandingGear.GearState.Retracting || e.gearState == LandingGear.GearState.LockedRetracted))
            {
                playedGearUp = true;
                playedGearDown = false;
                Enqueue("flow_gear_up", WsoPriority.Ambient, 20f, "flow_gear_up", 5f);
            }
            else if (!playedGearDown && wasAirborne && airborneTime > 10f &&
                (e.gearState == LandingGear.GearState.Extending || e.gearState == LandingGear.GearState.LockedExtended))
            {
                playedGearDown = true;
                playedGearUp = false;
                Enqueue("flow_gear_down", WsoPriority.Ambient, 20f, "flow_gear_down", 5f);
            }
        }

        private void HandlePlayerTargetLocked(Unit lockedTarget)
        {
            if (!IsLocalPlayerActive() || lockedTarget == null || lockedTarget.disabled || Time.time - spawnTime < 3f)
                return;
            if (aircraft.NetworkHQ != null && lockedTarget.NetworkHQ == aircraft.NetworkHQ)
                return;

            announcedTargets.Add(lockedTarget.persistentID);
            Enqueue("ack", WsoPriority.Normal, 9f, "target_locked", 3.5f);
        }

        private void HandleTouchdown()
        {
            if (IsLocalPlayerActive() && wasAirborne && airborneTime >= 15f)
                Enqueue("flow_touchdown", WsoPriority.Normal, 30f, "flow_touchdown", 8f);
        }

        private void HandleEjected()
        {
            hasEjected = true;
            pendingQueue.Clear();
            if (radioSource != null && radioSource.isPlaying)
                radioSource.Stop();
        }

        private void HandleRearmed()
        {
            SnapshotWeaponStations();
            playedWinchester = false;
            playedBingo = false;
            playedRtb = false;
            prevWounded = false;
            radarDisabledByEvent = false;
            prevCanopyLost = false;
            cockpitDamageAccum = 0f;
            wsoWoundSeverity = 0f;
            Enqueue("ack", WsoPriority.Ambient, 8f, "rearm_ack", 4f);
        }

        private void HandlePlayerMissileRegistered(Missile m)
        {
            if (m != null)
            {
                activePlayerMissiles[m] = Time.time;
                awaitingMissCheck = true;
            }
        }

        private void HandlePlayerMissileDeregistered(Missile m)
        {
            if (m != null && activePlayerMissiles.Remove(m) && activePlayerMissiles.Count == 0)
                lastMissTriggerEligibleAt = Time.time + 0.65f;
        }

        private void HandlePlayerKill(PersistentUnit killedUnit)
        {
            if (IsLocalPlayerActive() && killedUnit != null)
            {
                lastPlayerKillTime = Time.time;
                awaitingMissCheck = false;
                string tag = (killedUnit.unit is Aircraft || killedUnit.definition is AircraftDefinition) ? "bda_splash" : "bda_hit";
                Enqueue(tag, WsoPriority.Normal, 6f, "bda_kill", 5f);
            }
        }

        private WsoMood ComputeCurrentMood()
        {
            if (wsoWoundSeverity >= 0.45f || cockpitDamageAccum >= 0.68f)
                return WsoMood.Wounded;

            int activeThreats = 0;
            float nearestDist = float.MaxValue;
            Vector3 pos = aircraft.transform.position;

            foreach (var kvp in trackedMissiles)
            {
                Missile m = kvp.Key;
                if (m == null || m.disabled) continue;
                activeThreats++;
                float d = Vector3.Distance(m.transform.position, pos);
                if (d < nearestDist) nearestDist = d;
            }

            List<Missile> known = missileWarning != null ? missileWarning.knownMissiles : null;
            if (known != null)
            {
                for (int i = 0; i < known.Count; i++)
                {
                    Missile m = known[i];
                    if (m == null || m.disabled || trackedMissiles.ContainsKey(m)) continue;
                    activeThreats++;
                    float d = Vector3.Distance(m.transform.position, pos);
                    if (d < nearestDist) nearestDist = d;
                }
            }

            float detachedRatio = aircraft.partDamageTracker != null ? aircraft.partDamageTracker.GetDetachedRatio() : 0f;
            if (activeThreats >= 2 || (activeThreats == 1 && nearestDist <= 5500f) ||
                aircraft.gForce > 7.8f || detachedRatio > 0.25f || Time.time - lastHeavyHitTime < 8f)
                return WsoMood.Panicked;

            if (activeThreats == 1 || Time.time - lastSpikeTime < 8f || Time.time - lastHitTime < 15f ||
                Time.time - lastHeavyHitTime < 22f || Time.time - lastWeaponFiredTime < 6f)
                return WsoMood.Tense;

            return WsoMood.Calm;
        }

        private bool IsEventOnCooldown(string eventKey)
        {
            return !string.IsNullOrEmpty(eventKey) && eventCooldowns.TryGetValue(eventKey, out float until) && Time.time < until;
        }

        private string ComputeClockTag(Vector3 targetWorldPos)
        {
            Vector3 delta = targetWorldPos - aircraft.transform.position;
            Vector3 fwd = Vector3.ProjectOnPlane(aircraft.transform.forward, Vector3.up);
            if (fwd.sqrMagnitude < 0.01f) fwd = aircraft.transform.forward;
            fwd.Normalize();

            Vector3 dir = Vector3.ProjectOnPlane(delta, Vector3.up);
            if (dir.sqrMagnitude < 0.01f)
                return "clock_12";

            int clock = Mathf.RoundToInt((Vector3.SignedAngle(fwd, dir, Vector3.up) + 360f) % 360f / 30f);
            if (clock <= 0 || clock > 12) clock = 12;
            return $"clock_{clock:00}";
        }

        private string ComputeAltitudeOrProximityTag(Vector3 targetWorldPos, float closeRangeMeters)
        {
            if (Vector3.Distance(targetWorldPos, aircraft.transform.position) < closeRangeMeters)
                return "alt_close";
            float dy = targetWorldPos.y - aircraft.transform.position.y;
            if (dy > 280f) return "alt_high";
            if (dy < -280f) return "alt_low";
            return "alt_level";
        }

        private void Enqueue(string tag, WsoPriority priority, float cooldown, string eventKey, float ttl)
        {
            EnqueueCallout(new[] { tag }, ComputeCurrentMood(), priority, eventKey, cooldown, ttl);
        }

        private void EnqueueCallout(string[] tags, WsoMood mood, WsoPriority priority, string eventKey, float cooldown, float ttl)
        {
            if (tags == null || tags.Length == 0) return;

            float now = Time.time;
            if ((cooldown > 0f && IsEventOnCooldown(eventKey)) || !F15PIWsoVoiceLibrary.HasAnyClips)
                return;

            bool isPlaying = radioSource != null && radioSource.isPlaying && now < currentPlayingEndTime;
            if (isPlaying && priority > currentPlayingPriority)
            {
                PlayNow(tags, mood, priority, eventKey, cooldown);
                return;
            }

            if (isPlaying || pendingQueue.Count > 0)
            {
                for (int i = 0; i < pendingQueue.Count; i++)
                {
                    if (string.Equals(pendingQueue[i].EventKey, eventKey, StringComparison.OrdinalIgnoreCase))
                        return;
                }

                if (pendingQueue.Count >= 2)
                {
                    int lowestIdx = 0;
                    for (int j = 1; j < pendingQueue.Count; j++)
                    {
                        if (pendingQueue[j].Priority < pendingQueue[lowestIdx].Priority)
                            lowestIdx = j;
                    }
                    if (priority <= pendingQueue[lowestIdx].Priority)
                        return;
                    pendingQueue.RemoveAt(lowestIdx);
                }

                pendingQueue.Add(new QueuedCallout
                {
                    Tags = tags,
                    Mood = mood,
                    Priority = priority,
                    ExpiresAt = now + ttl,
                    EventKey = eventKey,
                    Cooldown = cooldown
                });
            }
            else
            {
                PlayNow(tags, mood, priority, eventKey, cooldown);
            }
        }

        private void PumpQueue()
        {
            if (pendingQueue.Count == 0) return;

            float now = Time.time;
            if (radioSource != null && radioSource.isPlaying && now < currentPlayingEndTime)
                return;

            pendingQueue.RemoveAll(q => now > q.ExpiresAt);
            if (pendingQueue.Count == 0) return;

            int bestIdx = 0;
            for (int i = 1; i < pendingQueue.Count; i++)
            {
                if (pendingQueue[i].Priority > pendingQueue[bestIdx].Priority)
                    bestIdx = i;
            }

            QueuedCallout next = pendingQueue[bestIdx];
            pendingQueue.RemoveAt(bestIdx);
            PlayNow(next.Tags, next.Mood, next.Priority, next.EventKey, next.Cooldown);
        }

        private void PlayNow(string[] tags, WsoMood mood, WsoPriority priority, string eventKey, float cooldown)
        {
            if (radioSource == null) return;

            bool withRadioClicks = Plugin.WsoRadioFilter == null || Plugin.WsoRadioFilter.Value;
            if (!F15PIWsoVoiceLibrary.TryBuildTransmission(mood, tags, withRadioClicks, out AudioClip clip, out string subtitle, out WsoMood effectiveMood))
                return;

            radioSource.Stop();
            if (currentTxClip != null)
            {
                Destroy(currentTxClip);
                currentTxClip = null;
            }

            currentTxClip = clip;
            currentPlayingPriority = priority;
            currentPlayingEndTime = Time.time + clip.length + 0.06f;
            if (cooldown > 0f)
                eventCooldowns[eventKey] = Time.time + cooldown;

            radioSource.PlayOneShot(clip, 1f);
            ShowTransientCaption(subtitle, effectiveMood, clip.length + 1.35f);
        }

        private void ShowTransientCaption(string text, WsoMood mood, float duration)
        {
            currentSubtitle = text;
            currentSubtitleMood = mood;
            subtitleHideTime = Time.time + duration;
        }

        private void OnGUI()
        {
            if ((Plugin.WsoSubtitles != null && !Plugin.WsoSubtitles.Value) ||
                !IsLocalPlayerActive() || GameplayUI.GameIsPaused ||
                string.IsNullOrEmpty(currentSubtitle) || Time.time > subtitleHideTime)
                return;

            if (subtitleBgStyle == null)
            {
                if (subtitleBgTex == null)
                {
                    subtitleBgTex = new Texture2D(1, 1);
                    subtitleBgTex.SetPixel(0, 0, new Color(0.05f, 0.08f, 0.06f, 0.72f));
                    subtitleBgTex.Apply();
                }
                subtitleBgStyle = new GUIStyle(GUI.skin.box)
                {
                    padding = new RectOffset(14, 14, 6, 6),
                    alignment = TextAnchor.MiddleCenter
                };
                subtitleBgStyle.normal.background = subtitleBgTex;
                subtitleTextStyle = new GUIStyle(GUI.skin.label)
                {
                    fontSize = 15,
                    fontStyle = FontStyle.Bold,
                    alignment = TextAnchor.MiddleCenter,
                    richText = true
                };
            }

            string colorHex = currentSubtitleMood switch
            {
                WsoMood.Wounded  => "#FF5A5A",
                WsoMood.Panicked => "#FFA53B",
                WsoMood.Tense    => "#FFE066",
                _                => "#7CFFA8"
            };

            GUIContent content = new GUIContent($"<color={colorHex}>[WSO • {currentSubtitleMood.ToString().ToUpperInvariant()}]</color> <color=#F2F5F2>{currentSubtitle}</color>");
            Vector2 size = subtitleTextStyle.CalcSize(content);
            float w = Mathf.Clamp(size.x + 28f, 220f, Screen.width * 0.75f);
            float h = size.y + 12f;
            Rect rect = new Rect((Screen.width - w) * 0.5f, Screen.height * 0.82f, w, h);
            GUI.Box(rect, GUIContent.none, subtitleBgStyle);
            GUI.Label(rect, content, subtitleTextStyle);
        }
    }

    [HarmonyPatch(typeof(KillDisplay), "DisplayKill")]
    internal static class F15PIKillDisplay_WsoPatch
    {
        [HarmonyPostfix]
        private static void Postfix(PersistentUnit killedUnit, FactionHQ.RewardType actionType)
        {
            if (actionType == FactionHQ.RewardType.Kill && killedUnit != null)
                F15PIJesterVoiceController.NotifyLocalPlayerKill(killedUnit);
        }
    }

    [HarmonyPatch(typeof(WeaponManager), "AddTargetList", new[] { typeof(Unit) })]
    internal static class F15PIWeaponManager_WsoLockPatch
    {
        [HarmonyPostfix]
        private static void Postfix(WeaponManager __instance, Unit target)
        {
            try
            {
                if (__instance == null || target == null) return;
                Aircraft ac = __instance.GetComponentInParent<Aircraft>();
                if (ac != null && PeregrineRegistry.IsPeregrine(ac.definition))
                    F15PIJesterVoiceController.NotifyLocalTargetLocked(ac, target);
            }
            catch { }
        }
    }

    [HarmonyPatch(typeof(UnitPart), "ApplyDamage", new[] { typeof(float), typeof(float), typeof(float), typeof(float) })]
    internal static class F15PIUnitPart_WsoDamagePatch
    {
        [HarmonyPostfix]
        private static void Postfix(UnitPart __instance, float netPierceDamage, float netBlastDamage, float netFireDamage, float netImpactDamage)
        {
            try
            {
                if (__instance == null) return;
                Aircraft ac = __instance.parentUnit as Aircraft;
                if (ac == null || !PeregrineRegistry.IsPeregrine(ac.definition)) return;

                float totalDamage = netPierceDamage + netBlastDamage + netFireDamage + netImpactDamage;
                if (totalDamage <= 0.1f) return;

                ac.GetComponent<F15PIJesterVoiceController>()?.NotifyDamageHit(__instance, totalDamage, netFireDamage);
            }
            catch { }
        }
    }
}
