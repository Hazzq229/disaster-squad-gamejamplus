using HGame.Objects;
using HPlayer;
using UnityEngine;

namespace TA.AdaptiveAnimation
{
    [DisallowMultipleComponent]
    [RequireComponent(typeof(CooperativeCarryObject), typeof(VictimAI))]
    public sealed class OverheadSurvivorGrip : GripPointProvider
    {
        [SerializeField] private Animator visual;
        [Tooltip("Local offset that centers the lying model between the two holders.")]
        [SerializeField] private Vector3 centeredVisualOffset = new Vector3(.05f, 0f, 1.04f);
        [Tooltip("Support beneath the legs, relative to the centered survivor root.")]
        [SerializeField] private Vector3 frontSupport = new Vector3(0f, -.46f, .46f);
        [Tooltip("Support beneath the upper body, relative to the centered survivor root.")]
        [SerializeField] private Vector3 backSupport = new Vector3(0f, -.44f, -.46f);
        [SerializeField] private Vector3 frontHandSpread = Vector3.right * .15f;
        [SerializeField] private Vector3 backHandSpread = Vector3.left * .15f;
        [Tooltip("Local bounds of the fallen mesh before centering, including the head and feet.")]
        [SerializeField] private Bounds fallenBounds = new Bounds(new Vector3(-.075f, 0f, -1.26f),
            new Vector3(1.77f, 1.05f, 2.2f));
        // Measured across the Badak collapse clip. Separate phases keep the
        // standing crown and the extended head from making one oversized box.
        private static readonly Bounds[] FallVolumes =
        {
            new Bounds(new Vector3(.08f, .50f, -.12f), new Vector3(1.72f, 2.08f, 1.72f)),
            new Bounds(new Vector3(-.02f, .42f, -1.06f), new Vector3(1.98f, 1.92f, 2.60f)),
            new Bounds(new Vector3(-.075f, .07f, -1.26f), new Vector3(1.77f, 1.20f, 2.20f))
        };
        // Mesh sections of the tucked pose from the head to the legs.
        private static readonly Bounds[] DoorVolumes =
        {
            new Bounds(new Vector3(-.237f, .004f, -2.041f), new Vector3(.74f, 1.03f, .605f)),
            new Bounds(new Vector3(-.119f, .006f, -1.50f), new Vector3(.87f, 1.025f, .52f)),
            new Bounds(new Vector3(-.025f, -.019f, -.985f), new Vector3(1.13f, 1.035f, .55f)),
            new Bounds(new Vector3(-.032f, -.028f, -.458f), new Vector3(1.10f, 1.015f, .545f))
        };

        private CooperativeCarryObject team;
        private VictimAI survivor;
        private Vector3 restingVisualPosition;
        private float centered;
        private Collider[] nearbySolids = new Collider[16];
        private Rigidbody body;
        private static readonly float[] AlternativeHeadings = { 0f, 30f, -30f, 60f, -60f, 90f, -90f };
        private const float TuckedArmWeight = .55f;
        private const float DoorApproachDistance = 3.85f;
        private const float DoorClearDistance = 2.05f;
        private readonly Transform[] arms = new Transform[8];
        private readonly Quaternion[] restingArms = new Quaternion[8];
        private DoorInteractable passageDoor;
        private float doorTuck;

        private void Awake()
        {
            team = GetComponent<CooperativeCarryObject>();
            body = GetComponent<Rigidbody>();
            survivor = GetComponent<VictimAI>();
            if (!visual) visual = GetComponentInChildren<Animator>();
            if (!visual) return;
            restingVisualPosition = visual.transform.localPosition;
            foreach (var bone in visual.GetComponentsInChildren<Transform>())
            {
                switch (bone.name)
                {
                    case "shoulder.L": arms[0] = bone; break;
                    case "upper_arm.L": arms[1] = bone; break;
                    case "forearm.L": arms[2] = bone; break;
                    case "hand.L": arms[3] = bone; break;
                    case "shoulder.R": arms[4] = bone; break;
                    case "upper_arm.R": arms[5] = bone; break;
                    case "forearm.R": arms[6] = bone; break;
                    case "hand.R": arms[7] = bone; break;
                }
            }
        }

