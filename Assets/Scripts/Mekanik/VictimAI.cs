using System.Collections.Generic;
using HInteractions;
using UnityEngine;
using UnityEngine.AI;

[RequireComponent(typeof(CapsuleCollider), typeof(Rigidbody), typeof(Liftable))]
public class VictimAI : MonoBehaviour
{
    public enum VictimState { Calm, Panic, Cower, Dead, Walking, Downed, Recovering, Rescued }
    public VictimState currentState = VictimState.Calm;

    [Header("Animation")]
    [SerializeField] private Animator animator;
    [Tooltip("Reach around the animated body's pelvis-to-head axis, in metres.")]
    [SerializeField, Min(.05f)] private float pickupRadius = .36f;
    [Tooltip("Additional rescue reach around the player for this survivor, in metres.")]
    [SerializeField, Min(0f)] private float pickupAssist;

    private static readonly List<VictimAI> activeSurvivors = new List<VictimAI>();
    internal static IReadOnlyList<VictimAI> ActiveSurvivors => activeSurvivors;
    internal Liftable PickupItem => liftable;
    internal float PickupRadius => pickupRadius;
    internal float PickupAssist => pickupAssist;
    private HPlayer.InteractionController reachingPlayer;
    private HPlayer.InteractionController reachingPartner;
    private bool IsReaching(HPlayer.InteractionController player) => player && player.PendingPickupObject == liftable;
    private bool AwaitingPickupContact => IsReaching(reachingPlayer) || IsReaching(reachingPartner);
    internal bool CanApproachForPickup(HPlayer.InteractionController player) =>
        HasTwoPlayerCarryGrip && liftable is TA.AdaptiveAnimation.CooperativeCarryObject team
            ? team.CanJoin(player) : !AwaitingPickupContact || reachingPlayer == player;
    internal void WaitForPickupContact(HPlayer.InteractionController player)
    {
        if (HasTwoPlayerCarryGrip && IsReaching(reachingPlayer) && reachingPlayer != player)
            reachingPartner = player;
        else reachingPlayer = player;
        SuspendNavigation();
        DriveBody(Vector3.zero);
    }
    private Transform pickupPelvis;
    private Transform pickupHead;
    private Transform leftFoot, rightFoot, leftEye, rightEye;
    // A prone Badak extends well beyond its spine at both ends.
    private Vector3 PickupStart => leftFoot && rightFoot ? (leftFoot.position + rightFoot.position) * .5f : pickupPelvis.position;
    private Vector3 PickupEnd => leftEye && rightEye ? (leftEye.position + rightEye.position) * .5f : pickupHead.position;

    public Vector3 PickupCenter => pickupPelvis && pickupHead
        ? (pickupPelvis.position + pickupHead.position) * .5f : transform.position;

    public Vector3 ClosestPickupPoint(Vector3 from)
    {
        if (!pickupPelvis || !pickupHead) return capsule ? capsule.ClosestPoint(from) : transform.position;
        Vector3 start = PickupStart;
        Vector3 axis = PickupEnd - start;
        float along = Mathf.Clamp01(Vector3.Dot(from - start, axis) / Mathf.Max(.000001f, axis.sqrMagnitude));
        return start + along * axis;
    }

    internal Vector3 PickupPointAt(float along) => pickupPelvis && pickupHead
        ? Vector3.Lerp(PickupStart, PickupEnd, along) : transform.position;

    private void OnEnable() => activeSurvivors.Add(this);
    private void OnDisable() => activeSurvivors.Remove(this);

    [Header("Movement")]
    [SerializeField] private NavMeshAgent navigationAgent;
    [Min(0f)] public float panicSpeed = 2f;
    [Tooltip("Horizontal search distance for casual patrol destinations.")]
    [Min(0f)] public float radiusX = 3f;
    [Min(0f)] public float radiusZ = 3f;
    [SerializeField, Min(0f)] private float walkSpeed = .8f;
    [SerializeField, Min(0f)] private float panicRadius = 4f;
    [SerializeField, Min(.1f)] private float idleDuration = 2.5f;
    [SerializeField, Min(.1f)] private float walkDuration = 1.5f;
    [SerializeField] private LowObstacleTraversal.Settings lowObstacles = new LowObstacleTraversal.Settings();
    private LowObstacleTraversal stepTraversal;

