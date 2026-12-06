using System;
using UnityEngine;

/// <summary>Small, collision-checked height corrections for upright Rigidbody walkers.</summary>
public sealed class LowObstacleTraversal
{
    [Serializable]
    public sealed class Settings
    {
        [Min(0f), Tooltip("Maximum low obstacle height in metres. Zero disables stepping.")]
        public float maximumHeight = .18f;
        [Min(.1f), Tooltip("Vertical speed while stepping onto or off a low obstacle.")]
        public float heightSpeed = 1.5f;
    }

    private const float Skin = .006f;
    private readonly Rigidbody body;
    private readonly CapsuleCollider capsule;
    private readonly Settings settings;
    private readonly RaycastHit[] hits = new RaycastHit[32];
    private readonly Collider[] overlaps = new Collider[32];
    private bool stepping;
    private float baseY, baseFloor;
    private Vector3 previousPosition;
    private Func<float, float> constrainHeight;

    public LowObstacleTraversal(Rigidbody body, CapsuleCollider capsule, Settings settings)
    {
        this.body = body;
        this.capsule = capsule;
        this.settings = settings;
        previousPosition = body.position;
    }

    public void Move(Vector3 velocity, Func<float, float> heightLimit = null)
    {
        constrainHeight = heightLimit;
        if (!body || body.isKinematic || !capsule || !capsule.enabled || capsule.direction != 1 || settings.maximumHeight <= 0f) return;
        if ((body.position - previousPosition).sqrMagnitude > 1f) stepping = false;
        previousPosition = body.position;
        velocity.y = 0f;
        GetCapsule(out var bottom, out var top, out float radius);
        float foot = bottom.y - radius;
        // Complete the upward correction before settling. Lowering first would
        // undo every partial step while the centre is still behind its edge.
        if (velocity.sqrMagnitude > .0001f && TryStep(velocity, bottom, top, radius, foot)) return;
        if (stepping) Settle(bottom, top, radius, foot);
        previousPosition = body.position;
    }

