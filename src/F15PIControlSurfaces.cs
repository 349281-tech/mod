using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace F15PIPeregrineMod
{
    /// <summary>
    /// Procedural flight-control surface, dorsal airbrake, variable-geometry intake ramp,
    /// 3-regime convergent-divergent exhaust nozzle, canopy, and forward-retracting tricycle
    /// landing-gear driver for the F-15PI Peregrine.
    /// Drives every separated F-15PI mesh strictly from raw flight telemetry (never copying
    /// KR-67 Ifrit's canted V-tail ruddervator transforms).
    /// </summary>
    public class F15PIControlSurfaces : MonoBehaviour
    {
        public Aircraft aircraft;
        public Transform visualRoot;

        private struct SurfaceSpec
        {
            public Transform tr;
            public Quaternion restLocalRot;
            public Vector3 hingeLocalAxis;
            public float pitchGain;
            public float rollGain;
            public float yawGain;
            public float minAngle;
            public float maxAngle;
            public float currentAngle;
            public bool isRudder;
            public bool isFlap;
        }

        private struct PetalSpec
        {
            public Transform tr;
            public Quaternion restLocalRot;
            public Vector3 flareOutAxisLocal;
        }

        private readonly List<SurfaceSpec> _surfaces = new List<SurfaceSpec>();
        private readonly List<PetalSpec> _petalsL = new List<PetalSpec>();
        private readonly List<PetalSpec> _petalsR = new List<PetalSpec>();

        // Dorsal Airbrake (forward-hinged at nose end, swings UP around lateral axis)
        private Transform _airbrakeDorsal;
        private Quaternion _airbrakeRestRot = Quaternion.identity;
        private Vector3 _airbrakeOpenAxisLocal = Vector3.right;
        private float _airbrakeCurrentDeg;

        // Variable-geometry Intake Ramps (hinged at forward upper lip, tilt DOWNWARD with Mach & AoA)
        private Transform _intakeRampL, _intakeRampR;
        private Quaternion _rampRestRotL = Quaternion.identity, _rampRestRotR = Quaternion.identity;
        private Vector3 _rampDownAxisL = Vector3.right, _rampDownAxisR = Vector3.right;
        private float _rampCurrentDeg;

        // Nozzle Petal Angle state (L & R synced to twin-engine regime; FBX rest is -6.5 deg idle)
        private float _nozzleAngleL = 0f;
        private float _nozzleAngleR = 0f;

        // Canopy clamshell animation & jettison state (Canopy_Main_Assembly rear turtledeck hinge)
        private const float CanopyOpenMaxDeg = 43.0f;
        private const float CanopyOpenRateDegPerSec = 38.0f;
        private const float SlowGroundBailoutMaxSpeedMs = 7.71667f; // 15 kt threshold
        private Transform _canopyTransform;
        private Vector3 _canopyClosedLocalPos;
        private Quaternion _canopyClosedLocalRot = Quaternion.identity;
        private Vector3 _canopyOpenAxisLocal = Vector3.right;
        private float _canopyCurrentDeg;
        private float _canopyTargetDeg;
        private bool _hasClosedCanopyPose;
        private bool _canopyJettisoned;
        private bool _canopyMenuOrHangarOpen;
        private bool _canopyGroundBailoutOpen;
        private AudioClip _canopyEjectSound;

        private static readonly FieldInfo FiCanopyHinges = typeof(Canopy).GetField("canopyHinges", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiCanopyGlassRenderers = typeof(Canopy).GetField("glassRenderers", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiCanopyEjectForce = typeof(Canopy).GetField("ejectionForce", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiCanopyEjectSound = typeof(Canopy).GetField("ejectSound", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        // Retractable Nose Gear & Bay Doors (Retracts FORWARD; all doors modeled flush closed in FBX)
        private const float NoseDoorFwdOpenDeg = 85f;
        private const float NoseDoorAftOpenDeg = 95f;
        private const float MainDoorFwdOpenDeg = 85f;
        private const float MainDoorInOpenDeg = 90f;

        private Transform _noseUpperStrut, _noseLowerPiston, _noseTorqueLink, _noseDragBrace, _noseWheel;
        private Transform _noseDoorForward, _noseDoorAft;
        private Quaternion _noseUpperRestRot, _nosePistonRestRot, _noseTorqueRestRot, _noseDragRestRot, _noseWheelRestRot;
        private Quaternion _noseDoorFwdRestRot, _noseDoorAftRestRot;
        private Vector3 _nosePistonRestPos, _nosePistonUpAxisLocal, _nosePistonSteerAxisLocal, _noseWheelSpinAxisLocal;
        private Vector3 _noseRetractAxisLocal, _noseDragFoldAxisLocal, _noseDoorFwdOpenAxis, _noseDoorAftOpenAxis;

        // Retractable Main Gear & Bay Doors (Retracts FORWARD + 90-deg Main-Wheel Twist)
        private Transform _mainUpperStrutL, _mainLowerPistonL, _mainSideBraceL, _mainWheelL, _mainDoorFwdL, _mainDoorInL;
        private Transform _mainUpperStrutR, _mainLowerPistonR, _mainSideBraceR, _mainWheelR, _mainDoorFwdR, _mainDoorInR;
        private Quaternion _mainUpperRestRotL, _mainPistonRestRotL, _mainBraceRestRotL, _mainWheelRestRotL, _mainDoorFwdRestRotL, _mainDoorInRestRotL;
        private Quaternion _mainUpperRestRotR, _mainPistonRestRotR, _mainBraceRestRotR, _mainWheelRestRotR, _mainDoorFwdRestRotR, _mainDoorInRestRotR;
        private Vector3 _mainPistonRestPosL, _mainPistonUpAxisL, _mainPistonTwistAxisL, _mainWheelSpinAxisL, _mainRetractAxisL, _mainBraceFoldAxisL, _mainDoorFwdOpenAxisL, _mainDoorInOpenAxisL;
        private Vector3 _mainPistonRestPosR, _mainPistonUpAxisR, _mainPistonTwistAxisR, _mainWheelSpinAxisR, _mainRetractAxisR, _mainBraceFoldAxisR, _mainDoorFwdOpenAxisR, _mainDoorInOpenAxisR;

        // Read-only donor landing gear / wheel / engine references
        private LandingGear _donorNoseGear, _donorMainGearL, _donorMainGearR;
        private Transform _donorNoseUnsprung, _donorMainUnsprungL, _donorMainUnsprungR;
        private float _initNoseUnsprungLocalY, _initMainUnsprungLocalYL, _initMainUnsprungLocalYR;
        private float _noseWheelForwardSign = 1f, _mainWheelForwardSign = 1f;
        private WheelCollider _wcNose, _wcMainL, _wcMainR;
        private F15PITwinEngineSync _engineSync;
        private Turbojet _engineL, _engineR;

        private static readonly FieldInfo FiCompDist = typeof(LandingGear).GetField("compressionDistance", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiHit = typeof(LandingGear).GetField("hit", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiSteerAngle = typeof(LandingGear).GetField("steeringAngle", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiWheelSpeed = typeof(LandingGear).GetField("wheelSpeed", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiFoldAmount = typeof(LandingGear).GetField("foldAmount", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiUnsprung = typeof(LandingGear).GetField("unsprung", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiCastPoint = typeof(LandingGear).GetField("castPoint", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiBraked = typeof(LandingGear).GetField("braked", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo FiBrakeStrength = typeof(LandingGear).GetField("brakeStrength", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        private float _nosePistonParentScale = 1f;
        private float _mainPistonParentScaleL = 1f;
        private float _mainPistonParentScaleR = 1f;

        private ControlInputs _inputs;
        private float _gearRetractProgress;
        private float _flapSmoothDeg;
        private float _steerSmoothDeg;
        private float _noseWheelAngleDeg;
        private float _mainWheelAngleDegL;
        private float _mainWheelAngleDegR;
        private float _spawnTime = -1f;
        private bool _spawnGroundLockEligible;
        private bool _parkingBrakeEngaged;
        private bool _bound;

        public float noseWheelRadius = 0.250f;
        public float mainWheelRadius = 0.430f;
        public float noseGroundContactOffset = 0.008f;
        public float mainGroundContactOffset = 0.010f;
        [SerializeField] private float _restNoseTireBottomLocalY;
        [SerializeField] private float _restMainTireBottomLocalYL;
        [SerializeField] private float _restMainTireBottomLocalYR;
        [SerializeField] private bool _hasRestTireBottoms;

        private static Vector3 GetMeshCenterWorld(Transform tr)
        {
            if (tr == null) return Vector3.zero;
            MeshFilter mf = tr.GetComponent<MeshFilter>();
            if (mf != null && mf.sharedMesh != null)
                return tr.TransformPoint(mf.sharedMesh.bounds.center);
            Renderer r = tr.GetComponent<Renderer>();
            if (r != null && tr.gameObject.activeInHierarchy)
                return r.bounds.center;
            return tr.position;
        }

        private static Vector3 GetMeshTrailingEdgeWorld(Transform tr, Transform prefabT)
        {
            if (tr == null) return Vector3.zero;
            MeshFilter mf = tr.GetComponent<MeshFilter>();
            if (mf != null && mf.sharedMesh != null && mf.sharedMesh.vertexCount > 0)
            {
                Vector3[] verts = mf.sharedMesh.vertices;
                Vector3 aftWorld = tr.TransformPoint(mf.sharedMesh.bounds.center);
                float minZ = float.MaxValue;
                int step = Mathf.Max(1, verts.Length / 256);
                for (int i = 0; i < verts.Length; i += step)
                {
                    Vector3 wp = tr.TransformPoint(verts[i]);
                    float pz = prefabT.InverseTransformPoint(wp).z;
                    if (pz < minZ) { minZ = pz; aftWorld = wp; }
                }
                return aftWorld;
            }
            return GetMeshCenterWorld(tr);
        }

        public void InitializeAndBind(GameObject prefab)
        {
            if (prefab == null || visualRoot == null) return;
            aircraft ??= prefab.GetComponent<Aircraft>();
            _engineSync = prefab.GetComponent<F15PITwinEngineSync>();

            BindControlSurfaces(prefab);
            BindAirbrake(prefab);
            BindIntakeRamps(prefab);
            BindExhaustNozzles(prefab);
            BindGearVisuals(prefab);
            BindCanopy(prefab);
            FindDonorGears(prefab);
            RefreshEngineRefs();
            _bound = true;
        }

        private void Awake()
        {
            aircraft ??= GetComponent<Aircraft>();
            _engineSync ??= GetComponent<F15PITwinEngineSync>();
            if (aircraft != null)
            {
                _inputs = aircraft.GetInputs();
                aircraft.onInitialize += OnAircraftInit;
            }
            if (!_bound && visualRoot != null)
                InitializeAndBind(gameObject);
            else
                FindDonorGears(gameObject);

            RefreshEngineRefs();
            _gearRetractProgress = 0f;
            ForceClosedCanopyPose();
            ApplyGearVisualPose(0f, 0f, 0f, 0f, 0f);
        }

        private void OnEnable()
        {
            ApplyCanopyPose(_canopyCurrentDeg);
            ApplyGearVisualPose(_gearRetractProgress, 0f, 0f, 0f, 0f);
        }

        private void Start()
        {
            if (_spawnTime < 0f) _spawnTime = Time.timeSinceLevelLoad;
            RefreshEngineRefs();
            InitGroundSpawnState();
            ApplyCanopyPose(_canopyCurrentDeg);
            ApplyGearVisualPose(_gearRetractProgress, 0f, 0f, 0f, 0f);
        }

        private void OnAircraftInit()
        {
            if (_spawnTime < 0f) _spawnTime = Time.timeSinceLevelLoad;
            _inputs = aircraft != null ? aircraft.GetInputs() : null;
            if (aircraft != null) Plugin.ApplyPeregrineCenterOfMass(aircraft);
            RefreshEngineRefs();
            bool airborne = InitGroundSpawnState();
            _gearRetractProgress = airborne ? 1f : 0f;
            if (airborne) ForceClosedCanopyPose();
            else ApplyCanopyPose(_canopyCurrentDeg);
            ApplyGearVisualPose(_gearRetractProgress, 0f, 0f, 0f, 0f);
        }

        private bool InitGroundSpawnState()
        {
            if (aircraft == null) return false;
            float airThreshY = (aircraft.definition != null ? aircraft.definition.spawnOffset.y : 2.30f) + 1.50f;
            bool airborne = aircraft.NetworkspawningHangar == null &&
                            (aircraft.radarAlt > airThreshY || aircraft.startingVelocity.sqrMagnitude > 4.0f);
            _spawnGroundLockEligible = !airborne;
            if (!airborne)
            {
                Plugin.ResetGroundSpawnVelocity(aircraft);
                SetMainWheelBrakes(engage: true, manualBrakeStrength: 1f);
                _parkingBrakeEngaged = true;
            }
            return airborne;
        }

        private void RefreshEngineRefs()
        {
            if (_engineSync == null) _engineSync = GetComponent<F15PITwinEngineSync>();
            if (_engineSync != null)
            {
                _engineL = _engineSync.engineL;
                _engineR = _engineSync.engineR;
            }
            if (_engineL == null || _engineR == null)
            {
                Turbojet[] tjs = GetComponentsInChildren<Turbojet>(true);
                if (tjs.Length > 0 && _engineL == null) _engineL = tjs[0];
                if (tjs.Length > 1 && _engineR == null) _engineR = tjs[1];
            }
        }

        private void BindControlSurfaces(GameObject prefab)
        {
            _surfaces.Clear();

            // 1. All-Moving Horizontal Stabilators (DFBW collective -32 deg TE up / +15 deg TE down + differential roll)
            AddSurface("Stabilator_L", prefab, pitchGain: -32f, rollGain: -14f, yawGain: 0f, minAngle: -15f, maxAngle: 32f, useOwnLocalX: false);
            AddSurface("Stabilator_R", prefab, pitchGain: -32f, rollGain:  14f, yawGain: 0f, minAngle: -15f, maxAngle: 32f, useOwnLocalX: false);

            // 2. Outboard Wing Ailerons (active DFBW differential roll around swept wing TE hinge)
            AddSurface("Aileron_L", prefab, pitchGain: 0f, rollGain: -26f, yawGain: 0f, minAngle: -28f, maxAngle: 28f, useOwnLocalX: true);
            AddSurface("Aileron_R", prefab, pitchGain: 0f, rollGain:  26f, yawGain: 0f, minAngle: -28f, maxAngle: 28f, useOwnLocalX: true);

            // 3. Inboard Wing Flaps / Active Flaperon Coupling (0 deg cruise + active roll mix; -15 deg takeoff; -30 deg landing)
            AddSurface("Flap_L", prefab, pitchGain: 0f, rollGain: -8f, yawGain: 0f, minAngle: -32f, maxAngle: 12f, useOwnLocalX: false, isFlap: true);
            AddSurface("Flap_R", prefab, pitchGain: 0f, rollGain:  8f, yawGain: 0f, minAngle: -32f, maxAngle: 12f, useOwnLocalX: false, isFlap: true);

            // 4. Twin Vertical Rudders (pure yaw around 13.4-deg swept vertical hinge axis = local Z; zero pitch/ruddervator mix!)
            AddRudderSurface("Rudder_L", prefab);
            AddRudderSurface("Rudder_R", prefab);
        }

        private void AddSurface(
            string name,
            GameObject prefab,
            float pitchGain,
            float rollGain,
            float yawGain,
            float minAngle,
            float maxAngle,
            bool useOwnLocalX,
            bool isFlap = false)
        {
            Transform tr = Plugin.FindChildRecursive(visualRoot, name);
            if (tr == null) return;
            Vector3 localAxis = useOwnLocalX ? Vector3.right : tr.InverseTransformDirection(prefab.transform.right).normalized;
            Vector3 trailOff = tr.InverseTransformPoint(GetMeshTrailingEdgeWorld(tr, prefab.transform));
            if (trailOff.sqrMagnitude < 1e-6f)
                trailOff = tr.InverseTransformPoint(GetMeshCenterWorld(tr));
            Vector3 moveDirWorld = tr.TransformDirection(Vector3.Cross(localAxis, trailOff));
            // +deg rotates trailing edge UP (+prefab.transform.up); -deg rotates trailing edge DOWN
            if (Vector3.Dot(moveDirWorld, prefab.transform.up) < 0f)
                localAxis = -localAxis;

            _surfaces.Add(new SurfaceSpec
            {
                tr = tr,
                restLocalRot = tr.localRotation,
                hingeLocalAxis = localAxis.normalized,
                pitchGain = pitchGain,
                rollGain = rollGain,
                yawGain = yawGain,
                minAngle = minAngle,
                maxAngle = maxAngle,
                isFlap = isFlap
            });
        }

        private void AddRudderSurface(string name, GameObject prefab)
        {
            Transform rud = Plugin.FindChildRecursive(visualRoot, name);
            if (rud == null) return;
            // Local Z is aligned along the 13.4-deg swept vertical fin hinge line
            Vector3 localAxis = Vector3.forward;
            Vector3 trailOff = rud.InverseTransformPoint(GetMeshTrailingEdgeWorld(rud, prefab.transform));
            if (trailOff.sqrMagnitude < 1e-6f) trailOff = Vector3.left;
            Vector3 moveDirWorld = rud.TransformDirection(Vector3.Cross(localAxis, trailOff));
            // +deg yaw command (+yawInput = yaw right) pushes rudder trailing edge RIGHT (+prefab.transform.right)
            if (Vector3.Dot(moveDirWorld, prefab.transform.right) < 0f)
                localAxis = -localAxis;

            _surfaces.Add(new SurfaceSpec
            {
                tr = rud,
                restLocalRot = rud.localRotation,
                hingeLocalAxis = localAxis.normalized,
                yawGain = 26f,
                minAngle = -28f,
                maxAngle = 28f,
                isRudder = true
            });
        }

        private void BindAirbrake(GameObject prefab)
        {
            _airbrakeDorsal = Plugin.FindChildRecursive(visualRoot, "Airbrake_Dorsal");
            if (_airbrakeDorsal == null) return;

            _airbrakeRestRot = _airbrakeDorsal.localRotation;
            Vector3 localAxis = _airbrakeDorsal.InverseTransformDirection(prefab.transform.right).normalized;
            Vector3 aftOff = _airbrakeDorsal.InverseTransformPoint(GetMeshTrailingEdgeWorld(_airbrakeDorsal, prefab.transform));
            if (aftOff.sqrMagnitude < 1e-6f)
                aftOff = _airbrakeDorsal.InverseTransformPoint(GetMeshCenterWorld(_airbrakeDorsal));
            Vector3 liftDirWorld = _airbrakeDorsal.TransformDirection(Vector3.Cross(localAxis, aftOff));
            if (Vector3.Dot(liftDirWorld, prefab.transform.up) < 0f)
                localAxis = -localAxis;
            _airbrakeOpenAxisLocal = localAxis.normalized;
            _airbrakeCurrentDeg = 0f;
        }

        private void BindIntakeRamps(GameObject prefab)
        {
            BindSingleRamp(Plugin.FindChildRecursive(visualRoot, "Intake_Ramp_L"), prefab, out _intakeRampL, out _rampRestRotL, out _rampDownAxisL);
            BindSingleRamp(Plugin.FindChildRecursive(visualRoot, "Intake_Ramp_R"), prefab, out _intakeRampR, out _rampRestRotR, out _rampDownAxisR);
            _rampCurrentDeg = 0f;
        }

        private static void BindSingleRamp(Transform ramp, GameObject prefab, out Transform outTr, out Quaternion restRot, out Vector3 downAxis)
        {
            outTr = ramp;
            restRot = Quaternion.identity;
            downAxis = Vector3.right;
            if (ramp == null) return;

            restRot = ramp.localRotation;
            Vector3 axis = ramp.InverseTransformDirection(prefab.transform.right).normalized;
            Vector3 aftOff = ramp.InverseTransformPoint(GetMeshTrailingEdgeWorld(ramp, prefab.transform));
            if (aftOff.sqrMagnitude < 1e-6f)
                aftOff = ramp.InverseTransformPoint(GetMeshCenterWorld(ramp));
            Vector3 moveDirWorld = ramp.TransformDirection(Vector3.Cross(axis, aftOff));
            // Positive ramp angle depresses aft edge DOWNWARD (-prefab.transform.up) to manage supersonic oblique shock
            if (Vector3.Dot(moveDirWorld, -prefab.transform.up) < 0f)
                axis = -axis;
            downAxis = axis.normalized;
        }

        private void BindExhaustNozzles(GameObject prefab)
        {
            BindNozzlePetals(Plugin.FindChildRecursive(visualRoot, "Nozzle_L"), prefab, _petalsL);
            BindNozzlePetals(Plugin.FindChildRecursive(visualRoot, "Nozzle_R"), prefab, _petalsR);
            _nozzleAngleL = 0f;
            _nozzleAngleR = 0f;
        }

        private static void BindNozzlePetals(Transform nozzle, GameObject prefab, List<PetalSpec> targetList)
        {
            targetList.Clear();
            if (nozzle == null || prefab == null) return;

            Vector3 thrustAxisWorld = -prefab.transform.forward;
            for (int i = 0; i < nozzle.childCount; i++)
            {
                Transform petal = nozzle.GetChild(i);
                if (petal == null || petal.name.IndexOf("Petal", StringComparison.OrdinalIgnoreCase) < 0)
                    continue;

                Vector3 radDirWorld = petal.position - nozzle.position;
                radDirWorld = Vector3.ProjectOnPlane(radDirWorld, thrustAxisWorld);
                if (radDirWorld.sqrMagnitude < 1e-6f) continue;
                radDirWorld.Normalize();

                Vector3 tangentWorld = Vector3.Cross(thrustAxisWorld, radDirWorld).normalized;
                Vector3 hingeLocal = petal.InverseTransformDirection(tangentWorld).normalized;
                Vector3 aftTipLocal = petal.InverseTransformPoint(GetMeshTrailingEdgeWorld(petal, prefab.transform));
                if (aftTipLocal.sqrMagnitude < 1e-6f)
                    aftTipLocal = petal.InverseTransformPoint(GetMeshCenterWorld(petal));
                Vector3 moveDirWorld = petal.TransformDirection(Vector3.Cross(hingeLocal, aftTipLocal));
                // Positive angle flares petal radially OUTWARD (wider nozzle exit); negative angle constricts INWARD
                if (Vector3.Dot(moveDirWorld, radDirWorld) < 0f)
                    hingeLocal = -hingeLocal;

                targetList.Add(new PetalSpec
                {
                    tr = petal,
                    restLocalRot = petal.localRotation,
                    flareOutAxisLocal = hingeLocal.normalized
                });
            }
        }

        private static Vector3 OrientAxisByTestRotation(Transform tr, Vector3 unitAxisLocal, Vector3 localTestOffset, Vector3 desiredMoveWorld)
        {
            if (tr == null) return unitAxisLocal.normalized;
            Vector3 movedPos = tr.TransformPoint(Quaternion.AngleAxis(12f, unitAxisLocal) * localTestOffset);
            Vector3 moveDirWorld = movedPos - tr.TransformPoint(localTestOffset);
            if (Vector3.Dot(moveDirWorld, desiredMoveWorld) < 0f)
                unitAxisLocal = -unitAxisLocal;
            return unitAxisLocal.normalized;
        }

        private void BindGearVisuals(GameObject prefab)
        {
            // 1. Nose Gear (Retracts FORWARD +Z in Unity)
            _noseUpperStrut = Plugin.FindChildRecursive(visualRoot, "Gear_Nose_UpperStrut");
            _noseLowerPiston = Plugin.FindChildRecursive(visualRoot, "Gear_Nose_LowerPiston");
            _noseTorqueLink = Plugin.FindChildRecursive(visualRoot, "Gear_Nose_TorqueLink");
            _noseDragBrace = Plugin.FindChildRecursive(visualRoot, "Gear_Nose_DragBrace");
            _noseWheel = Plugin.FindChildRecursive(visualRoot, "Wheel_Nose");
            _noseDoorForward = Plugin.FindChildRecursive(visualRoot, "GearDoor_Nose_Forward");
            _noseDoorAft = Plugin.FindChildRecursive(visualRoot, "GearDoor_Nose_Aft");

            if (_noseUpperStrut != null)
            {
                _noseUpperRestRot = _noseUpperStrut.localRotation;
                Vector3 axis = _noseUpperStrut.InverseTransformDirection(prefab.transform.right).normalized;
                Vector3 wheelOff = _noseWheel != null
                    ? _noseUpperStrut.InverseTransformPoint(_noseWheel.position)
                    : _noseUpperStrut.InverseTransformPoint(GetMeshCenterWorld(_noseUpperStrut));
                _noseRetractAxisLocal = OrientAxisByTestRotation(_noseUpperStrut, axis, wheelOff, prefab.transform.forward);
            }
            if (_noseLowerPiston != null)
            {
                _nosePistonRestPos = _noseLowerPiston.localPosition;
                _nosePistonRestRot = _noseLowerPiston.localRotation;
                _nosePistonParentScale = _noseLowerPiston.parent != null ? Mathf.Max(0.01f, Mathf.Abs(_noseLowerPiston.parent.lossyScale.y)) : 1f;
                _nosePistonUpAxisLocal = _noseLowerPiston.parent != null
                    ? _noseLowerPiston.parent.InverseTransformDirection(prefab.transform.up).normalized
                    : Vector3.up;
                _nosePistonSteerAxisLocal = _noseLowerPiston.InverseTransformDirection(prefab.transform.up).normalized;
            }
            if (_noseTorqueLink != null) _noseTorqueRestRot = _noseTorqueLink.localRotation;
            if (_noseDragBrace != null)
            {
                _noseDragRestRot = _noseDragBrace.localRotation;
                Vector3 axis = _noseDragBrace.InverseTransformDirection(prefab.transform.right).normalized;
                Vector3 centerOff = _noseDragBrace.InverseTransformPoint(GetMeshCenterWorld(_noseDragBrace));
                _noseDragFoldAxisLocal = OrientAxisByTestRotation(_noseDragBrace, axis, centerOff, prefab.transform.up);
            }
            if (_noseWheel != null)
            {
                _noseWheelRestRot = _noseWheel.localRotation;
                _noseWheelSpinAxisLocal = _noseWheel.InverseTransformDirection(prefab.transform.right).normalized;
            }
            if (_noseDoorForward != null)
            {
                _noseDoorFwdRestRot = _noseDoorForward.localRotation;
                // Door pivot & local +Y (Blender local Y -> Unity local Vector3.up) lie strictly along the left hinge edge.
                Vector3 centerOff = _noseDoorForward.InverseTransformPoint(GetMeshCenterWorld(_noseDoorForward));
                Vector3 openTarget = (-prefab.transform.up - prefab.transform.right * 0.25f).normalized;
                _noseDoorFwdOpenAxis = OrientAxisByTestRotation(_noseDoorForward, Vector3.up, centerOff, openTarget);
            }
            if (_noseDoorAft != null)
            {
                _noseDoorAftRestRot = _noseDoorAft.localRotation;
                // Door pivot & local +X (Vector3.right) lie strictly along the transverse aft hinge edge; rest pose is flush closed.
                Vector3 centerOff = _noseDoorAft.InverseTransformPoint(GetMeshCenterWorld(_noseDoorAft));
                Vector3 openTarget = (-prefab.transform.up - prefab.transform.forward * 0.35f).normalized;
                _noseDoorAftOpenAxis = OrientAxisByTestRotation(_noseDoorAft, Vector3.right, centerOff, openTarget);
            }

            // 2. Left & Right Main Gear (Forward-retracting upper struts + 90-deg twisted lower oleo/wheel + sequenced doors)
            BindSingleMainGear(
                prefab, -1f,
                "Gear_Main_L_UpperStrut", "Gear_Main_L_LowerPiston", "Gear_Main_L_SideBrace",
                "Wheel_Main_L", "GearDoor_Main_L_Forward", "GearDoor_Main_L_Inboard",
                out _mainUpperStrutL, out _mainLowerPistonL, out _mainSideBraceL,
                out _mainWheelL, out _mainDoorFwdL, out _mainDoorInL,
                out _mainUpperRestRotL, out _mainPistonRestRotL, out _mainBraceRestRotL,
                out _mainWheelRestRotL, out _mainDoorFwdRestRotL, out _mainDoorInRestRotL,
                out _mainPistonRestPosL, out _mainPistonUpAxisL, out _mainPistonTwistAxisL, out _mainWheelSpinAxisL,
                out _mainRetractAxisL, out _mainBraceFoldAxisL, out _mainDoorFwdOpenAxisL, out _mainDoorInOpenAxisL,
                out _mainPistonParentScaleL);

            BindSingleMainGear(
                prefab, +1f,
                "Gear_Main_R_UpperStrut", "Gear_Main_R_LowerPiston", "Gear_Main_R_SideBrace",
                "Wheel_Main_R", "GearDoor_Main_R_Forward", "GearDoor_Main_R_Inboard",
                out _mainUpperStrutR, out _mainLowerPistonR, out _mainSideBraceR,
                out _mainWheelR, out _mainDoorFwdR, out _mainDoorInR,
                out _mainUpperRestRotR, out _mainPistonRestRotR, out _mainBraceRestRotR,
                out _mainWheelRestRotR, out _mainDoorFwdRestRotR, out _mainDoorInRestRotR,
                out _mainPistonRestPosR, out _mainPistonUpAxisR, out _mainPistonTwistAxisR, out _mainWheelSpinAxisR,
                out _mainRetractAxisR, out _mainBraceFoldAxisR, out _mainDoorFwdOpenAxisR, out _mainDoorInOpenAxisR,
                out _mainPistonParentScaleR);

            bool hasNose = TryGetMeshMinYInSpace(_noseWheel, prefab.transform, out _restNoseTireBottomLocalY);
            bool hasL = TryGetMeshMinYInSpace(_mainWheelL, prefab.transform, out _restMainTireBottomLocalYL);
            bool hasR = TryGetMeshMinYInSpace(_mainWheelR, prefab.transform, out _restMainTireBottomLocalYR);
            _hasRestTireBottoms = hasNose && hasL && hasR;

            Plugin.Log?.LogInfo(
                $"[F15PI GearDoors] Flush closed rest poses | " +
                $"Nose_Fwd closed={_noseDoorFwdRestRot.eulerAngles:F2} open={NoseDoorFwdOpenDeg:F0}deg axis={_noseDoorFwdOpenAxis:F2} | " +
                $"Nose_Aft closed={_noseDoorAftRestRot.eulerAngles:F2} open={NoseDoorAftOpenDeg:F0}deg axis={_noseDoorAftOpenAxis:F2} | " +
                $"Main_L_In closed={_mainDoorInRestRotL.eulerAngles:F2} open={MainDoorInOpenDeg:F0}deg axis={_mainDoorInOpenAxisL:F2} | " +
                $"Main_R_In closed={_mainDoorInRestRotR.eulerAngles:F2} open={MainDoorInOpenDeg:F0}deg axis={_mainDoorInOpenAxisR:F2}.");
        }

        private void BindSingleMainGear(
            GameObject prefab,
            float sideSign,
            string upperName, string pistonName, string braceName,
            string wheelName, string doorFwdName, string doorInName,
            out Transform upper, out Transform piston, out Transform brace,
            out Transform wheel, out Transform doorFwd, out Transform doorIn,
            out Quaternion upperRest, out Quaternion pistonRest, out Quaternion braceRest,
            out Quaternion wheelRest, out Quaternion doorFwdRest, out Quaternion doorInRest,
            out Vector3 pistonRestPos, out Vector3 pistonUpAxis, out Vector3 pistonTwistAxis, out Vector3 wheelSpinAxis,
            out Vector3 retractAxis, out Vector3 braceFoldAxis, out Vector3 doorFwdOpenAxis, out Vector3 doorInOpenAxis,
            out float pistonParentScale)
        {
            upper = Plugin.FindChildRecursive(visualRoot, upperName);
            piston = Plugin.FindChildRecursive(visualRoot, pistonName);
            brace = Plugin.FindChildRecursive(visualRoot, braceName);
            wheel = Plugin.FindChildRecursive(visualRoot, wheelName);
            doorFwd = Plugin.FindChildRecursive(visualRoot, doorFwdName);
            doorIn = Plugin.FindChildRecursive(visualRoot, doorInName);

            upperRest = pistonRest = braceRest = wheelRest = doorFwdRest = doorInRest = Quaternion.identity;
            pistonRestPos = Vector3.zero;
            pistonUpAxis = Vector3.up;
            pistonTwistAxis = Vector3.forward;
            wheelSpinAxis = Vector3.right;
            retractAxis = Vector3.right;
            braceFoldAxis = Vector3.forward;
            doorFwdOpenAxis = Vector3.up;
            doorInOpenAxis = Vector3.up;
            pistonParentScale = 1f;

            if (upper != null)
            {
                upperRest = upper.localRotation;
                Vector3 axis = upper.InverseTransformDirection(prefab.transform.right).normalized;
                Vector3 wheelOff = wheel != null
                    ? upper.InverseTransformPoint(wheel.position)
                    : upper.InverseTransformPoint(GetMeshCenterWorld(upper));
                retractAxis = OrientAxisByTestRotation(upper, axis, wheelOff, prefab.transform.forward);
            }
            if (piston != null)
            {
                pistonRestPos = piston.localPosition;
                pistonRest = piston.localRotation;
                pistonParentScale = piston.parent != null ? Mathf.Max(0.01f, Mathf.Abs(piston.parent.lossyScale.y)) : 1f;
                pistonUpAxis = piston.parent != null
                    ? piston.parent.InverseTransformDirection(prefab.transform.up).normalized
                    : Vector3.up;

                Vector3 tAxis = piston.InverseTransformDirection(prefab.transform.up).normalized;
                if (wheel != null)
                {
                    Vector3 wheelOff = piston.InverseTransformPoint(wheel.position);
                    tAxis = OrientAxisByTestRotation(piston, tAxis, wheelOff, -prefab.transform.forward);
                }
                pistonTwistAxis = tAxis.normalized;
            }
            if (brace != null)
            {
                braceRest = brace.localRotation;
                Vector3 axis = brace.InverseTransformDirection(prefab.transform.forward).normalized;
                Vector3 centerOff = brace.InverseTransformPoint(GetMeshCenterWorld(brace));
                braceFoldAxis = OrientAxisByTestRotation(brace, axis, centerOff, prefab.transform.up);
            }
            if (wheel != null)
            {
                wheelRest = wheel.localRotation;
                wheelSpinAxis = wheel.InverseTransformDirection(prefab.transform.right).normalized;
            }
            if (doorFwd != null)
            {
                doorFwdRest = doorFwd.localRotation;
                // Door pivot & local +Y (Blender local Y -> Unity local Vector3.up) lie strictly along the swept outboard hinge edge.
                Vector3 centerOff = doorFwd.InverseTransformPoint(GetMeshCenterWorld(doorFwd));
                Vector3 openTarget = (-prefab.transform.up + sideSign * prefab.transform.right * 0.15f).normalized;
                doorFwdOpenAxis = OrientAxisByTestRotation(doorFwd, Vector3.up, centerOff, openTarget);
            }
            if (doorIn != null)
            {
                doorInRest = doorIn.localRotation;
                // Door pivot & local +Y (Blender local Y -> Unity local Vector3.up) lie strictly along the swept inboard hinge edge.
                Vector3 centerOff = doorIn.InverseTransformPoint(GetMeshCenterWorld(doorIn));
                Vector3 openTarget = (-prefab.transform.up - sideSign * prefab.transform.right * 0.15f).normalized;
                doorInOpenAxis = OrientAxisByTestRotation(doorIn, Vector3.up, centerOff, openTarget);
            }
        }

        private static bool TryGetMeshMinYInSpace(Transform tr, Transform spaceT, out float minY)
        {
            minY = 0f;
            if (tr == null || spaceT == null) return false;
            MeshFilter mf = tr.GetComponent<MeshFilter>();
            if (mf == null || mf.sharedMesh == null) return false;
            Bounds mb = mf.sharedMesh.bounds;
            Vector3 c = mb.center;
            Vector3 e = mb.extents;
            float best = float.MaxValue;
            for (int sx = -1; sx <= 1; sx += 2)
                for (int sy = -1; sy <= 1; sy += 2)
                    for (int sz = -1; sz <= 1; sz += 2)
                    {
                        float py = spaceT.InverseTransformPoint(tr.TransformPoint(c + new Vector3(e.x * sx, e.y * sy, e.z * sz))).y;
                        if (py < best) best = py;
                    }
            minY = best;
            return best < float.MaxValue * 0.5f;
        }

        private void BindCanopy(GameObject prefab)
        {
            _canopyTransform = visualRoot != null
                ? Plugin.FindChildRecursive(visualRoot, "Canopy_Main_Assembly")
                  ?? Plugin.FindChildRecursive(visualRoot, "Object_6")
                  ?? Plugin.FindChildRecursive(visualRoot, "F-15E-canopy_1")
                : null;
            _canopyJettisoned = false;
            _canopyMenuOrHangarOpen = false;
            _canopyGroundBailoutOpen = false;
            _canopyCurrentDeg = 0f;
            _canopyTargetDeg = 0f;

            if (_canopyTransform == null) return;

            _canopyClosedLocalPos = _canopyTransform.localPosition;
            _canopyClosedLocalRot = _canopyTransform.localRotation;
            _hasClosedCanopyPose = true;

            Vector3 rawRight = _canopyTransform.InverseTransformDirection(prefab.transform.right).normalized;
            Vector3 frontBowLocal = _canopyTransform.InverseTransformPoint(prefab.transform.TransformPoint(new Vector3(0f, 3.30f, 5.20f)));
            _canopyOpenAxisLocal = OrientAxisByTestRotation(_canopyTransform, rawRight, frontBowLocal, prefab.transform.up);

            var glassList = new List<Renderer>();
            foreach (Renderer r in _canopyTransform.GetComponentsInChildren<Renderer>(true))
                if (r != null) glassList.Add(r);

            Canopy[] donorCanopies = prefab.GetComponentsInChildren<Canopy>(true);
            for (int i = 0; i < donorCanopies.Length; i++)
            {
                Canopy dc = donorCanopies[i];
                if (dc == null) continue;
                try
                {
                    if (_canopyEjectSound == null && FiCanopyEjectSound?.GetValue(dc) is AudioClip clip && clip != null)
                        _canopyEjectSound = clip;
                    if (FiCanopyHinges != null)
                    {
                        Type elemType = FiCanopyHinges.FieldType.GetElementType();
                        if (elemType != null)
                            FiCanopyHinges.SetValue(dc, Array.CreateInstance(elemType, 0));
                    }
                    dc.ejectionTransform = null;
                    if (i == 0)
                    {
                        FiCanopyGlassRenderers?.SetValue(dc, glassList.ToArray());
                        if (FiCanopyEjectForce != null)
                            FiCanopyEjectForce.SetValue(dc, new Vector3(0f, 220f, -75f));
                    }
                }
                catch { }
            }
        }

        private void ApplyCanopyPose(float openDeg)
        {
            if (_canopyJettisoned || _canopyTransform == null || !_hasClosedCanopyPose) return;
            _canopyTransform.localPosition = _canopyClosedLocalPos;
            _canopyTransform.localRotation = _canopyClosedLocalRot * Quaternion.AngleAxis(Mathf.Clamp(openDeg, 0f, CanopyOpenMaxDeg), _canopyOpenAxisLocal);
        }

        public void ForceClosedCanopyPose()
        {
            _canopyJettisoned = false;
            _canopyMenuOrHangarOpen = false;
            _canopyGroundBailoutOpen = false;
            _canopyCurrentDeg = 0f;
            _canopyTargetDeg = 0f;
            ApplyCanopyPose(0f);
        }

        public void TriggerMenuOrHangarCanopyOpen()
        {
            if (_canopyJettisoned || _canopyTransform == null || !_hasClosedCanopyPose) return;
            _canopyMenuOrHangarOpen = true;
            _canopyTargetDeg = CanopyOpenMaxDeg;
        }

        public void TriggerGroundCanopyOpen() => TriggerMenuOrHangarCanopyOpen();

        public void TriggerGroundBailoutCanopyOpen()
        {
            if (_canopyJettisoned || _canopyTransform == null || !_hasClosedCanopyPose) return;
            _canopyGroundBailoutOpen = true;
            _canopyMenuOrHangarOpen = true;
            _canopyTargetDeg = CanopyOpenMaxDeg;
        }

        public bool IsSlowOrStationaryGroundBailout()
        {
            if (aircraft == null) return false;
            if (aircraft.speed > SlowGroundBailoutMaxSpeedMs) return false;
            if (aircraft.IsLanded()) return true;
            bool gearGrounded = IsGearGrounded(_donorNoseGear, _wcNose) ||
                                IsGearGrounded(_donorMainGearL, _wcMainL) ||
                                IsGearGrounded(_donorMainGearR, _wcMainR);
            return gearGrounded && aircraft.radarAlt < 4.5f;
        }

        public void TriggerAirborneCanopyJettison()
        {
            if (_canopyJettisoned || _canopyTransform == null) return;
            _canopyJettisoned = true;
            _canopyMenuOrHangarOpen = false;
            _canopyGroundBailoutOpen = false;

            Transform acT = aircraft != null ? aircraft.transform : transform;
            Vector3 detachVel = (aircraft != null && aircraft.rb != null)
                ? aircraft.rb.GetPointVelocity(_canopyTransform.position)
                : Vector3.zero;

            _canopyTransform.SetParent(null, true);

            MeshFilter mf = _canopyTransform.GetComponent<MeshFilter>();
            MeshCollider mc = _canopyTransform.GetComponent<MeshCollider>() ?? _canopyTransform.gameObject.AddComponent<MeshCollider>();
            if (mf != null && mf.sharedMesh != null)
                mc.sharedMesh = mf.sharedMesh;
            mc.convex = true;
            mc.enabled = true;

            Rigidbody crb = _canopyTransform.GetComponent<Rigidbody>() ?? _canopyTransform.gameObject.AddComponent<Rigidbody>();
            crb.mass = 95f;
            crb.drag = 0.08f;
            crb.angularDrag = 0.02f;
            crb.interpolation = RigidbodyInterpolation.Interpolate;
            crb.velocity = detachVel;
            crb.AddForce(acT.up * 8.2f - acT.forward * 13.5f, ForceMode.VelocityChange);
            crb.AddTorque(-acT.right * 4.2f, ForceMode.VelocityChange);

            if (_canopyEjectSound != null)
            {
                AudioSource src = _canopyTransform.gameObject.AddComponent<AudioSource>();
                if (SoundManager.i != null)
                    src.outputAudioMixerGroup = SoundManager.i.EffectsMixer;
                src.bypassListenerEffects = true;
                src.clip = _canopyEjectSound;
                src.volume = 2f;
                src.dopplerLevel = 0f;
                src.minDistance = 50f;
                src.maxDistance = 1000f;
                src.spatialBlend = 1f;
                src.rolloffMode = AudioRolloffMode.Linear;
                src.Play();
            }

            UnityEngine.Object.Destroy(_canopyTransform.gameObject, 12f);
        }

        public void PrepareMidAirCanopyEject() => TriggerAirborneCanopyJettison();

        private void UpdateCanopy(float dt)
        {
            if (_canopyJettisoned || _canopyTransform == null || !_hasClosedCanopyPose) return;

            if (_canopyGroundBailoutOpen)
            {
                _canopyTargetDeg = CanopyOpenMaxDeg;
            }
            else if (aircraft != null && !aircraft.networked)
            {
                _canopyTargetDeg = (GameManager.gameState == GameState.Encyclopedia && !_canopyMenuOrHangarOpen)
                    ? 0f
                    : CanopyOpenMaxDeg;
            }
            else if (aircraft != null)
            {
                float throttle = _inputs != null ? Mathf.Clamp01(_inputs.throttle) : 0f;
                bool activeEngineOrFlight = aircraft.Ignition || throttle > 0.05f || aircraft.speed > 2.0f || !aircraft.IsLanded();
                if (!activeEngineOrFlight)
                {
                    _canopyTargetDeg = CanopyOpenMaxDeg;
                }
                else
                {
                    _canopyMenuOrHangarOpen = false;
                    _canopyTargetDeg = 0f;
                }
            }

            if (Mathf.Abs(_canopyCurrentDeg - _canopyTargetDeg) > 0.01f)
            {
                _canopyCurrentDeg = Mathf.MoveTowards(_canopyCurrentDeg, _canopyTargetDeg, CanopyOpenRateDegPerSec * dt);
                ApplyCanopyPose(_canopyCurrentDeg);
            }
        }

        private void FindDonorGears(GameObject rootGo)
        {
            _donorNoseGear = null; _donorMainGearL = null; _donorMainGearR = null;
            _donorNoseUnsprung = null; _donorMainUnsprungL = null; _donorMainUnsprungR = null;
            _wcNose = null; _wcMainL = null; _wcMainR = null;

            foreach (LandingGear lg in rootGo.GetComponentsInChildren<LandingGear>(true))
            {
                if (lg == null) continue;
                Transform refT = (FiCastPoint?.GetValue(lg) as Transform) ?? lg.transform;
                Vector3 loc = rootGo.transform.InverseTransformPoint(refT.position);
                Transform unsprungT = (FiUnsprung?.GetValue(lg) as GameObject)?.transform;
                float uLocalY = unsprungT != null ? rootGo.transform.InverseTransformPoint(unsprungT.position).y : 0f;
                float fwdSign = Vector3.Dot(lg.transform.forward, rootGo.transform.forward) >= 0f ? 1f : -1f;

                if (loc.z > 0.5f || lg.name.IndexOf("nose", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    _donorNoseGear = lg; _donorNoseUnsprung = unsprungT; _initNoseUnsprungLocalY = uLocalY; _noseWheelForwardSign = fwdSign;
                }
                else if (loc.x < 0f)
                {
                    _donorMainGearL = lg; _donorMainUnsprungL = unsprungT; _initMainUnsprungLocalYL = uLocalY; _mainWheelForwardSign = fwdSign;
                }
                else
                {
                    _donorMainGearR = lg; _donorMainUnsprungR = unsprungT; _initMainUnsprungLocalYR = uLocalY; _mainWheelForwardSign = fwdSign;
                }
            }

            foreach (WheelCollider wc in rootGo.GetComponentsInChildren<WheelCollider>(true))
            {
                if (wc == null) continue;
                Vector3 lp = rootGo.transform.InverseTransformPoint(wc.transform.position);
                if (lp.z > 0.5f || wc.name.IndexOf("nose", StringComparison.OrdinalIgnoreCase) >= 0) _wcNose = wc;
                else if (lp.x < 0f) _wcMainL = wc;
                else _wcMainR = wc;
            }
        }

        private void FixedUpdate()
        {
            if (!_bound || aircraft == null) return;
            if (aircraft.LocalSim && aircraft.rb != null)
            {
                Plugin.ApplyPeregrineCenterOfMass(aircraft);
                UpdateSpawnVelocityClampAndParkingBrakes();
            }
        }

        private void UpdateSpawnVelocityClampAndParkingBrakes()
        {
            if (aircraft == null || aircraft.rb == null) return;
            if (_spawnTime < 0f) InitGroundSpawnState();
            _inputs ??= aircraft.GetInputs();

            float sinceSpawn = Time.timeSinceLevelLoad - _spawnTime;
            bool gearDown = aircraft.gearState == LandingGear.GearState.LockedExtended ||
                            aircraft.gearState == LandingGear.GearState.Extending;
            bool grounded = gearDown &&
                            (IsGearGrounded(_donorMainGearL, _wcMainL) ||
                             IsGearGrounded(_donorMainGearR, _wcMainR) ||
                             IsGearGrounded(_donorNoseGear, _wcNose) ||
                             (_spawnGroundLockEligible && sinceSpawn < 1.0f && aircraft.radarAlt <= 1.2f));

            float throttle = _inputs != null ? _inputs.throttle : 0f;
            float manualBrake = _inputs != null ? Mathf.Clamp01(_inputs.brake) : 0f;
            bool idleThrottle = throttle <= 0.03f;

            Vector3 baseVel = aircraft.NetworkspawningHangar != null ? aircraft.NetworkspawningHangar.GetVelocity() : Vector3.zero;
            Vector3 relVel = aircraft.rb.velocity - baseVel;
            Vector3 horizVel = Vector3.ProjectOnPlane(relVel, Vector3.up);
            float horizSpd = horizVel.magnitude;

            // Clamp residual spawn / joint-creation impulse for the first 0.60 s while stationary & idle in a ground/hangar spawn
            if (_spawnGroundLockEligible && grounded && idleThrottle && sinceSpawn < 0.60f)
                Plugin.ResetGroundSpawnVelocity(aircraft);

            bool shouldEngageParkBrake = grounded && idleThrottle && ((_spawnGroundLockEligible && sinceSpawn < 4.5f) || horizSpd < 2.8f);
            if (shouldEngageParkBrake)
            {
                SetMainWheelBrakes(engage: true, manualBrakeStrength: 1.0f);
                _parkingBrakeEngaged = true;

                // Prevent twin-F110 residual idle thrust (~9.8 kN) from creeping the aircraft forward into closed hangar doors
                float damp = sinceSpawn < 0.80f ? 0f : Mathf.Exp(-18f * Time.fixedDeltaTime);
                Vector3 targetHoriz = horizSpd < 0.45f ? Vector3.zero : horizVel * damp;
                Vector3 clampedVel = new Vector3(baseVel.x + targetHoriz.x, aircraft.rb.velocity.y, baseVel.z + targetHoriz.z);

                aircraft.rb.velocity = clampedVel;
                aircraft.rb.angularVelocity = new Vector3(
                    aircraft.rb.angularVelocity.x * damp,
                    aircraft.rb.angularVelocity.y * damp,
                    aircraft.rb.angularVelocity.z * damp);

                if (aircraft.partLookup != null)
                {
                    foreach (UnitPart up in aircraft.partLookup)
                    {
                        if (up == null || up.IsDetached() || up.rb == null || up.rb == aircraft.rb || up.rb.isKinematic) continue;
                        up.rb.velocity = new Vector3(baseVel.x + targetHoriz.x, up.rb.velocity.y, baseVel.z + targetHoriz.z);
                    }
                }
            }
            else if (_parkingBrakeEngaged)
            {
                SetMainWheelBrakes(engage: false, manualBrakeStrength: grounded ? manualBrake : 0f);
                _parkingBrakeEngaged = false;
            }
        }

        private void SetMainWheelBrakes(bool engage, float manualBrakeStrength)
        {
            float torque = engage ? 80000f : 0f;
            if (_wcMainL != null) _wcMainL.brakeTorque = torque;
            if (_wcMainR != null) _wcMainR.brakeTorque = torque;
            if (_wcNose != null) _wcNose.brakeTorque = 0f;

            void ApplyGear(LandingGear lg)
            {
                if (lg == null) return;
                if (engage)
                {
                    FiBraked?.SetValue(lg, true);
                    FiBrakeStrength?.SetValue(lg, 1.0f);
                    FiWheelSpeed?.SetValue(lg, 0f);
                }
                else
                {
                    FiBrakeStrength?.SetValue(lg, manualBrakeStrength);
                }
            }

            ApplyGear(_donorMainGearL);
            ApplyGear(_donorMainGearR);
        }

        private void LateUpdate()
        {
            if (!_bound || aircraft == null) return;
            float dt = Time.deltaTime;

            UpdateGearAndSuspension(dt);
            UpdateCanopy(dt);

            _inputs ??= aircraft.GetInputs();
            if (_inputs == null) return;

            UpdateControlSurfaces(dt);
            UpdateAirbrake(dt);
            UpdateIntakeRampsAndNozzles(dt);
        }

        private bool IsGearGrounded(LandingGear lg, WheelCollider wc)
        {
            if (wc != null && wc.enabled && wc.isGrounded) return true;
            if (lg != null && _gearRetractProgress < 0.05f)
            {
                if (FiCompDist != null && ReadGearFloat(lg, FiCompDist) > 0.002f) return true;
                if (FiHit != null && FiHit.GetValue(lg) is RaycastHit h && h.collider != null) return true;
            }
            return false;
        }

        private void UpdateControlSurfaces(float dt)
        {
            bool gearDown = aircraft.gearState == LandingGear.GearState.LockedExtended ||
                            aircraft.gearState == LandingGear.GearState.Extending;
            float speed = aircraft.speed;
            float sos = Mathf.Max(280f, LevelInfo.GetSpeedOfSound(aircraft.GlobalPosition().y));
            float mach = speed / sos;
            float ias = speed * Mathf.Sqrt(Mathf.Clamp01(aircraft.airDensity / 1.225f));

            float slipDeg = 0f;
            if (speed > 8f && aircraft.rb != null)
            {
                Vector3 vLocal = aircraft.transform.InverseTransformDirection(aircraft.rb.velocity);
                slipDeg = Mathf.Clamp(Mathf.Atan2(vLocal.x, Mathf.Max(0.5f, vLocal.z)) * Mathf.Rad2Deg, -30f, 30f);
            }

            bool mainWow = IsGearGrounded(_donorMainGearL, _wcMainL) || IsGearGrounded(_donorMainGearR, _wcMainR);
            float highSpeedAtten = Mathf.Lerp(1.0f, 0.38f, Mathf.Clamp01((ias - 150f) / 180f))
                                 * Mathf.Lerp(1.0f, 0.70f, Mathf.Clamp01((mach - 0.85f) / 0.65f));

            // Conventional downward flap schedule:
            //   0 deg cruise/fast, ~-15 deg takeoff / low-speed clean climb, ~-30 deg landing / gear down
            float targetFlapDeg = 0f;
            if (gearDown && ias < 165f)
            {
                float blowback = Mathf.SmoothStep(1f, 0f, Mathf.InverseLerp(130f, 165f, ias));
                float maxDown = (mainWow && _inputs.throttle > 0.70f) ? -15f : -30f;
                targetFlapDeg = maxDown * blowback;
            }
            else if (!gearDown && !mainWow && speed > 25f && ias < 120f)
            {
                targetFlapDeg = -15f * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(120f, 88f, ias));
            }
            _flapSmoothDeg = Mathf.MoveTowards(_flapSmoothDeg, targetFlapDeg, dt * 22f);

            for (int i = 0; i < _surfaces.Count; i++)
            {
                SurfaceSpec s = _surfaces[i];
                if (s.tr == null) continue;
                F15PIDamageNode dmgNode = s.tr.GetComponent<F15PIDamageNode>();
                if (dmgNode != null && dmgNode.hasDetachedVisual) continue;
                float hydAuth = dmgNode != null ? Mathf.Lerp(0.35f, 1.0f, Mathf.Clamp01(dmgNode.GetEffectiveHp() / 65f)) : 1.0f;

                float target;
                if (s.isFlap)
                {
                    float flaperonWeight = Mathf.InverseLerp(-28f, -8f, _flapSmoothDeg);
                    target = _flapSmoothDeg + _inputs.roll * s.rollGain * highSpeedAtten * flaperonWeight;
                }
                else if (s.isRudder)
                {
                    float coordYaw = -slipDeg * 0.45f * Mathf.Clamp01(speed / 60f);
                    target = (_inputs.yaw * s.yawGain + coordYaw) * highSpeedAtten;
                }
                else
                {
                    target = (_inputs.pitch * s.pitchGain + _inputs.roll * s.rollGain) * highSpeedAtten;
                }

                target = Mathf.Clamp(target * hydAuth, s.minAngle, s.maxAngle);
                s.currentAngle = Mathf.MoveTowards(s.currentAngle, target, 175f * hydAuth * dt);
                s.tr.localRotation = s.restLocalRot * Quaternion.AngleAxis(s.currentAngle, s.hingeLocalAxis);
                _surfaces[i] = s;
            }
        }

        private void UpdateAirbrake(float dt)
        {
            if (_airbrakeDorsal == null) return;
            float brakeCmd = _inputs != null ? Mathf.Clamp01(_inputs.brake) : 0f;
            if (aircraft.speed < 12f && aircraft.radarAlt < 2.5f)
                brakeCmd = 0f;
            float targetDeg = brakeCmd * 50f;
            _airbrakeCurrentDeg = Mathf.MoveTowards(_airbrakeCurrentDeg, targetDeg, 95f * dt);
            _airbrakeDorsal.localRotation = _airbrakeRestRot * Quaternion.AngleAxis(_airbrakeCurrentDeg, _airbrakeOpenAxisLocal);
        }

        private void UpdateIntakeRampsAndNozzles(float dt)
        {
            float speed = aircraft.speed;
            float sos = Mathf.Max(280f, LevelInfo.GetSpeedOfSound(aircraft.GlobalPosition().y));
            float mach = speed / sos;

            float aoaDeg = 0f;
            if (speed > 10f && aircraft.rb != null)
            {
                Vector3 vLocal = aircraft.transform.InverseTransformDirection(aircraft.rb.velocity);
                aoaDeg = Mathf.Clamp(Mathf.Atan2(-vLocal.y, Mathf.Max(0.5f, vLocal.z)) * Mathf.Rad2Deg, -15f, 45f);
            }

            // Variable-Geometry Intake Ramps (3 Regimes):
            // 1. Mach < 0.6: 0 deg fully open
            // 2. Mach 0.6..1.1 or high-AoA > 8 deg (while >= Mach 0.45): 3..8 deg downward proportional to AoA
            // 3. Mach > 1.1: 12..15 deg downward proportional to Mach
            float targetRampDeg;
            if (mach > 1.1f)
            {
                targetRampDeg = Mathf.Lerp(12f, 15f, Mathf.Clamp01((mach - 1.1f) / 0.9f));
            }
            else if (mach >= 0.6f || (aoaDeg > 8f && mach >= 0.45f))
            {
                targetRampDeg = Mathf.Lerp(3f, 8f, Mathf.Clamp01((aoaDeg - 2f) / 18f));
            }
            else
            {
                targetRampDeg = 0f;
            }
            _rampCurrentDeg = Mathf.MoveTowards(_rampCurrentDeg, targetRampDeg, 18f * dt);
            if (_intakeRampL != null)
                _intakeRampL.localRotation = _rampRestRotL * Quaternion.AngleAxis(_rampCurrentDeg, _rampDownAxisL);
            if (_intakeRampR != null)
                _intakeRampR.localRotation = _rampRestRotR * Quaternion.AngleAxis(_rampCurrentDeg, _rampDownAxisR);

            // Twin GE F110-GE-129 Exhaust Nozzles (3 Regimes relative to -6.5 deg FBX Idle rest pose):
            //   Idle: 0 deg (-6.5 deg total)
            //   Military Dry (72-95%): -6.5 deg inward (-0.0 deg tight convergent cone)
            //   Afterburner: hard-clamped at +5.5 deg max (-12.0 deg total = exact image_fbe8c4.png max-open aperture, NEVER wider!)
            float throttle = _inputs != null ? Mathf.Clamp01(_inputs.throttle) : 0f;
            bool abLit = _engineSync != null && _engineSync.IsAfterburnerLit();
            float abAmt = _engineSync != null ? _engineSync.GetPrimaryAfterburnerAmount() : 0f;
            float rpmRatioL = _engineL != null ? Mathf.Clamp01(_engineL.GetRPMRatio()) : throttle;
            float rpmRatioR = _engineR != null ? Mathf.Clamp01(_engineR.GetRPMRatio()) : rpmRatioL;

            float targetNozzleL = ComputeNozzleTargetDeg(rpmRatioL, throttle, abLit, abAmt);
            float targetNozzleR = ComputeNozzleTargetDeg(rpmRatioR, throttle, abLit, abAmt);

            _nozzleAngleL = Mathf.MoveTowards(_nozzleAngleL, targetNozzleL, 48f * dt);
            _nozzleAngleR = Mathf.MoveTowards(_nozzleAngleR, targetNozzleR, 48f * dt);

            ApplyNozzlePetals(_petalsL, _nozzleAngleL);
            ApplyNozzlePetals(_petalsR, _nozzleAngleR);
        }

        private static float ComputeNozzleTargetDeg(float rpmRatio, float throttle, bool abLit, float abAmt)
        {
            float power = Mathf.Max(rpmRatio, throttle * 0.92f);
            if (abLit || abAmt > 0.05f || throttle > 0.95f)
            {
                float abBlend = Mathf.Clamp01(Mathf.Max(abAmt, (throttle - 0.94f) / 0.06f));
                return Mathf.Clamp(Mathf.Lerp(-5.0f, 5.5f, Mathf.Max(abBlend, abLit ? 1f : 0f)), -6.5f, 5.5f);
            }
            if (power >= 0.72f)
            {
                float milBlend = Mathf.Clamp01((power - 0.72f) / 0.22f);
                return Mathf.Clamp(Mathf.Lerp(0f, -6.5f, milBlend), -6.5f, 5.5f);
            }
            return 0f;
        }

        private static void ApplyNozzlePetals(List<PetalSpec> petals, float deg)
        {
            for (int i = 0; i < petals.Count; i++)
            {
                PetalSpec ps = petals[i];
                if (ps.tr != null)
                    ps.tr.localRotation = ps.restLocalRot * Quaternion.AngleAxis(deg, ps.flareOutAxisLocal);
            }
        }

        private void UpdateGearAndSuspension(float dt)
        {
            float targetRetract = (aircraft.gearState == LandingGear.GearState.LockedRetracted || aircraft.gearState == LandingGear.GearState.Retracting) ? 1f : 0f;

            float donorFold = -1f;
            if (_donorNoseGear != null && FiFoldAmount != null)
                donorFold = (float)FiFoldAmount.GetValue(_donorNoseGear);
            if (aircraft.gearState == LandingGear.GearState.LockedRetracted)
                _gearRetractProgress = Mathf.MoveTowards(_gearRetractProgress, 1f, dt * 2.5f);
            else if (aircraft.gearState == LandingGear.GearState.LockedExtended)
                _gearRetractProgress = Mathf.MoveTowards(_gearRetractProgress, 0f, dt * 2.5f);
            else if (donorFold >= 0f)
                _gearRetractProgress = Mathf.MoveTowards(_gearRetractProgress, Mathf.Clamp01(donorFold), dt * 2.5f);
            else
                _gearRetractProgress = Mathf.MoveTowards(_gearRetractProgress, targetRetract, dt * 0.42f);

            float compNose = ReadGearPistonTravel(_donorNoseGear, _hasRestTireBottoms, _restNoseTireBottomLocalY, _donorNoseUnsprung, _initNoseUnsprungLocalY, _wcNose, _nosePistonParentScale, noseGroundContactOffset);
            float compL = ReadGearPistonTravel(_donorMainGearL, _hasRestTireBottoms, _restMainTireBottomLocalYL, _donorMainUnsprungL, _initMainUnsprungLocalYL, _wcMainL, _mainPistonParentScaleL, mainGroundContactOffset);
            float compR = ReadGearPistonTravel(_donorMainGearR, _hasRestTireBottoms, _restMainTireBottomLocalYR, _donorMainUnsprungR, _initMainUnsprungLocalYR, _wcMainR, _mainPistonParentScaleR, mainGroundContactOffset);

            float rawSteer = (_wcNose != null && _wcNose.enabled) ? _wcNose.steerAngle : ReadGearFloat(_donorNoseGear, FiSteerAngle);
            float cmdSteer = _inputs != null ? (_inputs.yaw * 28f * Mathf.Clamp01(1f - aircraft.speed / 45f)) : 0f;
            float targetSteer = Mathf.Abs(rawSteer) > 0.1f ? rawSteer : cmdSteer;
            _steerSmoothDeg = Mathf.MoveTowards(_steerSmoothDeg, targetSteer, dt * 110f);

            float fwdVel = aircraft.rb != null ? Vector3.Dot(aircraft.rb.velocity, transform.forward) : 0f;
            _noseWheelAngleDeg = (_noseWheelAngleDeg + ComputeWheelSpinDeltaDeg(_wcNose, _donorNoseGear, _noseWheelForwardSign, compNose, noseWheelRadius, fwdVel, dt)) % 360f;
            _mainWheelAngleDegL = (_mainWheelAngleDegL + ComputeWheelSpinDeltaDeg(_wcMainL, _donorMainGearL, _mainWheelForwardSign, compL, mainWheelRadius, fwdVel, dt)) % 360f;
            _mainWheelAngleDegR = (_mainWheelAngleDegR + ComputeWheelSpinDeltaDeg(_wcMainR, _donorMainGearR, _mainWheelForwardSign, compR, mainWheelRadius, fwdVel, dt)) % 360f;

            ApplyGearVisualPose(_gearRetractProgress, compNose, compL, compR, _steerSmoothDeg);
        }

        private float ReadGearPistonTravel(LandingGear lg, bool hasRestBottom, float restTireBottomLocalY, Transform unsprungT, float initLocalY, WheelCollider wc, float visScale, float tarmacContactOffset)
        {
            if (wc != null && wc.enabled)
            {
                if (!wc.isGrounded) return 0f;
                wc.GetWorldPose(out Vector3 wPos, out _);
                Vector3 wcRestPos = wc.transform.position - wc.transform.up * wc.suspensionDistance;
                return Mathf.Clamp((Vector3.Dot(wPos - wcRestPos, wc.transform.up) + tarmacContactOffset) / visScale, 0f, 0.45f);
            }
            if (lg != null && FiCompDist != null)
            {
                float comp = ReadGearFloat(lg, FiCompDist);
                float weightFactor = Mathf.Clamp01(comp / 0.025f);
                if (comp > 0.0005f && hasRestBottom && FiHit != null && _gearRetractProgress < 0.05f)
                {
                    object hitObj = FiHit.GetValue(lg);
                    if (hitObj is RaycastHit hitVal && hitVal.collider != null)
                    {
                        float hitLocalY = transform.InverseTransformPoint(hitVal.point).y;
                        return Mathf.Clamp((hitLocalY + tarmacContactOffset * weightFactor - restTireBottomLocalY) / visScale, 0f, 0.45f);
                    }
                }
                return Mathf.Clamp((comp + tarmacContactOffset * weightFactor) / visScale, 0f, 0.45f);
            }
            if (unsprungT != null && _gearRetractProgress < 0.05f)
            {
                float curLocalY = transform.InverseTransformPoint(unsprungT.position).y;
                float delta = curLocalY - initLocalY;
                float weightFactor = Mathf.Clamp01(delta / 0.025f);
                if (Mathf.Abs(delta) > 0.0005f)
                    return Mathf.Clamp((delta + tarmacContactOffset * weightFactor) / visScale, 0f, 0.45f);
            }
            return 0f;
        }

        private static float ComputeWheelSpinDeltaDeg(WheelCollider wc, LandingGear lg, float fwdSign, float comp, float radius, float fwdVel, float dt)
        {
            if (wc != null && wc.enabled && wc.isGrounded) return wc.rpm * 6f * dt;
            float spd = lg != null ? ReadGearFloat(lg, FiWheelSpeed) * fwdSign : 0f;
            if (Mathf.Abs(spd) < 0.1f && Mathf.Abs(comp) > 0.005f && Mathf.Abs(fwdVel) > 0.05f)
                spd = fwdVel;
            return 360f * dt * (spd / (6.2831853f * Mathf.Max(0.05f, radius)));
        }

        private void ApplyGearVisualPose(float retract01, float compNose, float compL, float compR, float steerDeg)
        {
            // Authentic 3-Phase F-15E Landing Gear & Door Sequencing (mirrors inversely during extension 1 -> 0):
            //   Phase 1 (0.00 -> 0.30): Forward wheel-well doors swing OUTWARD/DOWNWARD (0 -> 85 deg) to clear bays;
            //                           aft/inboard strut doors remain OPEN (95 / 90 deg) along extended struts.
            //   Phase 2 (0.25 -> 0.80): Struts retract FORWARD (+106 / +107 deg) into wheel wells while main lower pistons twist 90 deg flat.
            //   Phase 3 (0.72 -> 1.00): Forward doors (85 -> 0 deg) AND aft/inboard strut doors (95/90 -> 0 deg) close to exact flush FBX rest pose.
            float wellDoorOpen01 = retract01 <= 0.30f
                ? Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(retract01 / 0.30f))
                : (retract01 <= 0.75f ? 1f : 1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((retract01 - 0.75f) / 0.25f)));
            float strutFold01 = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((retract01 - 0.25f) / 0.55f));
            float wheelTwist01 = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((retract01 - 0.25f) / 0.50f));
            float strutDoorClose01 = retract01 >= 0.98f
                ? 1f
                : Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.72f, 0.98f, retract01));
            float extScale = Mathf.Clamp01(1f - retract01 * 4f);

            // 1. Nose Gear (swings FORWARD +106 deg into forward nose bay)
            if (_noseUpperStrut != null)
                _noseUpperStrut.localRotation = _noseUpperRestRot * Quaternion.AngleAxis(strutFold01 * 106f, _noseRetractAxisLocal);
            if (_noseDragBrace != null)
                _noseDragBrace.localRotation = _noseDragRestRot * Quaternion.AngleAxis(strutFold01 * 76f, _noseDragFoldAxisLocal);

            if (_noseLowerPiston != null)
            {
                float delta = Mathf.Clamp(compNose * extScale, -0.05f, 0.42f);
                _noseLowerPiston.localPosition = _nosePistonRestPos + _nosePistonUpAxisLocal * delta;
                _noseLowerPiston.localRotation = _nosePistonRestRot * Quaternion.AngleAxis(steerDeg * extScale, _nosePistonSteerAxisLocal);
                if (_noseTorqueLink != null)
                    _noseTorqueLink.localRotation = _noseTorqueRestRot * Quaternion.AngleAxis(-delta * 60f, Vector3.right);
            }
            if (_noseWheel != null)
                _noseWheel.localRotation = _noseWheelRestRot * Quaternion.AngleAxis(_noseWheelAngleDeg, _noseWheelSpinAxisLocal);
            if (_noseDoorForward != null)
                _noseDoorForward.localRotation = wellDoorOpen01 <= 0f
                    ? _noseDoorFwdRestRot
                    : _noseDoorFwdRestRot * Quaternion.AngleAxis(wellDoorOpen01 * NoseDoorFwdOpenDeg, _noseDoorFwdOpenAxis);
            if (_noseDoorAft != null)
                _noseDoorAft.localRotation = strutDoorClose01 >= 1f
                    ? _noseDoorAftRestRot
                    : _noseDoorAftRestRot * Quaternion.AngleAxis((1f - strutDoorClose01) * NoseDoorAftOpenDeg, _noseDoorAftOpenAxis);

            // 2. Left Main Gear (swings FORWARD +107 deg + lower piston twists 90 deg flat into sponson well)
            if (_mainUpperStrutL != null)
                _mainUpperStrutL.localRotation = _mainUpperRestRotL * Quaternion.AngleAxis(strutFold01 * 107f, _mainRetractAxisL);
            if (_mainLowerPistonL != null)
            {
                float deltaL = Mathf.Clamp(compL * extScale, -0.05f, 0.42f);
                _mainLowerPistonL.localPosition = _mainPistonRestPosL + _mainPistonUpAxisL * deltaL;
                _mainLowerPistonL.localRotation = _mainPistonRestRotL * Quaternion.AngleAxis(wheelTwist01 * 90f, _mainPistonTwistAxisL);
            }
            if (_mainSideBraceL != null)
                _mainSideBraceL.localRotation = _mainBraceRestRotL * Quaternion.AngleAxis(strutFold01 * 64f, _mainBraceFoldAxisL);
            if (_mainWheelL != null)
                _mainWheelL.localRotation = _mainWheelRestRotL * Quaternion.AngleAxis(_mainWheelAngleDegL, _mainWheelSpinAxisL);
            if (_mainDoorFwdL != null)
                _mainDoorFwdL.localRotation = wellDoorOpen01 <= 0f
                    ? _mainDoorFwdRestRotL
                    : _mainDoorFwdRestRotL * Quaternion.AngleAxis(wellDoorOpen01 * MainDoorFwdOpenDeg, _mainDoorFwdOpenAxisL);
            if (_mainDoorInL != null)
                _mainDoorInL.localRotation = strutDoorClose01 >= 1f
                    ? _mainDoorInRestRotL
                    : _mainDoorInRestRotL * Quaternion.AngleAxis((1f - strutDoorClose01) * MainDoorInOpenDeg, _mainDoorInOpenAxisL);

            // 3. Right Main Gear (swings FORWARD +107 deg + lower piston twists 90 deg flat into sponson well)
            if (_mainUpperStrutR != null)
                _mainUpperStrutR.localRotation = _mainUpperRestRotR * Quaternion.AngleAxis(strutFold01 * 107f, _mainRetractAxisR);
            if (_mainLowerPistonR != null)
            {
                float deltaR = Mathf.Clamp(compR * extScale, -0.05f, 0.42f);
                _mainLowerPistonR.localPosition = _mainPistonRestPosR + _mainPistonUpAxisR * deltaR;
                _mainLowerPistonR.localRotation = _mainPistonRestRotR * Quaternion.AngleAxis(wheelTwist01 * 90f, _mainPistonTwistAxisR);
            }
            if (_mainSideBraceR != null)
                _mainSideBraceR.localRotation = _mainBraceRestRotR * Quaternion.AngleAxis(strutFold01 * 64f, _mainBraceFoldAxisR);
            if (_mainWheelR != null)
                _mainWheelR.localRotation = _mainWheelRestRotR * Quaternion.AngleAxis(_mainWheelAngleDegR, _mainWheelSpinAxisR);
            if (_mainDoorFwdR != null)
                _mainDoorFwdR.localRotation = wellDoorOpen01 <= 0f
                    ? _mainDoorFwdRestRotR
                    : _mainDoorFwdRestRotR * Quaternion.AngleAxis(wellDoorOpen01 * MainDoorFwdOpenDeg, _mainDoorFwdOpenAxisR);
            if (_mainDoorInR != null)
                _mainDoorInR.localRotation = strutDoorClose01 >= 1f
                    ? _mainDoorInRestRotR
                    : _mainDoorInRestRotR * Quaternion.AngleAxis((1f - strutDoorClose01) * MainDoorInOpenDeg, _mainDoorInOpenAxisR);
        }

        private static float ReadGearFloat(LandingGear lg, FieldInfo fi)
        {
            if (lg == null || fi == null) return 0f;
            return (float)fi.GetValue(lg);
        }
    }
}