    [Header("Fire exposure")]
    [Tooltip("Heat required to knock down the survivor.")]
    [Min(.1f)] public float maxHealth = 100f;
    [Tooltip("How far heat reaches beyond the flame collider.")]
    [SerializeField, Min(0f)] private float fireHeatRange = .9f;
    [Tooltip("Seconds in full heat after collapse before the survivor dies. Weaker heat takes longer.")]
    [SerializeField, Min(.1f)] private float downedFireExposureSeconds = 7f;
    [SerializeField, Min(0f)] private float healthRecoveryPerSecond = 1f;
    [HideInInspector] public bool isSafe;

    private static readonly int Idle = Animator.StringToHash("Base Layer.Idle");
    private static readonly int Walk = Animator.StringToHash("Base Layer.Walk");
    private static readonly int Panic = Animator.StringToHash("Base Layer.Panic");
    private static readonly int Collapse = Animator.StringToHash("Base Layer.Collapse");
    private static readonly int Recover = Animator.StringToHash("Base Layer.Recover");
    private static readonly float[] FleeHeadings = { 0f, 45f, -45f, 90f, -90f, 135f, -135f, 180f };
    private const float RouteCheckInterval = .75f;
    private const float NearDestination = .20f;

    private readonly HashSet<SafeZoneTrigger> safeZones = new HashSet<SafeZoneTrigger>();
    private Rigidbody body;
    private CapsuleCollider capsule;
    private Liftable liftable;
    private TA.AdaptiveAnimation.SurvivorGripProvider cradleGrip;
    private TA.AdaptiveAnimation.OverheadSurvivorGrip overheadGrip;
    private TA.AdaptiveAnimation.SideBySideSurvivorGrip sideBySideGrip;
    private bool HasTwoPlayerCarryGrip => (overheadGrip && overheadGrip.isActiveAndEnabled) ||
        (sideBySideGrip && sideBySideGrip.isActiveAndEnabled);
    private bool carriedOverhead;
    private bool UsesLyingCarryPose => carriedOverhead ||
        (cradleGrip && cradleGrip.isActiveAndEnabled && liftable.IsLifted);
    private Vector3 home;
    private NavMeshPath nextPath;
    private Vector3 lastRoutePosition;
    private float nextRouteCheck;
    private float nextBindAttempt;
    private float currentHealth;
    private float downedExposure;
    private float lastReleaseTime = float.NegativeInfinity;
    private float calmUntil;
    private int pose;
    private int fleeHeadingOffset;
    private bool wasHeld;
    private bool downedRotationLocked;
    private RigidbodyConstraints originalRotationConstraints;
    private Quaternion downedFacing;

    private void Awake()
    {
        body = GetComponent<Rigidbody>();
        capsule = GetComponent<CapsuleCollider>();
        stepTraversal = new LowObstacleTraversal(body, capsule, lowObstacles);
        liftable = GetComponent<Liftable>();
        cradleGrip = GetComponent<TA.AdaptiveAnimation.SurvivorGripProvider>();
        sideBySideGrip = GetComponent<TA.AdaptiveAnimation.SideBySideSurvivorGrip>();
        if (sideBySideGrip && !sideBySideGrip.enabled) sideBySideGrip = null;
        overheadGrip = sideBySideGrip ? null : GetComponent<TA.AdaptiveAnimation.OverheadSurvivorGrip>();
        if (overheadGrip && !overheadGrip.enabled) overheadGrip = null;
        home = body.position;
        currentHealth = maxHealth;
        calmUntil = Time.time + idleDuration;
        if (animator)
        {
            animator.applyRootMotion = false;
            foreach (var bone in animator.GetComponentsInChildren<Transform>())
            {
                if (bone.name == "spine") pickupPelvis = bone;
                if (bone.name == "spine.006_end" || (!pickupHead && bone.name == "spine.006")) pickupHead = bone;
                if (!overheadGrip) continue;
                switch (bone.name)
                {
                    case "foot.L": leftFoot = bone; break;
                    case "foot.R": rightFoot = bone; break;
                    case "EyeClose.L": leftEye = bone; break;
                    case "EyeClose.R": rightEye = bone; break;
                }
            }
        }
        if (navigationAgent)
        {
            // Rigidbody stays authoritative so pickup, gravity and trigger interactions
            // continue to use the same body. The agent provides steering only.
            navigationAgent.updatePosition = false;
            navigationAgent.updateRotation = false;
            navigationAgent.enabled = false;
            nextPath = new NavMeshPath();
        }
        ShowState(currentState);
    }