        internal bool IsApproachingDoor(Vector3 direction)
        {
            passageDoor = FindPassage(DoorApproachDistance, passageDoor ? 1.65f : .95f);
            return passageDoor && Mathf.Abs(Vector3.Dot(direction, passageDoor.transform.forward)) >= .55f;
        }

        internal bool DoorPoseReady => doorTuck >= TuckedArmWeight;
        private DoorInteractable FindPassage(float distance, float lateralDistance = .78f)
        {
            DoorInteractable closest = null;
            foreach (var door in DoorInteractable.ActiveDoors)
            {
                if (!door || !door.IsOpen || !door.isActiveAndEnabled) continue;
                Vector3 delta = body.position - door.transform.position;
                if (Mathf.Abs(delta.y) > 1.6f ||
                    Mathf.Abs(Vector3.Dot(delta, door.transform.right)) > lateralDistance) continue;
                float axial = Mathf.Abs(Vector3.Dot(delta, door.transform.forward));
                if (axial > distance) continue;
                distance = axial;
                closest = door;
            }
            return closest;
        }

        private void LateUpdate()
        {
            for (int i = 0; i < arms.Length; i++)
                if (!arms[i]) return;

            // This pose is applied to the frozen collapse frame. Restore the
            // original bone rotations whenever the survivor is outside the passage.
            bool carrying = team.State == CooperativeCarryState.Carrying;
            if (passageDoor && (Mathf.Abs(Vector3.Dot(body.position - passageDoor.transform.position,
                passageDoor.transform.forward)) > DoorApproachDistance ||
                Mathf.Abs(Vector3.Dot(body.position - passageDoor.transform.position, passageDoor.transform.right)) > 1.65f))
                passageDoor = null;
            bool needsClearance = carrying && (passageDoor && passageDoor.IsOpen ||
                FindPassage(doorTuck > 0f ? DoorClearDistance : 1.8f));
            if (doorTuck > 0f && !needsClearance && TouchesWall(body.position, body.rotation, centered))
                needsClearance = true;
            if (doorTuck == 0f)
            {
                if (!needsClearance) return;
                for (int i = 0; i < arms.Length; i++) restingArms[i] = arms[i].localRotation;
            }
            else if (!carrying && survivor.currentState != VictimAI.VictimState.Downed &&
                survivor.currentState != VictimAI.VictimState.Dead && !team.HasOverheadSupportPose)
            {
                doorTuck = 0f;
                return;
            }

            doorTuck = Mathf.MoveTowards(doorTuck, needsClearance ? TuckedArmWeight : 0f, Time.deltaTime * 4f);
            for (int i = 0; i < arms.Length; i++) arms[i].localRotation = restingArms[i];
            TuckArm(0, -.1f);
            TuckArm(4, .1f);
        }

        private void TuckArm(int firstBone, float side)
        {
            Vector3 direction = (transform.forward - transform.up * .09f + transform.right * side).normalized;
            for (int i = firstBone; i < firstBone + 3; i++)
            {
                var bone = arms[i];
                var bend = Quaternion.FromToRotation(arms[i + 1].position - bone.position, direction);
                bone.rotation = Quaternion.Slerp(Quaternion.identity, bend, doorTuck) * bone.rotation;
            }
        }

        private void Update()
        {
            if (!visual) return;
            var state = survivor.currentState;
            bool keepGroundedPose = team.SetDownByBothHolders &&
                (team.Holders.Count > 0 || state == VictimAI.VictimState.Downed || state == VictimAI.VictimState.Dead);
            float target = team.Holders.Count == 2 || keepGroundedPose ? 1f : 0f;
            if (centered == target) return;
            float next = Mathf.MoveTowards(centered, target, Time.deltaTime / .42f);
            if (TouchesWall(body.position, body.rotation, next)) return;
            centered = next;
            visual.transform.localPosition = restingVisualPosition +
                centeredVisualOffset * Mathf.SmoothStep(0f, 1f, centered);
        }

