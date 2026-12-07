using System.Collections.Generic;
using HInteractions;
using HPlayer;
using UnityEngine;

namespace TA.AdaptiveAnimation
{
    public enum CarryRole { None, Front, Back }
    public enum CooperativeCarryState { Idle, WaitingForPartner, Aligning, Carrying, Lowering }

    /// <summary>Opt-in, two-person carry with object-relative roles and one physics owner.</summary>
    [DefaultExecutionOrder(50)]
    [RequireComponent(typeof(BoxCollider), typeof(CarryAnimationLoad))]
    public sealed class CooperativeCarryObject : Liftable
    {
        [SerializeField] private CarryWeightSpeedProfile speedProfile;
        [Tooltip("Distance from the end of the collider to the player's root at closest stance, in metres.")]
        [SerializeField, Min(.1f)] private float stanceGap = .12f;
        [Tooltip("Additional backward room (slack distance) each player can step away from the object, in metres.")]
        [SerializeField, Range(0f, 0.8f)] private float backwardRoom = 0.35f;
        [SerializeField] private float frontGap;
        [SerializeField] private float backGap;
        [SerializeField, Min(.1f)] private float joinDistance = 1.3f;
        [SerializeField] private float carryHeightAbovePlayer = .399f;
        [SerializeField] private float gripHeightAboveCenter;
        private bool dynamicOnRelease;
        public void ConfigureProp(CarryWeightSpeedProfile profile, float gripHeight)
        {
            speedProfile = profile;
            gripHeightAboveCenter = gripHeight;
            carryHeightAbovePlayer = .399f - gripHeight;
            dynamicOnRelease = true;
        }
        [SerializeField, Min(.1f)] private float alignmentSpeed = 1.5f;
        [Header("Solo heavy carry")]
        [SerializeField, Range(.01f, .3f)] private float soloSpeedMultiplier = .12f;
        [SerializeField, Range(0f, 35f)] private float maximumSoloTilt = 25f;
        [SerializeField, Min(1f)] private float levelingDegreesPerSecond = 40f;
        [SerializeField] private CooperativeCarryState state;
        [SerializeField] private InteractionController frontHolder;
        [SerializeField] private InteractionController backHolder;
        [SerializeField] private Vector3 groupVelocity;
        [SerializeField] private Vector3 frontVelocity;
        [SerializeField] private Vector3 backVelocity;

        [Header("Cooperative Rotation Settings")]
        [Tooltip("Maximum turning speed while one player steers around the stationary partner, in degrees per second.")]
        [SerializeField, Min(10f)] private float turnSpeed = 90f;
        private float currentYaw;

        private BoxCollider shape;
        private OverheadSurvivorGrip overheadGrip;
        private SideBySideSurvivorGrip sideBySideGrip;
        private bool UsesSideBySide => sideBySideGrip && sideBySideGrip.isActiveAndEnabled;
        private bool UsesSurvivorCarry => overheadGrip || UsesSideBySide;
        private float survivorStanceInset;
        private VictimAI survivor;
        private CapsuleCollider survivorCapsule;
        private float restingHeightAboveHolder;
        private InteractionController releasingHolder;
        private float verticalStartY, verticalTargetY, verticalElapsed;
        private float handSetupTime;
        private float loweringBlockedTime;
        private bool verticalMotionStarted;
        private Vector3[] liftStances;
        private Quaternion[] liftFacings;
        private float nextLiftPlan;
        internal bool HasOverheadSupportPose { get; private set; }
        internal bool SetDownByBothHolders { get; private set; }
        private const float OverheadSetupDuration = .25f;
        private const float OverheadLiftDuration = 1.2f;
        private const float OverheadLowerDuration = 1.25f;
        private const float DoorStanceInset = .29f;
        private const float CarryInputDeadZone = .1f;
        private const float MinimumDirectionAgreement = .8660254f;
        private const float GroundClearance = .003f;
        private const float FloorTolerance = .008f;
        private bool savedKinematic, savedGravity;
        private RigidbodyInterpolation savedInterpolation;
        private CollisionDetectionMode savedCollisionMode;
        private RigidbodyConstraints savedConstraints;
        private Quaternion levelRotation;
        private Vector3 soloPivot;
        private Vector3 soloLocalPivot;
        private Quaternion soloTiltTarget;
        private bool pendingSoloTilt;
        private CarryRole firstRole;
        private Vector3 frontEffort, backEffort;
        private readonly List<(Collider a, Collider b)> ignoredCollisions = new();
        private readonly List<Rigidbody> supportedLoads = new();
        private Collider[] supportedLoadContacts = new Collider[16];
        private CarryMotionGuard motionGuard;
        private InteractionController sampledFront, sampledBack;
        private Vector3 previousFront, previousBack, previousObject;
        private bool sampledObject;
        private float motionStartFrontGap, motionStartBackGap;
        private Rigidbody[] motionBodies;

        private void SampleMotion()
        {
            float dt = Time.fixedDeltaTime;
            groupVelocity = sampledObject && Holders.Count > 0 ? (Rigidbody.position - previousObject) / dt : Vector3.zero;
            previousObject = Rigidbody.position; sampledObject = Holders.Count > 0;
            frontVelocity = frontHolder && sampledFront == frontHolder ?
                (frontHolder.GetComponent<Rigidbody>().position - previousFront) / dt : Vector3.zero;
            backVelocity = backHolder && sampledBack == backHolder ?
                (backHolder.GetComponent<Rigidbody>().position - previousBack) / dt : Vector3.zero;
            sampledFront = frontHolder; sampledBack = backHolder;
            if (frontHolder) previousFront = frontHolder.GetComponent<Rigidbody>().position;
            if (backHolder) previousBack = backHolder.GetComponent<Rigidbody>().position;
        }

        private void EnsureMotionGuard()
        {
            if (motionGuard != null) return;
            var bodies = new List<Rigidbody> { Rigidbody };
            if (frontHolder) bodies.Add(frontHolder.GetComponent<Rigidbody>());
            if (backHolder) bodies.Add(backHolder.GetComponent<Rigidbody>());
            motionBodies = bodies.ToArray();
            motionGuard = new CarryMotionGuard(supportedLoads, motionBodies);
        }

