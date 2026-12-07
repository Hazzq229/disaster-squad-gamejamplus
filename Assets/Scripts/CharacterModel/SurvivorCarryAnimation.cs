using System.Collections.Generic;
using HInteractions;
using HPlayer;
using UnityEngine;

namespace TA.AdaptiveAnimation
{
    /// <summary>Per-player authored shoulder pose for single-carrier survivors only.</summary>
    [DisallowMultipleComponent, DefaultExecutionOrder(90)]
    public sealed class SurvivorCarryAnimation : MonoBehaviour
    {
        [SerializeField] private AnimationClip originalPickup, originalHold;
        [SerializeField] private AnimationClip pickupClip, holdClip, placeClip;
        [Tooltip("Opt-in playback speed multiplier for CarrySurvivor pickup/place (1 = default Gameloop timing).")]
        [SerializeField, Min(0.1f)] private float pickupSpeedMultiplier = 1f;
        [Header("Tupai shoulder support, relative to CarryAnchor")]
        [SerializeField] private Vector3 shoulderOffset = new Vector3(.19f, .05f, .325f);
        [SerializeField] private Vector3 shoulderEuler = new Vector3(55f, 0f, 0f);
        [SerializeField] private Vector3 leftSupport = new Vector3(-.06f, -.32f, -.12f);
        [SerializeField] private Vector3 rightSupport = new Vector3(-.06f, -.32f, -.48f);

        private Animator animator;
        private InteractionController interaction;
        private RuntimeAnimatorController originalController;
        private AnimatorOverrideController overrides;
        private readonly List<KeyValuePair<AnimationClip, AnimationClip>> changes = new List<KeyValuePair<AnimationClip, AnimationClip>>(2);
        private bool selected;
        private bool sideBySideSelected;
        private bool speedBoostApplied;
        private float holdTime;
        private float liftDuration = .38f;
        public bool UsesShoulderPose => isActiveAndEnabled && selected && !sideBySideSelected;
        public bool UsesSideBySidePose => isActiveAndEnabled && selected && sideBySideSelected;
        public AnimationClip SelectedPickup { get; private set; }
        internal Vector3 LeftSupport => leftSupport;
        internal Vector3 RightSupport => rightSupport;
        internal float LiftDuration => liftDuration / Mathf.Max(0.1f, pickupSpeedMultiplier);

        private void Awake()
        {
            animator = GetComponent<Animator>();
            interaction = GetComponent<InteractionController>();
            if (!animator || !originalPickup || !originalHold || !pickupClip || !holdClip || !placeClip) return;
            originalController = animator.runtimeAnimatorController;
            overrides = new AnimatorOverrideController(originalController);
            // Unity unwraps an override controller when creating another one.
            // Preserve per-character locomotion before applying survivor overrides.
            if (originalController is AnimatorOverrideController appearanceOverrides)
            {
                var inherited = new List<KeyValuePair<AnimationClip, AnimationClip>>();
                appearanceOverrides.GetOverrides(inherited);
                overrides.ApplyOverrides(inherited);
            }
            animator.runtimeAnimatorController = overrides;
            SelectedPickup = originalPickup;
            // Generated gameplay clips compensate for the existing Pickup state
            // speed of 2. Derive the remaining lift from its actual contact event.
            foreach (var contact in pickupClip.events)
                if (contact.functionName == "Pickup_Grab")
                    liftDuration = Mathf.Max(.01f, (pickupClip.length - contact.time) * .5f);
        }

        public void PreparePickup(Liftable item, bool placing)
        {
            if (!overrides) return;
            bool shoulder = isActiveAndEnabled && item && item.SupportsStableSingleCarry &&
                item.TryGetComponent<SurvivorGripProvider>(out var grip) && grip.isActiveAndEnabled;
            bool sideBySide = !shoulder && isActiveAndEnabled && item &&
                item.TryGetComponent<SideBySideSurvivorGrip>(out var sbs) && sbs.isActiveAndEnabled;
            bool usesSurvivorAnim = shoulder || sideBySide;
            if (selected != usesSurvivorAnim) holdTime = 0f;
            selected = usesSurvivorAnim;
            sideBySideSelected = sideBySide;
            SelectedPickup = usesSurvivorAnim ? (placing ? placeClip : pickupClip) : originalPickup;
            changes.Clear();
            changes.Add(new KeyValuePair<AnimationClip, AnimationClip>(originalPickup, SelectedPickup));
            changes.Add(new KeyValuePair<AnimationClip, AnimationClip>(originalHold, usesSurvivorAnim ? holdClip : originalHold));
            overrides.ApplyOverrides(changes);
        }

        private void Update()
        {
            if (!animator || !interaction) return;
            bool shouldBoost = selected && interaction.IsPickingUp && pickupSpeedMultiplier > 1.001f;
            if (shouldBoost)
            {
                animator.speed = pickupSpeedMultiplier;
                speedBoostApplied = true;
            }
            else if (speedBoostApplied)
            {
                animator.speed = 1f;
                speedBoostApplied = false;
            }

            if (!selected) return;
            if (!interaction.HeldObject && !interaction.IsPickingUp)
            {
                int carryLayer = animator.GetLayerIndex("Carry Layer");
                if (carryLayer < 0 || animator.GetLayerWeight(carryLayer) < .001f)
                    PreparePickup(null, false);
                return;
            }
            int layer = animator.GetLayerIndex("Carry Layer");
            if (layer < 0) return;
            // The existing hold state is intentionally frozen for furniture. Advance
            // only this per-player survivor loop without changing that shared state.
            holdTime += Time.deltaTime;
            animator.Play(Animator.StringToHash("Carry Layer.CarryHold"), layer, holdTime / holdClip.length);
        }

        internal void GetPose(out Vector3 offset, out Quaternion rotation)
        {
            offset = shoulderOffset;
            rotation = Quaternion.Euler(shoulderEuler);
        }

        private void OnDisable()
        {
            if (speedBoostApplied && animator)
            {
                animator.speed = 1f;
                speedBoostApplied = false;
            }
            if (!overrides || !animator) return;
            PreparePickup(null, false);
        }

        private void OnDestroy()
        {
            if (animator && animator.runtimeAnimatorController == overrides)
                animator.runtimeAnimatorController = originalController;
            if (overrides) Destroy(overrides);
        }
    }
}