        // The fall clip extends more than two metres behind the upright physics capsule.
        // Select its ground direction before the first animation frame, keeping the feet
        // at their original position whenever there is room to fall around them.
        internal void PrepareFall(Rigidbody root)
        {
            if (!FallFits(root.position, root.rotation))
            {
                var start = root.position;
                var yaw = root.rotation;
                for (int ring = 0; ring <= 3; ring++)
                    for (int i = 0; i < 16; i++)
                    {
                        int step = (i + 1) / 2 * ((i & 1) == 0 ? -1 : 1);
                        Quaternion facing = Quaternion.AngleAxis(step * 22.5f, Vector3.up) * yaw;
                        Vector3 offset = facing * Vector3.forward * (.25f * ring);
                        if (TryFallPose(start + offset, facing) ||
                            (ring > 0 && TryFallPose(start - offset, facing))) return;
                    }

                bool TryFallPose(Vector3 point, Quaternion facing)
                {
                    if (!FallFits(point, facing)) return false;
                    Vector3 delta = point - start;
                    if (delta.sqrMagnitude > 0f && root.SweepTest(delta.normalized, out _, delta.magnitude,
                        QueryTriggerInteraction.Ignore)) return false;
                    root.position = point;
                    root.rotation = facing;
                    transform.SetPositionAndRotation(point, facing);
                    return true;
                }
            }
        }

        private bool FallFits(Vector3 position, Quaternion rotation)
        {
            foreach (var volume in FallVolumes)
                if (TouchesWall(position, rotation, volume)) return false;
            return true;
        }

        internal float WallCheckRadius
        {
            get
            {
                Vector3 center = fallenBounds.center + centeredVisualOffset * Mathf.SmoothStep(0f, 1f, centered);
                return Vector3.Scale(center, transform.lossyScale).magnitude +
                    Vector3.Scale(fallenBounds.extents, transform.lossyScale).magnitude;
            }
        }

        internal bool CarriedMeshTouchesWall(Vector3 rootPosition, Quaternion rootRotation)
        {
            if (team.Holders.Count == 0) return false;
            if (!DoorPoseReady) return TouchesWall(rootPosition, rootRotation, centered);
            return DoorMeshTouchesWall(rootPosition, rootRotation);
        }

        internal bool DoorMeshTouchesWall(Vector3 rootPosition, Quaternion rootRotation)
        {
            Vector3 offset = centeredVisualOffset * Mathf.SmoothStep(0f, 1f, centered);
            foreach (var section in DoorVolumes)
            {
                var volume = section;
                volume.center += offset;
                if (TouchesWall(rootPosition, rootRotation, volume)) return true;
            }
            return false;
        }

        private bool TouchesWall(Vector3 rootPosition, Quaternion rootRotation, float centering)
        {
            var volume = fallenBounds;
            volume.center += centeredVisualOffset * Mathf.SmoothStep(0f, 1f, centering);
            return TouchesWall(rootPosition, rootRotation, volume);
        }

        private bool TouchesWall(Vector3 rootPosition, Quaternion rootRotation, Bounds volume)
        {
            Vector3 scale = transform.lossyScale;
            Vector3 center = rootPosition + rootRotation * Vector3.Scale(volume.center, scale);
            Vector3 half = Vector3.Scale(volume.extents, scale);
            int count;
            while ((count = Physics.OverlapBoxNonAlloc(center, half, nearbySolids, rootRotation,
                ~0, QueryTriggerInteraction.Ignore)) == nearbySolids.Length)
                System.Array.Resize(ref nearbySolids, nearbySolids.Length * 2);
            for (int i = 0; i < count; i++)
            {
                var other = nearbySolids[i];
                if (other.bounds.max.y <= center.y - half.y + .04f) continue;
                var otherBody = other.attachedRigidbody;
                if (!otherBody || (otherBody != body && (other.GetComponentInParent<DoorInteractable>() ||
                    other.GetComponentInParent<PushableDoor>()))) return true;
            }
            return false;
        }

        public override bool TryGetGripPoints(out Vector3 left, out Vector3 right)
        {
            left = right = default;
            return false;
        }