        internal CarryMotionGuard CreatePlacementGuard(Rigidbody[] bodies)
        {
            // Cargo resting on the table travels with its support, including the
            // small clearance correction during the last holder's placement.
            RefreshSupportedLoads();
            return new CarryMotionGuard(supportedLoads, bodies);
        }

        private void PrepareSupportedLoad(Rigidbody load)
        {
            if (!load || !load.detectCollisions || !load.TryGetComponent<AdaptiveSceneProp>(out var prop) ||
                prop.RequiresTwoPlayers || !load.TryGetComponent<Liftable>(out var item) ||
                !item.isActiveAndEnabled || item.IsLifted) return;
            if (load.isKinematic)
            {
                load.isKinematic = false;
                load.useGravity = true;
                load.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
                load.WakeUp();
            }
            if (!supportedLoads.Contains(load)) supportedLoads.Add(load);
            foreach (var holder in Holders)
            {
                var capsule = (holder as InteractionController)?.GetComponent<CapsuleCollider>();
                if (!capsule) continue;
                // A desktop BoxCollider includes empty space between keyboard and
                // monitor. Treat supported cargo like the table for holder contact.
                foreach (var collider in load.GetComponentsInChildren<Collider>())
                    if (collider.enabled && !collider.isTrigger && collider.attachedRigidbody == load &&
                        !Physics.GetIgnoreCollision(collider, capsule))
                    {
                        Physics.IgnoreCollision(collider, capsule, true);
                        ignoredCollisions.Add((collider, capsule));
                    }
            }
        }

        private int QuerySupportedLoadContacts()
        {
            // Use the upper volume rather than an axis-aligned maximum height,
            // so contact with the tabletop survives a supported-edge tilt.
            Vector3 top = PhysicsPoint(shape.center + Vector3.up * shape.size.y * .25f);
            Vector3 extent = Vector3.Scale(shape.size * .5f, transform.lossyScale);
            extent.y = extent.y * .5f + .04f;
            int count;
            while ((count = Physics.OverlapBoxNonAlloc(top, extent, supportedLoadContacts, Rigidbody.rotation,
                ~0, QueryTriggerInteraction.Ignore)) == supportedLoadContacts.Length)
                System.Array.Resize(ref supportedLoadContacts, supportedLoadContacts.Length * 2);
            return count;
        }

        private void GatherSupportedLoads()
        {
            int count = QuerySupportedLoadContacts();
            float middle = shape.bounds.center.y;
            for (int i = 0; i < count; i++)
            {
                var load = supportedLoadContacts[i].attachedRigidbody;
                var box = load ? load.GetComponent<BoxCollider>() : null;
                if (!box || box.bounds.min.y < middle) continue; // Floor-standing chairs are not cargo.
                Vector3 center = transform.InverseTransformPoint(box.bounds.center) - shape.center;
                if (Mathf.Abs(center.x) <= shape.size.x * .5f && Mathf.Abs(center.z) <= shape.size.z * .5f)
                    PrepareSupportedLoad(load);
            }
        }

        private void RefreshSupportedLoads()
        {
            if (supportedLoads.Count == 0) return;
            Quaternion inverse = Quaternion.Inverse(Rigidbody.rotation);
            Vector3 center = PhysicsPoint(shape.center);
            Vector3 extent = Vector3.Scale(shape.size * .5f, transform.lossyScale);
            for (int i = supportedLoads.Count - 1; i >= 0; i--)
            {
                var load = supportedLoads[i];
                var item = load ? load.GetComponent<Liftable>() : null;
                var box = load ? load.GetComponent<BoxCollider>() : null;
                var bounds = box ? box.bounds : new Bounds();
                Vector3 local = inverse * (bounds.center - center);
                Vector3 radius = Abs(inverse * Vector3.right) * bounds.extents.x +
                    Abs(inverse * Vector3.up) * bounds.extents.y + Abs(inverse * Vector3.forward) * bounds.extents.z;
                // A load can briefly bounce above the surface at the end of a lift.
                // Release it when it leaves the footprint or falls below the table.
                bool supported = local.y >= 0f && Mathf.Abs(local.x) <= extent.x + radius.x &&
                    Mathf.Abs(local.z) <= extent.z + radius.z;
                if (box && item && item.isActiveAndEnabled && !item.IsLifted && supported) continue;
                for (int pair = ignoredCollisions.Count - 1; pair >= 0; pair--)
                    if (!ignoredCollisions[pair].a || ignoredCollisions[pair].a.attachedRigidbody == load)
                    {
                        var contact = ignoredCollisions[pair];
                        if (contact.a && contact.b) Physics.IgnoreCollision(contact.a, contact.b, false);
                        ignoredCollisions.RemoveAt(pair);
                    }
                supportedLoads.RemoveAt(i);
            }
        }

        private static Vector3 Abs(Vector3 value) => new Vector3(Mathf.Abs(value.x), Mathf.Abs(value.y), Mathf.Abs(value.z));

        private float MoveObjectPose(Vector3 position, Quaternion rotation)
        {
            EnsureMotionGuard();
            var positions = new Vector3[motionBodies.Length];
            var rotations = new Quaternion[motionBodies.Length];
            for (int i = 0; i < motionBodies.Length; i++)
            { positions[i] = motionBodies[i].position; rotations[i] = motionBodies[i].rotation; }
            positions[0] = position; rotations[0] = rotation;
            float fraction = motionGuard.Limit(positions, rotations);
            Rigidbody.MovePosition(Vector3.Lerp(Rigidbody.position, position, fraction));
            Rigidbody.MoveRotation(Quaternion.Slerp(Rigidbody.rotation, rotation, fraction));
            return fraction;
        }

