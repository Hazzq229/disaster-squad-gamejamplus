using HGame.Objects;
using HPhysic;
using HPlayer;
using UnityEngine;
using System.Collections.Generic;

namespace TA.AdaptiveAnimation
{
    [DefaultExecutionOrder(50)]
    [DisallowMultipleComponent]
    public sealed class CooperativeFireHose : MonoBehaviour
    {
        [SerializeField] private CooperativeHoseGrip frontGrip, rearGrip;
        [SerializeField] private HoseWaterController water;
        [SerializeField] private PhysicCable cable;
        [Header("Pressure: hold to raise, release to bleed")]
        [SerializeField, Min(.01f)] private float pressureRise = .20f;
        [SerializeField, Min(.01f)] private float pressureFall = .45f;
        [SerializeField, Min(1f)] private float burstPressure = 1.25f;
        [SerializeField] private float knockbackSpeed = 7f;
        [SerializeField] private float knockbackDuration = .85f;
        [Header("Hose reel")]
        [SerializeField] private float minimumLength = 3f, maximumLength = 18f, reelSpeed = 1.5f;
        [Tooltip("Panjang penambahan/pengurangan selang setiap satu kali tombol ditekan (di-spam)")]
        [SerializeField, Min(0.05f)] private float reelStep = 0.5f;
        [Header("Formation and aiming")]
        [SerializeField] private float separation = 1.05f;
        [SerializeField, Min(1.1f)] private float tetherMultiplier = 1.85f;
        [SerializeField, Min(1)] private int rearGripConnectorDistance = 3;
        [SerializeField] private float handHeight = .40f, handForward = .42f;
        [SerializeField, Min(.1f)] private float movementSpeed = 2.0f;
        [SerializeField, Min(10f)] private float aimSpeed = 220f;
        [SerializeField, Min(30f)] private float bodyTurnSpeed = 540f;
        [SerializeField] private bool showHUD = true;
        [SerializeField] private LineRenderer supportSegment;
        private float yaw, pressure, burstNoticeUntil;
        private int reelDirection;
        private bool captured, releasing, savedKinematic, savedGravity;
        private CollisionDetectionMode savedCollision;
        private readonly List<(Collider hose, Collider player)> ignoredCollisions = new();
        private Rigidbody capturedRearPointRb;
        public float Pressure => pressure;
        public int ReelDirection => reelDirection;
        public int BurstCount { get; private set; }
        public float HoseLength => cable ? cable.CableLength : 0f;
        public float ReelStep
        {
            get => reelStep;
            set => reelStep = Mathf.Max(0.05f, value);
        }
        public InteractionController FrontPlayer => frontGrip ? frontGrip.Holder : null;
        public InteractionController RearPlayer => rearGrip ? rearGrip.Holder : null;
        public bool HasTeam => FrontPlayer && RearPlayer && FrontPlayer != RearPlayer;
        public Vector3 GroupVelocity { get; private set; }
        private Vector3 rearVelocity;
        public Vector3 GetPlayerVelocity(InteractionController player) =>
            HasTeam && player == RearPlayer ? rearVelocity : GroupVelocity;
        public Vector3 GetCarryEffort(InteractionController actor)
        {
            Vector3 effort = Vector3.Cross(Vector3.up, GetPlayerVelocity(actor)) * 1.4f;
            return effort / (1f + pressure * .75f);
        }
        public Vector3 AimDirection => FlatRotation * Vector3.forward;
        public bool ReadyToSpray => HasTeam && !FrontPlayer.IsPickingUp && !RearPlayer.IsPickingUp;
        private Quaternion FlatRotation => Quaternion.Euler(0f, yaw, 0f);
        private Vector3 Forward => FlatRotation * Vector3.forward;
        private float EffectiveBodyTurnSpeed => Mathf.Max(bodyTurnSpeed, aimSpeed * 2f);
        private Vector3 RearStance() => FrontPlayer ? FrontPlayer.transform.position - Forward * separation : Vector3.zero;

        private void Awake()
        {
            if (rearGrip && rearGrip.transform.parent != null)
                rearGrip.transform.SetParent(null, true);
        }

        private void Start()
        {
            if (cable)
            {
                cable.FixedFrontConnectors = rearGripConnectorDistance;
                cable.FixedFrontDistance = separation;
                cable.SetCableLength(cable.CableLength);
            }
            FollowRearGrip();
        }

