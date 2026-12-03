using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace F15PIPeregrineMod
{
    /// <summary>
    /// Pure-Unity F-15PI Peregrine Wide Area Display (WAD) canvas & pixel renderer:
    /// - Left 65% (0.00..0.65 X): Wide tactical radar & moving-map with heading ticks,
    ///   range rings, AESA sweep cone, waypoint/route vector, and tracked contacts.
    /// - Top-Right 35% (0.65..1.00 X, 0.50..1.00 Y): Dynamic Attitude & AoA (alpha) display
    ///   when unlocked; automatically switches to Optical/FLIR camera feed with corner
    ///   reticles and target range/aspect overlay when locked.
    /// - Bottom-Right 35% (0.65..1.00 X, 0.00..0.50 Y): RectMask2D-clamped compact
    ///   STORES list (P1-P8 + BK-27 gun) and STATUS readout (top-down silhouette,
    ///   CHAFF/FLARE counts, DEWS: ON/OFF).
    /// Compiled with zero Assembly-CSharp dependency so it runs cleanly in both Unity Editor
    /// (prefab verification screenshots) and Nuclear Option runtime via F15PIPanoramaMfd.
    /// </summary>
    public class F15PIWadDisplayRenderer : MonoBehaviour
    {
        public const int TexW = 1536;
        public const int TexH = 568;

        // 65% Left Primary Radar / 35% Split-Right Column layout constants
        public const int LeftX0 = 6;
        public const int LeftW = 990;      // 6..996 (0.00..0.65 X)
        public const int RightX0 = 1004;
        public const int RightW = 526;     // 1004..1530 (0.65..1.00 X)

        public const int TopY0 = 286;
        public const int TopH = 276;       // 286..562 (0.50..1.00 Y)
        public const int BotY0 = 6;
        public const int BotH = 276;       // 6..282   (0.00..0.50 Y)

        // Left Radar scope geometry
        public const int RadarCx = LeftX0 + LeftW / 2; // 501
        public const int RadarCy = 286;
        public const int RadarRadius = 210;

        // Top-Right viewport box (shared between Attitude/AoA and Optical/FLIR)
        public const int RtViewX0 = RightX0 + 8;       // 1012
        public const int RtViewY0 = TopY0 + 8;         // 294
        public const int RtViewW = RightW - 16;        // 510
        public const int RtViewH = TopH - 44;          // 232 (294..526, leaving header strip 528..560)

        private const float SurfaceOffsetMeters = 0.004f; // +4 mm toward pilot

        public struct RadarContact
        {
            public float localX;
            public float localZ;
            public bool hostile;
            public bool airborne;
            public bool isLocked;
        }

        public struct RwrContact
        {
            public float bearingRad;
            public bool isLock;
        }

        public struct MissileThreat
        {
            public float localX;
            public float localZ;
        }

        public struct StoreSlot
        {
            public string label;
            public int ammo;
            public int fullAmmo;
            public bool selected;
            public bool isEcm;
            public bool active;
        }

        public struct WadFrameData
        {
            public float headingDeg;
            public float pitchDeg;
            public float rollDeg;
            public float iasKnots;
            public float mach;
            public float altFeet;
            public float radarAltFeet;
            public float aoaDeg;
            public float gForce;
            public float rpmRatio;
            public float fuelRatio;

            public float worldX;
            public float worldZ;
            public float radarRangeKm;
            public float sweepDeg;
            public int rwrCount;
            public int incomingMissileCount;
            public bool radarJammed;

            public bool hasWaypoint;
            public float waypointRelX;
            public float waypointRelZ;
            public string waypointLabel;

            public bool hasLockedTarget;
            public bool showOptics;
            public bool isBdaHold;
            public float bdaRemainingSec;
            public bool isFlirMode;
            public bool isFlirBhot;
            public string optZoomLabel;
            public float optZoomMag;
            public string targetName;
            public float targetDistM;
            public float targetAzDeg;
            public float targetElDeg;
            public float targetAspectDeg;
            public Texture opticalTexture;

            public string masterWeaponText;
            public bool gunSelected;
            public int gunAmmo;
            public int gunFullAmmo;
            public int chaffCount;
            public int flareCount;
            public bool hasJeff;
            public string jeffStatus;

            public List<RadarContact> contacts;
            public List<RwrContact> rwrContacts;
            public List<MissileThreat> missiles;
            public StoreSlot[] stores; // length 8 for P1..P8
        }

        public Transform mfdScreen;
        public Material donorScreenMat;

        private static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");
        private static readonly int MainTexId = Shader.PropertyToID("_MainTex");
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int ColorId = Shader.PropertyToID("_Color");

        // Saab Gripen E high-contrast dark-olive / phosphor green palette
        private static readonly Color32 ColClear = new Color32(0, 0, 0, 0);
        private static readonly Color32 ColBg = new Color32(4, 8, 5, 255);
        private static readonly Color32 ColPanelDark = new Color32(8, 17, 10, 255);
        private static readonly Color32 ColMapGrid = new Color32(13, 36, 20, 255);
        private static readonly Color32 ColBezelOlive = new Color32(34, 58, 30, 255);
        private static readonly Color32 ColBezelBright = new Color32(62, 110, 52, 255);
        private static readonly Color32 ColGridDim = new Color32(20, 78, 38, 255);
        private static readonly Color32 ColGreen = new Color32(40, 255, 90, 255);
        private static readonly Color32 ColGreenSoft = new Color32(36, 172, 78, 255);
        private static readonly Color32 ColGreenBright = new Color32(174, 255, 194, 255);
        private static readonly Color32 ColCyan = new Color32(84, 238, 255, 255);
        private static readonly Color32 ColBlue = new Color32(72, 168, 255, 255);
        private static readonly Color32 ColAmber = new Color32(255, 198, 48, 255);
        private static readonly Color32 ColRed = new Color32(255, 68, 64, 255);
        private static readonly Color32 ColWhite = new Color32(236, 252, 240, 255);
        private static readonly Color32 ColSky = new Color32(14, 56, 98, 255);
        private static readonly Color32 ColEarth = new Color32(56, 34, 16, 255);
        private static readonly Color32 ColRowSel = new Color32(18, 52, 58, 255);
        private static readonly Color32 ColRowGunSel = new Color32(54, 40, 12, 255);
        private static readonly Color OptReticleGreen = new Color(0.28f, 1f, 0.45f, 0.94f);

        private static int _nextRigSlot;
        private static Material _sharedMatteBlackMat;

        private int _rigSlot;
        private bool _initialized;
        private bool _lastOpticsActive;

        private GameObject _rig;
        private Camera _cam;
        private Canvas _canvas;
        private RenderTexture _rt;
        private Texture2D _tex;
        private RawImage _rawImg;
        private Color32[] _staticBg;
        private Color32[] _pixels;
        private Font _font;

        private GameObject _quadGo;
        private Mesh _quadMesh;
        private Material _displayMat;

        // Strict RectMask2D panel containers
        private RectTransform _leftPanelRt;
        private RectTransform _rightTopPanelRt;
        private RectTransform _rightBotPanelRt;

        // Left Radar Labels
        private Text _lblLeftHdr, _lblLeftStatus;
        private Text _lblLeftTopNav, _lblRightTopSens;
        private Text _lblLeftLock, _lblLeftWpn;
        private Text _lblCardN, _lblCardE, _lblCardS, _lblCardW;

        // Right-Top Labels (Default Attitude / AoA)
        private Text _lblRightTopHdr;
        private GameObject _attGroupRoot;
        private Text _lblHdg, _lblIas, _lblMach, _lblGForce, _lblAoaVal;
        private Text _lblAlt, _lblRalt, _lblRpmFuel;

        // Right-Top Optical / FLIR Overlay
        private GameObject _optOverlayRoot;
        private RawImage _optFeedImg;
        private Text _optLblTarget, _optLblModeZoom, _optLblAspect, _optLblRange;

        // Right-Bottom Clamped Stores & Status Labels
        private Text _lblBotStoresHdr, _lblBotStatusHdr;
        private readonly Text[] _lblStoreRows = new Text[8];
        private Text _lblGunRow;
        private Text _lblChaff, _lblFlare, _lblJeff;

        public bool IsInitialized { get { return _initialized; } }
        public Camera WadCamera { get { return _cam; } }
        public RenderTexture WadRenderTexture { get { return _rt; } }

        public void Initialize(Transform screenTransform, Material backingMat = null, bool editorPreviewTempRig = false)
        {
            if (_initialized) return;
            _initialized = true;
            _lastOpticsActive = false;

            if (screenTransform != null) mfdScreen = screenTransform;
            if (backingMat != null) donorScreenMat = backingMat;

            _rigSlot = ++_nextRigSlot;
            _font = LoadFont();

            _rig = new GameObject("F15PI_WAD_Rig_" + _rigSlot);
            _rig.transform.position = new Vector3((_rigSlot % 8) * 4096f, -12000f - (_rigSlot / 8) * 1500f, 0f);
            if (editorPreviewTempRig)
            {
                _rig.hideFlags = HideFlags.DontSave;
            }

            ApplyMatteBlackBacking(mfdScreen, donorScreenMat);

            _rt = new RenderTexture(TexW, TexH, 16, RenderTextureFormat.ARGB32)
            {
                name = "F15PI_WAD_RT_" + _rigSlot,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                useMipMap = false,
                antiAliasing = 1
            };
            _rt.Create();

            _tex = new Texture2D(TexW, TexH, TextureFormat.RGBA32, false)
            {
                name = "F15PI_WAD_Tex_" + _rigSlot,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };

            _staticBg = new Color32[TexW * TexH];
            _pixels = new Color32[TexW * TexH];
            BuildStaticBackground(_staticBg);

            int uiLayer = LayerMask.NameToLayer("UI");
            if (uiLayer < 0) uiLayer = 5;
            Vector3 origin = _rig.transform.position;

            GameObject camGo = new GameObject("WAD_Camera");
            camGo.transform.SetParent(_rig.transform, false);
            camGo.transform.position = origin + new Vector3(0f, 0f, -10f);
            _cam = camGo.AddComponent<Camera>();
            _cam.orthographic = true;
            _cam.orthographicSize = TexH * 0.5f;
            _cam.aspect = (float)TexW / TexH;
            _cam.nearClipPlane = 0.1f;
            _cam.farClipPlane = 50f;
            _cam.clearFlags = CameraClearFlags.SolidColor;
            _cam.backgroundColor = ColBg;
            _cam.cullingMask = 1 << uiLayer;
            _cam.targetTexture = _rt;
            _cam.allowHDR = false;
            _cam.allowMSAA = false;
            _cam.enabled = false;
            TryDisableUrpPostAndShadows(_cam);

            GameObject canvasGo = new GameObject("WAD_Canvas");
            canvasGo.layer = uiLayer;
            canvasGo.transform.SetParent(_rig.transform, false);
            _canvas = canvasGo.AddComponent<Canvas>();
            _canvas.renderMode = RenderMode.WorldSpace;
            _canvas.worldCamera = _cam;
            RectTransform cr = canvasGo.GetComponent<RectTransform>();
            cr.position = origin;
            cr.sizeDelta = new Vector2(TexW, TexH);
            cr.localScale = Vector3.one;

            GameObject rawGo = new GameObject("PixelLayer");
            rawGo.layer = uiLayer;
            rawGo.transform.SetParent(canvasGo.transform, false);
            _rawImg = rawGo.AddComponent<RawImage>();
            _rawImg.texture = _tex;
            _rawImg.color = Color.white;
            _rawImg.raycastTarget = false;
            RectTransform rawRt = _rawImg.rectTransform;
            rawRt.anchorMin = rawRt.anchorMax = rawRt.pivot = new Vector2(0.5f, 0.5f);
            rawRt.anchoredPosition = Vector2.zero;
            rawRt.sizeDelta = new Vector2(TexW, TexH);

            _leftPanelRt = CreateMaskedPanel(canvasGo.transform, "Left_RadarPanel", LeftX0, 6, LeftW, TexH - 12, uiLayer, Vector4.zero);
            _rightTopPanelRt = CreateMaskedPanel(canvasGo.transform, "RightTop_SensorAttitudePanel", RightX0, TopY0, RightW, TopH, uiLayer, new Vector4(4f, 4f, 4f, 4f));
            _rightBotPanelRt = CreateMaskedPanel(canvasGo.transform, "RightBottom_StoresStatusPanel", RightX0, BotY0, RightW, BotH, uiLayer, new Vector4(6f, 6f, 6f, 6f));

            BuildOpticalOverlay(_rightTopPanelRt, uiLayer);
            CreateLabels(uiLayer);

            if (mfdScreen != null)
            {
                _quadMesh = BuildDoubleSidedOffsetQuadMesh();
                _quadGo = new GameObject("F15PI_WAD_DisplayQuad_" + _rigSlot);
                if (editorPreviewTempRig) _quadGo.hideFlags = HideFlags.DontSave;
                _quadGo.layer = mfdScreen.gameObject.layer;
                _quadGo.transform.SetParent(mfdScreen, false);
                _quadGo.transform.localPosition = Vector3.zero;
                _quadGo.transform.localRotation = Quaternion.identity;
                _quadGo.transform.localScale = Vector3.one;

                MeshFilter qMf = _quadGo.AddComponent<MeshFilter>();
                qMf.sharedMesh = _quadMesh;
                MeshRenderer qMr = _quadGo.AddComponent<MeshRenderer>();
                qMr.enabled = true;
                qMr.forceRenderingOff = false;
                qMr.shadowCastingMode = ShadowCastingMode.Off;
                qMr.receiveShadows = false;

                Shader sh = Shader.Find("Universal Render Pipeline/Unlit")
                            ?? Shader.Find("Unlit/Texture")
                            ?? Shader.Find("Sprites/Default");
                _displayMat = new Material(sh) { name = "Mat_F15PI_WAD_Display_" + _rigSlot };
                if (editorPreviewTempRig) _displayMat.hideFlags = HideFlags.DontSave;
                if (_displayMat.HasProperty(BaseMapId)) _displayMat.SetTexture(BaseMapId, _rt);
                if (_displayMat.HasProperty(MainTexId)) _displayMat.SetTexture(MainTexId, _rt);
                if (_displayMat.HasProperty(BaseColorId)) _displayMat.SetColor(BaseColorId, Color.white);
                if (_displayMat.HasProperty(ColorId)) _displayMat.SetColor(ColorId, Color.white);
                if (_displayMat.HasProperty("_Cull")) _displayMat.SetInt("_Cull", (int)CullMode.Off);
                _displayMat.mainTexture = _rt;
                _displayMat.renderQueue = 3020;
                qMr.sharedMaterial = _displayMat;
            }
        }

        public void Release()
        {
            if (!_initialized && _rig == null && _quadGo == null && _rt == null && _tex == null)
                return;

            if (_cam != null) _cam.targetTexture = null;
            DestroyUnityObj(_quadGo); _quadGo = null;
            DestroyUnityObj(_quadMesh); _quadMesh = null;
            DestroyUnityObj(_displayMat); _displayMat = null;
            if (_rt != null) { _rt.Release(); DestroyUnityObj(_rt); _rt = null; }
            DestroyUnityObj(_tex); _tex = null;
            DestroyUnityObj(_rig); _rig = null;

            _cam = null;
            _canvas = null;
            _rawImg = null;
            _staticBg = null;
            _pixels = null;
            _leftPanelRt = null;
            _rightTopPanelRt = null;
            _rightBotPanelRt = null;
            _optOverlayRoot = null;
            _optFeedImg = null;
            _attGroupRoot = null;
            _lastOpticsActive = false;
            _initialized = false;
        }

        public void RenderFrame(ref WadFrameData data)
        {
            if (!_initialized || _pixels == null || _staticBg == null || _tex == null || _cam == null)
                return;

            Array.Copy(_staticBg, _pixels, _staticBg.Length);

            DrawLeftRadarZone(ref data);
            DrawRightTopZone(ref data);
            DrawRightBottomZone(ref data);

            _tex.SetPixels32(_pixels);
            _tex.Apply(false, false);

            _cam.Render();
        }

        /// <summary>
        /// Renders a representative sample WAD frame (for Unity Editor inspection & screenshots)
        /// showing either the default AoA/Attitude top-right mode or locked-target FLIR mode.
        /// </summary>
        public void RenderEditorSample(bool lockedFlirMode, Texture flirSampleTex = null)
        {
            var contacts = new List<RadarContact>();
            var rwr = new List<RwrContact>();
            var stores = new StoreSlot[8]
            {
                new StoreSlot { label = "P1  IRIS-T", ammo = 1, fullAmmo = 1, active = true },
                new StoreSlot { label = "P2  IRIS-T", ammo = 1, fullAmmo = 1, active = true },
                new StoreSlot { label = "P3  METEOR", ammo = 1, fullAmmo = 1, active = true, selected = true },
                new StoreSlot { label = "P4  METEOR", ammo = 1, fullAmmo = 1, active = true, selected = true },
                new StoreSlot { label = "P5  GBU-38", ammo = 1, fullAmmo = 1, active = true },
                new StoreSlot { label = "P6  GBU-38", ammo = 1, fullAmmo = 1, active = true },
                new StoreSlot { label = "P7  FUEL", ammo = 1, fullAmmo = 1, active = true },
                new StoreSlot { label = "P2  TGP/FLIR", ammo = 1, fullAmmo = 1, active = true, isEcm = true }
            };

            WadFrameData sample = new WadFrameData
            {
                headingDeg = 48f,
                pitchDeg = 4.2f,
                rollDeg = -7.5f,
                iasKnots = 542f,
                mach = 0.89f,
                altFeet = 14820f,
                radarAltFeet = 14800f,
                aoaDeg = 4.6f,
                gForce = 1.4f,
                rpmRatio = 0.88f,
                fuelRatio = 0.82f,
                worldX = 1240f,
                worldZ = 3420f,
                radarRangeKm = 60f,
                sweepDeg = 34f,
                rwrCount = rwr.Count,
                incomingMissileCount = 0,
                radarJammed = false,
                hasWaypoint = true,
                waypointRelX = 0.24f,
                waypointRelZ = 0.68f,
                waypointLabel = "WPT 1",
                hasLockedTarget = lockedFlirMode,
                showOptics = lockedFlirMode,
                isBdaHold = false,
                isFlirMode = lockedFlirMode,
                isFlirBhot = false,
                optZoomLabel = "AUTO",
                optZoomMag = 3.2f,
                targetName = "SU-27",
                targetDistM = 14200f,
                targetAzDeg = 18f,
                targetElDeg = -2f,
                targetAspectDeg = 135f,
                opticalTexture = flirSampleTex,
                masterWeaponText = "WPN: METEOR (2/2)",
                gunSelected = false,
                gunAmmo = 120,
                gunFullAmmo = 120,
                chaffCount = 36,
                flareCount = 48,
                hasJeff = true,
                jeffStatus = "ON",
                contacts = contacts,
                rwrContacts = rwr,
                missiles = null,
                stores = stores
            };

            RenderFrame(ref sample);
        }

        private void OnDestroy()
        {
            Release();
        }

        private static RectTransform CreateMaskedPanel(Transform canvasT, string name, int x0, int y0, int w, int h, int layer, Vector4 maskPad)
        {
            GameObject go = new GameObject(name);
            go.layer = layer;
            go.transform.SetParent(canvasT, false);
            RectTransform rt = go.AddComponent<RectTransform>();
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(w, h);
            rt.anchoredPosition = new Vector2((x0 + w * 0.5f) - TexW * 0.5f, (y0 + h * 0.5f) - TexH * 0.5f);
            RectMask2D mask = go.AddComponent<RectMask2D>();
            mask.enabled = true;
            mask.padding = maskPad;
            return rt;
        }

        private void BuildOpticalOverlay(Transform rightTopPanelT, int layer)
        {
            _optOverlayRoot = new GameObject("OptCamRoot");
            _optOverlayRoot.layer = layer;
            _optOverlayRoot.transform.SetParent(rightTopPanelT, false);
            RectTransform rootRt = _optOverlayRoot.AddComponent<RectTransform>();
            rootRt.anchorMin = rootRt.anchorMax = rootRt.pivot = new Vector2(0.5f, 0.5f);
            rootRt.sizeDelta = new Vector2(RtViewW, RtViewH);

            float rtCx = RightX0 + RightW * 0.5f;
            float rtCy = TopY0 + TopH * 0.5f;
            rootRt.anchoredPosition = new Vector2((RtViewX0 + RtViewW * 0.5f) - rtCx, (RtViewY0 + RtViewH * 0.5f) - rtCy);

            GameObject feedGo = new GameObject("OptFeed");
            feedGo.layer = layer;
            feedGo.transform.SetParent(_optOverlayRoot.transform, false);
            _optFeedImg = feedGo.AddComponent<RawImage>();
            _optFeedImg.color = Color.white;
            _optFeedImg.raycastTarget = false;
            RectTransform feedRt = _optFeedImg.rectTransform;
            feedRt.anchorMin = Vector2.zero;
            feedRt.anchorMax = Vector2.one;
            feedRt.offsetMin = Vector2.zero;
            feedRt.offsetMax = Vector2.zero;

            Transform ovT = _optOverlayRoot.transform;
            // Viewport border
            MakeOverlayLine(ovT, "BorderT", 0f, RtViewH * 0.5f - 1f, RtViewW, 2f, OptReticleGreen, layer);
            MakeOverlayLine(ovT, "BorderB", 0f, -RtViewH * 0.5f + 1f, RtViewW, 2f, OptReticleGreen, layer);
            MakeOverlayLine(ovT, "BorderL", -RtViewW * 0.5f + 1f, 0f, 2f, RtViewH, OptReticleGreen, layer);
            MakeOverlayLine(ovT, "BorderR", RtViewW * 0.5f - 1f, 0f, 2f, RtViewH, OptReticleGreen, layer);

            // Corner targeting L-brackets
            float cxOff = RtViewW * 0.5f - 14f;
            float cyOff = RtViewH * 0.5f - 14f;
            const float cArm = 28f;
            MakeOverlayLine(ovT, "CnrTL_H", -cxOff + cArm * 0.5f, cyOff, cArm, 3f, OptReticleGreen, layer);
            MakeOverlayLine(ovT, "CnrTL_V", -cxOff, cyOff - cArm * 0.5f, 3f, cArm, OptReticleGreen, layer);
            MakeOverlayLine(ovT, "CnrTR_H", cxOff - cArm * 0.5f, cyOff, cArm, 3f, OptReticleGreen, layer);
            MakeOverlayLine(ovT, "CnrTR_V", cxOff, cyOff - cArm * 0.5f, 3f, cArm, OptReticleGreen, layer);
            MakeOverlayLine(ovT, "CnrBL_H", -cxOff + cArm * 0.5f, -cyOff, cArm, 3f, OptReticleGreen, layer);
            MakeOverlayLine(ovT, "CnrBL_V", -cxOff, -cyOff + cArm * 0.5f, 3f, cArm, OptReticleGreen, layer);
            MakeOverlayLine(ovT, "CnrBR_H", cxOff - cArm * 0.5f, -cyOff, cArm, 3f, OptReticleGreen, layer);
            MakeOverlayLine(ovT, "CnrBR_V", cxOff, -cyOff + cArm * 0.5f, 3f, cArm, OptReticleGreen, layer);

            // Center crosshair & gate brackets
            MakeOverlayLine(ovT, "CrossL", -26f, 0f, 26f, 2f, OptReticleGreen, layer);
            MakeOverlayLine(ovT, "CrossR", 26f, 0f, 26f, 2f, OptReticleGreen, layer);
            MakeOverlayLine(ovT, "CrossU", 0f, 22f, 22f, 2f, OptReticleGreen, layer, vertical: true);
            MakeOverlayLine(ovT, "CrossD", 0f, -22f, 22f, 2f, OptReticleGreen, layer, vertical: true);
            MakeOverlayLine(ovT, "CenterPip", 0f, 0f, 3f, 3f, OptReticleGreen, layer);

            const float gx = 42f, gy = 30f, gArm = 14f;
            MakeOverlayLine(ovT, "GateTL_H", -gx + gArm * 0.5f, gy, gArm, 2f, OptReticleGreen, layer);
            MakeOverlayLine(ovT, "GateTL_V", -gx, gy - gArm * 0.5f, 2f, gArm, OptReticleGreen, layer);
            MakeOverlayLine(ovT, "GateTR_H", gx - gArm * 0.5f, gy, gArm, 2f, OptReticleGreen, layer);
            MakeOverlayLine(ovT, "GateTR_V", gx, gy - gArm * 0.5f, 2f, gArm, OptReticleGreen, layer);
            MakeOverlayLine(ovT, "GateBL_H", -gx + gArm * 0.5f, -gy, gArm, 2f, OptReticleGreen, layer);
            MakeOverlayLine(ovT, "GateBL_V", -gx, -gy + gArm * 0.5f, 2f, gArm, OptReticleGreen, layer);
            MakeOverlayLine(ovT, "GateBR_H", gx - gArm * 0.5f, -gy, gArm, 2f, OptReticleGreen, layer);
            MakeOverlayLine(ovT, "GateBR_V", gx, -gy + gArm * 0.5f, 2f, gArm, OptReticleGreen, layer);

            _optLblTarget = MakeOverlayText(ovT, "OptTgt", -RtViewW * 0.5f + 22f, RtViewH * 0.5f - 18f, 260f, 26f, 17, OptReticleGreen, TextAnchor.UpperLeft, new Vector2(0f, 1f), layer);
            _optLblModeZoom = MakeOverlayText(ovT, "OptZoom", RtViewW * 0.5f - 22f, RtViewH * 0.5f - 18f, 200f, 26f, 17, OptReticleGreen, TextAnchor.UpperRight, new Vector2(1f, 1f), layer);
            _optLblAspect = MakeOverlayText(ovT, "OptAsp", -RtViewW * 0.5f + 22f, -RtViewH * 0.5f + 18f, 240f, 24f, 16, OptReticleGreen, TextAnchor.LowerLeft, new Vector2(0f, 0f), layer);
            _optLblRange = MakeOverlayText(ovT, "OptRng", RtViewW * 0.5f - 22f, -RtViewH * 0.5f + 18f, 250f, 24f, 17, OptReticleGreen, TextAnchor.LowerRight, new Vector2(1f, 0f), layer);

            _optOverlayRoot.SetActive(false);
        }

        private void CreateLabels(int layer)
        {
            // 1. Left 65% Wide Tactical Radar & Moving Map (LeftX0=6..996, cy=284)
            float lcx = LeftX0 + LeftW * 0.5f;
            float lcy = 6f + (TexH - 12f) * 0.5f;
            _lblLeftHdr = MakePanelSpanLabel(_leftPanelRt, lcx, lcy, "LHdr", LeftX0 + 18f, LeftX0 + 520f, TexH - 22f, 26f, 21, ColGreenBright, TextAnchor.MiddleLeft, layer);
            _lblLeftStatus = MakePanelSpanLabel(_leftPanelRt, lcx, lcy, "LStat", LeftX0 + 520f, LeftX0 + LeftW - 18f, TexH - 22f, 26f, 18, ColCyan, TextAnchor.MiddleRight, layer);

            _lblLeftTopNav = MakePanelSpanLabel(_leftPanelRt, lcx, lcy, "LTopNav", LeftX0 + 18f, LeftX0 + 275f, 470f, 80f, 16, ColGreenBright, TextAnchor.UpperLeft, layer);
            _lblRightTopSens = MakePanelSpanLabel(_leftPanelRt, lcx, lcy, "RTopSens", LeftX0 + LeftW - 275f, LeftX0 + LeftW - 18f, 470f, 80f, 16, ColCyan, TextAnchor.UpperRight, layer);

            _lblCardN = MakePanelLabel(_leftPanelRt, lcx, lcy, "CardN", RadarCx, RadarCy + RadarRadius + 16f, 54f, 22f, 16, ColGreenBright, TextAnchor.MiddleCenter, layer);
            _lblCardE = MakePanelLabel(_leftPanelRt, lcx, lcy, "CardE", RadarCx + RadarRadius + 22f, RadarCy, 44f, 22f, 16, ColGreenBright, TextAnchor.MiddleCenter, layer);
            _lblCardS = MakePanelLabel(_leftPanelRt, lcx, lcy, "CardS", RadarCx, RadarCy - RadarRadius - 16f, 54f, 22f, 16, ColGreenBright, TextAnchor.MiddleCenter, layer);
            _lblCardW = MakePanelLabel(_leftPanelRt, lcx, lcy, "CardW", RadarCx - RadarRadius - 22f, RadarCy, 44f, 22f, 16, ColGreenBright, TextAnchor.MiddleCenter, layer);
            _lblCardN.text = "HDG"; _lblCardE.text = "90"; _lblCardS.text = "180"; _lblCardW.text = "270";

            _lblLeftLock = MakePanelSpanLabel(_leftPanelRt, lcx, lcy, "LLock", LeftX0 + 22f, LeftX0 + 270f, 75f, 52f, 16, ColAmber, TextAnchor.MiddleLeft, layer);
            _lblLeftWpn = MakePanelSpanLabel(_leftPanelRt, lcx, lcy, "LWpn", LeftX0 + LeftW - 270f, LeftX0 + LeftW - 22f, 75f, 52f, 16, ColGreenBright, TextAnchor.MiddleRight, layer);

            string[] leftKeys = { "RNG [F7]", "RWR", "MOV MAP", "A/A - A/G" };
            float slotW = (LeftW - 36f) / leftKeys.Length;
            for (int i = 0; i < leftKeys.Length; i++)
            {
                float cx = LeftX0 + 18f + slotW * (i + 0.5f);
                MakePanelLabel(_leftPanelRt, lcx, lcy, "LKey_" + i, cx, 23f, slotW - 8f, 22f, 15, ColGreenBright, TextAnchor.MiddleCenter, layer).text = leftKeys[i];
            }

            // 2. Right-Top Dynamic Window: Attitude & AoA (default) <-> Optical/FLIR (locked)
            float rtcx = RightX0 + RightW * 0.5f;
            float rtcy = TopY0 + TopH * 0.5f;
            _lblRightTopHdr = MakePanelSpanLabel(_rightTopPanelRt, rtcx, rtcy, "RTHdr", RightX0 + 12f, RightX0 + RightW - 12f, TopY0 + TopH - 18f, 24f, 18, ColGreenBright, TextAnchor.MiddleCenter, layer);

            _attGroupRoot = new GameObject("RightTopAttitudeAoA");
            _attGroupRoot.layer = layer;
            _attGroupRoot.transform.SetParent(_rightTopPanelRt, false);
            RectTransform attRt = _attGroupRoot.AddComponent<RectTransform>();
            attRt.anchorMin = attRt.anchorMax = attRt.pivot = new Vector2(0.5f, 0.5f);
            attRt.sizeDelta = new Vector2(RightW, TopH);
            attRt.anchoredPosition = Vector2.zero;

            _lblHdg = MakePanelLabel(_attGroupRoot.transform, rtcx, rtcy, "AttHdg", RtViewX0 + RtViewW * 0.5f, RtViewY0 + RtViewH - 22f, 110f, 24f, 17, ColGreenBright, TextAnchor.MiddleCenter, layer);
            _lblIas = MakePanelLabel(_attGroupRoot.transform, rtcx, rtcy, "AttIas", RightX0 + 50f, RtViewY0 + 180f, 76f, 34f, 23, ColWhite, TextAnchor.MiddleCenter, layer);
            _lblMach = MakePanelLabel(_attGroupRoot.transform, rtcx, rtcy, "AttMach", RightX0 + 50f, RtViewY0 + 150f, 76f, 22f, 15, ColCyan, TextAnchor.MiddleCenter, layer);
            _lblGForce = MakePanelLabel(_attGroupRoot.transform, rtcx, rtcy, "AttG", RightX0 + 50f, RtViewY0 + 114f, 76f, 24f, 15, ColWhite, TextAnchor.MiddleCenter, layer);
            _lblAoaVal = MakePanelLabel(_attGroupRoot.transform, rtcx, rtcy, "AttAoa", RightX0 + 50f, RtViewY0 + 54f, 78f, 54f, 17, ColGreenBright, TextAnchor.MiddleCenter, layer);

            _lblAlt = MakePanelLabel(_attGroupRoot.transform, rtcx, rtcy, "AttAlt", RightX0 + RightW - 50f, RtViewY0 + 180f, 78f, 34f, 21, ColWhite, TextAnchor.MiddleCenter, layer);
            _lblRalt = MakePanelLabel(_attGroupRoot.transform, rtcx, rtcy, "AttRalt", RightX0 + RightW - 50f, RtViewY0 + 150f, 78f, 22f, 14, ColGreen, TextAnchor.MiddleCenter, layer);
            _lblRpmFuel = MakePanelLabel(_attGroupRoot.transform, rtcx, rtcy, "AttRpmFuel", RightX0 + RightW - 50f, RtViewY0 + 70f, 78f, 76f, 14, ColCyan, TextAnchor.MiddleCenter, layer);

            // 3. Right-Bottom Bounded Stores & Defensive Status (RectMask2D strictly clamped)
            float rbcx = RightX0 + RightW * 0.5f;
            float rbcy = BotY0 + BotH * 0.5f;
            _lblBotStoresHdr = MakePanelSpanLabel(_rightBotPanelRt, rbcx, rbcy, "RBStoresHdr", RightX0 + 14f, RightX0 + 280f, BotY0 + BotH - 18f, 24f, 17, ColGreenBright, TextAnchor.MiddleLeft, layer);
            _lblBotStatusHdr = MakePanelSpanLabel(_rightBotPanelRt, rbcx, rbcy, "RBStatusHdr", RightX0 + 292f, RightX0 + RightW - 14f, BotY0 + BotH - 18f, 24f, 17, ColCyan, TextAnchor.MiddleCenter, layer);
            _lblBotStoresHdr.text = "STORES (P1-P8)";
            _lblBotStatusHdr.text = "DEF STATUS";

            // 8 compact rows strictly clamped inside Left side of Bottom-Right box (x = 1018..1280, y = 72..242)
            for (int i = 0; i < 8; i++)
            {
                float ry = BotY0 + 225f - i * 21f;
                Text rowTxt = MakePanelSpanLabel(_rightBotPanelRt, rbcx, rbcy, "StoreRow_" + (i + 1), RightX0 + 18f, RightX0 + 276f, ry, 20f, 14, ColWhite, TextAnchor.MiddleLeft, layer);
                rowTxt.horizontalOverflow = HorizontalWrapMode.Wrap;
                rowTxt.verticalOverflow = VerticalWrapMode.Truncate;
                _lblStoreRows[i] = rowTxt;
            }

            _lblGunRow = MakePanelSpanLabel(_rightBotPanelRt, rbcx, rbcy, "GunRow", RightX0 + 18f, RightX0 + 276f, BotY0 + 30f, 28f, 15, ColGreenBright, TextAnchor.MiddleCenter, layer);
            _lblGunRow.horizontalOverflow = HorizontalWrapMode.Wrap;
            _lblGunRow.verticalOverflow = VerticalWrapMode.Truncate;

            // Right side defensive counters + JEFF EW pill (x = 1296..1518)
            _lblChaff = MakePanelSpanLabel(_rightBotPanelRt, rbcx, rbcy, "ChaffLbl", RightX0 + 296f, RightX0 + RightW - 16f, BotY0 + 94f, 22f, 15, ColCyan, TextAnchor.MiddleCenter, layer);
            _lblFlare = MakePanelSpanLabel(_rightBotPanelRt, rbcx, rbcy, "FlareLbl", RightX0 + 296f, RightX0 + RightW - 16f, BotY0 + 70f, 22f, 15, ColAmber, TextAnchor.MiddleCenter, layer);
            _lblJeff = MakePanelSpanLabel(_rightBotPanelRt, rbcx, rbcy, "JeffLbl", RightX0 + 296f, RightX0 + RightW - 16f, BotY0 + 34f, 28f, 16, ColGreenBright, TextAnchor.MiddleCenter, layer);
        }

        private void BuildStaticBackground(Color32[] buf)
        {
            for (int i = 0; i < buf.Length; i++) buf[i] = ColBg;

            // 3 Saab dark-olive panels: Left 65% + RightTop 35% + RightBottom 35%
            DrawPanelFrame(buf, LeftX0, 6, LeftW, TexH - 12);
            DrawPanelFrame(buf, RightX0, TopY0, RightW, TopH);
            DrawPanelFrame(buf, RightX0, BotY0, RightW, BotH);

            // Dividers: Vertical 65/35 + Horizontal 50/50 on Right column
            FillRect(buf, LeftX0 + LeftW + 2, 10, 4, TexH - 20, ColBezelBright);
            FillRect(buf, RightX0 + 4, TopY0 - 4, RightW - 8, 4, ColBezelBright);

            // Headers
            DrawLine(buf, LeftX0 + 6, TexH - 36, LeftX0 + LeftW - 6, TexH - 36, ColBezelBright, 2);
            DrawLine(buf, RightX0 + 6, TopY0 + TopH - 34, RightX0 + RightW - 6, TopY0 + TopH - 34, ColBezelBright, 2);
            DrawLine(buf, RightX0 + 6, BotY0 + BotH - 34, RightX0 + RightW - 6, BotY0 + BotH - 34, ColBezelBright, 2);

            // Left Radar softkey bar & scope perimeter
            DrawSoftkeyBoxes(buf, LeftX0, LeftW, 4);

            // Right-Top viewport outline
            DrawRectOutline(buf, RtViewX0 - 2, RtViewY0 - 2, RtViewW + 4, RtViewH + 4, ColBezelBright, 2);

            // Right-Bottom inner STORES & STATUS sub-boxes
            DrawRectOutline(buf, RightX0 + 12, BotY0 + 10, 270, BotH - 50, ColBezelOlive, 2);
            DrawRectOutline(buf, RightX0 + 288, BotY0 + 10, RightW - 300, BotH - 50, ColBezelOlive, 2);
            // Gun box inside bottom of STORES
            DrawRectOutline(buf, RightX0 + 16, BotY0 + 14, 262, 34, ColBezelBright, 2);
        }

        private void DrawLeftRadarZone(ref WadFrameData d)
        {
            // Moving-map grid inside Left Panel above softkeys (x=14..988, y=46..520)
            int mapX0 = LeftX0 + 8, mapX1 = LeftX0 + LeftW - 8;
            int mapY0 = 46, mapY1 = TexH - 42;
            const float gridWorldSpacingM = 8000f;
            float maxRangeM = Mathf.Max(5000f, d.radarRangeKm * 1000f);
            float pxPerM = RadarRadius / maxRangeM;
            int stepPx = Mathf.Clamp(Mathf.RoundToInt(gridWorldSpacingM * pxPerM), 36, 110);

            int offX = Mathf.RoundToInt((d.worldX % gridWorldSpacingM) * pxPerM);
            int offY = Mathf.RoundToInt((d.worldZ % gridWorldSpacingM) * pxPerM);

            for (int x = mapX0 + ((RadarCx - offX - mapX0) % stepPx + stepPx) % stepPx; x < mapX1; x += stepPx)
                DrawLineClipped(_pixels, x, mapY0, x, mapY1, mapX0, mapY0, mapX1, mapY1, ColMapGrid, 1);
            for (int y = mapY0 + ((RadarCy - offY - mapY0) % stepPx + stepPx) % stepPx; y < mapY1; y += stepPx)
                DrawLineClipped(_pixels, mapX0, y, mapX1, y, mapX0, mapY0, mapX1, mapY1, ColMapGrid, 1);

            // Range rings (3 concentric rings) + compass tick marks + AESA +/-60 deg scan cone
            for (int r = 1; r <= 3; r++)
                DrawCircleThick(_pixels, RadarCx, RadarCy, (RadarRadius * r) / 3, ColGridDim, r == 3 ? 3 : 2);
            DrawLine(_pixels, RadarCx - RadarRadius, RadarCy, RadarCx + RadarRadius, RadarCy, ColGridDim, 2);
            DrawLine(_pixels, RadarCx, RadarCy - RadarRadius, RadarCx, RadarCy + RadarRadius, ColGridDim, 2);

            for (int deg = 0; deg < 360; deg += 30)
            {
                float rad = deg * Mathf.Deg2Rad;
                int rx0 = RadarCx + Mathf.RoundToInt(Mathf.Sin(rad) * (RadarRadius - 6));
                int ry0 = RadarCy + Mathf.RoundToInt(Mathf.Cos(rad) * (RadarRadius - 6));
                int rx1 = RadarCx + Mathf.RoundToInt(Mathf.Sin(rad) * RadarRadius);
                int ry1 = RadarCy + Mathf.RoundToInt(Mathf.Cos(rad) * RadarRadius);
                DrawLine(_pixels, rx0, ry0, rx1, ry1, ColGreenSoft, 2);
            }

            float sin60 = Mathf.Sin(60f * Mathf.Deg2Rad);
            float cos60 = Mathf.Cos(60f * Mathf.Deg2Rad);
            DrawLine(_pixels, RadarCx, RadarCy, RadarCx + Mathf.RoundToInt(sin60 * RadarRadius), RadarCy + Mathf.RoundToInt(cos60 * RadarRadius), ColBezelBright, 2);
            DrawLine(_pixels, RadarCx, RadarCy, RadarCx - Mathf.RoundToInt(sin60 * RadarRadius), RadarCy + Mathf.RoundToInt(cos60 * RadarRadius), ColBezelBright, 2);

            // Waypoint / Nav route line + diamond waypoint marker
            if (d.hasWaypoint)
            {
                float wxN = Mathf.Clamp(d.waypointRelX, -0.92f, 0.92f);
                float wzN = Mathf.Clamp(d.waypointRelZ, -0.92f, 0.92f);
                int wx = RadarCx + Mathf.RoundToInt(wxN * RadarRadius);
                int wy = RadarCy + Mathf.RoundToInt(wzN * RadarRadius);
                DrawDashedLineClipped(_pixels, RadarCx, RadarCy, wx, wy, mapX0, mapY0, mapX1, mapY1, ColCyan, 2, 10, 6);
                DrawLine(_pixels, wx, wy + 7, wx + 7, wy, ColCyan, 2);
                DrawLine(_pixels, wx + 7, wy, wx, wy - 7, ColCyan, 2);
                DrawLine(_pixels, wx, wy - 7, wx - 7, wy, ColCyan, 2);
                DrawLine(_pixels, wx - 7, wy, wx, wy + 7, ColCyan, 2);
            }

            // Spinning radar sweep beam + decay trails
            for (int trail = 4; trail >= 1; trail--)
            {
                float tAng = (d.sweepDeg - trail * 4.0f) * Mathf.Deg2Rad;
                int tx = RadarCx + Mathf.RoundToInt(Mathf.Sin(tAng) * RadarRadius);
                int ty = RadarCy + Mathf.RoundToInt(Mathf.Cos(tAng) * RadarRadius);
                DrawLine(_pixels, RadarCx, RadarCy, tx, ty, trail <= 2 ? ColGreenSoft : ColGridDim, 2);
            }
            float sweepRad = d.sweepDeg * Mathf.Deg2Rad;
            int sx = RadarCx + Mathf.RoundToInt(Mathf.Sin(sweepRad) * RadarRadius);
            int sy = RadarCy + Mathf.RoundToInt(Mathf.Cos(sweepRad) * RadarRadius);
            DrawLine(_pixels, RadarCx, RadarCy, sx, sy, ColGreenBright, 3);

            // Ownship delta symbol
            DrawLine(_pixels, RadarCx, RadarCy + 12, RadarCx - 9, RadarCy - 8, ColWhite, 3);
            DrawLine(_pixels, RadarCx, RadarCy + 12, RadarCx + 9, RadarCy - 8, ColWhite, 3);
            DrawLine(_pixels, RadarCx - 9, RadarCy - 8, RadarCx + 9, RadarCy - 8, ColWhite, 2);

            // Tracked air & ground contacts
            int trkCount = 0;
            if (d.contacts != null)
            {
                trkCount = d.contacts.Count;
                for (int i = 0; i < d.contacts.Count; i++)
                {
                    RadarContact b = d.contacts[i];
                    int bx = RadarCx + Mathf.RoundToInt(b.localX * RadarRadius);
                    int by = RadarCy + Mathf.RoundToInt(b.localZ * RadarRadius);
                    if ((bx - RadarCx) * (bx - RadarCx) + (by - RadarCy) * (by - RadarCy) > RadarRadius * RadarRadius)
                        continue;

                    if (b.hostile)
                    {
                        // Hostile flying aircraft: crisp closed red triangle
                        DrawLine(_pixels, bx, by + 8, bx - 7, by - 6, ColRed, 3);
                        DrawLine(_pixels, bx, by + 8, bx + 7, by - 6, ColRed, 3);
                        DrawLine(_pixels, bx - 7, by - 6, bx + 7, by - 6, ColRed, 3);
                    }
                    else
                    {
                        // Friendly/allied flying aircraft: crisp blue circle
                        DrawCircleThick(_pixels, bx, by, 7, ColBlue, 2);
                    }
                    if (b.isLocked)
                    {
                        DrawRectOutline(_pixels, bx - 12, by - 12, 24, 24, ColAmber, 3);
                    }
                }
            }

            // RWR perimeter bearing strobes
            if (d.rwrContacts != null)
            {
                for (int i = 0; i < d.rwrContacts.Count; i++)
                {
                    RwrContact rc = d.rwrContacts[i];
                    int rx0 = RadarCx + Mathf.RoundToInt(Mathf.Sin(rc.bearingRad) * (RadarRadius - 14));
                    int ry0 = RadarCy + Mathf.RoundToInt(Mathf.Cos(rc.bearingRad) * (RadarRadius - 14));
                    int rx1 = RadarCx + Mathf.RoundToInt(Mathf.Sin(rc.bearingRad) * (RadarRadius + 7));
                    int ry1 = RadarCy + Mathf.RoundToInt(Mathf.Cos(rc.bearingRad) * (RadarRadius + 7));
                    DrawLine(_pixels, rx0, ry0, rx1, ry1, rc.isLock ? ColRed : ColAmber, 3);
                }
            }

            // Incoming MWS missiles
            if (d.missiles != null)
            {
                for (int i = 0; i < d.missiles.Count; i++)
                {
                    MissileThreat mt = d.missiles[i];
                    int mx = RadarCx + Mathf.RoundToInt(Mathf.Clamp(mt.localX, -0.95f, 0.95f) * RadarRadius);
                    int my = RadarCy + Mathf.RoundToInt(Mathf.Clamp(mt.localZ, -0.95f, 0.95f) * RadarRadius);
                    DrawLine(_pixels, mx - 6, my - 6, mx + 6, my + 6, ColRed, 3);
                    DrawLine(_pixels, mx - 6, my + 6, mx + 6, my - 6, ColRed, 3);
                }
            }

            // Bottom corner readout boxes (kept strictly outside the radar circle x=291..711!)
            DrawRectOutline(_pixels, LeftX0 + 12, 48, 270, 74, ColBezelOlive, 2);
            DrawRectOutline(_pixels, LeftX0 + LeftW - 282, 48, 270, 74, ColBezelOlive, 2);

            _lblLeftHdr.text = string.Format("CAPTOR-E AESA   {0:0} KM", d.radarRangeKm);
            _lblLeftStatus.color = d.incomingMissileCount > 0 ? ColRed : (d.radarJammed ? ColAmber : ColCyan);
            _lblLeftStatus.text = d.incomingMissileCount > 0
                ? string.Format("! MISSILE WARNING ({0}) !", d.incomingMissileCount)
                : (d.radarJammed ? string.Format("ECM JAM   TRK {0}", trkCount) : string.Format("AESA ACTIVE   TRK {0}   RWR {1}", trkCount, d.rwrCount));

            int hdgInt = ((Mathf.RoundToInt(d.headingDeg) % 360) + 360) % 360;
            _lblCardN.text = string.Format("{0:D3}", hdgInt);
            _lblCardE.text = string.Format("{0:D3}", (hdgInt + 90) % 360);
            _lblCardS.text = string.Format("{0:D3}", (hdgInt + 180) % 360);
            _lblCardW.text = string.Format("{0:D3}", (hdgInt + 270) % 360);

            _lblLeftTopNav.text = d.hasWaypoint
                ? string.Format("HDG {0:D3}\nNAV: {1}", hdgInt, d.waypointLabel ?? "WPT")
                : string.Format("HDG {0:D3}\nMOV MAP ACTIVE", hdgInt);

            _lblRightTopSens.text = string.Format("SCAN +/-60\nMWS: {0}  RWR: {1}", d.incomingMissileCount, d.rwrCount);

            if (d.hasLockedTarget)
            {
                _lblLeftLock.color = ColAmber;
                _lblLeftLock.text = string.Format("LOCK: {0}\nRNG {1:0.1} KM", d.targetName ?? "TARGET", d.targetDistM * 0.001f);
            }
            else
            {
                _lblLeftLock.color = ColGreenSoft;
                _lblLeftLock.text = "LOCK: NONE\nAESA SEARCH";
            }

            _lblLeftWpn.color = ColGreenBright;
            _lblLeftWpn.text = d.masterWeaponText ?? "MASTER WPN: SAFE";
        }

        private void DrawRightTopZone(ref WadFrameData d)
        {
            if (d.showOptics != _lastOpticsActive)
            {
                _lastOpticsActive = d.showOptics;
                if (_optOverlayRoot != null) _optOverlayRoot.SetActive(d.showOptics);
                if (_attGroupRoot != null) _attGroupRoot.SetActive(!d.showOptics);
            }

            if (d.showOptics)
            {
                FillRect(_pixels, RtViewX0, RtViewY0, RtViewW, RtViewH, ColClear);

                if (_optFeedImg != null)
                {
                    _optFeedImg.texture = d.opticalTexture;
                    _optFeedImg.color = d.opticalTexture != null ? Color.white : new Color(0.06f, 0.14f, 0.08f, 1f);
                }

                string modeLong = d.isFlirMode ? (d.isFlirBhot ? "FLIR BHOT [F9]" : "FLIR WHOT [F9]") : "EO COLOR";
                string modeShort = d.isFlirMode ? (d.isFlirBhot ? "BHOT" : "WHOT") : "EO";
                if (d.isBdaHold)
                {
                    _lblRightTopHdr.color = ColRed;
                    _lblRightTopHdr.text = string.Format("IMPACT / BDA HOLD  {0:0.0}S", Mathf.Max(0f, d.bdaRemainingSec));
                    if (_optLblTarget != null) _optLblTarget.text = "IMPACT: " + (d.targetName ?? "TARGET");
                }
                else
                {
                    _lblRightTopHdr.color = d.isFlirMode ? ColCyan : ColAmber;
                    _lblRightTopHdr.text = string.Format("TGP {0} [{1}]", modeLong, d.optZoomLabel ?? "AUTO");
                    if (_optLblTarget != null) _optLblTarget.text = "TGT: " + (d.targetName ?? "TARGET");
                }

                float distNm = d.targetDistM / 1852f;
                int asp = ((Mathf.RoundToInt(d.targetAspectDeg) % 360) + 360) % 360;
                if (_optLblModeZoom != null) _optLblModeZoom.text = string.Format("{0} {1:0.0}X", modeShort, d.optZoomMag);
                if (_optLblAspect != null) _optLblAspect.text = string.Format("AZ {0:+0;-0;0} EL {1:+0;-0;0} ASP {2:D3}", Mathf.RoundToInt(d.targetAzDeg), Mathf.RoundToInt(d.targetElDeg), asp);
                if (_optLblRange != null) _optLblRange.text = string.Format("RNG {0:0.1} NM ({1:0.1}KM)", distNm, d.targetDistM * 0.001f);
                return;
            }

            // Default Mode: Clean Fighter Attitude & AoA (alpha) Display
            _lblRightTopHdr.color = ColGreenBright;
            _lblRightTopHdr.text = "ATTITUDE / AOA (ALPHA)";

            // Center ADI inside RtView (x = 1094..1440 [346px], y = 298..522 [224px])
            int ax0 = RightX0 + 90, ax1 = RightX0 + RightW - 90;
            int ay0 = RtViewY0 + 6, ay1 = RtViewY0 + RtViewH - 6;
            int acx = (ax0 + ax1) / 2;
            int acy = (ay0 + ay1) / 2;

            DrawRectOutline(_pixels, ax0 - 2, ay0 - 2, (ax1 - ax0) + 4, (ay1 - ay0) + 4, ColBezelBright, 2);

            float rollRad = -d.rollDeg * Mathf.Deg2Rad;
            float cosR = Mathf.Cos(rollRad), sinR = Mathf.Sin(rollRad);
            const float pxPerDeg = 3.8f;

            for (int y = ay0; y < ay1; y++)
            {
                int dy = y - acy;
                int rowOff = y * TexW;
                for (int x = ax0; x < ax1; x++)
                {
                    int dx = x - acx;
                    float upVal = dx * sinR + dy * cosR + d.pitchDeg * pxPerDeg;
                    _pixels[rowOff + x] = upVal >= 0f ? ColSky : ColEarth;
                }
            }

            DrawAdiPitchBar(acx, acy, ax0, ax1, ay0, ay1, cosR, sinR, d.pitchDeg * pxPerDeg, 128, ColWhite, 3);
            DrawAdiPitchBar(acx, acy, ax0, ax1, ay0, ay1, cosR, sinR, (d.pitchDeg - 15f) * pxPerDeg, 54, ColCyan, 2);
            DrawAdiPitchBar(acx, acy, ax0, ax1, ay0, ay1, cosR, sinR, (d.pitchDeg + 15f) * pxPerDeg, 54, ColAmber, 2);
            DrawAdiPitchBar(acx, acy, ax0, ax1, ay0, ay1, cosR, sinR, (d.pitchDeg - 30f) * pxPerDeg, 36, ColCyan, 2);
            DrawAdiPitchBar(acx, acy, ax0, ax1, ay0, ay1, cosR, sinR, (d.pitchDeg + 30f) * pxPerDeg, 36, ColAmber, 2);

            // Flight Path Vector (velocity circle shifted by -AoA)
            int fpvY = Mathf.Clamp(acy - Mathf.RoundToInt(d.aoaDeg * pxPerDeg), ay0 + 18, ay1 - 18);
            DrawCircle(_pixels, acx, fpvY, 8, ColGreenBright);
            DrawLine(_pixels, acx - 16, fpvY, acx - 8, fpvY, ColGreenBright, 2);
            DrawLine(_pixels, acx + 8, fpvY, acx + 16, fpvY, ColGreenBright, 2);
            DrawLine(_pixels, acx, fpvY + 8, acx, fpvY + 14, ColGreenBright, 2);

            // Fixed aircraft boresight W datum
            DrawLine(_pixels, acx - 24, acy, acx - 8, acy, ColWhite, 3);
            DrawLine(_pixels, acx + 8, acy, acx + 24, acy, ColWhite, 3);
            DrawLine(_pixels, acx - 8, acy, acx, acy - 6, ColWhite, 3);
            DrawLine(_pixels, acx + 8, acy, acx, acy - 6, ColWhite, 3);

            // Left AoA meter bar inside left column
            int aoaBarX = RightX0 + 16;
            int aoaBarW = 68;
            DrawRectOutline(_pixels, aoaBarX, RtViewY0 + 14, aoaBarW, 12, ColBezelOlive, 2);
            float aoaNorm = Mathf.Clamp01(Mathf.Abs(d.aoaDeg) / 25f);
            Color32 aoaCol = Mathf.Abs(d.aoaDeg) > 19f ? ColRed : (Mathf.Abs(d.aoaDeg) > 12f ? ColAmber : ColGreenBright);
            FillRect(_pixels, aoaBarX + 2, RtViewY0 + 16, Mathf.RoundToInt((aoaBarW - 4) * aoaNorm), 8, aoaCol);

            int hdgInt = ((Mathf.RoundToInt(d.headingDeg) % 360) + 360) % 360;
            _lblHdg.text = string.Format("HDG {0:D3}", hdgInt);
            _lblIas.text = Mathf.RoundToInt(d.iasKnots).ToString();
            _lblMach.text = string.Format("M {0:0.00}", d.mach);
            _lblGForce.text = string.Format("G {0:+0.0;-0.0;+0.0}", d.gForce);

            _lblAoaVal.color = aoaCol;
            _lblAoaVal.text = string.Format("AOA\n{0:+0.0;-0.0;0.0}", d.aoaDeg);

            _lblAlt.text = Mathf.RoundToInt(d.altFeet).ToString();
            _lblRalt.text = d.radarAltFeet < 5000f ? string.Format("R {0}", Mathf.RoundToInt(d.radarAltFeet)) : "R ----";
            _lblRpmFuel.text = string.Format("RPM {0}%\nFUEL {1}%", Mathf.RoundToInt(d.rpmRatio * 100f), Mathf.RoundToInt(d.fuelRatio * 100f));
        }

        private void DrawRightBottomZone(ref WadFrameData d)
        {
            // Left STORES rows (P1..P8 strictly inside x=1018..1280, y=54..242)
            for (int i = 0; i < 8; i++)
            {
                int rowY = BotY0 + 225 - i * 21;
                StoreSlot s = (d.stores != null && i < d.stores.Length) ? d.stores[i] : default;

                if (s.selected)
                {
                    FillRect(_pixels, RightX0 + 16, rowY - 10, 262, 20, ColRowSel);
                    FillRect(_pixels, RightX0 + 16, rowY - 10, 4, 20, ColCyan);
                }

                if (_lblStoreRows[i] != null)
                {
                    if (s.active)
                    {
                        _lblStoreRows[i].color = s.selected ? ColCyan : (s.isEcm ? ColGreenBright : (s.ammo > 0 ? ColWhite : ColGridDim));
                        string qty = s.isEcm ? "RDY" : string.Format("{0}/{1}", s.ammo, s.fullAmmo);
                        _lblStoreRows[i].text = string.Format("{0,-14} {1,5}", Shorten(s.label, 14), qty);
                    }
                    else
                    {
                        _lblStoreRows[i].color = ColGridDim;
                        _lblStoreRows[i].text = string.Format("P{0}  ---", i + 1);
                    }
                }
            }

            // Bottom BK-27 cannon bar inside STORES
            if (d.gunSelected)
                FillRect(_pixels, RightX0 + 18, BotY0 + 16, 258, 30, ColRowGunSel);
            DrawRectOutline(_pixels, RightX0 + 16, BotY0 + 14, 262, 34, d.gunSelected ? ColAmber : ColBezelBright, 2);

            _lblGunRow.color = d.gunSelected ? ColAmber : (d.gunAmmo > 0 ? ColGreenBright : ColRed);
            _lblGunRow.text = d.gunFullAmmo > 0
                ? string.Format("M61A1 20MM  {0}/{1}", d.gunAmmo, d.gunFullAmmo)
                : "M61A1 20MM  ---";

            // Right STATUS box: Top-Down Gripen Silhouette + 8 Pylon Pips (sx=1406, sy=176)
            int gx = RightX0 + 402;
            int gy = BotY0 + 172;
            DrawLine(_pixels, gx, gy + 44, gx - 14, gy + 12, ColGreenBright, 2);
            DrawLine(_pixels, gx, gy + 44, gx + 14, gy + 12, ColGreenBright, 2);
            DrawLine(_pixels, gx - 14, gy + 18, gx - 42, gy + 2, ColGreenBright, 2);
            DrawLine(_pixels, gx + 14, gy + 18, gx + 42, gy + 2, ColGreenBright, 2);
            DrawLine(_pixels, gx - 14, gy + 4, gx - 90, gy - 26, ColCyan, 2);
            DrawLine(_pixels, gx + 14, gy + 4, gx + 90, gy - 26, ColCyan, 2);
            DrawLine(_pixels, gx - 90, gy - 26, gx - 90, gy - 36, ColCyan, 2);
            DrawLine(_pixels, gx + 90, gy - 26, gx + 90, gy - 36, ColCyan, 2);
            DrawLine(_pixels, gx - 90, gy - 34, gx - 16, gy - 34, ColCyan, 2);
            DrawLine(_pixels, gx + 90, gy - 34, gx + 16, gy - 34, ColCyan, 2);
            DrawLine(_pixels, gx - 16, gy - 34, gx, gy - 44, ColGreenBright, 2);
            DrawLine(_pixels, gx + 16, gy - 34, gx, gy - 44, ColGreenBright, 2);

            int[] pxOff = { -90, +90, -64, +64, -36, +36, 0, +18 };
            int[] pyOff = { -32, -32, -26, -26, -20, -20, -14, +10 };
            for (int i = 0; i < 8; i++)
            {
                StoreSlot s = (d.stores != null && i < d.stores.Length) ? d.stores[i] : default;
                Color32 pCol = !s.active ? ColGridDim : (s.selected ? ColCyan : (s.isEcm ? ColCyan : (s.ammo > 0 ? ColGreenBright : ColGridDim)));
                FillRect(_pixels, gx + pxOff[i] - 4, gy + pyOff[i] - 4, 8, 8, pCol);
            }

            // Chaff, Flare & JEFF EW pill strictly inside Right STATUS box
            _lblChaff.color = d.chaffCount > 0 ? ColCyan : ColGreenSoft;
            _lblChaff.text = d.chaffCount >= 0 ? string.Format("CHAFF: {0}", d.chaffCount) : "CHAFF: ---";

            _lblFlare.color = d.flareCount > 6 ? ColAmber : (d.flareCount > 0 ? ColRed : ColGreenSoft);
            _lblFlare.text = d.flareCount >= 0 ? string.Format("FLARE: {0}", d.flareCount) : "FLARE: ---";

            Color32 jeffBoxCol = d.hasJeff ? ColCyan : ColBezelOlive;
            DrawRectOutline(_pixels, RightX0 + 294, BotY0 + 18, RightW - 310, 30, jeffBoxCol, 2);
            if (d.hasJeff)
            {
                FillRect(_pixels, RightX0 + 296, BotY0 + 20, 6, 26, ColGreenBright);
                _lblJeff.color = ColGreenBright;
                string st = string.IsNullOrEmpty(d.jeffStatus) || d.jeffStatus == "JEFF RDY" ? "ON" : d.jeffStatus;
                _lblJeff.text = "JEFF: " + st;
            }
            else
            {
                _lblJeff.color = ColGridDim;
                _lblJeff.text = "JEFF: OFF";
            }
        }

        private void DrawAdiPitchBar(int cx, int cy, int x0, int x1, int y0, int y1, float cosR, float sinR, float offsetPx, int halfLen, Color32 col, int thick)
        {
            float midX = cx - sinR * (-offsetPx);
            float midY = cy - cosR * offsetPx;
            int px0 = Mathf.RoundToInt(midX - cosR * halfLen);
            int py0 = Mathf.RoundToInt(midY + sinR * halfLen);
            int px1 = Mathf.RoundToInt(midX + cosR * halfLen);
            int py1 = Mathf.RoundToInt(midY - sinR * halfLen);
            DrawLineClipped(_pixels, px0, py0, px1, py1, x0, y0, x1, y1, col, thick);
        }

        private Mesh BuildDoubleSidedOffsetQuadMesh()
        {
            Vector3 pBL = new Vector3(-0.219f, 0f, -0.081f);
            Vector3 pTL = new Vector3(-0.219f, 0f, 0.081f);
            Vector3 pTR = new Vector3(0.219f, 0f, 0.081f);
            Vector3 pBR = new Vector3(0.219f, 0f, -0.081f);
            Vector3 nLocal = Vector3.up;
            float scaleZ = mfdScreen != null ? Mathf.Max(0.01f, Mathf.Abs(mfdScreen.lossyScale.z)) : 1f;

            if (mfdScreen != null)
            {
                MeshFilter mf = mfdScreen.GetComponent<MeshFilter>();
                Mesh src = mf != null ? mf.sharedMesh : null;
                if (src != null && src.vertexCount >= 4 && src.uv != null && src.uv.Length == src.vertexCount)
                {
                    Vector3[] v = src.vertices;
                    Vector2[] uv = src.uv;
                    int iBL = 0, iTL = 0, iTR = 0, iBR = 0;
                    float bBL = float.MaxValue, bTL = float.MaxValue, bTR = float.MaxValue, bBR = float.MaxValue;
                    for (int i = 0; i < uv.Length; i++)
                    {
                        float d0 = uv[i].sqrMagnitude;
                        float d1 = (uv[i] - new Vector2(0f, 1f)).sqrMagnitude;
                        float d2 = (uv[i] - new Vector2(1f, 1f)).sqrMagnitude;
                        float d3 = (uv[i] - new Vector2(1f, 0f)).sqrMagnitude;
                        if (d0 < bBL) { bBL = d0; iBL = i; }
                        if (d1 < bTL) { bTL = d1; iTL = i; }
                        if (d2 < bTR) { bTR = d2; iTR = i; }
                        if (d3 < bBR) { bBR = d3; iBR = i; }
                    }
                    pBL = v[iBL]; pTL = v[iTL]; pTR = v[iTR]; pBR = v[iBR];
                    Vector3 rVec = pBR - pBL;
                    Vector3 uVec = pTL - pBL;
                    Vector3 crossN = Vector3.Cross(uVec, rVec).normalized;
                    if (src.normals != null && src.normals.Length > 0 && src.normals[0].sqrMagnitude > 1e-6f &&
                        Vector3.Dot(crossN, src.normals[0].normalized) < 0f)
                    {
                        crossN = -crossN;
                    }
                    if (crossN.sqrMagnitude > 1e-6f) nLocal = crossN;
                }
            }

            Vector3 insetA = (pTR - pBL).normalized * 0.002f;
            Vector3 insetB = (pBR - pTL).normalized * 0.002f;
            Vector3 pushPilot = nLocal * (SurfaceOffsetMeters / scaleZ);

            Vector3 v0 = pBL + insetA + pushPilot;
            Vector3 v1 = pTL + insetB + pushPilot;
            Vector3 v2 = pTR - insetA + pushPilot;
            Vector3 v3 = pBR - insetB + pushPilot;

            Mesh quad = new Mesh { name = "F15PI_WAD_Quad_" + _rigSlot };
            quad.vertices = new[] { v0, v1, v2, v3 };
            quad.uv = new[] { new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(1f, 0f) };
            quad.normals = new[] { nLocal, nLocal, nLocal, nLocal };
            quad.triangles = new[] { 0, 1, 2, 0, 2, 3, 0, 2, 1, 0, 3, 2 };
            quad.RecalculateBounds();
            return quad;
        }

        public static void ApplyMatteBlackBacking(Transform screen, Material donorMat)
        {
            if (screen == null) return;
            if (_sharedMatteBlackMat == null)
            {
                Shader sh = Shader.Find("Universal Render Pipeline/Lit")
                            ?? (donorMat != null ? donorMat.shader : null)
                            ?? Shader.Find("Standard");
                if (sh != null)
                {
                    Color black = new Color(3f / 255f, 5f / 255f, 4f / 255f, 1f);
                    _sharedMatteBlackMat = new Material(sh) { name = "Mat_F15PI_MFD_MatteBlack", hideFlags = HideFlags.HideAndDontSave };
                    if (_sharedMatteBlackMat.HasProperty(BaseMapId)) _sharedMatteBlackMat.SetTexture(BaseMapId, Texture2D.blackTexture);
                    if (_sharedMatteBlackMat.HasProperty(MainTexId)) _sharedMatteBlackMat.SetTexture(MainTexId, Texture2D.blackTexture);
                    if (_sharedMatteBlackMat.HasProperty(BaseColorId)) _sharedMatteBlackMat.SetColor(BaseColorId, black);
                    if (_sharedMatteBlackMat.HasProperty(ColorId)) _sharedMatteBlackMat.SetColor(ColorId, black);
                    if (_sharedMatteBlackMat.HasProperty("_Metallic")) _sharedMatteBlackMat.SetFloat("_Metallic", 0f);
                    if (_sharedMatteBlackMat.HasProperty("_Smoothness")) _sharedMatteBlackMat.SetFloat("_Smoothness", 0.05f);
                    if (_sharedMatteBlackMat.HasProperty("_Glossiness")) _sharedMatteBlackMat.SetFloat("_Glossiness", 0.05f);
                    if (_sharedMatteBlackMat.HasProperty("_EmissionColor")) _sharedMatteBlackMat.SetColor("_EmissionColor", Color.black);
                    _sharedMatteBlackMat.DisableKeyword("_EMISSION");
                    _sharedMatteBlackMat.EnableKeyword("_SPECULARHIGHLIGHTS_OFF");
                    _sharedMatteBlackMat.EnableKeyword("_ENVIRONMENTREFLECTIONS_OFF");
                    _sharedMatteBlackMat.renderQueue = 2000;
                }
            }
            Renderer r = screen.GetComponent<Renderer>();
            if (r != null && _sharedMatteBlackMat != null)
            {
                int cnt = Mathf.Max(1, r.sharedMaterials != null ? r.sharedMaterials.Length : 1);
                Material[] arr = new Material[cnt];
                for (int i = 0; i < cnt; i++) arr[i] = _sharedMatteBlackMat;
                r.sharedMaterials = arr;
                r.enabled = true;
                r.forceRenderingOff = false;
                r.shadowCastingMode = ShadowCastingMode.Off;
                r.receiveShadows = false;
            }
        }

        private static void TryDisableUrpPostAndShadows(Camera cam)
        {
            Type uacdType = Type.GetType("UnityEngine.Rendering.Universal.UniversalAdditionalCameraData, Unity.RenderPipelines.Universal.Runtime");
            if (cam == null || uacdType == null) return;
            try
            {
                const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
                Component uacd = cam.GetComponent(uacdType) ?? cam.gameObject.AddComponent(uacdType);
                if (uacd == null) return;
                uacdType.GetProperty("renderPostProcessing", flags)?.SetValue(uacd, false, null);
                uacdType.GetProperty("renderShadows", flags)?.SetValue(uacd, false, null);
                var aaProp = uacdType.GetProperty("antialiasing", flags);
                aaProp?.SetValue(uacd, Enum.ToObject(aaProp.PropertyType, 0), null);
                uacdType.GetProperty("stopNaN", flags)?.SetValue(uacd, false, null);
                uacdType.GetProperty("dithering", flags)?.SetValue(uacd, false, null);
            }
            catch { }
        }

        private static void MakeOverlayLine(Transform parent, string name, float cx, float cy, float w, float h, Color col, int layer, bool vertical = false)
        {
            GameObject go = new GameObject(name);
            go.layer = layer;
            go.transform.SetParent(parent, false);
            Image img = go.AddComponent<Image>();
            img.color = col;
            img.raycastTarget = false;
            img.maskable = true;
            RectTransform rt = img.rectTransform;
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = new Vector2(cx, cy);
            rt.sizeDelta = vertical ? new Vector2(h, w) : new Vector2(w, h);
        }

        private Text MakeOverlayText(Transform parent, string name, float px, float py, float w, float h, int fontSize, Color col, TextAnchor align, Vector2 pivot, int layer)
        {
            GameObject go = new GameObject(name);
            go.layer = layer;
            go.transform.SetParent(parent, false);
            Text t = go.AddComponent<Text>();
            t.font = _font;
            t.fontSize = fontSize;
            t.fontStyle = FontStyle.Bold;
            t.color = col;
            t.alignment = align;
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.verticalOverflow = VerticalWrapMode.Truncate;
            t.raycastTarget = false;
            t.maskable = true;
            RectTransform rt = t.rectTransform;
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = pivot;
            rt.anchoredPosition = new Vector2(px, py);
            rt.sizeDelta = new Vector2(w, h);
            return t;
        }

        private Text MakePanelLabel(Transform panelParent, float panelCenterX, float panelCenterY, string name, float pxCenter, float pyCenter, float w, float h, int fontSize, Color col, TextAnchor align, int layer)
        {
            GameObject go = new GameObject(name);
            go.layer = layer;
            go.transform.SetParent(panelParent, false);
            Text t = go.AddComponent<Text>();
            t.font = _font;
            t.fontSize = fontSize;
            t.fontStyle = FontStyle.Bold;
            t.color = col;
            t.alignment = align;
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.verticalOverflow = VerticalWrapMode.Truncate;
            t.lineSpacing = 0.92f;
            t.raycastTarget = false;
            t.maskable = true;
            RectTransform rt = t.rectTransform;
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(w, h);
            rt.anchoredPosition = new Vector2(pxCenter - panelCenterX, pyCenter - panelCenterY);
            return t;
        }

        private Text MakePanelSpanLabel(Transform panelParent, float panelCenterX, float panelCenterY, string name, float leftPx, float rightPx, float pyCenter, float h, int fontSize, Color col, TextAnchor align, int layer)
        {
            return MakePanelLabel(panelParent, panelCenterX, panelCenterY, name, 0.5f * (leftPx + rightPx), pyCenter, Mathf.Max(8f, rightPx - leftPx), h, fontSize, col, align, layer);
        }

        private static Font LoadFont()
        {
            Font f = null;
            try { f = Font.CreateDynamicFontFromOSFont(new[] { "Consolas", "Lucida Console", "Courier New", "Arial" }, 20); } catch { }
            if (f == null) { try { f = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"); } catch { } }
            if (f == null) { try { f = Resources.GetBuiltinResource<Font>("Arial.ttf"); } catch { } }
            return f;
        }

        private static string Shorten(string s, int maxLen)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            string t = s.Trim();
            return t.Length > maxLen ? t.Substring(0, maxLen) : t;
        }

        private static void DestroyUnityObj(UnityEngine.Object o)
        {
            if (o == null) return;
            if (Application.isPlaying) Destroy(o);
            else DestroyImmediate(o);
        }

        // ================================================================== Fast Pixel Primitives
        private static void DrawPanelFrame(Color32[] buf, int x, int y, int w, int h)
        {
            FillRect(buf, x, y, w, h, ColPanelDark);
            DrawRectOutline(buf, x, y, w, h, ColBezelOlive, 3);
            DrawRectOutline(buf, x + 3, y + 3, w - 6, h - 6, ColBezelBright, 1);
        }

        private static void DrawSoftkeyBoxes(Color32[] buf, int panelX0, int panelW, int count)
        {
            DrawLine(buf, panelX0 + 6, 40, panelX0 + panelW - 6, 40, ColBezelBright, 1);
            int slotW = (panelW - 36) / count;
            for (int i = 0; i < count; i++)
            {
                int bx = panelX0 + 18 + i * slotW + 3;
                DrawRectOutline(buf, bx, 10, slotW - 6, 24, ColBezelOlive, 1);
            }
        }

        private static void FillRect(Color32[] buf, int x, int y, int w, int h, Color32 col)
        {
            int x1 = Mathf.Min(TexW, x + w);
            int y1 = Mathf.Min(TexH, y + h);
            int x0 = Mathf.Max(0, x);
            int y0 = Mathf.Max(0, y);
            for (int py = y0; py < y1; py++)
            {
                int row = py * TexW;
                for (int px = x0; px < x1; px++) buf[row + px] = col;
            }
        }

        private static void DrawRectOutline(Color32[] buf, int x, int y, int w, int h, Color32 col, int thick)
        {
            FillRect(buf, x, y, w, thick, col);
            FillRect(buf, x, y + h - thick, w, thick, col);
            FillRect(buf, x, y, thick, h, col);
            FillRect(buf, x + w - thick, y, thick, h, col);
        }

        private static void DrawLine(Color32[] buf, int x0, int y0, int x1, int y1, Color32 col, int thick)
        {
            DrawLineClipped(buf, x0, y0, x1, y1, 0, 0, TexW - 1, TexH - 1, col, thick);
        }

        private static void DrawDashedLineClipped(Color32[] buf, int x0, int y0, int x1, int y1, int cx0, int cy0, int cx1, int cy1, Color32 col, int thick, int dashPx, int gapPx)
        {
            int dx = Mathf.Abs(x1 - x0), sx = x0 < x1 ? 1 : -1;
            int dy = -Mathf.Abs(y1 - y0), sy = y0 < y1 ? 1 : -1;
            int err = dx + dy;
            int r = thick / 2;
            int step = 0;
            int period = Mathf.Max(2, dashPx + gapPx);
            while (true)
            {
                if ((step % period) < dashPx)
                {
                    for (int oy = -r; oy <= r; oy++)
                    {
                        int py = y0 + oy;
                        if (py < cy0 || py > cy1) continue;
                        int row = py * TexW;
                        for (int ox = -r; ox <= r; ox++)
                        {
                            int px = x0 + ox;
                            if (px >= cx0 && px <= cx1) buf[row + px] = col;
                        }
                    }
                }
                if (x0 == x1 && y0 == y1) break;
                int e2 = 2 * err;
                if (e2 >= dy) { err += dy; x0 += sx; }
                if (e2 <= dx) { err += dx; y0 += sy; }
                step++;
            }
        }

        private static void DrawLineClipped(Color32[] buf, int x0, int y0, int x1, int y1, int cx0, int cy0, int cx1, int cy1, Color32 col, int thick)
        {
            int dx = Mathf.Abs(x1 - x0), sx = x0 < x1 ? 1 : -1;
            int dy = -Mathf.Abs(y1 - y0), sy = y0 < y1 ? 1 : -1;
            int err = dx + dy;
            int r = thick / 2;
            while (true)
            {
                for (int oy = -r; oy <= r; oy++)
                {
                    int py = y0 + oy;
                    if (py < cy0 || py > cy1) continue;
                    int row = py * TexW;
                    for (int ox = -r; ox <= r; ox++)
                    {
                        int px = x0 + ox;
                        if (px >= cx0 && px <= cx1) buf[row + px] = col;
                    }
                }
                if (x0 == x1 && y0 == y1) break;
                int e2 = 2 * err;
                if (e2 >= dy) { err += dy; x0 += sx; }
                if (e2 <= dx) { err += dx; y0 += sy; }
            }
        }

        private static void DrawCircleThick(Color32[] buf, int cx, int cy, int rad, Color32 col, int thick)
        {
            int rHalf = Mathf.Max(0, thick - 1);
            for (int d = 0; d <= rHalf; d++)
                DrawCircle(buf, cx, cy, Mathf.Max(1, rad - d), col);
        }

        private static void DrawCircle(Color32[] buf, int cx, int cy, int rad, Color32 col)
        {
            int x = rad, y = 0, err = 1 - x;
            while (x >= y)
            {
                Plot(buf, cx + x, cy + y, col); Plot(buf, cx + y, cy + x, col);
                Plot(buf, cx - y, cy + x, col); Plot(buf, cx - x, cy + y, col);
                Plot(buf, cx - x, cy - y, col); Plot(buf, cx - y, cy - x, col);
                Plot(buf, cx + y, cy - x, col); Plot(buf, cx + x, cy - y, col);
                y++;
                if (err < 0) err += 2 * y + 1;
                else { x--; err += 2 * (y - x) + 1; }
            }
        }

        private static void Plot(Color32[] buf, int x, int y, Color32 col)
        {
            if (x >= 0 && x < TexW && y >= 0 && y < TexH)
                buf[y * TexW + x] = col;
        }
    }
}