        private float MoveFormation(Vector3 objectPosition, Quaternion objectRotation, Vector3 frontPosition,
            Vector3 backPosition, bool throughDoor = false)
        {
            EnsureMotionGuard();
            Quaternion startingRotation = Rigidbody.rotation;
            var fr = frontHolder.GetComponent<Rigidbody>(); var br = backHolder.GetComponent<Rigidbody>();
            var positions = new[] { objectPosition, frontPosition, backPosition };
            Quaternion frontFacing = UsesSideBySide ? objectRotation : objectRotation * Quaternion.Euler(0f, 180f, 0f);
            var rotations = new[] { objectRotation,
                Quaternion.RotateTowards(fr.rotation, frontFacing, 360f * Time.fixedDeltaTime),
                Quaternion.RotateTowards(br.rotation, objectRotation, 360f * Time.fixedDeltaTime) };
            float fraction = throughDoor ? motionGuard.LimitDoorPassage(positions, rotations) :
                motionGuard.Limit(positions, rotations);
            // A large formation's tips must not orbit faster than the operators'
            // loaded walking speed, even when a turn key requests a fast yaw.
            float frontTravel = Vector3.Distance(fr.position, frontPosition);
            float backTravel = Vector3.Distance(br.position, backPosition);
            if (frontTravel > .000001f) fraction = Mathf.Min(fraction,
                frontHolder.GetComponent<ThirdPersonPlayerController>().BaseMoveSpeed * (1f - SpeedPenalty) * Time.fixedDeltaTime / frontTravel);
            if (backTravel > .000001f) fraction = Mathf.Min(fraction,
                backHolder.GetComponent<ThirdPersonPlayerController>().BaseMoveSpeed * (1f - SpeedPenalty) * Time.fixedDeltaTime / backTravel);
            for (int i = 0; i < motionBodies.Length; i++)
            {
                motionBodies[i].MovePosition(Vector3.Lerp(motionBodies[i].position, positions[i], fraction));
                motionBodies[i].MoveRotation(Quaternion.Slerp(motionBodies[i].rotation, rotations[i], fraction));
            }
            levelRotation = Quaternion.Slerp(startingRotation, objectRotation, fraction);
            currentYaw = levelRotation.eulerAngles.y;
            frontGap = Mathf.Lerp(motionStartFrontGap, frontGap, fraction);
            backGap = Mathf.Lerp(motionStartBackGap, backGap, fraction);
            return fraction;
        }

        public CooperativeCarryState State => state;
        public Vector3 GroupVelocity => groupVelocity;
        public Vector3 FrontVelocity => frontVelocity;
        public Vector3 BackVelocity => backVelocity;
        public Vector3 GetPlayerVelocity(InteractionController player) =>
            player == frontHolder ? frontVelocity :
            player == backHolder ? backVelocity : groupVelocity;
        public float LoadPerPlayerKg => Holders.Count == 0 ? 0f :
            GetComponent<CarryAnimationLoad>().WeightKg / Holders.Count;
        public bool HasConflictingInput => frontEffort.sqrMagnitude > .001f || backEffort.sqrMagnitude > .001f;

        public void ResumeAfterPlacement()
        {
            if (Holders.Count == 0) return;
            foreach (var holder in Holders)
                if (holder is InteractionController actor && actor.IsPlacingDown) return;
            state = Holders.Count == 2 ? CooperativeCarryState.Aligning : CooperativeCarryState.WaitingForPartner;
            pendingSoloTilt = false;
        }
        public Vector3 GetEffortDirection(InteractionController player) =>
            player == frontHolder ? frontEffort : player == backHolder ? backEffort : Vector3.zero;
        public override bool ForceFaceObject => true;
        public override float SpeedPenalty
        {
            get
            {
                float multiplier = 1f;
                if (speedProfile) speedProfile.TryEvaluateMultiplier(LoadPerPlayerKg, out multiplier);
                if (Holders.Count == 1) multiplier *= soloSpeedMultiplier;
                return 1f - multiplier;
            }
        }

        protected override void Awake()
        {
            base.Awake();
            maxHolders = 2;
            shape = GetComponent<BoxCollider>();
            sideBySideGrip = GetComponent<SideBySideSurvivorGrip>();
            if (sideBySideGrip && !sideBySideGrip.enabled) sideBySideGrip = null;
            overheadGrip = sideBySideGrip ? null : GetComponent<OverheadSurvivorGrip>();
            if (overheadGrip && !overheadGrip.enabled) overheadGrip = null;
            if (overheadGrip || sideBySideGrip)
            {
                survivor = GetComponent<VictimAI>();
                survivorCapsule = GetComponent<CapsuleCollider>();
            }
            state = CooperativeCarryState.Idle;
            frontGap = stanceGap;
            backGap = stanceGap;
        }

        public CarryRole GetRole(InteractionController player) => !player ? CarryRole.None :
            player == frontHolder ? CarryRole.Front : player == backHolder ? CarryRole.Back : CarryRole.None;

        public CarryRole RoleAt(Vector3 position)
        {
            var box = shape ? shape : GetComponent<BoxCollider>();
            Vector3 center = UsesSurvivorCarry && survivor ? survivor.PickupCenter : PhysicsPoint(box.center);
            Vector3 axis = Rigidbody
                ? Rigidbody.rotation * (UsesSideBySide ? Vector3.right : Vector3.forward)
                : (UsesSideBySide ? transform.right : transform.forward);
            return Vector3.Dot(position - center, axis) >= 0f ? CarryRole.Front : CarryRole.Back;
        }

        private Vector3 PhysicsPoint(Vector3 local) => Rigidbody ? Rigidbody.position +
            Rigidbody.rotation * Vector3.Scale(local, transform.lossyScale) : transform.TransformPoint(local);

        public Vector3 GetStance(CarryRole role, float playerY)
        {
            if (UsesSideBySide)
            {
                float lateralSign = role == CarryRole.Front ? 1f : -1f;
                Quaternion rot = Rigidbody ? Rigidbody.rotation : transform.rotation;
                Vector3 centerPos = Rigidbody ? Rigidbody.position : transform.position;
                Vector3 sidePoint = centerPos + rot * new Vector3(
                    lateralSign * sideBySideGrip.LateralSpacing,
                    0f,
                    -sideBySideGrip.SurvivorForwardOffset);
                sidePoint.y = playerY;
                return sidePoint;
            }
            var box = shape ? shape : GetComponent<BoxCollider>();
            float sign = role == CarryRole.Front ? 1f : -1f;
            float gap = (role == CarryRole.Front) ? frontGap : backGap;
            gap = Mathf.Clamp(gap, stanceGap, stanceGap + backwardRoom);
            if (overheadGrip) gap -= survivorStanceInset;
            Vector3 fwd = Rigidbody ? Rigidbody.rotation * Vector3.forward : transform.forward;
            Vector3 point = PhysicsPoint(box.center + Vector3.forward * sign * box.size.z * .5f)
                + fwd * sign * gap;
            point.y = playerY;
            return point;
        }