        public void Joined(CooperativeHoseGrip grip)
        {
            if (!captured)
            {
                var body = frontGrip.Rigidbody;
                savedKinematic = body.isKinematic; savedGravity = body.useGravity;
                savedCollision = body.collisionDetectionMode;
                body.velocity = Vector3.zero; body.angularVelocity = Vector3.zero;
                body.collisionDetectionMode = CollisionDetectionMode.Discrete;
                body.isKinematic = true; body.useGravity = false;
                yaw = grip.Holder.transform.eulerAngles.y;
                captured = true;
                var connector = frontGrip.GetComponent<Connector>();
                if (connector && connector.IsConnected) connector.Disconnect();
            }
            grip.Holder.GetComponent<ThirdPersonPlayerController>().CooperativeHose = this;
            grip.Holder.GetComponent<Rigidbody>().velocity = Vector3.zero;
            foreach (var hoseCollider in cable.GetComponentsInChildren<Collider>())
                foreach (var playerCollider in grip.Holder.GetComponentsInChildren<Collider>())
                    if (!hoseCollider.isTrigger && !playerCollider.isTrigger &&
                        !Physics.GetIgnoreCollision(hoseCollider, playerCollider))
                    {
                        Physics.IgnoreCollision(hoseCollider, playerCollider, true);
                        ignoredCollisions.Add((hoseCollider, playerCollider));
                    }
            AttachNozzle();
        }

        private void Update()
        {
            if (!captured) return;
            var rear = RearPlayer ? RearPlayer.GetComponent<LocalPlayerInput>() : null;
            if (rear && rear.IsReady)
            {
                if (rear.HoseExtendPressed) ApplyReelStep(RearPlayer, 1);
                if (rear.HoseRetractPressed) ApplyReelStep(RearPlayer, -1);
            }
            else if (!HasTeam)
            {
                var solo = FrontPlayer ? FrontPlayer.GetComponent<LocalPlayerInput>() : null;
                if (solo && solo.IsReady)
                {
                    if (solo.HoseExtendPressed) ApplyReelStep(FrontPlayer, 1);
                    if (solo.HoseRetractPressed) ApplyReelStep(FrontPlayer, -1);
                }
            }
        }

        public void ApplyReelStep(InteractionController actor, int direction)
        {
            if (!cable || actor.IsPickingUp) return;
            if (HasTeam && actor != RearPlayer) return;
            direction = direction > 0 ? 1 : -1;
            reelDirection = 0; // Hentikan mode toggle terus-menerus jika sempat aktif

            float current = cable.CableLength;
            if (direction > 0)
            {
                float wanted = Mathf.Clamp(current + reelStep, minimumLength, maximumLength);
                cable.SetCableLength(wanted);
            }
            else
            {
                float rearDist = RearPlayer
                    ? Vector3.Distance(cable.SourcePosition, RearPlayer.GetComponent<Rigidbody>().position)
                    : (FrontPlayer ? Mathf.Max(0f, Vector3.Distance(cable.SourcePosition, frontGrip.transform.position) - separation) : 0f);
                float lower = Mathf.Max(minimumLength, rearDist + separation + .25f);
                float wanted = Mathf.Clamp(current - reelStep, lower, maximumLength);
                cable.SetCableLength(wanted);
            }
            if (RearPlayer) FollowRearGrip();
        }

        public void ToggleReel(InteractionController actor, int direction)
        {
            if (!HasTeam || actor != RearPlayer || actor.IsPickingUp) return;
            direction = direction > 0 ? 1 : -1;
            reelDirection = reelDirection == direction ? 0 : direction;
        }

        private void FixedUpdate()
        {
            GroupVelocity = Vector3.zero;
            rearVelocity = Vector3.zero;
            if (!captured) { FollowRearGrip(); return; }
            if ((FrontPlayer && !FrontPlayer.isActiveAndEnabled) || (RearPlayer && !RearPlayer.isActiveAndEnabled))
            { ReleaseTeam(); return; }
            var leader = FrontPlayer ? FrontPlayer : RearPlayer;
            if (!leader) { ReleaseTeam(); return; }

            // Aiming (FrontPlayer steers nozzle direction)
            var frontInput = FrontPlayer ? FrontPlayer.GetComponent<LocalPlayerInput>() : null;
            if (FrontPlayer && !FrontPlayer.IsPickingUp)
            {
                Vector2 aim = frontInput ? frontInput.HoseAim : Vector2.zero;
                ApplyAim(FrontPlayer, aim, Time.fixedDeltaTime);
            }

            // Movement: Solo or Cooperative Anchor System
            if (!HasTeam)
            {
                if (!leader.IsPickingUp)
                {
                    var mover = leader.GetComponent<ThirdPersonPlayerController>();
                    var leaderInput = leader.GetComponent<LocalPlayerInput>();
                    Vector2 move = mover ? mover.RequestedMove : (leaderInput ? leaderInput.MoveInput : Vector2.zero);
                    MoveSolo(leader, move);
                }
            }
            else
            {
                MoveCooperativeTeam();
            }

            AttachNozzle();
            var rearInput = RearPlayer ? RearPlayer.GetComponent<LocalPlayerInput>() : null;
            StepPressure(ReadyToSpray && rearInput && rearInput.ToolHeld, Time.fixedDeltaTime);
            StepReel(Time.fixedDeltaTime);
        }