    private void Update()
    {
        if (!animator || animator.IsInTransition(0)) return;
        var animatedState = animator.GetCurrentAnimatorStateInfo(0);
        if ((currentState == VictimState.Downed || currentState == VictimState.Dead || UsesLyingCarryPose) &&
            animatedState.fullPathHash == Collapse &&
            animatedState.normalizedTime >= 1f)
            animator.speed = 0f;
        else if (currentState == VictimState.Recovering &&
                 animatedState.fullPathHash == Recover && animatedState.normalizedTime >= 1f)
            ShowState(VictimState.Rescued);
    }

    private void FixedUpdate()
    {
        if (liftable.IsLifted)
        {
            SetDownedRotationLock(false);
            SuspendNavigation();
            wasHeld = true;
            bool previouslyOverhead = carriedOverhead;
            carriedOverhead = overheadGrip && liftable is TA.AdaptiveAnimation.CooperativeCarryObject team &&
                (liftable.Holders.Count == 2 || team.SetDownByBothHolders);
            if (sideBySideGrip && sideBySideGrip.isActiveAndEnabled)
                ShowState(VictimState.Calm);
            else if (currentState != VictimState.Downed && currentState != VictimState.Dead)
                ShowState(VictimState.Cower);
            else if (carriedOverhead && !previouslyOverhead && animator && animator.speed > 0f && animator.HasState(0, Collapse))
                animator.CrossFade(Collapse, .08f, 0, 1f);
            return;
        }

        carriedOverhead = false;
        if (wasHeld)
        {
            home = body.position;
            wasHeld = false;
            lastReleaseTime = Time.fixedTime;
            calmUntil = Time.time + idleDuration;
        }

        // A released body can take a few physics steps to settle into the trigger.
        if (animator && Time.fixedTime - lastReleaseTime <= .4f && !isSafe &&
            currentState != VictimState.Dead && safeZones.Count > 0)
        {
            safeZones.RemoveWhere(zone => !zone || !zone.isActiveAndEnabled);
            if (safeZones.Count > 0)
            {
                isSafe = true;
                liftable.enabled = false;
                ShowState(currentState == VictimState.Downed && animator.HasState(0, Recover)
                    ? VictimState.Recovering : VictimState.Rescued);
            }
        }

        if (!isSafe && currentState != VictimState.Dead) UpdateFireExposure();

        if (isSafe || currentState == VictimState.Downed || currentState == VictimState.Dead)
        {
            SetDownedRotationLock(currentState == VictimState.Downed || currentState == VictimState.Dead);
            SuspendNavigation();
            DriveBody(Vector3.zero);
            return;
        }

        // A rescue starts on the button press. Let the rescuer finish reaching
        // even if the survivor was running away. Heat and knockdown still update above.
        if (AwaitingPickupContact)
        {
            if (currentState != VictimState.Calm) BeginIdle();
            DriveBody(Vector3.zero);
            return;
        }

        if (!BindNavigation())
        {
            if (currentState != VictimState.Calm) BeginIdle();
            DriveBody(Vector3.zero);
            return;
        }
        SyncNavigationPosition();

        if (Fire.TryGetClosestActive(body.position, panicRadius, out var firePosition))
        {
            bool enteringPanic = currentState != VictimState.Panic;
            if (enteringPanic) ShowState(VictimState.Panic);
            bool stalled = false;
            if (enteringPanic || NeedsNewRoute(out stalled))
            {
                // A moving obstacle may stop the body before its carve updates.
                fleeHeadingOffset = stalled ? (fleeHeadingOffset + 1) % FleeHeadings.Length : 0;
                StartRouteCheck();
                navigationAgent.ResetPath();
                TryFlee(firePosition);
            }
            DriveBody(navigationAgent.desiredVelocity);
            return;
        }

        if (currentState != VictimState.Calm && currentState != VictimState.Walking)
        {
            home = body.position;
            BeginIdle();
        }

        if (currentState == VictimState.Walking)
        {
            if (NeedsNewRoute(out bool stalled) && ((!stalled && Time.time >= calmUntil) || !TryPatrol()))
                BeginIdle();
        }
        else if (Time.time >= calmUntil)
        {
            if (walkSpeed > 0f && TryPatrol())
            {
                calmUntil = Time.time + walkDuration;
                ShowState(VictimState.Walking);
            }
            else calmUntil = Time.time + idleDuration;
        }

        DriveBody(currentState == VictimState.Walking ? navigationAgent.desiredVelocity : Vector3.zero);
    }

    private void BeginIdle()
    {
        if (navigationAgent && navigationAgent.enabled && navigationAgent.isOnNavMesh)
            navigationAgent.ResetPath();
        calmUntil = Time.time + idleDuration;
        ShowState(VictimState.Calm);
    }