        public bool CanJoin(InteractionController player)
        {
            if (!player || !isActiveAndEnabled || player.HeldObject || Holders.Count >= 2) return false;
            Vector3 position = player.GetComponent<Rigidbody>().position;
            CarryRole role = AvailableRole(position);
            if (role == CarryRole.Front ? frontHolder : backHolder) return false;
            if (UsesSurvivorCarry && survivor)
            {
                Vector3 center = player.GetComponent<CapsuleCollider>().bounds.center;
                return (center - survivor.ClosestPickupPoint(center)).sqrMagnitude <= joinDistance * joinDistance;
            }
            return Vector3.Distance(position, GetStance(role, position.y)) <= joinDistance;
        }

        internal float SurvivorJoinDistance => UsesSurvivorCarry ? joinDistance : 0f;

        private CarryRole AvailableRole(Vector3 position)
        {
            if (UsesSurvivorCarry && frontHolder) return CarryRole.Back;
            if (UsesSurvivorCarry && backHolder) return CarryRole.Front;
            return RoleAt(position);
        }

        public override Vector3 GetGrabPoint(Vector3 handPosition) =>
            UsesSurvivorCarry && survivor ? survivor.ClosestPickupPoint(handPosition) : GetComponent<BoxCollider>().ClosestPoint(handPosition);

        public override void PickUp(IObjectHolder holder, int layer)
        {
            var player = holder as InteractionController;
            if (!CanJoin(player)) return;
            var role = AvailableRole(player.GetComponent<Rigidbody>().position);
            if (role == CarryRole.Front) frontHolder = player; else backHolder = player;
            // Keep the interaction layer: the second player's trigger must still detect this object.
            base.PickUp(holder, gameObject.layer);
            player.GetComponent<ThirdPersonPlayerController>().CooperativeCarry = this;
            var rb = player.GetComponent<Rigidbody>();
            rb.velocity = Vector3.zero;
            foreach (var a in GetComponentsInChildren<Collider>())
                foreach (var b in player.GetComponentsInChildren<Collider>())
                    if (!a.isTrigger && !b.isTrigger && !Physics.GetIgnoreCollision(a, b))
                    {
                        Physics.IgnoreCollision(a, b, true);
                        ignoredCollisions.Add((a, b));
                    }
            foreach (var load in supportedLoads) PrepareSupportedLoad(load);
        }

        protected override void OnFirstPickup()
        {
            survivorStanceInset = 0f;
            if (UsesSurvivorCarry && survivor) survivor.ReleaseGroundedFacingForCarry();
            savedKinematic = Rigidbody.isKinematic;
            savedGravity = Rigidbody.useGravity;
            savedInterpolation = Rigidbody.interpolation;
            savedCollisionMode = Rigidbody.collisionDetectionMode;
            savedConstraints = Rigidbody.constraints;

            currentYaw = Rigidbody.rotation.eulerAngles.y;
            levelRotation = Quaternion.Euler(0f, currentYaw, 0f);

            frontGap = stanceGap;
            backGap = stanceGap;
            firstRole = frontHolder ? CarryRole.Front : CarryRole.Back;
            if (!Rigidbody.isKinematic) { Rigidbody.velocity = Vector3.zero; Rigidbody.angularVelocity = Vector3.zero; }
            Rigidbody.collisionDetectionMode = CollisionDetectionMode.Discrete;
            Rigidbody.isKinematic = true;
            Rigidbody.useGravity = false;
            Rigidbody.interpolation = RigidbodyInterpolation.Interpolate;
            Rigidbody.constraints = RigidbodyConstraints.None;
            if (UsesSurvivorCarry)
            {
                if (UsesSideBySide) dynamicOnRelease = true;
                if (survivor && survivor.currentState != VictimAI.VictimState.Downed &&
                    survivor.currentState != VictimAI.VictimState.Dead) SetDownByBothHolders = false;
                var holder = frontHolder ? frontHolder : backHolder;
                restingHeightAboveHolder = Rigidbody.position.y - holder.GetComponent<Rigidbody>().position.y;
                return;
            }
            GatherSupportedLoads();
            BeginSoloTilt();
        }

        private Vector3 EndLocal(CarryRole role) => shape.center + Vector3.up * gripHeightAboveCenter + Vector3.forward *
            (role == CarryRole.Front ? 1f : -1f) * shape.size.z * .5f;

        private void BeginSoloTilt(bool lowerToSupport = false)
        {
            var player = frontHolder ? frontHolder : backHolder;
            float sign = firstRole == CarryRole.Front ? 1f : -1f;
            Vector3 localPivot = shape.center + new Vector3(0f, -shape.size.y * .5f, -sign * shape.size.z * .5f);
            soloPivot = PhysicsPoint(localPivot);
            // The unheld bottom edge stays on its support plane while the held end rises to hand height.
            soloPivot.y = shape.bounds.min.y;
            if (lowerToSupport)
            {
                float support = float.NegativeInfinity;
                foreach (var hit in Physics.RaycastAll(soloPivot + Vector3.up * .04f,
                    Vector3.down, 5f, ~0, QueryTriggerInteraction.Ignore))
                {
                    if (hit.normal.y < .7f || hit.rigidbody == Rigidbody ||
                        supportedLoads.Contains(hit.rigidbody) ||
                        hit.collider.GetComponentInParent<InteractionController>()) continue;
                    support = Mathf.Max(support, hit.point.y);
                }
                if (float.IsNegativeInfinity(support)) return;
                soloPivot.y = support + GroundClearance;
            }
            float length = shape.size.z * transform.lossyScale.z;
            float halfHeight = (shape.size.y * .5f + gripHeightAboveCenter) * transform.lossyScale.y;
            float rise = player.GetComponent<Rigidbody>().position.y + carryHeightAbovePlayer + gripHeightAboveCenter - soloPivot.y;
            float radius = Mathf.Sqrt(length * length + halfHeight * halfHeight);
            float angle = (Mathf.Asin(Mathf.Clamp(rise / Mathf.Max(.001f, radius), -1f, 1f)) -
                Mathf.Atan2(halfHeight, length)) * Mathf.Rad2Deg;
            Quaternion tilt = levelRotation * Quaternion.Euler(-sign * Mathf.Clamp(angle, 0f, maximumSoloTilt), 0f, 0f);
            if (supportedLoads.Count > 0 || lowerToSupport)
            {
                soloLocalPivot = localPivot;
                soloTiltTarget = tilt;
                pendingSoloTilt = true;
                return;
            }
            SetObjectPoseAroundPivot(soloPivot, localPivot, tilt);
        }