        // Search only when a pair takes hold. A fixed stance behind the fallen
        // body can be inside a chair, or require the rescuers to walk through one another.
        internal bool TryPlanLift(Rigidbody[] bodies, CarryMotionGuard guard, float halfSpan,
            float liftHeight, Vector3[] positions, Quaternion[] rotations)
        {
            var front = bodies[1].position;
            var back = bodies[2].position;
            var origin = bodies[0].position;
            var mid = (front + back) * .5f;
            mid.y = origin.y;
            var firstDirection = Vector3.ProjectOnPlane(bodies[0].rotation * Vector3.forward, Vector3.up).normalized;
            if (TryFormation(origin, firstDirection)) return true;

            var alongPlayers = Vector3.ProjectOnPlane(front - back, Vector3.up).normalized;
            if (alongPlayers.sqrMagnitude < .01f) alongPlayers = firstDirection;
            foreach (float angle in AlternativeHeadings)
            {
                var direction = Quaternion.AngleAxis(angle, Vector3.up) * alongPlayers;
                if (TryFormation(mid, direction) || TryFormation(Vector3.Lerp(mid, origin, .5f), direction) ||
                    TryFormation(origin, direction)) return true;
            }
            return false;

            bool TryFormation(Vector3 center, Vector3 direction)
            {
                var startSpan = Vector3.ProjectOnPlane(front - back, Vector3.up);
                var spanChange = direction * (2f * halfSpan) - startSpan;
                float closest = Mathf.Clamp01(-Vector3.Dot(startSpan, spanChange) /
                    Mathf.Max(.0001f, spanChange.sqrMagnitude));
                float clearance = bodies[1].GetComponent<CapsuleCollider>().bounds.extents.x +
                    bodies[2].GetComponent<CapsuleCollider>().bounds.extents.x;
                if ((startSpan + closest * spanChange).magnitude < Mathf.Min(clearance, startSpan.magnitude) - .01f)
                    return false;
                positions[0] = center;
                positions[1] = center + direction * halfSpan;
                positions[2] = center - direction * halfSpan;
                positions[1].y = front.y;
                positions[2].y = back.y;
                rotations[0] = rotations[2] = Quaternion.LookRotation(direction);
                rotations[1] = Quaternion.LookRotation(-direction);
                if (TouchesWall(center, rotations[0], 1f)) return false;
                if (guard.Limit(positions, rotations) < .999f) return false;

                // The upright navigation capsule is the Badak's solid collider at lift time.
                var capsule = bodies[0].GetComponent<CapsuleCollider>();
                float radius = capsule.bounds.extents.x;
                var axis = Vector3.up * Mathf.Max(0f, capsule.bounds.extents.y - radius);
                var from = center + capsule.bounds.center - bodies[0].position;
                foreach (var hit in Physics.CapsuleCastAll(from - axis, from + axis, radius,
                    Vector3.up, Mathf.Max(0f, liftHeight - center.y), ~0, QueryTriggerInteraction.Ignore))
                {
                    // A cast starting in floor contact reports distance zero and a downward
                    // normal even though the capsule is lifting away from the floor.
                    float footY = from.y - axis.y - radius;
                    if (hit.distance == 0f && hit.collider.bounds.max.y <= footY + .01f) continue;
                    if (hit.normal.y < -.01f && hit.rigidbody != bodies[0] && hit.rigidbody != bodies[1] &&
                        hit.rigidbody != bodies[2] && !Physics.GetIgnoreLayerCollision(capsule.gameObject.layer,
                            hit.collider.gameObject.layer)) return false;
                }
                return true;
            }
        }

        public override bool TryGetGripPoints(InteractionController holder, out Vector3 left, out Vector3 right)
        {
            left = right = default;
            if (!team || !team.HasOverheadSupportPose) return false;
            CarryRole role = team.GetRole(holder);
            if (role == CarryRole.None) return false;
            bool front = role == CarryRole.Front;
            var support = front ? frontSupport : backSupport;
            var spread = front ? frontHandSpread : backHandSpread;
            support += centeredVisualOffset * (Mathf.SmoothStep(0f, 1f, centered) - 1f);
            left = transform.TransformPoint(support + spread);
            right = transform.TransformPoint(support - spread);
            return true;
        }
    }
}
