using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace F15PIPeregrineMod
{
    /// <summary>
    /// Enforces identical Turbojet/JetNozzle/Afterburner/Fuel/Owner bindings and
    /// frame-by-frame FixedUpdate thrust symmetry across Engine_L and Engine_R on the F-15PI Peregrine.
    /// </summary>
    public class F15PITwinEngineSync : MonoBehaviour
    {
        public Aircraft aircraft;
        public Turbojet engineL;
        public Turbojet engineR;

        private UnitPart _rootPart;
        private Cockpit _cockpit;
        private float _spawnTime = -1f;
        private bool _loggedBind;
        private bool _loggedIdleThrust;
        private bool _loggedFullAbThrust;
        private bool _loggedSpawnRepair;
        private readonly List<Light> _abLights = new List<Light>();

        private sealed class PlumeMaterialSlot
        {
            public Renderer Renderer;
            public Material Material;
            public Color BaseColor;
            public float BaseAlpha;
            public bool IsThroat;
            public bool IsDiamonds;
            public bool IsInnerCore;
            public bool IsHeatShimmer;
        }

        private sealed class SupersonicPlumeRig
        {
            public Transform Anchor;
            public Transform ScaleRoot;
            public Transform ThroatGlow;
            public Transform MachDiamonds;
            public ParticleSystem HeatShimmerPs;
            public float HeatShimmerBaseRate;
            public Light PointLight;
            public readonly List<PlumeMaterialSlot> Slots = new List<PlumeMaterialSlot>();
            public float SmoothedLevel;
            public float Seed;
            public bool LastVisible;
        }

        private SupersonicPlumeRig _plumeL;
        private SupersonicPlumeRig _plumeR;

        private static readonly FieldInfo FiTjCondition = typeof(Turbojet).GetField("condition", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        private static readonly FieldInfo FiTjCritParts = typeof(Turbojet).GetField("criticalParts", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiTjRpm = typeof(Turbojet).GetField("rpm", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiTjThrust = typeof(Turbojet).GetField("thrust", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiTjThrustRatio = typeof(Turbojet).GetField("thrustRatio", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiTjOperable = typeof(Turbojet).GetField("operable", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiTjHasFuel = typeof(Turbojet).GetField("hasFuel", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiTjLastFuelCheck = typeof(Turbojet).GetField("lastFuelCheck", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiTjControlInputs = typeof(Turbojet).GetField("controlInputs", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiTjSplitThrust = typeof(Turbojet).GetField("splitThrustFactor", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiTjAfterburnerOn = typeof(Turbojet).GetField("afterburnerOn", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiTjAircraft = typeof(Turbojet).GetField("aircraft", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiTjNozzles = typeof(Turbojet).GetField("nozzles", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        private static readonly FieldInfo FiJnPart = typeof(JetNozzle).GetField("part", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiJnTurbojet = typeof(JetNozzle).GetField("turbojet", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiJnEngineGo = typeof(JetNozzle).GetField("engine", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiJnAircraft = typeof(JetNozzle).GetField("aircraft", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiJnThrustProp = typeof(JetNozzle).GetField("thrustProportion", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiJnAfterburners = typeof(JetNozzle).GetField("afterburners", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiJnThrustTransform = typeof(JetNozzle).GetField("thrustTransform", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        private static readonly FieldInfo FiCockpitSources = typeof(Cockpit).GetField("engineSources", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiCockpitStates = typeof(Cockpit).GetField("engineStates", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        private static readonly Type TypeAfterburner = typeof(JetNozzle).GetNestedType("Afterburner", BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiAbAmount = TypeAfterburner?.GetField("afterburnerAmount", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiAbFlame = TypeAfterburner?.GetField("flameRenderer", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        private void Awake()
        {
            if (_spawnTime < 0f) _spawnTime = Time.timeSinceLevelLoad;
            BindAndVerify(logSnapshot: false);
        }

        private void Start()
        {
            if (_spawnTime < 0f) _spawnTime = Time.timeSinceLevelLoad;
            BindAndVerify(logSnapshot: true);
        }

        public void BindAndVerify(bool logSnapshot)
        {
            aircraft ??= GetComponent<Aircraft>();
            _rootPart ??= GetComponent<AeroPart>() ?? GetComponent<UnitPart>();
            _cockpit ??= GetComponentInChildren<Cockpit>(true);

            _abLights.Clear();
            foreach (Light l in GetComponentsInChildren<Light>(true))
            {
                if (l != null && l.name.StartsWith("F15PI_ABPointLight", StringComparison.Ordinal))
                    _abLights.Add(l);
            }

            _plumeL = BuildPlumeRig("AB_Plume_L", 0.17f);
            _plumeR = BuildPlumeRig("AB_Plume_R", 2.83f);

            Turbojet[] allTj = GetComponentsInChildren<Turbojet>(true);
            foreach (Turbojet tj in allTj)
            {
                if (tj == null || tj.gameObject == gameObject) continue;
                string n = tj.gameObject.name;
                if (n.IndexOf("_L", StringComparison.OrdinalIgnoreCase) >= 0 || n.EndsWith("L", StringComparison.OrdinalIgnoreCase))
                    engineL = tj;
                else if (n.IndexOf("_R", StringComparison.OrdinalIgnoreCase) >= 0 || n.EndsWith("R", StringComparison.OrdinalIgnoreCase))
                    engineR = tj;
            }
            if (engineL == null && allTj.Length > 0) engineL = allTj[0];
            if (engineR == null && allTj.Length > 1) engineR = allTj[1];

            if (aircraft == null || engineL == null || engineR == null) return;

            BindSingleEngineOwner(engineL);
            BindSingleEngineOwner(engineR);
            EnsureEngineRegistrations();

            if (logSnapshot && !_loggedBind)
            {
                _loggedBind = true;
                int fuelTanks = GetComponentsInChildren<FuelTank>(true).Length;
                JetNozzle[] nL = FiTjNozzles?.GetValue(engineL) as JetNozzle[];
                JetNozzle[] nR = FiTjNozzles?.GetValue(engineR) as JetNozzle[];
                Transform ttL = (nL != null && nL.Length > 0 && nL[0] != null) ? FiJnThrustTransform?.GetValue(nL[0]) as Transform : null;
                Transform ttR = (nR != null && nR.Length > 0 && nR[0] != null) ? FiJnThrustTransform?.GetValue(nR[0]) as Transform : null;
                Vector3 posL = ttL != null ? transform.InverseTransformPoint(ttL.position) : Vector3.zero;
                Vector3 posR = ttR != null ? transform.InverseTransformPoint(ttR.position) : Vector3.zero;
                float dotL = ttL != null ? Vector3.Dot(ttL.forward, transform.forward) : 0f;
                float dotR = ttR != null ? Vector3.Dot(ttR.forward, transform.forward) : 0f;
                Plugin.Log?.LogInfo(
                    $"[F15PI TwinEngineSync] Bound on '{gameObject.name}': FuelTanks={fuelTanks}, " +
                    $"engines={aircraft.engines?.Count ?? 0}, engineStates={aircraft.engineStates?.Count ?? 0}, " +
                    $"Engine_L(max={engineL.maxThrust:F0}N, nozzles={nL?.Length ?? 0}, thrustT={posL}, fwdDot={dotL:+0.00;-0.00;0.00}), " +
                    $"Engine_R(max={engineR.maxThrust:F0}N, nozzles={nR?.Length ?? 0}, thrustT={posR}, fwdDot={dotR:+0.00;-0.00;0.00}).");
            }
        }

        private void BindSingleEngineOwner(Turbojet tj)
        {
            if (tj == null || aircraft == null) return;
            if (_rootPart != null)
                FiTjCritParts?.SetValue(tj, new UnitPart[] { _rootPart });
            FiTjAircraft?.SetValue(tj, aircraft);
            FiTjSplitThrust?.SetValue(tj, 0f);
            ControlInputs inp = aircraft.GetInputs();
            if (inp != null)
                FiTjControlInputs?.SetValue(tj, inp);

            if (FiTjNozzles?.GetValue(tj) is JetNozzle[] nozzles)
            {
                for (int i = 0; i < nozzles.Length; i++)
                {
                    JetNozzle jn = nozzles[i];
                    if (jn == null) continue;
                    FiJnTurbojet?.SetValue(jn, tj);
                    FiJnEngineGo?.SetValue(jn, tj.gameObject);
                    FiJnAircraft?.SetValue(jn, aircraft);
                    if (_rootPart != null)
                        FiJnPart?.SetValue(jn, _rootPart);
                    if (i == 0 && FiJnThrustProp != null)
                    {
                        float tp = (float)FiJnThrustProp.GetValue(jn);
                        if (tp <= 0.05f) FiJnThrustProp.SetValue(jn, 1.0f);
                    }
                    if (FiJnThrustTransform?.GetValue(jn) is Transform tt && tt != null && Vector3.Dot(tt.forward, transform.forward) < 0.99f)
                    {
                        tt.rotation = transform.rotation;
                    }
                }
            }
        }

        private void EnsureEngineRegistrations()
        {
            if (aircraft == null) return;
            if (aircraft.engines != null)
            {
                if (engineL != null && !aircraft.engines.Contains(engineL)) aircraft.engines.Add(engineL);
                if (engineR != null && !aircraft.engines.Contains(engineR)) aircraft.engines.Add(engineR);
            }
            if (aircraft.engineStates != null)
            {
                for (int i = aircraft.engineStates.Count - 1; i >= 0; i--)
                {
                    if (aircraft.engineStates[i] == null) aircraft.engineStates.RemoveAt(i);
                }
                if (engineL != null && aircraft.engineStates.Count(e => ReferenceEquals(e, engineL)) > 1)
                {
                    aircraft.engineStates.RemoveAll(e => ReferenceEquals(e, engineL));
                    aircraft.engineStates.Add(engineL);
                }
                if (engineR != null && aircraft.engineStates.Count(e => ReferenceEquals(e, engineR)) > 1)
                {
                    aircraft.engineStates.RemoveAll(e => ReferenceEquals(e, engineR));
                    aircraft.engineStates.Add(engineR);
                }
                if (engineL != null && !aircraft.engineStates.Contains(engineL)) aircraft.engineStates.Add(engineL);
                if (engineR != null && !aircraft.engineStates.Contains(engineR)) aircraft.engineStates.Add(engineR);
            }
            if (_cockpit != null)
            {
                if (FiCockpitSources != null && engineL != null && engineR != null)
                    FiCockpitSources.SetValue(_cockpit, new GameObject[] { engineL.gameObject, engineR.gameObject });
                if (FiCockpitStates?.GetValue(_cockpit) is List<IEngine> cStates)
                {
                    if (engineL != null && !cStates.Contains(engineL)) cStates.Add(engineL);
                    if (engineR != null && !cStates.Contains(engineR)) cStates.Add(engineR);
                }
            }
        }

        private void FixedUpdate()
        {
            SyncTwinEngines();
        }

        private void LateUpdate()
        {
            if (aircraft == null) return;
            if (_plumeL == null && _plumeR == null)
            {
                _plumeL = BuildPlumeRig("AB_Plume_L", 0.17f);
                _plumeR = BuildPlumeRig("AB_Plume_R", 2.83f);
            }

            float targetL = ComputeTargetAfterburnerLevel(engineL, _plumeL);
            float targetR = ComputeTargetAfterburnerLevel(engineR, _plumeR);
            UpdateSupersonicPlumeRig(_plumeL, targetL);
            UpdateSupersonicPlumeRig(_plumeR, targetR);
        }

        public void SyncTwinEngines()
        {
            if (aircraft == null || engineL == null || engineR == null)
            {
                BindAndVerify(logSnapshot: false);
                if (aircraft == null || engineL == null || engineR == null) return;
            }

            EnsureEngineRegistrations();

            ControlInputs sharedInputs = aircraft.GetInputs();
            if (sharedInputs != null)
            {
                FiTjControlInputs?.SetValue(engineL, sharedInputs);
                FiTjControlInputs?.SetValue(engineR, sharedInputs);
            }

            FiTjAircraft?.SetValue(engineL, aircraft);
            FiTjAircraft?.SetValue(engineR, aircraft);
            FiTjSplitThrust?.SetValue(engineL, 0f);
            FiTjSplitThrust?.SetValue(engineR, 0f);
            engineR.maxThrust = engineL.maxThrust;

            if (FiTjOperable != null)
            {
                bool opL = FiTjOperable.GetValue(engineL) is bool b && b;
                bool inGrace = _spawnTime >= 0f && (Time.timeSinceLevelLoad - _spawnTime) < 2.5f;
                if (inGrace && !opL && aircraft.partLookup != null)
                {
                    opL = true;
                    FiTjOperable.SetValue(engineL, true);
                    FiTjCondition?.SetValue(engineL, 1f);
                }
                FiTjOperable.SetValue(engineR, opL);
                FiTjCondition?.SetValue(engineR, FiTjCondition?.GetValue(engineL) ?? 1f);
            }
            if (_spawnTime >= 0f && (Time.timeSinceLevelLoad - _spawnTime) < 2.5f && aircraft.partLookup != null)
            {
                foreach (UnitPart up in aircraft.partLookup)
                {
                    if (up == null) continue;
                    string n = up.name.ToLowerInvariant();
                    if (n.Contains("engine") || n.Contains("nozzle") || n.Contains("intake") || n.Contains("tail") || n.Contains("elev") || n.Contains("rudder") || n.Contains("fuselage"))
                    {
                        if (up.hitPoints < 99.9f || up.IsDetached())
                        {
                            if (!_loggedSpawnRepair)
                            {
                                _loggedSpawnRepair = true;
                                Plugin.Log?.LogWarning($"[F15PI EngineGuard] Repaired spawn/transition damage on '{up.name}' (hp={up.hitPoints:F1}, detached={up.IsDetached()}).");
                            }
                            up.Repair();
                            up.hitPoints = 100f;
                        }
                    }
                }
            }
            if (FiTjHasFuel != null) FiTjHasFuel.SetValue(engineR, FiTjHasFuel.GetValue(engineL));
            if (FiTjLastFuelCheck != null) FiTjLastFuelCheck.SetValue(engineR, FiTjLastFuelCheck.GetValue(engineL));
            if (FiTjRpm != null) FiTjRpm.SetValue(engineR, FiTjRpm.GetValue(engineL));
            if (FiTjThrustRatio != null) FiTjThrustRatio.SetValue(engineR, FiTjThrustRatio.GetValue(engineL));
            if (FiTjThrust != null) FiTjThrust.SetValue(engineR, FiTjThrust.GetValue(engineL));
            if (FiTjAfterburnerOn != null) FiTjAfterburnerOn.SetValue(engineR, FiTjAfterburnerOn.GetValue(engineL));

            if (FiTjNozzles != null && FiJnAfterburners != null && FiAbAmount != null)
            {
                if (FiTjNozzles.GetValue(engineL) is JetNozzle[] nL && FiTjNozzles.GetValue(engineR) is JetNozzle[] nR)
                {
                    int nCnt = Mathf.Min(nL.Length, nR.Length);
                    for (int i = 0; i < nCnt; i++)
                    {
                        if (nL[i] == null || nR[i] == null) continue;
                        if (_rootPart != null) FiJnPart?.SetValue(nR[i], _rootPart);
                        FiJnAircraft?.SetValue(nR[i], aircraft);
                        if (FiJnThrustProp != null) FiJnThrustProp.SetValue(nR[i], FiJnThrustProp.GetValue(nL[i]));

                        if (FiJnAfterburners.GetValue(nL[i]) is Array aL && FiJnAfterburners.GetValue(nR[i]) is Array aR)
                        {
                            int aCnt = Mathf.Min(aL.Length, aR.Length);
                            for (int j = 0; j < aCnt; j++)
                            {
                                object oL = aL.GetValue(j);
                                object oR = aR.GetValue(j);
                                if (oL == null || oR == null) continue;
                                float abAmt = (float)FiAbAmount.GetValue(oL);
                                FiAbAmount.SetValue(oR, abAmt);
                                if (FiAbFlame != null && FiAbFlame.GetValue(oL) is Renderer rL && FiAbFlame.GetValue(oR) is Renderer rR && rL != null && rR != null)
                                    rR.enabled = rL.enabled;
                            }
                        }
                    }
                }
            }

            float curAb = GetPrimaryAfterburnerAmount(engineL);
            if (_abLights.Count > 0 && _plumeL == null && _plumeR == null)
            {
                float flicker = curAb > 0.01f ? (0.90f + 0.20f * Mathf.PerlinNoise(Time.timeSinceLevelLoad * 24f, 0.37f)) : 0f;
                float intensity = (aircraft.Ignition ? Mathf.Clamp01(curAb) * 4.8f * flicker : 0f);
                for (int i = 0; i < _abLights.Count; i++)
                {
                    if (_abLights[i] == null) continue;
                    _abLights[i].intensity = intensity;
                    _abLights[i].enabled = intensity > 0.05f;
                }
            }

            if (aircraft.Ignition && sharedInputs != null)
            {
                if (!_loggedIdleThrust && sharedInputs.throttle >= 0.01f && engineL.GetThrust() > 100f)
                {
                    _loggedIdleThrust = true;
                    LogEngineComparison("Throttle Active", sharedInputs.throttle);
                }
                if (!_loggedFullAbThrust && sharedInputs.throttle > 0.90f && curAb > 0.50f)
                {
                    _loggedFullAbThrust = true;
                    LogEngineComparison("Full Afterburner", sharedInputs.throttle);
                }
            }

            ApplyF15ExAeroAndPropulsion(sharedInputs, curAb);
        }

        private void ApplyF15ExAeroAndPropulsion(ControlInputs inputs, float abAmount)
        {
            if (aircraft == null || !aircraft.LocalSim || aircraft.rb == null) return;
            float speed = aircraft.speed;
            if (speed < 5f || aircraft.radarAlt < -5f) return;

            float rho = Mathf.Max(0.015f, aircraft.airDensity);
            float q = 0.5f * rho * speed * speed;
            float sos = Mathf.Max(260f, LevelInfo.GetSpeedOfSound(aircraft.GlobalPosition().y));
            float mach = speed / sos;

            // 1. F110-GE-129 Variable-Ramp Supersonic Mach-Ram Thrust Curve (calibrated for CFTs mounted)
            bool operable = FiTjOperable == null || (FiTjOperable.GetValue(engineL) is bool op && op);
            bool hasFuel = FiTjHasFuel == null || (FiTjHasFuel.GetValue(engineL) is bool hf && hf);
            if (aircraft.Ignition && operable && hasFuel && mach > 0.85f && inputs != null && inputs.throttle > 0.35f)
            {
                float dryFrac = Mathf.Clamp01(engineL.GetThrust() / Mathf.Max(1f, Plugin.DryThrustPerEngineN));
                float ramCurve = 0f;
                if (mach <= 1.20f)
                {
                    float t = Mathf.InverseLerp(0.85f, 1.20f, mach);
                    ramCurve = Mathf.Lerp(0f, 0.12f, t * t * (3f - 2f * t));
                }
                else if (mach <= 1.92f)
                {
                    float t = Mathf.InverseLerp(1.20f, 1.92f, mach);
                    ramCurve = Mathf.Lerp(0.12f, 0.42f, t);
                }
                else
                {
                    float t = Mathf.InverseLerp(1.92f, 2.15f, mach);
                    ramCurve = Mathf.Lerp(0.42f, 0.0f, t);
                }

                float altNorm = Mathf.Clamp(rho / 1.225f, 0.25f, 1.0f);
                // Intake ram builds cleanly through Mach 1.9 and tapers past Mach 2.0-2.1 with CFTs mounted
                float effCombinedThrust = (2f * Plugin.DryThrustPerEngineN * dryFrac * Mathf.Lerp(0.42f, 1.0f, altNorm))
                                        + (2f * Plugin.AfterburnerThrustPerEngineN * Mathf.Clamp01(abAmount) * Mathf.Clamp(rho, 0.40f, 1.0f));
                float extraRamForce = effCombinedThrust * ramCurve * (0.55f + 0.45f * Mathf.Clamp01(abAmount));
                if (extraRamForce > 1f)
                    aircraft.rb.AddForce(aircraft.transform.forward * extraRamForce, ForceMode.Force);
            }

            // 2. CFT Transonic / Supersonic Wave Drag (~Mach 1.2 / 800 kt SL cap, ~Mach 2.0-2.1 high-altitude dash)
            Vector3 vel = aircraft.rb.velocity;
            float vMag = vel.magnitude;
            if (vMag < 5f) return;
            Vector3 dragDir = -vel / vMag;

            if (mach > 0.86f)
            {
                float cdWave;
                if (mach <= 1.18f)
                {
                    float t = Mathf.InverseLerp(0.86f, 1.18f, mach);
                    cdWave = Mathf.Lerp(0f, 0.0225f, t * t * (3f - 2f * t));
                }
                else if (mach <= 1.92f)
                {
                    float t = Mathf.InverseLerp(1.18f, 1.92f, mach);
                    cdWave = Mathf.Lerp(0.0225f, 0.0210f, t);
                }
                else
                {
                    float t = Mathf.InverseLerp(1.92f, 2.16f, mach);
                    cdWave = Mathf.Lerp(0.0210f, 0.0560f, t * t);
                }
                float waveDragN = cdWave * q * 56.5f;
                aircraft.rb.AddForce(dragDir * waveDragN, ForceMode.Force);
            }

            // 3. F-15E Dorsal Speedbrake (F15PI_Airbrake driven by inputs.brake) Aero Drag
            if (inputs != null && inputs.brake > 0.02f)
            {
                float brakeDragN = 1.65f * q * Mathf.Clamp01(inputs.brake);
                aircraft.rb.AddForce(dragDir * brakeDragN, ForceMode.Force);
            }
        }

        public float GetPrimaryAfterburnerAmount() => GetPrimaryAfterburnerAmount(engineL);

        public bool IsAfterburnerLit()
        {
            if (engineL != null && FiTjAfterburnerOn != null)
            {
                object v = FiTjAfterburnerOn.GetValue(engineL);
                if (v is bool b && b) return true;
            }
            return GetPrimaryAfterburnerAmount(engineL) > 0.05f;
        }

        private void LogEngineComparison(string stage, float throttle)
        {
            float abL = GetPrimaryAfterburnerAmount(engineL);
            float abR = GetPrimaryAfterburnerAmount(engineR);
            Plugin.Log?.LogInfo(
                $"[F15PI TwinEngineSync - {stage}] throttle={throttle:F2} | " +
                $"Engine_L(rpm={engineL.GetRPM():F1}, thrust={engineL.GetThrust():F0}N, ab={abL:F2}) | " +
                $"Engine_R(rpm={engineR.GetRPM():F1}, thrust={engineR.GetThrust():F0}N, ab={abR:F2})");
        }

        private float GetPrimaryAfterburnerAmount(Turbojet tj)
        {
            if (tj == null || FiTjNozzles == null || FiJnAfterburners == null || FiAbAmount == null) return 0f;
            if (FiTjNozzles.GetValue(tj) is JetNozzle[] arr && arr.Length > 0 && arr[0] != null)
            {
                if (FiJnAfterburners.GetValue(arr[0]) is Array abArr && abArr.Length > 0 && abArr.GetValue(0) != null)
                    return (float)FiAbAmount.GetValue(abArr.GetValue(0));
            }
            return 0f;
        }

        private static Transform FindChildByName(Transform root, string targetName)
        {
            if (root == null) return null;
            if (string.Equals(root.name, targetName, StringComparison.Ordinal)) return root;
            for (int i = 0; i < root.childCount; i++)
            {
                Transform hit = FindChildByName(root.GetChild(i), targetName);
                if (hit != null) return hit;
            }
            return null;
        }

        private SupersonicPlumeRig BuildPlumeRig(string anchorName, float seed)
        {
            Transform anchor = FindChildByName(transform, anchorName);
            if (anchor == null) return null;

            Transform plumeRoot = anchor.Find("F15PI_SupersonicPlume");
            if (plumeRoot == null) return null;

            var rig = new SupersonicPlumeRig
            {
                Anchor = anchor,
                ScaleRoot = plumeRoot.Find("PlumeScaleRoot"),
                ThroatGlow = plumeRoot.Find("ThroatGlow"),
                MachDiamonds = plumeRoot.Find("PlumeScaleRoot/MachDiamonds"),
                HeatShimmerPs = plumeRoot.Find("HeatShimmerPS")?.GetComponent<ParticleSystem>(),
                PointLight = anchor.GetComponentInChildren<Light>(true),
                Seed = seed,
                SmoothedLevel = 0f,
                LastVisible = false
            };

            if (rig.HeatShimmerPs != null)
            {
                float rate = rig.HeatShimmerPs.emission.rateOverTimeMultiplier;
                rig.HeatShimmerBaseRate = rate > 0.1f ? rate : 28f;
            }

            foreach (Renderer r in plumeRoot.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null) continue;
                Material[] mats = r.materials;
                if (mats == null || mats.Length == 0) continue;

                string rn = r.gameObject.name;
                bool isThroat = rn.IndexOf("Throat", StringComparison.OrdinalIgnoreCase) >= 0;
                bool isDiamonds = rn.IndexOf("Diamond", StringComparison.OrdinalIgnoreCase) >= 0;
                bool isCore = rn.IndexOf("InnerCore", StringComparison.OrdinalIgnoreCase) >= 0;
                bool isHeat = rn.IndexOf("HeatShimmer", StringComparison.OrdinalIgnoreCase) >= 0;

                for (int i = 0; i < mats.Length; i++)
                {
                    Material m = mats[i];
                    if (m == null) continue;
                    Color baseCol = m.HasProperty("_BaseColor") ? m.GetColor("_BaseColor")
                                    : (m.HasProperty("_Color") ? m.GetColor("_Color") : Color.white);
                    rig.Slots.Add(new PlumeMaterialSlot
                    {
                        Renderer = r,
                        Material = m,
                        BaseColor = baseCol,
                        BaseAlpha = baseCol.a,
                        IsThroat = isThroat,
                        IsDiamonds = isDiamonds,
                        IsInnerCore = isCore,
                        IsHeatShimmer = isHeat
                    });
                }
            }

            UpdateSupersonicPlumeRig(rig, 0f);
            return rig;
        }

        private float ComputeTargetAfterburnerLevel(Turbojet tj, SupersonicPlumeRig rig)
        {
            if (aircraft == null || !aircraft.Ignition || tj == null || !tj.gameObject.activeInHierarchy)
                return 0f;
            if (rig == null || rig.Anchor == null || !rig.Anchor.gameObject.activeInHierarchy)
                return 0f;

            if (FiTjOperable != null && FiTjOperable.GetValue(tj) is bool op && !op)
                return 0f;
            if (FiTjHasFuel != null && FiTjHasFuel.GetValue(tj) is bool hf && !hf)
                return 0f;
            if (FiTjCondition != null && FiTjCondition.GetValue(tj) is float cond && cond <= 0.05f)
                return 0f;

            UnitPart nozzlePart = rig.Anchor.GetComponentInParent<UnitPart>();
            if (nozzlePart != null && nozzlePart != _rootPart && nozzlePart.IsDetached())
                return 0f;

            if (aircraft.LocalSim)
            {
                ControlInputs inp = aircraft.GetInputs();
                if (inp != null && inp.throttle <= 0.85f)
                    return 0f;
            }

            return Mathf.Clamp01(GetPrimaryAfterburnerAmount(tj));
        }

        private static void UpdateSupersonicPlumeRig(SupersonicPlumeRig rig, float targetLevel)
        {
            if (rig == null) return;

            float dampRate = targetLevel > rig.SmoothedLevel ? 10.5f : 14.0f;
            rig.SmoothedLevel = Mathf.MoveTowards(rig.SmoothedLevel, targetLevel, dampRate * Time.deltaTime);
            if (targetLevel <= 0.001f && rig.SmoothedLevel < 0.004f)
                rig.SmoothedLevel = 0f;

            float level = Mathf.Clamp01(rig.SmoothedLevel);
            bool visible = level > 0.004f;

            if (!visible)
            {
                if (rig.ScaleRoot != null)
                    rig.ScaleRoot.localScale = new Vector3(0.001f, 0.001f, 0.001f);
                if (rig.ThroatGlow != null)
                    rig.ThroatGlow.localScale = new Vector3(0.001f, 0.001f, 0.001f);

                for (int i = 0; i < rig.Slots.Count; i++)
                {
                    Renderer r = rig.Slots[i].Renderer;
                    if (r != null && r.enabled) r.enabled = false;
                }

                if (rig.HeatShimmerPs != null && rig.HeatShimmerPs.isPlaying)
                    rig.HeatShimmerPs.Stop(true, ParticleSystemStopBehavior.StopEmitting);

                if (rig.PointLight != null)
                {
                    rig.PointLight.intensity = 0f;
                    rig.PointLight.enabled = false;
                }

                rig.LastVisible = false;
                return;
            }

            float t = Time.timeSinceLevelLoad;
            float n1 = Mathf.PerlinNoise(t * 23.0f, rig.Seed);
            float n2 = Mathf.PerlinNoise(t * 41.0f, rig.Seed + 5.19f);

            float lenScale = Mathf.Lerp(0.24f, 1.02f, Mathf.Pow(level, 0.85f)) * (0.985f + 0.032f * n1);
            float radScale = Mathf.Lerp(0.76f, 1.00f, Mathf.SmoothStep(0f, 1f, level)) * (0.988f + 0.024f * n2);
            float brightMul = 0.90f + 0.16f * n1 + 0.06f * n2;

            if (rig.ScaleRoot != null)
                rig.ScaleRoot.localScale = new Vector3(radScale, radScale, lenScale);

            if (rig.MachDiamonds != null)
                rig.MachDiamonds.localScale = new Vector3(0.985f + 0.030f * n2, 0.985f + 0.030f * n2, 0.985f + 0.025f * n1);

            if (rig.ThroatGlow != null)
            {
                float throatZ = Mathf.Lerp(0.55f, 1.05f, Mathf.Clamp01(level * 1.55f));
                rig.ThroatGlow.localScale = new Vector3(0.96f * radScale, 0.96f * radScale, throatZ);
            }

            float rampBase = Mathf.Pow(level, 0.65f);
            float diamondRamp = Mathf.SmoothStep(0.08f, 0.96f, level);
            float throatRamp = Mathf.Pow(level, 0.45f);

            for (int i = 0; i < rig.Slots.Count; i++)
            {
                PlumeMaterialSlot slot = rig.Slots[i];
                if (slot.Renderer != null)
                {
                    if (!slot.Renderer.enabled) slot.Renderer.enabled = true;
                    if (slot.Renderer.forceRenderingOff) slot.Renderer.forceRenderingOff = false;
                }

                if (slot.Material == null) continue;
                float layerRamp = slot.IsDiamonds ? diamondRamp
                                  : (slot.IsThroat ? throatRamp
                                  : (slot.IsHeatShimmer ? level : rampBase));
                Color c = slot.BaseColor;
                c.a = Mathf.Clamp01(slot.BaseAlpha * layerRamp * brightMul);
                if (slot.Material.HasProperty("_BaseColor")) slot.Material.SetColor("_BaseColor", c);
                if (slot.Material.HasProperty("_Color")) slot.Material.SetColor("_Color", c);
            }

            if (rig.HeatShimmerPs != null)
            {
                var em = rig.HeatShimmerPs.emission;
                em.rateOverTimeMultiplier = rig.HeatShimmerBaseRate * Mathf.Lerp(0.35f, 1.15f, level);
                if (level > 0.06f)
                {
                    if (!rig.HeatShimmerPs.isPlaying) rig.HeatShimmerPs.Play();
                }
                else if (rig.HeatShimmerPs.isPlaying)
                {
                    rig.HeatShimmerPs.Stop(true, ParticleSystemStopBehavior.StopEmitting);
                }
            }

            if (rig.PointLight != null)
            {
                float intensity = level * 4.2f * brightMul;
                rig.PointLight.intensity = intensity;
                rig.PointLight.enabled = intensity > 0.04f;
            }

            rig.LastVisible = true;
        }
    }
}
