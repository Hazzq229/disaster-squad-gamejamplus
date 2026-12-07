using HGame.Objects;
using HInteractions;
using HPlayer;
using UnityEngine;
using UnityEngine.Animations.Rigging;
using UnityEngine.InputSystem;

namespace TA.AdaptiveAnimation
{
    /// <summary>
    /// Non-invasive runtime toggle and read-only telemetry overlay for comparing
    /// Baseline (Procedural Layer OFF) vs Adaptive System (Procedural Layer ON)
    /// without altering existing gameplay mechanics or attaching AdaptiveAnimationManager.
    /// </summary>
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(250)]
    [AddComponentMenu("TA/Adaptive Animation/Procedural Layer Demo Toggle")]
    public sealed class ProceduralLayerDemoToggle : MonoBehaviour
    {
        public enum DemoCameraMode
        {
            Overview = 0,
            FollowPlayers = 1,
            CloseUpPlayer1 = 2
        }

        [Header("Tracked Players (auto-found by name if left empty)")]
        [SerializeField] private InteractionController player1;
        [SerializeField] private InteractionController player2;

        [Header("Procedural Layer Toggles (Runtime & Inspector)")]
        [SerializeField] private bool proceduralLayerEnabled = true;
        [SerializeField] private bool handIkEnabled = true;
        [SerializeField] private bool bodyLeanEnabled = true;

        [Header("Demo Camera Helper (F4)")]
        [SerializeField] private DemoCameraMode cameraMode = DemoCameraMode.FollowPlayers;
        [SerializeField] private Vector3 followOffset = new Vector3(0f, 9.5f, -8.5f);
        [SerializeField] private Vector3 closeUpOffset = new Vector3(2.2f, 1.8f, -2.4f);
        [SerializeField] private float cameraFollowSmooth = 6f;

        [Header("Overlay")]
        [SerializeField] private bool showOverlay = true;

        private bool room1PropLifted;
        private Fire[] trackedFires;
        private VictimAI[] trackedVictims;
        private DemoRoom2NpcController room2NpcCtrl;

        private struct PlayerRigBinding
        {
            public string label;
            public InteractionController interaction;
            public DoorInteractionController doorController;
            public HeldObjectGripController gripController;
            public HeldObjectBodyLeanController leanController;
            public BodyLeanConstraint bodyLeanConstraint;
            public Rig carryRig;
            public Rig bodyRig;
            public float originalBodyRigWeight;
            public bool valid;
        }

        private PlayerRigBinding p1;
        private PlayerRigBinding p2;
        private Camera mainCamera;
        private Vector3 initialCameraPosition;
        private Quaternion initialCameraRotation;
        private bool initialCameraCaptured;
        private bool appliedMaster;
        private bool appliedIk;
        private bool appliedLean;
        private bool initialized;

        public bool ProceduralLayerEnabled => proceduralLayerEnabled;
        public bool HandIkEnabled => proceduralLayerEnabled && handIkEnabled;
        public bool BodyLeanEnabled => proceduralLayerEnabled && bodyLeanEnabled;
        public DemoCameraMode CameraMode => cameraMode;

        private void Start()
        {
            ResolveBindings();
            trackedFires = FindObjectsOfType<Fire>(true);
            trackedVictims = FindObjectsOfType<VictimAI>(true);
            room2NpcCtrl = FindObjectOfType<DemoRoom2NpcController>(true);
            CaptureInitialCamera();
            ApplyToggleState(force: true);
            initialized = true;
        }

        private void OnDisable()
        {
            // Restore original rig states if this demo helper is disabled.
            if (!initialized) return;
            RestoreBinding(p1);
            RestoreBinding(p2);
            RestoreInitialCamera();
        }

        private void Update()
        {
            HandleKeyboardShortcuts();

            if (appliedMaster != proceduralLayerEnabled ||
                appliedIk != handIkEnabled ||
                appliedLean != bodyLeanEnabled)
            {
                ApplyToggleState(force: false);
            }

            // Enforce zeroed rig weights while toggled OFF so Baseline A stays strictly unadapted.
            EnforceDisabledRigWeights(p1);
            EnforceDisabledRigWeights(p2);

            if (!room1PropLifted)
            {
                if ((p1.valid && p1.interaction.HeldObject && !(p1.interaction.HeldObject is CooperativeHoseGrip) && !p1.interaction.HeldObject.GetComponent<VictimAI>()) ||
                    (p2.valid && p2.interaction.HeldObject && !(p2.interaction.HeldObject is CooperativeHoseGrip) && !p2.interaction.HeldObject.GetComponent<VictimAI>()))
                {
                    room1PropLifted = true;
                }
            }
        }

        private void LateUpdate()
        {
            UpdateDemoCamera();
        }

        public void SetProceduralEnabled(bool enabled)
        {
            proceduralLayerEnabled = enabled;
            ApplyToggleState(force: true);
        }

        public void SetHandIkEnabled(bool enabled)
        {
            handIkEnabled = enabled;
            if (enabled && !proceduralLayerEnabled) proceduralLayerEnabled = true;
            ApplyToggleState(force: true);
        }

        public void SetBodyLeanEnabled(bool enabled)
        {
            bodyLeanEnabled = enabled;
            if (enabled && !proceduralLayerEnabled) proceduralLayerEnabled = true;
            ApplyToggleState(force: true);
        }

        public void SetCameraMode(DemoCameraMode mode)
        {
            cameraMode = mode;
            if (cameraMode == DemoCameraMode.Overview) RestoreInitialCamera();
        }

        public void CycleCameraMode()
        {
            int next = ((int)cameraMode + 1) % 3;
            SetCameraMode((DemoCameraMode)next);
        }

        private void HandleKeyboardShortcuts()
        {
            var keyboard = Keyboard.current;
            if (keyboard == null) return;

            if (keyboard.f1Key.wasPressedThisFrame)
                SetProceduralEnabled(!proceduralLayerEnabled);
            if (keyboard.f2Key.wasPressedThisFrame)
                SetHandIkEnabled(!handIkEnabled);
            if (keyboard.f3Key.wasPressedThisFrame)
                SetBodyLeanEnabled(!bodyLeanEnabled);
            if (keyboard.f4Key.wasPressedThisFrame)
                CycleCameraMode();
        }

        private void ResolveBindings()
        {
            if (!player1)
            {
                var go = GameObject.Find("Player1");
                if (go) player1 = go.GetComponent<InteractionController>();
            }
            if (!player2)
            {
                var go = GameObject.Find("Player2");
                if (go) player2 = go.GetComponent<InteractionController>();
            }

            p1 = BindPlayer("P1 (Rubah)", player1);
            p2 = BindPlayer("P2 (Kucing)", player2);
        }

        private static PlayerRigBinding BindPlayer(string label, InteractionController interaction)
        {
            var binding = new PlayerRigBinding { label = label, interaction = interaction };
            if (!interaction) return binding;

            binding.doorController = interaction.GetComponent<DoorInteractionController>();
            binding.gripController = interaction.GetComponentInChildren<HeldObjectGripController>(true);
            binding.leanController = interaction.GetComponentInChildren<HeldObjectBodyLeanController>(true);
            binding.bodyLeanConstraint = interaction.GetComponentInChildren<BodyLeanConstraint>(true);

            var rigs = interaction.GetComponentsInChildren<Rig>(true);
            for (int i = 0; i < rigs.Length; i++)
            {
                var rig = rigs[i];
                if (!rig) continue;
                if (rig.name == "Carry_Rig" || (binding.gripController && rig.gameObject == binding.gripController.gameObject))
                    binding.carryRig = rig;
                else if (rig.name == "Body_Rig" || (binding.bodyLeanConstraint && binding.bodyLeanConstraint.transform.IsChildOf(rig.transform)))
                    binding.bodyRig = rig;
            }

            binding.originalBodyRigWeight = binding.bodyRig ? binding.bodyRig.weight : 1f;
            binding.valid = true;
            return binding;
        }

        private void ApplyToggleState(bool force)
        {
            if (!force &&
                appliedMaster == proceduralLayerEnabled &&
                appliedIk == handIkEnabled &&
                appliedLean == bodyLeanEnabled)
            {
                return;
            }

            bool ikOn = proceduralLayerEnabled && handIkEnabled;
            bool leanOn = proceduralLayerEnabled && bodyLeanEnabled;

            ApplyToBinding(p1, ikOn, leanOn);
            ApplyToBinding(p2, ikOn, leanOn);

            appliedMaster = proceduralLayerEnabled;
            appliedIk = handIkEnabled;
            appliedLean = bodyLeanEnabled;
        }

        private static void ApplyToBinding(in PlayerRigBinding b, bool ikOn, bool leanOn)
        {
            if (!b.valid) return;

            if (b.gripController)
                b.gripController.enabled = ikOn;
            if (!ikOn && b.carryRig)
                b.carryRig.weight = 0f;

            if (b.leanController)
                b.leanController.enabled = leanOn;
            if (b.bodyLeanConstraint && !leanOn)
            {
                b.bodyLeanConstraint.SetAngle(0f);
                b.bodyLeanConstraint.SetEffort(Vector3.zero);
                b.bodyLeanConstraint.SetStylizedPose(Vector3.zero, Vector3.zero);
            }
            if (b.bodyRig)
                b.bodyRig.weight = leanOn ? b.originalBodyRigWeight : 0f;
        }

        private static void EnforceDisabledRigWeights(in PlayerRigBinding b)
        {
            if (!b.valid) return;
            if ((!b.gripController || !b.gripController.enabled) && b.carryRig && b.carryRig.weight > 0f)
                b.carryRig.weight = 0f;
            if ((!b.leanController || !b.leanController.enabled) && b.bodyRig && b.bodyRig.weight > 0f)
                b.bodyRig.weight = 0f;
        }

        private static void RestoreBinding(in PlayerRigBinding b)
        {
            if (!b.valid) return;
            if (b.gripController) b.gripController.enabled = true;
            if (b.leanController) b.leanController.enabled = true;
            if (b.bodyRig) b.bodyRig.weight = b.originalBodyRigWeight;
        }

        private void CaptureInitialCamera()
        {
            mainCamera = Camera.main;
            if (!mainCamera) return;
            initialCameraPosition = mainCamera.transform.position;
            initialCameraRotation = mainCamera.transform.rotation;
            initialCameraCaptured = true;
        }

        private void RestoreInitialCamera()
        {
            if (!initialCameraCaptured || !mainCamera) return;
            mainCamera.transform.SetPositionAndRotation(initialCameraPosition, initialCameraRotation);
        }

        private void UpdateDemoCamera()
        {
            if (cameraMode == DemoCameraMode.Overview || !mainCamera) return;

            if (cameraMode == DemoCameraMode.FollowPlayers && p1.valid)
            {
                Vector3 focus = p2.valid
                    ? (p1.interaction.transform.position + p2.interaction.transform.position) * 0.5f
                    : p1.interaction.transform.position;
                Vector3 targetPos = focus + followOffset;
                Quaternion targetRot = Quaternion.LookRotation((focus + Vector3.up * 0.5f) - targetPos, Vector3.up);
                float t = 1f - Mathf.Exp(-cameraFollowSmooth * Time.deltaTime);
                mainCamera.transform.position = Vector3.Lerp(mainCamera.transform.position, targetPos, t);
                mainCamera.transform.rotation = Quaternion.Slerp(mainCamera.transform.rotation, targetRot, t);
            }
            else if (cameraMode == DemoCameraMode.CloseUpPlayer1 && p1.valid)
            {
                Vector3 focus = p1.interaction.transform.position + Vector3.up * 0.65f;
                Vector3 targetPos = p1.interaction.transform.position + closeUpOffset;
                Quaternion targetRot = Quaternion.LookRotation(focus - targetPos, Vector3.up);
                float t = 1f - Mathf.Exp(-cameraFollowSmooth * Time.deltaTime);
                mainCamera.transform.position = Vector3.Lerp(mainCamera.transform.position, targetPos, t);
                mainCamera.transform.rotation = Quaternion.Slerp(mainCamera.transform.rotation, targetRot, t);
            }
        }

        private void OnGUI()
        {
            if (!showOverlay) return;

            const float width = 430f;
            const float height = 355f;
            float x = Mathf.Max(12f, Screen.width - width - 12f);
            GUI.Box(new Rect(x, 12f, width, height), "Adaptive Animation 3-Room Tutorial & Toggle");
            GUILayout.BeginArea(new Rect(x + 12f, 36f, width - 24f, height - 44f));

            Color prev = GUI.color;
            GUI.color = proceduralLayerEnabled ? new Color(0.55f, 1f, 0.55f) : new Color(1f, 0.55f, 0.55f);
            string masterLabel = proceduralLayerEnabled
                ? "[F1] Procedural Layer: ON (Adaptive System)"
                : "[F1] Procedural Layer: OFF (Baseline Authored Only)";
            if (GUILayout.Button(masterLabel))
                SetProceduralEnabled(!proceduralLayerEnabled);

            GUILayout.BeginHorizontal();
            GUI.color = HandIkEnabled ? new Color(0.65f, 0.95f, 1f) : new Color(0.85f, 0.85f, 0.85f);
            if (GUILayout.Button("[F2] Hand IK: " + (HandIkEnabled ? "ON" : "OFF")))
                SetHandIkEnabled(!handIkEnabled);
            GUI.color = BodyLeanEnabled ? new Color(0.65f, 0.95f, 1f) : new Color(0.85f, 0.85f, 0.85f);
            if (GUILayout.Button("[F3] Body Lean: " + (BodyLeanEnabled ? "ON" : "OFF")))
                SetBodyLeanEnabled(!bodyLeanEnabled);
            GUILayout.EndHorizontal();

            GUI.color = prev;
            if (GUILayout.Button("[F4] Camera: " + cameraMode))
                CycleCameraMode();

            GUILayout.Space(4f);
            DrawPlayerTelemetry(p1);
            DrawPlayerTelemetry(p2);

            GUILayout.Space(4f);
            DrawTutorialProgress();

            GUILayout.EndArea();
        }

        private void DrawTutorialProgress()
        {
            int totalFires = trackedFires != null ? trackedFires.Length : 0;
            int extinguished = 0;
            if (trackedFires != null)
            {
                for (int i = 0; i < trackedFires.Length; i++)
                    if (trackedFires[i] && (!trackedFires[i].gameObject.activeInHierarchy || trackedFires[i].GetIntensity() <= 0.001f))
                        extinguished++;
            }

            int totalVictims = trackedVictims != null ? trackedVictims.Length : 0;
            int rescued = 0;
            if (trackedVictims != null)
            {
                for (int i = 0; i < trackedVictims.Length; i++)
                    if (trackedVictims[i] && trackedVictims[i].isSafe)
                        rescued++;
            }

            bool room2Done = totalFires == 0 || extinguished >= totalFires;
            bool room3Done = totalVictims > 0 && rescued > 0;
            string r1 = room1PropLifted ? "[OK]" : "[1]";
            string r2 = room2Done ? "[OK]" : "[2]";
            string r3 = room3Done ? "[OK]" : "[3]";

            string npcNote = "";
            if (room2NpcCtrl && room2NpcCtrl.Room2Entered && !room3Done)
                npcNote = room2NpcCtrl.CollapseTriggered
                    ? " | NPC Pingsan!"
                    : $" | NPC pingsan dlm {room2NpcCtrl.SecondsUntilCollapse:0.0}s";

            GUILayout.Label($"{r1} Room 1: Move small props -> Move 2P big obj -> Open Double Door");
            GUILayout.Label($"{r2} Room 2: Extinguish Fire ({extinguished}/{totalFires}){npcNote}");
            GUILayout.Label($"{r3} Room 3: Drop NPC in SafeZone ({rescued}/{totalVictims} rescued)" + (room3Done ? " - COMPLETE!" : ""));
        }

        private static void DrawPlayerTelemetry(in PlayerRigBinding b)
        {
            if (!b.valid) return;

            var held = b.interaction.HeldObject;
            var objTarget = b.doorController ? b.doorController.ActiveTarget : null;
            string sourceName = held ? held.name : objTarget ? objTarget.name : "Idle";
            string interactionType = objTarget ? "ObjectInteraction"
                : held is CooperativeHoseGrip ? "FireHose"
                : held && held.GetComponent<VictimAI>() ? "CarrySurvivor"
                : held ? "CarryObject" : "None";
            string objType = held is CooperativeHoseGrip ? "Hose"
                : held && held.GetComponent<VictimAI>() ? "Survivor"
                : held && held.GetComponent<CylinderGripProvider>() ? "Cylinder"
                : held && held.GetComponent<GripPointProvider>() ? "Box/Prop" : "-";

            float weightKg = 0f;
            if (held)
            {
                var coop = held as CooperativeCarryObject;
                if (coop) weightKg = coop.LoadPerPlayerKg;
                else
                {
                    var load = held.GetComponent<CarryAnimationLoad>();
                    if (load && load.isActiveAndEnabled) weightKg = load.WeightKg;
                }
            }

            float ikWeight = b.carryRig ? b.carryRig.weight : 0f;
            string leanStatus = b.leanController && b.leanController.enabled ? b.leanController.Status : "OFF";
            GUILayout.Label($"{b.label}: {interactionType} ({objType}) [{sourceName}] | Role:{b.interaction.CurrentCarryRole} | {weightKg:0.#}kg");
            GUILayout.Label($"   IK:{ikWeight:0.00} | Lean: {leanStatus}");
        }
    }
}