    private NavMeshQueryFilter NavigationFilter => new NavMeshQueryFilter
    {
        agentTypeID = navigationAgent.agentTypeID,
        areaMask = navigationAgent.areaMask
    };

    private Vector3 Feet => body.position - Vector3.up * navigationAgent.baseOffset;

    private bool BindNavigation()
    {
        if (!navigationAgent || body.isKinematic) return false;
        if (navigationAgent.enabled)
        {
            if (navigationAgent.isOnNavMesh) return true;
            SuspendNavigation();
        }
        if (Time.fixedTime < nextBindAttempt) return false;
        nextBindAttempt = Time.fixedTime + .3f;

        // Retry only when the released body is close to the actual walkable
        // surface. Sampling never moves a victim onto it or through a wall.
        if (!NavMesh.SamplePosition(Feet, out var hit, .45f, NavigationFilter) ||
            HorizontalDistanceSquared(hit.position, Feet) > .18f * .18f)
            return false;

        navigationAgent.enabled = true;
        if (navigationAgent.isOnNavMesh) return true;
        SuspendNavigation();
        return false;
    }

    private void SuspendNavigation()
    {
        if (navigationAgent && navigationAgent.enabled) navigationAgent.enabled = false;
    }

    private void SyncNavigationPosition()
    {
        var position = body.position;
        navigationAgent.nextPosition = new Vector3(position.x, navigationAgent.nextPosition.y, position.z);
    }

    private bool NeedsNewRoute(out bool stalled)
    {
        stalled = false;
        if (navigationAgent.pathPending || Time.fixedTime < nextRouteCheck) return false;
        stalled = navigationAgent.hasPath && HorizontalDistanceSquared(body.position, lastRoutePosition) < .08f * .08f;
        StartRouteCheck();
        return stalled || !navigationAgent.hasPath || navigationAgent.isPathStale ||
            navigationAgent.pathStatus != NavMeshPathStatus.PathComplete ||
            navigationAgent.remainingDistance <= Mathf.Max(NearDestination, navigationAgent.stoppingDistance);
    }

    private void StartRouteCheck()
    {
        lastRoutePosition = body.position;
        nextRouteCheck = Time.fixedTime + RouteCheckInterval;
    }

    private bool TryPatrol()
    {
        for (int attempt = 0; attempt < 8; attempt++)
        {
            Vector2 offset = Random.insideUnitCircle;
            Vector3 destination = new Vector3(home.x + offset.x * radiusX, Feet.y, home.z + offset.y * radiusZ);
            if (TrySetRoute(destination, walkSpeed)) return true;
        }
        return false;
    }

    private void TryFlee(Vector3 firePosition)
    {
        Vector3 away = body.position - firePosition;
        away.y = 0f;
        if (away.sqrMagnitude < .0001f) away = transform.forward;
        away.Normalize();
        float distance = Mathf.Max(2.5f, panicRadius);
        for (int i = 0; i < FleeHeadings.Length; i++)
        {
            float angle = FleeHeadings[(i + fleeHeadingOffset) % FleeHeadings.Length];
            Vector3 direction = Quaternion.Euler(0f, angle, 0f) * away;
            if (TrySetRoute(Feet + direction * distance, panicSpeed)) return;
            if (TrySetRoute(Feet + direction * (distance * .5f), panicSpeed)) return;
        }
    }

    private bool TrySetRoute(Vector3 destination, float speed)
    {
        if (!NavMesh.SamplePosition(destination, out var hit, .75f, NavigationFilter) ||
            HorizontalDistanceSquared(hit.position, body.position) < .50f * .50f ||
            !navigationAgent.CalculatePath(hit.position, nextPath) ||
            nextPath.status != NavMeshPathStatus.PathComplete ||
            !navigationAgent.SetPath(nextPath)) return false;

        navigationAgent.speed = speed;
        StartRouteCheck();
        return true;
    }

    private static float HorizontalDistanceSquared(Vector3 first, Vector3 second)
    {
        var delta = first - second;
        return delta.x * delta.x + delta.z * delta.z;
    }

    private void DriveBody(Vector3 direction)
    {
        if (body.isKinematic) return;
        direction.y = 0f;
        if (!liftable.IsLifted && !AwaitingPickupContact && !isSafe &&
            (currentState == VictimState.Walking || currentState == VictimState.Panic))
            stepTraversal.Move(direction);
        body.velocity = new Vector3(direction.x, body.velocity.y, direction.z);
        if (direction.sqrMagnitude > .0001f)
        {
            var facing = Quaternion.LookRotation(direction, Vector3.up);
            body.MoveRotation(Quaternion.RotateTowards(body.rotation, facing, 540f * Time.fixedDeltaTime));
        }
    }

