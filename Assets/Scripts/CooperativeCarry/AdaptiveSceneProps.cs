using System.Collections;
using System.Collections.Generic;
using HInteractions;
using UnityEngine;

namespace TA.AdaptiveAnimation
{
    /// <summary>
    /// Opt-in level adapter for imported props. Keeps source meshes, burning components and
    /// world poses intact, while giving the carry system unit-scale, upright physics roots.
    /// </summary>
    [DefaultExecutionOrder(-200)]
    public sealed class AdaptiveSceneProps : MonoBehaviour
    {
        [SerializeField] private Transform propsRoot;
        [SerializeField] private CapsuleCollider playerReference;
        [SerializeField] private CarryWeightSpeedProfile speedProfile;
        [SerializeField] private Transform[] additionalProps = new Transform[0];
        [SerializeField] private string[] fixedPropPrefixes = { "Props_FireTruck" };
        [Header("Ground pushing")]
        [SerializeField, Min(0f)] private float maximumPushWeight = 15f;
        [SerializeField, Min(0f)] private float pushForce = 120f;
        [SerializeField, Min(.05f)] private float maximumPushSpeed = 1f;
        public readonly List<AdaptiveSceneProp> Props = new();
        public bool IsReady { get; private set; }

        // Scene-authored players can be assigned in the Inspector; spawned players
        // are supplied by the spawner before this adapter's Start coroutine runs.
        public void BindPlayerReference(CapsuleCollider player)
        {
            if (!playerReference && player) playerReference = player;
        }

        public static ScenePropSize Classify(Vector3 size, float playerHeight)
        {
            float longest = Mathf.Max(size.x, size.y, size.z);
            return longest <= playerHeight * .3f ? ScenePropSize.Small :
                longest <= playerHeight * .55f ? ScenePropSize.Medium : ScenePropSize.Big;
        }

        private IEnumerator Start()
        {
            if (!propsRoot || !playerReference || !speedProfile)
            { Debug.LogError("AdaptiveSceneProps requires a level root, player collider and speed profile.", this); yield break; }
            var candidates = new List<Transform>();
            foreach (var item in propsRoot.GetComponentsInChildren<Transform>(true))
            {
                if (item == propsRoot) continue;
                // Explicitly configured objects do not depend on naming conventions.
                if (item.TryGetComponent<ScenePropCarrySettings>(out _))
                {
                    if (item.GetComponentInChildren<MeshRenderer>(true)) candidates.Add(item);
                    continue;
                }
                if (item.GetComponentInParent<ScenePropCarrySettings>()) continue;
                if (!item.name.StartsWith("Props_")) continue;
                bool excluded = false;
                foreach (string prefix in fixedPropPrefixes)
                    if (item.name.StartsWith(prefix)) excluded = true;
                for (Transform p = item.parent; p && p != propsRoot; p = p.parent)
                    if (p.name.StartsWith("Props_") && p.GetComponentInChildren<Renderer>())
                    {
                        // Organizational containers are not physical props.
                        if (p.name != "Props_Static" && p.name != "Props_Interactive") excluded = true;
                    }
                if (!excluded && item.name != "Props_Static" && item.name != "Props_Interactive" &&
                    item.GetComponentInChildren<MeshRenderer>(true)) candidates.Add(item);
            }
            float playerHeight = playerReference.height * Mathf.Abs(playerReference.transform.lossyScale.y);
            foreach (var extra in additionalProps)
                if (extra && !candidates.Contains(extra) && extra.GetComponentInChildren<MeshRenderer>(true)) candidates.Add(extra);
            foreach (var visual in candidates) Prepare(visual, playerHeight);
            // Destroy() completes at end of frame; old child rigidbodies must be gone before pickup.
            yield return null;
            foreach (var prop in Props) prop.GetComponent<Liftable>().enabled = true;
            IsReady = true;
        }