        protected override void OnAnyPickup()
        {
            motionGuard = null;
            frontGap = stanceGap;
            backGap = stanceGap;
            state = Holders.Count == 2 ? CooperativeCarryState.Aligning : CooperativeCarryState.WaitingForPartner;
            handSetupTime = 0f;
            verticalMotionStarted = false;
            liftStances = null;
            nextLiftPlan = 0f;
            if (Holders.Count != 2) return;
            pendingSoloTilt = false;
            // A loaded table must rise through the fixed-step lift below. Snapping
            // to carry height can eject its computers before PhysX can support them.
            if (supportedLoads.Count > 0 || UsesSurvivorCarry) return;
            // Attach at the second grab event, not after the rest of the pickup clip.
            Vector3 end = PhysicsPoint(EndLocal(firstRole));
            Vector3 position = end - levelRotation * Vector3.Scale(EndLocal(firstRole), transform.lossyScale);
            position.y = (frontHolder.GetComponent<Rigidbody>().position.y +
                backHolder.GetComponent<Rigidbody>().position.y) * .5f + carryHeightAbovePlayer;
            SetObjectPose(position, levelRotation);
        }

        private void SetObjectPoseAroundPivot(Vector3 pivot, Vector3 localPivot, Quaternion rotation)
        {
            // Follow the supported edge's arc. A straight chord between the two
            // root positions can dip the lower edge into the floor mid-lift.
            Quaternion start = Rigidbody.rotation;
            int steps = Mathf.Max(1, Mathf.CeilToInt(Quaternion.Angle(start, rotation)));
            for (int step = 1; step <= steps; step++)
            {
                Quaternion next = Quaternion.Slerp(start, rotation, (float)step / steps);
                Vector3 position = pivot - next * Vector3.Scale(localPivot, transform.lossyScale);
                if (SetObjectPose(position, next) < .999f) break;
            }
        }

        private float SetObjectPose(Vector3 position, Quaternion rotation)
        {
            EnsureMotionGuard();
            var positions = new Vector3[motionBodies.Length]; var rotations = new Quaternion[motionBodies.Length];
            for (int i = 0; i < motionBodies.Length; i++)
            { positions[i] = motionBodies[i].position; rotations[i] = motionBodies[i].rotation; }
            positions[0] = position; rotations[0] = rotation;
            float fraction = motionGuard.Limit(positions, rotations);
            Rigidbody.position = Vector3.Lerp(Rigidbody.position, position, fraction);
            Rigidbody.rotation = Quaternion.Slerp(Rigidbody.rotation, rotation, fraction);
            return fraction;
        }

        public override void Drop(IObjectHolder holder)
        {
            if (!Holders.Contains(holder)) return;
            releasingHolder = null;
            HasOverheadSupportPose = false;
            verticalMotionStarted = false;
            var player = holder as InteractionController;
            if (player)
            {
                player.GetComponent<ThirdPersonPlayerController>().CooperativeCarry = null;
                player.GetComponent<Rigidbody>().velocity = Vector3.zero;
            }
            if (player == frontHolder) frontHolder = null;
            if (player == backHolder) backHolder = null;
            base.Drop(holder);
            if (player)
            {
                for (int i = ignoredCollisions.Count - 1; i >= 0; i--)
                {
                    var pair = ignoredCollisions[i];
                    if (!pair.b || !pair.b.transform.IsChildOf(player.transform)) continue;
                    if (pair.a) Physics.IgnoreCollision(pair.a, pair.b, false);
                    ignoredCollisions.RemoveAt(i);
                }
            }
            motionGuard = null;
            if (Holders.Count == 1)
            {
                firstRole = frontHolder ? CarryRole.Front : CarryRole.Back;
                state = CooperativeCarryState.WaitingForPartner;
                frontEffort = backEffort = Vector3.zero;
                pendingSoloTilt = false;
                if (!UsesSurvivorCarry) BeginSoloTilt(true);
            }
        }

        protected override void OnAllDropped()
        {
            foreach (var pair in ignoredCollisions)
                if (pair.a && pair.b) Physics.IgnoreCollision(pair.a, pair.b, false);
            ignoredCollisions.Clear();
            supportedLoads.Clear();
            pendingSoloTilt = false;
            Rigidbody.isKinematic = dynamicOnRelease ? false : savedKinematic;
            Rigidbody.useGravity = dynamicOnRelease || savedGravity;
            Rigidbody.interpolation = savedInterpolation;
            Rigidbody.collisionDetectionMode = savedCollisionMode;
            // Level only as far as the surroundings permit; release must not undo
            // the collision protection of a tilted solo carry beside a wall.
            var releaseGuard = new CarryMotionGuard(Rigidbody);
            float levelFraction = releaseGuard.Limit(new[] { Rigidbody.position }, new[] { levelRotation });
            Rigidbody.rotation = Quaternion.Slerp(Rigidbody.rotation, levelRotation, levelFraction);
            Rigidbody.constraints = savedConstraints;
            state = CooperativeCarryState.Idle;
            frontGap = stanceGap;
            backGap = stanceGap;
            groupVelocity = Vector3.zero;
            frontVelocity = Vector3.zero;
            backVelocity = Vector3.zero;
            frontEffort = backEffort = Vector3.zero;
        }

        public static Vector2 CombineInput(Vector2 front, Vector2 back)
        {
            front = Vector2.ClampMagnitude(front, 1f);
            back = Vector2.ClampMagnitude(back, 1f);
            if (front.sqrMagnitude <= CarryInputDeadZone * CarryInputDeadZone ||
                back.sqrMagnitude <= CarryInputDeadZone * CarryInputDeadZone ||
                Vector2.Dot(front.normalized, back.normalized) < MinimumDirectionAgreement)
                return Vector2.zero;
            return (front.normalized + back.normalized).normalized * Mathf.Min(front.magnitude, back.magnitude);
        }

