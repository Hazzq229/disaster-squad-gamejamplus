using HInteractions;
using UnityEngine;

namespace TA.AdaptiveAnimation
{
    /// <summary>
    /// Adds responsive inertia sway, subtle breathing/bob, and clean dynamic Rigidbody settling
    /// to carried NPCs (both 1P Tupai and 2P Badak) without ever accumulating bone rotations
    /// across frames on unkeyed or paused animator bones.
    /// </summary>
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(120)]
    [RequireComponent(typeof(Liftable), typeof(Rigidbody))]
    [AddComponentMenu("TA/Adaptive Animation/Dynamic Carried NPC Motion")]
    public sealed class DynamicCarriedNpcMotion : MonoBehaviour
    {
        [Header("Dynamic Carry Sway (Secondary Inertia)")]
        [SerializeField, Range(0f, 20f)] private float maxSwayDegrees = 10f;
        [SerializeField, Min(0.5f)] private float swayResponsiveness = 6f;
        [SerializeField, Min(0.5f)] private float swayDamping = 6f;
        [SerializeField, Range(0f, 8f)] private float breathingDegrees = 2.5f;
        [SerializeField, Min(0.2f)] private float breathingRate = 2.4f;

        [Header("Non-Static Release Physics")]
        [SerializeField] private bool ensureDynamicOnRelease = true;
        [SerializeField, Range(0f, 1f)] private float releaseVelocityCarryRatio = 0.45f;

        private struct SafeBoneSlot
        {
            public Transform bone;
            public Quaternion baseLocal;
            public Quaternion lastWrittenLocal;
            public bool initialized;

            public void Bind(Transform target)
            {
                bone = target;
                if (bone)
                {
                    baseLocal = bone.localRotation;
                    lastWrittenLocal = bone.localRotation;
                    initialized = true;
                }
            }

            public void ApplyWorldDelta(Quaternion worldDelta)
            {
                if (!bone || !initialized) return;
                // If Animator overwrote this bone since last frame, adopt that animated pose as base.
                // Otherwise restore baseLocal first so deltas NEVER accumulate or spin unkeyed bones.
                if (Quaternion.Angle(bone.localRotation, lastWrittenLocal) > 0.02f)
                    baseLocal = bone.localRotation;
                else
                    bone.localRotation = baseLocal;

                bone.rotation = worldDelta * bone.rotation;
                lastWrittenLocal = bone.localRotation;
            }

            public void RestoreIfUnchanged()
            {
                if (!bone || !initialized) return;
                if (Quaternion.Angle(bone.localRotation, lastWrittenLocal) <= 0.02f)
                    bone.localRotation = baseLocal;
                lastWrittenLocal = bone.localRotation;
            }
        }

        private Liftable liftable;
        private Rigidbody body;
        private SideBySideSurvivorGrip sideBySideGrip;
        private Animator visualAnimator;
        private SafeBoneSlot spineSlot, chestSlot, headSlot;
        private Vector3 lastPosition;
        private Vector3 smoothedVelocity;
        private Vector3 prevVelocity;
        private Vector2 swayAngle;
        private Vector2 swayVelocity;
        private bool wasLifted;
        private float phase;

        private void Awake()
        {
            liftable = GetComponent<Liftable>();
            body = GetComponent<Rigidbody>();
            sideBySideGrip = GetComponent<SideBySideSurvivorGrip>();
            visualAnimator = GetComponentInChildren<Animator>(false);
            lastPosition = transform.position;
            CacheBones();
        }

        private void CacheBones()
        {
            if (!visualAnimator) return;
            foreach (var bone in visualAnimator.GetComponentsInChildren<Transform>(true))
            {
                switch (bone.name)
                {
                    case "spine.001": spineSlot.Bind(bone); break;
                    case "spine.003": chestSlot.Bind(bone); break;
                    case "spine.006": headSlot.Bind(bone); break;
                }
            }
        }

        private void FixedUpdate()
        {
            float dt = Mathf.Max(0.0001f, Time.fixedDeltaTime);
            Vector3 rawVel = (transform.position - lastPosition) / dt;
            lastPosition = transform.position;
            prevVelocity = smoothedVelocity;
            smoothedVelocity = Vector3.Lerp(smoothedVelocity, rawVel, 1f - Mathf.Exp(-12f * dt));

            bool isLifted = liftable && liftable.IsLifted;
            if (wasLifted && !isLifted && ensureDynamicOnRelease && body)
            {
                body.isKinematic = false;
                body.useGravity = true;
                Vector3 carryVel = smoothedVelocity * releaseVelocityCarryRatio;
                carryVel.y = Mathf.Min(0f, carryVel.y);
                body.velocity = carryVel;
                body.WakeUp();
            }
            wasLifted = isLifted;
        }

        private void LateUpdate()
        {
            bool sideBySideActive = sideBySideGrip && sideBySideGrip.isActiveAndEnabled && sideBySideGrip.IsActivelySupported;
            if (!liftable || !liftable.IsLifted)
            {
                swayAngle = Vector2.Lerp(swayAngle, Vector2.zero, 1f - Mathf.Exp(-8f * Mathf.Min(Time.deltaTime, 0.033f)));
                swayVelocity = Vector2.zero;
                if (!sideBySideActive)
                {
                    spineSlot.RestoreIfUnchanged();
                    chestSlot.RestoreIfUnchanged();
                    headSlot.RestoreIfUnchanged();
                }
                return;
            }

            float dt = Mathf.Min(Mathf.Max(0.0001f, Time.deltaTime), 0.033f);
            Vector3 accel = Vector3.ClampMagnitude((smoothedVelocity - prevVelocity) / Mathf.Max(0.0001f, Time.fixedDeltaTime), 12f);
            Vector3 localAccel = transform.InverseTransformDirection(accel);
            Vector3 localVel = transform.InverseTransformDirection(smoothedVelocity);

            Vector2 targetSway = new Vector2(
                Mathf.Clamp((-localAccel.z * 0.45f - localVel.z * 1.8f), -maxSwayDegrees, maxSwayDegrees),
                Mathf.Clamp((localAccel.x * 0.45f + localVel.x * 1.8f), -maxSwayDegrees, maxSwayDegrees));

            Vector2 springForce = (targetSway - swayAngle) * (swayResponsiveness * swayResponsiveness)
                                - swayVelocity * (2f * swayDamping);
            swayVelocity += springForce * dt;
            swayAngle += swayVelocity * dt;
            swayAngle = Vector2.ClampMagnitude(swayAngle, maxSwayDegrees);

            phase = Mathf.Repeat(phase + dt * (breathingRate + smoothedVelocity.magnitude * 2.2f), Mathf.PI * 2f);
            float breath = Mathf.Sin(phase) * breathingDegrees;

            Quaternion pitchRot = Quaternion.AngleAxis(swayAngle.x + breath, transform.right);
            Quaternion rollRot = Quaternion.AngleAxis(swayAngle.y, transform.forward);
            Quaternion combined = rollRot * pitchRot;

            // When SideBySideSurvivorGrip is actively posing Badak's spine/head, keep inertia subtle
            // on chest only and never fight or stack onto Badak's head bone.
            if (sideBySideActive)
            {
                Quaternion soft = Quaternion.Slerp(Quaternion.identity, combined, 0.30f);
                chestSlot.ApplyWorldDelta(soft);
            }
            else
            {
                spineSlot.ApplyWorldDelta(Quaternion.Slerp(Quaternion.identity, combined, 0.30f));
                chestSlot.ApplyWorldDelta(Quaternion.Slerp(Quaternion.identity, combined, 0.40f));
                headSlot.ApplyWorldDelta(Quaternion.Slerp(Quaternion.identity, combined, 0.50f));
            }
        }
    }
}