        public void ApplyAim(InteractionController actor, Vector2 input, float dt)
        {
            if (actor != FrontPlayer || !actor || actor.IsPickingUp) return;
            float horizontal = Mathf.Clamp(input.x, -1f, 1f);
            yaw = Mathf.Repeat(yaw + horizontal * aimSpeed * dt, 360f);
        }

        public void StepPressure(bool held, float dt)
        {
            dt = Mathf.Clamp(dt, 0f, .1f);
            if (!ReadyToSpray) { pressure = 0f; if (water) water.SetCooperativeFlow(0f); return; }
            pressure = Mathf.Clamp(pressure + (held ? pressureRise : -pressureFall) * dt, 0f, burstPressure);
            if (pressure >= burstPressure)
            {
                var player = FrontPlayer.GetComponent<ThirdPersonPlayerController>();
                Vector3 away = -Forward;
                BurstCount++; burstNoticeUntil = Time.time + 3f;
                ReleaseTeam();
                // Slightly sideways keeps the recoiling front operator from immediately hitting the rear operator.
                player.ApplyHoseKnockback((away + FlatRotation * Vector3.right * .55f).normalized,
                    knockbackSpeed, knockbackDuration);
                return;
            }
            if (water) water.SetCooperativeFlow(pressure);
        }

        private void StepReel(float dt)
        {
            if (!HasTeam || !cable) { reelDirection = 0; return; }
            // Use RearPlayer body position (not rearGrip which may lag a frame) for distance check.
            float rearDist = RearPlayer
                ? Vector3.Distance(cable.SourcePosition, RearPlayer.GetComponent<Rigidbody>().position)
                : Mathf.Max(0f, Vector3.Distance(cable.SourcePosition, frontGrip.transform.position) - separation);
            float lower = Mathf.Max(minimumLength, rearDist + separation + .25f);
            float wanted = cable.CableLength + reelDirection * reelSpeed * dt;
            // Never shorten through the operators or force the nozzle to teleport.
            if (reelDirection < 0 && wanted < lower) { reelDirection = 0; return; }
            float length = Mathf.Clamp(wanted, minimumLength, maximumLength);
            cable.SetCableLength(length);
            if (length <= minimumLength || length >= maximumLength) reelDirection = 0;
            // Re-pin the rear cable point to Player 2's hand so the joint change doesn't
            // cause the hose to visually snap/detach around the rear grip.
            if (RearPlayer) FollowRearGrip();
        }