        internal bool TryLowerBeforeRelease(InteractionController holder)
        {
            if (!overheadGrip) return false;
            // Keep both owners until the floor supports the load. The first request
            // wins if both players press the button during the same lowering.
            if (releasingHolder || !Holders.Contains(holder) || !TryGetOverheadFloor(out float floorY))
                return true;
            releasingHolder = holder;
            loweringBlockedTime = 0f;
            BeginVerticalMotion(floorY);
            state = CooperativeCarryState.Lowering;
            return true;
        }

        private bool TryGetOverheadFloor(out float targetY)
        {
            float bottomOffset = survivorCapsule.bounds.min.y - transform.position.y;
            Vector3 origin = Rigidbody.position + Vector3.up * (bottomOffset + .04f);
            float best = float.NegativeInfinity;
            foreach (var hit in Physics.RaycastAll(origin, Vector3.down, 5f, ~0, QueryTriggerInteraction.Ignore))
            {
                if (hit.normal.y < .7f || hit.rigidbody == Rigidbody ||
                    hit.collider.GetComponentInParent<InteractionController>()) continue;
                best = Mathf.Max(best, hit.point.y);
            }
            targetY = best - bottomOffset + GroundClearance;
            return !float.IsNegativeInfinity(best);
        }

        private void BeginVerticalMotion(float targetY)
        {
            verticalStartY = Rigidbody.position.y;
            verticalTargetY = targetY;
            verticalElapsed = 0f;
            verticalMotionStarted = true;
        }

        private bool AdvanceVerticalMotion(float duration)
        {
            if (verticalElapsed >= duration && Mathf.Abs(Rigidbody.position.y - verticalTargetY) < FloorTolerance)
                return true;
            verticalElapsed = Mathf.Min(verticalElapsed + Time.fixedDeltaTime, duration);
            Vector3 target = Rigidbody.position;
            target.y = Mathf.SmoothStep(verticalStartY, verticalTargetY, verticalElapsed / duration);
            MoveObjectPose(target, levelRotation);
            return false;
        }

        private void LowerOverheadCarry()
        {
            if (!AdvanceVerticalMotion(OverheadLowerDuration))
            {
                if (verticalElapsed >= OverheadLowerDuration)
                {
                    loweringBlockedTime += Time.fixedDeltaTime;
                    if (loweringBlockedTime >= .6f) CancelOverheadLowering();
                }
                return;
            }
            // Recheck the actual floor before committing ownership. A moved support
            // can leave the last target height above empty space.
            if (!TryGetOverheadFloor(out float floorY))
            {
                CancelOverheadLowering();
                return;
            }
            if (Mathf.Abs(Rigidbody.position.y - floorY) >= FloorTolerance)
            {
                BeginVerticalMotion(floorY);
                return;
            }
            var remaining = releasingHolder == frontHolder ? backHolder : frontHolder;
            restingHeightAboveHolder = Rigidbody.position.y - remaining.GetComponent<Rigidbody>().position.y;
            SetDownByBothHolders = true;
            releasingHolder.ReleaseHeldObject();
        }

        private void CancelOverheadLowering()
        {
            releasingHolder = null;
            verticalMotionStarted = false;
            state = CooperativeCarryState.Aligning;
        }

        private void FixedUpdate()
        {
            SampleMotion();
            frontEffort = backEffort = Vector3.zero;
            if (Holders.Count == 0) return;
            RefreshSupportedLoads();
            foreach (var holder in Holders)
                if (holder is InteractionController placing && placing.IsPlacingDown) return;
            if (releasingHolder)
            {
                LowerOverheadCarry();
                return;
            }
            if (state != CooperativeCarryState.Carrying && !overheadGrip)
            {
                if (frontHolder) Align(frontHolder, CarryRole.Front);
                if (backHolder) Align(backHolder, CarryRole.Back);
            }
            if (!frontHolder || !backHolder)
            {
                var solo = frontHolder ? frontHolder : backHolder;
                if (solo && !solo.IsPickingUp)
                {
                    if (UsesSurvivorCarry)
                    {
                        // The remaining rescuer supports the survivor while lowering or waiting.
                        // Walking with this load requires both roles.
                        float restY = solo.GetComponent<Rigidbody>().position.y + restingHeightAboveHolder;
                        if (Mathf.Abs(restY - Rigidbody.position.y) > .005f)
                        {
                            Vector3 target = Rigidbody.position;
                            target.y = Mathf.MoveTowards(target.y, restY, alignmentSpeed * Time.fixedDeltaTime);
                            MoveObjectPose(target, levelRotation);
                        }
                        return;
                    }
                    if (pendingSoloTilt)
                    {
                        Quaternion next = Quaternion.RotateTowards(Rigidbody.rotation, soloTiltTarget,
                            levelingDegreesPerSecond * Time.fixedDeltaTime);
                        Vector3 target = soloPivot - next * Vector3.Scale(soloLocalPivot, transform.lossyScale);
                        target.y = Mathf.MoveTowards(Rigidbody.position.y, target.y, alignmentSpeed * Time.fixedDeltaTime);
                        MoveObjectPose(target, next);
                        Vector3 finalPosition = soloPivot - soloTiltTarget * Vector3.Scale(soloLocalPivot, transform.lossyScale);
                        // The departing player may still occupy the lowering arc.
                        // Keep the guarded transition pending until that space clears.
                        pendingSoloTilt = Quaternion.Angle(Rigidbody.rotation, soloTiltTarget) > .1f ||
                            Mathf.Abs(Rigidbody.position.y - finalPosition.y) > FloorTolerance;
                        return;
                    }
                    MoveSolo(solo.GetComponent<ThirdPersonPlayerController>().RequestedMove);
                }
                return;
            }
            var front = frontHolder.GetComponent<ThirdPersonPlayerController>();
            var back = backHolder.GetComponent<ThirdPersonPlayerController>();
            var fr = frontHolder.GetComponent<Rigidbody>();
            var br = backHolder.GetComponent<Rigidbody>();
            if (frontHolder.IsPickingUp || backHolder.IsPickingUp) return;
            if (overheadGrip && state == CooperativeCarryState.Aligning && !HasOverheadSupportPose &&
                !AlignOverheadPair()) return;
            if (Quaternion.Angle(Rigidbody.rotation, levelRotation) > .1f)
            {
                // Pivot about the already held end, keeping that hand contact while the other end rises.
                Vector3 end = PhysicsPoint(EndLocal(firstRole));
                Quaternion next = Quaternion.RotateTowards(Rigidbody.rotation, levelRotation,
                    levelingDegreesPerSecond * Time.fixedDeltaTime);
                Vector3 position = end - next * Vector3.Scale(EndLocal(firstRole), transform.lossyScale);
                MoveObjectPose(position, next);
                return;
            }
            if (state != CooperativeCarryState.Carrying)
            {
                if (Vector3.Distance(fr.position, GetStance(CarryRole.Front, fr.position.y)) > .03f ||
                    Vector3.Distance(br.position, GetStance(CarryRole.Back, br.position.y)) > .03f) return;
                float targetY = UsesSideBySide
                    ? (fr.position.y + br.position.y) * .5f + restingHeightAboveHolder + sideBySideGrip.CarriedRootHeightOffset
                    : (fr.position.y + br.position.y) * .5f + carryHeightAbovePlayer;
                if (overheadGrip)
                {
                    HasOverheadSupportPose = true;
                    if (handSetupTime < OverheadSetupDuration)
                    {
                        handSetupTime += Time.fixedDeltaTime;
                        return;
                    }
                    if (!verticalMotionStarted) BeginVerticalMotion(targetY);
                    if (!AdvanceVerticalMotion(OverheadLiftDuration)) return;
                }
                else if (Mathf.Abs(Rigidbody.position.y - targetY) > .005f)
                {
                    var lift = Vector3.up * (Mathf.MoveTowards(Rigidbody.position.y, targetY,
                        alignmentSpeed * Time.fixedDeltaTime) - Rigidbody.position.y);
                    Rigidbody.MovePosition(Rigidbody.position + SafeDelta(Rigidbody, lift));
                    return;
                }
                state = CooperativeCarryState.Carrying;
            }
            MoveTogether(front.RequestedMove, back.RequestedMove);
        }

