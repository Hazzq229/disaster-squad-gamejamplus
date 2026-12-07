using UnityEngine;

namespace TA.AdaptiveAnimation
{
    /// <summary>
    /// Demo-only helper for Room 2's fire wall: keeps a solid child barrier collider active
    /// while the attached Fire is still lit so players must extinguish the fire first before
    /// crossing to rescue the survivors.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Fire))]
    public sealed class DemoFireBarrierBlocker : MonoBehaviour
    {
        [SerializeField] private Collider blockerCollider;
        [SerializeField, Range(0.01f, 0.5f)] private float extinguishedThreshold = 0.05f;

        private Fire fire;

        private void Awake()
        {
            fire = GetComponent<Fire>();
            if (!blockerCollider)
            {
                var child = transform.Find("FireBarrierCollider");
                if (child) blockerCollider = child.GetComponent<Collider>();
            }
        }

        private void Update()
        {
            if (!fire || !blockerCollider) return;
            bool shouldBlock = fire.isActiveAndEnabled && fire.GetIntensity() > extinguishedThreshold;
            if (blockerCollider.enabled != shouldBlock)
                blockerCollider.enabled = shouldBlock;
        }
    }
}
