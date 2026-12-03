using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using Mirage;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace F15PIPeregrineMod
{
    [BepInPlugin("com.f15pi.peregrine", "F-15PI Peregrine", "1.0.0")]
    public class Plugin : BaseUnityPlugin
    {
        public const string PeregrineCode = "F-15PI";
        public const string PeregrineName = "F-15PI Peregrine";
        public const string PeregrineJsonKey = "F15PI_Peregrine";
        public const string PeregrineDescription =
            "The F-15PI Peregrine (Precision Interceptor) is a twin-engine all-weather supersonic strike and air-superiority fighter derived from the Strike Eagle airframe, featuring variable-geometry supersonic intake ramps, a panoramic Wide Area Display (WAD), twin-rudder vertical tails, forward-hinged dorsal speedbrake, and 18 heavy conformal/underwing hardpoint stations.";

        public const float EmptyMassCleanKg = 16103f;            // F-15EX Eagle II clean empty weight
        public const float CftStructureMassKg = 2037f;           // Conformal Fuel Tanks (CFTs) empty structural pair (~4,500 lbs)
        public const float EmptyMassKg = 18140f;                 // F-15EX Eagle II empty weight with CFTs mounted (~40,000 lbs)
        public const float MaxTakeoffMassKg = 36741f;            // F-15EX max takeoff weight (81,000 lbs)
        public const float InternalFuelKg = 6150f;               // F-15EX internal wing/fuselage fuel (~13,550 lbs)
        public const float CftFuelKg = 4420f;                    // F-15EX CFT pair fuel (~9,750 lbs / 1,500 US gal)
        public const float TargetFuelKg = InternalFuelKg + CftFuelKg; // 10,570 kg combined internal + CFT fuel
        public const float DryThrustPerEngineN = 76310f;         // F110-GE-129 military dry thrust (76.31 kN)
        public const float AfterburnerThrustPerEngineN = 54690f; // F110-GE-129 AB augmentation (+54.69 kN)
        public const float TargetThrustPerEngineN = DryThrustPerEngineN + AfterburnerThrustPerEngineN; // 131.0 kN each (262 kN total)
        public static int FuselageBodyLiftAirfoilIndex { get; private set; } = -1;

        internal static Plugin Instance;
        internal static ManualLogSource Log;
        internal static AssetBundle PeregrineBundle;
        internal static GameObject PeregrineVisualPrefab;
        internal static GameObject JeffPodVisualPrefab;
        internal static Sprite JeffWeaponIconSprite;
        internal static Material WADScreenMat;
        internal static Material FlirUiMat;
        internal static Material DesertRaamSkinMat;
        internal static Material ModEagleGreySkinMat;
        internal static Material HaveGlassVSkinMat;
        internal static Shader UrpLitShader;
        internal static Sprite PeregrineMenuIconSprite;
        internal static Sprite PeregrineStatusBgSprite;
        internal static readonly Dictionary<string, Sprite> PeregrineStatusPartSprites = new Dictionary<string, Sprite>(StringComparer.OrdinalIgnoreCase);

        public static ConfigEntry<float> PilotHeadOffsetX { get; private set; }
        public static ConfigEntry<float> PilotHeadOffsetY { get; private set; }
        public static ConfigEntry<float> PilotHeadOffsetZ { get; private set; }
        public static ConfigEntry<float> CockpitFovOffset { get; private set; }

        public static ConfigEntry<bool> EnableWsoVoice { get; private set; }
        public static ConfigEntry<float> WsoVoiceVolume { get; private set; }
        public static ConfigEntry<bool> WsoRadioFilter { get; private set; }
        public static ConfigEntry<bool> WsoSubtitles { get; private set; }
        public static ConfigEntry<string> WsoVoiceFolder { get; private set; }
        public static ConfigEntry<KeyCode> WsoReloadKey { get; private set; }
        public static ConfigEntry<KeyCode> WsoTestKey { get; private set; }

        private static GameObject _prefabHolder;
        private static AircraftDefinition _donorDefinition;
        private static AircraftDefinition _peregrineDefinition;
        private static GameObject _peregrinePrefab;
        private static bool _isRegistered;
        private static readonly HashSet<int> ConfiguredInstances = new HashSet<int>();

        private static readonly FieldInfo FiPartMass = typeof(UnitPart).GetField("mass", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiTjNozzles = typeof(Turbojet).GetField("nozzles", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiJnThrustT = typeof(JetNozzle).GetField("thrustTransform", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiJnAfterburners = typeof(JetNozzle).GetField("afterburners", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiLgCastPoint = typeof(LandingGear).GetField("castPoint", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        internal static readonly FieldInfo FiHpSpawnedPrefab = typeof(Hardpoint).GetField("spawnedPrefab", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        private void Awake()
        {
            Instance = this;
            Log = Logger;
            Log.LogInfo("[F15PI Peregrine] Initializing F-15PI Peregrine mod (KR-67 Ifrit Clone)...");

            PilotHeadOffsetX = Config.Bind(
                "Cockpit Camera",
                "Pilot Head X (Left/Right)",
                0f,
                new ConfigDescription(
                    "Lateral pilot head/eye offset in meters (-Left / +Right). Updates live in cockpit.",
                    new AcceptableValueRange<float>(-0.35f, 0.35f)));
            PilotHeadOffsetY = Config.Bind(
                "Cockpit Camera",
                "Pilot Head Y (Up/Down)",
                0f,
                new ConfigDescription(
                    "Vertical pilot head/eye offset in meters (-Down / +Up). Updates live in cockpit.",
                    new AcceptableValueRange<float>(-0.35f, 0.35f)));
            PilotHeadOffsetZ = Config.Bind(
                "Cockpit Camera",
                "Pilot Head Z (Forward/Back to Dash)",
                0f,
                new ConfigDescription(
                    "Longitudinal pilot head/eye offset in meters (-Aft / +Forward toward WAD/HUD). Updates live in cockpit.",
                    new AcceptableValueRange<float>(-0.45f, 0.45f)));
            CockpitFovOffset = Config.Bind(
                "Cockpit Camera",
                "Cockpit Camera FOV Offset",
                0f,
                new ConfigDescription(
                    "First-person cockpit camera FOV delta in degrees (-Zoom in / +Wider FOV).",
                    new AcceptableValueRange<float>(-20f, 25f)));

            PilotHeadOffsetX.SettingChanged += (_, __) => F15PICockpitAnimator.RefreshAllPilotViewpoints();
            PilotHeadOffsetY.SettingChanged += (_, __) => F15PICockpitAnimator.RefreshAllPilotViewpoints();
            PilotHeadOffsetZ.SettingChanged += (_, __) => F15PICockpitAnimator.RefreshAllPilotViewpoints();
            CockpitFovOffset.SettingChanged += (_, __) => F15PICockpitAnimator.RefreshAllPilotViewpoints();

            EnableWsoVoice = Config.Bind(
                "Jester WSO Voice",
                "EnableWsoVoice",
                true,
                "Enables dynamic DCS-Jester-styled backseat WSO callouts (Calm/Tense/Panicked/Wounded) while flying the F-15PI Peregrine.");
            WsoVoiceVolume = Config.Bind(
                "Jester WSO Voice",
                "VoiceVolume",
                0.95f,
                new ConfigDescription(
                    "Master volume multiplier for Jester WSO intercom voice callouts.",
                    new AcceptableValueRange<float>(0f, 1.5f)));
            WsoRadioFilter = Config.Bind(
                "Jester WSO Voice",
                "EnableIntercomFilter",
                true,
                "Applies MBU-12/P oxygen-mask & aircraft ICS bandpass/distortion filtering and PTT mic squelch clicks.");
            WsoSubtitles = Config.Bind(
                "Jester WSO Voice",
                "EnableSubtitles",
                true,
                "Shows compact live [WSO • MOOD] radio captions on the HUD when Jester speaks.");
            WsoVoiceFolder = Config.Bind(
                "Jester WSO Voice",
                "VoicePackFolder",
                "",
                "Optional path to a custom folder containing Calm/Tense/Panicked/Wounded voice folders (leave blank to use built-in DLL voices with auto-overrides from BepInEx\\plugins\\F15PIPeregrine\\F15PI_WSO_Voices).");
            WsoReloadKey = Config.Bind(
                "Jester WSO Voice",
                "ReloadVoicesKey",
                KeyCode.F7,
                "Keybind to hot-reload WSO voice files from disk while in-game.");
            WsoTestKey = Config.Bind(
                "Jester WSO Voice",
                "TestVoiceKey",
                KeyCode.F8,
                "Keybind to cycle sample Jester WSO callouts (including stitched Bandit + Clock + High) while testing.");
            WsoVoiceFolder.SettingChanged += (_, __) => F15PIWsoVoiceLibrary.Reload();

            LoadAssetBundle();

            try
            {
                var harmony = new Harmony("com.f15pi.peregrine");
                harmony.PatchAll(typeof(Plugin).Assembly);
                Log.LogInfo("[F15PI Peregrine] Harmony patches applied cleanly.");
            }
            catch (Exception ex)
            {
                Log.LogError($"[F15PI Peregrine] Harmony PatchAll failed: {ex}");
            }

            SceneManager.sceneLoaded += OnSceneLoaded;

            if (Encyclopedia.i != null && Encyclopedia.i.aircraft != null && Encyclopedia.i.aircraft.Count > 0)
                TryRegisterWithEncyclopedia(Encyclopedia.i, isBeforeAfterLoad: false);
            else
                StartCoroutine(DelayedEncyclopediaCheck());

            Log.LogInfo("[F15PI Peregrine] Plugin initialized.");
        }

        private void LoadAssetBundle()
        {
            try
            {
                string pluginDir = Path.GetDirectoryName(Info.Location) ?? AppDomain.CurrentDomain.BaseDirectory;
                string bundlePath = Path.Combine(pluginDir, "f15pi_peregrine.bundle");
                if (!File.Exists(bundlePath))
                    bundlePath = @"C:\Users\idemj\.gemini\antigravity\scratch\F-15PI Peregrine\Assets\AssetBundles\f15pi_peregrine.bundle";

                if (!File.Exists(bundlePath))
                {
                    Log.LogError($"[F15PI Peregrine] AssetBundle not found at {bundlePath}");
                    return;
                }

                PeregrineBundle = AssetBundle.LoadFromFile(bundlePath);
                if (PeregrineBundle == null)
                {
                    Log.LogError($"[F15PI Peregrine] AssetBundle.LoadFromFile returned null: {bundlePath}");
                    return;
                }

                PeregrineVisualPrefab = PeregrineBundle.LoadAsset<GameObject>("Assets/Prefabs/F15PI_Peregrine.prefab")
                    ?? PeregrineBundle.LoadAsset<GameObject>("F15PI_Peregrine");
                JeffPodVisualPrefab = PeregrineBundle.LoadAsset<GameObject>("Assets/Prefabs/F15PI_JEFF_EW_Pod.prefab")
                    ?? PeregrineBundle.LoadAsset<GameObject>("F15PI_JEFF_EW_Pod")
                    ?? PeregrineBundle.LoadAsset<GameObject>("Assets/Models/JEFF_EW_Pod.fbx");
                JeffWeaponIconSprite = LoadBundleSprite("Assets/Textures/UI/F15PI_JEFF_Weapon_Icon.png", "F15PI_JEFF_Weapon_Icon");
                WADScreenMat = PeregrineBundle.LoadAsset<Material>("Assets/Materials/F15E_WAD_Screen_Mat.mat");
                FlirUiMat = PeregrineBundle.LoadAsset<Material>("Assets/Materials/F15PI_FLIR_UI.mat");
                DesertRaamSkinMat = PeregrineBundle.LoadAsset<Material>("Assets/Materials/F15PI_Livery_Desert_Raam_Mat.mat")
                    ?? PeregrineBundle.LoadAsset<Material>("F15PI_Livery_Desert_Raam_Mat");
                ModEagleGreySkinMat = PeregrineBundle.LoadAsset<Material>("Assets/Materials/F15PI_Livery_ModEagle_Grey_Mat.mat")
                    ?? PeregrineBundle.LoadAsset<Material>("F15PI_Livery_ModEagle_Grey_Mat");
                HaveGlassVSkinMat = PeregrineBundle.LoadAsset<Material>("Assets/Materials/F15PI_Livery_HaveGlassV_Mat.mat")
                    ?? PeregrineBundle.LoadAsset<Material>("F15PI_Livery_HaveGlassV_Mat");

                LoadUiSpritesFromBundle();

                if (PeregrineVisualPrefab != null)
                    Log.LogInfo($"[F15PI Peregrine] Loaded prefab '{PeregrineVisualPrefab.name}' from {bundlePath}.");
                else
                    Log.LogError("[F15PI Peregrine] Could not locate F15PI_Peregrine prefab inside AssetBundle.");
            }
            catch (Exception ex)
            {
                Log.LogError($"[F15PI Peregrine] Exception loading AssetBundle: {ex}");
            }
        }

        private static Sprite LoadBundleSprite(string assetPath, string shortName)
        {
            if (PeregrineBundle == null) return null;
            Sprite sp = PeregrineBundle.LoadAsset<Sprite>(assetPath)
                        ?? PeregrineBundle.LoadAsset<Sprite>(shortName);
            if (sp != null) return sp;
            Texture2D tex = PeregrineBundle.LoadAsset<Texture2D>(assetPath)
                            ?? PeregrineBundle.LoadAsset<Texture2D>(shortName);
            if (tex == null) return null;
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            Sprite created = Sprite.Create(tex, new Rect(0f, 0f, tex.width, tex.height), new Vector2(0.5f, 0.5f), 100f);
            created.name = shortName;
            return created;
        }

        private static readonly string[] StatusPartNamesOrdered =
        {
            "nose", "cockpit", "fuselage_F", "Multirole1", "fuselage_R", "wingRoot_L", "wingRoot_R", "tail",
            "engine_L", "engine_R", "nozzle_L", "nozzle_R", "elevator_L", "elevator_R", "gearbay_L", "gearbay_R",
            "wing1_L", "wing1_FL", "wing2_L", "wing2_FL", "wingtip_L", "flap_L", "aileron_L", "tail_L",
            "wing1_R", "wing1_FR", "wing2_R", "wing2_FR", "wingtip_R", "flap_R", "aileron_R", "tail_R"
        };

        private static readonly Dictionary<string, string> StatusPartAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "intake_L", "gearbay_L" },
            { "intake_R", "gearbay_R" },
            { "wingLeadingEdge_L1", "wing1_FL" },
            { "wingLeadingEdge_L2", "wing2_FL" },
            { "wingLeadingEdge_R1", "wing1_FR" },
            { "wingLeadingEdge_R2", "wing2_FR" },
        };

        private static void LoadUiSpritesFromBundle()
        {
            if (PeregrineBundle == null) return;
            if (PeregrineMenuIconSprite == null)
                PeregrineMenuIconSprite = LoadBundleSprite("Assets/Textures/UI/F15PI_Menu_Icon.png", "F15PI_Menu_Icon");
            if (PeregrineStatusBgSprite == null)
                PeregrineStatusBgSprite = LoadBundleSprite("Assets/Textures/UI/F15PI_Status_Bg.png", "F15PI_Status_Bg");

            if (PeregrineStatusPartSprites.Count == 0)
            {
                Texture2D atlas = PeregrineBundle.LoadAsset<Texture2D>("Assets/Textures/UI/F15PI_Status_Parts.png")
                                  ?? PeregrineBundle.LoadAsset<Texture2D>("F15PI_Status_Parts");
                if (atlas != null)
                {
                    atlas.wrapMode = TextureWrapMode.Clamp;
                    atlas.filterMode = FilterMode.Bilinear;
                    float tileW = atlas.width / 8f;
                    float tileH = atlas.height / 4f;
                    for (int i = 0; i < StatusPartNamesOrdered.Length; i++)
                    {
                        int col = i % 8;
                        int row = i / 8;
                        Rect r = new Rect(col * tileW, (3 - row) * tileH, tileW, tileH);
                        Sprite partSp = Sprite.Create(atlas, r, new Vector2(0.5f, 0.5f), 100f);
                        partSp.name = "F15PI_Status_" + StatusPartNamesOrdered[i];
                        PeregrineStatusPartSprites[StatusPartNamesOrdered[i]] = partSp;
                    }
                    Log?.LogInfo($"[F15PI UI] Loaded {PeregrineStatusPartSprites.Count} F-15PI HUD damage zone sprites from F15PI_Status_Parts.");
                }
            }
        }

        public static void ConfigurePeregrineStatusDisplay(StatusDisplay sd, Aircraft targetAircraft)
        {
            if (sd == null) return;
            LoadUiSpritesFromBundle();

            try
            {
                Traverse sdTr = Traverse.Create(sd);
                Image bg = sdTr.Field("aircraftBackground").GetValue<Image>();
                if (bg != null && PeregrineStatusBgSprite != null)
                {
                    bg.sprite = PeregrineStatusBgSprite;
                    bg.preserveAspect = true;
                }

                List<PartStatusDisplay> displays = sdTr.Field("statusDisplays").GetValue<List<PartStatusDisplay>>();
                if (displays == null) return;

                int boundCount = 0;
                int hiddenCount = 0;
                RectTransform bgRt = bg != null ? bg.rectTransform : null;

                foreach (PartStatusDisplay psd in displays)
                {
                    if (psd == null || psd.partImage == null) continue;
                    string rawName = psd.partImage.gameObject.name;
                    string lookupKey = rawName;
                    bool isRootSlot = string.Equals(rawName, "Multirole1", StringComparison.OrdinalIgnoreCase) ||
                                      string.Equals(rawName, PeregrineJsonKey, StringComparison.OrdinalIgnoreCase) ||
                                      rawName.StartsWith(PeregrineJsonKey + "(", StringComparison.OrdinalIgnoreCase);
                    if (isRootSlot)
                    {
                        lookupKey = "Multirole1";
                        if (targetAircraft != null)
                            psd.partImage.gameObject.name = targetAircraft.gameObject.name;
                    }

                    Sprite partSp = null;
                    if (!PeregrineStatusPartSprites.TryGetValue(lookupKey, out partSp) &&
                        StatusPartAliases.TryGetValue(lookupKey, out string aliasKey))
                    {
                        PeregrineStatusPartSprites.TryGetValue(aliasKey, out partSp);
                    }

                    if (partSp != null)
                    {
                        psd.partImage.sprite = partSp;
                        psd.partImage.preserveAspect = true;
                        psd.partImage.enabled = true;
                        RectTransform rt = psd.partImage.rectTransform;
                        if (rt != null)
                        {
                            if (bgRt != null && rt.parent == bgRt.parent)
                            {
                                rt.anchorMin = bgRt.anchorMin;
                                rt.anchorMax = bgRt.anchorMax;
                                rt.pivot = bgRt.pivot;
                                rt.offsetMin = bgRt.offsetMin;
                                rt.offsetMax = bgRt.offsetMax;
                                rt.anchoredPosition = bgRt.anchoredPosition;
                                rt.sizeDelta = bgRt.sizeDelta;
                            }
                            else
                            {
                                rt.anchorMin = Vector2.zero;
                                rt.anchorMax = Vector2.one;
                                rt.offsetMin = Vector2.zero;
                                rt.offsetMax = Vector2.zero;
                                rt.anchoredPosition = Vector2.zero;
                                rt.sizeDelta = Vector2.zero;
                            }
                            rt.localRotation = Quaternion.identity;
                            rt.localScale = Vector3.one;
                        }
                        boundCount++;
                    }
                    else
                    {
                        psd.partImage.sprite = null;
                        psd.partImage.color = new Color(0f, 0f, 0f, 0f);
                        psd.partImage.enabled = false;
                        hiddenCount++;
                    }
                }

                if (targetAircraft != null)
                    Log?.LogInfo($"[F15PI UI] Configured StatusDisplay on '{targetAircraft.gameObject.name}': bg={(bg != null && bg.sprite != null ? bg.sprite.name : "null")}, zonesBound={boundCount}, donorOnlyHidden={hiddenCount}.");
            }
            catch (Exception ex)
            {
                Log?.LogWarning($"[F15PI UI] StatusDisplay configuration warning: {ex.Message}");
            }
        }

        private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (Encyclopedia.i == null) return;
            TryRegisterWithEncyclopedia(Encyclopedia.i, isBeforeAfterLoad: false);
            if (_peregrineDefinition != null)
            {
                F15PICockpitAndWeapons.SyncDonorWeaponsToPeregrine(Encyclopedia.i, _peregrineDefinition, _donorDefinition);
                AddToFactions(Encyclopedia.i, _donorDefinition, _peregrineDefinition);
                InjectIntoFixedWingHangars(Encyclopedia.i);
                RegisterNetworkPrefab(_peregrinePrefab);
            }
        }

        private IEnumerator DelayedEncyclopediaCheck()
        {
            while (!_isRegistered)
            {
                if (Encyclopedia.i != null && Encyclopedia.i.aircraft != null && Encyclopedia.i.aircraft.Count > 0)
                    TryRegisterWithEncyclopedia(Encyclopedia.i, isBeforeAfterLoad: false);
                yield return new WaitForSeconds(0.5f);
            }
        }

        public void TryRegisterWithEncyclopedia(Encyclopedia enc, bool isBeforeAfterLoad)
        {
            if (enc == null || enc.aircraft == null || enc.aircraft.Count == 0) return;
            try
            {
                RegisterAircraft(enc, isBeforeAfterLoad);
            }
            catch (Exception ex)
            {
                Log.LogError($"[F15PI Peregrine] TryRegisterWithEncyclopedia exception: {ex}");
            }
        }

        public void OnAfterLoadPostfix(Encyclopedia enc)
        {
            if (enc == null) return;
            try
            {
                if (!_isRegistered)
                    TryRegisterWithEncyclopedia(enc, isBeforeAfterLoad: false);

                if (_peregrineDefinition != null)
                {
                    ConfigurePeregrineLiveries(_peregrineDefinition.aircraftParameters);
                    F15PICockpitAndWeapons.SyncDonorWeaponsToPeregrine(enc, _peregrineDefinition, _donorDefinition);
                    EnsureInEncyclopediaLookup(enc, _peregrineDefinition);
                    AddToFactions(enc, _donorDefinition, _peregrineDefinition);
                    InjectIntoFixedWingHangars(enc);
                    RegisterNetworkPrefab(_peregrinePrefab);
                }
            }
            catch (Exception ex)
            {
                Log.LogWarning($"[F15PI Peregrine] OnAfterLoadPostfix warning: {ex.Message}");
            }
        }

        private void RegisterAircraft(Encyclopedia enc, bool isBeforeAfterLoad)
        {
            if (_isRegistered && _peregrineDefinition != null)
            {
                if (!enc.aircraft.Contains(_peregrineDefinition))
                    enc.aircraft.Add(_peregrineDefinition);
                return;
            }

            if (PeregrineVisualPrefab == null)
                LoadAssetBundle();
            if (PeregrineVisualPrefab == null) return;

            AircraftDefinition existing = enc.aircraft.FirstOrDefault(a => a != null && PeregrineRegistry.IsPeregrine(a));
            if (existing != null)
            {
                _peregrineDefinition = existing;
                PeregrineRegistry.PeregrineDefinition = existing;
                _peregrinePrefab = existing.unitPrefab;
                _isRegistered = true;
                return;
            }

            AircraftDefinition donorDef = enc.aircraft.FirstOrDefault(a =>
                a != null && (string.Equals(a.jsonKey, "Multirole1", StringComparison.OrdinalIgnoreCase) ||
                              (a.unitName != null && a.unitName.IndexOf("Ifrit", StringComparison.OrdinalIgnoreCase) >= 0)));

            if (donorDef == null || donorDef.unitPrefab == null)
            {
                Log.LogWarning("[F15PI Peregrine] Donor KR-67 Ifrit (Multirole1) not loaded yet.");
                return;
            }

            _donorDefinition = donorDef;
            PeregrineRegistry.DonorDefinition = donorDef;
            Log.LogInfo($"[F15PI Peregrine] Cloning donor '{donorDef.unitName}' (jsonKey='{donorDef.jsonKey}', spawnOffset={donorDef.spawnOffset}, mass={donorDef.mass})");

            if (_prefabHolder == null)
            {
                _prefabHolder = new GameObject("F15PI_Peregrine_PrefabHolder");
                _prefabHolder.SetActive(false);
                DontDestroyOnLoad(_prefabHolder);
            }

            AircraftDefinition pDef = Instantiate(donorDef);
            pDef.name = PeregrineJsonKey;
            pDef.unitName = PeregrineName;
            pDef.code = PeregrineCode;
            pDef.jsonKey = PeregrineJsonKey;
            pDef.bogeyName = donorDef.bogeyName ?? "Fighter";
            pDef.length = 19.43f;
            pDef.width = 13.05f;
            pDef.height = 5.94f;
            pDef.mass = EmptyMassKg;
            pDef.dontAutomaticallyAddToEncyclopedia = false;
            pDef.friendlyIcon = donorDef.friendlyIcon;
            pDef.hostileIcon = donorDef.hostileIcon;
            if (PeregrineMenuIconSprite != null)
            {
                pDef.mapIcon = PeregrineMenuIconSprite;
                Log.LogInfo($"[F15PI UI] Bound custom 512x512 top-down selection menu silhouette '{PeregrineMenuIconSprite.name}' to AircraftDefinition.mapIcon.");
            }
            pDef.mapIconSize = donorDef.mapIconSize > 0.1f ? donorDef.mapIconSize : 1.0f;
            TrySetDescription(pDef, PeregrineDescription);

            if (donorDef.aircraftInfo != null)
            {
                pDef.aircraftInfo = new AircraftInfo
                {
                    emptyWeight = EmptyMassKg,
                    maxWeight = MaxTakeoffMassKg,
                    maxSpeed = 2225f, // ~Mach 2.09 with CFTs mounted (vs Mach 2.5 clean)
                    stallSpeed = 235f,
                    maneuverability = 9.0f
                };
            }

            _peregrineDefinition = pDef;
            PeregrineRegistry.PeregrineDefinition = pDef;

            if (donorDef.aircraftParameters != null)
            {
                AircraftParameters parms = Instantiate(donorDef.aircraftParameters);
                parms.name = "F15PI_Peregrine_Parameters";
                parms.aircraftName = PeregrineName;
                parms.rankRequired = 0;
                parms.aircraftGLimit = 9.0f;
                parms.maxSpeed = 618f;           // ~Mach 2.09 (618 m/s TAS) at altitude with CFT wave drag
                parms.takeoffSpeed = 70f;
                parms.takeoffDistance = 1080f;
                parms.verticalLanding = false;
                parms.turningRadius = 1120f;
                parms.cornerSpeed = 136f;
                parms.approachSpeed = 76f;       // ~148 kt real F-15EX approach
                parms.landingSpeed = 76f;        // ~148 kt real F-15EX landing
                parms.shortLandingSpeed = 70f;
                parms.cruiseThrottle = 0.99f;
                parms.minimumRadarAlt = 85f;
                parms.levelBias = 0.15f;
                parms.DefaultFuelLevel = 1.0f;   // 10,570 kg (6,150 kg internal + 4,420 kg CFTs)
                foreach (FieldInfo f in typeof(AircraftParameters).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    if (f.Name.IndexOf("empty", StringComparison.OrdinalIgnoreCase) >= 0 && f.FieldType == typeof(float))
                        f.SetValue(parms, EmptyMassKg);
                    else if (f.Name.IndexOf("maxWeight", StringComparison.OrdinalIgnoreCase) >= 0 && f.FieldType == typeof(float))
                        f.SetValue(parms, MaxTakeoffMassKg);
                }
                ConfigureF15ExAirfoils(parms);
                ConfigurePeregrineLiveries(parms);
                if (donorDef.aircraftParameters.StatusDisplay != null)
                {
                    try
                    {
                        GameObject sdGo = Instantiate(donorDef.aircraftParameters.StatusDisplay, _prefabHolder.transform);
                        sdGo.name = "StatusDisplay_F15PI_Peregrine";
                        ConfigurePeregrineStatusDisplay(sdGo.GetComponent<StatusDisplay>(), null);
                        parms.StatusDisplay = sdGo;
                    }
                    catch (Exception sdEx)
                    {
                        Log?.LogWarning($"[F15PI UI] Failed to configure custom StatusDisplay prefab: {sdEx.Message}");
                    }
                }
                DontDestroyOnLoad(parms);
                pDef.aircraftParameters = parms;
            }

            GameObject prefab = CreateBasePeregrinePrefab(donorDef.unitPrefab, pDef);
            if (prefab == null)
            {
                Log.LogError("[F15PI Peregrine] Failed to instantiate base donor prefab; registration aborted.");
                return;
            }

            _peregrinePrefab = prefab;
            pDef.unitPrefab = _peregrinePrefab;
            DontDestroyOnLoad(pDef);

            // Register into Encyclopedia & Boscali/PALA factions FIRST so F-15PI icon is guaranteed
            // even before optional donor visual/collider cleanup runs.
            if (!enc.aircraft.Contains(pDef))
                enc.aircraft.Add(pDef);
            EnsureInEncyclopediaLookup(enc, pDef);
            AddToFactions(enc, donorDef, pDef);
            if (!isBeforeAfterLoad)
            {
                InjectIntoFixedWingHangars(enc);
                RegisterNetworkPrefab(_peregrinePrefab);
            }
            _isRegistered = true;

            FinalizePeregrinePrefab(_peregrinePrefab, pDef, donorDef, enc);

            NetworkIdentity netId = _peregrinePrefab.GetComponent<NetworkIdentity>();
            Log.LogInfo($"[F15PI Peregrine] Registered '{pDef.unitName}' (code='{pDef.code}', jsonKey='{pDef.jsonKey}', PrefabHash=0x{(netId != null ? netId.PrefabHash : 0):X8}, beforeAfterLoad={isBeforeAfterLoad}).");
        }

        private static GameObject CreateBasePeregrinePrefab(GameObject donorPrefab, AircraftDefinition pDef)
        {
            GameObject prefab = Instantiate(donorPrefab, _prefabHolder.transform);
            prefab.name = PeregrineJsonKey;
            prefab.SetActive(true);

            Aircraft aircraft = prefab.GetComponent<Aircraft>();
            if (aircraft != null)
            {
                FieldInfo fDef = typeof(Unit).GetField("definition", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    ?? typeof(Aircraft).GetField("definition", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                fDef?.SetValue(aircraft, pDef);
                aircraft.unitName = PeregrineName;

                if (aircraft.autopilot != null && pDef.aircraftParameters != null)
                {
                    try { Traverse.Create(aircraft.autopilot).Field("aircraftParameters").SetValue(pDef.aircraftParameters); } catch { }
                }
            }

            NetworkIdentity netId = prefab.GetComponent<NetworkIdentity>();
            if (netId != null)
            {
                int hash = ComputeStablePrefabHash(PeregrineJsonKey);
                netId.PrefabHash = hash;
                netId.ClearNetworkBehaviourCache();
                try
                {
                    Traverse.Create(netId).Field("_hasSpawned").SetValue(false);
                    Traverse.Create(netId).Field("_sceneId").SetValue(0UL);
                }
                catch { }
            }

            GameObject visualInstance = Instantiate(PeregrineVisualPrefab, prefab.transform, false);
            visualInstance.name = "F15PI_VisualRoot";
            visualInstance.transform.localPosition = Vector3.zero;
            visualInstance.transform.localRotation = Quaternion.identity;
            visualInstance.transform.localScale = Vector3.one;
            foreach (Transform vt in visualInstance.GetComponentsInChildren<Transform>(true))
                if (vt != null) vt.gameObject.layer = prefab.layer;

            Transform visModel = FindChildRecursive(visualInstance.transform, "F15PI_Model") ?? visualInstance.transform;
            if (visModel.name != "F15PI_Model") visModel.name = "F15PI_Model";

            return prefab;
        }

        private static void FinalizePeregrinePrefab(GameObject prefab, AircraftDefinition pDef, AircraftDefinition donorDef, Encyclopedia enc)
        {
            if (prefab == null) return;
            Aircraft aircraft = prefab.GetComponent<Aircraft>();
            Transform visContainer = prefab.transform.Find("F15PI_VisualRoot");
            Transform visModel = FindChildRecursive(visContainer != null ? visContainer : prefab.transform, "F15PI_Model") ?? visContainer;

            float alignedGroundY = -2.300f;
            try { alignedGroundY = AlignVisualRootToDonorWheelbase(prefab, visModel, donorDef); }
            catch (Exception ex) { Log?.LogWarning($"[F15PI Align] Warning: {ex.Message}"); }

            if (pDef != null)
            {
                // Center the 19.41m F-15PI airframe (F15PI_VisualRoot at +AlignedVisualDz) symmetrically inside hangar bays
                pDef.spawnOffset = new Vector3(0f, -alignedGroundY, -AlignedVisualDz);
                Log?.LogInfo($"[F15PI Align] Synced definition.spawnOffset={pDef.spawnOffset:F3} (dims {pDef.length:F2}m x {pDef.width:F2}m x {pDef.height:F2}m) for centered hangar clearance.");
            }

            try
            {
                UpgradeMaterialsToUrp(visModel, donorDef?.unitPrefab);
                F15PILiveryController livCtrl = prefab.GetComponent<F15PILiveryController>() ?? prefab.AddComponent<F15PILiveryController>();
                livCtrl.CacheSkinSlots(forceRescan: true);
                livCtrl.SetMaterials(DesertRaamSkinMat, ModEagleGreySkinMat, HaveGlassVSkinMat);
                livCtrl.ApplyLivery(0);
            }
            catch (Exception ex) { Log?.LogWarning($"[F15PI Materials] Warning: {ex.Message}"); }

            try { DisableDonorVisualsAndColliders(prefab, visModel, immediate: false, logSummary: true); }
            catch (Exception ex) { Log?.LogWarning($"[F15PI Cleanup] Warning: {ex.Message}"); }

            try
            {
                ConfigurePrimitiveAirframeColliders(prefab, alignedGroundY, AlignedVisualDz);
                IgnoreInternalAircraftCollisions(prefab);
            }
            catch (Exception ex) { Log?.LogWarning($"[F15PI Colliders] Warning: {ex.Message}"); }

            try { ConfigureTwinEngines(prefab, visModel); }
            catch (Exception ex) { Log?.LogWarning($"[F15PI Engines] Warning: {ex.Message}"); }

            try
            {
                ConfigureRealPeregrineMassAndBalance(prefab, aircraft, pDef);
                ConfigureAeroAndLift(prefab, aircraft, pDef);
                if (aircraft != null) ApplyPeregrineCenterOfMass(aircraft, logDetails: true);
            }
            catch (Exception ex) { Log?.LogWarning($"[F15PI Mass/Aero] Warning: {ex.Message}"); }

            try { ConfigureLights(prefab, visModel); }
            catch (Exception ex) { Log?.LogWarning($"[F15PI Lights] Warning: {ex.Message}"); }

            try
            {
                F15PIControlSurfaces ctrl = prefab.GetComponent<F15PIControlSurfaces>() ?? prefab.AddComponent<F15PIControlSurfaces>();
                ctrl.aircraft = aircraft;
                ctrl.visualRoot = visModel;
                ctrl.InitializeAndBind(prefab);
            }
            catch (Exception ex) { Log?.LogWarning($"[F15PI Surfaces] Warning: {ex.Message}"); }

            try
            {
                F15PICockpitAndWeapons.ConfigureWeaponsAndPylons(aircraft, pDef, donorDef, enc);
            }
            catch (Exception ex) { Log?.LogWarning($"[F15PI Weapons] Warning: {ex.Message}"); }

            try
            {
                Cockpit cp = prefab.GetComponentInChildren<Cockpit>(true);
                F15PICockpitAndWeapons.ConfigureCockpitAndMfd(aircraft, cp, donorDef?.unitPrefab);
            }
            catch (Exception ex) { Log?.LogWarning($"[F15PI Cockpit] Warning: {ex.Message}"); }

            try
            {
                F15PIDamageController dmgCtrl = prefab.GetComponent<F15PIDamageController>() ?? prefab.AddComponent<F15PIDamageController>();
                dmgCtrl.Initialize(aircraft, visModel);
            }
            catch (Exception ex) { Log?.LogWarning($"[F15PI Damage] Warning: {ex.Message}"); }

            if (prefab.GetComponent<F15PIDonorSuppressor>() == null)
                prefab.AddComponent<F15PIDonorSuppressor>();
        }

        public static void ConfigureSpawnedPeregrine(Aircraft aircraft)
        {
            if (aircraft == null) return;
            Transform visModel = FindChildRecursive(aircraft.transform, "F15PI_Model");
            DisableDonorVisualsAndColliders(aircraft.gameObject, visModel, immediate: false, logSummary: false);
            IgnoreInternalAircraftCollisions(aircraft.gameObject);
            ResetGroundSpawnVelocity(aircraft);
            ApplyPeregrineCenterOfMass(aircraft);
            ForceShowPeregrineHardpointOrdnance(aircraft);
            RefreshLocalCockpitCamera(aircraft, forceSwitch: false);
            F15PILiveryRuntime.ApplyToAircraft(aircraft, aircraft.NetworkLiveryKey);

            int id = aircraft.GetInstanceID();
            if (ConfiguredInstances.Add(id))
            {
                try
                {
                    ControlsFilter cf = aircraft.GetControlsFilter();
                    if (cf != null)
                        ApplyPeregrineFlightControlProfile(cf, aircraft.definition?.aircraftParameters, aiControlled: false);
                }
                catch { }

                F15PITwinEngineSync sync = aircraft.GetComponent<F15PITwinEngineSync>() ?? aircraft.gameObject.AddComponent<F15PITwinEngineSync>();
                sync.BindAndVerify(logSnapshot: true);

                F15PIControlSurfaces ctrl = aircraft.GetComponent<F15PIControlSurfaces>();
                if (ctrl != null)
                {
                    ctrl.aircraft = aircraft;
                    ctrl.visualRoot = visModel;
                }

                if (aircraft.GetComponent<F15PIJesterVoiceController>() == null)
                    aircraft.gameObject.AddComponent<F15PIJesterVoiceController>();
                try { F15PIWsoVoiceLibrary.EnsureLoaded(); } catch { }

                if (Instance != null)
                    Instance.StartCoroutine(PostSpawnDonorCleanup(aircraft));
            }
        }

        private static IEnumerator PostSpawnDonorCleanup(Aircraft aircraft)
        {
            yield return null;
            if (aircraft != null)
            {
                Transform visModel = FindChildRecursive(aircraft.transform, "F15PI_Model");
                DisableDonorVisualsAndColliders(aircraft.gameObject, visModel, immediate: false, logSummary: false);
                ForceShowPeregrineHardpointOrdnance(aircraft);
                RefreshLocalCockpitCamera(aircraft, forceSwitch: false);
            F15PILiveryRuntime.ApplyToAircraft(aircraft, aircraft.NetworkLiveryKey);
            }
            yield return new WaitForSeconds(0.25f);
            if (aircraft != null)
            {
                Transform visModel = FindChildRecursive(aircraft.transform, "F15PI_Model");
                DisableDonorVisualsAndColliders(aircraft.gameObject, visModel, immediate: false, logSummary: true);
                ForceShowPeregrineHardpointOrdnance(aircraft);
                IgnoreInternalAircraftCollisions(aircraft.gameObject, logSummary: true);
                ApplyPeregrineCenterOfMass(aircraft, logDetails: true);
                RefreshLocalCockpitCamera(aircraft, forceSwitch: false);
            F15PILiveryRuntime.ApplyToAircraft(aircraft, aircraft.NetworkLiveryKey);
            }
            yield return new WaitForSeconds(1.25f);
            if (aircraft != null && !aircraft.disabled && aircraft.LocalSim)
            {
                try
                {
                    float pitchDeg = Mathf.Asin(Mathf.Clamp(aircraft.transform.forward.y, -1f, 1f)) * Mathf.Rad2Deg;
                    float velY = aircraft.rb != null ? aircraft.rb.velocity.y : 0f;
                    int detachedCnt = 0, damagedCnt = 0, zeroEffCnt = 0, aeroCnt = 0;
                    float liveWingArea = 0f;
                    var seen = new HashSet<int>();
                    IEnumerable<AeroPart> parts = (aircraft.partLookup != null ? aircraft.partLookup.OfType<AeroPart>() : Enumerable.Empty<AeroPart>())
                        .Concat(aircraft.GetComponentsInChildren<AeroPart>(true));
                    foreach (AeroPart ap in parts)
                    {
                        if (ap == null || !seen.Add(ap.GetInstanceID())) continue;
                        aeroCnt++;
                        liveWingArea += ap.GetWingArea();
                        if (ap.IsDetached()) detachedCnt++;
                        if (ap.hitPoints < 99.5f) damagedCnt++;
                        if (FiApWingEff != null && (float)FiApWingEff.GetValue(ap) < 0.1f) zeroEffCnt++;
                    }
                    Log?.LogInfo(
                        $"[F15PI FlightDiag] t+1.5s speed={aircraft.speed:F1}m/s ({aircraft.speed * 1.94384f:F0}kt), velY={velY:F2}m/s, " +
                        $"pitch={pitchDeg:F2}deg, radarAlt={aircraft.radarAlt:F2}m, AeroParts={aeroCnt}, area={liveWingArea:F1}m^2, detached={detachedCnt}, damaged={damagedCnt}, zeroEff={zeroEffCnt}.");
                }
                catch { }
            }
        }

        private static bool TryGetMeshBoundsInSpace(Transform tr, Transform spaceT, out Vector3 minP, out Vector3 maxP)
        {
            minP = Vector3.zero;
            maxP = Vector3.zero;
            if (tr == null || spaceT == null) return false;
            MeshFilter mf = tr.GetComponent<MeshFilter>();
            if (mf == null || mf.sharedMesh == null) return false;
            Bounds mb = mf.sharedMesh.bounds;
            Vector3 c = mb.center;
            Vector3 e = mb.extents;
            minP = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            maxP = new Vector3(float.MinValue, float.MinValue, float.MinValue);
            for (int sx = -1; sx <= 1; sx += 2)
                for (int sy = -1; sy <= 1; sy += 2)
                    for (int sz = -1; sz <= 1; sz += 2)
                    {
                        Vector3 p = spaceT.InverseTransformPoint(tr.TransformPoint(c + new Vector3(e.x * sx, e.y * sy, e.z * sz)));
                        minP = Vector3.Min(minP, p);
                        maxP = Vector3.Max(maxP, p);
                    }
            return true;
        }

        public static float AlignedGroundY = -2.300f;
        public static float AlignedVisualDz = 1.500f;

        private static float AlignVisualRootToDonorWheelbase(GameObject prefab, Transform visModel, AircraftDefinition donorDef)
        {
            float spawnGroundY = (donorDef != null && donorDef.spawnOffset.y > 0.05f) ? -donorDef.spawnOffset.y : -2.300f;
            AlignedGroundY = spawnGroundY;
            if (prefab == null || visModel == null) return spawnGroundY;
            try
            {
                FieldInfo fiWheels = typeof(LandingGear).GetField("wheels", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                FieldInfo fiUnsprung = typeof(LandingGear).GetField("unsprung", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                FieldInfo fiRadius = typeof(LandingGear).GetField("wheelRadius", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                FieldInfo fiTravel = typeof(LandingGear).GetField("suspensionTravel", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                FieldInfo fiMaxComp = typeof(LandingGear).GetField("maxCompression", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                FieldInfo fiGearCol = typeof(LandingGear).GetField("gearCollider", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                FieldInfo fiSpringRate = typeof(LandingGear).GetField("springRate", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                FieldInfo fiCompDist = typeof(LandingGear).GetField("compressionDistance", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                FieldInfo fiBraked = typeof(LandingGear).GetField("braked", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                FieldInfo fiBrakeStr = typeof(LandingGear).GetField("brakeStrength", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

                float donorNoseZ = 0f, donorMainZ = 0f;
                int nCnt = 0, mCnt = 0;
                float sumCastBottomY = 0f;
                int castCnt = 0;

                foreach (LandingGear lg in prefab.GetComponentsInChildren<LandingGear>(true))
                {
                    if (lg == null) continue;
                    Transform refT = (fiUnsprung?.GetValue(lg) as GameObject)?.transform
                                  ?? (FiLgCastPoint?.GetValue(lg) as Transform)
                                  ?? lg.transform;
                    Transform[] wheels = fiWheels?.GetValue(lg) as Transform[];
                    Transform w0 = (wheels != null && wheels.Length > 0 && wheels[0] != null) ? wheels[0] : refT;
                    Vector3 wLoc = prefab.transform.InverseTransformPoint(w0.position);
                    bool isNose = wLoc.z > 0.5f || lg.name.IndexOf("nose", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (isNose) { donorNoseZ += wLoc.z; nCnt++; }
                    else { donorMainZ += wLoc.z; mCnt++; }

                    if (FiLgCastPoint?.GetValue(lg) is Transform castT && castT != null)
                    {
                        float travel = fiTravel != null ? (float)fiTravel.GetValue(lg) : 0.45f;
                        sumCastBottomY += prefab.transform.InverseTransformPoint(castT.position).y - travel;
                        castCnt++;
                    }
                }
                donorNoseZ = nCnt > 0 ? donorNoseZ / nCnt : 3.215f;
                donorMainZ = mCnt > 0 ? donorMainZ / mCnt : -2.187f;

                float castBottomY = castCnt > 0 ? (sumCastBottomY / castCnt) : spawnGroundY;
                float targetGroundY = spawnGroundY;
                AlignedGroundY = targetGroundY;

                // Ensure F15PI_VisualRoot is un-offset and upright (+Y up, +Z forward) BEFORE measuring mesh bounds inside it,
                // because visModel (F15PI_Model) has a (-90, 180, 0) child rotation from Blender FBX import.
                Transform parentContainer = visModel.parent != null && visModel.parent != prefab.transform ? visModel.parent : visModel;
                parentContainer.localPosition = Vector3.zero;
                parentContainer.localRotation = Quaternion.identity;
                parentContainer.localScale = Vector3.one;

                float f15MainMinY = 0f, f15NoseMinY = 0.0316f;
                float f15MainZ = -2.1868f, f15NoseZ = 3.2153f, f15MainAbsX = 1.4080f;
                float f15MainRadius = 0.430f, f15NoseRadius = 0.250f;

                float sMainMinY = 0f, sMainZ = 0f, sMainX = 0f, sMainR = 0f; int smc = 0;
                foreach (string wn in new[] { "Wheel_Main_L", "Wheel_Main_R" })
                {
                    Transform wt = FindChildRecursive(visModel, wn);
                    if (TryGetMeshBoundsInSpace(wt, parentContainer, out Vector3 lo, out Vector3 hi))
                    {
                        sMainMinY += lo.y;
                        sMainZ += 0.5f * (lo.z + hi.z);
                        sMainX += Mathf.Abs(0.5f * (lo.x + hi.x));
                        sMainR += 0.5f * (hi.y - lo.y);
                        smc++;
                    }
                }
                if (smc > 0)
                {
                    f15MainMinY = sMainMinY / smc;
                    f15MainZ = sMainZ / smc;
                    f15MainAbsX = sMainX / smc;
                    f15MainRadius = Mathf.Clamp(sMainR / smc, 0.20f, 0.60f);
                }
                Transform noseWt = FindChildRecursive(visModel, "Wheel_Nose");
                if (TryGetMeshBoundsInSpace(noseWt, parentContainer, out Vector3 nLo, out Vector3 nHi))
                {
                    f15NoseMinY = nLo.y;
                    f15NoseZ = 0.5f * (nLo.z + nHi.z);
                    f15NoseRadius = Mathf.Clamp(0.5f * (nHi.y - nLo.y), 0.15f, 0.45f);
                }

                float donorMidZ = (donorNoseZ + donorMainZ) * 0.5f;
                float f15MidZ = (f15NoseZ + f15MainZ) * 0.5f;
                float dz = Mathf.Clamp(donorMidZ - f15MidZ, -1.5f, 1.5f);
                AlignedVisualDz = dz;
                float visPosY = targetGroundY - f15MainMinY;
                parentContainer.localPosition = new Vector3(0f, visPosY, dz);

                float alignedMainZ = dz + f15MainZ;
                float alignedNoseZ = dz + f15NoseZ;
                float actualMainBottomY = visPosY + f15MainMinY;
                float actualNoseBottomY = visPosY + f15NoseMinY;

                // Synchronize every donor LandingGear raycast & wheelRadius directly to targetGroundY with static weight pre-compression
                // so frame-0 hangar/tarmac spawn produces immediate static equilibrium without a vertical suspension drop or pitch bounce.
                float refSpawnWeightN = (EmptyMassKg + TargetFuelKg * 0.85f) * 9.81f;
                foreach (LandingGear lg in prefab.GetComponentsInChildren<LandingGear>(true))
                {
                    if (lg == null) continue;
                    Transform refT = (fiUnsprung?.GetValue(lg) as GameObject)?.transform
                                  ?? (FiLgCastPoint?.GetValue(lg) as Transform)
                                  ?? lg.transform;
                    Vector3 lp = prefab.transform.InverseTransformPoint(refT.position);
                    bool isNose = lp.z > 0.5f || lg.name.IndexOf("nose", StringComparison.OrdinalIgnoreCase) >= 0;
                    float r = isNose ? f15NoseRadius : f15MainRadius;
                    fiRadius?.SetValue(lg, r);

                    float travel = fiTravel != null ? (float)fiTravel.GetValue(lg) : 0.45f;
                    fiMaxComp?.SetValue(lg, Mathf.Max(0.40f, travel * 0.94f));
                    if (fiGearCol?.GetValue(lg) is Collider gc && gc != null)
                    {
                        gc.enabled = false;
                        fiGearCol.SetValue(lg, null);
                    }

                    float rawSpring = fiSpringRate != null ? (float)fiSpringRate.GetValue(lg) : (isNose ? 300000f : 500000f);
                    float effSpring = Mathf.Max(50000f, rawSpring * (isNose ? 1.2f : 1.5f));
                    float loadShare = isNose ? 0.22f : 0.39f;
                    float staticComp = Mathf.Clamp((refSpawnWeightN * loadShare) / effSpring, 0.08f, travel * 0.45f);

                    string cpName = $"CastPoint_F15PI_{(isNose ? "Nose" : (lp.x < 0f ? "MainL" : "MainR"))}";
                    Transform cp = prefab.transform.Find(cpName);
                    if (cp == null)
                    {
                        var cpGo = new GameObject(cpName);
                        cpGo.transform.SetParent(prefab.transform, false);
                        cp = cpGo.transform;
                    }
                    cp.localRotation = Quaternion.identity;
                    cp.localScale = Vector3.one;
                    float tx = isNose ? 0f : (lp.x < 0f ? -f15MainAbsX : f15MainAbsX);
                    float tz = isNose ? alignedNoseZ : alignedMainZ;
                    cp.localPosition = new Vector3(tx, targetGroundY + travel - staticComp, tz);
                    FiLgCastPoint?.SetValue(lg, cp);
                    fiCompDist?.SetValue(lg, staticComp);
                    if (!isNose)
                    {
                        fiBraked?.SetValue(lg, true);
                        fiBrakeStr?.SetValue(lg, 1.0f);
                    }
                }

                // Adjust WheelCollider center, radius & position so tire bottoms rest flush on the runway (0 floating, 0 sinking)
                var wcLog = new List<string>();
                foreach (WheelCollider wc in prefab.GetComponentsInChildren<WheelCollider>(true))
                {
                    if (wc == null) continue;
                    Vector3 wcLoc = prefab.transform.InverseTransformPoint(wc.transform.position);
                    bool isNose = wcLoc.z > 0.5f || wc.name.IndexOf("nose", StringComparison.OrdinalIgnoreCase) >= 0;
                    float r = isNose ? f15NoseRadius : f15MainRadius;
                    float tx = isNose ? 0f : (wcLoc.x < 0f ? -f15MainAbsX : f15MainAbsX);
                    float tz = isNose ? alignedNoseZ : alignedMainZ;
                    float tireBotY = targetGroundY;

                    wc.radius = r;
                    float staticSuspEq = wc.suspensionDistance * 0.85f;
                    wc.transform.position = prefab.transform.TransformPoint(new Vector3(tx, tireBotY + r + staticSuspEq, tz));
                    wc.center = Vector3.zero;
                    if (!isNose) wc.brakeTorque = 80000f;
                    Vector3 finalLoc = prefab.transform.InverseTransformPoint(wc.transform.position);
                    wcLog.Add($"{wc.name}@({finalLoc.x:F2},{finalLoc.y:F3},{finalLoc.z:F2}) r={wc.radius:F3} susp={wc.suspensionDistance:F2}");
                }

                Log?.LogInfo(
                    $"[F15PI Align] visualPos={parentContainer.localPosition:F3}, targetGroundY={targetGroundY:F3} (spawnGroundY={spawnGroundY:F3}, donorCastBottomY={castBottomY:F3}), dz={dz:F3}, " +
                    $"noseR={f15NoseRadius:F3} (bot={actualNoseBottomY:F3}, Z={alignedNoseZ:F3}), mainR={f15MainRadius:F3} (bot={actualMainBottomY:F3}, X=+-{f15MainAbsX:F3}, Z={alignedMainZ:F3}), Wheels=[{string.Join("; ", wcLog)}].");
                return targetGroundY;
            }
            catch (Exception ex)
            {
                Log?.LogWarning($"[F15PI Align] Alignment fallback: {ex.Message}");
                return spawnGroundY;
            }
        }

        public static bool IsForbiddenDonorMountName(string nameOrKey)
        {
            if (string.IsNullOrEmpty(nameOrKey)) return false;
            string low = nameOrKey.ToLowerInvariant();
            if (low.Contains("gun") || low.Contains("cannon") || low.Contains("vulcan")) return false;
            return low.Contains("tailhook") || low.Contains("tail_hook") ||
                   low.Contains("internal") || low.Contains("baydoor") ||
                   low.Contains("weaponbay") || low.Contains("missilebay") ||
                   low.Contains("multirole1");
        }

        public static bool IsForbiddenDonorMount(WeaponMount m, string objName = null)
        {
            if (m != null)
            {
                if (m.missileBay) return true;
                if (IsForbiddenDonorMountName(m.name) ||
                    IsForbiddenDonorMountName(m.mountName) ||
                    IsForbiddenDonorMountName(m.jsonKey) ||
                    IsForbiddenDonorMountName(m.info?.weaponName) ||
                    IsForbiddenDonorMountName(m.info?.shortName))
                    return true;
            }
            return IsForbiddenDonorMountName(objName);
        }

        public static void StripForbiddenObject(GameObject go, bool immediate = false)
        {
            if (go == null) return;
            try
            {
                foreach (Renderer r in go.GetComponentsInChildren<Renderer>(true))
                {
                    if (r == null) continue;
                    r.enabled = false;
                    r.forceRenderingOff = true;
                }
                foreach (Collider c in go.GetComponentsInChildren<Collider>(true))
                {
                    if (c == null || c is WheelCollider) continue;
                    c.enabled = false;
                }
                if (go.activeSelf) go.SetActive(false);
            }
            catch { }
        }

        public static void DisableDonorVisualsAndColliders(GameObject prefab, Transform visModel, bool immediate = false, bool logSummary = false)
        {
            if (prefab == null) return;
            try
            {
                Transform visContainer = FindChildRecursive(prefab.transform, "F15PI_VisualRoot");
                Transform mountsRoot = prefab.transform.Find("F15PI_HardpointMounts");
                Transform primColsRoot = prefab.transform.Find("F15PI_PrimitiveColliders");

                bool IsProtectedF15Transform(Transform t)
                {
                    if (t == null) return false;
                    if (visContainer != null && (t == visContainer || t.IsChildOf(visContainer))) return true;
                    if (visModel != null && (t == visModel || t.IsChildOf(visModel))) return true;
                    if (primColsRoot != null && (t == primColsRoot || t.IsChildOf(primColsRoot))) return true;
                    if (t.gameObject.name.StartsWith("F15PI_Col_", StringComparison.Ordinal)) return true;
                    return false;
                }

                var keepAfterburner = new HashSet<Renderer>();
                foreach (JetNozzle jn in prefab.GetComponentsInChildren<JetNozzle>(true))
                {
                    if (jn == null) continue;
                    Traverse jnTr = Traverse.Create(jn);
                    if (jnTr.Field("glow").GetValue() is ParticleSystem gPs && gPs != null)
                    {
                        Renderer gPsR = gPs.GetComponent<Renderer>();
                        if (gPsR != null) keepAfterburner.Add(gPsR);
                    }
                    object hObj = jnTr.Field("heatHaze").GetValue();
                    if (hObj != null && Traverse.Create(hObj).Field("system").GetValue() is ParticleSystem hPs && hPs != null)
                    {
                        Renderer hPsR = hPs.GetComponent<Renderer>();
                        if (hPsR != null) keepAfterburner.Add(hPsR);
                    }
                    if (!(FiJnAfterburners?.GetValue(jn) is IEnumerable abs)) continue;
                    foreach (object ab in abs)
                    {
                        if (ab == null) continue;
                        Traverse abT = Traverse.Create(ab);
                        Renderer g = abT.Field("nozzleGlowRenderer").GetValue<Renderer>();
                        Renderer f = abT.Field("flameRenderer").GetValue<Renderer>();
                        if (g != null) keepAfterburner.Add(g);
                        if (f != null) keepAfterburner.Add(f);
                    }
                }

                // Preserve ONLY donor Pilot character skinned meshes (never EjectionSeat / seat / pan / rail meshes!)
                var keepPilotRenderers = new HashSet<Renderer>();
                FieldInfo fiPilotSmr = typeof(Pilot).GetField("skinnedMeshRenderer", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                foreach (Pilot p in prefab.GetComponentsInChildren<Pilot>(true))
                {
                    if (p == null) continue;
                    if (fiPilotSmr?.GetValue(p) is Renderer pilotSmr && pilotSmr != null)
                        keepPilotRenderers.Add(pilotSmr);
                    foreach (Renderer pr in p.GetComponentsInChildren<Renderer>(true))
                    {
                        if (pr == null) continue;
                        string pn = pr.gameObject.name.ToLowerInvariant();
                        bool isSeatMesh = pn.Contains("seat") || pn.Contains("eject") || pn.Contains("chair") ||
                                          pn.Contains("cushion") || pn.Contains("rail") || pn.Contains("frame") ||
                                          pr.GetComponentInParent<EjectionSeat>(true) != null;
                        if (isSeatMesh)
                        {
                            pr.enabled = false;
                            pr.forceRenderingOff = true;
                            continue;
                        }
                        if (pr is SkinnedMeshRenderer || pr == (fiPilotSmr?.GetValue(p) as Renderer))
                            keepPilotRenderers.Add(pr);
                    }
                }

                // Clear donor renderer tracking lists on Aircraft (and Unit/Cockpit) so SwitchState(cockpit) NEVER culls F15PI meshes or re-enables Ifrit meshes!
                try
                {
                    Aircraft acComp = prefab.GetComponent<Aircraft>();
                    if (acComp != null)
                    {
                        Traverse acT = Traverse.Create(acComp);
                        acT.Field("cockpitRenderers").SetValue(Array.Empty<Renderer>());
                        acT.Field("exteriorRenderers").SetValue(Array.Empty<Renderer>());
                    }

                    WeaponManager wm = prefab.GetComponentInChildren<WeaponManager>(true);
                    if (wm != null)
                    {
                        Traverse wmT = Traverse.Create(wm);
                        wmT.Field("colorables").GetValue<List<Renderer>>()?.Clear();
                        wmT.Field("skinnables").GetValue<List<Renderer>>()?.Clear();
                    }
                }
                catch { }

                var disabledBays = new List<string>();
                var disabledScripts = new List<string>();
                var disabledColliders = new List<string>();
                int disabledRenderers = 0;

                // 1. Hide any forbidden donor internal/tailhook objects injected into F15PI_HardpointMounts or Hardpoints
                if (mountsRoot != null)
                {
                    foreach (Transform child in mountsRoot.GetComponentsInChildren<Transform>(true))
                    {
                        if (child == null || child == mountsRoot) continue;
                        if (IsForbiddenDonorMountName(child.name))
                        {
                            disabledScripts.Add($"ForbiddenMount:{child.name}");
                            StripForbiddenObject(child.gameObject, immediate: false);
                        }
                    }
                }
                foreach (Hardpoint hp in prefab.GetComponentsInChildren<Hardpoint>(true))
                {
                    if (hp == null) continue;
                    hp.bayDoors = Array.Empty<BayDoor>();
                    hp.doorOpenDuration = 0f;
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
                    if (FiHpSpawnedPrefab?.GetValue(hp) is GameObject sp && sp != null && IsForbiddenDonorMount(null, sp.name))
                    {
                        disabledScripts.Add($"SpawnedForbidden:{sp.name}");
                        StripForbiddenObject(sp, immediate: false);
                    }
                }

                // 2. Disable every donor BayDoor component & its renderers/colliders (NEVER Destroy donor scripts or GameObjects)
                foreach (BayDoor bd in prefab.GetComponentsInChildren<BayDoor>(true))
                {
                    if (bd == null || IsProtectedF15Transform(bd.transform)) continue;
                    disabledBays.Add(bd.name);
                    bd.enabled = false;
                    foreach (Renderer r in bd.GetComponentsInChildren<Renderer>(true))
                    {
                        if (r == null || IsProtectedF15Transform(r.transform) || keepAfterburner.Contains(r)) continue;
                        if (r is MeshRenderer || r is SkinnedMeshRenderer)
                        {
                            r.enabled = false;
                            r.forceRenderingOff = true;
                            disabledRenderers++;
                        }
                    }
                    foreach (Collider c in bd.GetComponentsInChildren<Collider>(true))
                    {
                        if (c == null || c is WheelCollider || IsProtectedF15Transform(c.transform)) continue;
                        disabledColliders.Add($"{c.name}:{c.GetType().Name}");
                        c.enabled = false;
                    }
                }

                // 3. Disable WeaponBay / MissileBay / TailHook donor MonoBehaviour rendering & colliders safely (never Destroy scripts)
                foreach (MonoBehaviour mb in prefab.GetComponentsInChildren<MonoBehaviour>(true))
                {
                    if (mb == null || IsProtectedF15Transform(mb.transform)) continue;
                    string tn = mb.GetType().Name;
                    if (tn.IndexOf("WeaponBay", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        tn.IndexOf("MissileBay", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        tn.IndexOf("TailHook", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        disabledScripts.Add($"{mb.name}:{tn}");
                        mb.enabled = false;
                        foreach (Renderer r in mb.GetComponentsInChildren<Renderer>(true))
                        {
                            if (r == null || IsProtectedF15Transform(r.transform) || keepAfterburner.Contains(r)) continue;
                            if (r is MeshRenderer || r is SkinnedMeshRenderer)
                            {
                                r.enabled = false;
                                r.forceRenderingOff = true;
                                disabledRenderers++;
                            }
                        }
                        foreach (Collider c in mb.GetComponentsInChildren<Collider>(true))
                        {
                            if (c == null || c is WheelCollider || IsProtectedF15Transform(c.transform)) continue;
                            disabledColliders.Add($"{c.name}:{c.GetType().Name}");
                            c.enabled = false;
                        }
                    }
                }

                // 4. Disable LandingGear bumpStop & unsprung donor renderers/colliders + shrink donor canard colliders (F-4E pattern)
                FieldInfo fiBumpStop = typeof(LandingGear).GetField("bumpStop", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                FieldInfo fiUnsprung = typeof(LandingGear).GetField("unsprung", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                FieldInfo fiGearCol = typeof(LandingGear).GetField("gearCollider", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                foreach (LandingGear lg in prefab.GetComponentsInChildren<LandingGear>(true))
                {
                    if (lg == null) continue;
                    if (fiGearCol?.GetValue(lg) is Collider lgCol && lgCol != null && !(lgCol is WheelCollider))
                    {
                        disabledColliders.Add($"{lgCol.name}:{lgCol.GetType().Name}");
                        lgCol.enabled = false;
                    }
                    foreach (GameObject go in new[] { fiBumpStop?.GetValue(lg) as GameObject, fiUnsprung?.GetValue(lg) as GameObject })
                    {
                        if (go == null || go == prefab || IsProtectedF15Transform(go.transform)) continue;
                        foreach (Renderer r in go.GetComponentsInChildren<Renderer>(true))
                        {
                            if (r == null || IsProtectedF15Transform(r.transform) || keepAfterburner.Contains(r)) continue;
                            if (r is MeshRenderer || r is SkinnedMeshRenderer)
                            {
                                r.enabled = false;
                                r.forceRenderingOff = true;
                                disabledRenderers++;
                            }
                        }
                        foreach (Collider c in go.GetComponentsInChildren<Collider>(true))
                        {
                            if (c == null || c is WheelCollider || IsProtectedF15Transform(c.transform)) continue;
                            disabledColliders.Add($"{c.name}:{c.GetType().Name}");
                            c.enabled = false;
                        }
                        if (go.GetComponentInChildren<WheelCollider>(true) == null && go.GetComponentInChildren<LandingGear>(true) == null)
                            go.SetActive(false);
                    }
                }

                // 5. Disable every donor Renderer (Mesh, Skinned, Sprite, Line, Trail), donor TacScreen, Canvas & interior/intake red lights
                //    outside F15PI_VisualRoot / F15PI_HardpointMounts / Afterburner glow / Pilot crew
                foreach (Renderer r in prefab.GetComponentsInChildren<Renderer>(true))
                {
                    if (r == null || IsProtectedF15Transform(r.transform)) continue;
                    if (IsCustomSupersonicPlumeTransform(r.transform)) continue;
                    if (mountsRoot != null && r.transform.IsChildOf(mountsRoot)) continue;
                    if (r.GetComponentInParent<Weapon>(true) != null || r.GetComponentInParent<Turret>(true) != null || r.GetComponentInParent<Gun>(true) != null) continue;
                    if (r.name.StartsWith("F15PI_", StringComparison.Ordinal)) continue;
                    if (keepAfterburner.Contains(r)) { r.forceRenderingOff = false; continue; }
                    if (keepPilotRenderers.Contains(r)) continue;
                    if (r is ParticleSystemRenderer && r.GetComponentInParent<JetNozzle>(true) != null) continue;
                    if (r is SpriteRenderer)
                    {
                        Vector3 srLoc = prefab.transform.InverseTransformPoint(r.transform.position);
                        bool isExternalNavOrNose = r.GetComponentInParent<NavLights>(true) != null || Mathf.Abs(srLoc.x) > 3.0f || srLoc.z < -6.5f || srLoc.y < -0.5f;
                        if (isExternalNavOrNose) continue;
                    }

                    r.enabled = false;
                    r.forceRenderingOff = true;
                    if (logSummary) disabledScripts.Add($"DonorR:{r.name}");
                    disabledRenderers++;
                }

                // Disable any KR-67 EjectionSeat / TacScreen / world Canvas / interior red cockpit indicator Lights visible inside intakes
                foreach (EjectionSeat es in prefab.GetComponentsInChildren<EjectionSeat>(true))
                {
                    if (es == null || IsProtectedF15Transform(es.transform)) continue;
                    foreach (Renderer er in es.GetComponentsInChildren<Renderer>(true))
                    {
                        if (er == null || keepPilotRenderers.Contains(er) || IsProtectedF15Transform(er.transform)) continue;
                        er.enabled = false;
                        er.forceRenderingOff = true;
                        disabledRenderers++;
                    }
                }
                foreach (TacScreen ts in prefab.GetComponentsInChildren<TacScreen>(true))
                {
                    if (ts == null || IsProtectedF15Transform(ts.transform)) continue;
                    ts.enabled = false;
                    ts.gameObject.SetActive(false);
                }
                foreach (Canvas cv in prefab.GetComponentsInChildren<Canvas>(true))
                {
                    if (cv == null || IsProtectedF15Transform(cv.transform)) continue;
                    if (cv.GetComponentInParent<F15PIWadDisplayRenderer>(true) != null) continue;
                    cv.enabled = false;
                    cv.gameObject.SetActive(false);
                }
                foreach (Light dl in prefab.GetComponentsInChildren<Light>(true))
                {
                    if (dl == null || IsProtectedF15Transform(dl.transform)) continue;
                    if (dl.GetComponentInParent<JetNozzle>(true) != null || dl.GetComponentInParent<Gun>(true) != null) continue;
                    Vector3 lp = prefab.transform.InverseTransformPoint(dl.transform.position);
                    bool isInteriorIntakeGlow = (dl.GetComponentInParent<Cockpit>(true) != null) ||
                                                (Mathf.Abs(lp.x) < 1.35f && lp.z > -1.0f && lp.z < 5.8f && lp.y > (AlignedGroundY + 1.25f));
                    if (isInteriorIntakeGlow)
                    {
                        dl.enabled = false;
                        dl.intensity = 0f;
                    }
                }

                // 6. Keep structural KR-67 UnitPart/AeroPart Colliders active (like F-4E) so SetComplexPhysics RBs retain valid inertia;
                //    disable ONLY lower/sprung gear, BayDoor, EjectionSeat, CanopyFrame, and Pilot colliders.
                foreach (Collider c in prefab.GetComponentsInChildren<Collider>(true))
                {
                    if (c == null || c is WheelCollider) continue;
                    if (IsProtectedF15Transform(c.transform)) continue;
                    if (mountsRoot != null && c.transform.IsChildOf(mountsRoot)) continue;
                    if (c.GetComponentInParent<Weapon>(true) != null || c.GetComponentInParent<Turret>(true) != null || c.GetComponentInParent<Gun>(true) != null) continue;

                    string cn = c.gameObject.name.ToLowerInvariant();
                    if (cn.Contains("canard") && c is BoxCollider cbc)
                    {
                        cbc.size = new Vector3(Mathf.Min(cbc.size.x, 0.65f), cbc.size.y, cbc.size.z);
                        cbc.center = new Vector3(cbc.center.x * 0.35f, cbc.center.y, cbc.center.z);
                        continue;
                    }

                    bool isGearOrBayCollider =
                        cn.Contains("sprung") || cn.Contains("bumpstop") || cn.Contains("bay") ||
                        cn.Contains("door") || cn.Contains("hook") || cn.Contains("seat") ||
                        cn.Contains("canopy") || cn.Contains("pilot") || cn.Contains("capsule") ||
                        c.gameObject == prefab;

                    if (isGearOrBayCollider || c.GetComponent<BayDoor>() != null)
                    {
                        disabledColliders.Add($"{c.name}:{c.GetType().Name}");
                        c.enabled = false;
                    }
                }

                if (logSummary && (disabledRenderers > 0 || disabledBays.Count > 0 || disabledColliders.Count > 0 || disabledScripts.Count > 0))
                {
                    string baysTxt = disabledBays.Count > 0 ? string.Join(", ", disabledBays.Distinct()) : "none";
                    string scriptsTxt = disabledScripts.Count > 0 ? string.Join(", ", disabledScripts.Distinct()) : "none";
                    string colsTxt = disabledColliders.Count > 0 ? string.Join(", ", disabledColliders.Take(24)) + (disabledColliders.Count > 24 ? $" ...(+{disabledColliders.Count - 24} more)" : "") : "none";
                    Log?.LogInfo(
                        $"[F15PI Cleanup] Disabled {disabledRenderers} donor Mesh/Skinned renderers, {disabledBays.Count} BayDoors=[{baysTxt}], " +
                        $"{disabledScripts.Count} Bay/Hook scripts=[{scriptsTxt}], {disabledColliders.Count} donor Colliders=[{colsTxt}].");
                }
            }
            catch (Exception ex)
            {
                Log?.LogWarning($"[F15PI Cleanup] Non-fatal cleanup exception: {ex.Message}");
            }
        }

        private static void ConfigurePrimitiveAirframeColliders(GameObject prefab, float groundY, float dz)
        {
            if (prefab == null) return;
            Transform existing = prefab.transform.Find("F15PI_PrimitiveColliders");
            if (existing != null) DestroyImmediate(existing.gameObject);

            GameObject colRoot = new GameObject("F15PI_PrimitiveColliders");
            colRoot.transform.SetParent(prefab.transform, false);
            colRoot.layer = prefab.layer;

            void AddBox(string colName, Vector3 center, Vector3 size)
            {
                GameObject go = new GameObject(colName);
                go.layer = prefab.layer;
                go.transform.SetParent(colRoot.transform, false);
                BoxCollider bc = go.AddComponent<BoxCollider>();
                bc.center = center;
                bc.size = size;
            }

            // Align all 4 airframe colliders strictly with F15PI_VisualRoot (dz) so tail colliders never protrude behind the stabilators into hangar back walls.
            AddBox("F15PI_Col_Fuselage", new Vector3(0f, groundY + 2.35f, dz + 0.60f), new Vector3(1.85f, 1.35f, 16.20f));
            AddBox("F15PI_Col_Wing_L",   new Vector3(-3.85f, groundY + 2.72f, dz - 3.00f), new Vector3(5.25f, 0.22f, 4.30f));
            AddBox("F15PI_Col_Wing_R",   new Vector3(+3.85f, groundY + 2.72f, dz - 3.00f), new Vector3(5.25f, 0.22f, 4.30f));
            AddBox("F15PI_Col_Tails",    new Vector3(0f, groundY + 4.35f, dz - 7.20f), new Vector3(3.70f, 2.75f, 2.40f));
            Log?.LogInfo(
                $"[F15PI Colliders] Configured 4 primitive BoxColliders relative to groundY={groundY:F3}, dz={dz:F3} " +
                $"(FuselageZ=[{dz - 7.50f:F2}..{dz + 8.70f:F2}], TailsZ=[{dz - 8.40f:F2}..{dz - 6.00f:F2}]).");
        }

        public static void ResetGroundSpawnVelocity(Aircraft ac)
        {
            if (ac == null) return;
            try
            {
                float spawnGroundClearY = (ac.definition != null ? ac.definition.spawnOffset.y : 2.30f) + 1.50f;
                bool isHangarSpawn = ac.NetworkspawningHangar != null;
                bool isAirSpawn = !isHangarSpawn && (ac.radarAlt > spawnGroundClearY || ac.startingVelocity.sqrMagnitude > 4.0f);
                if (isAirSpawn) return;

                Vector3 baseVel = isHangarSpawn ? ac.NetworkspawningHangar.GetVelocity() : Vector3.zero;
                Vector3 baseAngVel = isHangarSpawn ? ac.NetworkspawningHangar.GetAngularVelocity() : Vector3.zero;

                var cleared = new HashSet<int>();
                void ZeroRb(Rigidbody rb)
                {
                    if (rb == null || rb.isKinematic || !cleared.Add(rb.GetInstanceID())) return;
                    rb.velocity = baseVel;
                    rb.angularVelocity = baseAngVel;
                }

                ZeroRb(ac.rb);
                ZeroRb(ac.CockpitRB());
                if (ac.partLookup != null)
                {
                    foreach (UnitPart up in ac.partLookup)
                        if (up != null) ZeroRb(up.rb);
                }
                foreach (Rigidbody rb in ac.GetComponentsInChildren<Rigidbody>(true))
                    ZeroRb(rb);
            }
            catch { }
        }

        public static void IgnoreInternalAircraftCollisions(GameObject rootObj, bool logSummary = false)
        {
            if (rootObj == null) return;
            var colSet = new HashSet<Collider>();
            var cols = new List<Collider>();
            void Collect(Collider c)
            {
                if (c != null && !(c is WheelCollider) && colSet.Add(c))
                    cols.Add(c);
            }

            foreach (Collider c in rootObj.GetComponentsInChildren<Collider>(true))
                Collect(c);

            // CRITICAL: SetComplexPhysics() un-parents all 33 child AeroParts (xform.SetParent(null)),
            // so rootObj.GetComponentsInChildren<Collider>() alone misses every detached-hierarchy AeroPart collider!
            Aircraft ac = rootObj.GetComponent<Aircraft>() ?? rootObj.GetComponentInParent<Aircraft>();
            int partLookupCount = 0;
            if (ac != null && ac.partLookup != null)
            {
                foreach (UnitPart up in ac.partLookup)
                {
                    if (up == null) continue;
                    partLookupCount++;
                    foreach (Collider c in up.GetComponentsInChildren<Collider>(true))
                        Collect(c);
                }
            }
            if (ac != null && ac.weaponManager != null && ac.weaponManager.hardpointSets != null)
            {
                foreach (HardpointSet hs in ac.weaponManager.hardpointSets)
                {
                    if (hs?.hardpoints == null) continue;
                    foreach (Hardpoint hp in hs.hardpoints)
                    {
                        if (hp == null) continue;
                        if (hp.transform != null)
                        {
                            foreach (Collider c in hp.transform.GetComponentsInChildren<Collider>(true))
                                Collect(c);
                        }
                        if (FiHpSpawnedPrefab?.GetValue(hp) is GameObject sp && sp != null)
                        {
                            foreach (Collider c in sp.GetComponentsInChildren<Collider>(true))
                                Collect(c);
                        }
                    }
                }
            }
            foreach (Gun g in rootObj.GetComponentsInChildren<Gun>(true))
                if (g != null) foreach (Collider c in g.GetComponentsInChildren<Collider>(true)) Collect(c);
            foreach (Turret tu in rootObj.GetComponentsInChildren<Turret>(true))
                if (tu != null) foreach (Collider c in tu.GetComponentsInChildren<Collider>(true)) Collect(c);

            int pairCount = 0;
            for (int i = 0; i < cols.Count; i++)
            {
                for (int j = i + 1; j < cols.Count; j++)
                {
                    Physics.IgnoreCollision(cols[i], cols[j], true);
                    pairCount++;
                }
            }
            if (logSummary)
                Log?.LogInfo($"[F15PI Colliders] Physics.IgnoreCollision applied across {cols.Count} internal colliders ({pairCount} pairs, partLookup={partLookupCount}).");
        }

        private static void ConfigureTwinEngines(GameObject prefab, Transform visModel)
        {
            Turbojet[] engines = prefab.GetComponentsInChildren<Turbojet>(true);
            Transform nozL = FindChildRecursive(visModel, "Nozzle_L");
            Transform nozR = FindChildRecursive(visModel, "Nozzle_R");

            // Measure every aft tail / elevator / rudder / stab AeroPart Z so exhaust/thrust transforms sit strictly behind them
            float minTailAeroZ = float.MaxValue;
            float maxTailAeroZ = float.MinValue;
            var tailDiagList = new List<string>();
            foreach (AeroPart ap in prefab.GetComponentsInChildren<AeroPart>(true))
            {
                if (ap == null) continue;
                string low = ap.name.ToLowerInvariant();
                float pz = prefab.transform.InverseTransformPoint(ap.transform.position).z;
                if (low.Contains("tail") || low.Contains("stab") || low.Contains("elev") || low.Contains("rudder") || pz < -3.5f)
                {
                    minTailAeroZ = Mathf.Min(minTailAeroZ, pz);
                    maxTailAeroZ = Mathf.Max(maxTailAeroZ, pz);
                    tailDiagList.Add($"{ap.name}(z={pz:F2},m={ap.mass:F1})");
                }
            }
            if (minTailAeroZ == float.MaxValue) { minTailAeroZ = -7.5f; maxTailAeroZ = -5.5f; }
            float minSafeExhaustZ = minTailAeroZ - 0.55f;

            if (engines.Length >= 2)
            {
                Array.Sort(engines, (a, b) =>
                    prefab.transform.InverseTransformPoint(a.transform.position).x.CompareTo(
                    prefab.transform.InverseTransformPoint(b.transform.position).x));

                engines[0].gameObject.name = "Engine_L";
                engines[1].gameObject.name = "Engine_R";

                SnapEngineNozzle(engines[0], prefab.transform, nozL, new Vector3(-0.663f, 2.411f, -7.85f), minSafeExhaustZ);
                SnapEngineNozzle(engines[1], prefab.transform, nozR, new Vector3(+0.663f, 2.411f, -7.85f), minSafeExhaustZ);
            }
            else if (engines.Length == 1)
            {
                Turbojet engL = engines[0];
                engL.gameObject.name = "Engine_L";
                GameObject engRGo = Instantiate(engL.gameObject, engL.transform.parent, false);
                engRGo.name = "Engine_R";
                Turbojet engR = engRGo.GetComponent<Turbojet>();
                SnapEngineNozzle(engL, prefab.transform, nozL, new Vector3(-0.663f, 2.411f, -7.85f), minSafeExhaustZ);
                SnapEngineNozzle(engR, prefab.transform, nozR, new Vector3(+0.663f, 2.411f, -7.85f), minSafeExhaustZ);
            }

            float nozLz = nozL != null ? prefab.transform.InverseTransformPoint(nozL.position).z : float.NaN;
            float nozRz = nozR != null ? prefab.transform.InverseTransformPoint(nozR.position).z : float.NaN;
            Log?.LogInfo(
                $"[F15PI TailDiag] Nozzle_L.z={nozLz:F3}m, Nozzle_R.z={nozRz:F3}m, safeExhaustZ={minSafeExhaustZ:F3}m | " +
                $"TailAeroRange=[{minTailAeroZ:F3}, {maxTailAeroZ:F3}]m: [{string.Join(", ", tailDiagList)}].");

            F15PITwinEngineSync sync = prefab.GetComponent<F15PITwinEngineSync>() ?? prefab.AddComponent<F15PITwinEngineSync>();
            sync.aircraft = prefab.GetComponent<Aircraft>();
            sync.BindAndVerify(logSnapshot: false);
        }

        private static bool TryComputeNozzleAssemblyBoundsInRootSpace(
            Transform assemblyRoot,
            Transform rootT,
            out Bounds fullBounds,
            out Bounds petalBounds)
        {
            fullBounds = new Bounds();
            petalBounds = new Bounds();
            if (assemblyRoot == null || rootT == null) return false;

            Bounds fb = new Bounds();
            Bounds pb = new Bounds();
            bool hasFull = false;
            bool hasPetals = false;

            void EncapsulatePoint(Vector3 rootLocalPt, bool isPetal)
            {
                if (!hasFull) { fb = new Bounds(rootLocalPt, Vector3.zero); hasFull = true; }
                else fb.Encapsulate(rootLocalPt);

                if (isPetal)
                {
                    if (!hasPetals) { pb = new Bounds(rootLocalPt, Vector3.zero); hasPetals = true; }
                    else pb.Encapsulate(rootLocalPt);
                }
            }

            foreach (MeshFilter mf in assemblyRoot.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf == null || mf.sharedMesh == null) continue;
                bool isPetal = mf.name.IndexOf("Petal", StringComparison.OrdinalIgnoreCase) >= 0;
                Vector3[] verts = mf.sharedMesh.vertices;
                if (verts == null || verts.Length == 0) continue;
                Transform mt = mf.transform;
                for (int i = 0; i < verts.Length; i++)
                    EncapsulatePoint(rootT.InverseTransformPoint(mt.TransformPoint(verts[i])), isPetal);
            }

            if (!hasFull)
            {
                foreach (Renderer r in assemblyRoot.GetComponentsInChildren<Renderer>(true))
                {
                    if (r == null) continue;
                    bool isPetal = r.name.IndexOf("Petal", StringComparison.OrdinalIgnoreCase) >= 0;
                    Bounds wb = r.bounds;
                    for (int ix = -1; ix <= 1; ix += 2)
                        for (int iy = -1; iy <= 1; iy += 2)
                            for (int iz = -1; iz <= 1; iz += 2)
                            {
                                Vector3 pt = wb.center + Vector3.Scale(wb.extents, new Vector3(ix, iy, iz));
                                EncapsulatePoint(rootT.InverseTransformPoint(pt), isPetal);
                            }
                }
            }

            if (!hasPetals && hasFull)
                pb = fb;
            fullBounds = fb;
            petalBounds = pb;
            return hasFull;
        }

        private static void SnapEngineNozzle(Turbojet tj, Transform rootT, Transform f15Nozzle, Vector3 fallbackLocalPos, float minSafeExhaustZ)
        {
            if (tj == null || rootT == null) return;
            // F110-GE-129 dry military thrust = 76.31 kN (afterburners add +54.69 kN -> 131.0 kN wet per engine)
            tj.maxThrust = DryThrustPerEngineN;

            try
            {
                Traverse tjTr = Traverse.Create(tj);
                tjTr.Field("maxSpeed").SetValue(618f); // CFT high-altitude Mach 2.0-2.1 (618 m/s) dash cap
                tjTr.Field("altitudeThrust").SetValue(new AnimationCurve(
                    new Keyframe(0f,     1.00f),
                    new Keyframe(3000f,  0.79f),
                    new Keyframe(6000f,  0.59f),
                    new Keyframe(10000f, 0.40f),
                    new Keyframe(14000f, 0.25f),
                    new Keyframe(18000f, 0.14f),
                    new Keyframe(22000f, 0.06f)));
                float minRpm = tjTr.Field("minRPM").GetValue<float>();
                float maxRpm = tjTr.Field("maxRPM").GetValue<float>();
                if (maxRpm <= minRpm || maxRpm <= 0f) { minRpm = 3000f; maxRpm = 10000f; }
                // FADEC digital rapid transient (~2.15 s idle-to-mil spool response)
                float f110SpoolRate = (maxRpm - minRpm) / 2.15f;
                tjTr.Field("spoolRate").SetValue(f110SpoolRate);
                tjTr.Field("startupRate").SetValue(Mathf.Max(tjTr.Field("startupRate").GetValue<float>(), minRpm * 0.75f));
                // Authentic F110-GE-129 fuel burn scaled to 10,570 kg (6,150 kg internal + 4,420 kg CFTs -> ~45 min MIL endurance)
                tjTr.Field("fuelConsumptionMin").SetValue(0.30f);
                tjTr.Field("fuelConsumptionMax").SetValue(1.95f);

                tjTr.Field("thrustVectoring").SetValue(Vector3.zero);
                tjTr.Field("thrustVectoringGain").SetValue(Vector3.zero);
                tjTr.Field("thrustVectoringMaxAirspeed").SetValue(0f);
                tjTr.Field("nozzleAngles").SetValue(Vector3.zero);
                if (tjTr.Field("vectoringTransforms").GetValue() is Transform[] vts)
                {
                    foreach (Transform vt in vts)
                        if (vt != null) { vt.localEulerAngles = Vector3.zero; vt.localRotation = Quaternion.identity; }
                }
                tjTr.Field("vectoringTransforms").SetValue(Array.Empty<Transform>());
            }
            catch { }

            string plumeSide = (f15Nozzle != null && f15Nozzle.name.EndsWith("_R", StringComparison.OrdinalIgnoreCase)) ||
                               tj.name.EndsWith("_R", StringComparison.OrdinalIgnoreCase) ? "R" : "L";

            Vector3 plumeLocalPos;
            Bounds fullBounds, petalBounds;
            if (TryComputeNozzleAssemblyBoundsInRootSpace(f15Nozzle, rootT, out fullBounds, out petalBounds))
            {
                // Anchor strictly on the concentric petal ring (center.x, center.y) flush at the trailing GE F110 ceramic exit rim (min.z + 0.04m)
                float exitZ = Mathf.Min(fullBounds.min.z, petalBounds.min.z);
                plumeLocalPos = new Vector3(petalBounds.center.x, petalBounds.center.y, exitZ + 0.04f);
            }
            else if (f15Nozzle != null)
            {
                plumeLocalPos = rootT.InverseTransformPoint(f15Nozzle.position);
                fullBounds = new Bounds(plumeLocalPos, Vector3.one);
                petalBounds = fullBounds;
            }
            else
            {
                plumeLocalPos = fallbackLocalPos;
                fullBounds = new Bounds(plumeLocalPos, Vector3.one);
                petalBounds = fullBounds;
            }

            Quaternion aftOrientation = Quaternion.LookRotation(-rootT.forward, rootT.up); // +Z of AB_Plume_* == -rootT.forward
            Vector3 plumeWorldPos = rootT.TransformPoint(plumeLocalPos);
            Vector3 exhaustWorld = rootT.TransformPoint(new Vector3(plumeLocalPos.x, plumeLocalPos.y, Mathf.Min(plumeLocalPos.z - 0.30f, minSafeExhaustZ)));

            Transform plumeParent = f15Nozzle != null ? f15Nozzle : rootT;
            string plumeAnchorName = $"AB_Plume_{plumeSide}";
            Transform oldRootAnchor = rootT.Find(plumeAnchorName);
            if (oldRootAnchor != null) DestroyImmediate(oldRootAnchor.gameObject);
            Transform oldNozAnchor = plumeParent.Find(plumeAnchorName);
            if (oldNozAnchor != null) DestroyImmediate(oldNozAnchor.gameObject);

            GameObject plumeAnchor = new GameObject(plumeAnchorName) { layer = rootT.gameObject.layer };
            plumeAnchor.transform.SetParent(plumeParent, false);
            plumeAnchor.transform.position = plumeWorldPos;
            plumeAnchor.transform.rotation = aftOrientation;
            Vector3 parentLossy = plumeParent.lossyScale;
            plumeAnchor.transform.localScale = new Vector3(
                Mathf.Abs(parentLossy.x) > 1e-4f ? 1f / parentLossy.x : 1f,
                Mathf.Abs(parentLossy.y) > 1e-4f ? 1f / parentLossy.y : 1f,
                Mathf.Abs(parentLossy.z) > 1e-4f ? 1f / parentLossy.z : 1f);

            // Load and instantiate the custom multi-layered supersonic GE F110 plume prefab (12.0m, 8 Mach shock diamonds, heat shimmer)
            GameObject plumePrefab = null;
            if (PeregrineBundle != null)
            {
                plumePrefab = PeregrineBundle.LoadAsset<GameObject>("Assets/Prefabs/F15PI_SupersonicPlume.prefab")
                              ?? PeregrineBundle.LoadAsset<GameObject>("F15PI_SupersonicPlume");
            }

            bool spawnedSupersonicPrefab = false;
            if (plumePrefab != null)
            {
                GameObject plumeInst = UnityEngine.Object.Instantiate(plumePrefab, plumeAnchor.transform, false);
                plumeInst.name = "F15PI_SupersonicPlume";
                plumeInst.transform.localPosition = Vector3.zero;
                plumeInst.transform.localRotation = Quaternion.identity;
                plumeInst.transform.localScale = Vector3.one;
                ConfigureSupersonicPlumeInstance(plumeInst, rootT.gameObject.layer);
                spawnedSupersonicPrefab = true;
            }
            else
            {
                Log?.LogWarning($"[F15PI NozzlePlumes] Missing F15PI_SupersonicPlume.prefab in PeregrineBundle for AB_Plume_{plumeSide}.");
            }

            // Warm orange exhaust glow point light anchored just behind the GE F110 ceramic exit rim
            GameObject lightGo = new GameObject($"F15PI_ABPointLight_{tj.name}") { layer = rootT.gameObject.layer };
            lightGo.transform.SetParent(plumeAnchor.transform, false);
            lightGo.transform.localPosition = new Vector3(0f, 0f, 0.55f);
            Light abLight = lightGo.AddComponent<Light>();
            abLight.type = LightType.Point;
            abLight.color = new Color(1.0f, 0.58f, 0.28f);
            abLight.range = 10.5f;
            abLight.intensity = 0f;
            abLight.shadows = LightShadows.None;
            abLight.enabled = false;

            if (FiTjNozzles?.GetValue(tj) is JetNozzle[] nozzles)
            {
                foreach (JetNozzle jn in nozzles)
                {
                    if (jn == null) continue;
                    try
                    {
                        Traverse jnTr = Traverse.Create(jn);
                        jnTr.Field("pitchThrust").SetValue(0f);
                        jnTr.Field("rollThrust").SetValue(0f);
                        // Mute donor orange/smoke particles so only our custom F110 supersonic plume + HeatShimmerPS render
                        if (jnTr.Field("glow").GetValue() is ParticleSystem glowPs && glowPs != null)
                        {
                            glowPs.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                            Renderer grPs = glowPs.GetComponent<Renderer>();
                            if (grPs != null) { grPs.enabled = false; grPs.forceRenderingOff = true; }
                        }
                        object heatObj = jnTr.Field("heatHaze").GetValue();
                        if (heatObj != null && Traverse.Create(heatObj).Field("system").GetValue() is ParticleSystem heatPs && heatPs != null)
                        {
                            heatPs.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                            Renderer hrPs = heatPs.GetComponent<Renderer>();
                            if (hrPs != null) { hrPs.enabled = false; hrPs.forceRenderingOff = true; }
                        }
                    }
                    catch { }
                    jn.transform.position = exhaustWorld;
                    jn.transform.rotation = rootT.rotation;

                    // Decouple thrustTransform from flameRenderer/nozzleGlowRenderer so aft plume wrapping NEVER flips thrust +Z backwards!
                    Transform prevTt = FiJnThrustT?.GetValue(jn) as Transform;
                    string thrustDirName = $"F15PI_ThrustDir_{jn.name}";
                    Transform cleanTt = rootT.Find(thrustDirName);
                    if (cleanTt == null)
                    {
                        GameObject tdGo = new GameObject(thrustDirName);
                        cleanTt = tdGo.transform;
                        cleanTt.SetParent(rootT, false);
                    }
                    cleanTt.position = exhaustWorld;
                    cleanTt.rotation = rootT.rotation;
                    cleanTt.localScale = Vector3.one;
                    FiJnThrustT?.SetValue(jn, cleanTt);
                    if (prevTt != null && prevTt != cleanTt && prevTt.parent == rootT && prevTt.name.StartsWith("F15PI_ThrustDir_", StringComparison.Ordinal))
                    {
                        prevTt.position = exhaustWorld;
                        prevTt.rotation = rootT.rotation;
                    }

                    // Bind tiny zero-triangle proxy renderers to JetNozzle.Afterburner so Nuclear Option keeps computing
                    // afterburnerAmount, fuel consumption, audio, and IR heat cleanly without overwriting PlumeScaleRoot!
                    if (FiJnAfterburners?.GetValue(jn) is Array abs)
                    {
                        float abThrustPerBurner = AfterburnerThrustPerEngineN / Mathf.Max(1, abs.Length);
                        int abIdx = 0;
                        foreach (object ab in abs)
                        {
                            if (ab == null) continue;
                            Traverse abT = Traverse.Create(ab);
                            abT.Field("thrust").SetValue(abThrustPerBurner);
                            abT.Field("fuelConsumption").SetValue(4.95f / Mathf.Max(1, abs.Length));
                            abT.Field("smoothing").SetValue(6.5f);
                            abT.Field("throttleStart").SetValue(0.85f);
                            abT.Field("throttleEnd").SetValue(1.00f);
                            abT.Field("flameBrightness").SetValue(1.0f);
                            abT.Field("nozzleGlowBrightness").SetValue(1.0f);
                            abT.Field("temperature").SetValue(1.0f);

                            if (abT.Field("flameRenderer").GetValue() is Renderer oldFr && oldFr != null)
                            {
                                oldFr.enabled = false;
                                oldFr.forceRenderingOff = true;
                                GameObject proxyF = new GameObject($"F15PI_ABProxyFlame_{tj.name}_{abIdx}") { layer = rootT.gameObject.layer };
                                proxyF.transform.SetParent(plumeAnchor.transform, false);
                                proxyF.AddComponent<MeshFilter>();
                                MeshRenderer prF = proxyF.AddComponent<MeshRenderer>();
                                prF.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                                prF.receiveShadows = false;
                                prF.forceRenderingOff = true;
                                prF.enabled = false;
                                abT.Field("flameRenderer").SetValue(prF);
                            }
                            if (abT.Field("nozzleGlowRenderer").GetValue() is Renderer oldGr && oldGr != null)
                            {
                                oldGr.enabled = false;
                                oldGr.forceRenderingOff = true;
                                GameObject proxyG = new GameObject($"F15PI_ABProxyGlow_{tj.name}_{abIdx}") { layer = rootT.gameObject.layer };
                                proxyG.transform.SetParent(plumeAnchor.transform, false);
                                proxyG.AddComponent<MeshFilter>();
                                MeshRenderer prG = proxyG.AddComponent<MeshRenderer>();
                                prG.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                                prG.receiveShadows = false;
                                prG.forceRenderingOff = true;
                                prG.enabled = false;
                                abT.Field("nozzleGlowRenderer").SetValue(prG);
                            }
                            abIdx++;
                        }
                    }

                    // Re-assert +Z forward thrust orientation after plume setup
                    cleanTt.position = exhaustWorld;
                    cleanTt.rotation = rootT.rotation;
                    FiJnThrustT?.SetValue(jn, cleanTt);
                }
            }

            Log?.LogInfo(
                $"[F15PI NozzlePlumes] {plumeAnchorName} parent={plumeParent.name} local={plumeAnchor.transform.localPosition:F3} | " +
                $"Nozzle_{plumeSide} petalBounds center={petalBounds.center:F3}, min={petalBounds.min:F3}, max={petalBounds.max:F3}, fullMinZ={fullBounds.min.z:F3}m | " +
                $"aftDot={Vector3.Dot(plumeAnchor.transform.forward, -rootT.forward):F2}, supersonicPrefab={spawnedSupersonicPrefab}.");
        }

        private static bool IsCustomSupersonicPlumeTransform(Transform t)
        {
            while (t != null)
            {
                string n = t.name;
                if (n.StartsWith("AB_Plume_", StringComparison.Ordinal) ||
                    n.StartsWith("F15PI_AB", StringComparison.Ordinal) ||
                    n.StartsWith("F15PI_SupersonicPlume", StringComparison.Ordinal))
                    return true;
                t = t.parent;
            }
            return false;
        }

        private static void ConfigureSupersonicPlumeInstance(GameObject plumeInst, int layer)
        {
            if (plumeInst == null) return;
            Shader urpParticleUnlit = Shader.Find("Universal Render Pipeline/Particles/Unlit")
                                      ?? Shader.Find("Particles/Standard Unlit")
                                      ?? Shader.Find("Legacy Shaders/Particles/Additive");

            foreach (Transform t in plumeInst.GetComponentsInChildren<Transform>(true))
            {
                if (t != null) t.gameObject.layer = layer;
            }

            Transform scaleRoot = plumeInst.transform.Find("PlumeScaleRoot");
            if (scaleRoot != null)
                scaleRoot.localScale = new Vector3(0.001f, 0.001f, 0.001f);

            Transform throatGlow = plumeInst.transform.Find("ThroatGlow");
            if (throatGlow != null)
                throatGlow.localScale = new Vector3(0.001f, 0.001f, 0.001f);

            foreach (ParticleSystem ps in plumeInst.GetComponentsInChildren<ParticleSystem>(true))
            {
                if (ps == null) continue;
                ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            }

            foreach (Renderer r in plumeInst.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null) continue;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                r.receiveShadows = false;
                r.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
                r.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;

                int queueOffset = 0;
                string rn = r.gameObject.name;
                if (rn.Contains("OuterSheath")) queueOffset = 5;
                else if (rn.Contains("VolumetricFins")) queueOffset = 10;
                else if (rn.Contains("InnerCore")) queueOffset = 15;
                else if (rn.Contains("MachDiamonds")) queueOffset = 20;
                else if (rn.Contains("HeatShimmer")) queueOffset = 25;

                Material[] srcMats = r.sharedMaterials;
                if (srcMats != null && srcMats.Length > 0 && urpParticleUnlit != null)
                {
                    Material[] dstMats = new Material[srcMats.Length];
                    for (int i = 0; i < srcMats.Length; i++)
                    {
                        Material src = srcMats[i];
                        if (src == null) continue;
                        Texture tex = (src.HasProperty("_MainTex") ? src.GetTexture("_MainTex") : null)
                                      ?? (src.HasProperty("_BaseMap") ? src.GetTexture("_BaseMap") : null);
                        Color col = src.HasProperty("_BaseColor") ? src.GetColor("_BaseColor")
                                    : (src.HasProperty("_Color") ? src.GetColor("_Color") : Color.white);

                        Material mat = new Material(urpParticleUnlit) { name = src.name + "_URP" };
                        if (tex != null)
                        {
                            if (mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", tex);
                            if (mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", tex);
                        }
                        if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", col);
                        if (mat.HasProperty("_Color")) mat.SetColor("_Color", col);
                        if (mat.HasProperty("_ColorMode")) mat.SetFloat("_ColorMode", 0f);
                        if (mat.HasProperty("_Surface")) mat.SetFloat("_Surface", 1f);
                        if (mat.HasProperty("_Blend")) mat.SetFloat("_Blend", 2f);
                        if (mat.HasProperty("_SrcBlend")) mat.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
                        if (mat.HasProperty("_DstBlend")) mat.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.One);
                        if (mat.HasProperty("_SrcBlendAlpha")) mat.SetFloat("_SrcBlendAlpha", (float)UnityEngine.Rendering.BlendMode.One);
                        if (mat.HasProperty("_DstBlendAlpha")) mat.SetFloat("_DstBlendAlpha", (float)UnityEngine.Rendering.BlendMode.One);
                        if (mat.HasProperty("_ZWrite")) mat.SetFloat("_ZWrite", 0f);
                        if (mat.HasProperty("_Cull")) mat.SetFloat("_Cull", (float)UnityEngine.Rendering.CullMode.Off);
                        if (mat.HasProperty("_AlphaClip")) mat.SetFloat("_AlphaClip", 0f);
                        if (mat.HasProperty("_SoftParticlesEnabled")) mat.SetFloat("_SoftParticlesEnabled", 0f);
                        if (mat.HasProperty("_CameraFadingEnabled")) mat.SetFloat("_CameraFadingEnabled", 0f);
                        mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                        mat.EnableKeyword("_BLENDMODE_ADD");
                        mat.DisableKeyword("_ALPHATEST_ON");
                        mat.DisableKeyword("_ALPHABLEND_ON");
                        mat.DisableKeyword("_ALPHAPREMULTIPLY_ON");
                        mat.SetOverrideTag("RenderType", "Transparent");
                        mat.SetOverrideTag("Queue", "Transparent");
                        mat.renderQueue = 3100 + queueOffset;
                        dstMats[i] = mat;
                    }
                    r.sharedMaterials = dstMats;
                }

                r.enabled = false;
                r.forceRenderingOff = false;
            }
        }

        private static void FindFighter1CircularAfterburnerAssets(out Mesh circFlameMesh, out Material[] circFlameMats, out Mesh circNozzleMesh, out Material[] circNozzleMats)
        {
            circFlameMesh = null;
            circFlameMats = null;
            circNozzleMesh = null;
            circNozzleMats = null;
            try
            {
                if (Encyclopedia.i != null && Encyclopedia.i.aircraft != null)
                {
                    foreach (AircraftDefinition def in Encyclopedia.i.aircraft)
                    {
                        if (def == null || def.unitPrefab == null) continue;
                        if (string.Equals(def.jsonKey, "Fighter1", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(def.jsonKey, "SmallFighter1", StringComparison.OrdinalIgnoreCase) ||
                            (def.unitName != null && def.unitName.IndexOf("Revoker", StringComparison.OrdinalIgnoreCase) >= 0))
                        {
                            foreach (MeshFilter mf in def.unitPrefab.GetComponentsInChildren<MeshFilter>(true))
                            {
                                if (mf == null || mf.sharedMesh == null) continue;
                                string mn = mf.sharedMesh.name ?? "";
                                if (circFlameMesh == null && mn.Equals("fighter1_afterburner_flame", StringComparison.OrdinalIgnoreCase))
                                {
                                    circFlameMesh = mf.sharedMesh;
                                    MeshRenderer mr = mf.GetComponent<MeshRenderer>();
                                    if (mr != null && mr.sharedMaterials != null && mr.sharedMaterials.Length > 0)
                                        circFlameMats = mr.sharedMaterials;
                                }
                                else if (circNozzleMesh == null && mn.Equals("fighter1_afterburner_nozzle", StringComparison.OrdinalIgnoreCase))
                                {
                                    circNozzleMesh = mf.sharedMesh;
                                    MeshRenderer mr = mf.GetComponent<MeshRenderer>();
                                    if (mr != null && mr.sharedMaterials != null && mr.sharedMaterials.Length > 0)
                                        circNozzleMats = mr.sharedMaterials;
                                }
                            }
                        }
                        if (circFlameMesh != null && circNozzleMesh != null) break;
                    }
                }
                if (circFlameMesh == null || circNozzleMesh == null)
                {
                    foreach (Mesh m in Resources.FindObjectsOfTypeAll<Mesh>())
                    {
                        if (m == null) continue;
                        if (circFlameMesh == null && string.Equals(m.name, "fighter1_afterburner_flame", StringComparison.OrdinalIgnoreCase))
                            circFlameMesh = m;
                        else if (circNozzleMesh == null && string.Equals(m.name, "fighter1_afterburner_nozzle", StringComparison.OrdinalIgnoreCase))
                            circNozzleMesh = m;
                    }
                }
                if (circFlameMats == null || circNozzleMats == null)
                {
                    foreach (Material mat in Resources.FindObjectsOfTypeAll<Material>())
                    {
                        if (mat == null) continue;
                        if (circFlameMats == null && string.Equals(mat.name, "Afterburner", StringComparison.OrdinalIgnoreCase))
                            circFlameMats = new[] { mat };
                        else if (circNozzleMats == null && string.Equals(mat.name, "Fighter1_nozzle_glow", StringComparison.OrdinalIgnoreCase))
                            circNozzleMats = new[] { mat };
                    }
                }
            }
            catch (Exception ex)
            {
                Log?.LogWarning($"[F15PI AB] FindFighter1CircularAfterburnerAssets warning: {ex.Message}");
            }
        }

        private static Mesh MakeCircularAfterburnerMesh(float baseRadius, bool isNozzleGlow, string meshName)
        {
            Mesh mesh = new Mesh { name = meshName };
            const int seg = 32;
            var verts = new List<Vector3>();
            var norms = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();
            int rings = isNozzleGlow ? 8 : 12;
            for (int i = 0; i <= rings; i++)
            {
                float t = (float)i / rings;
                float z = isNozzleGlow ? Mathf.Lerp(-0.06f, -0.66f, t) : Mathf.Lerp(0f, -3.4f, t);
                float r = isNozzleGlow ? baseRadius : baseRadius * Mathf.Lerp(1.0f, 0.14f, t * t);
                for (int j = 0; j <= seg; j++)
                {
                    float ang = (float)j / seg * Mathf.PI * 2f;
                    float ca = Mathf.Cos(ang), sa = Mathf.Sin(ang);
                    verts.Add(new Vector3(ca * r, sa * r, z));
                    norms.Add(isNozzleGlow ? new Vector3(-ca, -sa, -0.15f).normalized : new Vector3(ca, sa, -0.25f).normalized);
                    uvs.Add(isNozzleGlow
                        ? new Vector2(0.5f + ca * Mathf.Lerp(0.15f, 0.43f, t), 0.5f + sa * Mathf.Lerp(0.15f, 0.43f, t))
                        : new Vector2((float)j / seg, 1f - t));
                }
            }
            int stride = seg + 1;
            for (int i = 0; i < rings; i++)
            {
                for (int j = 0; j < seg; j++)
                {
                    int a = i * stride + j;
                    int b = a + 1;
                    int c = (i + 1) * stride + j;
                    int d = c + 1;
                    tris.Add(a); tris.Add(c); tris.Add(b);
                    tris.Add(b); tris.Add(c); tris.Add(d);
                }
            }
            mesh.SetVertices(verts);
            mesh.SetNormals(norms);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        private static float _lastWingAcZ = 0.23f;

        private static bool IsRearLightPartName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            string low = name.ToLowerInvariant();
            return low.Contains("engine") || low.Contains("nozzle") || low.Contains("exhaust") ||
                   low.Contains("tail") || low.Contains("rudder") || low.Contains("elevator") ||
                   low.Contains("stab") || low.Contains("elevon") || low.Contains("brake") ||
                   low.Contains("burner");
        }

        private static bool IsMidWingPartName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            string low = name.ToLowerInvariant();
            return low.Contains("wing") || low.Contains("aileron") || low.Contains("flap") || low.Contains("slat");
        }

        private static void ConfigureRealPeregrineMassAndBalance(GameObject prefab, Aircraft aircraft, AircraftDefinition pDef)
        {
            if (prefab == null || FiPartMass == null) return;
            UnitPart[] parts = prefab.GetComponentsInChildren<UnitPart>(true);
            if (parts.Length == 0) return;

            ResolveLandingGearZ(prefab.transform, out float mainZ, out float noseZ);
            float wheelbase = Mathf.Max(1f, noseZ - mainZ);
            float targetComZ = mainZ + wheelbase * 0.22f;

            FieldInfo fiBaseMass = typeof(UnitPart).GetField("baseMass", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            FieldInfo fiFtCap = typeof(FuelTank).GetField("fuelCapacity", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            FieldInfo fiFtPart = typeof(FuelTank).GetField("part", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

            var fwdParts = new List<UnitPart>();
            var midParts = new List<UnitPart>();
            var rearParts = new List<UnitPart>();

            foreach (UnitPart p in parts)
            {
                if (p == null) continue;
                float pz = prefab.transform.InverseTransformPoint(p.transform.position).z;
                bool isRoot = p.gameObject == prefab;
                if (!isRoot && (IsRearLightPartName(p.name) || pz < -2.35f))
                {
                    rearParts.Add(p);
                }
                else if (isRoot || IsMidWingPartName(p.name) == false && (pz > 0.05f || p.name.IndexOf("cockpit", StringComparison.OrdinalIgnoreCase) >= 0 || p.name.IndexOf("nose", StringComparison.OrdinalIgnoreCase) >= 0 || p.name.IndexOf("intake", StringComparison.OrdinalIgnoreCase) >= 0 || p.name.IndexOf("canard", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    fwdParts.Add(p);
                }
                else if (IsMidWingPartName(p.name) || pz <= 0.05f)
                {
                    midParts.Add(p);
                }
                else
                {
                    fwdParts.Add(p);
                }
            }

            if (fwdParts.Count == 0 && parts.Length > 0) fwdParts.Add(parts[0]);
            if (midParts.Count == 0 && fwdParts.Count > 1)
            {
                midParts.Add(fwdParts[fwdParts.Count - 1]);
                fwdParts.RemoveAt(fwdParts.Count - 1);
            }

            // 1. Rear engine / nozzle / tail / elevon parts kept light yet heavy enough for stable PhysX joints (32 - 45 kg)
            float rearSum = 0f;
            foreach (UnitPart p in rearParts)
            {
                string low = p.name.ToLowerInvariant();
                float m = (low.Contains("engine") || low.Contains("nozzle")) ? 45f :
                          (low.Contains("tail") || low.Contains("stab") || low.Contains("rudder") || low.Contains("elevator")) ? 34f : 28f;
                p.mass = m;
                FiPartMass.SetValue(p, m);
                if (fiBaseMass != null) fiBaseMass.SetValue(p, m);
                if (p.rb != null) p.rb.mass = m;
                rearSum += m;
            }

            // 2. Allocate ~60% of 14,300 kg to forward fuselage/cockpit parts, remainder minus rearSum to mid-wing/mid-fuselage parts
            float remaining = Mathf.Max(1000f, EmptyMassKg - rearSum);
            float fwdTarget = EmptyMassKg * 0.60f;
            if (fwdTarget > remaining - 100f) fwdTarget = remaining * 0.60f;
            float midTarget = Mathf.Max(0f, remaining - fwdTarget);

            void AssignGroupTarget(List<UnitPart> group, float targetTotal)
            {
                if (group.Count == 0 || targetTotal <= 0f) return;
                float raw = 0f;
                foreach (UnitPart p in group) raw += Mathf.Max(20f, p.mass);
                foreach (UnitPart p in group)
                {
                    float w = raw > 0f ? Mathf.Max(20f, p.mass) / raw : (1f / group.Count);
                    float m = targetTotal * w;
                    p.mass = m;
                    FiPartMass.SetValue(p, m);
                    if (fiBaseMass != null) fiBaseMass.SetValue(p, m);
                    if (p.rb != null) p.rb.mass = m;
                }
            }

            AssignGroupTarget(fwdParts, fwdTarget);
            AssignGroupTarget(midParts, midTarget);

            foreach (UnitPart p in parts)
            {
                if (p == null) continue;
                foreach (Joint j in p.GetComponents<Joint>())
                {
                    if (j != null && !float.IsInfinity(j.breakForce))
                    {
                        j.breakForce *= 6f;
                        j.breakTorque *= 6f;
                    }
                }
            }

            // 3. Scale internal FuelTank capacities to exact 6,150 kg F-15EX internal + CFT fuel and keep fuel centered forward near CG
            FuelTank[] tanks = prefab.GetComponentsInChildren<FuelTank>(true);
            UnitPart fwdFuelHost = fwdParts
                .Where(u => u != null)
                .OrderBy(u => Mathf.Abs(prefab.transform.InverseTransformPoint(u.transform.position).z - (targetComZ + 0.10f)))
                .FirstOrDefault() ?? fwdParts[0];

            float rawFuelCap = 0f;
            foreach (FuelTank ft in tanks)
            {
                if (ft == null) continue;
                rawFuelCap += Mathf.Max(0f, fiFtCap != null ? (float)fiFtCap.GetValue(ft) : ft.FuelCapacity);
            }
            float fuelScale = rawFuelCap > 10f ? (TargetFuelKg / rawFuelCap) : 1f;

            float totalFuelCap = 0f;
            int movedTanks = 0;
            float weightedFuelZ = 0f;
            foreach (FuelTank ft in tanks)
            {
                if (ft == null) continue;
                float origCap = fiFtCap != null ? (float)fiFtCap.GetValue(ft) : ft.FuelCapacity;
                float cap = origCap * fuelScale;
                if (fiFtCap != null) fiFtCap.SetValue(ft, cap);
                UnitPart curPart = (fiFtPart?.GetValue(ft) as UnitPart) ?? ft.GetComponent<UnitPart>();
                float curZ = curPart != null ? prefab.transform.InverseTransformPoint(curPart.transform.position).z : prefab.transform.InverseTransformPoint(ft.transform.position).z;
                if (fiFtPart != null && fwdFuelHost != null && (curZ < targetComZ - 0.30f || IsMidWingPartName(curPart?.name) || IsRearLightPartName(curPart?.name)))
                {
                    fiFtPart.SetValue(ft, fwdFuelHost);
                    curPart = fwdFuelHost;
                    curZ = prefab.transform.InverseTransformPoint(curPart.transform.position).z;
                    movedTanks++;
                }
                totalFuelCap += cap;
                weightedFuelZ += curZ * cap;
            }
            float avgFuelZ = totalFuelCap > 0f ? weightedFuelZ / totalFuelCap : targetComZ;

            Log?.LogInfo(
                $"[F15PI Mass] Empty={EmptyMassKg:F0}kg (clean={EmptyMassCleanKg:F0}kg + CFTs={CftStructureMassKg:F0}kg) across {parts.Length} UnitParts: Fwd={fwdTarget:F0}kg ({fwdTarget / EmptyMassKg * 100f:F1}%, n={fwdParts.Count}), " +
                $"MidWing={midTarget:F0}kg ({midTarget / EmptyMassKg * 100f:F1}%, n={midParts.Count}), Rear={rearSum:F1}kg ({rearSum / EmptyMassKg * 100f:F2}%, n={rearParts.Count}); " +
                $"FuelTanks={tanks.Length} (cap={rawFuelCap:F0}->{totalFuelCap:F0}kg: {InternalFuelKg:F0}kg internal + {CftFuelKg:F0}kg CFTs, movedFwd={movedTanks}, avgFuelZ={avgFuelZ:F3}m, host='{fwdFuelHost?.name}').");

            try { aircraft?.RecalcFuelCapacity(); } catch { }
        }

        private static readonly FieldInfo FiApWingEff = typeof(AeroPart).GetField("wingEffectiveness", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiApWingArea = typeof(AeroPart).GetField("wingArea", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiApCenterOfLift = typeof(AeroPart).GetField("centerOfLift", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiApLiftNormal = typeof(AeroPart).GetField("liftNormal", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        private static void ResolveLandingGearZ(Transform rootT, out float mainZ, out float noseZ)
        {
            mainZ = -0.687f;
            noseZ = 4.715f;
            if (rootT == null) return;

            Transform cpNose = rootT.Find("CastPoint_F15PI_Nose");
            Transform cpMainL = rootT.Find("CastPoint_F15PI_MainL");
            Transform cpMainR = rootT.Find("CastPoint_F15PI_MainR");

            if (cpNose != null)
                noseZ = rootT.InverseTransformPoint(cpNose.position).z;
            if (cpMainL != null && cpMainR != null)
                mainZ = 0.5f * (rootT.InverseTransformPoint(cpMainL.position).z + rootT.InverseTransformPoint(cpMainR.position).z);
            else if (cpMainL != null)
                mainZ = rootT.InverseTransformPoint(cpMainL.position).z;

            if (cpNose == null || (cpMainL == null && cpMainR == null))
            {
                float nSum = 0f, mSum = 0f; int nCnt = 0, mCnt = 0;
                foreach (LandingGear lg in rootT.GetComponentsInChildren<LandingGear>(true))
                {
                    if (lg == null) continue;
                    Transform ct = (FiLgCastPoint?.GetValue(lg) as Transform) ?? lg.transform;
                    float pz = rootT.InverseTransformPoint(ct.position).z;
                    if (pz > 0.5f || lg.name.IndexOf("nose", StringComparison.OrdinalIgnoreCase) >= 0) { nSum += pz; nCnt++; }
                    else { mSum += pz; mCnt++; }
                }
                if (nCnt > 0 && cpNose == null) noseZ = nSum / nCnt;
                if (mCnt > 0 && cpMainL == null && cpMainR == null) mainZ = mSum / mCnt;
            }
        }

        private static void ConfigureF15ExAirfoils(AircraftParameters parms)
        {
            if (parms == null) return;
            try
            {
                Airfoil[] src = parms.airfoils ?? Array.Empty<Airfoil>();
                // AeroJob_Math: alpha = Atan2(v.y, v.z) < 0 at nose-up; -normalized * liftCoef gives +Y lift
                bool negativeAlphaIsPositiveLift = true;
                foreach (Airfoil a in src)
                {
                    if (a?.liftCoef != null && Mathf.Abs(a.liftCoef.Evaluate(-0.15f)) > 0.05f)
                    {
                        negativeAlphaIsPositiveLift = a.liftCoef.Evaluate(-0.15f) < 0f;
                        break;
                    }
                }

                // Helper builds an AnimationCurve from positive-AoA (+deg -> CL, CD) pairs mapped into AeroJob_Math radians [-pi, +pi]
                AnimationCurve BuildLiftCurve((float deg, float cl)[] pts, float negScale)
                {
                    var keys = new List<Keyframe>();
                    // Sort ascending in AeroJob alpha radians (note: when negativeAlphaIsPositiveLift, +deg corresponds to alpha < 0)
                    var raw = new List<(float rad, float val)>();
                    if (negativeAlphaIsPositiveLift)
                    {
                        for (int i = pts.Length - 1; i >= 1; i--)
                            raw.Add((+pts[i].deg * Mathf.Deg2Rad, +pts[i].cl * negScale));
                        for (int i = 0; i < pts.Length; i++)
                            raw.Add((-pts[i].deg * Mathf.Deg2Rad, -pts[i].cl));
                    }
                    else
                    {
                        for (int i = pts.Length - 1; i >= 1; i--)
                            raw.Add((-pts[i].deg * Mathf.Deg2Rad, -pts[i].cl * negScale));
                        for (int i = 0; i < pts.Length; i++)
                            raw.Add((+pts[i].deg * Mathf.Deg2Rad, +pts[i].cl));
                    }
                    foreach (var kv in raw.OrderBy(k => k.rad))
                        keys.Add(new Keyframe(kv.rad, kv.val));
                    var curve = new AnimationCurve(keys.ToArray());
                    for (int k = 0; k < curve.length; k++)
                        curve.SmoothTangents(k, 0.35f);
                    return curve;
                }

                AnimationCurve BuildDragCurve((float deg, float cd)[] pts)
                {
                    var raw = new List<(float rad, float val)>();
                    for (int i = pts.Length - 1; i >= 1; i--)
                        raw.Add((-pts[i].deg * Mathf.Deg2Rad, pts[i].cd));
                    for (int i = 0; i < pts.Length; i++)
                        raw.Add((+pts[i].deg * Mathf.Deg2Rad, pts[i].cd));
                    var keys = raw.OrderBy(k => k.rad).Select(k => new Keyframe(k.rad, k.val)).ToArray();
                    var curve = new AnimationCurve(keys);
                    for (int k = 0; k < curve.length; k++)
                        curve.SmoothTangents(k, 0.35f);
                    return curve;
                }

                // 1. NACA 64A006.6 / 64A203 Wing Airfoil: scaled for wingEffectiveness = 1.0 (avoids AeroJob_Math negative bodyPenalty), vortex-strake lift up to 28-30 deg AoA without snap-stall
                var wingLiftPts = new (float deg, float cl)[]
                {
                    (0f,   0.11f),
                    (4f,   0.56f),
                    (8f,   0.98f),
                    (12f,  1.34f),
                    (16f,  1.58f),
                    (22f,  1.74f),
                    (28f,  1.82f),
                    (30f,  1.79f),
                    (35f,  1.62f),
                    (45f,  1.32f),
                    (65f,  0.78f),
                    (90f,  0.00f),
                    (135f, -0.78f),
                    (180f, 0.00f),
                };
                var wingDragPts = new (float deg, float cd)[]
                {
                    (0f,   0.0135f),
                    (4f,   0.0205f),
                    (8f,   0.0390f),
                    (12f,  0.0730f),
                    (16f,  0.1220f),
                    (22f,  0.2050f),
                    (28f,  0.3050f),
                    (35f,  0.4700f),
                    (50f,  0.8300f),
                    (90f,  1.2600f),
                    (180f, 0.0650f),
                };

                // 2. Lifting-Body Fuselage/Intake Airfoil (wide twin-engine belly + CFTs + intake ramps)
                var bodyLiftPts = new (float deg, float cl)[]
                {
                    (0f,   0.04f),
                    (6f,   0.18f),
                    (12f,  0.35f),
                    (20f,  0.52f),
                    (28f,  0.65f),
                    (34f,  0.62f),
                    (45f,  0.50f),
                    (65f,  0.29f),
                    (90f,  0.00f),
                    (180f, 0.00f),
                };
                var bodyDragPts = new (float deg, float cd)[]
                {
                    (0f,   0.0110f),
                    (6f,   0.0175f),
                    (12f,  0.0365f),
                    (20f,  0.0820f),
                    (30f,  0.1780f),
                    (45f,  0.3950f),
                    (90f,  0.9600f),
                    (180f, 0.0600f),
                };

                var cloned = new Airfoil[src.Length + 1];
                for (int i = 0; i < src.Length; i++)
                {
                    cloned[i] = new Airfoil
                    {
                        name = $"F15EX_NACA64A_{i}",
                        liftCoef = BuildLiftCurve(wingLiftPts, 0.78f), // negative AoA slightly softer so -3G limit feels organic
                        dragCoef = BuildDragCurve(wingDragPts),
                    };
                }
                FuselageBodyLiftAirfoilIndex = cloned.Length - 1;
                cloned[FuselageBodyLiftAirfoilIndex] = new Airfoil
                {
                    name = "F15EX_LiftingBody",
                    liftCoef = BuildLiftCurve(bodyLiftPts, 0.85f),
                    dragCoef = BuildDragCurve(bodyDragPts),
                };
                parms.airfoils = cloned;
                Log?.LogInfo($"[F15PI Airfoil] Configured {cloned.Length} cloned airfoils (NACA 64A006.6/203 + index {FuselageBodyLiftAirfoilIndex} LiftingBody, negAlphaPosLift={negativeAlphaIsPositiveLift}).");
            }
            catch (Exception ex)
            {
                Log?.LogWarning($"[F15PI Airfoil] ConfigureF15ExAirfoils warning: {ex.Message}");
            }
        }

        public static void ApplyPeregrineFlightControlProfile(ControlsFilter cf, AircraftParameters parms, bool aiControlled)
        {
            if (cf == null) return;
            try
            {
                Traverse tr = Traverse.Create(cf);
                if (parms != null)
                {
                    tr.Field("aircraftParameters").SetValue(parms);
                    tr.Field("landingSpeed").SetValue(parms.landingSpeed);
                }
                else
                {
                    tr.Field("landingSpeed").SetValue(76f);
                }
                tr.Field("flightAssistName").SetValue("F-15EX DFBW (Digital CAS)");
                cf.ReverseThrust = false;

                object fbw = tr.Field("flyByWire").GetValue();
                if (fbw != null)
                {
                    Traverse ft = Traverse.Create(fbw);
                    ft.Field("Enabled").SetValue(true);
                    ft.Field("opacity").SetValue(1f);
                    ft.Field("postStallManeuverSpeed").SetValue(aiControlled ? 0f : 98f);
                    ft.Field("yawTightness").SetValue(1.1f);
                    ft.Field("yawWeathervaning").SetValue(0f);
                    ft.Field("inputSmoothing").SetValue(Vector3.zero);
                    ft.Field("gLimitPositive").SetValue(9.0f);
                    ft.Field("cornerSpeed").SetValue(aiControlled ? 138f : 136f);
                    ft.Field("alphaLimiter").SetValue(aiControlled ? 26f : 29f);
                    ft.Field("alphaLimiterStrength").SetValue(aiControlled ? 0.06f : 0.045f);
                    ft.Field("maxPitchAngularVel").SetValue(aiControlled ? 1.38f : 1.78f);
                    ft.Field("takeoffSpeed").SetValue(70f);
                    ft.Field("maxRollAngularVel").SetValue(4.25f); // 4.25 rad/s = 243.5 deg/s (real F-15EX 230-250 deg/s DFBW roll rate)
                    ft.Field("maxRollSpeed").SetValue(4.25f);
                    ft.Field("rollTightness").SetValue(aiControlled ? 0.55f : 0.72f); // active aileron/flaperon + diff-stab overcomes CFT roll inertia
                    ft.Field("rollTrimRate").SetValue(0.35f);
                    ft.Field("rollTrimLimit").SetValue(0.12f);
                    ft.Field("pFactorFast").SetValue(aiControlled ? 7.2f : 9.2f);
                    ft.Field("dFactorFast").SetValue(aiControlled ? 1.60f : 1.55f);
                    ft.Field("iFactor").SetValue(aiControlled ? 0.012f : 0.028f); // continuous DFBW pitch auto-trim across fuel burn & Mach transitions
                }
                object gLim = tr.Field("gLimiter")?.GetValue();
                if (gLim != null)
                    Traverse.Create(gLim).Field("gLimit").SetValue(9.0f);
            }
            catch { }
        }

        private static void ConfigureAeroAndLift(GameObject prefab, Aircraft aircraft, AircraftDefinition pDef)
        {
            if (prefab == null) return;
            try
            {
                // 1. Disable & remove donor KR-67 RelaxedStabilityController (matches F-4E: removes canard SAS interference)
                if (aircraft != null)
                {
                    try
                    {
                        Traverse acTr = Traverse.Create(aircraft);
                        RelaxedStabilityController rsc = acTr.Field("relaxedStabilityController").GetValue<RelaxedStabilityController>();
                        if (rsc != null)
                        {
                            Traverse.Create(rsc).Field("effectiveness").SetValue(0f);
                            Traverse.Create(rsc).Field("canardRange").SetValue(45f);
                            acTr.Field("relaxedStabilityController").SetValue(null);
                            DestroyImmediate(rsc);
                        }
                    }
                    catch { }
                }

                // 2. Tune AeroParts to authentic F-15EX (~56.5 m^2 wing, 13.05 m span, lifting-body fuselage/CFTs, clean wave-ready drag)
                FieldInfo fiApAirfoil = typeof(AeroPart).GetField("airfoil", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                AeroPart[] aeroParts = prefab.GetComponentsInChildren<AeroPart>(true);
                float detectedRawWingSum = 0f;
                foreach (AeroPart ap in aeroParts)
                {
                    if (ap != null && ap.name.IndexOf("wing", StringComparison.OrdinalIgnoreCase) >= 0)
                        detectedRawWingSum += Mathf.Max(0f, ap.GetWingArea());
                }
                float f15WingScale = detectedRawWingSum > 10f ? (56.5f / detectedRawWingSum) : 1.0f;

                float rawTotalArea = 0f, newTotalArea = 0f, rawWingArea = 0f, newWingArea = 0f;
                int mainWingCount = 0, bodyLiftCount = 0;
                var mainWingParts = new List<(AeroPart ap, float scaledArea, float curAcZ)>();

                foreach (AeroPart ap in aeroParts)
                {
                    if (ap == null) continue;
                    if (!ap.gameObject.activeSelf) ap.gameObject.SetActive(true);

                    float origArea = Mathf.Max(0f, ap.GetWingArea());
                    rawTotalArea += origArea;

                    string lowAp = ap.name.ToLowerInvariant();
                    if (lowAp.Contains("canard"))
                    {
                        ap.SetWingArea(0.01f);
                        FiApWingArea?.SetValue(ap, 0.01f);
                        FiApWingEff?.SetValue(ap, 0.01f);
                        ap.dragArea = 0.05f;
                    }
                    else if (lowAp.Contains("wing"))
                    {
                        if (origArea > 0.1f)
                        {
                            float scaledArea = origArea * f15WingScale;
                            ap.SetWingArea(scaledArea);
                            FiApWingArea?.SetValue(ap, scaledArea);
                            FiApWingEff?.SetValue(ap, 1.00f); // exact 1.0 avoids negative (1 - wingEffectiveness) penalty in AeroJob_Math
                            rawWingArea += origArea;
                            newWingArea += scaledArea;
                            mainWingCount++;

                            Transform liftT = ap.LiftNormal != null ? ap.LiftNormal : ap.transform;
                            Vector3 curCol = (Vector3)(FiApCenterOfLift?.GetValue(ap) ?? Vector3.zero);
                            float curAcZ = prefab.transform.InverseTransformPoint(ap.transform.position + liftT.rotation * curCol).z;
                            mainWingParts.Add((ap, scaledArea, curAcZ));
                        }
                        ap.dragArea *= 0.92f;
                    }
                    else if (lowAp.Contains("elev") || lowAp.Contains("stab"))
                    {
                        if (origArea > 0.05f)
                        {
                            float scaledTail = origArea * 1.45f;
                            ap.SetWingArea(scaledTail);
                            FiApWingArea?.SetValue(ap, scaledTail);
                            FiApWingEff?.SetValue(ap, 1.00f);
                        }
                        ap.dragArea *= 0.94f;
                    }
                    else
                    {
                        // Wide twin-engine fuselage, CFTs, intakes, and root surfaces generate lifting-body lift + CFT wetted drag
                        bool isFuselageLift = lowAp.Contains("fuselage") || lowAp.Contains("nose") || lowAp.Contains("intake") || lowAp.Contains("cockpit") || lowAp.Contains("engine");
                        if (isFuselageLift && FuselageBodyLiftAirfoilIndex >= 0)
                        {
                            fiApAirfoil?.SetValue(ap, FuselageBodyLiftAirfoilIndex);
                            if (origArea > 0.1f)
                                FiApWingEff?.SetValue(ap, 0.62f);
                            bodyLiftCount++;
                        }
                        bool isCftCarrier = lowAp.Contains("fuselage") || lowAp.Contains("engine") || lowAp.Contains("intake");
                        ap.dragArea *= (isCftCarrier ? 1.06f : 0.92f);
                    }
                    newTotalArea += ap.GetWingArea();

                    if (ap.Joints != null)
                    {
                        for (int l = 0; l < ap.Joints.Length; l++)
                        {
                            if (ap.Joints[l] != null)
                            {
                                ap.Joints[l].breakForce = Mathf.Max(ap.Joints[l].breakForce * 15f, 5_000_000f);
                                ap.Joints[l].breakTorque = Mathf.Max(ap.Joints[l].breakTorque * 15f, 5_000_000f);
                                ap.Joints[l].solverIterations = 32;
                            }
                        }
                    }
                    if (Traverse.Create(ap).Field("movingJoints").GetValue() is IList mJoints)
                    {
                        foreach (object mj in mJoints)
                        {
                            if (mj == null) continue;
                            Traverse mjTr = Traverse.Create(mj);
                            float bf = mjTr.Field("breakForce").GetValue<float>();
                            float bt = mjTr.Field("breakTorque").GetValue<float>();
                            if (bf >= 0f && !float.IsInfinity(bf)) mjTr.Field("breakForce").SetValue(Mathf.Max(bf * 15f, 5_000_000f));
                            if (bt >= 0f && !float.IsInfinity(bt)) mjTr.Field("breakTorque").SetValue(Mathf.Max(bt * 15f, 5_000_000f));
                        }
                    }
                }

                // Shift main wing AeroPart centerOfLift so main-wing AC sits +0.25m aft of targetComZ (+0.25m static margin)
                ResolveLandingGearZ(prefab.transform, out float mainZ, out float noseZ);
                float wheelbase = Mathf.Max(1f, noseZ - mainZ);
                float targetComZ = mainZ + wheelbase * 0.22f;
                float targetWingAcZ = targetComZ - 0.25f;

                if (mainWingParts.Count > 0 && newWingArea > 0.1f && FiApCenterOfLift != null)
                {
                    float weightedZ = 0f;
                    float minBefore = float.MaxValue, maxBefore = float.MinValue;
                    foreach (var entry in mainWingParts)
                    {
                        weightedZ += entry.curAcZ * entry.scaledArea;
                        minBefore = Mathf.Min(minBefore, entry.curAcZ);
                        maxBefore = Mathf.Max(maxBefore, entry.curAcZ);
                    }
                    float avgWingAcBefore = weightedZ / newWingArea;
                    float deltaColZ = targetWingAcZ - avgWingAcBefore;
                    Vector3 worldShift = prefab.transform.forward * deltaColZ;

                    float weightedAfter = 0f;
                    float minAfter = float.MaxValue, maxAfter = float.MinValue;
                    foreach (var entry in mainWingParts)
                    {
                        AeroPart ap = entry.ap;
                        Transform liftT = ap.LiftNormal != null ? ap.LiftNormal : ap.transform;
                        Vector3 curCol = (Vector3)(FiApCenterOfLift.GetValue(ap) ?? Vector3.zero);
                        Vector3 newCol = curCol + liftT.InverseTransformDirection(worldShift);
                        FiApCenterOfLift.SetValue(ap, newCol);
                        float afterZ = prefab.transform.InverseTransformPoint(ap.transform.position + liftT.rotation * newCol).z;
                        weightedAfter += afterZ * entry.scaledArea;
                        minAfter = Mathf.Min(minAfter, afterZ);
                        maxAfter = Mathf.Max(maxAfter, afterZ);
                    }
                    _lastWingAcZ = weightedAfter / newWingArea;
                    Log?.LogInfo(
                        $"[F15PI AeroWing] Z_nose={noseZ:F3}m, Z_main={mainZ:F3}m (wb={wheelbase:F3}m), targetZ_com={targetComZ:F3}m | " +
                        $"MainWing AC_Z: {avgWingAcBefore:F3}m -> {_lastWingAcZ:F3}m (range=[{minAfter:F3}, {maxAfter:F3}]m, delta={deltaColZ:+0.000;-0.000}m, staticMargin={targetComZ - _lastWingAcZ:F3}m).");
                }

                // 3. Configure ControlSurfaces like F-4E: zero canard surfaces, boost elevator/stabilator authority & servoSpeed
                FieldInfo fiInputs = typeof(ControlSurface).GetField("controlInputs", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                ControlInputs acInputs = aircraft != null ? aircraft.GetInputs() : null;
                int csActive = 0;
                foreach (ControlSurface cs in prefab.GetComponentsInChildren<ControlSurface>(true))
                {
                    if (cs == null) continue;
                    cs.enabled = true;
                    cs.SetLocked(false);
                    if (acInputs != null && fiInputs != null && fiInputs.GetValue(cs) == null)
                        fiInputs.SetValue(cs, acInputs);
                    if (!cs.gameObject.activeSelf) cs.gameObject.SetActive(true);

                    Traverse csTr = Traverse.Create(cs);
                    if (cs.name.IndexOf("canard", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        csTr.Field("pitchRange").SetValue(0f);
                        csTr.Field("rollRange").SetValue(0f);
                        csTr.Field("yawRange").SetValue(0f);
                    }
                    else if (cs.name.IndexOf("elevator", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             cs.name.IndexOf("stab", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             cs.name.IndexOf("elevon", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        float p = csTr.Field("pitchRange").GetValue<float>();
                        if (Mathf.Abs(p) > 5f)
                            csTr.Field("pitchRange").SetValue(Mathf.Sign(p) * 32f); // -32 deg TE up / +15 deg TE down enforced via DFBW
                        float r = csTr.Field("rollRange").GetValue<float>();
                        if (Mathf.Abs(r) > 0.1f)
                            csTr.Field("rollRange").SetValue(Mathf.Sign(r) * Mathf.Clamp(Mathf.Abs(r) * 1.25f, 14f, 22f)); // differential stabilator roll authority
                        float srv = csTr.Field("servoSpeed").GetValue<float>();
                        if (srv > 0f && srv < 185f) csTr.Field("servoSpeed").SetValue(185f);
                    }
                    else if (cs.name.IndexOf("aileron", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        float r = csTr.Field("rollRange").GetValue<float>();
                        if (Mathf.Abs(r) > 0.1f)
                            csTr.Field("rollRange").SetValue(Mathf.Sign(r) * Mathf.Clamp(Mathf.Abs(r) * 1.25f, 22f, 28f)); // crisp CFT roll initiation
                        float srv = csTr.Field("servoSpeed").GetValue<float>();
                        if (srv > 0f && srv < 185f) csTr.Field("servoSpeed").SetValue(185f);
                    }
                    else if (cs.name.IndexOf("flap", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        csTr.Field("flap").SetValue(true);
                        float p = csTr.Field("pitchRange").GetValue<float>();
                        if (Mathf.Abs(p) < 12f) csTr.Field("pitchRange").SetValue(22f);
                        float r = csTr.Field("rollRange").GetValue<float>();
                        if (Mathf.Abs(r) > 0.1f)
                            csTr.Field("rollRange").SetValue(Mathf.Sign(r) * Mathf.Clamp(Mathf.Abs(r) * 1.20f, 8f, 16f)); // flaperon roll coupling
                        float srv = csTr.Field("servoSpeed").GetValue<float>();
                        if (srv > 0f && srv < 165f) csTr.Field("servoSpeed").SetValue(165f);
                    }
                    else if (cs.name.IndexOf("rudder", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             cs.name.IndexOf("tail", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        csTr.Field("pitchRange").SetValue(0f);
                        csTr.Field("rollRange").SetValue(0f);
                        float y = csTr.Field("yawRange").GetValue<float>();
                        csTr.Field("yawRange").SetValue(Mathf.Abs(y) > 0.01f ? Mathf.Sign(y) * Mathf.Max(Mathf.Abs(y) * 1.35f, 30f) : 30f);
                        float srv = csTr.Field("servoSpeed").GetValue<float>();
                        if (srv > 0f && srv < 150f) csTr.Field("servoSpeed").SetValue(150f);
                    }
                    csActive++;
                }

                // 4. Configure LandingGear spring/damping/low rollingResistance (0.01) so wheels accelerate & lift cleanly
                foreach (LandingGear lg in prefab.GetComponentsInChildren<LandingGear>(true))
                {
                    if (lg == null) continue;
                    Traverse lgTr = Traverse.Create(lg);
                    float sp = lgTr.Field("springRate").GetValue<float>();
                    float dp = lgTr.Field("dampingRate").GetValue<float>();
                    float mc = lgTr.Field("maxCompression").GetValue<float>();
                    float tr = lgTr.Field("suspensionTravel").GetValue<float>();
                    bool isNose = prefab.transform.InverseTransformPoint(lg.transform.position).z > 1f ||
                                  lg.name.IndexOf("nose", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (sp > 0f)
                    {
                        lgTr.Field("springRate").SetValue(sp * (isNose ? 1.2f : 1.5f));
                        lgTr.Field("dampingRate").SetValue(dp * (isNose ? 0.95f : 1.3f));
                    }
                    if (tr > 0.1f && mc > 0.05f)
                        lgTr.Field("maxCompression").SetValue(Mathf.Min(tr * 0.95f, Mathf.Max(mc * 1.18f, isNose ? 0.66f : 0.78f)));
                    lgTr.Field("rollingResistance").SetValue(0.01f);
                }

                // 5. Apply F-4E FlyByWire & ControlsFilter tuning
                FieldInfo fiPilotAt = typeof(Pilot).GetField("autoTrimmer", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                int fbwCount = 0;
                foreach (ControlsFilter cf in prefab.GetComponentsInChildren<ControlsFilter>(true))
                {
                    if (cf != null) { ApplyPeregrineFlightControlProfile(cf, pDef?.aircraftParameters, aiControlled: false); fbwCount++; }
                }
                foreach (Pilot pl in prefab.GetComponentsInChildren<Pilot>(true))
                {
                    if (pl != null && fiPilotAt?.GetValue(pl) is ControlsFilter at)
                    {
                        ApplyPeregrineFlightControlProfile(at, pDef?.aircraftParameters, aiControlled: false);
                        fbwCount++;
                    }
                }

                Log?.LogInfo(
                    $"[F15PI Aero] Applied F-15EX flight model: AeroParts={aeroParts.Length} (wings={mainWingCount}, bodyLift={bodyLiftCount}, wingArea={rawWingArea:F1}->{newWingArea:F1}m^2, totalArea={rawTotalArea:F1}->{newTotalArea:F1}m^2), " +
                    $"ControlSurfaces={csActive}, FbwProfiles={fbwCount}, Dry={2f * DryThrustPerEngineN / 1000f:F2}kN, MaxAB={2f * TargetThrustPerEngineN / 1000f:F1}kN, gearRollingRes=0.01.");
            }
            catch (Exception ex)
            {
                Log?.LogWarning($"[F15PI Aero] ConfigureAeroAndLift warning: {ex.Message}");
            }
        }

        private static readonly HashSet<int> _verticalComNudgedRbIds = new HashSet<int>();

        public static void ApplyPeregrineCenterOfMass(Aircraft ac, bool logDetails = false)
        {
            if (ac == null || ac.rb == null) return;
            try
            {
                // Keep child AeroPart rigidbody inertias safe for SetComplexPhysics joints
                if (ac.partLookup != null)
                {
                    foreach (UnitPart part in ac.partLookup)
                    {
                        if (part == null || part.IsDetached() || part.rb == null || part.rb == ac.rb) continue;
                        if (part.rb.solverIterations < 20) part.rb.solverIterations = 20;
                        if (part.rb.solverVelocityIterations < 10) part.rb.solverVelocityIterations = 10;
                        if (part.rb.inertiaTensor.sqrMagnitude < 25f)
                        {
                            float tI = Mathf.Clamp(part.rb.mass * 0.25f, 20f, 160f);
                            part.rb.inertiaTensor = new Vector3(tI, tI * 1.25f, tI);
                        }
                    }
                }

                Rigidbody cockpitRb = ac.CockpitRB() ?? ac.rb;
                bool complexActive = ac.partLookup != null && ac.partLookup.Any(p => p != null && p.rb != null && p.rb != ac.rb);
                if (cockpitRb != null && complexActive && _verticalComNudgedRbIds.Add(cockpitRb.GetInstanceID()))
                {
                    cockpitRb.ResetCenterOfMass();
                    Vector3 nat = cockpitRb.centerOfMass;
                    cockpitRb.centerOfMass = new Vector3(nat.x, nat.y - 0.04f, nat.z);
                    UnitPart rootUp = cockpitRb.GetComponent<UnitPart>();
                    if (rootUp != null && rootUp.CenterOfMass != null)
                        rootUp.CenterOfMass.localPosition = cockpitRb.centerOfMass;
                    // Calibrate rotational inertia for lateral CFT mass along engine nacelles without sluggish roll lag
                    Vector3 natI = cockpitRb.inertiaTensor;
                    if (natI.sqrMagnitude > 100f)
                        cockpitRb.inertiaTensor = new Vector3(Mathf.Max(natI.x * 1.04f, 45000f), Mathf.Max(natI.y * 1.04f, 55000f), Mathf.Max(natI.z * 1.14f, 16000f));
                }

                // Target Z_com = 22% of wheelbase ahead (+Z) of main landing gear axles (within 20%-24%)
                ResolveLandingGearZ(ac.transform, out float mainZ, out float noseZ);
                float wheelbase = Mathf.Max(1f, noseZ - mainZ);
                float targetComZ = mainZ + wheelbase * 0.22f;

                Vector3 curComLoc = ac.transform.InverseTransformPoint(ac.GetCenterOfMass());
                float dz = targetComZ - curComLoc.z;
                if (Mathf.Abs(dz) > 0.01f && ac.partLookup != null)
                {
                    dz = Mathf.Clamp(dz, -3.5f, 3.5f);
                    Vector3 worldForwardShift = ac.transform.forward * dz;
                    var shiftedRbs = new HashSet<int>();

                    foreach (UnitPart part in ac.partLookup)
                    {
                        if (part == null || part.IsDetached() || part.rb == null) continue;
                        if (!shiftedRbs.Add(part.rb.GetInstanceID())) continue;

                        Vector3 localShift = part.xform.InverseTransformDirection(worldForwardShift);
                        part.rb.centerOfMass = part.rb.centerOfMass + localShift;
                        if (part.CenterOfMass != null)
                            part.CenterOfMass.localPosition = part.rb.centerOfMass;
                    }
                }

                if (logDetails)
                {
                    Vector3 unitComLoc = ac.transform.InverseTransformPoint(ac.GetCenterOfMass());
                    float pctWb = ((unitComLoc.z - mainZ) / wheelbase) * 100f;
                    float wingAcZ = _lastWingAcZ;
                    Log?.LogInfo(
                        $"[F15PI Balance] Z_nose={noseZ:F3}m, Z_main={mainZ:F3}m (wb={wheelbase:F3}m), " +
                        $"Z_com={unitComLoc.z:F3}m ({pctWb:F1}% wb ahead of main), Z_wing_ac={wingAcZ:F3}m " +
                        $"(margin={unitComLoc.z - wingAcZ:F3}m), CockpitRB.com={cockpitRb?.centerOfMass:F3}, Unit.CoM={unitComLoc:F3}, rootMass={ac.rb.mass:F0}kg.");
                }
            }
            catch { }
        }

        private static void ConfigureLights(GameObject prefab, Transform visModel)
        {
            Transform gearLights = FindChildRecursive(visModel, "Gear_Nose_LandingLights");
            Transform lowerPiston = FindChildRecursive(visModel, "Gear_Nose_LowerPiston");
            Transform noseAttach = gearLights != null ? gearLights : lowerPiston;

            Vector3 noseSpotWorld = noseAttach != null
                ? noseAttach.position + prefab.transform.forward * 0.08f
                : visModel.TransformPoint(new Vector3(0f, 1.10f, 3.63f));
            Quaternion noseSpotRot = prefab.transform.rotation * Quaternion.Euler(7f, 0f, 0f);
            Vector3 leftTipWorld = visModel.TransformPoint(new Vector3(-6.50f, 2.75f, -4.90f));
            Vector3 rightTipWorld = visModel.TransformPoint(new Vector3(+6.50f, 2.75f, -4.90f));
            Vector3 tailStrobeWorld = visModel.TransformPoint(new Vector3(-1.70f, 5.88f, -8.35f));

            void SnapTransform(Transform t, bool isNoseLamp)
            {
                if (t == null || (visModel != null && t.IsChildOf(visModel))) return;
                if (isNoseLamp)
                {
                    if (noseAttach != null)
                        t.SetParent(noseAttach, false);
                    t.position = noseSpotWorld;
                    t.rotation = noseSpotRot;
                    return;
                }
                Vector3 loc = prefab.transform.InverseTransformPoint(t.position);
                if (loc.x < -1.5f) t.position = leftTipWorld;
                else if (loc.x > 1.5f) t.position = rightTipWorld;
                else t.position = tailStrobeWorld;
            }

            foreach (NavLights nl in prefab.GetComponentsInChildren<NavLights>(true))
            {
                if (nl == null) continue;
                try
                {
                    Array arr = Traverse.Create(nl).Field("navLights").GetValue<Array>();
                    if (arr == null) continue;
                    foreach (object entry in arr)
                    {
                        if (entry == null) continue;
                        Traverse eTr = Traverse.Create(entry);
                        LandingGear lg = eTr.Field("gear").GetValue<LandingGear>();
                        Renderer bulbR = eTr.Field("renderer").GetValue<Renderer>();
                        GameObject[] objs = eTr.Field("objects").GetValue() as GameObject[];
                        bool isNoseGear = lg != null;
                        if (!isNoseGear && bulbR != null)
                        {
                            Vector3 lp = prefab.transform.InverseTransformPoint(bulbR.transform.position);
                            isNoseGear = lp.z > 1.0f && Mathf.Abs(lp.x) < 1.5f && lp.y < 0.5f;
                        }
                        if (bulbR != null && (visModel == null || !bulbR.transform.IsChildOf(visModel)))
                        {
                            bulbR.enabled = false;
                            bulbR.forceRenderingOff = true;
                        }
                        if (objs != null)
                        {
                            foreach (GameObject go in objs)
                                if (go != null) SnapTransform(go.transform, isNoseGear);
                        }
                    }
                }
                catch { }
            }

            int noseSpotCount = 0;
            foreach (Light l in prefab.GetComponentsInChildren<Light>(true))
            {
                if (l == null || (visModel != null && l.transform.IsChildOf(visModel))) continue;
                if (l.GetComponentInParent<Gun>(true) != null || l.GetComponentInParent<Turret>(true) != null || l.GetComponentInParent<JetNozzle>(true) != null) continue;

                string n = l.name.ToLowerInvariant();
                Vector3 lp = prefab.transform.InverseTransformPoint(l.transform.position);
                bool isNoseLanding = l.type == LightType.Spot || n.Contains("landing") || n.Contains("taxi") ||
                                     (lp.z > 1.2f && Mathf.Abs(lp.x) < 1.5f && lp.y < 0.2f);
                if (isNoseLanding)
                {
                    if (noseSpotCount == 0)
                    {
                        SnapTransform(l.transform, true);
                        noseSpotCount++;
                    }
                    else
                    {
                        l.enabled = false;
                        l.intensity = 0f;
                    }
                }
                else
                {
                    SnapTransform(l.transform, false);
                }
            }

            int noseFlareCount = 0;
            foreach (LensFlare lf in prefab.GetComponentsInChildren<LensFlare>(true))
            {
                if (lf == null || (visModel != null && lf.transform.IsChildOf(visModel))) continue;
                if (lf.GetComponentInParent<JetNozzle>(true) != null) continue;
                Vector3 lp = prefab.transform.InverseTransformPoint(lf.transform.position);
                bool isNose = lp.z > 1.0f && Mathf.Abs(lp.x) < 1.5f;
                if (isNose)
                {
                    if (noseFlareCount == 0) { SnapTransform(lf.transform, true); noseFlareCount++; }
                    else lf.enabled = false;
                }
                else SnapTransform(lf.transform, false);
            }

            int noseSpriteCount = 0;
            foreach (SpriteRenderer sr in prefab.GetComponentsInChildren<SpriteRenderer>(true))
            {
                if (sr == null || (visModel != null && sr.transform.IsChildOf(visModel))) continue;
                if (sr.GetComponentInParent<JetNozzle>(true) != null) continue;
                if (sr.GetComponentInParent<Cockpit>(true) != null)
                {
                    sr.enabled = false;
                    sr.forceRenderingOff = true;
                    continue;
                }
                Vector3 lp = prefab.transform.InverseTransformPoint(sr.transform.position);
                bool isNose = lp.z > 1.0f && Mathf.Abs(lp.x) < 1.5f;
                if (isNose)
                {
                    if (noseSpriteCount == 0) { SnapTransform(sr.transform, true); noseSpriteCount++; }
                    else { sr.enabled = false; sr.forceRenderingOff = true; }
                }
                else if (sr.GetComponentInParent<NavLights>(true) != null || Mathf.Abs(lp.x) > 2.5f || lp.z < -6.0f)
                {
                    SnapTransform(sr.transform, false);
                }
                else
                {
                    sr.enabled = false;
                    sr.forceRenderingOff = true;
                }
            }
        }

        internal static readonly (int index, string displayName)[] LiveryDefinitions = new[]
        {
            (0, "Desert Ra'am Camo"),
            (1, "Mod Eagle Grey"),
        };

        private static void ConfigurePeregrineLiveries(AircraftParameters parms)
        {
            if (parms == null) return;
            var list = new List<AircraftParameters.Livery>(LiveryDefinitions.Length);
            foreach (var def in LiveryDefinitions)
            {
                list.Add(new AircraftParameters.Livery
                {
                    name = def.displayName,
                    faction = null,
                    assetReference = null
                });
            }
            parms.liveries = list;
            Log?.LogInfo("[F15PI Liveries] Registered 2 airframe liveries: 0='Desert Ra'am Camo', 1='Mod Eagle Grey'.");
        }

        private static Material UpgradeLiveryOrOpaqueMaterial(Material src, Shader urpLit, Dictionary<Material, Material> cache, ref int upgradedCount)
        {
            if (src == null) return null;
            if (cache != null && cache.TryGetValue(src, out Material cached)) return cached;

            string mn = (src.name ?? "Mat").Replace(" (Instance)", "").Trim().ToLowerInvariant();
            bool isPbrLivery = mn.Contains("f15pi_livery_") || mn.Contains("f15pi_airframe_skin") || mn.Contains("f15pi_f110_ceramicliner") || mn.Contains("jeff_airframe") || mn.Contains("jeff_dielectric");
            bool isPbrCockpit = mn.Contains("cockpit_revoker");

            if (src.shader != null && src.shader.name.Contains("Universal Render Pipeline"))
            {
                if (!isPbrLivery && !isPbrCockpit && src.HasProperty("_BaseMap") && src.GetTexture("_BaseMap") != null)
                {
                    src.SetTexture("_BaseMap", null);
                    upgradedCount++;
                }
                if (cache != null) cache[src] = src;
                return src;
            }

            Material dst = new Material(urpLit) { name = src.name.Replace(" (Instance)", "").Trim() + "_URP" };
            dst.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            DontDestroyOnLoad(dst);

            if (isPbrLivery || isPbrCockpit)
            {
                Texture mainTex = src.HasProperty("_MainTex") ? src.GetTexture("_MainTex") : (src.HasProperty("_BaseMap") ? src.GetTexture("_BaseMap") : null);
                Texture bumpTex = src.HasProperty("_BumpMap") ? src.GetTexture("_BumpMap") : null;
                Texture metTex  = src.HasProperty("_MetallicGlossMap") ? src.GetTexture("_MetallicGlossMap") : null;

                if (dst.HasProperty("_BaseColor")) dst.SetColor("_BaseColor", Color.white);
                if (dst.HasProperty("_Color")) dst.SetColor("_Color", Color.white);
                if (mainTex != null)
                {
                    if (dst.HasProperty("_BaseMap")) dst.SetTexture("_BaseMap", mainTex);
                    if (dst.HasProperty("_MainTex")) dst.SetTexture("_MainTex", mainTex);
                }
                if (bumpTex != null && dst.HasProperty("_BumpMap"))
                {
                    dst.SetTexture("_BumpMap", bumpTex);
                    dst.EnableKeyword("_NORMALMAP");
                    if (dst.HasProperty("_BumpScale")) dst.SetFloat("_BumpScale", src.HasProperty("_BumpScale") ? src.GetFloat("_BumpScale") : 1.0f);
                }
                else
                {
                    if (dst.HasProperty("_BumpMap")) dst.SetTexture("_BumpMap", null);
                    dst.DisableKeyword("_NORMALMAP");
                }
                if (metTex != null && dst.HasProperty("_MetallicGlossMap"))
                {
                    dst.SetTexture("_MetallicGlossMap", metTex);
                    dst.EnableKeyword("_METALLICSPECGLOSSMAP");
                    dst.EnableKeyword("_METALLICGLOSSMAP");
                    if (dst.HasProperty("_SmoothnessTextureChannel")) dst.SetFloat("_SmoothnessTextureChannel", 0f);
                    if (dst.HasProperty("_Metallic")) dst.SetFloat("_Metallic", 1.0f);
                    if (dst.HasProperty("_Smoothness")) dst.SetFloat("_Smoothness", 1.0f);
                    if (dst.HasProperty("_Glossiness")) dst.SetFloat("_Glossiness", 1.0f);
                    if (dst.HasProperty("_GlossMapScale")) dst.SetFloat("_GlossMapScale", 1.0f);
                }
                else
                {
                    if (dst.HasProperty("_MetallicGlossMap")) dst.SetTexture("_MetallicGlossMap", null);
                    dst.DisableKeyword("_METALLICSPECGLOSSMAP");
                    dst.DisableKeyword("_METALLICGLOSSMAP");
                    if (src.HasProperty("_Metallic") && dst.HasProperty("_Metallic")) dst.SetFloat("_Metallic", src.GetFloat("_Metallic"));
                    if (src.HasProperty("_Glossiness") && dst.HasProperty("_Smoothness")) dst.SetFloat("_Smoothness", src.GetFloat("_Glossiness"));
                }
                if (isPbrCockpit)
                {
                    Texture emTex = src.HasProperty("_EmissionMap") ? src.GetTexture("_EmissionMap") : null;
                    if (emTex != null && dst.HasProperty("_EmissionMap"))
                        dst.SetTexture("_EmissionMap", emTex);
                    if ((emTex != null || src.IsKeywordEnabled("_EMISSION")) && dst.HasProperty("_EmissionColor"))
                    {
                        dst.EnableKeyword("_EMISSION");
                        Color emCol = src.HasProperty("_EmissionColor") ? src.GetColor("_EmissionColor") : (Color.white * 1.15f);
                        dst.SetColor("_EmissionColor", emCol);
                        dst.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
                    }
                }
                if (dst.HasProperty("_EnvironmentReflections")) dst.SetFloat("_EnvironmentReflections", 0.45f);
                if (dst.HasProperty("_Surface")) dst.SetFloat("_Surface", 0f);
                if (dst.HasProperty("_ZWrite")) dst.SetInt("_ZWrite", 1);
                if (dst.HasProperty("_AlphaClip")) dst.SetFloat("_AlphaClip", 0f);
                dst.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
                dst.DisableKeyword("_ALPHABLEND_ON");
                dst.DisableKeyword("_ALPHAPREMULTIPLY_ON");
                dst.SetOverrideTag("RenderType", "Opaque");
                dst.renderQueue = 2000;
            }
            else
            {
                if (dst.HasProperty("_BaseMap")) dst.SetTexture("_BaseMap", null);
                if (dst.HasProperty("_MetallicGlossMap")) dst.SetTexture("_MetallicGlossMap", null);
                if (dst.HasProperty("_BumpMap")) dst.SetTexture("_BumpMap", null);

                if (src.HasProperty("_Color") && dst.HasProperty("_BaseColor"))
                    dst.SetColor("_BaseColor", src.GetColor("_Color"));
                if (src.HasProperty("_Metallic") && dst.HasProperty("_Metallic"))
                    dst.SetFloat("_Metallic", src.GetFloat("_Metallic"));
                if (src.HasProperty("_Glossiness") && dst.HasProperty("_Smoothness"))
                    dst.SetFloat("_Smoothness", src.GetFloat("_Glossiness"));

                bool isConsoleMarkings = mn.Contains("console_markings");
                bool isGearKnobRed     = mn.Contains("gearknob_red");
                bool isBacklitGreen    = mn.Contains("backlit_green");
                bool isBacklitAmber    = mn.Contains("backlit_amber");
                bool isRearMfd         = mn.Contains("rearmfd_screen");
                bool isWhiteTick       = mn.Contains("whitetick");

                if (isConsoleMarkings)
                {
                    Texture mainTex = src.HasProperty("_MainTex") ? src.GetTexture("_MainTex") : null;
                    Texture emTex   = src.HasProperty("_EmissionMap") ? src.GetTexture("_EmissionMap") : null;
                    if (dst.HasProperty("_BaseMap") && mainTex != null) dst.SetTexture("_BaseMap", mainTex);
                    if (dst.HasProperty("_BaseColor")) dst.SetColor("_BaseColor", Color.white);
                    if (dst.HasProperty("_EmissionMap") && emTex != null) dst.SetTexture("_EmissionMap", emTex);
                }

                if ((src.IsKeywordEnabled("_EMISSION") || isConsoleMarkings || isGearKnobRed || isBacklitGreen || isBacklitAmber || isRearMfd || isWhiteTick) && dst.HasProperty("_EmissionColor"))
                {
                    dst.EnableKeyword("_EMISSION");
                    Color em = isConsoleMarkings ? Color.white * 1.15f
                             : isGearKnobRed     ? new Color(0.820f, 0.045f, 0.055f, 1f) * 0.75f
                             : isBacklitGreen    ? new Color(0.133f, 1.000f, 0.400f, 1f) * 1.15f
                             : isBacklitAmber    ? new Color(1.000f, 0.667f, 0.067f, 1f) * 1.25f
                             : isRearMfd         ? new Color(0.080f, 0.550f, 0.220f, 1f) * 0.85f
                             : isWhiteTick       ? new Color(0.750f, 0.850f, 0.780f, 1f) * 0.25f
                             : (src.HasProperty("_EmissionColor") ? src.GetColor("_EmissionColor") : Color.black);
                    dst.SetColor("_EmissionColor", em);
                    dst.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
                }
                if (dst.HasProperty("_Surface")) dst.SetFloat("_Surface", 0f);
                if (dst.HasProperty("_ZWrite")) dst.SetInt("_ZWrite", 1);
                if (dst.HasProperty("_AlphaClip")) dst.SetFloat("_AlphaClip", 0f);
                dst.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
                dst.DisableKeyword("_ALPHABLEND_ON");
                dst.DisableKeyword("_ALPHAPREMULTIPLY_ON");
                dst.SetOverrideTag("RenderType", "Opaque");
                dst.renderQueue = 2000;
            }

            upgradedCount++;
            if (cache != null) cache[src] = dst;
            return dst;
        }

        internal static void UpgradeMaterialsToUrp(Transform root, GameObject donorPrefab = null)
        {
            if (root == null) return;
            UrpLitShader ??= Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            if (UrpLitShader == null) return;

            var cache = new Dictionary<Material, Material>();
            int upgradedCount = 0;
            int glassCount = 0;

            if (DesertRaamSkinMat != null) DesertRaamSkinMat = UpgradeLiveryOrOpaqueMaterial(DesertRaamSkinMat, UrpLitShader, cache, ref upgradedCount);
            if (ModEagleGreySkinMat != null) ModEagleGreySkinMat = UpgradeLiveryOrOpaqueMaterial(ModEagleGreySkinMat, UrpLitShader, cache, ref upgradedCount);
            if (HaveGlassVSkinMat != null) HaveGlassVSkinMat = UpgradeLiveryOrOpaqueMaterial(HaveGlassVSkinMat, UrpLitShader, cache, ref upgradedCount);

            // Single-sided outward backface-culled URP Lit Transparent canopy glass (all F-15PI glass meshes have outward normals),
            // eliminating milky interior glare in first-person cockpit while keeping glossy tinted glass in external views.
            Material f15CanopyGlassMat = new Material(UrpLitShader) { name = "F15PI_CanopyGlass_Runtime" };
            f15CanopyGlassMat.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            DontDestroyOnLoad(f15CanopyGlassMat);
            foreach (string prop in new[] { "_MainTex", "_BaseMap", "_MetallicGlossMap", "_BumpMap" })
                if (f15CanopyGlassMat.HasProperty(prop)) f15CanopyGlassMat.SetTexture(prop, null);
            Color glassTint = new Color(0.46f, 0.56f, 0.65f, 0.17f);
            Color glassSpec = new Color(0.55f, 0.65f, 0.72f, 1f);
            if (f15CanopyGlassMat.HasProperty("_BaseColor")) f15CanopyGlassMat.SetColor("_BaseColor", glassTint);
            if (f15CanopyGlassMat.HasProperty("_Color")) f15CanopyGlassMat.SetColor("_Color", glassTint);
            if (f15CanopyGlassMat.HasProperty("_SpecColor")) f15CanopyGlassMat.SetColor("_SpecColor", glassSpec);
            if (f15CanopyGlassMat.HasProperty("_Metallic")) f15CanopyGlassMat.SetFloat("_Metallic", 0.10f);
            if (f15CanopyGlassMat.HasProperty("_Smoothness")) f15CanopyGlassMat.SetFloat("_Smoothness", 0.85f);
            if (f15CanopyGlassMat.HasProperty("_Glossiness")) f15CanopyGlassMat.SetFloat("_Glossiness", 0.85f);
            if (f15CanopyGlassMat.HasProperty("_EnvironmentReflections")) f15CanopyGlassMat.SetFloat("_EnvironmentReflections", 0.5f);
            if (f15CanopyGlassMat.HasProperty("_Surface")) f15CanopyGlassMat.SetFloat("_Surface", 1f);
            if (f15CanopyGlassMat.HasProperty("_Blend")) f15CanopyGlassMat.SetFloat("_Blend", 0f);
            if (f15CanopyGlassMat.HasProperty("_Mode")) f15CanopyGlassMat.SetFloat("_Mode", 3f);
            if (f15CanopyGlassMat.HasProperty("_SrcBlend")) f15CanopyGlassMat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
            if (f15CanopyGlassMat.HasProperty("_DstBlend")) f15CanopyGlassMat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            if (f15CanopyGlassMat.HasProperty("_ZWrite")) f15CanopyGlassMat.SetInt("_ZWrite", 0);
            if (f15CanopyGlassMat.HasProperty("_Cull")) f15CanopyGlassMat.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Back);
            if (f15CanopyGlassMat.HasProperty("_AlphaClip")) f15CanopyGlassMat.SetFloat("_AlphaClip", 0f);
            f15CanopyGlassMat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            f15CanopyGlassMat.EnableKeyword("_ALPHABLEND_ON");
            f15CanopyGlassMat.DisableKeyword("_ALPHAPREMULTIPLY_ON");
            f15CanopyGlassMat.DisableKeyword("_ALPHATEST_ON");
            f15CanopyGlassMat.SetOverrideTag("RenderType", "Transparent");
            f15CanopyGlassMat.SetOverrideTag("Queue", "Transparent");
            f15CanopyGlassMat.renderQueue = 3000;

            foreach (Renderer r in root.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null || IsCustomSupersonicPlumeTransform(r.transform)) continue;
                Material[] mats = r.sharedMaterials;
                if (mats == null) continue;
                bool dirty = false;
                bool isCanopyGlassObj = r.gameObject.name.StartsWith("Object_6", StringComparison.Ordinal) ||
                                        r.gameObject.name.StartsWith("Object_12", StringComparison.Ordinal);
                for (int i = 0; i < mats.Length; i++)
                {
                    Material src = mats[i];
                    if (src == null) continue;
                    string mn = (src.name ?? "").Replace(" (Instance)", "").Trim().ToLowerInvariant();
                    if (mn.Contains("wad_screen") || mn.Contains("flir")) continue;
                    if (mn.Contains("glass") || isCanopyGlassObj)
                    {
                        if (f15CanopyGlassMat != null && mats[i] != f15CanopyGlassMat)
                        {
                            mats[i] = f15CanopyGlassMat;
                            dirty = true;
                            glassCount++;
                        }
                        r.enabled = true;
                        r.forceRenderingOff = false;
                        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                        r.receiveShadows = false;
                        continue;
                    }
                    Material dst;
                    if (mn.Contains("f15pi_livery_desert") && DesertRaamSkinMat != null)
                        dst = DesertRaamSkinMat;
                    else if (mn.Contains("f15pi_livery_modeagle") && ModEagleGreySkinMat != null)
                        dst = ModEagleGreySkinMat;
                    else if (mn.Contains("f15pi_livery_haveglass") && HaveGlassVSkinMat != null)
                        dst = HaveGlassVSkinMat;
                    else if (mn.Contains("f15pi_airframe_skin") && DesertRaamSkinMat != null)
                        dst = DesertRaamSkinMat;
                    else
                        dst = UpgradeLiveryOrOpaqueMaterial(src, UrpLitShader, cache, ref upgradedCount);

                    if (dst != null && mats[i] != dst) { mats[i] = dst; dirty = true; }
                }
                if (dirty) r.sharedMaterials = mats;
            }
            if (upgradedCount > 0 || glassCount > 0)
                Log?.LogInfo($"[F15PI Materials] Upgraded {upgradedCount} PBR/Livery materials to URP Lit, applied double-sided tinted canopy glass to {glassCount} slots (preserved WAD Screen).");
        }

        public static void RefreshLocalCockpitCamera(Aircraft ac, bool forceSwitch)
        {
            if (ac == null) return;
            try
            {
                // Keep all F15PI visual hierarchy (including canopy glass) on the airframe layer and clear Aircraft renderer arrays
                Transform visRoot = ac.transform.Find("F15PI_VisualRoot");
                if (visRoot != null)
                {
                    int airLayer = ac.gameObject.layer;
                    foreach (Transform t in visRoot.GetComponentsInChildren<Transform>(true))
                        if (t != null && t.gameObject.layer != airLayer) t.gameObject.layer = airLayer;

                    foreach (Renderer r in visRoot.GetComponentsInChildren<Renderer>(true))
                    {
                        if (r == null || IsCustomSupersonicPlumeTransform(r.transform)) continue;
                        if (!r.enabled) r.enabled = true;
                        if (r.forceRenderingOff) r.forceRenderingOff = false;
                    }
                }

                Traverse acT = Traverse.Create(ac);
                acT.Field("cockpitRenderers").SetValue(Array.Empty<Renderer>());
                acT.Field("exteriorRenderers").SetValue(Array.Empty<Renderer>());

                if (!GameManager.IsLocalAircraft(ac)) return;

                F15PICockpitAnimator anim = ac.GetComponent<F15PICockpitAnimator>() ?? ac.GetComponentInChildren<F15PICockpitAnimator>(true);
                anim?.EnsureViewPointReady();
                F15PICockpitAnimator.SuppressDonorCockpitVisuals(ac, ac.GetComponentInChildren<Cockpit>(true), visRoot);

                CameraStateManager cam = SceneSingleton<CameraStateManager>.i;
                if (cam != null && cam.followingUnit == ac && cam.currentState == cam.cockpitState && ac.cockpitViewPoint != null)
                {
                    if (cam.cameraPivot != null && (cam.cameraPivot.transform.parent != ac.cockpitViewPoint || cam.cameraPivot.transform.localPosition.sqrMagnitude > 0.001f))
                    {
                        cam.cameraPivot.transform.SetParent(ac.cockpitViewPoint, false);
                        cam.cameraPivot.transform.localPosition = Vector3.zero;
                        cam.cameraPivot.transform.localRotation = Quaternion.identity;
                        cam.transform.SetParent(cam.cameraPivot.transform, false);
                        cam.transform.localPosition = Vector3.zero;
                        cam.transform.localRotation = Quaternion.identity;
                    }
                    if (ac.pilots != null)
                    {
                        foreach (Pilot p in ac.pilots)
                            if (p != null) p.TogglePilotVisibility(enabled: false);
                    }
                }
            }
            catch { }
        }

        public static void ForceShowPeregrineHardpointOrdnance(Aircraft ac)
        {
            if (ac == null) return;
            Transform mountsRoot = ac.transform.Find("F15PI_HardpointMounts");
            if (mountsRoot != null)
            {
                mountsRoot.gameObject.SetActive(true);
                mountsRoot.localScale = Vector3.one;
                foreach (Renderer r in mountsRoot.GetComponentsInChildren<Renderer>(true))
                {
                    if (r == null) continue;
                    bool isForbidden = false;
                    Transform check = r.transform;
                    while (check != null && check != mountsRoot)
                    {
                        if (IsForbiddenDonorMountName(check.name))
                        {
                            isForbidden = true;
                            StripForbiddenObject(check.gameObject, immediate: false);
                            break;
                        }
                        check = check.parent;
                    }
                    if (isForbidden) continue;
                    if (!r.gameObject.activeSelf) r.gameObject.SetActive(true);
                    if (r is MeshRenderer || r is SkinnedMeshRenderer)
                    {
                        r.enabled = true;
                        r.forceRenderingOff = false;
                    }
                }
            }
        }

        private void EnsureInEncyclopediaLookup(Encyclopedia enc, AircraftDefinition def)
        {
            if (enc == null || def == null) return;
            try
            {
                if (Encyclopedia.Lookup != null && !string.IsNullOrEmpty(def.jsonKey) && !Encyclopedia.Lookup.ContainsKey(def.jsonKey))
                    Encyclopedia.Lookup.Add(def.jsonKey, def);
                if (enc.IndexLookup != null && !enc.IndexLookup.Contains(def))
                {
                    Traverse.Create(def).Field("unitIndex").SetValue(enc.IndexLookup.Count);
                    enc.IndexLookup.Add(def);
                }
            }
            catch { }
        }

        private void AddToFactions(Encyclopedia enc, AircraftDefinition donorDef, AircraftDefinition peregrineDef)
        {
            if (peregrineDef == null) return;
            foreach (Faction faction in Resources.FindObjectsOfTypeAll<Faction>())
            {
                if (faction == null) continue;
                foreach (FieldInfo fi in typeof(Faction).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    if (fi.GetValue(faction) is IList list && fi.FieldType.IsGenericType &&
                        fi.FieldType.GetGenericArguments()[0].IsAssignableFrom(typeof(AircraftDefinition)))
                    {
                        if (!list.Contains(peregrineDef)) list.Add(peregrineDef);
                    }
                }
            }
        }

        private static bool ContainsHelipadKeyword(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            string low = s.ToLowerInvariant();
            return low.Contains("helipad") || low.Contains("heli") || low.Contains("farp") || low.Contains("vtol") || low.Contains("rotor");
        }

        public static bool IsHelipadOrRotorHangar(Hangar hangar)
        {
            if (hangar == null) return true;
            if (ContainsHelipadKeyword(hangar.name) || ContainsHelipadKeyword(hangar.gameObject.name))
                return true;
            if (hangar.attachedUnit != null)
            {
                if (ContainsHelipadKeyword(hangar.attachedUnit.name) ||
                    ContainsHelipadKeyword(hangar.attachedUnit.unitName) ||
                    ContainsHelipadKeyword(hangar.attachedUnit.definition?.unitName) ||
                    ContainsHelipadKeyword(hangar.attachedUnit.definition?.jsonKey))
                    return true;
            }
            return false;
        }

        public static bool IsFixedWingFighterDefinition(AircraftDefinition def)
        {
            if (def == null) return false;
            if (def == PeregrineRegistry.DonorDefinition ||
                string.Equals(def.jsonKey, "Fighter1", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(def.jsonKey, "Multirole1", StringComparison.OrdinalIgnoreCase))
                return true;
            if (PeregrineRegistry.IsPeregrine(def)) return false;
            if (def.aircraftParameters == null || def.aircraftParameters.verticalLanding || def.aircraftParameters.takeoffDistance < 50f)
                return false;
            if (def.unitPrefab == null) return false;
            if (def.unitPrefab.GetComponentInChildren<RotorShaft>(true) != null) return false;
            if (def.unitPrefab.GetComponentInChildren<DuctedFan>(true) != null) return false;
            return true;
        }

        public static bool IsSuitableHangar(Hangar hangar)
        {
            if (hangar == null || PeregrineRegistry.PeregrineDefinition == null) return false;
            if (IsHelipadOrRotorHangar(hangar)) return false;
            try
            {
                AircraftDefinition[] avail = Traverse.Create(hangar).Field("availableAircraft").GetValue<AircraftDefinition[]>();
                if (avail != null && avail.Any(IsFixedWingFighterDefinition)) return true;

                Airbase ab = hangar.parentAirbase ?? (hangar.attachedUnit != null ? hangar.attachedUnit.GetAirbase() : null);
                if (ab != null && ab.runways != null && ab.runways.Any(r => r != null && (r.Takeoff || r.Landing) && (r.Length <= 0.1f || r.Length >= 80f)))
                    return true;
            }
            catch { }
            return false;
        }

        public static bool EnsurePeregrineInHangar(Hangar hangar)
        {
            if (hangar == null || PeregrineRegistry.PeregrineDefinition == null) return false;
            try
            {
                Traverse f = Traverse.Create(hangar).Field("availableAircraft");
                AircraftDefinition[] avail = f.GetValue<AircraftDefinition[]>();
                if (avail == null) { f.SetValue(new[] { PeregrineRegistry.PeregrineDefinition }); return true; }
                if (!avail.Contains(PeregrineRegistry.PeregrineDefinition)) { f.SetValue(avail.AddToArray(PeregrineRegistry.PeregrineDefinition)); return true; }
            }
            catch { }
            return false;
        }

        public static bool AirbaseSupportsPeregrine(Airbase airbase)
        {
            if (airbase == null || airbase.disabled || airbase.hangars == null) return false;
            bool hasRunway = airbase.runways != null && airbase.runways.Any(r => r != null && (r.Takeoff || r.Landing) && (r.Length <= 0.1f || r.Length >= 80f));
            return airbase.hangars.Any(h => h != null && !h.Disabled && !IsHelipadOrRotorHangar(h) && (hasRunway || IsSuitableHangar(h)));
        }

        public void InjectIntoFixedWingHangars(Encyclopedia enc)
        {
            if (_peregrineDefinition == null) return;
            foreach (UnitDefinition def in (enc.buildings ?? Enumerable.Empty<UnitDefinition>()).Concat(enc.ships ?? Enumerable.Empty<UnitDefinition>()))
            {
                if (def?.unitPrefab == null) continue;
                foreach (Hangar h in def.unitPrefab.GetComponentsInChildren<Hangar>(true))
                    if (IsSuitableHangar(h)) EnsurePeregrineInHangar(h);
            }
            foreach (Hangar h in Resources.FindObjectsOfTypeAll<Hangar>())
                if (IsSuitableHangar(h)) EnsurePeregrineInHangar(h);
        }

        private static void RegisterNetworkPrefab(GameObject prefab)
        {
            if (prefab == null) return;
            NetworkIdentity netId = prefab.GetComponent<NetworkIdentity>();
            if (netId == null || netId.PrefabHash == 0) return;
            foreach (ClientObjectManager mgr in Resources.FindObjectsOfTypeAll<ClientObjectManager>())
            {
                if (mgr == null) continue;
                try
                {
                    IDictionary dict = Traverse.Create(mgr).Field("prefabs").GetValue<IDictionary>();
                    if (dict != null && dict.Contains(netId.PrefabHash)) continue;
                    mgr.RegisterPrefab(netId);
                }
                catch { }
            }
        }

        private static void TrySetDescription(AircraftDefinition def, string desc)
        {
            foreach (string fn in new[] { "description", "unitDescription", "summary" })
            {
                FieldInfo f = typeof(AircraftDefinition).GetField(fn, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    ?? typeof(UnitDefinition).GetField(fn, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (f != null && f.FieldType == typeof(string))
                {
                    f.SetValue(def, desc);
                    return;
                }
            }
        }

        private static int ComputeStablePrefabHash(string key)
        {
            using var sha = SHA256.Create();
            byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes(key));
            int val = BitConverter.ToInt32(h, 0);
            return val == 0 ? 15151515 : val;
        }

        public static Transform FindChildRecursive(Transform p, string n)
        {
            if (p == null || string.IsNullOrEmpty(n)) return null;
            if (string.Equals(p.name, n, StringComparison.Ordinal)) return p;
            for (int i = 0; i < p.childCount; i++)
            {
                Transform f = FindChildRecursive(p.GetChild(i), n);
                if (f != null) return f;
            }
            return null;
        }
    }

    /// <summary>
    /// Guards every spawned or hangar-previewed F-15PI Peregrine instance so KR-67 donor meshes,
    /// BayDoors, TailHooks, and donor Colliders cannot be re-activated after Awake/SpawnWeapons.
    /// </summary>
    public sealed class F15PIDonorSuppressor : MonoBehaviour
    {
        private float _elapsed;
        private int _sweepCount;
        private Transform _visModel;

        private void Awake() => RunSweep(logSummary: false);
        private void OnEnable() => RunSweep(logSummary: false);
        private void Start() => RunSweep(logSummary: true);

        private void LateUpdate()
        {
            _elapsed += Time.deltaTime;
            if (_elapsed > 4.0f)
            {
                enabled = false;
                return;
            }
            if ((_sweepCount++ % 5) == 0)
                RunSweep(logSummary: false);
        }

        public void RunSweep(bool logSummary = false)
        {
            try
            {
                if (_visModel == null)
                    _visModel = Plugin.FindChildRecursive(transform, "F15PI_Model");
                Plugin.DisableDonorVisualsAndColliders(gameObject, _visModel, immediate: false, logSummary: logSummary);
            }
            catch { }
        }
    }
}