    private void ShowState(VictimState state)
    {
        if (overheadGrip && state == VictimState.Downed && currentState != state && !liftable.IsLifted)
            overheadGrip.PrepareFall(body);
        currentState = state;
        SetDownedRotationLock((state == VictimState.Downed || state == VictimState.Dead) && !liftable.IsLifted);
        if (!animator || !animator.runtimeAnimatorController) return;
        int nextPose = state == VictimState.Walking ? Walk :
            state == VictimState.Panic ? Panic :
            state == VictimState.Downed || state == VictimState.Dead || (state == VictimState.Cower && UsesLyingCarryPose) ? Collapse :
            state == VictimState.Recovering ? Recover : Idle;
        if (pose == nextPose || !animator.HasState(0, nextPose)) return;
        pose = nextPose;
        animator.speed = 1f;
        // A conscious passenger settles straight into the supported, face-up frame.
        // Health and recovery still depend on the gameplay state, not this clip.
        if (state == VictimState.Cower && UsesLyingCarryPose)
            animator.CrossFade(Collapse, .08f, 0, 1f);
        else
            animator.CrossFadeInFixedTime(pose, .10f, 0);
    }

    internal void ReleaseGroundedFacingForCarry() => SetDownedRotationLock(false);

    private void SetDownedRotationLock(bool locked)
    {
        if (!animator) return;
        var groundedConstraints = RigidbodyConstraints.FreezeRotation;
        // Once the large body has settled into clear space, a player brushing its
        // upright capsule must not push the extended head back through a partition.
        if (overheadGrip) groundedConstraints |= RigidbodyConstraints.FreezePositionX | RigidbodyConstraints.FreezePositionZ;
        if (downedRotationLocked != locked)
        {
            if (locked)
            {
                originalRotationConstraints = body.constraints & groundedConstraints;
                downedFacing = body.rotation;
                body.constraints |= groundedConstraints;
            }
            else
                body.constraints = (body.constraints & ~groundedConstraints) | originalRotationConstraints;
            downedRotationLocked = locked;
        }
        if (!locked || body.isKinematic) return;
        if (body.angularVelocity.sqrMagnitude > .0001f) body.angularVelocity = Vector3.zero;
        if (Quaternion.Angle(body.rotation, downedFacing) > .1f) body.rotation = downedFacing;
    }

    private void UpdateFireExposure()
    {
        float heatRate = Fire.GetSurvivorHeat(capsule, fireHeatRange, out float exposureRate);
        if (currentState == VictimState.Downed)
        {
            downedExposure += exposureRate * Time.fixedDeltaTime;
            if (downedExposure >= downedFireExposureSeconds) DieFromFire();
            return;
        }

        if (heatRate > 0f)
            ApplyFireDamage(heatRate * Time.fixedDeltaTime);
        else
            currentHealth = Mathf.MoveTowards(currentHealth, maxHealth, healthRecoveryPerSecond * Time.fixedDeltaTime);
    }

    public void ApplyFireDamage(float damageAmount)
    {
        if (!isActiveAndEnabled || isSafe || liftable.IsLifted || currentState == VictimState.Downed ||
            currentState == VictimState.Dead || damageAmount <= 0f) return;
        currentHealth = Mathf.Max(0f, currentHealth - damageAmount);
        if (currentHealth > 0f) return;
        if (animator) ShowState(VictimState.Downed);
        else DieFromFire();
    }

    private void DieFromFire()
    {
        // Both survivor rigs can still transport a body. Safe-zone delivery checks Dead separately.
        if (!(cradleGrip && cradleGrip.isActiveAndEnabled) && !HasTwoPlayerCarryGrip)
            liftable.enabled = false;
        ShowState(VictimState.Dead);
    }

    public void SetSafeZone(SafeZoneTrigger zone, bool inside)
    {
        if (currentState == VictimState.Dead) return;
        if (!animator)
        {
            isSafe = inside;
            return;
        }
        if (inside) safeZones.Add(zone);
        else safeZones.Remove(zone);
    }

    private void OnDrawGizmosSelected()
    {
        var center = Application.isPlaying ? home : transform.position;
        Gizmos.color = Color.yellow;
        Gizmos.DrawWireCube(center, new Vector3(radiusX * 2f, .05f, radiusZ * 2f));
        Gizmos.color = Color.red;
        Gizmos.DrawWireSphere(center, panicRadius);
    }
}
