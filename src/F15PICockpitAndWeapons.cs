using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NuclearOption.SavedMission;
using UnityEngine;

namespace F15PIPeregrineMod
{
    public class F15PICockpitAnimator : MonoBehaviour
    {
        private static readonly List<F15PICockpitAnimator> ActiveInstances = new List<F15PICockpitAnimator>();

        public Aircraft aircraft;
        public Cockpit cockpit;
        public Transform visualRoot;
        public Transform visContainer;
        public Pilot frontPilot;
        public Pilot wsoPilot;
        public GameObject wsoCrewRoot;
        public Vector3 baseEyeInVisContainer = new Vector3(0.0f, 3.78f, 5.12f);

        [SerializeField] private Transform _viewPoint;
        [SerializeField] private Vector3 _baseViewLocalCockpit;
        [SerializeField] private Vector3 _baseViewLocalAircraft;
        [SerializeField] private bool _hasBaseView;
        [SerializeField] private bool _initialized;
        private bool _showCameraTuner;
        private Rect _tunerRect = new Rect(24f, 110f, 330f, 255f);
        private float _baseCamFov = -1f;
        private bool _fovApplied;
        private readonly List<(Transform src, Transform dst)> _wsoBonePairs = new List<(Transform, Transform)>();
        private readonly List<Renderer> _frontPilotRenderers = new List<Renderer>();
        private readonly List<Renderer> _wsoRenderers = new List<Renderer>();

