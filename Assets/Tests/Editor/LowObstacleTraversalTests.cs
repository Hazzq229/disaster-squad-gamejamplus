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
    public IEnumerator BothPlayersCrossAuthoredPaintingsWhileCarryingSurvivor()
    {
        EditorSceneManager.OpenScene(Scene);
        yield return new EnterPlayMode();
        yield return Wait(.5f);
        Box("Survivor painting floor", new Vector3(100, 19.75f, 100), new Vector3(30, .5f, 30));
        var paintings = Object.FindObjectsOfType(T("TA.AdaptiveAnimation.AdaptiveSceneProp")).Cast<Component>()
            .Where(p => p.name == "Carry_Props_Poster_06" || p.name == "Carry_Props_Poster_08").ToArray();
        Assert.AreEqual(2, paintings.Length);
        var survivor = GameObject.Find("Victim").GetComponent(T("VictimAI"));
        survivor.GetComponent<NavMeshAgent>().enabled = false;
        Call(survivor, "ApplyFireDamage", float.MaxValue);
        yield return Wait(3f);
        var item = survivor.GetComponent(T("HInteractions.Liftable"));
        foreach (string name in new[] { "Player1", "Player2" })
        {
            var player = GameObject.Find(name);
            var actor = player.GetComponent(T("HPlayer.InteractionController"));
            Set(player.GetComponent(T("ThirdPersonPlayerController")), "_useCameraRelativeMovement", false);
            foreach (bool carrying in new[] { false, true })
            {
                Position(player, 100, 100);
                if (carrying)
                {
                    var pos = typeof(GameloopMigrationTests).GetMethod("Position", BindingFlags.Static | BindingFlags.NonPublic);
                    pos.Invoke(null, new object[] { survivor.gameObject, player.transform.position + Vector3.forward * .7f, Quaternion.identity });
                    Call(actor, "BeginPickup", item);
                    yield return Wait(5f);
                    Assert.AreSame(item, actor.GetType().GetProperty("HeldObject").GetValue(actor));
                    var attachment = survivor.GetComponent(T("HInteractions.StableCarryAttachment"));
                    var loadBounds = survivor.GetComponent<CapsuleCollider>().bounds;
                    var ceiling = Box("Survivor step clearance", new Vector3(loadBounds.center.x,
                        loadBounds.max.y + .06f, loadBounds.center.z), new Vector3(.3f, .1f, .3f));
                    Physics.SyncTransforms();
                    Assert.Less((float)Call(attachment, "LimitStepHeight", .15f), .5f,
                        "Do not lift the held survivor into an overhead obstacle");
                    Object.Destroy(ceiling); yield return null;
                }
                foreach (var painting in paintings)
                {
                    Position(player, 100, 100);
                    // Keep the original rotation, thickness and small air gap.
                    var rb = painting.GetComponent<Rigidbody>(); rb.isKinematic = true;
                    Vector3 original = painting.transform.position;
                    Vector3 point = new Vector3(100, 20 + original.y - .165f, 101.6f);
                    painting.transform.position = point; rb.position = point;
                    Physics.SyncTransforms();
                    float baseY = player.transform.position.y, highest = baseY;
                    bool captured = false;
                    Keys(name == "Player1" ? "W" : "UpArrow");
                    for (float end = Time.time + 7f; Time.time < end && player.transform.position.z < 103.3f;)
                    {
                        yield return null; highest = Mathf.Max(highest, player.transform.position.y);
                        if (carrying && !captured && player.transform.position.y - baseY > .025f)
                        {
                            CooperativeHoseTests.Capture("Temp/SurvivorPainting-" + painting.name + "-" + name + ".png",
                                player.transform.position + Vector3.up * .7f);
                            captured = true;
                        }
                    }
                    Keys(); yield return Wait(.5f);
                    Debug.Log(name + " carrying=" + carrying + " " + painting.name + " z=" + player.transform.position.z + " rise=" + (highest - baseY));
                    Assert.Greater(player.transform.position.z, 103f, "Cross the entire authored frame");
                    Assert.Greater(highest - baseY, .025f, "Step onto its top rather than bypassing collision");
                    Assert.That(player.transform.position.y, Is.EqualTo(baseY).Within(.025f), "Settle after crossing");
                    if (carrying)
                    {
                        Assert.AreSame(item, actor.GetType().GetProperty("HeldObject").GetValue(actor));
                        typeof(SurvivorFlowTests).GetMethod("AssertShoulderSupport", BindingFlags.Static | BindingFlags.NonPublic)
                            .Invoke(null, new object[] { actor, survivor });
                    }
                    painting.transform.position = original; rb.position = original;
                }
                if (carrying)
                {
                    Keys(name == "Player1" ? "F" : "RightCtrl"); yield return Wait(.12f); Keys(); yield return Wait(4f);
                    Assert.IsNull(actor.GetType().GetProperty("HeldObject").GetValue(actor), "Release remains available after stepping");
                }
            }
            Position(player, 108, 100);
        }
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

    [UnityTest]
    public IEnumerator BothPlayersCarrySurvivorAcrossOriginalPaintingsAndStorageDoor()
    {
        foreach (string name in new[] { "Player1", "Player2" })
        {
            EditorSceneManager.OpenScene(Scene);
            yield return new EnterPlayMode();
            var survivor = GameObject.Find("Tupai - Area Kantor").GetComponent(T("VictimAI"));
            Call(survivor, "ApplyFireDamage", float.MaxValue);
            yield return Wait(.5f); // Runtime player prefabs spawn after scene entry.
            var player = GameObject.Find(name);
            var actor = player.GetComponent(T("HPlayer.InteractionController"));
            var item = survivor.GetComponent(T("HInteractions.Liftable"));
            Set(player.GetComponent(T("ThirdPersonPlayerController")), "_useCameraRelativeMovement", false);
            yield return Wait(3f);
            var door = GameObject.Find("PF_InteractiveDoor (3)").GetComponent(T("HGame.Objects.DoorInteractable"));
            var fixedProps = Object.FindObjectsOfType(T("TA.AdaptiveAnimation.AdaptiveSceneProp")).Cast<Component>()
                .Where(p => p.name.Contains("Poster_06") || p.name.Contains("Poster_08") ||
                    p.name.Contains("Table_01") || p.name.Contains("Chair_01")).ToArray();
            var positions = fixedProps.Select(p => p.transform.position).ToArray();
            var rotations = fixedProps.Select(p => p.transform.rotation).ToArray();
            Vector3 doorPosition = door.transform.position;
            Assert.IsTrue((bool)Call(door, "TryReserve", actor, true));
            Assert.IsTrue((bool)Call(door, "PerformReservedAction", actor));
            yield return Wait(2f); Call(door, "Release", actor);
            Assert.IsTrue((bool)door.GetType().GetProperty("IsOpen").GetValue(door));
            // Only set the player at the start of the approach. The authored
            // survivor, frames, furniture and door are never teleported.
            float y = player.transform.position.y;
            typeof(GameloopMigrationTests).GetMethod("Position", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, new object[] { player, new Vector3(3.65f, y, -5.15f), Quaternion.LookRotation(Vector3.back) });
            Keys(name == "Player1" ? "F" : "RightCtrl"); yield return Wait(.12f); Keys();
            for (float end = Time.time + 7f; Time.time < end &&
                (actor.GetType().GetProperty("HeldObject").GetValue(actor) == null ||
                 (bool)actor.GetType().GetProperty("IsPickingUp").GetValue(actor));) yield return null;
            Assert.AreSame(item, actor.GetType().GetProperty("HeldObject").GetValue(actor), "Actual grab must select the authored office survivor");
            Vector3[] route = {
                new Vector3(3.61f, 0, -8.61f), new Vector3(3.61f, 0, -10.65f),
                new Vector3(10.95f, 0, -10.65f), new Vector3(10.95f, 0, -8.09f),
                new Vector3(10.95f, 0, -7.05f), new Vector3(10.95f, 0, -9.50f),
                new Vector3(13.35f, 0, -9.50f)
            };
            for (int waypoint = 0; waypoint < route.Length; waypoint++)
            {
                Vector3 goal = route[waypoint];
                float deadline = Time.time + 12f;
                while (Vector3.ProjectOnPlane(goal - player.transform.position, Vector3.up).magnitude > .16f && Time.time < deadline)
                {
                    Vector3 delta = goal - player.transform.position;
                    string key = Mathf.Abs(delta.x) > Mathf.Abs(delta.z) ? (delta.x > 0 ? "D" : "A") : (delta.z > 0 ? "W" : "S");
                    if (name == "Player2") key = key == "D" ? "RightArrow" : key == "A" ? "LeftArrow" : key == "W" ? "UpArrow" : "DownArrow";
                    Keys(key); yield return null;
                    Assert.AreSame(item, actor.GetType().GetProperty("HeldObject").GetValue(actor));
                }
                Keys(); yield return Wait(.15f);
                CooperativeHoseTests.Capture("Temp/OriginalSurvivorRoute-" + name + "-" + waypoint + ".png",
                    player.transform.position + Vector3.up * .7f);
                Debug.Log("ORIGINAL SURVIVOR ROUTE " + name + " waypoint=" + waypoint + " position=" + player.transform.position);
                Assert.Less(Vector3.ProjectOnPlane(goal - player.transform.position, Vector3.up).magnitude, .3f,
                    name + " stuck before waypoint " + waypoint);
                typeof(SurvivorFlowTests).GetMethod("AssertShoulderSupport", BindingFlags.Static | BindingFlags.NonPublic)
                    .Invoke(null, new object[] { actor, survivor });
            }
            Keys(name == "Player1" ? "F" : "RightCtrl"); yield return Wait(.12f); Keys(); yield return Wait(4f);
            Assert.IsNull(actor.GetType().GetProperty("HeldObject").GetValue(actor), "Release inside the actual storage room");
            Assert.IsFalse((bool)actor.GetType().GetProperty("IsPlacingDown").GetValue(actor));
            Assert.AreEqual(doorPosition, door.transform.position, "Keep the authored doorway location");
            for (int i = 0; i < fixedProps.Length; i++)
            {
                Assert.Less(Vector3.Distance(positions[i], fixedProps[i].transform.position), .015f, "Route must not rearrange " + fixedProps[i].name);
                Assert.Less(Quaternion.Angle(rotations[i], fixedProps[i].transform.rotation), .5f);
            }
            yield return new ExitPlayMode();
        }
    }
}