        private bool AlignOverheadPair()
        {
            EnsureMotionGuard();
            if (liftStances == null)
            {
                if (Time.fixedTime < nextLiftPlan) return false;
                var positions = new Vector3[3];
                var rotations = new Quaternion[3];
                float liftHeight = (motionBodies[1].position.y + motionBodies[2].position.y) * .5f + carryHeightAbovePlayer;
                if (!overheadGrip.TryPlanLift(motionBodies, motionGuard,
                    shape.size.z * transform.lossyScale.z * .5f + stanceGap, liftHeight, positions, rotations))
                {
                    nextLiftPlan = Time.fixedTime + .5f;
                    return false;
                }
                liftStances = positions;
                liftFacings = rotations;
            }

            float step = 1f;
            bool inPosition = true;
            for (int i = 0; i < motionBodies.Length; i++)
            {
                // Keep each body's own settled ground height.
                liftStances[i].y = motionBodies[i].position.y;
                float travel = Vector3.Distance(motionBodies[i].position, liftStances[i]);
                float turn = Quaternion.Angle(motionBodies[i].rotation, liftFacings[i]);
                inPosition &= travel < .012f && turn < .1f;
                if (travel > .001f) step = Mathf.Min(step, alignmentSpeed * Time.fixedDeltaTime / travel);
                if (turn > .1f) step = Mathf.Min(step, 180f * Time.fixedDeltaTime / turn);
            }
            if (inPosition) return true;
            var nextPositions = new Vector3[3];
            var nextRotations = new Quaternion[3];
            for (int i = 0; i < motionBodies.Length; i++)
            {
                nextPositions[i] = Vector3.Lerp(motionBodies[i].position, liftStances[i], step);
                nextRotations[i] = Quaternion.Slerp(motionBodies[i].rotation, liftFacings[i], step);
            }
            float allowed = motionGuard.Limit(nextPositions, nextRotations);
            if (allowed < .999f)
            {
                liftStances = null;
                nextLiftPlan = Time.fixedTime + .15f;
                return false;
            }
            for (int i = 0; i < motionBodies.Length; i++)
            {
                if (i > 0) motionBodies[i].velocity = Vector3.zero;
                motionBodies[i].MovePosition(nextPositions[i]);
                motionBodies[i].MoveRotation(nextRotations[i]);
            }
            levelRotation = nextRotations[0];
            currentYaw = levelRotation.eulerAngles.y;
            return false;
        }

