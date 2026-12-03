using UnityEngine;

namespace TA.AdaptiveAnimation
{
    public enum ScenePropGripKind { BoxBounds, BoxSurface, ManualSingle }
    public enum ScenePropPushMode { ByWeight, Fixed, Pushable }

    /// <summary>Authored on the visual object, before the runtime adapter creates its carry root.</summary>
    [DisallowMultipleComponent]
    public sealed class ScenePropCarrySettings : MonoBehaviour
    {
        [SerializeField, Min(0f)] private float weightKg = 5f;
        [SerializeField] private bool requiresTwoPlayers;
        [Tooltip("Box Bounds: kontak pada bounds. Box Surface: kontak pada mesh readable. Manual Single: dua titik permukaan lokal untuk carry satu player, tanpa auto fit.")]
        [SerializeField] private ScenePropGripKind gripKind;
        [Tooltip("Manual Single: two surface contacts in this visual object's local space. Used only for single-player carry; collision bounds stay unchanged.")]
        [SerializeField] private Vector3 manualGripA;
        [SerializeField] private Vector3 manualGripB;
        [Header("Ground pushing")]
        [Tooltip("By Weight uses the level's light-object weight limit. Fixed blocks pushing; Pushable opts in regardless of weight. Carry requirements are independent.")]
        [SerializeField] private ScenePropPushMode pushMode;

        public float WeightKg => Mathf.Max(0f, weightKg);
        public bool RequiresTwoPlayers => requiresTwoPlayers;
        public ScenePropGripKind GripKind => gripKind;
        public Vector3 ManualGripA => transform.TransformPoint(manualGripA);
        public Vector3 ManualGripB => transform.TransformPoint(manualGripB);
        public ScenePropPushMode PushMode => pushMode;
    }
}
