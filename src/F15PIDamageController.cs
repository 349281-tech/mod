using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace F15PIPeregrineMod
{
    /// <summary>
    /// Tracks an individual F-15PI visual mesh / zone against its physics UnitPart/AeroPart:
    /// - Progressively scorches surface MaterialPropertyBlock below 50% HP (preserves Livery swap compatibility)
    /// - Physically detaches & reparents broken exterior sections (wings, tails, stabs, ailerons, radome) onto
    ///   their detached AeroPart rigidbodies while revealing charred internal bulkhead caps on the intact stub.
    /// - Never detaches core cockpit/center fuselage zones.
    /// </summary>
    public class F15PIDamageNode : MonoBehaviour
    {
        public UnitPart linkedPart;
        public UnitPart parentStructuralPart;
        public Renderer[] renderers;
        public GameObject stubBulkheadCap;
        public GameObject selfBulkheadCap;
        public bool isCoreFuselage;
        public bool canDetachVisual = true;

        [NonSerialized] public bool hasDetachedVisual;
        private float _lastAppliedHp = 100f;
        private float _nextCheckTime;
        private Vector3 _initPosInLinked;
        private Quaternion _initRotInLinked;
        private bool _offsetsCaptured;
        private MaterialPropertyBlock _mpb;

        private static readonly int PropBaseColor = Shader.PropertyToID("_BaseColor");
        private static readonly int PropColor = Shader.PropertyToID("_Color");
        private static readonly int PropSmoothness = Shader.PropertyToID("_Smoothness");
        private static readonly int PropGlossiness = Shader.PropertyToID("_Glossiness");
        private static readonly FieldInfo FiFragmented = typeof(UnitPart).GetField("fragmented", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        public void CaptureOffsets()
        {
            if (linkedPart != null && linkedPart.transform != null)
            {
                _initPosInLinked = linkedPart.transform.InverseTransformPoint(transform.position);
                _initRotInLinked = Quaternion.Inverse(linkedPart.transform.rotation) * transform.rotation;
                _offsetsCaptured = true;
            }
        }

        public float GetEffectiveHp()
        {
            float hp = linkedPart != null ? Mathf.Clamp(linkedPart.hitPoints, 0f, 100f) : 100f;
            if (parentStructuralPart != null)
                hp = Mathf.Min(hp, Mathf.Clamp(parentStructuralPart.hitPoints, 0f, 100f));
            return hp;
        }

        public void ForceRefreshNow()
        {
            _nextCheckTime = 0f;
            EvaluateDamageState();
        }

        private void LateUpdate()
        {
            if (Time.time < _nextCheckTime) return;
            _nextCheckTime = Time.time + UnityEngine.Random.Range(0.08f, 0.14f);
            EvaluateDamageState();
        }

        private void EvaluateDamageState()
        {
            if (!_offsetsCaptured)
                CaptureOffsets();

            if (!hasDetachedVisual && canDetachVisual && !isCoreFuselage && linkedPart != null)
            {
                bool linkedDetached = linkedPart.IsDetached();
                bool parentDetached = parentStructuralPart != null && parentStructuralPart.IsDetached();
                bool linkedFrag = IsPartFragmented(linkedPart);
                bool parentFrag = IsPartFragmented(parentStructuralPart);
                float thresh = Mathf.Max(0.5f, linkedPart.GetStructuralThreshold());
                bool hitZero = linkedPart.hitPoints <= thresh || linkedPart.hitPoints <= 0.5f;

                if (linkedDetached || parentDetached || linkedFrag || parentFrag || hitZero)
                    ExecuteVisualDetach(linkedDetached || linkedFrag || hitZero ? linkedPart : parentStructuralPart);
            }

            float hp = GetEffectiveHp();
            if (Mathf.Abs(hp - _lastAppliedHp) > 0.5f)
            {
                _lastAppliedHp = hp;
                ApplyScorchDarkening(hp);
            }
        }

        private static bool IsPartFragmented(UnitPart part)
        {
            if (part == null || FiFragmented == null) return false;
            try { return (bool)FiFragmented.GetValue(part); }
            catch { return false; }
        }

        private void ExecuteVisualDetach(UnitPart targetPart)
        {
            if (hasDetachedVisual || isCoreFuselage) return;
            hasDetachedVisual = true;

            if (targetPart == null) targetPart = linkedPart;
            if (targetPart != null)
            {
                try
                {
                    if (targetPart is AeroPart ap)
                    {
                        ap.BreakAllJoints();
                        ap.SetWingArea(0.01f);
                    }
                    if (!targetPart.IsDetached())
                    {
                        Vector3 vel = targetPart.rb != null ? targetPart.rb.velocity : Vector3.zero;
                        targetPart.Detach(vel, Vector3.zero);
                    }
                }
                catch { }

                if (targetPart == linkedPart && targetPart.transform != null)
                {
                    Vector3 origLossy = transform.lossyScale;
                    transform.SetParent(targetPart.transform, false);
                    transform.localPosition = _initPosInLinked;
                    transform.localRotation = _initRotInLinked;
                    Vector3 pLossy = targetPart.transform.lossyScale;
                    transform.localScale = new Vector3(
                        Mathf.Abs(pLossy.x) > 1e-3f ? origLossy.x / pLossy.x : 1f,
                        Mathf.Abs(pLossy.y) > 1e-3f ? origLossy.y / pLossy.y : 1f,
                        Mathf.Abs(pLossy.z) > 1e-3f ? origLossy.z / pLossy.z : 1f);
                }
            }

            if (stubBulkheadCap != null) stubBulkheadCap.SetActive(true);
            if (selfBulkheadCap != null) selfBulkheadCap.SetActive(true);
            ApplyScorchDarkening(0f);
        }

        private void ApplyScorchDarkening(float hp)
        {
            if (renderers == null || renderers.Length == 0) return;
            _mpb ??= new MaterialPropertyBlock();

            // Above 50% HP stays clean; below 50% HP progressively chars paint & dulls specular finish
            float scorch01 = hp < 50f ? Mathf.Clamp01((50f - hp) / 50f) : 0f;
            if (hasDetachedVisual) scorch01 = Mathf.Max(scorch01, 0.65f);

            Color tint = scorch01 > 0.001f
                ? Color.Lerp(Color.white, new Color(0.22f, 0.20f, 0.19f, 1f), scorch01 * 0.85f)
                : Color.white;
            float smoothMul = Mathf.Lerp(1.0f, 0.25f, scorch01);

            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer r = renderers[i];
                if (r == null) continue;
                r.GetPropertyBlock(_mpb);
                _mpb.SetColor(PropBaseColor, tint);
                _mpb.SetColor(PropColor, tint);
                _mpb.SetFloat(PropSmoothness, smoothMul);
                _mpb.SetFloat(PropGlossiness, smoothMul);
                r.SetPropertyBlock(_mpb);
            }
        }
    }

    /// <summary>
    /// Coordinates multi-zone F-15PI structural break-off, scorched damage overlays,
    /// engine & wing-root fire/smoke ParticleSystems, and safe core cockpit lock.
    /// </summary>
    [DisallowMultipleComponent]
    public class F15PIDamageController : MonoBehaviour
    {
        public Aircraft aircraft;
        public Transform visualRoot;

        public UnitPart coreFuselagePart;
        public UnitPart enginePartL;
        public UnitPart enginePartR;
        public UnitPart wingRootPartL;
        public UnitPart wingRootPartR;

        public readonly List<F15PIDamageNode> nodes = new List<F15PIDamageNode>();
        public readonly HashSet<UnitPart> coreNonDetachableParts = new HashSet<UnitPart>();

        private ParticleSystem _engineSmokeL, _engineFireL;
        private ParticleSystem _engineSmokeR, _engineFireR;
        private ParticleSystem _wingSmokeL, _wingFireL;
        private ParticleSystem _wingSmokeR, _wingFireR;

        private float _nextFxUpdate;
        private static Material _cachedParticleMat;
        private static Texture2D _cachedParticleTex;

        private static readonly FieldInfo FiPartStructuralThreshold = typeof(UnitPart).GetField("structuralThreshold", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiPartIntegrityThreshold = typeof(UnitPart).GetField("integrityThreshold", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiPartCritical = typeof(UnitPart).GetField("criticalPart", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiAircraftEjected = typeof(Aircraft).GetField("ejected", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        public static bool IsAircraftEjected(Aircraft ac)
        {
            if (ac == null) return false;
            try
            {
                if (FiAircraftEjected != null && (bool)FiAircraftEjected.GetValue(ac))
                    return true;
            }
            catch { }
            if (ac.pilots != null)
            {
                for (int i = 0; i < ac.pilots.Length; i++)
                    if (ac.pilots[i] != null && ac.pilots[i].ejected) return true;
            }
            return false;
        }

        public void Initialize(Aircraft ac, Transform visModel)
        {
            aircraft = ac;
            visualRoot = visModel;
            if (aircraft == null || visualRoot == null) return;

            BindAnatomicalZonesAndParts();
            BuildEngineAndWingRootEmitters();
            Plugin.Log?.LogInfo(
                $"[F15PI Damage] Bound {nodes.Count} anatomical damage nodes, {coreNonDetachableParts.Count} core non-detachable parts, " +
                $"and L/R Engine + Wing-Root fire/smoke ParticleSystems.");
        }

        public bool IsCoreProtectedPart(UnitPart part)
        {
            return part != null && coreNonDetachableParts.Contains(part);
        }

        public float GetEngineHealthRatio(bool isLeft)
        {
            UnitPart p = isLeft ? enginePartL : enginePartR;
            return p == null ? 1f : Mathf.Clamp01(p.hitPoints / 100f);
        }

        public void NotifyPartHit(UnitPart part)
        {
            if (part == null) return;
            for (int i = 0; i < nodes.Count; i++)
            {
                F15PIDamageNode n = nodes[i];
                if (n != null && (n.linkedPart == part || n.parentStructuralPart == part))
                    n.ForceRefreshNow();
            }
            UpdateDamageParticles();
        }

        private void Update()
        {
            if (Time.time < _nextFxUpdate) return;
            _nextFxUpdate = Time.time + 0.12f;
            UpdateDamageParticles();
        }

        private void UpdateDamageParticles()
        {
            if (aircraft == null) return;
            UpdateCluster(_engineSmokeL, _engineFireL, enginePartL, smokeHp: 68f, fireHp: 45f, baseSmoke: 22f, baseFire: 28f);
            UpdateCluster(_engineSmokeR, _engineFireR, enginePartR, smokeHp: 68f, fireHp: 45f, baseSmoke: 22f, baseFire: 28f);
            UpdateCluster(_wingSmokeL, _wingFireL, wingRootPartL, smokeHp: 62f, fireHp: 42f, baseSmoke: 24f, baseFire: 24f);
            UpdateCluster(_wingSmokeR, _wingFireR, wingRootPartR, smokeHp: 62f, fireHp: 42f, baseSmoke: 24f, baseFire: 24f);
        }

        private static void UpdateCluster(ParticleSystem smoke, ParticleSystem fire, UnitPart part, float smokeHp, float fireHp, float baseSmoke, float baseFire)
        {
            if (part == null) return;
            float hp = Mathf.Clamp(part.hitPoints, 0f, 100f);
            bool detached = part.IsDetached();

            if (smoke != null)
            {
                float s01 = hp < smokeHp ? Mathf.Clamp01((smokeHp - hp) / smokeHp) : 0f;
                if (detached) s01 = Mathf.Max(s01, 0.75f);
                var em = smoke.emission;
                em.enabled = s01 > 0.02f;
                em.rateOverTime = s01 * baseSmoke;
                if (em.enabled && !smoke.isPlaying) smoke.Play();
                else if (!em.enabled && smoke.isPlaying) smoke.Stop(false, ParticleSystemStopBehavior.StopEmitting);
            }

            if (fire != null)
            {
                float f01 = hp < fireHp ? Mathf.Clamp01((fireHp - hp) / fireHp) : 0f;
                var em = fire.emission;
                em.enabled = f01 > 0.02f;
                em.rateOverTime = f01 * baseFire;
                if (em.enabled && !fire.isPlaying) fire.Play();
                else if (!em.enabled && fire.isPlaying) fire.Stop(false, ParticleSystemStopBehavior.StopEmitting);
            }
        }

        private void BindAnatomicalZonesAndParts()
        {
            nodes.Clear();
            coreNonDetachableParts.Clear();

            UnitPart[] allParts = aircraft.GetComponentsInChildren<UnitPart>(true);
            UnitPart FindPartByNames(params string[] exactOrContains)
            {
                foreach (string key in exactOrContains)
                {
                    foreach (UnitPart p in allParts)
                        if (p != null && string.Equals(p.name, key, StringComparison.OrdinalIgnoreCase))
                            return p;
                }
                foreach (string key in exactOrContains)
                {
                    foreach (UnitPart p in allParts)
                        if (p != null && p.name.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0)
                            return p;
                }
                return null;
            }

            UnitPart rootPart = aircraft.GetComponent<UnitPart>() ?? FindPartByNames("Multirole1", "fuselage_F");
            UnitPart cockpitPart = aircraft.cockpit ?? FindPartByNames("cockpit");
            UnitPart fwdFusePart = FindPartByNames("fuselage_F");
            UnitPart rearFusePart = FindPartByNames("fuselage_R", "tail");

            coreFuselagePart = rootPart ?? fwdFusePart ?? cockpitPart;
            if (rootPart != null) coreNonDetachableParts.Add(rootPart);
            if (cockpitPart != null) coreNonDetachableParts.Add(cockpitPart);
            if (fwdFusePart != null) coreNonDetachableParts.Add(fwdFusePart);
            if (rearFusePart != null) coreNonDetachableParts.Add(rearFusePart);
            UnitPart gearBayL = FindPartByNames("gearbay_L", "intake_L");
            UnitPart gearBayR = FindPartByNames("gearbay_R", "intake_R");
            if (gearBayL != null) coreNonDetachableParts.Add(gearBayL);
            if (gearBayR != null) coreNonDetachableParts.Add(gearBayR);

            // Lock core cockpit & fuselage parts so non-fatal hits NEVER break/detach the player cockpit or camera
            foreach (UnitPart cp in coreNonDetachableParts)
            {
                if (cp == null) continue;
                FiPartStructuralThreshold?.SetValue(cp, -10000f);
                FiPartIntegrityThreshold?.SetValue(cp, -10000f);
                if (cp == cockpitPart || cp == rootPart)
                    FiPartCritical?.SetValue(cp, true);

                foreach (Joint j in cp.GetComponents<Joint>())
                {
                    if (j != null)
                    {
                        j.breakForce = float.PositiveInfinity;
                        j.breakTorque = float.PositiveInfinity;
                    }
                }
                if (cp is AeroPart cap && cap.Joints != null)
                {
                    foreach (PartJoint pj in cap.Joints)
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

            UnitPart partNose = FindPartByNames("nose");
            UnitPart partWingRootL = FindPartByNames("wingRoot_L", "wing1_L");
            UnitPart partWingRootR = FindPartByNames("wingRoot_R", "wing1_R");
            UnitPart partWingInnerL = FindPartByNames("wing1_L", "wingRoot_L");
            UnitPart partWingInnerR = FindPartByNames("wing1_R", "wingRoot_R");
            UnitPart partWingOuterL = FindPartByNames("wing2_L", "wingtip_L", "wing1_L");
            UnitPart partWingOuterR = FindPartByNames("wing2_R", "wingtip_R", "wing1_R");
            UnitPart partAileronL = FindPartByNames("aileron_L", "wing2_L");
            UnitPart partAileronR = FindPartByNames("aileron_R", "wing2_R");
            UnitPart partFlapL = FindPartByNames("flap_L", "wing1_L");
            UnitPart partFlapR = FindPartByNames("flap_R", "wing1_R");
            UnitPart partTailL = FindPartByNames("tail_L", "tail");
            UnitPart partTailR = FindPartByNames("tail_R", "tail");
            UnitPart partElevL = FindPartByNames("elevator_L", "tail_L");
            UnitPart partElevR = FindPartByNames("elevator_R", "tail_R");
            enginePartL = FindPartByNames("engine_L", "fuselage_R");
            enginePartR = FindPartByNames("engine_R", "fuselage_R");
            wingRootPartL = partWingRootL ?? coreFuselagePart;
            wingRootPartR = partWingRootR ?? coreFuselagePart;

            void ConfigureDetachableThresholds(UnitPart p, float thresh)
            {
                if (p == null || coreNonDetachableParts.Contains(p)) return;
                FiPartStructuralThreshold?.SetValue(p, thresh);
                FiPartIntegrityThreshold?.SetValue(p, -100f);
                // Keep strong joints while healthy, cleanly snappable when structuralThreshold is crossed
                if (p is AeroPart ap && ap.Joints != null)
                {
                    foreach (PartJoint pj in ap.Joints)
                    {
                        if (pj == null) continue;
                        pj.breakForce = Mathf.Max(pj.breakForce, 250000f);
                        pj.breakTorque = Mathf.Max(pj.breakTorque, 250000f);
                        if (pj.joint != null)
                        {
                            pj.joint.breakForce = pj.breakForce * 10f;
                            pj.joint.breakTorque = pj.breakTorque * 10f;
                        }
                    }
                }
            }

            ConfigureDetachableThresholds(partNose, 15f);
            ConfigureDetachableThresholds(partWingOuterL, 18f);
            ConfigureDetachableThresholds(partWingOuterR, 18f);
            ConfigureDetachableThresholds(partWingInnerL, 8f);
            ConfigureDetachableThresholds(partWingInnerR, 8f);
            ConfigureDetachableThresholds(partAileronL, 20f);
            ConfigureDetachableThresholds(partAileronR, 20f);
            ConfigureDetachableThresholds(partFlapL, 18f);
            ConfigureDetachableThresholds(partFlapR, 18f);
            ConfigureDetachableThresholds(partTailL, 18f);
            ConfigureDetachableThresholds(partTailR, 18f);
            ConfigureDetachableThresholds(partElevL, 18f);
            ConfigureDetachableThresholds(partElevR, 18f);

            // Prevent engine nacelles from detaching entire rear half away from cockpit while tracking engine HP/fire
            if (enginePartL != null) coreNonDetachableParts.Add(enginePartL);
            if (enginePartR != null) coreNonDetachableParts.Add(enginePartR);

            Transform airframeRoot = Plugin.FindChildRecursive(visualRoot, "F-15E-airframe_0") ?? visualRoot;

            F15PIDamageNode BindZone(string objName, UnitPart linked, UnitPart parentStruct, bool isCore, bool canDetach, params string[] extraChildNames)
            {
                Transform t = Plugin.FindChildRecursive(visualRoot, objName);
                if (t == null) return null;

                var rends = new List<Renderer>(t.GetComponentsInChildren<Renderer>(true));
                foreach (string extra in extraChildNames)
                {
                    Transform et = Plugin.FindChildRecursive(visualRoot, extra);
                    if (et != null)
                    {
                        if (canDetach && !isCore && !et.IsChildOf(t))
                        {
                            // Keep outer wing pylon/rail moving cleanly with outer wing if torn off
                            et.SetParent(t, true);
                        }
                        rends.AddRange(et.GetComponentsInChildren<Renderer>(true));
                    }
                }

                F15PIDamageNode node = t.GetComponent<F15PIDamageNode>() ?? t.gameObject.AddComponent<F15PIDamageNode>();
                node.linkedPart = linked;
                node.parentStructuralPart = parentStruct;
                node.renderers = rends.ToArray();
                node.isCoreFuselage = isCore;
                node.canDetachVisual = canDetach && !isCore;
                node.CaptureOffsets();
                nodes.Add(node);
                return node;
            }

            F15PIDamageNode centerNode = BindZone("Airframe_CenterFuselage", coreFuselagePart, null, isCore: true, canDetach: false,
                "Airbrake_Dorsal", "Intake_Ramp_L", "Intake_Ramp_R", "Pylon_CFT_L_Upper_F", "Pylon_CFT_L_Upper_M", "Pylon_CFT_L_Upper_R",
                "Pylon_CFT_L_Lower_M", "Pylon_CFT_L_Lower_R", "Pylon_CFT_R_Upper_F", "Pylon_CFT_R_Upper_M", "Pylon_CFT_R_Upper_R",
                "Pylon_CFT_R_Lower_M", "Pylon_CFT_R_Lower_R");

            F15PIDamageNode noseNode = BindZone("Airframe_NoseRadome", partNose, coreFuselagePart, isCore: false, canDetach: true);
            F15PIDamageNode wingInL = BindZone("Airframe_WingInner_L", partWingInnerL, coreFuselagePart, isCore: false, canDetach: true,
                "Pylon_Wing_L_Main", "Pylon_Wing_L_Rail_In", "Pylon_Pod_L");
            F15PIDamageNode wingInR = BindZone("Airframe_WingInner_R", partWingInnerR, coreFuselagePart, isCore: false, canDetach: true,
                "Pylon_Wing_R_Main", "Pylon_Wing_R_Rail_In", "Pylon_Pod_R");
            F15PIDamageNode wingOutL = BindZone("Airframe_WingOuter_L", partWingOuterL, partWingInnerL, isCore: false, canDetach: true,
                "Pylon_Wing_L_Rail_Out");
            F15PIDamageNode wingOutR = BindZone("Airframe_WingOuter_R", partWingOuterR, partWingInnerR, isCore: false, canDetach: true,
                "Pylon_Wing_R_Rail_Out");
            BindZone("Aileron_L", partAileronL, partWingOuterL, isCore: false, canDetach: true);
            BindZone("Aileron_R", partAileronR, partWingOuterR, isCore: false, canDetach: true);
            BindZone("Flap_L", partFlapL, partWingInnerL, isCore: false, canDetach: true);
            BindZone("Flap_R", partFlapR, partWingInnerR, isCore: false, canDetach: true);
            F15PIDamageNode vtailL = BindZone("Airframe_VTail_L", partTailL, enginePartL ?? coreFuselagePart, isCore: false, canDetach: true, "Rudder_L");
            F15PIDamageNode vtailR = BindZone("Airframe_VTail_R", partTailR, enginePartR ?? coreFuselagePart, isCore: false, canDetach: true, "Rudder_R");
            BindZone("Stabilator_L", partElevL, enginePartL ?? coreFuselagePart, isCore: false, canDetach: true);
            BindZone("Stabilator_R", partElevR, enginePartR ?? coreFuselagePart, isCore: false, canDetach: true);
            BindZone("Airframe_EngineNacelle_L", enginePartL, coreFuselagePart, isCore: true, canDetach: false, "Engine_Tailpipe_L", "Nozzle_L");
            BindZone("Airframe_EngineNacelle_R", enginePartR, coreFuselagePart, isCore: true, canDetach: false, "Engine_Tailpipe_R", "Nozzle_R");

            // Create dark internal spar/bulkhead caps along the primary break seams
            Material capMat = CreateCharredCapMaterial();
            AttachBulkheadPair(centerNode, noseNode, "Cap_Radome", new Vector3(0f, 7.25f, 2.38f), new Vector3(0.68f, 0.04f, 0.72f), capMat, airframeRoot);
            AttachBulkheadPair(wingInL, wingOutL, "Cap_WingOuter_L", new Vector3(-3.70f, -2.55f, 2.66f), new Vector3(0.04f, 2.40f, 0.22f), capMat, airframeRoot);
            AttachBulkheadPair(wingInR, wingOutR, "Cap_WingOuter_R", new Vector3(3.70f, -2.55f, 2.66f), new Vector3(0.04f, 2.40f, 0.22f), capMat, airframeRoot);
            AttachBulkheadPair(centerNode, wingInL, "Cap_WingRoot_L", new Vector3(-2.05f, -1.65f, 2.66f), new Vector3(0.04f, 3.60f, 0.28f), capMat, airframeRoot);
            AttachBulkheadPair(centerNode, wingInR, "Cap_WingRoot_R", new Vector3(2.05f, -1.65f, 2.66f), new Vector3(0.04f, 3.60f, 0.28f), capMat, airframeRoot);
            AttachBulkheadPair(centerNode, vtailL, "Cap_VTail_L", new Vector3(-1.72f, -6.55f, 3.22f), new Vector3(0.14f, 2.35f, 0.04f), capMat, airframeRoot);
            AttachBulkheadPair(centerNode, vtailR, "Cap_VTail_R", new Vector3(1.72f, -6.55f, 3.22f), new Vector3(0.14f, 2.35f, 0.04f), capMat, airframeRoot);
        }

        private void AttachBulkheadPair(F15PIDamageNode stub, F15PIDamageNode det, string baseName, Vector3 blenderLocalPos, Vector3 blenderSize, Material capMat, Transform modelSpace)
        {
            if (det == null || modelSpace == null) return;
            Vector3 worldPos = modelSpace.TransformPoint(blenderLocalPos);
            Quaternion worldRot = modelSpace.rotation;

            if (stub != null)
                det.stubBulkheadCap = MakeCapBox(stub.transform, baseName + "_StubCap", worldPos, worldRot, blenderSize, capMat);
            det.selfBulkheadCap = MakeCapBox(det.transform, baseName + "_SelfCap", worldPos, worldRot, blenderSize, capMat);
        }

        private GameObject MakeCapBox(Transform parent, string capName, Vector3 worldPos, Quaternion worldRot, Vector3 localScale, Material mat)
        {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = capName;
            go.layer = aircraft.gameObject.layer;
            Collider col = go.GetComponent<Collider>();
            if (col != null) DestroyImmediate(col);
            go.transform.SetParent(parent, false);
            go.transform.position = worldPos;
            go.transform.rotation = worldRot;
            go.transform.localScale = localScale;
            Renderer r = go.GetComponent<Renderer>();
            if (r != null && mat != null) r.sharedMaterial = mat;
            go.SetActive(false);
            return go;
        }

        private static Material CreateCharredCapMaterial()
        {
            Shader urp = Plugin.UrpLitShader ?? Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            Material m = new Material(urp) { name = "F15PI_CharredBulkhead_Mat" };
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", new Color(0.12f, 0.11f, 0.10f, 1f));
            if (m.HasProperty("_Color")) m.SetColor("_Color", new Color(0.12f, 0.11f, 0.10f, 1f));
            if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", 0.35f);
            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", 0.12f);
            return m;
        }

        private void BuildEngineAndWingRootEmitters()
        {
            Transform airframeSpace = Plugin.FindChildRecursive(visualRoot, "F-15E-airframe_0") ?? visualRoot;
            _engineSmokeL = CreateEmitter(airframeSpace, "FX_EngineSmoke_L", new Vector3(-0.72f, -6.50f, 2.38f), isFire: false);
            _engineFireL  = CreateEmitter(airframeSpace, "FX_EngineFire_L",  new Vector3(-0.72f, -6.65f, 2.38f), isFire: true);
            _engineSmokeR = CreateEmitter(airframeSpace, "FX_EngineSmoke_R", new Vector3(0.72f, -6.50f, 2.38f),  isFire: false);
            _engineFireR  = CreateEmitter(airframeSpace, "FX_EngineFire_R",  new Vector3(0.72f, -6.65f, 2.38f),  isFire: true);
            _wingSmokeL   = CreateEmitter(airframeSpace, "FX_WingRootSmoke_L", new Vector3(-1.85f, -1.60f, 2.55f), isFire: false);
            _wingFireL    = CreateEmitter(airframeSpace, "FX_WingRootFire_L",  new Vector3(-1.85f, -1.60f, 2.55f), isFire: true);
            _wingSmokeR   = CreateEmitter(airframeSpace, "FX_WingRootSmoke_R", new Vector3(1.85f, -1.60f, 2.55f),  isFire: false);
            _wingFireR    = CreateEmitter(airframeSpace, "FX_WingRootFire_R",  new Vector3(1.85f, -1.60f, 2.55f),  isFire: true);
        }

        private ParticleSystem CreateEmitter(Transform parent, string name, Vector3 localPos, bool isFire)
        {
            GameObject go = new GameObject(name);
            go.layer = aircraft.gameObject.layer;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localRotation = Quaternion.identity;

            ParticleSystem ps = go.AddComponent<ParticleSystem>();
            var main = ps.main;
            main.playOnAwake = false;
            main.loop = true;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.startLifetime = isFire ? new ParticleSystem.MinMaxCurve(0.22f, 0.45f) : new ParticleSystem.MinMaxCurve(1.4f, 2.8f);
            main.startSpeed = isFire ? new ParticleSystem.MinMaxCurve(1.5f, 4.5f) : new ParticleSystem.MinMaxCurve(0.5f, 2.5f);
            main.startSize = isFire ? new ParticleSystem.MinMaxCurve(0.45f, 0.95f) : new ParticleSystem.MinMaxCurve(0.75f, 1.85f);
            main.startColor = isFire
                ? new ParticleSystem.MinMaxGradient(new Color(1.0f, 0.62f, 0.14f, 0.90f), new Color(1.0f, 0.28f, 0.04f, 0.85f))
                : new ParticleSystem.MinMaxGradient(new Color(0.18f, 0.18f, 0.18f, 0.65f), new Color(0.08f, 0.08f, 0.08f, 0.55f));
            main.gravityModifier = isFire ? -0.15f : -0.05f;
            main.maxParticles = isFire ? 90 : 180;

            var em = ps.emission;
            em.enabled = false;
            em.rateOverTime = 0f;

            var shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Sphere;
            shape.radius = isFire ? 0.24f : 0.35f;

            var colLife = ps.colorOverLifetime;
            colLife.enabled = true;
            Gradient g = new Gradient();
            if (isFire)
            {
                g.SetKeys(
                    new[] { new GradientColorKey(new Color(1f, 0.88f, 0.35f), 0f), new GradientColorKey(new Color(1f, 0.32f, 0.05f), 0.6f), new GradientColorKey(new Color(0.25f, 0.1f, 0.05f), 1f) },
                    new[] { new GradientAlphaKey(0.9f, 0f), new GradientAlphaKey(0.6f, 0.6f), new GradientAlphaKey(0f, 1f) });
            }
            else
            {
                g.SetKeys(
                    new[] { new GradientColorKey(new Color(0.16f, 0.16f, 0.16f), 0f), new GradientColorKey(new Color(0.26f, 0.26f, 0.26f), 1f) },
                    new[] { new GradientAlphaKey(0.65f, 0f), new GradientAlphaKey(0f, 1f) });
            }
            colLife.color = new ParticleSystem.MinMaxGradient(g);

            var sizeLife = ps.sizeOverLifetime;
            sizeLife.enabled = true;
            AnimationCurve sc = isFire
                ? AnimationCurve.EaseInOut(0f, 0.8f, 1f, 0.15f)
                : AnimationCurve.EaseInOut(0f, 0.55f, 1f, 2.4f);
            sizeLife.size = new ParticleSystem.MinMaxCurve(1f, sc);

            ParticleSystemRenderer psr = go.GetComponent<ParticleSystemRenderer>();
            if (psr != null)
            {
                psr.sharedMaterial = GetOrCreateSoftParticleMaterial();
                psr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                psr.receiveShadows = false;
            }
            return ps;
        }

        private static Material GetOrCreateSoftParticleMaterial()
        {
            if (_cachedParticleMat != null) return _cachedParticleMat;
            if (_cachedParticleTex == null)
            {
                const int N = 64;
                _cachedParticleTex = new Texture2D(N, N, TextureFormat.RGBA32, false);
                var cols = new Color32[N * N];
                for (int y = 0; y < N; y++)
                {
                    for (int x = 0; x < N; x++)
                    {
                        float dx = (x + 0.5f) / N * 2f - 1f;
                        float dy = (y + 0.5f) / N * 2f - 1f;
                        float r = Mathf.Sqrt(dx * dx + dy * dy);
                        float a = Mathf.Pow(Mathf.Clamp01(1f - r), 2.1f);
                        cols[y * N + x] = new Color32(255, 255, 255, (byte)(a * 255f));
                    }
                }
                _cachedParticleTex.SetPixels32(cols);
                _cachedParticleTex.Apply();
            }
            Shader sh = Shader.Find("Universal Render Pipeline/Particles/Unlit")
                     ?? Shader.Find("Particles/Standard Unlit")
                     ?? Shader.Find("Sprites/Default");
            _cachedParticleMat = new Material(sh) { name = "F15PI_DamageParticle_Mat" };
            if (_cachedParticleMat.HasProperty("_BaseMap")) _cachedParticleMat.SetTexture("_BaseMap", _cachedParticleTex);
            if (_cachedParticleMat.HasProperty("_MainTex")) _cachedParticleMat.SetTexture("_MainTex", _cachedParticleTex);
            if (_cachedParticleMat.HasProperty("_Surface")) _cachedParticleMat.SetFloat("_Surface", 1f);
            return _cachedParticleMat;
        }
    }
}
