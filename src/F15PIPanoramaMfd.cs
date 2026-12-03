using System;
using System.Collections.Generic;
using System.Reflection;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace F15PIPeregrineMod
{
    /// <summary>
    /// Runtime Nuclear Option adapter for the Saab JAS 39E Gripen Wide Area Display (WAD).
    /// Collects live aircraft kinematics, PS-05/A + EOTS radar/RWR/MAWS contacts, navigation
    /// route vectors, P1-P8 stores + M61A1 cannon + CHAFF/FLARE + JEFF EW state, and
    /// unobstructed 360-degree Optical/FLIR camera frames, then delegates rendering to
    /// <see cref="F15PIWadDisplayRenderer"/>.
    /// </summary>
    public class F15PIPanoramaMfd : MonoBehaviour
    {
        private static readonly float[] RadarRangePresetsKm = { 25f, 60f, 120f };
        private static readonly string[] OptZoomLabels = { "AUTO", "1X", "3X", "6X" };
        private static readonly float[] OptZoomFovs = { 5.0f, 15.0f, 3.0f, 0.6f };

        private const int OptRtW = 384;
        private const int OptRtH = 336;
        private const float OptCamRefreshHz = 24f;
        private const float OptMinFovDeg = 0.25f;
        private const float OptMaxFovDeg = 15.0f;
        private const float FlirRangeThresholdMeters = 5.0f * 1852f; // 5 NM = 9,260 m
        private const float BdaHoldDurationSec = 3.0f;

        public Aircraft aircraft;
        public Transform mfdScreen;
        public Transform visualRoot;
        public Material donorScreenMat;
        public float refreshHz = 25f;
        public KeyCode cycleRadarRangeKey = KeyCode.F7;
        public KeyCode cycleOpticalZoomKey = KeyCode.F8;
        public KeyCode toggleFlirPolarityKey = KeyCode.F9;

        private struct RwrPulse
        {
            public Unit emitter;
            public Vector3 lastPos;
            public float expireTime;
            public bool isLock;
        }

        private F15PIWadDisplayRenderer _renderer;
        private bool _initialized;
        private bool _isDestroyed;
        private bool _wasActive;
        private bool _lastShowOptics;
        private float _nextTick;
        private float _sweepDeg;
        private float _lastUpdateTime;
        private int _rangeIdx = 1;
        private int _optZoomIdx = 0;

        // 360-degree unobstructed optical / FLIR pod camera
        private GameObject _optCamGo;
        private Camera _optCam;
        private RenderTexture _optRt;
        private Texture2D _flirTex;
        private Color32[] _flirBuf;
        private bool _flirReadbackPending;
        private bool _flirHasFrame;
        private bool _flirBhot;
        private bool _wasTargetLocked;
        private float _bdaHoldUntil;
        private Vector3 _lastLockedWorldPos;
        private string _lastLockedName = "TARGET";
        private float _lastLockedRadius = 15f;
        private float _lastLockedAspectDeg;
        private float _nextOptCamTime;
        private float _lastOptAimTime;
        private float _nextOwnShipRecache;
        private Unit _optLockedUnit;
        private Unit _centerCacheUnit;
        private Collider[] _centerColliders;
        private Renderer[] _centerRenderers;

        // Cached state for LateUpdate optical re-aim without duplicating reflection lookups
        private F15PIWadDisplayRenderer.WadFrameData _frameData;
        private readonly List<F15PIWadDisplayRenderer.RadarContact> _contacts = new List<F15PIWadDisplayRenderer.RadarContact>(128);
        private readonly List<F15PIWadDisplayRenderer.RwrContact> _rwrContacts = new List<F15PIWadDisplayRenderer.RwrContact>(16);
        private readonly List<F15PIWadDisplayRenderer.MissileThreat> _missileThreats = new List<F15PIWadDisplayRenderer.MissileThreat>(16);
        private readonly F15PIWadDisplayRenderer.StoreSlot[] _stores = new F15PIWadDisplayRenderer.StoreSlot[8];
        private readonly HashSet<PersistentID> _seenIds = new HashSet<PersistentID>();
        private readonly RwrPulse[] _rwrPulses = new RwrPulse[10];
        private int _rwrWriteIdx;
        private Turbojet _primaryEngine;
        // Praetorian DASS built-in

        private readonly List<Renderer> _ownShipRenderers = new List<Renderer>(128);
        private readonly List<bool> _ownShipPrevOff = new List<bool>(128);

        // Cached reflection metadata
        private static bool _reflInit;
        private static FieldInfo _cmStationsField;
        private static FieldInfo _cmAmmoField;
        private static FieldInfo _cmThreatsField;
        private static FieldInfo _cmDisplayNameField;
        private static Type _uacdType;
        private static PropertyInfo _uacdPostProp;
        private static PropertyInfo _uacdShadowsProp;
        private static PropertyInfo _uacdAaProp;
        private static PropertyInfo _uacdStopNanProp;
        private static PropertyInfo _uacdDitheringProp;

        private void Awake()
        {
            InitReflection();
            if (aircraft == null) aircraft = GetComponent<Aircraft>();
            if (mfdScreen == null) mfdScreen = Plugin.FindChildRecursive(transform, "F15E_WAD_Screen");
            if (visualRoot == null) visualRoot = Plugin.FindChildRecursive(transform, "F15PI_Model") ?? transform;

            if (aircraft != null)
            {
                aircraft.onRadarWarning += OnAircraftRadarWarning;
                _primaryEngine = aircraft.GetComponentInChildren<Turbojet>(true);
                
            }

            _lastUpdateTime = Time.unscaledTime;
            F15PIWadDisplayRenderer.ApplyMatteBlackBacking(mfdScreen, donorScreenMat);
            if (IsLocalPlayerMfdVisible(aircraft))
                EnsureInitialized();
        }

        private void OnDestroy()
        {
            _isDestroyed = true;
            if (aircraft != null)
            {
                try { aircraft.onRadarWarning -= OnAircraftRadarWarning; } catch { }
            }
            ReleaseResources();
        }

        private void Update()
        {
            if (!IsLocalPlayerMfdVisible(aircraft))
            {
                _wasActive = false;
                _lastShowOptics = false;
                if (_initialized) ReleaseResources();
                return;
            }

            EnsureInitialized();
            if (_renderer == null) return;

            try
            {
                if (Input.GetKeyDown(cycleRadarRangeKey))
                    _rangeIdx = (_rangeIdx + 1) % RadarRangePresetsKm.Length;
                if (Input.GetKeyDown(cycleOpticalZoomKey))
                    _optZoomIdx = (_optZoomIdx + 1) % OptZoomLabels.Length;
                if (Input.GetKeyDown(toggleFlirPolarityKey))
                    _flirBhot = !_flirBhot;
            }
            catch { }

            ResolveOpticalState(
                Time.unscaledTime,
                out Unit lockedUnit,
                out bool showOptics,
                out bool isBdaHold,
                out Vector3 aimWorldPos,
                out string tgtName,
                out float tgtRadius);

            bool stateChanged = showOptics != _lastShowOptics;
            if (!stateChanged && Time.unscaledTime < _nextTick && _wasActive) return;

            _wasActive = true;
            _nextTick = Time.unscaledTime + 1f / Mathf.Clamp(refreshHz, 10f, 60f);

            PopulateAndRenderFrame(lockedUnit, showOptics, isBdaHold, aimWorldPos, tgtName, tgtRadius);
        }

        private void LateUpdate()
        {
            if (!_initialized || aircraft == null || _renderer == null || _optCamGo == null || _optCam == null) return;
            if (!IsLocalPlayerMfdVisible(aircraft)) return;

            float now = Time.unscaledTime;
            ResolveOpticalState(
                now,
                out Unit lockedUnit,
                out bool showOptics,
                out bool isBdaHold,
                out Vector3 aimWorldPos,
                out string tgtName,
                out float tgtRadius);

            if (showOptics != _lastShowOptics)
            {
                PopulateAndRenderFrame(lockedUnit, showOptics, isBdaHold, aimWorldPos, tgtName, tgtRadius);
                return;
            }
            if (!showOptics) return;

            bool renderNow = now >= _nextOptCamTime;
            if (renderNow)
                _nextOptCamTime = now + 1f / OptCamRefreshHz;
            UpdateOpticalAimAndRender(now, lockedUnit, isBdaHold, aimWorldPos, tgtName, tgtRadius, renderNow: renderNow);
            if (renderNow)
                _renderer.RenderFrame(ref _frameData);
        }

        public static bool IsLocalPlayerMfdVisible(Aircraft a)
        {
            try
            {
                if (a == null || a.disabled) return false;
                if (!GameManager.IsLocalAircraft(a)) return false;
                if (a.Player == null || !a.Player.IsLocalPlayer) return false;
                if (a.pilots != null && a.pilots.Length > 0 && a.pilots[0] != null && (a.pilots[0].ejected || a.pilots[0].dead))
                    return false;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static void InitReflection()
        {
            if (_reflInit) return;
            _reflInit = true;
            try
            {
                const BindingFlags AnyInst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                _cmStationsField = typeof(CountermeasureManager).GetField("countermeasureStations", AnyInst);
                Type stType = typeof(CountermeasureManager).GetNestedType("CountermeasureStation", BindingFlags.Public | BindingFlags.NonPublic);
                if (stType != null)
                {
                    _cmAmmoField = stType.GetField("ammo", AnyInst);
                    _cmThreatsField = stType.GetField("threatTypes", AnyInst);
                    _cmDisplayNameField = stType.GetField("displayName", AnyInst);
                }

                _uacdType = Type.GetType("UnityEngine.Rendering.Universal.UniversalAdditionalCameraData, Unity.RenderPipelines.Universal.Runtime");
                if (_uacdType != null)
                {
                    _uacdPostProp = _uacdType.GetProperty("renderPostProcessing", AnyInst);
                    _uacdShadowsProp = _uacdType.GetProperty("renderShadows", AnyInst);
                    _uacdAaProp = _uacdType.GetProperty("antialiasing", AnyInst);
                    _uacdStopNanProp = _uacdType.GetProperty("stopNaN", AnyInst);
                    _uacdDitheringProp = _uacdType.GetProperty("dithering", AnyInst);
                }
            }
            catch { }
        }

        private static void TryDisableUrpPostAndShadows(Camera cam)
        {
            if (cam == null || _uacdType == null) return;
            try
            {
                Component uacd = cam.GetComponent(_uacdType) ?? cam.gameObject.AddComponent(_uacdType);
                if (uacd == null) return;
                if (_uacdPostProp != null && _uacdPostProp.CanWrite) _uacdPostProp.SetValue(uacd, false, null);
                if (_uacdShadowsProp != null && _uacdShadowsProp.CanWrite) _uacdShadowsProp.SetValue(uacd, false, null);
                if (_uacdAaProp != null && _uacdAaProp.CanWrite) _uacdAaProp.SetValue(uacd, Enum.ToObject(_uacdAaProp.PropertyType, 0), null);
                if (_uacdStopNanProp != null && _uacdStopNanProp.CanWrite) _uacdStopNanProp.SetValue(uacd, false, null);
                if (_uacdDitheringProp != null && _uacdDitheringProp.CanWrite) _uacdDitheringProp.SetValue(uacd, false, null);
            }
            catch { }
        }

        private void EnsureInitialized()
        {
            if (_initialized || _isDestroyed) return;
            if (mfdScreen == null) mfdScreen = Plugin.FindChildRecursive(transform, "F15E_WAD_Screen");
            if (visualRoot == null) visualRoot = Plugin.FindChildRecursive(transform, "F15PI_Model") ?? transform;
            if (mfdScreen == null) return;

            _renderer = GetComponentInChildren<F15PIWadDisplayRenderer>(true) ?? gameObject.AddComponent<F15PIWadDisplayRenderer>();
            _renderer.mfdScreen = mfdScreen;
            _renderer.donorScreenMat = donorScreenMat;
            _renderer.Initialize(mfdScreen, donorScreenMat, editorPreviewTempRig: false);

            BuildOpticalTargetCamera();
            CacheOwnShipRenderers();
            _initialized = true;
        }

        private void ReleaseResources()
        {
            _initialized = false;
            if (_renderer != null) _renderer.Release();

            if (_optCam != null) _optCam.targetTexture = null;
            if (_optCamGo != null) Destroy(_optCamGo);
            _optCamGo = null;
            _optCam = null;
            if (_optRt != null)
            {
                _optRt.Release();
                Destroy(_optRt);
                _optRt = null;
            }
            if (_flirTex != null)
            {
                Destroy(_flirTex);
                _flirTex = null;
            }
            _flirBuf = null;
            _flirReadbackPending = false;
            _flirHasFrame = false;
            _optLockedUnit = null;
            _centerCacheUnit = null;
            _centerColliders = null;
            _centerRenderers = null;
            _ownShipRenderers.Clear();
            _ownShipPrevOff.Clear();
        }

        private void BuildOpticalTargetCamera()
        {
            Transform parentT = aircraft != null ? aircraft.transform : transform;
            _optCamGo = new GameObject("F15PI_OpticalCam");
            _optCamGo.transform.SetParent(parentT, false);
            Vector3 mountWorld = visualRoot != null
                ? visualRoot.TransformPoint(new Vector3(0.0f, 1.25f, 1.15f))
                : parentT.TransformPoint(new Vector3(0.18f, -0.45f, 4.65f));
            _optCamGo.transform.position = mountWorld;
            _optCamGo.transform.rotation = parentT.rotation;

            _optRt = new RenderTexture(OptRtW, OptRtH, 16, RenderTextureFormat.ARGB32)
            {
                name = "F15PI_WAD_Opt_RT",
                antiAliasing = 1,
                useMipMap = false,
                filterMode = FilterMode.Bilinear
            };
            _optRt.Create();

            _flirTex = new Texture2D(OptRtW, OptRtH, TextureFormat.RGBA32, false)
            {
                name = "F15PI_WAD_Flir_Tex",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            _flirBuf = new Color32[OptRtW * OptRtH];
            _flirReadbackPending = false;
            _flirHasFrame = false;
            _wasTargetLocked = false;
            _bdaHoldUntil = 0f;

            _optCam = _optCamGo.AddComponent<Camera>();
            _optCam.targetTexture = _optRt;

            // Include all Nuclear Option aircraft, vehicle, ground unit, ship, water, and terrain layers;
            // exclude only UI, own cockpit interior layer, HUD, post-processing, and editor proxy layers.
            int excludedMask = PhysicsLayers.UIMask
                             | PhysicsLayers.CockpitMask
                             | PhysicsLayers.PPMask
                             | PhysicsLayers.TargetCamPPMask
                             | PhysicsLayers.HUDMask
                             | PhysicsLayers.ExclusionZonesMask
                             | PhysicsLayers.PreviewRenderMask
                             | PhysicsLayers.EditorSelectOnlyMask
                             | PhysicsLayers.GrassBlockerProxyMask;
            if (aircraft?.cockpit != null)
            {
                int cpLayer = aircraft.cockpit.gameObject.layer;
                if (cpLayer == PhysicsLayers.Cockpit)
                    excludedMask |= (1 << cpLayer);
            }
            _optCam.cullingMask = ~excludedMask;
            _optCam.clearFlags = CameraClearFlags.Skybox;
            _optCam.nearClipPlane = 1.5f;
            _optCam.farClipPlane = 65000f;
            _optCam.fieldOfView = 5.0f;
            _optCam.useOcclusionCulling = false;
            _optCam.allowHDR = false;
            _optCam.allowMSAA = false;
            _optCam.depth = -10f;
            _optCam.enabled = false;
            TryDisableUrpPostAndShadows(_optCam);
        }

        private void CacheOwnShipRenderers()
        {
            _ownShipRenderers.Clear();
            _ownShipPrevOff.Clear();
            Transform rootT = aircraft != null ? aircraft.transform : visualRoot;
            if (rootT == null) return;
            foreach (Renderer r in rootT.GetComponentsInChildren<Renderer>(true))
            {
                if (r != null)
                {
                    _ownShipRenderers.Add(r);
                    _ownShipPrevOff.Add(false);
                }
            }
            _nextOwnShipRecache = Time.unscaledTime + 1.0f;
        }

        private static bool IsPhantomDecoyUnit(Unit u)
        {
            if (u == null) return false;
            
            
            return false;
        }

        private void OnAircraftRadarWarning(Aircraft.OnRadarWarning e)
        {
            if (aircraft == null) return;
            if (!e.detected && !e.isTarget) return;
            Unit em = e.emitter != null ? e.emitter : (e.radar != null ? e.radar.GetAttachedUnit() : null);
            if (em == null || em == aircraft || em.disabled || em.unitState == Unit.UnitState.Destroyed || !em.gameObject.activeInHierarchy || IsPhantomDecoyUnit(em))
                return;

            _rwrPulses[_rwrWriteIdx] = new RwrPulse
            {
                emitter = em,
                lastPos = em.transform.position,
                expireTime = Time.timeSinceLevelLoad + 3.0f,
                isLock = e.isTarget
            };
            _rwrWriteIdx = (_rwrWriteIdx + 1) % _rwrPulses.Length;
        }

        private Unit GetPrimaryTarget()
        {
            try
            {
                List<Unit> tl = aircraft.weaponManager?.GetTargetList();
                if (tl != null)
                {
                    for (int i = 0; i < tl.Count; i++)
                    {
                        Unit cand = tl[i];
                        if (cand != null && !cand.disabled && cand.unitState != Unit.UnitState.Destroyed && cand.transform != null && cand.gameObject.activeInHierarchy && !IsPhantomDecoyUnit(cand))
                            return cand;
                    }
                }
            }
            catch { }
            return null;
        }

        private void GetTargetGeometricBounds(Unit u, out Vector3 center, out float targetRadius)
        {
            if (u == null || u.transform == null)
            {
                center = _lastLockedWorldPos;
                targetRadius = _lastLockedRadius > 0.2f ? _lastLockedRadius : 6f;
                return;
            }
            if (_centerCacheUnit != u)
            {
                _centerCacheUnit = u;
                _centerColliders = u.GetComponentsInChildren<Collider>(false);
                _centerRenderers = u.GetComponentsInChildren<Renderer>(false);
            }

            bool hasBounds = false;
            Bounds combined = default;

            if (_centerRenderers != null)
            {
                for (int i = 0; i < _centerRenderers.Length; i++)
                {
                    Renderer r = _centerRenderers[i];
                    if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                    if (!(r is MeshRenderer || r is SkinnedMeshRenderer)) continue;
                    if (!hasBounds) { combined = r.bounds; hasBounds = true; }
                    else combined.Encapsulate(r.bounds);
                }
            }

            if (!hasBounds && _centerColliders != null)
            {
                for (int i = 0; i < _centerColliders.Length; i++)
                {
                    Collider c = _centerColliders[i];
                    if (c == null || !c.enabled || c.isTrigger || !c.gameObject.activeInHierarchy) continue;
                    if (!hasBounds) { combined = c.bounds; hasBounds = true; }
                    else combined.Encapsulate(c.bounds);
                }
            }

            center = hasBounds ? combined.center : u.transform.position;
            float unitFallback = u.maxRadius > 0.2f
                ? u.maxRadius
                : (u.definition != null && u.definition.length > 0.4f ? u.definition.length * 0.5f : 5f);
            targetRadius = hasBounds
                ? Mathf.Max(combined.extents.magnitude, 4f)
                : Mathf.Max(unitFallback, 4f);
        }

        private void ResolveOpticalState(
            float now,
            out Unit lockedUnit,
            out bool showOptics,
            out bool isBdaHold,
            out Vector3 aimWorldPos,
            out string tgtName,
            out float tgtRadius)
        {
            lockedUnit = GetPrimaryTarget();
            bool valid = lockedUnit != null && !lockedUnit.disabled && lockedUnit.unitState != Unit.UnitState.Destroyed && lockedUnit.transform != null && lockedUnit.gameObject.activeInHierarchy;
            if (valid)
            {
                GetTargetGeometricBounds(lockedUnit, out aimWorldPos, out tgtRadius);
                tgtName = lockedUnit.definition?.code ?? lockedUnit.unitName ?? "TARGET";

                Vector3 tgtFwd = lockedUnit.transform.forward;
                tgtFwd.y = 0f;
                Vector3 toOwn = aircraft.transform.position - aimWorldPos;
                toOwn.y = 0f;
                _lastLockedAspectDeg = (tgtFwd.sqrMagnitude > 1e-4f && toOwn.sqrMagnitude > 1e-4f)
                    ? Vector3.SignedAngle(tgtFwd.normalized, toOwn.normalized, Vector3.up)
                    : 0f;

                _lastLockedWorldPos = aimWorldPos;
                _lastLockedName = tgtName;
                _lastLockedRadius = tgtRadius;
                _wasTargetLocked = true;
                _bdaHoldUntil = 0f;

                showOptics = true;
                isBdaHold = false;
                return;
            }

            if (_wasTargetLocked)
            {
                _wasTargetLocked = false;
                if (_lastLockedWorldPos != Vector3.zero)
                    _bdaHoldUntil = now + BdaHoldDurationSec;
            }

            if (now < _bdaHoldUntil && _lastLockedWorldPos != Vector3.zero)
            {
                aimWorldPos = _lastLockedWorldPos;
                tgtName = _lastLockedName;
                tgtRadius = _lastLockedRadius;
                showOptics = true;
                isBdaHold = true;
                return;
            }

            _optLockedUnit = null;
            aimWorldPos = Vector3.zero;
            tgtName = "TARGET";
            tgtRadius = 6f;
            showOptics = false;
            isBdaHold = false;
        }

        private void PopulateAndRenderFrame(Unit lockedUnit, bool showOptics, bool isBdaHold, Vector3 aimWorldPos, string tgtName, float tgtRadius)
        {
            if (aircraft == null || _renderer == null) return;

            float nowUnscaled = Time.unscaledTime;
            float dt = Mathf.Clamp(nowUnscaled - _lastUpdateTime, 0.005f, 0.25f);
            _lastUpdateTime = nowUnscaled;
            _sweepDeg = (_sweepDeg + dt * 96f) % 120f;
            _lastShowOptics = showOptics;

            float maxRangeKm = RadarRangePresetsKm[_rangeIdx];
            float maxRangeM = maxRangeKm * 1000f;

            Vector3 fwd = aircraft.transform.forward;
            Vector3 flatFwd = new Vector3(fwd.x, 0f, fwd.z);
            float hdgDeg = flatFwd.sqrMagnitude > 1e-4f
                ? Mathf.Atan2(flatFwd.x, flatFwd.z) * Mathf.Rad2Deg
                : aircraft.transform.eulerAngles.y;
            if (hdgDeg < 0f) hdgDeg += 360f;
            if (flatFwd.sqrMagnitude < 1e-4f) flatFwd = Vector3.forward;
            flatFwd.Normalize();

            float pitchDeg = Mathf.Asin(Mathf.Clamp(fwd.y, -1f, 1f)) * Mathf.Rad2Deg;
            float rollDeg = Mathf.DeltaAngle(0f, aircraft.transform.eulerAngles.z);

            float speedMs = aircraft.speed;
            float iasKnots = speedMs * 1.94384f;
            float mach = speedMs / 340.3f;
            float altFeet = Mathf.Max(0f, aircraft.transform.position.y * 3.28084f);
            float radarAltFeet = Mathf.Max(0f, aircraft.radarAlt * 3.28084f);

            float aoaDeg = 0f;
            Rigidbody rb = aircraft.CockpitRB();
            if (rb != null && rb.velocity.sqrMagnitude > 25f)
            {
                Vector3 locVel = aircraft.transform.InverseTransformDirection(rb.velocity);
                aoaDeg = Mathf.Atan2(-locVel.y, Mathf.Max(1f, locVel.z)) * Mathf.Rad2Deg;
            }

            float rpmRatio = 0f;
            try
            {
                if (_primaryEngine == null) _primaryEngine = aircraft.GetComponentInChildren<Turbojet>(true);
                if (_primaryEngine != null) rpmRatio = Mathf.Clamp01(_primaryEngine.GetRPMRatio());
            }
            catch { }

            float fuelRatio = 0f;
            try { fuelRatio = Mathf.Clamp01(aircraft.GetFuelLevel()); } catch { }

            CollectRadarBlips(maxRangeM, lockedUnit);
            CollectRwrContacts(flatFwd);
            CollectMissileThreats(maxRangeM);

            bool jammed = false;
            try { jammed = aircraft.radar is Radar rdr && rdr.IsJammed(); } catch { }

            // Waypoint / route vector: locked target takes priority, otherwise nearest friendly Airbase
            bool hasWp = false;
            float wpX = 0f, wpZ = 0f;
            string wpLabel = string.Empty;
            if (lockedUnit != null && !lockedUnit.disabled && lockedUnit.transform != null)
            {
                Vector3 rel = aircraft.transform.InverseTransformPoint(lockedUnit.transform.position);
                hasWp = true;
                wpX = rel.x / maxRangeM;
                wpZ = rel.z / maxRangeM;
                wpLabel = ShortenCode(tgtName, 6);
            }
            else
            {
                try
                {
                    FactionHQ hq = aircraft.NetworkHQ;
                    Airbase ab = hq != null ? hq.GetNearestAirbase(aircraft.transform.position) : null;
                    if (ab != null && ab.transform != null)
                    {
                        Vector3 rel = aircraft.transform.InverseTransformPoint(ab.transform.position);
                        hasWp = true;
                        wpX = rel.x / maxRangeM;
                        wpZ = rel.z / maxRangeM;
                        string abName = !string.IsNullOrEmpty(ab.name) ? ab.name : "BASE";
                        wpLabel = "AB:" + ShortenCode(abName, 5);
                    }
                }
                catch { }
            }

            // Stores (P1-P8) + M61A1 cannon + CHAFF/FLARE + JEFF EW pod
            PopulateStoresAndEw(out string masterWpnText, out bool gunSel, out int gunAmmo, out int gunFull, out bool hasJeff, out string jeffStatus);
            GetChaffAndFlareCounts(out int chaffCnt, out int flareCnt);

            _frameData.headingDeg = hdgDeg;
            _frameData.pitchDeg = pitchDeg;
            _frameData.rollDeg = rollDeg;
            _frameData.iasKnots = iasKnots;
            _frameData.mach = mach;
            _frameData.altFeet = altFeet;
            _frameData.radarAltFeet = radarAltFeet;
            _frameData.aoaDeg = aoaDeg;
            _frameData.gForce = aircraft.gForce;
            _frameData.rpmRatio = rpmRatio;
            _frameData.fuelRatio = fuelRatio;

            _frameData.worldX = aircraft.transform.position.x;
            _frameData.worldZ = aircraft.transform.position.z;
            _frameData.radarRangeKm = maxRangeKm;
            _frameData.sweepDeg = _sweepDeg - 60f;
            _frameData.rwrCount = _rwrContacts.Count;
            _frameData.incomingMissileCount = _missileThreats.Count;
            _frameData.radarJammed = jammed;

            _frameData.hasWaypoint = hasWp;
            _frameData.waypointRelX = wpX;
            _frameData.waypointRelZ = wpZ;
            _frameData.waypointLabel = wpLabel;

            _frameData.hasLockedTarget = lockedUnit != null && !lockedUnit.disabled;
            _frameData.showOptics = showOptics;
            _frameData.isBdaHold = isBdaHold;
            _frameData.bdaRemainingSec = Mathf.Max(0f, _bdaHoldUntil - nowUnscaled);

            if (showOptics)
            {
                bool renderCam = nowUnscaled >= _nextOptCamTime;
                if (renderCam) _nextOptCamTime = nowUnscaled + 1f / OptCamRefreshHz;
                UpdateOpticalAimAndRender(nowUnscaled, lockedUnit, isBdaHold, aimWorldPos, tgtName, tgtRadius, renderNow: renderCam);
            }
            else
            {
                _frameData.isFlirMode = false;
                _frameData.isFlirBhot = _flirBhot;
                _frameData.optZoomLabel = OptZoomLabels[_optZoomIdx];
                _frameData.optZoomMag = 1f;
                _frameData.targetName = "NONE";
                _frameData.targetDistM = 0f;
                _frameData.targetAzDeg = 0f;
                _frameData.targetElDeg = 0f;
                _frameData.targetAspectDeg = 0f;
                _frameData.opticalTexture = null;
            }

            _frameData.masterWeaponText = masterWpnText;
            _frameData.gunSelected = gunSel;
            _frameData.gunAmmo = gunAmmo;
            _frameData.gunFullAmmo = gunFull;
            _frameData.chaffCount = chaffCnt;
            _frameData.flareCount = flareCnt;
            _frameData.hasJeff = hasJeff;
            _frameData.jeffStatus = jeffStatus;

            _frameData.contacts = _contacts;
            _frameData.rwrContacts = _rwrContacts;
            _frameData.missiles = _missileThreats;
            _frameData.stores = _stores;

            _renderer.RenderFrame(ref _frameData);
        }

        private void CollectRadarBlips(float maxRangeM, Unit lockedUnit)
        {
            _contacts.Clear();
            _seenIds.Clear();
            FactionHQ hq = null;
            try { hq = aircraft.NetworkHQ; } catch { }

            void AddFlyingAircraft(Unit u, bool forceHostileCheck)
            {
                if (!(u is Aircraft targetAc)) return;
                if (targetAc == aircraft || targetAc.transform == null || targetAc.gameObject == null) return;
                if (!targetAc.gameObject.activeInHierarchy || targetAc.disabled || targetAc.unitState == Unit.UnitState.Destroyed) return;
                if (IsPhantomDecoyUnit(targetAc)) return;
                if (targetAc.definition == null || targetAc.NetworkHQ == null) return;
                if (targetAc.radarAlt <= 5f && targetAc.speed <= 25f) return;
                if (!_seenIds.Add(targetAc.persistentID)) return;

                Vector3 rel = aircraft.transform.InverseTransformPoint(targetAc.transform.position);
                float fwdNorm = rel.z / maxRangeM;
                float rightNorm = rel.x / maxRangeM;
                if (fwdNorm * fwdNorm + rightNorm * rightNorm > 1.04f) return;

                bool hostile = hq == null || targetAc.NetworkHQ != hq;
                if (forceHostileCheck && !hostile) return;

                _contacts.Add(new F15PIWadDisplayRenderer.RadarContact
                {
                    localX = rightNorm,
                    localZ = fwdNorm,
                    hostile = hostile,
                    airborne = true,
                    isLocked = targetAc == lockedUnit
                });
            }

            try
            {
                if (aircraft.radar != null && aircraft.radar.activated && aircraft.radar.detectedTargets != null)
                {
                    for (int i = 0; i < aircraft.radar.detectedTargets.Count; i++)
                        AddFlyingAircraft(aircraft.radar.detectedTargets[i], false);
                }

                if (aircraft.EOTS != null && aircraft.EOTS.activated && aircraft.EOTS.detectedTargets != null)
                {
                    for (int i = 0; i < aircraft.EOTS.detectedTargets.Count; i++)
                        AddFlyingAircraft(aircraft.EOTS.detectedTargets[i], false);
                }

                if (lockedUnit != null) AddFlyingAircraft(lockedUnit, false);

                if (hq?.trackingDatabase != null)
                {
                    foreach (var kv in hq.trackingDatabase)
                    {
                        if (_contacts.Count >= 120) break;
                        TrackingInfo info = kv.Value;
                        if (info == null || !info.TryGetUnit(out Unit trackedUnit) || trackedUnit == null) continue;
                        if (!info.Observed() && !hq.IsTargetPositionAccurate(trackedUnit, 750f)) continue;
                        AddFlyingAircraft(trackedUnit, true);
                    }
                }

                if (hq?.factionUnits != null)
                {
                    for (int i = 0; i < hq.factionUnits.Count; i++)
                    {
                        if (_contacts.Count >= 120) break;
                        if (!UnitRegistry.TryGetUnit(hq.factionUnits[i], out Unit friendly) || friendly == null) continue;
                        if (friendly.NetworkHQ != hq) continue;
                        AddFlyingAircraft(friendly, false);
                    }
                }
            }
            catch { }
        }

        private void CollectRwrContacts(Vector3 flatFwd)
        {
            _rwrContacts.Clear();
            float now = Time.timeSinceLevelLoad;
            for (int i = 0; i < _rwrPulses.Length; i++)
            {
                RwrPulse p = _rwrPulses[i];
                if (p.expireTime <= now) continue;
                Vector3 wp = p.emitter != null && !p.emitter.disabled ? p.emitter.transform.position : p.lastPos;
                Vector3 dir = wp - aircraft.transform.position;
                dir.y = 0f;
                if (dir.sqrMagnitude < 1f) continue;
                dir.Normalize();
                float angRad = Vector3.SignedAngle(flatFwd, dir, Vector3.up) * Mathf.Deg2Rad;
                _rwrContacts.Add(new F15PIWadDisplayRenderer.RwrContact
                {
                    bearingRad = angRad,
                    isLock = p.isLock
                });
            }
        }

        private void CollectMissileThreats(float maxRangeM)
        {
            _missileThreats.Clear();
            try
            {
                List<Missile> missiles = aircraft.GetMissileWarningSystem()?.knownMissiles;
                if (missiles == null) return;
                for (int i = 0; i < missiles.Count; i++)
                {
                    Missile m = missiles[i];
                    if (m == null || m.transform == null) continue;
                    Vector3 rel = aircraft.transform.InverseTransformPoint(m.transform.position);
                    _missileThreats.Add(new F15PIWadDisplayRenderer.MissileThreat
                    {
                        localX = rel.x / maxRangeM,
                        localZ = rel.z / maxRangeM
                    });
                }
            }
            catch { }
        }

        private void PopulateStoresAndEw(
            out string masterWeaponText,
            out bool gunSelected,
            out int gunAmmo,
            out int gunFull,
            out bool hasJeff,
            out string jeffStatus)
        {
            for (int i = 0; i < 8; i++) _stores[i] = default;

            WeaponStation activeWs = aircraft.weaponManager?.currentWeaponStation;
            string actName = activeWs?.WeaponInfo?.shortName ?? activeWs?.WeaponInfo?.weaponName ?? "SAFE";
            masterWeaponText = activeWs != null
                ? string.Format("WPN: {0} ({1}/{2})", ShortenCode(actName, 12), activeWs.Ammo, activeWs.FullAmmo)
                : "WPN: SAFE";

            gunAmmo = 0;
            gunFull = 0;
            gunSelected = activeWs != null && ((activeWs.WeaponInfo != null && activeWs.WeaponInfo.gun) || activeWs.FullAmmo > 30);

            if (aircraft.weaponStations != null)
            {
                var pylonQueue = new List<WeaponStation>(6);
                foreach (WeaponStation ws in aircraft.weaponStations)
                {
                    if (ws == null) continue;
                    string rawName = ws.WeaponInfo?.shortName ?? ws.WeaponInfo?.weaponName ?? "WPN";
                    bool isGun = (ws.WeaponInfo != null && ws.WeaponInfo.gun) ||
                                 rawName.IndexOf("BK", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 rawName.IndexOf("27", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 ws.FullAmmo > 30;
                    if (isGun)
                    {
                        gunAmmo = ws.Ammo;
                        gunFull = ws.FullAmmo;
                        continue;
                    }
                    bool isEcm = (ws.WeaponInfo != null && ws.WeaponInfo.jammer) ||
                                 rawName.IndexOf("JEFF", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 rawName.IndexOf("ALQ-255", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 rawName.IndexOf("ECM", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 rawName.IndexOf("JAM", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 rawName.IndexOf("REMORA", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (isEcm)
                    {
                        _stores[7] = new F15PIWadDisplayRenderer.StoreSlot
                        {
                            label = "P8 " + ShortenCode(rawName, 10),
                            ammo = ws.Ammo,
                            fullAmmo = ws.FullAmmo,
                            selected = ws == activeWs,
                            isEcm = true,
                            active = true
                        };
                        continue;
                    }
                    pylonQueue.Add(ws);
                }

                for (int si = 0; si < pylonQueue.Count; si++)
                {
                    WeaponStation ws = pylonQueue[si];
                    string shortCode = ShortenCode(ws.WeaponInfo?.shortName ?? ws.WeaponInfo?.weaponName ?? "WPN", 10);
                    bool sel = ws == activeWs;
                    if (si < 3)
                    {
                        int pL = si * 2;
                        int pR = pL + 1;
                        int halfFull = Mathf.Max(1, (ws.FullAmmo + 1) / 2);
                        int remL = (ws.Ammo + 1) / 2;
                        int remR = ws.Ammo / 2;
                        _stores[pL] = new F15PIWadDisplayRenderer.StoreSlot
                        {
                            label = string.Format("P{0} {1}", pL + 1, shortCode),
                            ammo = remL,
                            fullAmmo = halfFull,
                            selected = sel,
                            active = true
                        };
                        _stores[pR] = new F15PIWadDisplayRenderer.StoreSlot
                        {
                            label = string.Format("P{0} {1}", pR + 1, shortCode),
                            ammo = remR,
                            fullAmmo = ws.FullAmmo - halfFull > 0 ? ws.FullAmmo - halfFull : halfFull,
                            selected = sel,
                            active = true
                        };
                    }
                    else
                    {
                        int pIdx = Mathf.Min(6, 3 + si);
                        _stores[pIdx] = new F15PIWadDisplayRenderer.StoreSlot
                        {
                            label = string.Format("P{0} {1}", pIdx + 1, shortCode),
                            ammo = ws.Ammo,
                            fullAmmo = ws.FullAmmo,
                            selected = sel,
                            active = true
                        };
                    }
                }
            }

            F15PIJeffEWController jeff = aircraft != null ? aircraft.GetComponentInChildren<F15PIJeffEWController>(true) : null;
            hasJeff = jeff != null && jeff.HasPodEquipped;
            if (hasJeff && !_stores[7].active)
            {
                _stores[7] = new F15PIWadDisplayRenderer.StoreSlot
                {
                    label = "P2  JEFF EW",
                    ammo = 1,
                    fullAmmo = 1,
                    selected = false,
                    isEcm = true,
                    active = true
                };
            }
            jeffStatus = hasJeff ? (jeff.StatusLabel ?? "JEFF RDY") : "OFF";
        }

        private void GetChaffAndFlareCounts(out int chaffCount, out int flareCount)
        {
            chaffCount = -1;
            flareCount = -1;
            if (aircraft == null || aircraft.countermeasureManager == null || _cmStationsField == null || _cmAmmoField == null)
                return;

            try
            {
                if (_cmStationsField.GetValue(aircraft.countermeasureManager) is System.Collections.IEnumerable list)
                {
                    int chaff = 0, flare = 0;
                    bool foundChaff = false, foundFlare = false;
                    foreach (object st in list)
                    {
                        if (st == null) continue;
                        int ammo = Convert.ToInt32(_cmAmmoField.GetValue(st));
                        string disp = _cmDisplayNameField != null ? (_cmDisplayNameField.GetValue(st) as string ?? string.Empty) : string.Empty;

                        bool isChaff = disp.IndexOf("CHAFF", StringComparison.OrdinalIgnoreCase) >= 0;
                        bool isFlare = disp.IndexOf("FLARE", StringComparison.OrdinalIgnoreCase) >= 0;

                        if (!isChaff && !isFlare && _cmThreatsField?.GetValue(st) is System.Collections.IEnumerable threats)
                        {
                            foreach (object tObj in threats)
                            {
                                string tStr = tObj as string ?? string.Empty;
                                if (tStr.IndexOf("IR", StringComparison.OrdinalIgnoreCase) >= 0) isFlare = true;
                                if (tStr.IndexOf("ARH", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                    tStr.IndexOf("SARH", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                    tStr.IndexOf("RADAR", StringComparison.OrdinalIgnoreCase) >= 0) isChaff = true;
                            }
                        }

                        if (isChaff) { chaff += ammo; foundChaff = true; }
                        else { flare += ammo; foundFlare = true; }
                    }

                    if (foundChaff) chaffCount = chaff;
                    if (foundFlare) flareCount = flare;
                }
            }
            catch { }
        }

        private void RenderOptCamUnobstructed(bool flirMode)
        {
            if (Time.unscaledTime >= _nextOwnShipRecache)
                CacheOwnShipRenderers();

            bool prevFog = RenderSettings.fog;
            for (int i = 0; i < _ownShipRenderers.Count; i++)
            {
                Renderer r = _ownShipRenderers[i];
                if (r != null)
                {
                    _ownShipPrevOff[i] = r.forceRenderingOff;
                    r.forceRenderingOff = true;
                }
            }
            try
            {
                if (flirMode) RenderSettings.fog = false;
                _optCam.Render();
            }
            finally
            {
                if (flirMode) RenderSettings.fog = prevFog;
                for (int i = 0; i < _ownShipRenderers.Count; i++)
                {
                    Renderer r = _ownShipRenderers[i];
                    if (r != null) r.forceRenderingOff = _ownShipPrevOff[i];
                }
            }
        }

        private void UpdateOpticalAimAndRender(float now, Unit lockedUnit, bool isBdaHold, Vector3 aimWorldPos, string tgtName, float tgtRadius, bool renderNow)
        {
            if (_optCamGo == null || _optCam == null) return;

            Vector3 toTgt = aimWorldPos - _optCamGo.transform.position;
            float distM = toTgt.magnitude;
            Vector3 dirWorld = distM > 0.05f ? (toTgt / distM) : aircraft.transform.forward;
            bool flirMode = distM > FlirRangeThresholdMeters;
            if (!flirMode) _flirHasFrame = false;

            _lastOptAimTime = now;
            if (!isBdaHold && lockedUnit != null) _optLockedUnit = lockedUnit;

            // Unclamped 360-degree spherical tracking (works smoothly ahead, abeam, above, below, and astern)
            Vector3 stableUp = Mathf.Abs(dirWorld.y) > 0.995f ? aircraft.transform.forward : Vector3.up;
            _optCamGo.transform.rotation = Quaternion.LookRotation(dirWorld, stableUp);

            float targetRadius = Mathf.Max(tgtRadius, 4f);
            float dynamicFov = Mathf.Clamp(
                2f * Mathf.Atan((targetRadius * 1.8f) / Mathf.Max(distM, 15f)) * Mathf.Rad2Deg,
                OptMinFovDeg,
                OptMaxFovDeg);
            _optCam.fieldOfView = _optZoomIdx == 0 ? dynamicFov : OptZoomFovs[_optZoomIdx];

            if (renderNow)
            {
                RenderOptCamUnobstructed(flirMode);
                if (flirMode && !_flirReadbackPending && _flirTex != null && SystemInfo.supportsAsyncGPUReadback)
                {
                    _flirReadbackPending = true;
                    AsyncGPUReadback.Request(_optRt, 0, TextureFormat.RGBA32, OnFlirReadbackComplete);
                }
            }

            Vector3 rel = aircraft.transform.InverseTransformDirection(dirWorld);
            float azDeg = Mathf.Atan2(rel.x, rel.z) * Mathf.Rad2Deg;
            float elDeg = Mathf.Asin(Mathf.Clamp(rel.y, -1f, 1f)) * Mathf.Rad2Deg;
            float zoomMag = 24f / Mathf.Max(OptMinFovDeg, _optCam.fieldOfView);

            _frameData.isFlirMode = flirMode;
            _frameData.isFlirBhot = _flirBhot;
            _frameData.optZoomLabel = OptZoomLabels[_optZoomIdx];
            _frameData.optZoomMag = zoomMag;
            _frameData.targetName = tgtName;
            _frameData.targetDistM = distM;
            _frameData.targetAzDeg = azDeg;
            _frameData.targetElDeg = elDeg;
            _frameData.targetAspectDeg = _lastLockedAspectDeg;
            _frameData.bdaRemainingSec = Mathf.Max(0f, _bdaHoldUntil - now);
            _frameData.opticalTexture = (flirMode && _flirHasFrame && _flirTex != null) ? (Texture)_flirTex : _optRt;
        }

        private void OnFlirReadbackComplete(AsyncGPUReadbackRequest req)
        {
            _flirReadbackPending = false;
            if (_isDestroyed || !_initialized || _flirTex == null || _flirBuf == null || req.hasError)
                return;

            try
            {
                NativeArray<Color32> src = req.GetData<Color32>();
                int count = Mathf.Min(src.Length, _flirBuf.Length);
                bool bhot = _flirBhot;
                for (int i = 0; i < count; i++)
                {
                    Color32 p = src[i];
                    int lum = (p.r * 54 + p.g * 183 + p.b * 19) >> 8;
                    int contrast = ((lum - 118) * 145) / 100 + 128;
                    byte g = (byte)Mathf.Clamp(contrast, 0, 255);
                    if (bhot) g = (byte)(255 - g);
                    _flirBuf[i] = new Color32(g, g, g, 255);
                }
                _flirTex.SetPixels32(_flirBuf);
                _flirTex.Apply(false, false);
                _flirHasFrame = true;
            }
            catch { }
        }

        private static string ShortenCode(string raw, int maxLen)
        {
            if (string.IsNullOrEmpty(raw)) return "WPN";
            string clean = raw.Trim().ToUpperInvariant();
            return clean.Length > maxLen ? clean.Substring(0, maxLen) : clean;
        }
    }
}