        private void MoveCooperativeTeam()
        {
            if (FrontPlayer.IsPickingUp || RearPlayer.IsPickingUp) return;

            var frontRb = FrontPlayer.GetComponent<Rigidbody>();
            var rearRb = RearPlayer.GetComponent<Rigidbody>();
            frontRb.velocity = Vector3.zero;
            rearRb.velocity = Vector3.zero;

            // Rotation of FrontPlayer with nozzle aim
            RotateBody(frontRb, FlatRotation, Time.fixedDeltaTime);

            var frontInputComp = FrontPlayer.GetComponent<LocalPlayerInput>();
            var frontMover = FrontPlayer.GetComponent<ThirdPersonPlayerController>();
            Vector2 frontMove = frontMover ? frontMover.RequestedMove : (frontInputComp ? frontInputComp.MoveInput : Vector2.zero);

            var rearInputComp = RearPlayer.GetComponent<LocalPlayerInput>();
            var rearMover = RearPlayer.GetComponent<ThirdPersonPlayerController>();
            Vector2 rearMove = rearMover ? rearMover.RequestedMove : (rearInputComp ? rearInputComp.MoveInput : Vector2.zero);

            const float inputThreshold = 0.05f;
            bool frontActive = frontMove.magnitude > inputThreshold;
            bool rearActive = rearMove.magnitude > inputThreshold;

            float maxTether = separation * Mathf.Max(1.1f, tetherMultiplier);

            // Case 1: Both Idle
            if (!frontActive && !rearActive)
            {
                GroupVelocity = Vector3.zero;
                rearVelocity = Vector3.zero;
                Vector3 toFront = frontRb.position - rearRb.position;
                toFront.y = 0f;
                if (toFront.sqrMagnitude > 0.01f)
                {
                    Quaternion lookFront = Quaternion.LookRotation(toFront.normalized, Vector3.up);
                    RotateBody(rearRb, lookFront, Time.fixedDeltaTime);
                }
                return;
            }

            // Case 2: Rear is Anchor (Rear Idle, Front Moving -> Front orbits / approaches / steps away up to maxTether)
            if (frontActive && !rearActive)
            {
                rearVelocity = Vector3.zero;
                Vector3 desiredFront = new Vector3(frontMove.x, 0f, frontMove.y) * movementSpeed;
                Vector3 deltaFront = SafeDelta(frontRb, desiredFront * Time.fixedDeltaTime);

                // Tether clamp relative to Rear (Anchor). Players can get as close as they want (no minDistance limit).
                Vector3 nextFrontPos = frontRb.position + deltaFront;
                Vector3 fromAnchor = nextFrontPos - rearRb.position;
                fromAnchor.y = 0f;
                float currentDist = Vector3.Distance(new Vector3(frontRb.position.x, 0f, frontRb.position.z), new Vector3(rearRb.position.x, 0f, rearRb.position.z));
                if (fromAnchor.magnitude > maxTether && fromAnchor.magnitude > currentDist)
                {
                    float allowedDist = Mathf.Max(maxTether, currentDist);
                    Vector3 clampedPos = rearRb.position + fromAnchor.normalized * allowedDist;
                    deltaFront = clampedPos - frontRb.position;
                    deltaFront.y = 0f;
                    deltaFront = SafeDelta(frontRb, deltaFront);
                }

                // Front is constrained ONLY by tether to Rear (Cause #1).
                // Hydrant cable limit check on Front is removed as requested.

                frontRb.MovePosition(frontRb.position + deltaFront);
                GroupVelocity = deltaFront / Time.fixedDeltaTime;

                // Rear faces Front
                Vector3 toFront = (frontRb.position + deltaFront) - rearRb.position;
                toFront.y = 0f;
                if (toFront.sqrMagnitude > 0.01f)
                {
                    Quaternion lookFront = Quaternion.LookRotation(toFront.normalized, Vector3.up);
                    RotateBody(rearRb, lookFront, Time.fixedDeltaTime);
                }
                return;
            }

            // Case 3: Front is Anchor (Front Idle, Rear Moving -> Rear orbits / approaches / steps away up to maxTether)
            if (!frontActive && rearActive)
            {
                GroupVelocity = Vector3.zero;
                Vector3 desiredRear = new Vector3(rearMove.x, 0f, rearMove.y) * movementSpeed;
                Vector3 deltaRear = SafeDelta(rearRb, desiredRear * Time.fixedDeltaTime);

                // Tether clamp relative to Front (Anchor). Players can get as close as they want (no minDistance limit).
                Vector3 nextRearPos = rearRb.position + deltaRear;
                Vector3 fromAnchor = nextRearPos - frontRb.position;
                fromAnchor.y = 0f;
                float currentDist = Vector3.Distance(new Vector3(rearRb.position.x, 0f, rearRb.position.z), new Vector3(frontRb.position.x, 0f, frontRb.position.z));
                if (fromAnchor.magnitude > maxTether && fromAnchor.magnitude > currentDist)
                {
                    float allowedDist = Mathf.Max(maxTether, currentDist);
                    Vector3 clampedPos = frontRb.position + fromAnchor.normalized * allowedDist;
                    deltaRear = clampedPos - rearRb.position;
                    deltaRear.y = 0f;
                    deltaRear = SafeDelta(rearRb, deltaRear);
                }

                // Cable length from hydrant check for Rear (smooth arc sliding along max radius)
                if (cable)
                {
                    Vector3 rearPos = rearGrip ? rearGrip.transform.position : rearRb.position;
                    float maxRearCable = Mathf.Max(0.5f, cable.CableLength - separation);
                    Vector3 constrained = ConstrainToCableRadius(cable.SourcePosition, rearPos, deltaRear, maxRearCable);
                    if ((constrained - deltaRear).sqrMagnitude > 0.000001f)
                        deltaRear = SafeDelta(rearRb, constrained);
                }

                rearRb.MovePosition(rearRb.position + deltaRear);
                rearVelocity = deltaRear / Time.fixedDeltaTime;

                // Rear faces movement direction
                if (desiredRear.sqrMagnitude > 0.01f)
                {
                    Quaternion lookDir = Quaternion.LookRotation(desiredRear.normalized, Vector3.up);
                    RotateBody(rearRb, lookDir, Time.fixedDeltaTime);
                }
                return;
            }

            // Case 4: Both Players Active (Both Moving)
            {
                Vector3 desiredFront = new Vector3(frontMove.x, 0f, frontMove.y) * movementSpeed;
                Vector3 desiredRear = new Vector3(rearMove.x, 0f, rearMove.y) * movementSpeed;

                Vector3 deltaFront = SafeDelta(frontRb, desiredFront * Time.fixedDeltaTime);
                Vector3 deltaRear = SafeDelta(rearRb, desiredRear * Time.fixedDeltaTime);

                // Cable length from hydrant check for Rear (smooth arc sliding along max radius)
                if (cable)
                {
                    Vector3 rearPos = rearGrip ? rearGrip.transform.position : rearRb.position;
                    float maxRearCable = Mathf.Max(0.5f, cable.CableLength - separation);
                    Vector3 constrained = ConstrainToCableRadius(cable.SourcePosition, rearPos, deltaRear, maxRearCable);
                    if ((constrained - deltaRear).sqrMagnitude > 0.000001f)
                        deltaRear = SafeDelta(rearRb, constrained);
                }

                // Tether clamp between both moving players. Players can approach each other freely.
                Vector3 nextFront = frontRb.position + deltaFront;
                Vector3 nextRear = rearRb.position + deltaRear;
                Vector3 between = nextFront - nextRear;
                between.y = 0f;
                float currentDist = Vector3.Distance(new Vector3(frontRb.position.x, 0f, frontRb.position.z), new Vector3(rearRb.position.x, 0f, rearRb.position.z));
                float allowedTether = Mathf.Max(maxTether, currentDist);

                if (between.magnitude > allowedTether && between.magnitude > currentDist)
                {
                    float excess = between.magnitude - allowedTether;
                    Vector3 pullDir = between.normalized;

                    Vector3 desiredRearAdjust = pullDir * (excess * 0.5f);
                    Vector3 allowedRearAdjust = desiredRearAdjust;
                    if (cable)
                    {
                        Vector3 rearPos = rearGrip ? rearGrip.transform.position : rearRb.position;
                        float maxRearCable = Mathf.Max(0.5f, cable.CableLength - separation);
                        Vector3 combinedRear = ConstrainToCableRadius(cable.SourcePosition, rearPos, deltaRear + desiredRearAdjust, maxRearCable);
                        allowedRearAdjust = combinedRear - deltaRear;
                    }

                    Vector3 adjustFront = -(pullDir * excess - allowedRearAdjust);
                    deltaFront = SafeDelta(frontRb, deltaFront + adjustFront);
                    deltaRear = SafeDelta(rearRb, deltaRear + allowedRearAdjust);
                }

                frontRb.MovePosition(frontRb.position + deltaFront);
                rearRb.MovePosition(rearRb.position + deltaRear);

                GroupVelocity = deltaFront / Time.fixedDeltaTime;
                rearVelocity = deltaRear / Time.fixedDeltaTime;

                // Rear rotates towards its movement direction
                if (desiredRear.sqrMagnitude > 0.01f)
                {
                    Quaternion lookDir = Quaternion.LookRotation(desiredRear.normalized, Vector3.up);
                    RotateBody(rearRb, lookDir, Time.fixedDeltaTime);
                }
            }
        }

