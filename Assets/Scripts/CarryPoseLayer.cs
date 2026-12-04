using UnityEngine;

namespace HPlayer
{
    // Tambahkan pada root Player. Isi referensi Animator model secara manual.
    [DefaultExecutionOrder(100)]
    public class CarryPoseLayer : MonoBehaviour
    {
        [SerializeField] private Animator animator;
        [SerializeField] private InteractionController interactionController;
        [SerializeField] private string carryLayerName = "Carry Layer";
        [SerializeField, Min(0f)] private float blendDuration = 0.12f;

        private int carryLayerIndex = -1;
        private bool initialized;
        private TA.AdaptiveAnimation.SurvivorCarryAnimation survivorAnimation;
        private int hoseLayerIndex = -1;
        private static readonly int PickupStateId = Animator.StringToHash("Base Layer.Pickup");

        private void Awake()
        {
            survivorAnimation = GetComponent<TA.AdaptiveAnimation.SurvivorCarryAnimation>();
            if (!interactionController)
                interactionController = GetComponent<InteractionController>();
        }

        private void Start()
        {
            if (!animator || !animator.runtimeAnimatorController || !interactionController)
            {
                Debug.LogError("CarryPoseLayer: isi Animator dan Interaction Controller.", this);
                enabled = false;
                return;
            }

            carryLayerIndex = animator.GetLayerIndex(carryLayerName);
            if (carryLayerIndex <= 0)
            {
                Debug.LogError("CarryPoseLayer: buat layer tambahan bernama Carry Layer. " +
                    "Jangan gunakan Base Layer untuk pose carry.", this);
                enabled = false;
                return;
            }

            int stateId = Animator.StringToHash(carryLayerName + ".CarryHold");
            if (!animator.HasState(carryLayerIndex, stateId))
            {
                Debug.LogError("CarryPoseLayer: buat state CarryHold langsung pada Carry Layer.", this);
                enabled = false;
                return;
            }

            animator.SetLayerWeight(carryLayerIndex, 0f);
            // Pose pertama dari clip CarryHold; state Speed harus 0.
            animator.Play(stateId, carryLayerIndex, 0f);
            hoseLayerIndex = animator.GetLayerIndex("Hose Layer");
            if (hoseLayerIndex > 0)
            {
                animator.Play(Animator.StringToHash("Hose Layer.HoseHold"), hoseLayerIndex, 0f);
                animator.SetLayerWeight(hoseLayerIndex, 0f);
            }
            initialized = true;
        }

        private void Update()
        {
            if (!initialized || !animator || !animator.isActiveAndEnabled) return;

            bool hasContext = TA.AdaptiveAnimation.AdaptiveAnimationManager.TryRead(interactionController, out var adaptation);
            var held = hasContext ? adaptation.Context.HeldObject :
                interactionController ? interactionController.HeldObject : null;
            bool holding = interactionController && interactionController.isActiveAndEnabled && held != null;
            bool wantsHose = holding && (hasContext ? adaptation.UsesHosePose : held is TA.AdaptiveAnimation.CooperativeHoseGrip);
            bool pickupFinished = interactionController && !interactionController.IsPickingUp;

            // Mulai blend saat Pickup bertransisi keluar agar lengan tidak turun
            // ke Idle lebih dulu. Event Grab tetap hanya milik clip Pickup.
            bool leavingPickup = false;
            if (animator.IsInTransition(0))
            {
                leavingPickup = animator.GetCurrentAnimatorStateInfo(0).fullPathHash == PickupStateId &&
                                animator.GetNextAnimatorStateInfo(0).fullPathHash != PickupStateId;
            }

            bool cooperative = interactionController && held is TA.AdaptiveAnimation.CooperativeCarryObject;
            float targetWeight = holding && !interactionController.IsPlacingDown &&
                (pickupFinished || leavingPickup || cooperative) ? 1f : 0f;
            // Leave some of the base locomotion in the upper body while the survivor's
            // support points keep the hands attached through the carry rig.
            if (targetWeight > 0f && held.TryGetComponent<TA.AdaptiveAnimation.SurvivorGripProvider>(out var survivor) &&
                survivor.isActiveAndEnabled)
                targetWeight = survivorAnimation && survivorAnimation.UsesShoulderPose ? 1f : .72f;
            if (hoseLayerIndex > 0)
            {
                float targetHose = wantsHose ? targetWeight : 0f;
                animator.SetLayerWeight(hoseLayerIndex, blendDuration <= 0f ? targetHose :
                    Mathf.MoveTowards(animator.GetLayerWeight(hoseLayerIndex), targetHose, Time.deltaTime / blendDuration));
                if (wantsHose) targetWeight = 0f;
            }
            float weight = animator.GetLayerWeight(carryLayerIndex);
            float nextWeight = blendDuration <= 0f ? targetWeight :
                Mathf.MoveTowards(weight, targetWeight, Time.deltaTime / blendDuration);
            animator.SetLayerWeight(carryLayerIndex, nextWeight);
        }

        private void OnDisable()
        {
            if (initialized && animator && animator.runtimeAnimatorController &&
                carryLayerIndex > 0 && carryLayerIndex < animator.layerCount)
                animator.SetLayerWeight(carryLayerIndex, 0f);
            if (initialized && animator && animator.runtimeAnimatorController &&
                hoseLayerIndex > 0 && hoseLayerIndex < animator.layerCount)
                animator.SetLayerWeight(hoseLayerIndex, 0f);
        }
    }
}