    private bool TryStep(Vector3 velocity, Vector3 bottom, Vector3 top, float radius, float foot)
    {
        Vector3 direction = velocity.normalized;
        if (!Ground(new Vector3(bottom.x, foot + .03f, bottom.z), settings.maximumHeight + .12f, out var support)) return false;
        float floor = support.point.y;
        float distance = radius + velocity.magnitude * Time.fixedDeltaTime + .05f;
        // Probe the whole step-height band: a thin fallen frame may sit a few
        // centimetres above the floor, beyond a single ankle-height ray.
        float halfHeight = (settings.maximumHeight - Skin) * .5f;
        if (halfHeight <= 0f) return false;
        Vector3 origin = new Vector3(bottom.x, floor + Skin + halfHeight, bottom.z);
        int count = Physics.BoxCastNonAlloc(origin, new Vector3(Skin, halfHeight, Skin), direction,
            hits, Quaternion.identity, distance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        if (count == hits.Length) return false;
        RaycastHit obstacle = default;
        float nearest = float.PositiveInfinity;
        for (int i = 0; i < count; i++)
            if (Surface(hits[i].collider) && hits[i].distance < nearest && hits[i].normal.y < .5f)
            { obstacle = hits[i]; nearest = hits[i].distance; }
        if (!obstacle.collider) return false;

        Vector3 probe = obstacle.point + direction * .035f;
        probe.y = floor + settings.maximumHeight + Skin;
        if (!Ground(probe, settings.maximumHeight + Skin * 2f, out var tread)) return false;
        float rise = tread.point.y - floor;
        if (rise <= Skin || rise > settings.maximumHeight || tread.normal.y < .75f) return false;
        float lift = tread.point.y + Skin - foot;
        if (lift <= 0f) return stepping;
        Vector3 fullLift = Vector3.up * lift;
        Vector3 next = direction * velocity.magnitude * Time.fixedDeltaTime;
        // A low object is only a step if the entire capsule fits above it and
        // can advance there. Never skip the wall/ceiling checks to get unstuck.
        if (!Clear(bottom + fullLift, top + fullLift, radius) ||
            !Clear(bottom + fullLift + next, top + fullLift + next, radius) ||
            BlockedUp(bottom, top, radius, lift)) return false;
        if (!stepping) { stepping = true; baseY = body.position.y; baseFloor = floor; }
        ShiftHeight(Mathf.Min(lift, settings.heightSpeed * Time.fixedDeltaTime));
        previousPosition = body.position;
        return true;
    }

    private void Settle(Vector3 bottom, Vector3 top, float radius, float foot)
    {
        float highest = baseFloor;
        // Keep support until the trailing edge clears the obstacle.
        for (int i = 0; i < 5; i++)
        {
            Vector3 offset = i == 0 ? Vector3.zero : i == 1 ? Vector3.right : i == 2 ? Vector3.left : i == 3 ? Vector3.forward : Vector3.back;
            Vector3 probe = new Vector3(bottom.x, foot + .04f, bottom.z) + offset * radius * .65f;
            if (Ground(probe, settings.maximumHeight + .12f, out var support)) highest = Mathf.Max(highest, support.point.y);
        }
        float desired = Mathf.Max(baseY, body.position.y + highest + Skin - foot);
        float lower = Mathf.Min(body.position.y - desired, settings.heightSpeed * Time.fixedDeltaTime);
        if (lower > 0f && Clear(bottom - Vector3.up * lower, top - Vector3.up * lower, radius))
            ShiftHeight(-lower);
        if (body.position.y <= baseY + Skin) stepping = false;
    }

    private void ShiftHeight(float delta)
    {
        if (constrainHeight != null) delta *= Mathf.Clamp01(constrainHeight(delta));
        if (Mathf.Abs(delta) < .000001f) return;
        body.position += Vector3.up * delta;
        // PhysX restores the locked Y pose at simulation time unless its
        // transform pose is updated too. Keep the established planar constraint.
        if ((body.constraints & RigidbodyConstraints.FreezePositionY) != 0)
            body.transform.position = body.position;
        else if (delta > 0f && body.velocity.y < 0f)
        {
            Vector3 velocity = body.velocity;
            velocity.y = 0f;
            body.velocity = velocity;
        }
    }

    private void GetCapsule(out Vector3 bottom, out Vector3 top, out float radius)
    {
        Vector3 scale = capsule.transform.lossyScale;
        radius = capsule.radius * Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.z));
        float half = Mathf.Max(0f, capsule.height * Mathf.Abs(scale.y) * .5f - radius);
        Vector3 center = capsule.transform.TransformPoint(capsule.center) + body.position - body.transform.position;
        bottom = center - Vector3.up * half;
        top = center + Vector3.up * half;
    }

    private bool Solid(Collider other) => other && other.enabled && !other.isTrigger &&
        other.attachedRigidbody != body && !Physics.GetIgnoreLayerCollision(capsule.gameObject.layer, other.gameObject.layer) &&
        !Physics.GetIgnoreCollision(capsule, other);

    private bool Surface(Collider other) => Solid(other) && !other.GetComponentInParent<VictimAI>() &&
        !other.GetComponentInParent<ThirdPersonPlayerController>();

    private bool Ground(Vector3 origin, float distance, out RaycastHit ground)
    {
        ground = default;
        int count = Physics.RaycastNonAlloc(origin, Vector3.down, hits, distance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        if (count == hits.Length) return false;
        float nearest = float.PositiveInfinity;
        for (int i = 0; i < count; i++)
            if (Surface(hits[i].collider) && hits[i].normal.y >= .75f && hits[i].distance < nearest)
            { ground = hits[i]; nearest = hits[i].distance; }
        return ground.collider;
    }

    private bool Clear(Vector3 bottom, Vector3 top, float radius)
    {
        int count = Physics.OverlapCapsuleNonAlloc(bottom, top, Mathf.Max(.01f, radius - Skin), overlaps,
            Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        if (count == overlaps.Length) return false;
        for (int i = 0; i < count; i++) if (Solid(overlaps[i])) return false;
        return true;
    }

    private bool BlockedUp(Vector3 bottom, Vector3 top, float radius, float distance)
    {
        int count = Physics.CapsuleCastNonAlloc(bottom, top, radius - Skin, Vector3.up, hits, distance,
            Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        if (count == hits.Length) return true;
        for (int i = 0; i < count; i++)
            if (Solid(hits[i].collider) && hits[i].normal.y < -.1f) return true;
        return false;
    }
}