        private void MoveSolo(InteractionController actor, Vector2 input)
        {
            var rb = actor.GetComponent<Rigidbody>();
            rb.velocity = Vector3.zero;
            Vector3 desired = new Vector3(input.x, 0f, input.y) * movementSpeed;
            Vector3 delta = SafeDelta(rb, desired * Time.fixedDeltaTime);
            if (cable && actor == FrontPlayer)
            {
                // Front: smoothly arcs around total cable length from hydrant.
                Vector3 constrained = ConstrainToCableRadius(cable.SourcePosition, frontGrip.transform.position, delta, cable.CableLength);
                if ((constrained - delta).sqrMagnitude > 0.000001f)
                    delta = SafeDelta(rb, constrained);
            }
            else if (cable && actor == RearPlayer)
            {
                // Rear: smoothly arcs around (cable length - front section) from hydrant.
                float maxRearCable = Mathf.Max(0.5f, cable.CableLength - separation);
                Vector3 constrained = ConstrainToCableRadius(cable.SourcePosition, rb.position, delta, maxRearCable);
                if ((constrained - delta).sqrMagnitude > 0.000001f)
                    delta = SafeDelta(rb, constrained);
            }
            rb.MovePosition(rb.position + delta);
            if (actor == FrontPlayer)
            {
                RotateBody(rb, FlatRotation, Time.fixedDeltaTime);
                GroupVelocity = delta / Time.fixedDeltaTime;
            }
            else
            {
                if (desired.sqrMagnitude > 0.01f)
                    RotateBody(rb, Quaternion.LookRotation(desired.normalized, Vector3.up), Time.fixedDeltaTime);
                rearVelocity = delta / Time.fixedDeltaTime;
            }
        }

