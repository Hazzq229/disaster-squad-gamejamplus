using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

public class ScenePropPushTests
{
    protected virtual string Scene => "Assets/Scenes/Gameloop_IJUN.unity";
    const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static Type T(string name) => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name)).First(t => t != null);
    static Component C(GameObject go, string type) => go.GetComponent(T(type));
    static object P(object value, string name) => value.GetType().GetProperty(name).GetValue(value);
    static void Keys(params string[] keys) => typeof(CooperativeHoseTests).GetMethod("KeyboardState", BindingFlags.Static | BindingFlags.NonPublic)
        .Invoke(null, new object[] { keys });
    static IEnumerator Wait(float seconds) { for (float end = Time.time + seconds; Time.time < end;) yield return null; }
    static float HorizontalDistance(Vector3 a, Vector3 b) => Vector3.ProjectOnPlane(a - b, Vector3.up).magnitude;

    static Component[] PushableChairs() => Object.FindObjectsOfType(T("TA.AdaptiveAnimation.ScenePropPushable"))
        .Cast<Component>().Where(p => p.name.Contains("Props_Chair") && (bool)P(p, "CanBePushed"))
        .OrderBy(p => p.name).ToArray();

    static Bounds SolidBounds(Rigidbody body)
    {
        var colliders = body.GetComponentsInChildren<Collider>().Where(c => c.enabled && !c.isTrigger && c.attachedRigidbody == body).ToArray();
        Assert.Greater(colliders.Length, 0, body.name + " needs its original solid collider");
        var bounds = colliders[0].bounds;
        foreach (var collider in colliders.Skip(1)) bounds.Encapsulate(collider.bounds);
        return bounds;
    }

    static void MakeFloor()
    {
        var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
        floor.name = "Push verification floor";
        floor.transform.position = new Vector3(100f, 19.75f, 100f);
        floor.transform.localScale = new Vector3(50f, .5f, 50f);
        Physics.SyncTransforms();
    }

    static void PlaceProp(Rigidbody body, float x)
    {
        if (!body.isKinematic) { body.velocity = Vector3.zero; body.angularVelocity = Vector3.zero; }
        body.isKinematic = true;
        Vector3 position = new Vector3(x, 20f + body.position.y - SolidBounds(body).min.y + .01f, 100f);
        body.transform.position = position;
        body.position = position;
        Physics.SyncTransforms();
    }

    static void PlacePlayerBehind(GameObject player, Rigidbody prop)
    {
        var capsule = player.GetComponent<CapsuleCollider>();
        var body = player.GetComponent<Rigidbody>();
        float floorOffset = body.position.y - capsule.bounds.min.y;
        var bounds = SolidBounds(prop);
        Vector3 position = new Vector3(bounds.center.x, 20f + floorOffset + .015f,
            bounds.min.z - capsule.bounds.extents.z - .08f);
        player.transform.SetPositionAndRotation(position, Quaternion.identity);
        body.position = position; body.rotation = Quaternion.identity; body.velocity = Vector3.zero;
        C(player, "ThirdPersonPlayerController").GetType().GetProperty("UseCameraRelativeMovement").SetValue(C(player, "ThirdPersonPlayerController"), false);
        Physics.SyncTransforms();
    }

    static void Configure(Component pushing, string mode, float weightLimit)
    {
        pushing.GetType().GetMethod("Configure").Invoke(pushing, new object[]
        {
            C(pushing.gameObject, "HInteractions.Liftable"), Enum.Parse(T("TA.AdaptiveAnimation.ScenePropPushMode"), mode),
            weightLimit, 120f, 1f
        });
    }

    [UnityTest]
    public IEnumerator BothPlayersPushLightChairsAndHeavyTableResists()
    {
        EditorSceneManager.OpenScene(Scene);
        yield return new EnterPlayMode();
        yield return Wait(.6f);
        MakeFloor();
        var players = new[] { GameObject.Find("Player1"), GameObject.Find("Player2") };
        var chairs = PushableChairs();
        Assert.GreaterOrEqual(chairs.Length, 2, "The authored scene must have at least two lightweight chairs eligible for pushing");
        var garbage = Object.FindObjectsOfType(T("TA.AdaptiveAnimation.ScenePropPushable")).Cast<Component>()
            .First(p => p.name.Contains("Props_Garbage"));
        Assert.IsTrue((bool)P(garbage, "CanBePushed"), "The authored garbage bin must be pushable");
        var bodies = new[] { chairs[0].GetComponent<Rigidbody>(), garbage.GetComponent<Rigidbody>() };
        var starts = new Vector3[2];
        var masses = bodies.Select(b => b.mass).ToArray();
        for (int i = 0; i < 2; i++)
        {
            Assert.NotNull(players[i]);
            Assert.IsTrue(bodies[i].isKinematic, "Props must retain their authored poses before contact");
            PlaceProp(bodies[i], 96f + i * 8f);
            PlacePlayerBehind(players[i], bodies[i]);
            starts[i] = bodies[i].position;
        }
        yield return Wait(.15f);
        Keys("W", "UpArrow");
        yield return Wait(2f);
        Keys();
        for (int i = 0; i < 2; i++)
        {
            float distance = HorizontalDistance(bodies[i].position, starts[i]);
            TestContext.WriteLine(players[i].name + " pushed " + bodies[i].name + " mass=" + masses[i] + " kg distance=" + distance + " m");
            Assert.Greater(distance, .25f, players[i].name + " must move an actual lightweight chair by walking into it");
            Assert.Greater(bodies[i].position.z - starts[i].z, .2f, "The chair must move in the player's requested direction");
            Assert.AreEqual(masses[i], bodies[i].mass, "Pushing must not alter carry weight");
            Assert.IsFalse((bool)P(C(bodies[i].gameObject, "HInteractions.Liftable"), "IsLifted"));
            Assert.IsNull(P(C(players[i], "HPlayer.InteractionController"), "HeldObject"));
        }
        yield return Wait(.3f);

        var heavy = Object.FindObjectsOfType(T("TA.AdaptiveAnimation.ScenePropPushable")).Cast<Component>()
            .First(p => p.name.Contains("Props_Table") && !(bool)P(p, "CanBePushed") && p.GetComponent<Rigidbody>().mass >= 30f);
        var table = heavy.GetComponent<Rigidbody>();
        PlaceProp(table, 112f);
        PlacePlayerBehind(players[0], table);
        Vector3 initial = table.position;
        Keys("W"); yield return Wait(1.25f); Keys();
        Assert.Less(HorizontalDistance(table.position, initial), .015f, "An unheld heavy table must resist ordinary player contact");

        // Release physics may make furniture dynamic. It must settle under gravity
        // and still resist pushing afterward, without freezing above the floor.
        yield return Wait(.2f);
        table.position += Vector3.up * .08f;
        table.isKinematic = false; table.useGravity = true;
        yield return Wait(1f);
        Assert.Less(Mathf.Abs(SolidBounds(table).min.y - 20f), .04f, "Heavy furniture must finish settling on the floor");
        PlacePlayerBehind(players[0], table);
        Vector3 settled = table.position;
        Keys("W"); yield return Wait(1.25f); Keys();
        float heavyDistance = HorizontalDistance(table.position, settled);
        TestContext.WriteLine(table.name + " mass=" + table.mass + " kg displacement after settling=" + heavyDistance + " m");
        Assert.Less(heavyDistance, .025f, "A released heavy table must not become freely pushable");
    }

    [UnityTest]
    public IEnumerator PerObjectFixedAndPushablePoliciesOverrideWeight()
    {
        EditorSceneManager.OpenScene(Scene);
        yield return new EnterPlayMode();
        yield return Wait(.6f);
        MakeFloor();
        var player = GameObject.Find("Player2");
        var chair = PushableChairs().First();
        var body = chair.GetComponent<Rigidbody>();
        float mass = body.mass;
        var metadata = C(chair.gameObject, "TA.AdaptiveAnimation.AdaptiveSceneProp");
        bool team = (bool)P(metadata, "RequiresTwoPlayers");
        PlaceProp(body, 100f);
        Configure(chair, "Fixed", 100f);
        Assert.IsFalse((bool)P(chair, "CanBePushed"));
        PlacePlayerBehind(player, body);
        Vector3 fixedStart = body.position;
        Keys("UpArrow"); yield return Wait(1.5f); Keys();
        Assert.Less(HorizontalDistance(body.position, fixedStart), .015f, "Fixed must resist even when the object's weight is below the limit");
        yield return Wait(.25f);

        Configure(chair, "Pushable", 1f);
        Assert.Greater(mass, 1f);
        Assert.IsTrue((bool)P(chair, "CanBePushed"));
        PlacePlayerBehind(player, body);
        Vector3 pushStart = body.position;
        Keys("UpArrow"); yield return Wait(2f); Keys();
        float distance = HorizontalDistance(body.position, pushStart);
        TestContext.WriteLine("Fixed/Pushable override " + body.name + " mass=" + mass + " kg pushed=" + distance + " m");
        Assert.Greater(distance, .25f, "Pushable must permit movement even when weight exceeds the configured automatic limit");
        Assert.AreEqual(mass, body.mass);
        Assert.AreEqual(team, (bool)P(metadata, "RequiresTwoPlayers"), "Push policy must not change carry requirements");
        Assert.IsNull(P(C(player, "HPlayer.InteractionController"), "HeldObject"));
    }

    [UnityTearDown]
    public IEnumerator Cleanup()
    {
        typeof(CooperativeHoseTests).GetMethod("ResetKeyboard", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, null);
        if (Application.isPlaying) yield return new ExitPlayMode();
        EditorSceneManager.OpenScene(Scene);
    }
}