        private void Prepare(Transform visual, float playerHeight)
        {
            bool wasActive = visual.gameObject.activeInHierarchy;
            var renderers = visual.GetComponentsInChildren<MeshRenderer>(true);
            var bounds = renderers[0].bounds;
            foreach (var renderer in renderers) bounds.Encapsulate(renderer.bounds);
            var primary = renderers[0];
            Vector3 size = primary.localBounds.size;
            Vector3 longestHorizontal = Vector3.forward;
            float length = 0f;
            foreach (Vector3 axis in new[] { Vector3.right * size.x, Vector3.up * size.y, Vector3.forward * size.z })
            {
                Vector3 world = primary.transform.TransformVector(axis); world.y = 0f;
                if (world.sqrMagnitude > length) { length = world.sqrMagnitude; longestHorizontal = world; }
            }
            var settings = visual.GetComponent<ScenePropCarrySettings>();
            // Manual contacts can be on either end of an imported model. Keep
            // the occupied volume beyond the hands, not behind them in the holder.
            if (settings && !settings.RequiresTwoPlayers && settings.GripKind == ScenePropGripKind.ManualSingle)
            {
                Vector3 intoObject = bounds.center - (settings.ManualGripA + settings.ManualGripB) * .5f;
                if (Vector3.Dot(longestHorizontal.normalized, intoObject) < -.01f)
                    longestHorizontal = -longestHorizontal;
            }
            var root = new GameObject("Carry_" + visual.name);
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(root, visual.gameObject.scene);
            root.transform.SetPositionAndRotation(bounds.center, Quaternion.LookRotation(longestHorizontal.normalized, Vector3.up));
            // Root stays outside imported transform chains, which may contain nonuniform scale.
            var localBounds = new Bounds(); bool first = true;
            foreach (var renderer in renderers)
            {
                Bounds b = renderer.localBounds;
                for (int i = 0; i < 8; i++)
                {
                    var corner = b.center + Vector3.Scale(b.extents,
                        new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                    var p = root.transform.InverseTransformPoint(renderer.transform.TransformPoint(corner));
                    if (first) { localBounds = new Bounds(p, Vector3.zero); first = false; } else localBounds.Encapsulate(p);
                }
            }
            root.transform.position = root.transform.TransformPoint(localBounds.center);
            Vector3 dimensions = localBounds.size;
            dimensions = Vector3.Max(dimensions, Vector3.one * .025f);
            bool team = settings ? settings.RequiresTwoPlayers :
                Mathf.Max(dimensions.x, dimensions.z) > playerHeight * .65f ||
                (visual.name.ToLowerInvariant().Contains("bookshelf") && Mathf.Max(dimensions.x, dimensions.y, dimensions.z) > playerHeight * .5f);
            ScenePropSize category = team ? ScenePropSize.Big : Classify(dimensions, playerHeight);
            float weight = settings ? settings.WeightKg : team ? 60f : category == ScenePropSize.Small ? 5f : category == ScenePropSize.Medium ? 15f : 30f;

            foreach (var old in visual.GetComponentsInChildren<Liftable>(true)) { old.enabled = false; Destroy(old); }
            foreach (var body in visual.GetComponentsInChildren<Rigidbody>(true))
            { body.isKinematic = true; body.detectCollisions = false; Destroy(body); }
            visual.SetParent(root.transform, true);
            foreach (var t in visual.GetComponentsInChildren<Transform>(true)) t.gameObject.isStatic = false;
            var rb = root.AddComponent<Rigidbody>();
            rb.mass = weight; rb.isKinematic = true; rb.useGravity = true;
            var shape = root.AddComponent<BoxCollider>(); shape.size = dimensions;
            // Keep existing colliders on the visual for heat detection and detailed collision.
            var colliders = visual.GetComponentsInChildren<Collider>(true);
            bool solid = false;
            foreach (var c in colliders)
            {
                if (c is MeshCollider mesh && !mesh.convex) mesh.convex = true;
                if (c.enabled && !c.isTrigger) solid = true;
            }
            shape.isTrigger = solid;
            root.AddComponent<CarryAnimationLoad>().Configure(weight);
            float gripY = Mathf.Min(0f, .55f - dimensions.y * .5f);
            // These imported models have readable meshes and calibrated surface grips.
            bool surfaceGrip = settings ? settings.GripKind == ScenePropGripKind.BoxSurface :
                visual.name.StartsWith("Props_Computer_01") || visual.name.StartsWith("Props_Table_01");
            var provider = root.AddComponent<ScenePropGripProvider>();
            provider.Configure(shape, gripY, team, surfaceGrip);
            if (!team && settings && settings.GripKind == ScenePropGripKind.ManualSingle)
                provider.ConfigureSingleContacts(settings.ManualGripA, settings.ManualGripB, settings.ManualCarryRotation);
            gripY = provider.GripHeight;
            Liftable liftable;
            if (team)
            {
                var carry = root.AddComponent<CooperativeCarryObject>();
                carry.ConfigureProp(speedProfile, gripY); liftable = carry;
            }
            else
            {
                liftable = root.AddComponent<Liftable>();
                var attachment = root.AddComponent<StableCarryAttachment>();
                // Defaults preserve the existing short-arm pose; authored manual
                // contacts can use a different held orientation and contact height.
                Vector3 contactOffset = settings && settings.GripKind == ScenePropGripKind.ManualSingle
                    ? settings.ManualCarryContactOffset : Vector3.back * .08f;
                Quaternion heldRotation = settings && settings.GripKind == ScenePropGripKind.ManualSingle
                    ? settings.ManualCarryRotation : Quaternion.identity;
                attachment.ConfigurePose(-(heldRotation * provider.SingleGripCenter) + contactOffset, heldRotation);
                attachment.DynamicOnRelease = true;
                root.AddComponent<CarryWeightMovement>().Configure(speedProfile);
            }
            liftable.enabled = false;
            var pushing = root.AddComponent<ScenePropPushable>();
            pushing.Configure(liftable, settings ? settings.PushMode : ScenePropPushMode.ByWeight,
                maximumPushWeight, pushForce, maximumPushSpeed);
            var metadata = root.AddComponent<AdaptiveSceneProp>(); metadata.Configure(category, dimensions, team, visual);
            Props.Add(metadata);
            root.SetActive(wasActive);
        }
    }
}