        public void MoveTeam(Vector2 input) => MoveSolo(FrontPlayer ? FrontPlayer : RearPlayer, input);

        private void RotateBody(Rigidbody rb, Quaternion target, float dt)
        {
            rb.MoveRotation(Quaternion.RotateTowards(rb.rotation, target, EffectiveBodyTurnSpeed * dt));
        }

        private static Vector3 ConstrainToCableRadius(Vector3 anchorPos, Vector3 currentPos, Vector3 delta, float maxRadius)
        {
            delta.y = 0f;
            if (delta.sqrMagnitude < 0.00000001f) return Vector3.zero;
            Vector3 curOffset = currentPos - anchorPos;
            curOffset.y = 0f;
            Vector3 nextOffset = curOffset + delta;
            float curDist = curOffset.magnitude;
            float nextDist = nextOffset.magnitude;
            float limit = Mathf.Max(maxRadius, curDist);
            if (nextDist <= limit || nextDist <= curDist) return delta;
            Vector3 clampedNextOffset = nextOffset * (limit / nextDist);
            Vector3 result = clampedNextOffset - curOffset;
            result.y = 0f;
            return result;
        }

        private Vector3 SafeDelta(Rigidbody body, Vector3 delta)
        {
            delta.y = 0f;
            if (delta.sqrMagnitude < 0.00000001f) return Vector3.zero;

            Vector3 totalMove = Vector3.zero;
            Vector3 remaining = delta;

            for (int pass = 0; pass < 2; pass++)
            {
                float dist = remaining.magnitude;
                if (dist < 0.00001f) break;
                Vector3 dir = remaining / dist;

                if (!CastBodyHorizontal(body, totalMove, dir, dist, out float hitDist, out Vector3 hitNormal))
                {
                    totalMove += remaining;
                    break;
                }

                float safeDist = Mathf.Max(0f, hitDist - 0.02f);
                totalMove += dir * safeDist;
                float leftover = dist - safeDist;
                if (leftover < 0.0001f) break;

                Vector3 flatNormal = new Vector3(hitNormal.x, 0f, hitNormal.z);
                if (flatNormal.sqrMagnitude < 0.0001f) break;
                flatNormal.Normalize();

                Vector3 slide = Vector3.ProjectOnPlane(dir * leftover, flatNormal);
                slide.y = 0f;
                if (slide.sqrMagnitude < 0.000001f) break;
                remaining = slide;
            }

            return totalMove;
        }

        private bool CastBodyHorizontal(Rigidbody body, Vector3 offset, Vector3 dir, float dist,
            out float closestDist, out Vector3 closestNormal)
        {
            closestDist = float.PositiveInfinity;
            closestNormal = Vector3.zero;
            bool blocked = false;

            if (body.TryGetComponent<CapsuleCollider>(out var capsule) && capsule.enabled && !capsule.isTrigger)
            {
                Vector3 scale = capsule.transform.lossyScale;
                int axisIndex = capsule.direction;
                float radiusScale = Mathf.Max(Mathf.Abs(scale[(axisIndex + 1) % 3]), Mathf.Abs(scale[(axisIndex + 2) % 3]));
                float radius = Mathf.Max(0.01f, capsule.radius * radiusScale);
                float halfHeight = capsule.height * Mathf.Abs(scale[axisIndex]) * 0.5f;
                float halfSegment = Mathf.Max(0f, halfHeight - radius);
                Vector3 bodyPos = body.position + offset;
                Quaternion bodyRot = body.rotation;
                Vector3 worldCenter = bodyPos + bodyRot * Vector3.Scale(capsule.center, scale);
                Vector3 localAxis = axisIndex == 0 ? Vector3.right : axisIndex == 1 ? Vector3.up : Vector3.forward;
                Vector3 axis = bodyRot * localAxis * halfSegment;
                Vector3 p1 = worldCenter - axis;
                Vector3 p2 = worldCenter + axis;
                if (axisIndex == 1 && halfSegment > 0.02f)
                    p1 += Vector3.up * Mathf.Min(0.03f, halfSegment);

                foreach (var hit in Physics.CapsuleCastAll(p1, p2, radius, dir, dist + 0.02f, ~0, QueryTriggerInteraction.Ignore))
                {
                    if (ShouldIgnoreSweepHit(body, hit.collider)) continue;
                    Vector3 normal = hit.normal;
                    if (hit.distance <= 0.0001f && Physics.ComputePenetration(
                        capsule, bodyPos, bodyRot,
                        hit.collider, hit.collider.transform.position, hit.collider.transform.rotation,
                        out Vector3 sepDir, out _))
                    {
                        normal = sepDir;
                    }
                    if (normal.y > 0.7f || Vector3.Dot(normal, dir) >= -0.01f) continue;
                    if (hit.distance < closestDist)
                    {
                        closestDist = hit.distance;
                        closestNormal = normal;
                        blocked = true;
                    }
                }
                return blocked;
            }

            if (offset.sqrMagnitude > 0.000001f) return false;
            foreach (var hit in body.SweepTestAll(dir, dist + 0.02f, QueryTriggerInteraction.Ignore))
            {
                if (ShouldIgnoreSweepHit(body, hit.collider)) continue;
                if (hit.normal.y > 0.7f || Vector3.Dot(hit.normal, dir) >= -0.01f) continue;
                if (hit.distance < closestDist)
                {
                    closestDist = hit.distance;
                    closestNormal = hit.normal;
                    blocked = true;
                }
            }
            return blocked;
        }

