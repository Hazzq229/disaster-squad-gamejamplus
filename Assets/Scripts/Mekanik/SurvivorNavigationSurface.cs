using System.Collections;
using System.Collections.Generic;
using HGame.Objects;
using HInteractions;
using HPhysic;
using TA.AdaptiveAnimation;
using UnityEngine;
using UnityEngine.AI;

[DisallowMultipleComponent]
[DefaultExecutionOrder(-100)]
public sealed class SurvivorNavigationSurface : MonoBehaviour
{
    [SerializeField] private NavMeshData navigationData;

    private readonly List<NavMeshObstacle> addedObstacles = new List<NavMeshObstacle>();
    private readonly List<BoxCollider> obstacleShapes = new List<BoxCollider>();
    private NavMeshDataInstance instance;

    private void OnEnable()
    {
        if (!navigationData) return;
        instance = NavMesh.AddNavMeshData(navigationData);
        StartCoroutine(RegisterObstacles());
    }

    private void OnDisable()
    {
        StopAllCoroutines();
        if (instance.valid) instance.Remove();
        foreach (var obstacle in addedObstacles)
        {
            if (!obstacle) continue;
            obstacle.enabled = false;
            Destroy(obstacle);
        }
        addedObstacles.Clear();
        obstacleShapes.Clear();
    }

    private static bool IsDoorLeaf(Collider collider) =>
        collider.attachedRigidbody && (collider.GetComponentInParent<DoorInteractable>() ||
            collider.GetComponentInParent<PushableDoor>());

    private IEnumerator RegisterObstacles()
    {
        // AdaptiveSceneProps wraps the imported furniture during startup.
        // Wait a frame for the old child rigidbodies to be removed.
        yield return null;
        foreach (var root in gameObject.scene.GetRootGameObjects())
        {
            if (!root.activeInHierarchy) continue;
            foreach (var box in root.GetComponentsInChildren<BoxCollider>())
            {
                if (!IsObstacle(box) || box.GetComponent<NavMeshObstacle>()) continue;
                var obstacle = box.gameObject.AddComponent<NavMeshObstacle>();
                obstacle.shape = NavMeshObstacleShape.Box;
                obstacle.center = box.center;
                obstacle.size = box.size;
                obstacle.carving = true;
                obstacle.carveOnlyStationary = true;
                addedObstacles.Add(obstacle);
                obstacleShapes.Add(box);
                obstacle.enabled = ShouldCarve(box);
            }
        }
        // Fallen thin props must stop blocking the route, and regain their
        // obstacle when stood upright. Existing authored obstacles stay owned
        // by their original component.
        var interval = new WaitForSeconds(.2f);
        while (enabled)
        {
            yield return interval;
            for (int i = 0; i < addedObstacles.Count; i++)
                if (addedObstacles[i]) addedObstacles[i].enabled = obstacleShapes[i] && ShouldCarve(obstacleShapes[i]);
        }
    }

    private static bool ShouldCarve(BoxCollider box) =>
        box.enabled && box.gameObject.activeInHierarchy &&
        ((!box.isTrigger && IsDoorLeaf(box)) || box.bounds.size.y > .18f);

    private static bool IsObstacle(BoxCollider box)
    {
        if (!box.enabled) return false;
        if (!box.isTrigger && IsDoorLeaf(box)) return true;

        // The normalized root proxy covers the whole prop even when its child
        // has the solid collider. Use only this one shape per adapted object.
        if (box.TryGetComponent<AdaptiveSceneProp>(out _)) return true;
        if (box.isTrigger || !box.TryGetComponent(out Liftable liftable)) return false;
        return !box.GetComponent<VictimAI>() && !(liftable is CooperativeHoseGrip) &&
            !(liftable is PhysicCableCon) && !box.GetComponent<HoseWaterController>();
    }
}
