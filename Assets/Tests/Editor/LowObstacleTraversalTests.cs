using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

public class LowObstacleTraversalTests
{
    protected virtual string Scene => "Assets/Scenes/Gameloop_IJUN.unity";
    const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static NavMeshData navigation;
    static NavMeshDataInstance navInstance;
    static Type T(string name) => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name)).First(t => t != null);
    static void Set(object o, string field, object value) => o.GetType().GetField(field, Flags).SetValue(o, value);
    static object Call(object o, string method, params object[] args) => o.GetType().GetMethod(method, Flags).Invoke(o, args);
    static void Keys(params string[] keys) => typeof(CooperativeHoseTests).GetMethod("KeyboardState", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { keys });
    static IEnumerator Wait(float seconds) { for (float end = Time.time + seconds; Time.time < end;) yield return null; }
    static GameObject Box(string name, Vector3 point, Vector3 size)
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        go.name = name; go.transform.position = point; go.transform.localScale = size;
        return go;
    }
    static void Position(GameObject actor, float x, float z)
    {
        var body = actor.GetComponent<Rigidbody>();
        float offset = actor.transform.position.y - actor.GetComponent<CapsuleCollider>().bounds.min.y;
        Vector3 point = new Vector3(x, 20f + offset + .01f, z);
        actor.transform.SetPositionAndRotation(point, Quaternion.identity);
        body.position = point; body.rotation = Quaternion.identity;
        body.velocity = Vector3.zero; body.angularVelocity = Vector3.zero;
        Physics.SyncTransforms();
    }

    [UnityTearDown]
    public IEnumerator Cleanup()
    {
        if (Application.isPlaying)
        {
            typeof(CooperativeHoseTests).GetMethod("ResetKeyboard", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, null);
            if (navInstance.valid) navInstance.Remove();
            if (navigation) Object.Destroy(navigation);
            yield return new ExitPlayMode();
        }
        EditorSceneManager.OpenScene(Scene);
    }

    [UnityTest]
    public IEnumerator BothPlayersCrossLowObjectsButRespectWallsAndCeilings()
    {
        EditorSceneManager.OpenScene(Scene);
        yield return new EnterPlayMode();
        yield return Wait(.4f);
        Box("Low obstacle test floor", new Vector3(100, 19.75f, 100), new Vector3(30, .5f, 30));
        foreach (string name in new[] { "Player1", "Player2" })
        {
            var actor = GameObject.Find(name);
            Set(actor.GetComponent(T("ThirdPersonPlayerController")), "_useCameraRelativeMovement", false);
            foreach (string scenario in new[] { "low", "wall", "ceiling" })
            {
                Position(actor, 100, 100);
                float initialY = actor.GetComponent<Rigidbody>().position.y;
                float height = scenario == "wall" ? .5f : .12f;
                var step = Box(scenario, new Vector3(100, 20f + height * .5f, 101.2f), new Vector3(3, height, .7f));
                GameObject ceiling = null;
                if (scenario == "ceiling")
                    ceiling = Box("Low ceiling", new Vector3(100, actor.GetComponent<CapsuleCollider>().bounds.max.y + .05f + .1f, 101), new Vector3(3, .2f, 3));
                Physics.SyncTransforms();
                Keys(name == "Player1" ? "W" : "UpArrow");
                float highest = initialY;
                for (float end = Time.time + 3f; Time.time < end;)
                {
                    yield return null;
                    highest = Mathf.Max(highest, actor.GetComponent<Rigidbody>().position.y);
                }
                Keys(); yield return Wait(.3f);
                Debug.Log(name + " " + scenario + " z=" + actor.transform.position.z + " rise=" + (highest - initialY) + " finalY=" + actor.transform.position.y);
                if (scenario == "low")
                {
                    Assert.Greater(actor.transform.position.z, 102.5f, name + " must cross the entire low object");
                    Assert.Greater(highest - initialY, .07f, name + " must step onto the object");
                    Assert.That(actor.transform.position.y, Is.EqualTo(initialY).Within(.025f), "Return to the original floor");
                }
                else
                {
                    Assert.Less(actor.transform.position.z, 100.95f, name + " must not bypass " + scenario);
                    Assert.Less(highest - initialY, .04f, "Do not lift into a blocked capsule volume");
                }
                Object.Destroy(step); if (ceiling) Object.Destroy(ceiling);
                yield return null;
            }
            Position(actor, 108, 100);
        }
    }

    [UnityTest]
    public IEnumerator PickupOnLowObjectDoesNotLeavePlayerFloating()
    {
        EditorSceneManager.OpenScene(Scene);
        yield return new EnterPlayMode();
        yield return Wait(.4f);
        Box("Interrupted step floor", new Vector3(100, 19.75f, 100), new Vector3(30, .5f, 30));
        Box("Interrupted step", new Vector3(100, 20.06f, 101.2f), new Vector3(3, .12f, .7f));
        var player = GameObject.Find("Player1");
        Set(player.GetComponent(T("ThirdPersonPlayerController")), "_useCameraRelativeMovement", false);
        Position(player, 100, 100);
        float baseY = player.transform.position.y;
        Keys("W");
        for (float end = Time.time + 3f; Time.time < end && player.transform.position.z < 101.1f;) yield return null;
        Keys(); yield return Wait(.15f);
        Assert.Greater(player.transform.position.y - baseY, .07f);
        var item = Object.FindObjectsOfType(T("HInteractions.Liftable")).Cast<Component>()
            .First(p => p.name.Contains("Props_Book") && p.GetComponent<Rigidbody>().mass <= 5f);
        var body = item.GetComponent<Rigidbody>();
        item.transform.position = player.transform.position + Vector3.forward * .5f + Vector3.up * .5f;
        body.position = item.transform.position;
        Physics.SyncTransforms();
        var interaction = player.GetComponent(T("HPlayer.InteractionController"));
        Call(interaction, "PickUpObject", item);
        Assert.AreSame(item, interaction.GetType().GetProperty("HeldObject").GetValue(interaction));
        Keys("W"); yield return Wait(4f); Keys(); yield return Wait(.3f);
        Assert.Greater(player.transform.position.z, 102.4f);
        Assert.That(player.transform.position.y, Is.EqualTo(baseY).Within(.025f), "Finish descent even while holding an object");
        Assert.AreSame(item, interaction.GetType().GetProperty("HeldObject").GetValue(interaction));
    }

    [UnityTest]
    public IEnumerator BothNpcModelsNavigateAcrossLowObjectsAndFallenPropsStopCarving()
    {
        EditorSceneManager.OpenScene(Scene);
        yield return new EnterPlayMode();
        yield return Wait(.4f);
        var floor = Box("NPC low obstacle test floor", new Vector3(100, 19.75f, 100), new Vector3(30, .5f, 30));
        var settings = NavMesh.GetSettingsByID(0);
        settings.agentRadius = .36f; settings.agentHeight = 1.08f; settings.agentClimb = .23f;
        navigation = NavMeshBuilder.BuildNavMeshData(settings, new List<NavMeshBuildSource> {
            new NavMeshBuildSource { shape = NavMeshBuildSourceShape.Box, transform = Matrix4x4.Translate(floor.transform.position), size = floor.transform.localScale }
        }, new Bounds(floor.transform.position, new Vector3(30, 4, 30)), Vector3.zero, Quaternion.identity);
        navInstance = NavMesh.AddNavMeshData(navigation);
        foreach (string name in new[] { "Victim", "Badak - Survivor" })
        {
            var actor = GameObject.Find(name); Assert.NotNull(actor);
            var victim = actor.GetComponent(T("VictimAI"));
            var agent = actor.GetComponent<NavMeshAgent>();
            agent.enabled = false;
            Position(actor, 100, 100);
            Set(victim, "currentState", Enum.Parse(T("VictimAI+VictimState"), "Calm"));
            Set(victim, "currentHealth", 100f);
            Set(victim, "calmUntil", Time.time + 30f);
            var step = Box("NPC step", new Vector3(100, 20.06f, 101.2f), new Vector3(3, .12f, .7f));
            Physics.SyncTransforms();
            yield return Wait(.3f);
            Assert.IsTrue(agent.isOnNavMesh, name + " must bind to test NavMesh");
            Assert.IsTrue((bool)Call(victim, "TrySetRoute", new Vector3(100, 20, 104), .8f));
            Set(victim, "currentState", Enum.Parse(T("VictimAI+VictimState"), "Walking"));
            Set(victim, "calmUntil", Time.time + 30f);
            float baseY = actor.transform.position.y, highest = baseY;
            for (float end = Time.time + 7f; Time.time < end && actor.transform.position.z < 103.3f;)
            {
                yield return null;
                highest = Mathf.Max(highest, actor.transform.position.y);
            }
            Debug.Log(name + " low step z=" + actor.transform.position.z + " rise=" + (highest - baseY));
            Assert.Greater(actor.transform.position.z, 103f, "NPC must cross without a detour or stalled route");
            Assert.That(actor.transform.position.x, Is.EqualTo(100f).Within(.25f));
            Assert.Greater(highest - baseY, .07f);
            Object.Destroy(step);
            agent.enabled = false; ((Behaviour)victim).enabled = false;
            Position(actor, 108, 100);
            yield return null;
        }
        // Exercise the runtime navigation obstacle attached to an actual adapted prop.
        var prop = Object.FindObjectsOfType(T("TA.AdaptiveAnimation.AdaptiveSceneProp")).Cast<Component>()
            .First(p => p.GetComponent<NavMeshObstacle>());
        var box = prop.GetComponent<BoxCollider>();
        prop.transform.SetPositionAndRotation(new Vector3(100, 20.5f, 105), Quaternion.identity);
        box.center = Vector3.zero; box.size = new Vector3(1, 1, .12f);
        var carve = prop.GetComponent<NavMeshObstacle>(); carve.center = box.center; carve.size = box.size;
        Physics.SyncTransforms(); yield return Wait(1f);
        Assert.IsTrue(NavMesh.Raycast(new Vector3(100, 20, 104), new Vector3(100, 20, 106), out _, NavMesh.AllAreas));
        prop.transform.rotation = Quaternion.Euler(90, 0, 0);
        prop.transform.position = new Vector3(100, 20.06f, 105);
        Physics.SyncTransforms(); yield return Wait(1f);
        Assert.IsFalse(carve.enabled, "A fallen thin prop must no longer carve");
        Assert.IsFalse(NavMesh.Raycast(new Vector3(100, 20, 104), new Vector3(100, 20, 106), out _, NavMesh.AllAreas), "The route must reopen after the prop falls flat");
    }
}