        private void MoveTogether(Vector2 frontInput, Vector2 backInput)
        {
            if (state != CooperativeCarryState.Carrying || !frontHolder || !backHolder) return;
            frontInput = Vector2.ClampMagnitude(frontInput, 1f);
            backInput = Vector2.ClampMagnitude(backInput, 1f);
            bool frontActive = frontInput.sqrMagnitude > CarryInputDeadZone * CarryInputDeadZone;
            bool backActive = backInput.sqrMagnitude > CarryInputDeadZone * CarryInputDeadZone;
            motionStartFrontGap = frontGap;
            motionStartBackGap = backGap;
            frontEffort = backEffort = Vector3.zero;

            var fr = frontHolder.GetComponent<Rigidbody>();
            var br = backHolder.GetComponent<Rigidbody>();
            fr.velocity = Vector3.up * fr.velocity.y;
            br.velocity = Vector3.up * br.velocity.y;
            if (!frontActive && !backActive) return;
            float frontSpeed = frontHolder.GetComponent<ThirdPersonPlayerController>().BaseMoveSpeed * (1f - SpeedPenalty);
            float backSpeed = backHolder.GetComponent<ThirdPersonPlayerController>().BaseMoveSpeed * (1f - SpeedPenalty);

            if (frontActive && backActive)
            {
                Vector2 agreed = CombineInput(frontInput, backInput);
                if (agreed.sqrMagnitude == 0f)
                {
                    UpdateEffort(frontInput, backInput);
                    return;
                }

                Vector3 direction = new Vector3(agreed.x, 0f, agreed.y);
                Vector3 delta = direction * Mathf.Min(frontSpeed, backSpeed) * Time.fixedDeltaTime;
                if (overheadGrip)
                {
                    // The visible pose narrows near an open door. Keep the heading
                    // under the players' control while the carriers draw closer.
                    bool doorway = overheadGrip.IsApproachingDoor(direction.normalized);
                    if (doorway && !overheadGrip.DoorPoseReady) return;
                    if (doorway)
                    {
                        float halfDepth = shape.size.z * transform.lossyScale.z * .5f;
                        Vector3 forward = Rigidbody.rotation * Vector3.forward;
                        Vector3 frontTarget = Rigidbody.position + forward * (halfDepth + frontGap - DoorStanceInset);
                        Vector3 backTarget = Rigidbody.position - forward * (halfDepth + backGap - DoorStanceInset);
                        frontTarget.y = fr.position.y;
                        backTarget.y = br.position.y;
                        float allowed = MoveFormation(Rigidbody.position + delta, Rigidbody.rotation,
                            frontTarget + delta, backTarget + delta, throughDoor: true);
                        survivorStanceInset = Mathf.Lerp(survivorStanceInset, DoorStanceInset, allowed);
                        return;
                    }
                }

                MoveFormation(Rigidbody.position + delta, Rigidbody.rotation, fr.position + delta,
                    br.position + delta, throughDoor: overheadGrip);
                return;
            }

            var moving = frontActive ? fr : br;
            var anchor = frontActive ? br : fr;
            var input = frontActive ? frontInput : backInput;
            float speed = frontActive ? frontSpeed : backSpeed;
            Vector3 span = Vector3.ProjectOnPlane(moving.position - anchor.position, Vector3.up);
            if (span.sqrMagnitude < .0001f) return;
            Vector3 tangent = Vector3.Cross(Vector3.up, span.normalized);
            Vector3 desired = new Vector3(input.x, 0f, input.y);
            float turnDegrees = Vector3.Dot(desired, tangent) * speed / span.magnitude *
                Mathf.Rad2Deg * Time.fixedDeltaTime;
            turnDegrees = Mathf.Clamp(turnDegrees, -turnSpeed * Time.fixedDeltaTime, turnSpeed * Time.fixedDeltaTime);
            Quaternion turn = Quaternion.AngleAxis(turnDegrees, Vector3.up);
            Vector3 movingTarget = anchor.position + turn * span;
            movingTarget.y = moving.position.y;
            Vector3 loadTarget = anchor.position + turn * (Rigidbody.position - anchor.position);
            MoveFormation(loadTarget, turn * Rigidbody.rotation,
                frontActive ? movingTarget : anchor.position,
                frontActive ? anchor.position : movingTarget, throughDoor: overheadGrip);
        }

        private void UpdateEffort(Vector2 frontInput, Vector2 backInput)
        {
            bool blocked = CombineInput(frontInput, backInput).sqrMagnitude < .001f;
            frontInput = Vector2.ClampMagnitude(frontInput, 1f);
            backInput = Vector2.ClampMagnitude(backInput, 1f);
            frontEffort = blocked ? new Vector3(frontInput.x, 0f, frontInput.y) : Vector3.zero;
            backEffort = blocked ? new Vector3(backInput.x, 0f, backInput.y) : Vector3.zero;
        }

        private void MoveSolo(Vector2 input)
        {
            if (Holders.Count != 1) return;
            var player = frontHolder ? frontHolder : backHolder;
            var rb = player.GetComponent<Rigidbody>();
            if (Vector3.Distance(rb.position, GetStance(GetRole(player), rb.position.y)) > .03f) return;
            input = Vector2.ClampMagnitude(input, 1f);
            float speed = player.GetComponent<ThirdPersonPlayerController>().BaseMoveSpeed * (1f - SpeedPenalty);
            Vector3 delta = new Vector3(input.x, 0f, input.y) * speed * Time.fixedDeltaTime;
            delta = SafeDelta(rb, SafeDelta(Rigidbody, delta));
            EnsureMotionGuard();
            Vector3 playerTarget = GetStance(GetRole(player), rb.position.y) + delta;
            float allowed = motionGuard.Limit(new[] { Rigidbody.position + delta, playerTarget },
                new[] { Rigidbody.rotation, rb.rotation });
            delta *= allowed;
            soloPivot += delta;
            Rigidbody.MovePosition(Rigidbody.position + delta);
            rb.MovePosition(Vector3.Lerp(rb.position, playerTarget, allowed));
        }

        private void Align(InteractionController player, CarryRole role)
        {
            var rb = player.GetComponent<Rigidbody>();
            rb.velocity = Vector3.zero;
            Vector3 target = GetStance(role, rb.position.y);
            Vector3 delta = Vector3.ClampMagnitude(target - rb.position, alignmentSpeed * Time.fixedDeltaTime);
            rb.MovePosition(rb.position + SafeDelta(rb, delta));
            Quaternion rotation = UsesSideBySide
                ? levelRotation
                : levelRotation * Quaternion.Euler(0f, role == CarryRole.Front ? 180f : 0f, 0f);
            rb.MoveRotation(Quaternion.RotateTowards(rb.rotation, rotation, 180f * Time.fixedDeltaTime));
        }

        private Vector3 SafeDelta(Rigidbody body, Vector3 delta)
        {
            float distance = delta.magnitude;
            if (distance < .00001f) return Vector3.zero;
            foreach (var hit in body.SweepTestAll(delta / distance, distance + .02f, QueryTriggerInteraction.Ignore))
            {
                if (hit.collider.transform.IsChildOf(transform) ||
                    (frontHolder && hit.collider.transform.IsChildOf(frontHolder.transform)) ||
                    (backHolder && hit.collider.transform.IsChildOf(backHolder.transform))) continue;
                // Tangential contact with the floor should not block horizontal movement.
                if (Vector3.Dot(hit.normal, delta / distance) >= -.01f) continue;
                if (hit.rigidbody && supportedLoads.Contains(hit.rigidbody)) continue;
                distance = Mathf.Min(distance, Mathf.Max(0f, hit.distance - .02f));
            }
            return delta.normalized * distance;
        }

        private void OnDisable()
        {
            if (!Application.isPlaying) return;
            if (frontHolder) frontHolder.ReleaseHeldObject();
            if (backHolder) backHolder.ReleaseHeldObject();
        }
    }
}
