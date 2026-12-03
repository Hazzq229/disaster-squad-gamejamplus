using HInteractions;
using HPlayer;
using UnityEngine;

namespace TA.AdaptiveAnimation
{
    /// <summary>Ground contact response for adapted props; carry keeps ownership of held bodies.</summary>
    [DisallowMultipleComponent, RequireComponent(typeof(Rigidbody))]
    public sealed class ScenePropPushable : MonoBehaviour
    {
        private Liftable item;
        private Rigidbody body;
        private ScenePropPushMode mode;
        private float weightLimit, force, maximumSpeed;
        private float lastPushTime = float.NegativeInfinity;
        private int lastPusher;
        private float supportedSince = -1f;
        private float lastSupportTime = float.NegativeInfinity;
        private BoxCollider shape;
        private readonly RaycastHit[] supportHits = new RaycastHit[16];

        public bool CanBePushed => mode == ScenePropPushMode.Pushable ||
            (mode == ScenePropPushMode.ByWeight && body && body.mass <= weightLimit);

        public void Configure(Liftable liftable, ScenePropPushMode pushMode, float maximumWeight, float pushForce, float speedLimit)
        {
            item = liftable;
            body = GetComponent<Rigidbody>();
            shape = GetComponent<BoxCollider>();
            mode = pushMode;
            weightLimit = Mathf.Max(0f, maximumWeight);
            force = Mathf.Max(0f, pushForce);
            maximumSpeed = Mathf.Max(.05f, speedLimit);
            // Keep the authored pose (including wall-mounted props) until actual
            // contact or the existing carry release makes this body dynamic.
        }

        private void OnCollisionEnter(Collision collision) => HandleCollision(collision);
        private void OnCollisionStay(Collision collision) => HandleCollision(collision);

        private void HandleCollision(Collision collision)
        {
            if (!item || !item.isActiveAndEnabled || item.IsLifted || !body) return;
            if (!CanBePushed)
            {
                // A dropped heavy object still falls and settles under gravity.
                // Once resting on static ground it regains its original fixed
                // behavior, rather than slowly being shoved by a velocity motor.
                if (Mathf.Abs(body.velocity.y) > .08f || body.angularVelocity.sqrMagnitude > .01f)
                    supportedSince = -1f;
                else if (!body.isKinematic && !collision.rigidbody)
                    for (int i = 0; i < collision.contactCount; i++)
                        if (collision.GetContact(i).normal.y > .7f)
                        {
                            if (Time.fixedTime - lastSupportTime > Time.fixedDeltaTime * 2.5f) supportedSince = -1f;
                            lastSupportTime = Time.fixedTime;
                            if (supportedSince < 0f) supportedSince = Time.fixedTime;
                            if (Time.fixedTime - supportedSince < .35f) break;
                            body.velocity = Vector3.zero;
                            body.angularVelocity = Vector3.zero;
                            body.isKinematic = true;
                            break;
                        }
                return;
            }

            var player = collision.rigidbody ? collision.rigidbody.GetComponent<ThirdPersonPlayerController>() : null;
            if (!player || player.IsKnockedBack || player.UsesCarryStrideDirection) return;
            var interaction = player.GetComponent<InteractionController>();
            if (interaction && (interaction.IsPickingUp || interaction.IsPlacingDown || interaction.ExternalInteractionLocked)) return;
            Vector2 input = player.RequestedMove;
            if (input.sqrMagnitude < .01f) return;
            int pusher = player.GetInstanceID();
            if (lastPusher == pusher && lastPushTime == Time.fixedTime) return;

            Vector3 desired = new Vector3(input.x, 0f, input.y);
            Vector3 normal = Vector3.zero;
            float pressure = 0f;
            for (int i = 0; i < collision.contactCount; i++)
            {
                Vector3 contactNormal = collision.GetContact(i).normal;
                if (Mathf.Abs(contactNormal.y) > .65f) continue;
                contactNormal.y = 0f;
                contactNormal.Normalize();
                if (Vector3.Dot(contactNormal, body.worldCenterOfMass - player.transform.position) < 0f) contactNormal = -contactNormal;
                float into = Vector3.Dot(desired, contactNormal);
                if (into > pressure) { pressure = into; normal = contactNormal; }
            }
            if (pressure <= .1f) return;
            if (body.isKinematic && !HasSupport()) return;

            lastPusher = pusher;
            lastPushTime = Time.fixedTime;
            if (body.isKinematic)
            {
                body.isKinematic = false;
                body.useGravity = true;
                body.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
                body.interpolation = RigidbodyInterpolation.Interpolate;
            }
            float targetSpeed = Mathf.Min(maximumSpeed, player.UnladenMoveSpeed) * Mathf.Clamp01(pressure);
            float missingSpeed = targetSpeed - Vector3.Dot(body.velocity, normal);
            if (missingSpeed > 0f)
                body.AddForce(normal * Mathf.Min(force * pressure, missingSpeed * body.mass / Time.fixedDeltaTime), ForceMode.Force);
            body.WakeUp();
        }

        private bool HasSupport()
        {
            if (!shape) return false;
            Bounds bounds = shape.bounds;
            for (int p = 0; p < 5; p++)
            {
                Vector3 origin = bounds.center;
                origin.y = bounds.min.y + .04f;
                if (p > 0)
                {
                    origin.x += bounds.extents.x * .8f * (p <= 2 ? -1f : 1f);
                    origin.z += bounds.extents.z * .8f * ((p & 1) == 0 ? -1f : 1f);
                }
                int count = Physics.RaycastNonAlloc(origin, Vector3.down, supportHits, .14f,
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                for (int i = 0; i < count; i++)
                {
                    var hit = supportHits[i];
                    if (hit.collider.attachedRigidbody != body && hit.normal.y > .7f &&
                        !hit.collider.GetComponentInParent<ThirdPersonPlayerController>() &&
                        !hit.collider.GetComponentInParent<VictimAI>()) return true;
                }
            }
            return false;
        }
    }
}