        private static readonly FieldInfo FiTacScreen = typeof(Cockpit).GetField("tacScreen", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiTacScreenRender = typeof(Cockpit).GetField("tacScreenRender", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiEngineSources = typeof(Cockpit).GetField("engineSources", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiPilotUnitPart = typeof(Pilot).GetField("unitPart", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        public static void SetPilotUnitPart(Pilot pilot, UnitPart up)
        {
            if (pilot == null || up == null || FiPilotUnitPart == null) return;
            try { FiPilotUnitPart.SetValue(pilot, up); } catch { }
        }

        public static void RefreshAllPilotViewpoints()
        {
            for (int i = ActiveInstances.Count - 1; i >= 0; i--)
            {
                F15PICockpitAnimator inst = ActiveInstances[i];
                if (inst == null)
                {
                    ActiveInstances.RemoveAt(i);
                    continue;
                }
                inst.ApplyPilotHeadOffset();
            }
        }

        private void OnEnable()
        {
            if (!ActiveInstances.Contains(this))
                ActiveInstances.Add(this);
        }

        private void OnDisable()
        {
            ActiveInstances.Remove(this);
            RestoreCameraFov();
        }

        private void OnDestroy()
        {
            ActiveInstances.Remove(this);
            RestoreCameraFov();
        }

        public void Setup(Aircraft ac, Cockpit cp, Transform visRoot, Transform visCont, Pilot pilot, GameObject wsoGo, List<(Transform, Transform)> bonePairs, Pilot rearPilot = null)
        {
            aircraft = ac;
            cockpit = cp;
            visualRoot = visRoot;
            visContainer = visCont;
            frontPilot = pilot;
            wsoCrewRoot = wsoGo;
            wsoPilot = rearPilot ?? (wsoGo != null ? wsoGo.GetComponent<Pilot>() : null);

            _wsoBonePairs.Clear();
            if (bonePairs != null) _wsoBonePairs.AddRange(bonePairs);

            CacheCrewRenderers();
            BindViewPoint();
            ApplyPilotHeadOffset();
            _initialized = true;
        }

        private static bool IsSeatRenderer(Renderer r)
        {
            if (r == null) return false;
            string n = r.gameObject.name.ToLowerInvariant();
            return n.Contains("seat") || n.Contains("eject") || n.Contains("chair") ||
                   n.Contains("cushion") || n.Contains("rail") || n.Contains("frame") ||
                   r.GetComponentInParent<EjectionSeat>(true) != null;
        }

        private void CacheCrewRenderers()
        {
            _frontPilotRenderers.Clear();
            if (frontPilot != null)
            {
                foreach (Renderer r in frontPilot.GetComponentsInChildren<Renderer>(true))
                {
                    if (r == null) continue;
                    if (IsSeatRenderer(r)) { r.enabled = false; r.forceRenderingOff = true; continue; }
                    if (r is SkinnedMeshRenderer || r == frontPilot.GetComponentInChildren<SkinnedMeshRenderer>(true))
                        _frontPilotRenderers.Add(r);
                }
            }
            _wsoRenderers.Clear();
            if (wsoCrewRoot != null)
            {
                foreach (Renderer r in wsoCrewRoot.GetComponentsInChildren<Renderer>(true))
                {
                    if (r == null) continue;
                    if (IsSeatRenderer(r)) { r.enabled = false; r.forceRenderingOff = true; continue; }
                    if (r is SkinnedMeshRenderer)
                        _wsoRenderers.Add(r);
                }
            }
        }

        private void Awake()
        {
            aircraft ??= GetComponent<Aircraft>() ?? GetComponentInParent<Aircraft>();
            cockpit ??= aircraft?.cockpit?.GetComponent<Cockpit>() ?? GetComponent<Cockpit>() ?? aircraft?.GetComponentInChildren<Cockpit>(true);
            visContainer ??= aircraft != null ? aircraft.transform.Find("F15PI_VisualRoot") : null;
            visualRoot ??= Plugin.FindChildRecursive(visContainer != null ? visContainer : (aircraft != null ? aircraft.transform : transform), "F15PI_Model");
            frontPilot ??= aircraft?.pilots?.FirstOrDefault(p => p != null);
            if (wsoCrewRoot == null && visContainer != null)
                wsoCrewRoot = visContainer.Find("F15PI_WSO_Crew")?.gameObject;
            wsoPilot ??= wsoCrewRoot != null ? wsoCrewRoot.GetComponent<Pilot>() : null;
            if (wsoPilot == null && aircraft?.pilots != null && aircraft.pilots.Length > 1)
                wsoPilot = aircraft.pilots[1];
            if (_wsoBonePairs.Count == 0 && frontPilot != null && wsoCrewRoot != null)
                F15PICockpitAndWeapons.MapCrewBonePairs(frontPilot.transform, wsoCrewRoot.transform, _wsoBonePairs);
            CacheCrewRenderers();
            BindViewPoint();
        }

        private void Update()
        {
            if (aircraft == null || !IsLocalActiveAircraft()) return;
            if (Input.GetKeyDown(KeyCode.F1))
                _showCameraTuner = !_showCameraTuner;
        }

        private bool IsLocalActiveAircraft()
        {
            try
            {
                return aircraft != null && !aircraft.disabled && GameManager.IsLocalAircraft(aircraft);
            }
            catch
            {
                return false;
            }
        }

        public void ApplyPilotHeadOffset()
        {
            if (aircraft == null) return;
            Transform vp = _viewPoint ?? aircraft.cockpitViewPoint;
            if (vp == null) return;
            Vector3 offset = new Vector3(
                Plugin.PilotHeadOffsetX != null ? Plugin.PilotHeadOffsetX.Value : 0f,
                Plugin.PilotHeadOffsetY != null ? Plugin.PilotHeadOffsetY.Value : 0f,
                Plugin.PilotHeadOffsetZ != null ? Plugin.PilotHeadOffsetZ.Value : 0f);
            if (_hasBaseView && vp.parent == aircraft.transform)
            {
                vp.localPosition = _baseViewLocalAircraft + offset;
                vp.localRotation = Quaternion.identity;
            }
            else if (_hasBaseView && cockpit != null && vp.parent == cockpit.transform)
            {
                vp.localPosition = _baseViewLocalCockpit + offset;
                vp.localRotation = Quaternion.identity;
            }
            else
            {
                Transform anchorSpace = visContainer != null ? visContainer : aircraft.transform;
                vp.position = anchorSpace.TransformPoint(baseEyeInVisContainer + offset);
                vp.rotation = aircraft.transform.rotation;
            }
        }

        private void LateUpdate()
        {
            if (aircraft == null) return;
            if (!_initialized)
            {
                BindViewPoint();
                _initialized = true;
            }
            // Keep first-person camera and front pilot locked to the core Aircraft rigidbody while intact
            if (!F15PIDamageController.IsAircraftEjected(aircraft) && !aircraft.disabled)
            {
                if (_viewPoint != null && _viewPoint.parent != aircraft.transform)
                    _viewPoint.SetParent(aircraft.transform, false);
                if (frontPilot != null && !frontPilot.ejected)
                {
                    Transform crewAnchor = visContainer != null ? visContainer : aircraft.transform;
                    if (frontPilot.transform.parent != crewAnchor)
                        frontPilot.transform.SetParent(crewAnchor, true);
                }
                if (wsoCrewRoot != null && (wsoPilot == null || !wsoPilot.ejected))
                {
                    Transform crewAnchor = visContainer != null ? visContainer : aircraft.transform;
                    if (wsoCrewRoot.transform.parent != crewAnchor)
                        wsoCrewRoot.transform.SetParent(crewAnchor, true);
                }
            }
            ApplyPilotHeadOffset();

            // Mirror front pilot seated pose onto rear WSO crew member while both remain in cockpit
            if ((frontPilot == null || !frontPilot.ejected) && (wsoPilot == null || !wsoPilot.ejected))
            {
                for (int i = 0; i < _wsoBonePairs.Count; i++)
                {
                    var pair = _wsoBonePairs[i];
                    if (pair.src != null && pair.dst != null)
                    {
                        pair.dst.localPosition = pair.src.localPosition;
                        pair.dst.localRotation = pair.src.localRotation;
                    }
                }
            }
            // Detect first-person cockpit view or menu preview cleanly so seated pilot & rear WSO meshes are hidden appropriately
            bool inFirstPerson = !aircraft.networked;
            Camera mainCam = Camera.main;
            if (!inFirstPerson && mainCam != null && _viewPoint != null && IsLocalActiveAircraft())
                inFirstPerson = (mainCam.transform.position - _viewPoint.position).sqrMagnitude < 0.25f ||
                                (SceneSingleton<CameraStateManager>.i != null &&
                                 SceneSingleton<CameraStateManager>.i.followingUnit == aircraft &&
                                 CameraStateManager.cameraMode == CameraMode.cockpit);

            bool frontEjected = frontPilot != null && frontPilot.ejected;
            for (int i = 0; i < _frontPilotRenderers.Count; i++)
            {
                Renderer pr = _frontPilotRenderers[i];
                if (pr == null) continue;
                bool wantVisible = !inFirstPerson && !frontEjected;
                if (pr.enabled != wantVisible) pr.enabled = wantVisible;
                pr.forceRenderingOff = !wantVisible;
            }
            bool wsoEjected = wsoPilot != null && wsoPilot.ejected;
            for (int i = 0; i < _wsoRenderers.Count; i++)
            {
                Renderer wr = _wsoRenderers[i];
                if (wr == null) continue;
                bool wantVisible = !inFirstPerson && !wsoEjected;
                if (wr.enabled != wantVisible) wr.enabled = wantVisible;
                wr.forceRenderingOff = !wantVisible;
            }

            if (inFirstPerson && mainCam != null && Plugin.CockpitFovOffset != null)
            {
                float fovDelta = Plugin.CockpitFovOffset.Value;
                if (Mathf.Abs(fovDelta) > 0.05f)
                {
                    if (!_fovApplied)
                    {
                        _baseCamFov = mainCam.fieldOfView;
                        _fovApplied = true;
                    }
                    mainCam.fieldOfView = Mathf.Clamp(_baseCamFov + fovDelta, 35f, 110f);
                }
                else
                {
                    RestoreCameraFov();
                }
            }
            else
            {
                RestoreCameraFov();
            }
        }

        private void RestoreCameraFov()
        {
            if (!_fovApplied) return;
            Camera mainCam = Camera.main;
            if (mainCam != null && _baseCamFov > 10f)
                mainCam.fieldOfView = _baseCamFov;
            _fovApplied = false;
        }

        private void OnGUI()
        {
            if (!_showCameraTuner || !IsLocalActiveAircraft()) return;
            _tunerRect = GUI.Window(151501, _tunerRect, DrawCameraTunerWindow, "F-15PI Cockpit Seat & FOV [F1]");
        }

        private void DrawCameraTunerWindow(int windowId)
        {
            GUI.DragWindow(new Rect(0f, 0f, _tunerRect.width, 22f));
            GUILayout.BeginVertical();

            float DrawAxis(string label, BepInEx.Configuration.ConfigEntry<float> cfg, float min, float max, float step)
            {
                float v = cfg != null ? cfg.Value : 0f;
                GUILayout.BeginHorizontal();
                GUILayout.Label($"{label}: {v:+0.000;-0.000;0.000}", GUILayout.Width(115f));
                if (GUILayout.Button("-", GUILayout.Width(24f))) v = Mathf.Clamp(v - step, min, max);
                v = GUILayout.HorizontalSlider(v, min, max);
                if (GUILayout.Button("+", GUILayout.Width(24f))) v = Mathf.Clamp(v + step, min, max);
                GUILayout.EndHorizontal();
                if (cfg != null && Mathf.Abs(v - cfg.Value) > 1e-4f) cfg.Value = v;
                return v;
            }

            DrawAxis("Seat X (L/R)", Plugin.PilotHeadOffsetX, -0.35f, 0.35f, 0.01f);
            DrawAxis("Seat Y (Dn/Up)", Plugin.PilotHeadOffsetY, -0.35f, 0.35f, 0.01f);
            DrawAxis("Seat Z (Aft/Fwd)", Plugin.PilotHeadOffsetZ, -0.45f, 0.45f, 0.01f);
            DrawAxis("FOV Delta (deg)", Plugin.CockpitFovOffset, -20f, 25f, 1f);

            GUILayout.Space(6f);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Reset"))
            {
                if (Plugin.PilotHeadOffsetX != null) Plugin.PilotHeadOffsetX.Value = 0f;
                if (Plugin.PilotHeadOffsetY != null) Plugin.PilotHeadOffsetY.Value = 0f;
                if (Plugin.PilotHeadOffsetZ != null) Plugin.PilotHeadOffsetZ.Value = 0f;
                if (Plugin.CockpitFovOffset != null) Plugin.CockpitFovOffset.Value = 0f;
                Plugin.Instance?.Config?.Save();
            }
            if (GUILayout.Button("Save & Close"))
            {
                Plugin.Instance?.Config?.Save();
                _showCameraTuner = false;
            }
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();
        }

        public void EnsureViewPointReady() => BindViewPoint();

        private void BindViewPoint()
        {
            if (aircraft == null) return;
            try
            {
                Transform anchorSpace = visContainer != null ? visContainer : aircraft.transform;
                // Lock CameraMount/ViewPoint strictly to core aircraft.transform (primary center-fuselage Rigidbody),
                // NEVER under donor cockpit.transform which unparents in SetComplexPhysics() or can detach on heavy hits.
                Transform vpParent = aircraft.transform;
                Transform existing = Plugin.FindChildRecursive(aircraft.transform, "F15PI_CockpitViewPoint")
                                  ?? (cockpit != null ? cockpit.transform.Find("F15PI_CockpitViewPoint") : null);

                Vector3 eyeWorld = anchorSpace.TransformPoint(baseEyeInVisContainer);
                if (_hasBaseView && vpParent != null)
                    eyeWorld = vpParent.TransformPoint(_baseViewLocalAircraft);

                if (existing != null)
                {
                    if (existing.parent != vpParent)
                        existing.SetParent(vpParent, false);
                    _viewPoint = existing;
                }
                else
                {
                    GameObject vp = new GameObject("F15PI_CockpitViewPoint");
                    vp.transform.SetParent(vpParent, false);
                    _viewPoint = vp.transform;
                }

                _viewPoint.localScale = Vector3.one;
                _viewPoint.position = eyeWorld;
                _viewPoint.rotation = aircraft.transform.rotation;
                if (!_hasBaseView)
                {
                    _baseViewLocalAircraft = aircraft.transform.InverseTransformPoint(eyeWorld);
                    _baseViewLocalCockpit = _baseViewLocalAircraft;
                    _hasBaseView = true;
                }
                _viewPoint.localPosition = _baseViewLocalAircraft;
                _viewPoint.localRotation = Quaternion.identity;

                if (aircraft.cockpitViewPoint != _viewPoint)
                    aircraft.cockpitViewPoint = _viewPoint;
            }
            catch { }
        }

        public static void SuppressDonorCockpitVisuals(Aircraft ac, Cockpit cp, Transform visRoot)
        {
            if (ac == null) return;
            try
            {
                if (cp != null)
                {
                    if (FiTacScreen?.GetValue(cp) is Component tsComp && tsComp != null)
                    {
                        foreach (Renderer r in tsComp.GetComponentsInChildren<Renderer>(true))
                        {
                            if (r == null) continue;
                            r.enabled = false;
                            r.forceRenderingOff = true;
                        }
                        foreach (Canvas cv in tsComp.GetComponentsInChildren<Canvas>(true))
                            if (cv != null) cv.enabled = false;
                        tsComp.gameObject.SetActive(false);
                    }
                    if (FiTacScreenRender?.GetValue(cp) is Renderer tsr && tsr != null && (visRoot == null || !tsr.transform.IsChildOf(visRoot)))
                    {
                        tsr.enabled = false;
                        tsr.forceRenderingOff = true;
                    }

                    // Disable donor cockpit panels/dots while keeping only external FlightHud overlay intact
                    foreach (Renderer r in cp.GetComponentsInChildren<Renderer>(true))
                    {
                        if (r == null) continue;
                        if (visRoot != null && r.transform.IsChildOf(visRoot)) continue;
                        if (r.GetComponentInParent<Pilot>() != null) continue;
                        if (r is ParticleSystemRenderer) continue;
                        r.enabled = false;
                        r.forceRenderingOff = true;
                    }
                    foreach (Light l in cp.GetComponentsInChildren<Light>(true))
                    {
                        if (l == null) continue;
                        if (visRoot != null && l.transform.IsChildOf(visRoot)) continue;
                        l.enabled = false;
                        l.intensity = 0f;
                    }
                    foreach (Canvas cv in cp.GetComponentsInChildren<Canvas>(true))
                    {
                        if (cv == null) continue;
                        if (visRoot != null && cv.transform.IsChildOf(visRoot)) continue;
                        cv.enabled = false;
                        cv.gameObject.SetActive(false);
                    }
                }
            }
            catch { }
        }
    }

    public static class F15PICockpitAndWeapons
    {
        private static string _lastSyncedLog;

        internal static void MapCrewBonePairs(Transform srcRoot, Transform dstRoot, List<(Transform, Transform)> pairs)
        {
            if (srcRoot == null || dstRoot == null || pairs == null) return;
            var dstMap = new Dictionary<string, Transform>(StringComparer.Ordinal);
            void IndexDst(Transform t, string path)
            {
                if (t == null) return;
                if (!dstMap.ContainsKey(path)) dstMap[path] = t;
                for (int i = 0; i < t.childCount; i++)
                {
                    Transform ch = t.GetChild(i);
                    IndexDst(ch, path + "/" + ch.name);
                }
            }
            IndexDst(dstRoot, "");

            void MatchSrc(Transform t, string path)
            {
                if (t == null) return;
                if (!string.IsNullOrEmpty(path) && dstMap.TryGetValue(path, out Transform dt))
                    pairs.Add((t, dt));
                for (int i = 0; i < t.childCount; i++)
                {
                    Transform ch = t.GetChild(i);
                    MatchSrc(ch, path + "/" + ch.name);
                }
            }
            MatchSrc(srcRoot, "");
        }

        public static void ConfigureCockpitAndMfd(Aircraft aircraft, Cockpit cockpit, GameObject donorPrefab)
        {
            if (aircraft == null) return;
            Transform visContainer = aircraft.transform.Find("F15PI_VisualRoot");
            Transform visRoot = Plugin.FindChildRecursive(visContainer != null ? visContainer : aircraft.transform, "F15PI_Model") ?? aircraft.transform;
            Transform seatAnchorSpace = visContainer != null ? visContainer : visRoot;

            // Measure donor Pilot eye offset before moving Pilot so eyes & helmet sit cleanly in F-15PI seats
            Pilot primaryPilot = aircraft.pilots != null ? aircraft.pilots.FirstOrDefault(p => p != null) : aircraft.GetComponentInChildren<Pilot>(true);
            GameObject wsoGo = null;
            var bonePairs = new List<(Transform, Transform)>();

            if (primaryPilot != null)
            {
                Transform donorVp = aircraft.cockpitViewPoint;
                Vector3 donorEyeFromPilot = donorVp != null
                    ? primaryPilot.transform.InverseTransformPoint(donorVp.position)
                    : new Vector3(0f, 0.72f, 0.08f);
                if (donorEyeFromPilot.sqrMagnitude < 0.01f || donorEyeFromPilot.sqrMagnitude > 2.25f)
                    donorEyeFromPilot = new Vector3(0f, 0.72f, 0.08f);

                Quaternion seatRot = aircraft.transform.rotation * Quaternion.Euler(-11f, 0f, 0f);
                Vector3 frontEyeTargetLocal = new Vector3(0f, 3.63f, 4.78f);
                Vector3 rearEyeTargetLocal  = new Vector3(0f, 3.62f, 3.18f); // -1.60m aft into Rear WSO Seat (z=3.00 / headrest z=3.11)

                Vector3 rotatedEyeDelta = seatRot * donorEyeFromPilot;
                // Reparent primary front Pilot directly under seatAnchorSpace (F15PI_VisualRoot on core aircraft.transform)
                // so donor cockpit unparenting/impacts never separate the pilot from the cockpit tub.
                if (primaryPilot.transform.parent != seatAnchorSpace)
                    primaryPilot.transform.SetParent(seatAnchorSpace, true);
                UnitPart corePart = aircraft.GetComponent<UnitPart>() ?? aircraft.cockpit;
                if (corePart != null)
                    F15PICockpitAnimator.SetPilotUnitPart(primaryPilot, corePart);
                primaryPilot.transform.rotation = seatRot;
                primaryPilot.transform.position = seatAnchorSpace.TransformPoint(frontEyeTargetLocal) - rotatedEyeDelta;

                int pilotEnabledCount = 0;
                foreach (Renderer pr in primaryPilot.GetComponentsInChildren<Renderer>(true))
                {
                    if (pr == null) continue;
                    string pn = pr.gameObject.name.ToLowerInvariant();
                    if (pn.Contains("seat") || pn.Contains("eject") || pn.Contains("chair") || pn.Contains("cushion") || pn.Contains("rail") || pn.Contains("frame") || pr.GetComponentInParent<EjectionSeat>(true) != null)
                    {
                        pr.enabled = false;
                        pr.forceRenderingOff = true;
                        continue;
                    }
                    if (pr is SkinnedMeshRenderer || pr == primaryPilot.GetComponentInChildren<SkinnedMeshRenderer>(true))
                    {
                        pr.enabled = true;
                        pr.forceRenderingOff = false;
                        pilotEnabledCount++;
                    }
                }

                // Clone seated rear WSO Pilot component into rear cockpit seat for dual-seat sequential ejection & ground bailout
                Transform oldWso = seatAnchorSpace.Find("F15PI_WSO_Crew");
                if (oldWso != null) UnityEngine.Object.DestroyImmediate(oldWso.gameObject);

                wsoGo = UnityEngine.Object.Instantiate(primaryPilot.gameObject, seatAnchorSpace, false);
                wsoGo.name = "F15PI_WSO_Crew";
                wsoGo.transform.rotation = seatRot;
                wsoGo.transform.position = seatAnchorSpace.TransformPoint(rearEyeTargetLocal) - rotatedEyeDelta;
                foreach (Transform wt in wsoGo.GetComponentsInChildren<Transform>(true))
                    wt.gameObject.layer = aircraft.gameObject.layer;

                Pilot wsoPilot = wsoGo.GetComponent<Pilot>();
                foreach (Collider col in wsoGo.GetComponentsInChildren<Collider>(true))
                {
                    if (wsoPilot != null && col == wsoPilot.pilotCollider) col.enabled = false;
                    else UnityEngine.Object.DestroyImmediate(col);
                }
                foreach (Rigidbody rb in wsoGo.GetComponentsInChildren<Rigidbody>(true)) UnityEngine.Object.DestroyImmediate(rb);
                foreach (Joint j in wsoGo.GetComponentsInChildren<Joint>(true)) UnityEngine.Object.DestroyImmediate(j);
                foreach (AudioSource au in wsoGo.GetComponentsInChildren<AudioSource>(true)) UnityEngine.Object.DestroyImmediate(au);
                foreach (MonoBehaviour mb in wsoGo.GetComponentsInChildren<MonoBehaviour>(true))
                {
                    if (mb is Pilot) continue;
                    UnityEngine.Object.DestroyImmediate(mb);
                }

                if (wsoPilot != null)
                {
                    primaryPilot.AssignPilotNumber(0);
                    primaryPilot.exitDirection = Pilot.ExitDirection.Left;
                    wsoPilot.aircraft = aircraft;
                    wsoPilot.AssignPilotNumber(1);
                    wsoPilot.exitDirection = Pilot.ExitDirection.Right;
                    if (corePart != null)
                        F15PICockpitAnimator.SetPilotUnitPart(wsoPilot, corePart);
                    aircraft.pilots = new Pilot[] { primaryPilot, wsoPilot };
                }

                int wsoEnabledCount = 0;
                foreach (Renderer wr in wsoGo.GetComponentsInChildren<Renderer>(true))
                {
                    if (wr == null) continue;
                    string wn = wr.gameObject.name.ToLowerInvariant();
                    if (wn.Contains("seat") || wn.Contains("eject") || wn.Contains("chair") || wn.Contains("cushion") || wn.Contains("rail") || wn.Contains("frame") || !(wr is SkinnedMeshRenderer))
                    {
                        wr.enabled = false;
                        wr.forceRenderingOff = true;
                        continue;
                    }
                    wr.enabled = true;
                    wr.forceRenderingOff = false;
                    wsoEnabledCount++;
                }

                MapCrewBonePairs(primaryPilot.transform, wsoGo.transform, bonePairs);

                Vector3 pRootLoc = aircraft.transform.InverseTransformPoint(primaryPilot.transform.position);
                Vector3 wRootLoc = aircraft.transform.InverseTransformPoint(wsoGo.transform.position);
                Plugin.Log?.LogInfo(
                    $"[F15PI Crew] Dual-crew registered (pilots={aircraft.pilots?.Length ?? 0}): Front Pilot pos={pRootLoc:F3} (renderers={pilotEnabledCount}), Rear WSO 'F15PI_WSO_Crew' pos={wRootLoc:F3} (renderers={wsoEnabledCount}, bones={bonePairs.Count}).");
            }

            F15PICockpitAnimator.SuppressDonorCockpitVisuals(aircraft, cockpit, visRoot);

            // Place F15PICockpitAnimator on aircraft.gameObject (just like GripenCockpitAnimator) so SetComplexPhysics()
            // un-parenting cockpit.transform never detaches it from aircraft, with eye behind F15E_WAD_Screen & HUD.
            F15PICockpitAnimator anim = aircraft.GetComponent<F15PICockpitAnimator>() ?? aircraft.gameObject.AddComponent<F15PICockpitAnimator>();
            anim.Setup(aircraft, cockpit, visRoot, visContainer, primaryPilot, wsoGo, bonePairs, wsoGo != null ? wsoGo.GetComponent<Pilot>() : null);

            // Locate F15E_WAD_Screen and attach F15PIPanoramaMfd
            Transform wadScreen = Plugin.FindChildRecursive(visRoot, "F15E_WAD_Screen");
            if (wadScreen != null)
            {
                MeshRenderer mr = wadScreen.GetComponent<MeshRenderer>();
                Material screenMat = mr != null ? mr.sharedMaterial : null;

                F15PIPanoramaMfd mfd = aircraft.GetComponent<F15PIPanoramaMfd>() ?? aircraft.gameObject.AddComponent<F15PIPanoramaMfd>();
                mfd.aircraft = aircraft;
                mfd.mfdScreen = wadScreen;
                mfd.visualRoot = visRoot;
                mfd.donorScreenMat = screenMat;
            }
        }

        public const string JeffMountKey = "AN_ALQ_255_JEFF";
        private static WeaponMount _jeffMount;
        private static GameObject _jeffPrefabHolder;
        private static GameObject _jeffPodPrefab;

        public static WeaponMount EnsureJeffWeaponMount(Encyclopedia enc, GameObject donorPrefab)
        {
            try
            {
                if (_jeffMount == null)
                {
                    if (_jeffPrefabHolder == null)
                    {
                        _jeffPrefabHolder = new GameObject("F15PI_JEFF_PrefabHolder");
                        _jeffPrefabHolder.SetActive(false);
                        UnityEngine.Object.DontDestroyOnLoad(_jeffPrefabHolder);
                    }

                    _jeffPodPrefab = new GameObject("F15PI_JEFF_Pod_Prefab");
                    _jeffPodPrefab.transform.SetParent(_jeffPrefabHolder.transform, false);

                    if (Plugin.JeffPodVisualPrefab != null)
                    {
                        GameObject meshClone = UnityEngine.Object.Instantiate(Plugin.JeffPodVisualPrefab, _jeffPodPrefab.transform, false);
                        meshClone.name = "F15PI_JEFF_EW_Pod";
                        meshClone.transform.localPosition = Vector3.zero;
                        meshClone.transform.localRotation = Quaternion.identity;
                        meshClone.transform.localScale = Vector3.one;
                        Plugin.UpgradeMaterialsToUrp(meshClone.transform, donorPrefab);
                        foreach (Renderer r in meshClone.GetComponentsInChildren<Renderer>(true))
                        {
                            r.enabled = true;
                            r.forceRenderingOff = false;
                        }
                    }

                    if (Plugin.FindChildRecursive(_jeffPodPrefab.transform, "JEFF_BOL_EjectPort") == null)
                    {
                        GameObject ejTfGo = new GameObject("JEFF_BOL_EjectPort");
                        ejTfGo.transform.SetParent(_jeffPodPrefab.transform, false);
                        ejTfGo.transform.localPosition = new Vector3(0f, -0.14f, -1.18f);
                        ejTfGo.transform.localRotation = Quaternion.Euler(20f, 165f, 0f);
                    }

                    JammingPod donorJamPod = null;
                    if (enc?.weaponMounts != null)
                    {
                        foreach (WeaponMount wm in enc.weaponMounts)
                        {
                            if (wm?.prefab == null) continue;
                            JammingPod jp = wm.prefab.GetComponentInChildren<JammingPod>(true);
                            if (jp != null) { donorJamPod = jp; break; }
                        }
                    }

                    WeaponInfo jeffInfo = donorJamPod != null && donorJamPod.info != null
                        ? UnityEngine.Object.Instantiate(donorJamPod.info)
                        : ScriptableObject.CreateInstance<WeaponInfo>();
                    jeffInfo.name = "F15PI_JEFF_WeaponInfo";
                    jeffInfo.weaponName = "AN/ALQ-255 JEFF";
                    jeffInfo.shortName = "JEFF EW Pod";
                    jeffInfo.description = "Self-contained wideband DRFM electronic warfare pod engineered for the F-15PI Peregrine, projecting an active jamming field to disrupt enemy fire-control radars and break incoming radar-guided missile locks.";
                    if (Plugin.JeffWeaponIconSprite != null)
                        jeffInfo.weaponIcon = Plugin.JeffWeaponIconSprite;
                    jeffInfo.jammer = true;
                    jeffInfo.energy = true;
                    jeffInfo.gun = false;
                    jeffInfo.missile = false;
                    jeffInfo.bomb = false;
                    jeffInfo.weaponPrefab = null;
                    jeffInfo.dragCoef = 0.008f;

                    _jeffPodPrefab.SetActive(true);

                    _jeffMount = ScriptableObject.CreateInstance<WeaponMount>();
                    _jeffMount.name = JeffMountKey;
                    _jeffMount.jsonKey = JeffMountKey;
                    _jeffMount.mountName = "JEFF EW Pod";
                    _jeffMount.info = jeffInfo;
                    _jeffMount.prefab = _jeffPodPrefab;
                    _jeffMount.ammo = 1;
                    _jeffMount.countermeasure = false;
                    _jeffMount.colorable = false;
                    _jeffMount.GearSafety = false;
                    _jeffMount.GroundSafety = false;
                    _jeffMount.emptyCost = 2.5f;
                    _jeffMount.emptyMass = 65f;
                    _jeffMount.mass = 65f;
                    _jeffMount.emptyDrag = 0.008f;
                    _jeffMount.drag = 0.008f;
                    _jeffMount.emptyRCS = 0.002f;
                    _jeffMount.RCS = 0.002f;
                    UnityEngine.Object.DontDestroyOnLoad(_jeffMount);

                    Plugin.Log?.LogInfo($"[F15PI JEFF] Registered '{_jeffMount.info.weaponName}' / '{_jeffMount.mountName}' ({JeffMountKey}) for Pylon_Pod_R (hasMesh={Plugin.JeffPodVisualPrefab != null}, hasIcon={Plugin.JeffWeaponIconSprite != null}).");
                }

                if (enc != null)
                {
                    if (enc.weaponMounts != null && !enc.weaponMounts.Contains(_jeffMount))
                        enc.weaponMounts.Add(_jeffMount);
                    if (Encyclopedia.WeaponLookup != null && !Encyclopedia.WeaponLookup.ContainsKey(JeffMountKey))
                        Encyclopedia.WeaponLookup[JeffMountKey] = _jeffMount;
                    if (enc.IndexLookup != null && !enc.IndexLookup.Contains(_jeffMount))
                    {
                        ((INetworkDefinition)_jeffMount).LookupIndex = enc.IndexLookup.Count;
                        enc.IndexLookup.Add(_jeffMount);
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[F15PI JEFF] EnsureJeffWeaponMount warning: {ex.Message}");
            }
            return _jeffMount;
        }

        public static void ConfigureWeaponsAndPylons(Aircraft aircraft, AircraftDefinition peregrineDef, AircraftDefinition donorDef, Encyclopedia enc)
        {
            if (aircraft == null) return;
            WeaponManager wm = aircraft.GetComponentInChildren<WeaponManager>(true);
            if (wm == null) return;

            Transform visRoot = Plugin.FindChildRecursive(aircraft.transform, "F15PI_Model") ?? aircraft.transform;

            // Create rigid (1,1,1) HardpointMounts container on aircraft root
            Transform existingMounts = aircraft.transform.Find("F15PI_HardpointMounts");
            if (existingMounts != null)
                UnityEngine.Object.DestroyImmediate(existingMounts.gameObject);

            GameObject mountsContainer = new GameObject("F15PI_HardpointMounts");
            mountsContainer.transform.SetParent(aircraft.transform, false);
            mountsContainer.transform.localPosition = Vector3.zero;
            mountsContainer.transform.localRotation = Quaternion.identity;
            mountsContainer.transform.localScale = Vector3.one;

            HardpointSet[] origSets = wm.hardpointSets ?? Array.Empty<HardpointSet>();
            var reusableHardpoints = new List<Hardpoint>();
            HardpointSet gunSet = null;
            var donorExternalSets = new List<HardpointSet>();

            foreach (HardpointSet hs in origSets)
            {
                if (hs == null) continue;
                if (IsGunHardpointSet(hs))
                {
                    if (gunSet == null) gunSet = hs;
                }
                else
                {
                    donorExternalSets.Add(hs);
                    if (hs.hardpoints != null)
                    {
                        foreach (Hardpoint hp in hs.hardpoints)
                            if (hp != null) reusableHardpoints.Add(hp);
                    }
                }
            }

            // Re-anchor internal M61A1 Vulcan 20mm gun muzzle onto exact 6-barrel rotary port center on starboard upper fairing
            // Blender (1.73828, 1.83458, 2.79354) -> Unity root local (1.73828, 2.79354, 1.83458), straight +Z forward bore
            GameObject muzzleGo = new GameObject("F15PI_M61A1_Muzzle");
            muzzleGo.transform.SetParent(mountsContainer.transform, false);
            Transform attachMuzzleT = Plugin.FindChildRecursive(visRoot, "M61A1_Muzzle");
            Vector3 muzzleLocalPos = new Vector3(1.73828f, 2.79354f, 1.83458f);
            Quaternion muzzleLocalRot = Quaternion.identity;
            if (attachMuzzleT != null)
            {
                muzzleLocalPos = aircraft.transform.InverseTransformPoint(attachMuzzleT.position);
                Quaternion relRot = Quaternion.Inverse(aircraft.transform.rotation) * attachMuzzleT.rotation;
                Vector3 fwdChk = relRot * Vector3.forward;
                Vector3 upChk = relRot * Vector3.up;
                if (Mathf.Abs(upChk.z) > 0.8f && Mathf.Abs(fwdChk.z) < 0.4f)
                    relRot = Quaternion.LookRotation(upChk, fwdChk);
                if ((relRot * Vector3.forward).z > 0.9f)
                    muzzleLocalRot = relRot;
            }
            muzzleGo.transform.localPosition = muzzleLocalPos;
            muzzleGo.transform.localRotation = muzzleLocalRot;
            muzzleGo.transform.localScale = Vector3.one;
            BindCannonMuzzle(aircraft.gameObject, muzzleGo.transform);

            if (gunSet != null)
            {
                gunSet.name = "M61A1 Vulcan 20mm";
                if (gunSet.hardpoints != null)
                {
                    foreach (Hardpoint ghp in gunSet.hardpoints)
                    {
                        if (ghp == null) continue;
                        ghp.transform = muzzleGo.transform;
                        ghp.bayDoors = Array.Empty<BayDoor>();
                        ghp.doorOpenDuration = 0f;
                    }
                }
            }

            List<WeaponMount> allDonorMounts = new List<WeaponMount>();
            foreach (HardpointSet ds in donorExternalSets)
            {
                if (ds?.weaponOptions == null) continue;
                foreach (WeaponMount opt in ds.weaponOptions)
                    AddUnique(opt, allDonorMounts);
            }

            // Classify available mounts strictly by realistic per-station capacity (no overcrowded x3/x4 clusters on pylons)
            var podNavOpts = new List<WeaponMount>();
            var podTgpOpts = new List<WeaponMount>();
            var aamSingleOpts = new List<WeaponMount>();
            var cftSingleOpts = new List<WeaponMount>();
            var wingMainOpts = new List<WeaponMount>(); // 1-2 store capacity max

            void ClassifyMount(WeaponMount m)
            {
                if (m == null || !m.IsAllowed(false) || m.turret || m.Cargo || m.Troops || m.GunAmmo) return;
                if (IsInternalBayOnly(m) || IsExcludedOversized(m)) return;
                if (m.info != null && m.info.gun) return;

                int ammoCount = GetMountAmmoCount(m);
                if (IsTargetingPod(m) && ammoCount <= 1 && !IsMultiRackOrCluster(m))
                {
                    AddUnique(m, podTgpOpts);
                    return;
                }
                if ((IsNavPod(m) || IsEcmPod(m)) && ammoCount <= 1 && !IsMultiRackOrCluster(m))
                {
                    AddUnique(m, podNavOpts);
                    if (podTgpOpts.Count == 0 || !GetSearchText(m).Contains("ecm"))
                        AddUnique(m, podTgpOpts);
                    return;
                }

                // Single-store capacity (ammo == 1, no multi-racks) for CFT stations and wing side rails
                if (ammoCount == 1 && !IsMultiRackOrCluster(m))
                {
                    if (IsAirToAirMissile(m))
                        AddUnique(m, aamSingleOpts);
                    AddUnique(m, cftSingleOpts);
                    AddUnique(m, wingMainOpts);
                }
                // Twin-capacity max (<= 2 stores, never triple/quad/x6) allowed on underwing main pylons
                else if (ammoCount <= 2 && !IsTripleOrMoreRack(m))
                {
                    AddUnique(m, wingMainOpts);
                }
            }

            if (enc?.weaponMounts != null)
            {
                foreach (WeaponMount m in enc.weaponMounts)
                    ClassifyMount(m);
            }
            foreach (WeaponMount m in allDonorMounts)
                ClassifyMount(m);

            // Clear all generic donor/TGP/Nav/ECM options from Chin Pod L & Chin Pod R:
            // Pylon_Pod_L stays completely empty (0 weapons), Pylon_Pod_R receives ONLY AN/ALQ-255 JEFF EW Pod.
            podNavOpts.Clear();
            podTgpOpts.Clear();
            WeaponMount jeffMount = EnsureJeffWeaponMount(enc, donorDef?.unitPrefab);
            if (jeffMount != null)
                podTgpOpts.Add(jeffMount);

            if (aircraft.GetComponent<F15PIJeffEWController>() == null)
                aircraft.gameObject.AddComponent<F15PIJeffEWController>();

            // Bind all 18 external pylons to a forward-mid fuselage UnitPart near CG (never aft donor bay/tail parts)
            UnitPart defaultPart = aircraft.GetComponentsInChildren<UnitPart>(true)
                .Where(u => u != null)
                .OrderBy(u =>
                {
                    float pz = aircraft.transform.InverseTransformPoint(u.transform.position).z;
                    string un = u.name.ToLowerInvariant();
                    bool aftOrWing = un.Contains("tail") || un.Contains("engine") || un.Contains("nozzle") ||
                                     un.Contains("rudder") || un.Contains("elev") || un.Contains("stab") || un.Contains("wing");
                    return (aftOrWing ? 100f : 0f) + Mathf.Abs(pz - 0.50f);
                })
                .FirstOrDefault();

            int hpIdx = 0;
            Hardpoint MakeMount(string attachNodeName)
            {
                Hardpoint hp = (hpIdx < reusableHardpoints.Count && reusableHardpoints[hpIdx] != null)
                    ? reusableHardpoints[hpIdx]
                    : new Hardpoint { part = defaultPart };

                if (defaultPart != null) hp.part = defaultPart;
                ClearDonorAdapters(hp);

                Transform attachT = Plugin.FindChildRecursive(visRoot, attachNodeName);
                GameObject mountGo = new GameObject(attachNodeName);
                mountGo.transform.SetParent(mountsContainer.transform, false);
                GetFallbackMountSpec(attachNodeName, out Vector3 fallbackPos, out Quaternion fallbackRot);

                if (attachT != null)
                {
                    mountGo.transform.localPosition = aircraft.transform.InverseTransformPoint(attachT.position);
                    Quaternion relRot = Quaternion.Inverse(aircraft.transform.rotation) * attachT.rotation;
                    Vector3 fwdChk = relRot * Vector3.forward;
                    Vector3 upChk = relRot * Vector3.up;
                    // Guard in case pre-conversion Blender axes (up=fwd, fwd=up) remain on an unbuilt node
                    if (Mathf.Abs(upChk.z) > 0.8f && Mathf.Abs(fwdChk.z) < 0.4f)
                        relRot = Quaternion.LookRotation(upChk, fwdChk);
                    mountGo.transform.localRotation = (relRot * Vector3.forward).z > 0.7f ? relRot : fallbackRot;
                }
                else
                {
                    mountGo.transform.localPosition = fallbackPos;
                    mountGo.transform.localRotation = fallbackRot;
                }
                mountGo.transform.localScale = Vector3.one;

                Vector3 eu = NormalizeSignedEuler(mountGo.transform.localEulerAngles);
                Plugin.Log?.LogInfo(
                    $"[F15PI Pylon] {attachNodeName,-28} pos=({mountGo.transform.localPosition.x:F4}, {mountGo.transform.localPosition.y:F4}, {mountGo.transform.localPosition.z:F4}) " +
                    $"rot=({eu.x:F2}, {eu.y:F2}, {eu.z:F2})");

                hp.transform = mountGo.transform;
                hp.bayDoors = Array.Empty<BayDoor>();
                hp.doorOpenDuration = 0f;
                hp.BuiltInWeapons = Array.Empty<Weapon>();
                hp.BuiltInTurrets = Array.Empty<Turret>();
                hp.HardpointIndex = hpIdx;
                hpIdx++;
                return hp;
            }

            // All 18 F-15PI Flush Hardpoints matching exact Mount_Pylon_* coordinates:
            // 2 Chin Pod Stations (capacity 1 each)
            Hardpoint hpPodL = MakeMount("Mount_Pylon_Pod_L");
            Hardpoint hpPodR = MakeMount("Mount_Pylon_Pod_R");
            // 10 CFT Stations (6 Upper F/M/R + 4 Lower M/R, single-store capacity 1 each)
            Hardpoint hpCftUL_F = MakeMount("Mount_Pylon_CFT_L_Upper_F");
            Hardpoint hpCftUR_F = MakeMount("Mount_Pylon_CFT_R_Upper_F");
            Hardpoint hpCftUL_M = MakeMount("Mount_Pylon_CFT_L_Upper_M");
            Hardpoint hpCftUR_M = MakeMount("Mount_Pylon_CFT_R_Upper_M");
            Hardpoint hpCftUL_R = MakeMount("Mount_Pylon_CFT_L_Upper_R");
            Hardpoint hpCftUR_R = MakeMount("Mount_Pylon_CFT_R_Upper_R");
            Hardpoint hpCftLL_M = MakeMount("Mount_Pylon_CFT_L_Lower_M");
            Hardpoint hpCftLR_M = MakeMount("Mount_Pylon_CFT_R_Lower_M");
            Hardpoint hpCftLL_R = MakeMount("Mount_Pylon_CFT_L_Lower_R");
            Hardpoint hpCftLR_R = MakeMount("Mount_Pylon_CFT_R_Lower_R");
            // 6 Underwing Stations (Main Heavy 1-2 capacity + Dual Single-AAM Launch Rails L/R Inboard & Outboard)
            Hardpoint hpWingL_Main    = MakeMount("Mount_Pylon_Wing_L_Main");
            Hardpoint hpWingR_Main    = MakeMount("Mount_Pylon_Wing_R_Main");
            Hardpoint hpWingL_RailIn  = MakeMount("Mount_Pylon_Wing_L_Rail_In");
            Hardpoint hpWingR_RailIn  = MakeMount("Mount_Pylon_Wing_R_Rail_In");
            Hardpoint hpWingL_RailOut = MakeMount("Mount_Pylon_Wing_L_Rail_Out");
            Hardpoint hpWingR_RailOut = MakeMount("Mount_Pylon_Wing_R_Rail_Out");

            var sets = new List<HardpointSet>();
            if (gunSet != null) sets.Add(gunSet);

            sets.Add(new HardpointSet { name = "Chin Pod L [Empty] (1)",          precludingHardpointSets = new List<byte>(), weaponOptions = new List<WeaponMount>(podNavOpts),     hardpoints = new List<Hardpoint> { hpPodL } });
            sets.Add(new HardpointSet { name = "Chin Pod R [JEFF EW Pod] (2)",    precludingHardpointSets = new List<byte>(), weaponOptions = new List<WeaponMount>(podTgpOpts),     hardpoints = new List<Hardpoint> { hpPodR } });
            sets.Add(new HardpointSet { name = "CFT Upper Fwd (3-4)",       precludingHardpointSets = new List<byte>(), weaponOptions = new List<WeaponMount>(cftSingleOpts),  hardpoints = new List<Hardpoint> { hpCftUL_F, hpCftUR_F } });
            sets.Add(new HardpointSet { name = "CFT Upper Mid (5-6)",       precludingHardpointSets = new List<byte>(), weaponOptions = new List<WeaponMount>(cftSingleOpts),  hardpoints = new List<Hardpoint> { hpCftUL_M, hpCftUR_M } });
            sets.Add(new HardpointSet { name = "CFT Upper Aft (7-8)",       precludingHardpointSets = new List<byte>(), weaponOptions = new List<WeaponMount>(cftSingleOpts),  hardpoints = new List<Hardpoint> { hpCftUL_R, hpCftUR_R } });
            sets.Add(new HardpointSet { name = "CFT Lower Mid (9-10)",      precludingHardpointSets = new List<byte>(), weaponOptions = new List<WeaponMount>(cftSingleOpts),  hardpoints = new List<Hardpoint> { hpCftLL_M, hpCftLR_M } });
            sets.Add(new HardpointSet { name = "CFT Lower Aft (11-12)",     precludingHardpointSets = new List<byte>(), weaponOptions = new List<WeaponMount>(cftSingleOpts),  hardpoints = new List<Hardpoint> { hpCftLL_R, hpCftLR_R } });
            sets.Add(new HardpointSet { name = "Wing Main Pylons (13-14)",  precludingHardpointSets = new List<byte>(), weaponOptions = new List<WeaponMount>(wingMainOpts),   hardpoints = new List<Hardpoint> { hpWingL_Main, hpWingR_Main } });
            sets.Add(new HardpointSet { name = "Wing Rails Inbd (15-16)",   precludingHardpointSets = new List<byte>(), weaponOptions = new List<WeaponMount>(aamSingleOpts),  hardpoints = new List<Hardpoint> { hpWingL_RailIn, hpWingR_RailIn } });
            sets.Add(new HardpointSet { name = "Wing Rails Outbd (17-18)",  precludingHardpointSets = new List<byte>(), weaponOptions = new List<WeaponMount>(aamSingleOpts),  hardpoints = new List<Hardpoint> { hpWingL_RailOut, hpWingR_RailOut } });

            wm.hardpointSets = sets.ToArray();

            // Clear unused donor internal bays and hide all BayDoors
            var keptHps = new HashSet<Hardpoint>(sets.Where(s => s?.hardpoints != null).SelectMany(s => s.hardpoints));
            foreach (HardpointSet oldSet in origSets)
            {
                if (oldSet?.hardpoints == null) continue;
                foreach (Hardpoint oldHp in oldSet.hardpoints)
                {
                    if (oldHp == null || keptHps.Contains(oldHp)) continue;
                    ClearDonorAdapters(oldHp);
                    oldHp.bayDoors = Array.Empty<BayDoor>();
                    oldHp.BuiltInWeapons = Array.Empty<Weapon>();
                    oldHp.BuiltInTurrets = Array.Empty<Turret>();
                }
            }
            foreach (BayDoor bd in aircraft.GetComponentsInChildren<BayDoor>(true))
                if (bd != null) bd.enabled = false;

            BuildDefaultPeregrineLoadouts(aircraft, wm, peregrineDef, donorDef, gunSet, podNavOpts, podTgpOpts, aamSingleOpts, cftSingleOpts, wingMainOpts);

            Plugin.Log?.LogInfo(
                $"[F15PI Weapons] Configured M61A1 + 18 Flush Hardpoints across {wm.hardpointSets.Length} sets " +
                $"(podNav={podNavOpts.Count}, podTgp={podTgpOpts.Count}, cftSingle={cftSingleOpts.Count}, wingMain={wingMainOpts.Count}, railSingleAam={aamSingleOpts.Count}).");
        }

        public static void SyncDonorWeaponsToPeregrine(Encyclopedia enc, AircraftDefinition peregrineDef, AircraftDefinition donorDef)
        {
            if (enc == null || peregrineDef?.unitPrefab == null) return;
            try
            {
                WeaponManager wm = peregrineDef.unitPrefab.GetComponentInChildren<WeaponManager>(true);
                if (wm?.hardpointSets == null) return;

                WeaponMount jeffMount = EnsureJeffWeaponMount(enc, donorDef?.unitPrefab);
                int removed = 0;
                foreach (HardpointSet hs in wm.hardpointSets)
                {
                    if (hs?.weaponOptions == null || IsGunHardpointSet(hs)) continue;
                    string sn = (hs.name ?? "").ToLowerInvariant();
                    if (sn.Contains("pod l"))
                    {
                        removed += hs.weaponOptions.Count;
                        hs.weaponOptions.Clear();
                    }
                    else if (sn.Contains("pod r") || sn.Contains("pod"))
                    {
                        int prev = hs.weaponOptions.Count;
                        hs.weaponOptions.Clear();
                        if (jeffMount != null)
                            hs.weaponOptions.Add(jeffMount);
                        removed += Math.Max(0, prev - hs.weaponOptions.Count);
                    }
                    else if (sn.Contains("cft"))
                    {
                        removed += hs.weaponOptions.RemoveAll(m => m != null && (GetMountAmmoCount(m) != 1 || IsMultiRackOrCluster(m)));
                    }
                    else if (sn.Contains("rail"))
                    {
                        removed += hs.weaponOptions.RemoveAll(m => m != null && (GetMountAmmoCount(m) != 1 || IsMultiRackOrCluster(m) || !IsAirToAirMissile(m)));
                    }
                    else if (sn.Contains("wing main"))
                    {
                        removed += hs.weaponOptions.RemoveAll(m => m != null && (GetMountAmmoCount(m) > 2 || IsTripleOrMoreRack(m)));
                    }
                }

                string sig = $"{wm.hardpointSets.Length}/{removed}";
                if (!string.Equals(sig, _lastSyncedLog, StringComparison.Ordinal))
                {
                    _lastSyncedLog = sig;
                    if (removed > 0)
                        Plugin.Log?.LogInfo($"[F15PI Weapons] Pruned {removed} multi-rack/excess options to preserve per-pylon single/twin capacity.");
                }
            }
            catch { }
        }

        private static void BuildDefaultPeregrineLoadouts(
            Aircraft aircraft, WeaponManager wm, AircraftDefinition peregrineDef, AircraftDefinition donorDef,
            HardpointSet gunSet, List<WeaponMount> podNavOpts, List<WeaponMount> podTgpOpts, List<WeaponMount> aamSingleOpts,
            List<WeaponMount> cftSingleOpts, List<WeaponMount> wingMainOpts)
        {
            AircraftParameters parms = peregrineDef?.aircraftParameters;
            if (parms == null) return;

            WeaponMount gun = gunSet?.weaponOptions?.FirstOrDefault(w => w != null);
            WeaponMount podL = null; // Pylon_Pod_L stays completely empty (0 weapons)
            WeaponMount podR = podTgpOpts.FirstOrDefault(w => GetSearchText(w).Contains("jeff"))
                ?? podTgpOpts.FirstOrDefault();

            WeaponMount irAam = aamSingleOpts.FirstOrDefault(w => GetSearchText(w).Contains("irm")) ?? aamSingleOpts.FirstOrDefault();
            WeaponMount radarAam = aamSingleOpts.FirstOrDefault(w => GetSearchText(w).Contains("scythe"))
                ?? aamSingleOpts.FirstOrDefault(w => !string.Equals(GetKey(w), GetKey(irAam), StringComparison.OrdinalIgnoreCase))
                ?? irAam;
            WeaponMount strikeSingle = cftSingleOpts.FirstOrDefault(w => !IsAirToAirMissile(w)) ?? radarAam;
            WeaponMount wingHeavySingle = wingMainOpts.FirstOrDefault(w => !IsAirToAirMissile(w) && GetMountAmmoCount(w) == 1)
                ?? wingMainOpts.FirstOrDefault(w => !IsAirToAirMissile(w))
                ?? strikeSingle;

            Loadout MakeLoadout(WeaponMount cftUF, WeaponMount cftUM, WeaponMount cftUA, WeaponMount cftLM, WeaponMount cftLA, WeaponMount wMain, WeaponMount railIn, WeaponMount railOut)
            {
                var list = new List<WeaponMount>();
                if (gunSet != null) list.Add(gun);
                list.Add(podL);     // Chin Pod L (1)
                list.Add(podR);     // Chin Pod R (2)
                list.Add(cftUF);    // CFT Upper Fwd (3-4)
                list.Add(cftUM);    // CFT Upper Mid (5-6)
                list.Add(cftUA);    // CFT Upper Aft (7-8)
                list.Add(cftLM);    // CFT Lower Mid (9-10)
                list.Add(cftLA);    // CFT Lower Aft (11-12)
                list.Add(wMain);    // Wing Main (13-14)
                list.Add(railIn);   // Wing Rail In (15-16)
                list.Add(railOut);  // Wing Rail Out (17-18)
                return new Loadout { weapons = list };
            }

            // Clean realistic single-store-per-pylon default loadouts (zero surplus cluster stacks)
            Loadout cap = MakeLoadout(radarAam, radarAam, null, radarAam, null, radarAam, irAam, irAam);
            Loadout multi = MakeLoadout(radarAam, radarAam, null, strikeSingle, strikeSingle, wingHeavySingle, irAam, irAam);
            Loadout strike = MakeLoadout(strikeSingle, null, strikeSingle, strikeSingle, strikeSingle, wingHeavySingle, radarAam, irAam);

            parms.loadouts = new List<Loadout> { cap, multi, strike };
            parms.StandardLoadouts = new[]
            {
                new StandardLoadout { Name = "Interceptor CAP", FuelRatio = 1.0f, loadout = cap },
                new StandardLoadout { Name = "Strike Eagle Multirole", FuelRatio = 1.0f, loadout = multi },
                new StandardLoadout { Name = "Deep Interdiction", FuelRatio = 1.0f, loadout = strike }
            };

            if (aircraft != null)
                aircraft.loadout = new Loadout { weapons = new List<WeaponMount>(cap.weapons) };
        }

        private static Vector3 NormalizeSignedEuler(Vector3 euler)
        {
            float Wrap(float a) { a %= 360f; if (a > 180f) a -= 360f; if (a < -180f) a += 360f; return Mathf.Abs(a) < 0.005f ? 0f : a; }
            return new Vector3(Wrap(euler.x), Wrap(euler.y), Wrap(euler.z));
        }

        private static void GetFallbackMountSpec(string nodeName, out Vector3 localPos, out Quaternion localRot)
        {
            // Blender (Bx, By, Bz) -> Unity (Bx, Bz, By); Up = -outwardNormal (points INTO pylon rail)
            Vector3 upVec = Vector3.up;
            switch (nodeName)
            {
                case "Mount_Pylon_Pod_L":           localPos = new Vector3(-1.1858f, 1.2948f,  0.8768f); upVec = Vector3.up; break;
                case "Mount_Pylon_Pod_R":           localPos = new Vector3( 1.1936f, 1.1996f,  1.1361f); upVec = Vector3.up; break;
                case "Mount_Pylon_CFT_L_Upper_F":   localPos = new Vector3(-2.0748f, 1.6637f,  0.1979f); upVec = new Vector3( 0.456f, 0.889f, -0.028f); break;
                case "Mount_Pylon_CFT_R_Upper_F":   localPos = new Vector3( 2.0747f, 1.6637f,  0.1979f); upVec = new Vector3(-0.456f, 0.889f, -0.028f); break;
                case "Mount_Pylon_CFT_L_Upper_M":   localPos = new Vector3(-2.0841f, 1.6456f, -2.3348f); upVec = new Vector3( 0.454f, 0.891f,  0.000f); break;
                case "Mount_Pylon_CFT_R_Upper_M":   localPos = new Vector3( 2.0841f, 1.6456f, -2.3348f); upVec = new Vector3(-0.454f, 0.891f,  0.000f); break;
                case "Mount_Pylon_CFT_L_Upper_R":   localPos = new Vector3(-2.0613f, 1.7377f, -4.9280f); upVec = new Vector3( 0.455f, 0.887f,  0.075f); break;
                case "Mount_Pylon_CFT_R_Upper_R":   localPos = new Vector3( 2.0613f, 1.7377f, -4.9280f); upVec = new Vector3(-0.455f, 0.887f,  0.075f); break;
                case "Mount_Pylon_CFT_L_Lower_M":   localPos = new Vector3(-1.7817f, 1.4151f, -1.8523f); upVec = new Vector3( 0.000f, 1.000f,  0.008f); break;
                case "Mount_Pylon_CFT_R_Lower_M":   localPos = new Vector3( 1.7817f, 1.4151f, -1.8523f); upVec = new Vector3( 0.000f, 1.000f,  0.008f); break;
                case "Mount_Pylon_CFT_L_Lower_R":   localPos = new Vector3(-1.7741f, 1.5473f, -4.3980f); upVec = new Vector3( 0.000f, 1.000f,  0.026f); break;
                case "Mount_Pylon_CFT_R_Lower_R":   localPos = new Vector3( 1.7740f, 1.5473f, -4.3980f); upVec = new Vector3( 0.000f, 1.000f,  0.026f); break;
                case "Mount_Pylon_Wing_L_Main":     localPos = new Vector3(-2.9253f, 2.1159f, -1.8500f); upVec = Vector3.up; break;
                case "Mount_Pylon_Wing_R_Main":     localPos = new Vector3( 2.9252f, 2.1159f, -1.8500f); upVec = Vector3.up; break;
                case "Mount_Pylon_Wing_L_Rail_In":  localPos = new Vector3(-2.5711f, 2.3151f, -0.8425f); upVec = Vector3.left; break;
                case "Mount_Pylon_Wing_R_Rail_In":  localPos = new Vector3( 2.5710f, 2.3151f, -0.8425f); upVec = Vector3.right; break;
                case "Mount_Pylon_Wing_L_Rail_Out": localPos = new Vector3(-3.2795f, 2.3151f, -0.8425f); upVec = Vector3.right; break;
                case "Mount_Pylon_Wing_R_Rail_Out": localPos = new Vector3( 3.2795f, 2.3151f, -0.8425f); upVec = Vector3.left; break;
                default:                            localPos = Vector3.zero; upVec = Vector3.up; break;
            }
            upVec = upVec.normalized;
            Vector3 fwd = (Vector3.forward - Vector3.Dot(Vector3.forward, upVec) * upVec).normalized;
            localRot = Quaternion.LookRotation(fwd, upVec);
        }

        private static readonly Dictionary<string, float> WeaponTopSpineYCache = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);

        private static float MeasureWeaponTopSpineY(GameObject spawned, WeaponMount wm)
        {
            string cacheKey = wm != null ? GetKey(wm) : (spawned != null ? spawned.name : string.Empty);
            if (!string.IsNullOrEmpty(cacheKey) && WeaponTopSpineYCache.TryGetValue(cacheKey, out float cached))
                return cached;

            float result = 0f;
            try
            {
                Transform root = spawned.transform;
                var pts = new List<Vector3>(256);
                float minX = float.MaxValue, maxX = float.MinValue;
                float minY = float.MaxValue, maxY = float.MinValue;
                float minZ = float.MaxValue, maxZ = float.MinValue;

                foreach (MeshFilter mf in spawned.GetComponentsInChildren<MeshFilter>(true))
                {
                    if (mf == null || mf.sharedMesh == null) continue;
                    string mn = mf.name.ToLowerInvariant();
                    if (mn.Contains("muzzle") || mn.Contains("flame") || mn.Contains("exhaust") ||
                        mn.Contains("plume") || mn.Contains("trail") || mn.Contains("shadow") ||
                        mn.Contains("collider"))
                        continue;

                    Renderer mr = mf.GetComponent<Renderer>();
                    if (mr != null && (!mr.enabled || mr.forceRenderingOff)) continue;
                    if (mf.GetComponent<ParticleSystem>() != null) continue;

                    Mesh mesh = mf.sharedMesh;
                    Vector3[] verts = mesh.isReadable ? mesh.vertices : null;
                    if (verts == null || verts.Length == 0)
                    {
                        Bounds mb = mesh.bounds;
                        Vector3 c = mb.center, e = mb.extents;
                        verts = new Vector3[8];
                        int vi = 0;
                        for (int sx = -1; sx <= 1; sx += 2)
                            for (int sy = -1; sy <= 1; sy += 2)
                                for (int sz = -1; sz <= 1; sz += 2)
                                    verts[vi++] = c + new Vector3(e.x * sx, e.y * sy, e.z * sz);
                    }

                    // Matrix from mesh-filter space -> spawned local space (independent of parent rotation/scale)
                    Matrix4x4 toSpawned = root.worldToLocalMatrix * mf.transform.localToWorldMatrix;
                    int step = verts.Length > 800 ? verts.Length / 400 : 1;
                    for (int i = 0; i < verts.Length; i += step)
                    {
                        Vector3 lp = toSpawned.MultiplyPoint3x4(verts[i]);
                        pts.Add(lp);
                        if (lp.x < minX) minX = lp.x;
                        if (lp.x > maxX) maxX = lp.x;
                        if (lp.y < minY) minY = lp.y;
                        if (lp.y > maxY) maxY = lp.y;
                        if (lp.z < minZ) minZ = lp.z;
                        if (lp.z > maxZ) maxZ = lp.z;
                    }
                }

                if (pts.Count > 0)
                {
                    if (maxY <= 0.015f && minY < -0.05f)
                    {
                        // Top mounting lug/surface is already near local Y=0 (e.g. JEFF EW Pod)
                        result = maxY;
                    }
                    else
                    {
                        // Cylindrical body / rack spine top height across mid-forward 20%..85% of length
                        // Rejects rear tail-fin spikes while capturing cylindrical fuselage outer radius or twin-rack beam
                        float lenZ = Mathf.Max(0.01f, maxZ - minZ);
                        float midX = 0.5f * (minX + maxX);
                        float zLo = minZ + 0.20f * lenZ;
                        float zHi = maxZ - 0.15f * lenZ;
                        const int Bins = 16;
                        float[] binMaxY = new float[Bins];
                        bool[] binHit = new bool[Bins];
                        for (int b = 0; b < Bins; b++) binMaxY[b] = float.MinValue;

                        for (int i = 0; i < pts.Count; i++)
                        {
                            Vector3 p = pts[i];
                            if (p.z < zLo || p.z > zHi) continue;
                            if (Mathf.Abs(p.x - midX) > 0.055f) continue;
                            int bi = Mathf.Clamp((int)(((p.z - zLo) / (zHi - zLo)) * Bins), 0, Bins - 1);
                            if (p.y > binMaxY[bi]) { binMaxY[bi] = p.y; binHit[bi] = true; }
                        }

                        var valid = new List<float>(Bins);
                        for (int b = 0; b < Bins; b++)
                            if (binHit[b]) valid.Add(binMaxY[b]);

                        if (valid.Count >= 3)
                        {
                            valid.Sort();
                            result = valid[Mathf.Clamp((int)(valid.Count * 0.35f), 0, valid.Count - 1)];
                        }
                        else
                        {
                            result = maxY;
                        }
                    }
                }
            }
            catch { }

            if (!string.IsNullOrEmpty(cacheKey))
                WeaponTopSpineYCache[cacheKey] = result;
            return result;
        }

        private static readonly HashSet<string> LoggedAlignedPairs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public static void AlignSpawnedWeaponFlush(Aircraft ac, Hardpoint hp, WeaponMount wm, GameObject spawned)
        {
            if (ac == null || hp == null || hp.transform == null || spawned == null) return;
            if (hp.BuiltInWeapons != null && hp.BuiltInWeapons.Length > 0) return;
            if (wm != null && (wm.GunAmmo || (wm.info != null && wm.info.gun))) return;

            string hpName = hp.transform.name ?? string.Empty;
            if (!hpName.StartsWith("Mount_Pylon_", StringComparison.OrdinalIgnoreCase)) return;

            float topY = MeasureWeaponTopSpineY(spawned, wm);
            spawned.transform.localPosition = new Vector3(0f, -topY, 0f);
            spawned.transform.localRotation = Quaternion.identity;

            Rigidbody subRb = spawned.GetComponent<Rigidbody>();
            if (subRb != null)
            {
                subRb.position = spawned.transform.position;
                subRb.rotation = spawned.transform.rotation;
            }

            string logKey = $"{hpName}|{wm?.mountName ?? spawned.name}";
            if (LoggedAlignedPairs.Add(logKey))
            {
                Vector3 eu = NormalizeSignedEuler(hp.transform.localEulerAngles);
                Plugin.Log?.LogInfo(
                    $"[F15PI Align] {hpName,-28} <- '{wm?.mountName ?? spawned.name}' | topY={topY:F4}m | " +
                    $"mountPos=({hp.transform.localPosition.x:F4},{hp.transform.localPosition.y:F4},{hp.transform.localPosition.z:F4}) " +
                    $"tilt=({eu.x:F2},{eu.y:F2},{eu.z:F2}) -> 0mm gap");
            }
        }

        private static void BindCannonMuzzle(GameObject prefab, Transform muzzleTarget)
        {
            if (prefab == null || muzzleTarget == null) return;

            FieldInfo muzzlesF = typeof(Gun).GetField("muzzles", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            FieldInfo particlesF = typeof(Gun).GetField("muzzleParticles", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            FieldInfo recoilF = typeof(Gun).GetField("recoilTransform", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            FieldInfo spinF = typeof(Gun).GetField("spinTransform", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            FieldInfo ejectF = typeof(Gun).GetField("ejectionTransform", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

            foreach (Gun g in prefab.GetComponentsInChildren<Gun>(true))
            {
                if (g == null) continue;
                try
                {
                    if (muzzlesF != null)
                    {
                        if (muzzlesF.GetValue(g) is Transform[] cur)
                        {
                            for (int i = 0; i < cur.Length; i++)
                            {
                                if (cur[i] != null && cur[i] != muzzleTarget)
                                {
                                    cur[i].SetParent(muzzleTarget, false);
                                    cur[i].localPosition = Vector3.zero;
                                    cur[i].localRotation = Quaternion.identity;
                                    cur[i].localScale = Vector3.one;
                                }
                            }
                        }
                        muzzlesF.SetValue(g, new[] { muzzleTarget });
                    }
                    if (particlesF?.GetValue(g) is ParticleSystem[] pArr)
                    {
                        foreach (ParticleSystem ps in pArr)
                        {
                            if (ps == null) continue;
                            ps.transform.SetParent(muzzleTarget, false);
                            ps.transform.localPosition = Vector3.zero;
                            ps.transform.localRotation = Quaternion.identity;
                            ps.transform.localScale = Vector3.one;
                        }
                    }
                    if (recoilF?.GetValue(g) is Transform rt && rt != null && rt != g.transform)
                    {
                        rt.SetParent(muzzleTarget, false);
                        rt.localPosition = Vector3.zero;
                        rt.localRotation = Quaternion.identity;
                    }
                    if (spinF?.GetValue(g) is Transform st && st != null && st != g.transform)
                    {
                        st.SetParent(muzzleTarget, false);
                        st.localPosition = Vector3.zero;
                        st.localRotation = Quaternion.identity;
                    }
                    if (ejectF?.GetValue(g) is Transform et && et != null && et != g.transform)
                    {
                        et.SetParent(muzzleTarget, false);
                        et.localPosition = new Vector3(0.02f, -0.10f, -0.50f);
                        et.localRotation = Quaternion.identity;
                    }
                }
                catch { }
            }
            Plugin.Log?.LogInfo(
                $"[F15PI Gun] Bound M61A1 muzzle + particles + ejection to localPos=({muzzleTarget.localPosition.x:F4}, {muzzleTarget.localPosition.y:F4}, {muzzleTarget.localPosition.z:F4}), " +
                $"localRot=({muzzleTarget.localEulerAngles.x:F2}, {muzzleTarget.localEulerAngles.y:F2}, {muzzleTarget.localEulerAngles.z:F2}).");
        }

        private static bool IsGunHardpointSet(HardpointSet hs)
        {
            if (hs == null) return false;
            if (hs.hardpoints != null && hs.hardpoints.Any(h => h != null && h.BuiltInWeapons != null && h.BuiltInWeapons.Length > 0))
                return true;
            if (hs.weaponOptions != null && hs.weaponOptions.Count > 0 && hs.weaponOptions.All(w => w != null && (w.GunAmmo || (w.info != null && w.info.gun))))
                return true;
            return !string.IsNullOrEmpty(hs.name) && (hs.name.IndexOf("cannon", StringComparison.OrdinalIgnoreCase) >= 0 || hs.name.IndexOf("gun", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private static void ClearDonorAdapters(Hardpoint hp)
        {
            if (hp == null) return;
            try
            {
                if (hp.Pylon != null)
                {
                    hp.Pylon.enabled = false;
                    hp.Pylon.forceRenderingOff = true;
                }
                if (hp.Plug != null)
                {
                    hp.Plug.enabled = false;
                    hp.Plug.forceRenderingOff = true;
                }
                hp.bayDoors = Array.Empty<BayDoor>();
                hp.doorOpenDuration = 0f;
                if (Plugin.FiHpSpawnedPrefab?.GetValue(hp) is GameObject spGo && spGo != null)
                {
                    Plugin.StripForbiddenObject(spGo, immediate: false);
                    Plugin.FiHpSpawnedPrefab.SetValue(hp, null);
                }
                FieldInfo pf = typeof(Hardpoint).GetField("pylonOptions", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (pf?.GetValue(hp) is Array arr)
                {
                    foreach (object opt in arr)
                    {
                        Renderer r = opt?.GetType().GetField("renderer", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(opt) as Renderer;
                        if (r != null)
                        {
                            r.enabled = false;
                            r.forceRenderingOff = true;
                        }
                    }
                    pf.SetValue(hp, Array.CreateInstance(pf.FieldType.GetElementType(), 0));
                }
            }
            catch { }
        }

        private static string GetSearchText(WeaponMount m) =>
            m == null ? string.Empty : $"{m.name} {m.mountName} {m.jsonKey} {m.info?.weaponName} {m.info?.shortName}".ToLowerInvariant();

        private static int GetMountAmmoCount(WeaponMount m)
        {
            if (m == null) return 0;
            int childWeapons = m.prefab != null ? m.prefab.GetComponentsInChildren<Weapon>(true).Length : 0;
            return Mathf.Max(m.ammo, childWeapons);
        }

        private static bool IsMultiRackOrCluster(WeaponMount m)
        {
            string s = GetSearchText(m);
            if (s.Contains("rocket") || s.Contains("agr")) return false; // rocket pods are single cylindrical pods
            return s.Contains("x2") || s.Contains("x3") || s.Contains("x4") || s.Contains("x6") ||
                   s.Contains("double") || s.Contains("twin") || s.Contains("triple") ||
                   s.Contains("quad") || s.Contains("mer") || s.Contains("ter") || s.Contains("rack");
        }

        private static bool IsTripleOrMoreRack(WeaponMount m)
        {
            string s = GetSearchText(m);
            if (s.Contains("rocket") || s.Contains("agr")) return false;
            return s.Contains("x3") || s.Contains("x4") || s.Contains("x6") || s.Contains("x8") ||
                   s.Contains("triple") || s.Contains("quad") || s.Contains("mer") || s.Contains("ter");
        }

        private static bool IsNavPod(WeaponMount m) =>
            m != null && GetSearchText(m) is string s &&
            (s.Contains("nav") || s.Contains("terrain") || s.Contains("tfr") || s.Contains("lantirn") || s.Contains("radar pod"));

        private static bool IsTargetingPod(WeaponMount m) =>
            m != null && GetSearchText(m) is string s &&
            (s.Contains("targeting") || s.Contains("tgp") || s.Contains("litening") || s.Contains("sniper") || s.Contains("optical") || s.Contains("laser"));

        private static bool IsEcmPod(WeaponMount m) =>
            m != null && (m.countermeasure || (m.info != null && m.info.jammer) ||
            (GetSearchText(m) is string s && (s.Contains("jam") || s.Contains("ecm") || s.Contains("alq") || s.Contains("ew") || (!s.Contains("radome") && s.Contains("countermeasure")))));

        private static bool IsAirToAirMissile(WeaponMount m)
        {
            string s = GetSearchText(m);
            return s.Contains("irm") || s.Contains("scythe") || s.Contains("aim-") || s.Contains("aam") || s.Contains("iris") || s.Contains("meteor") || s.Contains("r-7") || s.Contains("aa-");
        }

        private static bool IsInternalBayOnly(WeaponMount m)
        {
            if (m != null && m.missileBay) return true;
            if (Plugin.IsForbiddenDonorMount(m)) return true;
            string s = GetSearchText(m);
            return s.Contains("internal") || s.Contains("bay") || s.Contains("rotary");
        }

        private static bool IsExcludedOversized(WeaponMount m)
        {
            if (Plugin.IsForbiddenDonorMount(m)) return true;
            string s = GetSearchText(m);
            return s.Contains("radome") || s.Contains("awacs") || s.Contains("naval") || s.Contains("ship") || s.Contains("tailhook") || s.Contains("hook");
        }

        private static void AddUnique(WeaponMount m, List<WeaponMount> list)
        {
            if (m == null || list == null) return;
            string key = GetKey(m);
            if (!list.Contains(m) && !list.Any(e => e != null && string.Equals(GetKey(e), key, StringComparison.OrdinalIgnoreCase)))
                list.Add(m);
        }

        private static string GetKey(WeaponMount m)
        {
            if (m == null) return string.Empty;
            if (!string.IsNullOrEmpty(m.jsonKey)) return m.jsonKey;
            if (!string.IsNullOrEmpty(m.mountName)) return m.mountName;
            return m.name ?? string.Empty;
        }

        private static readonly Dictionary<WeaponMount, float> MountLengthCache = new Dictionary<WeaponMount, float>();

        public static float GetMountLengthMeters(WeaponMount m)
        {
            if (m == null) return 0f;
            if (MountLengthCache.TryGetValue(m, out float cached)) return cached;

            float maxLen = 0f;
            if (m.prefab != null)
            {
                try
                {
                    Vector3 minP = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
                    Vector3 maxP = new Vector3(float.MinValue, float.MinValue, float.MinValue);
                    bool hasAny = false;
                    Transform root = m.prefab.transform;
                    foreach (MeshFilter mf in m.prefab.GetComponentsInChildren<MeshFilter>(true))
                    {
                        if (mf == null || mf.sharedMesh == null) continue;
                        Bounds mb = mf.sharedMesh.bounds;
                        Vector3 c = mb.center, e = mb.extents;
                        for (int sx = -1; sx <= 1; sx += 2)
                            for (int sy = -1; sy <= 1; sy += 2)
                                for (int sz = -1; sz <= 1; sz += 2)
                                {
                                    Vector3 p = root.InverseTransformPoint(mf.transform.TransformPoint(c + new Vector3(e.x * sx, e.y * sy, e.z * sz)));
                                    minP = Vector3.Min(minP, p);
                                    maxP = Vector3.Max(maxP, p);
                                    hasAny = true;
                                }
                    }
                    if (hasAny)
                        maxLen = Mathf.Max(maxP.z - minP.z, Mathf.Max(maxP.x - minP.x, maxP.y - minP.y));
                }
                catch { }
            }
            MountLengthCache[m] = maxLen;
            return maxLen;
        }

        public static bool IsLongCftMissile(WeaponMount m)
        {
            if (m == null) return false;
            string s = GetSearchText(m);
            if (s.Contains("pl-17") || s.Contains("pl17") || s.Contains("r-37") || s.Contains("aim-174") || s.Contains("aim-54") || s.Contains("phoenix"))
                return true;
            return GetMountLengthMeters(m) > 4.20f;
        }

        private static bool IsPeregrineCftSetName(string name) =>
            !string.IsNullOrEmpty(name) && name.StartsWith("CFT ", StringComparison.OrdinalIgnoreCase);

        private static void ResolveCftSetIndices(HardpointSet[] sets, out int uf, out int um, out int ua, out int lm, out int la)
        {
            uf = um = ua = lm = la = -1;
            if (sets == null) return;
            for (int i = 0; i < sets.Length; i++)
            {
                string n = sets[i]?.name;
                if (string.IsNullOrEmpty(n)) continue;
                if (n.StartsWith("CFT Upper Fwd", StringComparison.OrdinalIgnoreCase)) uf = i;
                else if (n.StartsWith("CFT Upper Mid", StringComparison.OrdinalIgnoreCase)) um = i;
                else if (n.StartsWith("CFT Upper Aft", StringComparison.OrdinalIgnoreCase)) ua = i;
                else if (n.StartsWith("CFT Lower Mid", StringComparison.OrdinalIgnoreCase)) lm = i;
                else if (n.StartsWith("CFT Lower Aft", StringComparison.OrdinalIgnoreCase)) la = i;
            }
        }

        public static bool IsCftHardpointBlocked(HardpointSet targetSet, Loadout loadout)
        {
            if (targetSet == null || loadout?.weapons == null || !IsPeregrineCftSetName(targetSet.name))
                return false;

            HardpointSet[] sets = PeregrineRegistry.PeregrineDefinition?.unitPrefab?.GetComponentInChildren<WeaponManager>(true)?.hardpointSets;
            ResolveCftSetIndices(sets, out int uf, out int um, out int ua, out int lm, out int la);
            WeaponMount GetW(int idx) => (idx >= 0 && idx < loadout.weapons.Count) ? loadout.weapons[idx] : null;

            string n = targetSet.name;
            if (n.StartsWith("CFT Upper Fwd", StringComparison.OrdinalIgnoreCase) ||
                n.StartsWith("CFT Upper Aft", StringComparison.OrdinalIgnoreCase))
                return IsLongCftMissile(GetW(um));

            if (n.StartsWith("CFT Upper Mid", StringComparison.OrdinalIgnoreCase))
                return IsLongCftMissile(GetW(uf)) || IsLongCftMissile(GetW(ua));

            if (n.StartsWith("CFT Lower Aft", StringComparison.OrdinalIgnoreCase))
                return IsLongCftMissile(GetW(lm));

            if (n.StartsWith("CFT Lower Mid", StringComparison.OrdinalIgnoreCase))
                return IsLongCftMissile(GetW(la));

            return false;
        }

        public static bool EnforceCftLongMissileExclusion(Aircraft aircraft)
        {
            if (aircraft == null || !PeregrineRegistry.IsPeregrine(aircraft.definition)) return false;
            Loadout lo = aircraft.loadout;
            HardpointSet[] sets = aircraft.weaponManager?.hardpointSets;
            if (lo?.weapons == null || sets == null) return false;

            ResolveCftSetIndices(sets, out int uf, out int um, out int ua, out int lm, out int la);
            WeaponMount GetW(int idx) => (idx >= 0 && idx < lo.weapons.Count) ? lo.weapons[idx] : null;

            bool changed = false;
            if (um >= 0 && IsLongCftMissile(GetW(um)))
            {
                if (uf >= 0 && lo.weapons[uf] != null) { lo.weapons[uf] = null; changed = true; }
                if (ua >= 0 && lo.weapons[ua] != null) { lo.weapons[ua] = null; changed = true; }
            }
            else if (um >= 0 && lo.weapons[um] != null && (IsLongCftMissile(GetW(uf)) || IsLongCftMissile(GetW(ua))))
            {
                lo.weapons[um] = null;
                changed = true;
            }

            if (lm >= 0 && IsLongCftMissile(GetW(lm)))
            {
                if (la >= 0 && lo.weapons[la] != null) { lo.weapons[la] = null; changed = true; }
            }
            else if (lm >= 0 && lo.weapons[lm] != null && IsLongCftMissile(GetW(la)))
            {
                lo.weapons[lm] = null;
                changed = true;
            }
            return changed;
        }
    }
}
