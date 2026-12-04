using UnityEngine;

namespace TA.AdaptiveAnimation
{
    [DisallowMultipleComponent]
    [RequireComponent(typeof(VictimAI))]
    public sealed class SurvivorGripProvider : GripPointProvider
    {
        [System.Serializable]
        private struct SupportPose
        {
            [Tooltip("Survivor root offset in the player's CarryAnchor space.")]
            public Vector3 anchorOffset;
            [Tooltip("Yaw in CarryAnchor space. Turn a collapsed survivor across both arms.")]
            public float yaw;
            [Tooltip("Contact points in the survivor root's local space.")]
            public Vector3 leftHand;
            public Vector3 rightHand;
        }

        [SerializeField, Min(.01f)] private float pickupBlendDuration = .38f;
        [SerializeField] private SupportPose upright;
        [SerializeField] private SupportPose collapsed;

        private static readonly int CollapseState = Animator.StringToHash("Base Layer.Collapse");
        private VictimAI survivor;
        private Animator presentation;
        private HInteractions.Liftable item;
        internal SurvivorCarryAnimation ShoulderAnimation
        {
            get
            {
                if (!item) item = GetComponent<HInteractions.Liftable>();
                if (!item || item.Holders.Count != 1 || !(item.Holders[0] is HPlayer.InteractionController holder)) return null;
                var animation = holder.GetComponent<SurvivorCarryAnimation>();
                return animation && animation.UsesShoulderPose ? animation : null;
            }
        }
        internal float PickupBlendDuration => pickupBlendDuration;

        private void Awake()
        {
            survivor = GetComponent<VictimAI>();
            presentation = GetComponentInChildren<Animator>();
        }

        internal void GetCarryPose(out Vector3 offset, out Quaternion rotation)
        {
            var shoulder = ShoulderAnimation;
            if (shoulder) { shoulder.GetPose(out offset, out rotation); return; }
            var pose = ReadPose();
            offset = pose.anchorOffset;
            rotation = Quaternion.Euler(0f, pose.yaw, 0f);
        }

        public override bool TryGetGripPoints(out Vector3 pointA, out Vector3 pointB)
        {
            if (!survivor) survivor = GetComponent<VictimAI>();
            var pose = ReadPose();
            var shoulder = ShoulderAnimation;
            pointA = transform.TransformPoint(shoulder ? shoulder.LeftSupport : pose.leftHand);
            pointB = transform.TransformPoint(shoulder ? shoulder.RightSupport : pose.rightHand);
            return true;
        }

        private SupportPose ReadPose()
        {
            bool consciousCarry = survivor.currentState == VictimAI.VictimState.Cower;
            if (!consciousCarry && survivor.currentState != VictimAI.VictimState.Downed &&
                survivor.currentState != VictimAI.VictimState.Dead) return upright;
            if (!presentation || !presentation.isActiveAndEnabled || !presentation.runtimeAnimatorController)
                return collapsed;

            // Pickup remains available as the survivor falls. Advance the support pose
            // with that animation so an early grab does not apply the final pose at once.
            var state = presentation.GetCurrentAnimatorStateInfo(0);
            bool enteringCollapse = state.fullPathHash != CollapseState && presentation.IsInTransition(0);
            if (enteringCollapse)
                state = presentation.GetNextAnimatorStateInfo(0);
            if (state.fullPathHash != CollapseState) return upright;
            // The conscious pickup crossfades directly to the final lying frame.
            // Follow that crossfade with the support points instead of jumping ahead of the mesh.
            float progress = consciousCarry && enteringCollapse
                ? presentation.GetAnimatorTransitionInfo(0).normalizedTime : state.normalizedTime;
            if (progress >= 1f) return collapsed;

            float blend = Mathf.SmoothStep(0f, 1f, progress);
            return new SupportPose
            {
                anchorOffset = Vector3.LerpUnclamped(upright.anchorOffset, collapsed.anchorOffset, blend),
                yaw = Mathf.LerpAngle(upright.yaw, collapsed.yaw, blend),
                leftHand = Vector3.LerpUnclamped(upright.leftHand, collapsed.leftHand, blend),
                rightHand = Vector3.LerpUnclamped(upright.rightHand, collapsed.rightHand, blend)
            };
        }
    }
}