        private bool ShouldIgnoreSweepHit(Rigidbody body, Collider other)
        {
            if (!other || other.isTrigger) return true;
            if (other.attachedRigidbody == body || other.transform.IsChildOf(body.transform)) return true;
            if (cable && other.transform.IsChildOf(cable.transform)) return true;
            if (frontGrip && other.transform.IsChildOf(frontGrip.transform)) return true;
            if (rearGrip && other.transform.IsChildOf(rearGrip.transform)) return true;
            if (FrontPlayer && other.transform.IsChildOf(FrontPlayer.transform)) return true;
            if (RearPlayer && other.transform.IsChildOf(RearPlayer.transform)) return true;
            return Physics.GetIgnoreLayerCollision(body.gameObject.layer, other.gameObject.layer);
        }

        private void AttachNozzle()
        {
            var leader = FrontPlayer ? FrontPlayer : RearPlayer;
            if (!leader) return;
            Vector3 position = leader.GetComponent<Rigidbody>().position + Vector3.up * handHeight + Forward * handForward;
            if (!FrontPlayer) position += Forward * separation;
            frontGrip.Rigidbody.position = position;
            frontGrip.Rigidbody.rotation = FlatRotation;
            FollowRearGrip();
        }

        public Transform GetRearHoseAnchor()
        {
            if (!cable) return null;
            if (cable.Connectors != null && cable.Connectors.Count >= rearGripConnectorDistance)
            {
                int index = Mathf.Clamp(cable.Connectors.Count - rearGripConnectorDistance, 0, cable.Connectors.Count - 1);
                return cable.Connectors[index];
            }
            return GetRearHosePoint();
        }

        public Transform GetRearHosePoint()
        {
            if (!cable || cable.Points == null || cable.Points.Count == 0) return null;
            int index = Mathf.Clamp(cable.Points.Count - 1 - rearGripConnectorDistance, 0, cable.Points.Count - 1);
            return cable.Points[index];
        }

        private void FollowRearGrip()
        {
            if (!rearGrip) return;
            if (RearPlayer)
            {
                var rearRb = RearPlayer.GetComponent<Rigidbody>();
                Vector3 rearHandPos = rearRb.position + Vector3.up * handHeight + RearPlayer.transform.forward * handForward;
                if (rearGrip.Rigidbody)
                {
                    rearGrip.Rigidbody.position = rearHandPos;
                    rearGrip.Rigidbody.rotation = RearPlayer.transform.rotation;
                }
                else
                {
                    rearGrip.transform.position = rearHandPos;
                    rearGrip.transform.rotation = RearPlayer.transform.rotation;
                }

                Transform rearPoint = GetRearHosePoint();
                if (rearPoint && rearPoint.TryGetComponent<Rigidbody>(out var pointRb))
                {
                    // Release old captured body first if the point has changed.
                    if (capturedRearPointRb && capturedRearPointRb != pointRb)
                    {
                        capturedRearPointRb.isKinematic = false;
                        capturedRearPointRb = null;
                    }
                    capturedRearPointRb = pointRb;
                    pointRb.isKinematic = true;
                    pointRb.position = rearHandPos;
                    pointRb.rotation = RearPlayer.transform.rotation;
                }
                return;
            }

            // No RearPlayer: release pinned rear point so physics is free again.
            if (capturedRearPointRb)
            {
                capturedRearPointRb.isKinematic = false;
                capturedRearPointRb = null;
            }

            Transform anchor = GetRearHoseAnchor();
            if (anchor)
            {
                if (rearGrip.Rigidbody)
                {
                    rearGrip.Rigidbody.position = anchor.position;
                    rearGrip.Rigidbody.rotation = anchor.rotation;
                }
                else
                {
                    rearGrip.transform.position = anchor.position;
                    rearGrip.transform.rotation = anchor.rotation;
                }
            }
            else if (frontGrip)
            {
                Vector3 forward = captured ? Forward : Vector3.ProjectOnPlane(frontGrip.transform.forward, Vector3.up).normalized;
                Vector3 fallbackPos = frontGrip.transform.position - forward * separation;
                if (rearGrip.Rigidbody)
                {
                    rearGrip.Rigidbody.position = fallbackPos;
                    rearGrip.Rigidbody.rotation = Quaternion.LookRotation(forward.sqrMagnitude > .01f ? forward : Vector3.forward);
                }
                else
                {
                    rearGrip.transform.position = fallbackPos;
                    rearGrip.transform.rotation = Quaternion.LookRotation(forward.sqrMagnitude > .01f ? forward : Vector3.forward);
                }
            }
        }

        public void ReleaseTeam()
        {
            if (releasing) return;
            releasing = true;
            try
            {
                pressure = 0f; reelDirection = 0; GroupVelocity = rearVelocity = Vector3.zero;
                if (water) water.SetCooperativeFlow(0f);
                if (FrontPlayer) FrontPlayer.ReleaseHeldObject();
                if (RearPlayer) RearPlayer.ReleaseHeldObject();
                foreach (var pair in ignoredCollisions)
                    if (pair.hose && pair.player) Physics.IgnoreCollision(pair.hose, pair.player, false);
                ignoredCollisions.Clear();
                if (captured && frontGrip && frontGrip.Rigidbody)
                {
                    frontGrip.Rigidbody.isKinematic = savedKinematic;
                    frontGrip.Rigidbody.useGravity = savedGravity;
                    frontGrip.Rigidbody.collisionDetectionMode = savedCollision;
                }
                if (capturedRearPointRb)
                {
                    capturedRearPointRb.isKinematic = false;
                    capturedRearPointRb = null;
                }
                captured = false;
            }
            finally { releasing = false; }
        }
        private void OnDisable() { if (Application.isPlaying) ReleaseTeam(); }

        private void LateUpdate()
        {
            if (supportSegment) supportSegment.enabled = false;
            if (!RearPlayer) FollowRearGrip();
        }

        private void OnGUI()
        {
            if (!showHUD) return;
            GUILayout.BeginArea(new Rect(12, Screen.height - 195, 660, 183), GUI.skin.box);
            GUILayout.Label("FIRE HOSE • 2 PLAYER  |  Depan: " + (FrontPlayer ? FrontPlayer.name : "kosong") +
                "  |  Belakang: " + (RearPlayer ? RearPlayer.name : "kosong"));
            GUILayout.Label("Tekanan " + (pressure * 100f).ToString("F0") + "%  • Bahaya >100%, terlempar 125%  |  Selang " + HoseLength.ToString("F1") + " m");
            Rect bar = GUILayoutUtility.GetRect(1f, 12f, GUILayout.ExpandWidth(true));
            Color saved = GUI.color;
            GUI.color = Color.gray; GUI.DrawTexture(bar, Texture2D.whiteTexture);
            bar.width *= pressure / burstPressure;
            GUI.color = pressure > 1f ? Color.red : pressure > .8f ? Color.yellow : Color.cyan;
            GUI.DrawTexture(bar, Texture2D.whiteTexture); GUI.color = saved;
            GUILayout.Label("P1: F ambil/lepas • WASD jalan • J/L putar kiri/kanan • G tahan tekanan • R/T panjang/pendek");
            GUILayout.Label("P2: Right Ctrl ambil/lepas • Arrow jalan • P/] putar kiri/kanan • Enter tekanan • N/M panjang/pendek");
            GUILayout.Label(Time.time < burstNoticeUntil ? "TEKANAN BERLEBIH! Ambil kembali kedua pegangan." :
                !HasTeam ? "Ambil nozzle depan dan pegangan belakang; air membutuhkan dua pemain." :
                "Depan memimpin gerak dan arah. Belakang mengatur tekanan dan panjang selang (N/M tap/spam).");
            GUILayout.EndArea();
        }
    }
}
