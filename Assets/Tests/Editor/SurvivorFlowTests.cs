using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

public class SurvivorFlowTests
{
    protected virtual string Scene => "Assets/Scenes/Gameloop_IJUN.unity";
    private const BindingFlags InstanceFields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly Vector3 TestFloor = new Vector3(100f, 20f, 100f);
    private static NavMeshData testNavigation;
    private static NavMeshDataInstance testNavigationInstance;

    private static Type RuntimeType(string name)
    {
        return AppDomain.CurrentDomain.GetAssemblies().Select(assembly => assembly.GetType(name))
            .First(type => type != null);
    }

    private static FieldInfo Field(Component component, string name)
    {
        return component.GetType().GetField(name, InstanceFields);
    }

    private static object Call(Component component, string name, params object[] args)
    {
        return component.GetType().GetMethod(name, InstanceFields).Invoke(component, args);
    }

    private static object Property(Component component, string name)
    {
        return component.GetType().GetProperty(name).GetValue(component);
    }

    private static string State(Component victim) => Field(victim, "currentState").GetValue(victim).ToString();
    private static bool IsSafe(Component victim) => (bool)Field(victim, "isSafe").GetValue(victim);

    private static IEnumerator WaitFor(Func<bool> ready, float timeout, string message)
    {
        float deadline = Time.realtimeSinceStartup + timeout;
        while (!ready() && Time.realtimeSinceStartup < deadline) yield return null;
        Assert.IsTrue(ready(), message);
    }

    private static IEnumerator Wait(float duration)
    {
        float until = Time.time + duration;
        while (Time.time < until) yield return null;
    }

    private static void Position(Component subject, Vector3 point, Quaternion rotation)
    {
        var body = subject.GetComponent<Rigidbody>();
        subject.transform.SetPositionAndRotation(point, rotation);
        body.position = point;
        body.rotation = rotation;
        if (!body.isKinematic)
        {
            body.velocity = Vector3.zero;
            body.angularVelocity = Vector3.zero;
        }
        Physics.SyncTransforms();
    }

    private static bool HasPose(Animator animator, string state)
    {
        return !animator.IsInTransition(0) && animator.GetCurrentAnimatorStateInfo(0).IsName("Base Layer." + state);
    }

    private static void DisableAmbientFire()
    {
        foreach (Behaviour spawner in Object.FindObjectsOfType(RuntimeType("FireSpawner"))) spawner.enabled = false;
        foreach (Behaviour ambientFire in Object.FindObjectsOfType(RuntimeType("Fire")))
        {
            ambientFire.enabled = false;
            UnityEditor.PrefabUtility.RecordPrefabInstancePropertyModifications(ambientFire);
        }
    }

    private static Component CreateFire(Vector3 position, Vector3 size, float ignitionRate)
    {
        var fireObject = new GameObject("Survivor exposure test fire");
        fireObject.transform.position = position;
        var heat = fireObject.AddComponent<BoxCollider>();
        heat.isTrigger = true;
        heat.size = size;
        var fire = fireObject.AddComponent(RuntimeType("Fire"));
        Field(fire, "ignitionRate").SetValue(fire, ignitionRate);
        Physics.SyncTransforms();
        return fire;
    }

    private static IEnumerator PickUp(Component actor, Component victim, Component liftable)
    {
        Vector3 point = victim.transform.position - Vector3.right * .8f;
        var capsule = actor.GetComponent<CapsuleCollider>();
        point.y = TestFloor.y + actor.transform.position.y - capsule.bounds.min.y + .03f;
        Position(actor, point, Quaternion.LookRotation(Vector3.right));
        Call(actor, "BeginPickup", liftable);
        Assert.IsTrue((bool)Property(actor, "IsPickingUp"), "The player must enter its normal pickup animation");
        yield return WaitFor(() => ReferenceEquals(liftable, Property(actor, "HeldObject")) &&
                                   !(bool)Property(actor, "IsPickingUp"), 6f,
            "The existing pickup animation event must attach the survivor");
    }

    private static IEnumerator VerifyObstacleDetour(Component victim, NavMeshAgent agent)
    {
        Vector3 start = victim.transform.position;
        start.y = TestFloor.y;
        Vector3 center = start - Vector3.right * .9f;
        Vector3 beyond = start - Vector3.right * 2f;
        Assert.IsFalse(NavMesh.Raycast(start, beyond, out _, NavMesh.AllAreas),
            "The route must start clear before furniture is moved into it");

        var blocker = GameObject.CreatePrimitive(PrimitiveType.Cube);
        blocker.name = "Moved furniture navigation test";
        blocker.transform.localScale = new Vector3(.34f, 1.5f, 1.1f);
        blocker.transform.position = center + Vector3.up * .75f;
        var obstacle = blocker.AddComponent<NavMeshObstacle>();
        obstacle.shape = NavMeshObstacleShape.Box;
        obstacle.size = Vector3.one;
        obstacle.carveOnlyStationary = false;
        obstacle.carving = true;
        Physics.SyncTransforms();

        yield return WaitFor(() => NavMesh.Raycast(start, beyond, out _, NavMesh.AllAreas),
            3f, "Moved furniture must carve its occupied space into the active NavMesh");
        yield return WaitFor(() =>
        {
            Vector3 point = victim.transform.position;
            return agent.isOnNavMesh && point.x < center.x - .18f &&
                   Mathf.Abs(point.z - center.z) > .55f;
        }, 7f, "The fleeing NPC must take another route around the solid furniture and keep moving");
        Object.Destroy(blocker);
    }

    [UnityTest]
    public IEnumerator SquirrelWalksFleesCollapsesAndRecoversAfterSafeDelivery()
    {
        EditorSceneManager.OpenScene(Scene);
        var victimType = RuntimeType("VictimAI");
        var victimObject = GameObject.Find("Victim");
        Assert.IsNotNull(victimObject, "The gameplay scene must contain its original survivor before entering Play Mode");
        var victim = victimObject.GetComponent(victimType);
        Assert.IsNotNull(victim);
        Assert.IsTrue(((Behaviour)victim).enabled);
        var configuredAnimator = (Animator)Field(victim, "animator").GetValue(victim);
        Assert.IsNotNull(configuredAnimator, "The saved survivor must have the Tupai Animator assigned");
        CollectionAssert.AreEquivalent(new[]
        {
            "Idle Waspada", "Diam ke Jalan Santai", "Lari Ketakutan", "Sesak lalu Pingsan", "Sadar Kembali"
        }, configuredAnimator.runtimeAnimatorController.animationClips.Select(clip => clip.name));

        // Isolate the authored components from randomized fires and level furniture.
        foreach (var other in Object.FindObjectsOfType(victimType).Cast<Component>())
        {
            if (other == victim) continue;
            other.gameObject.SetActive(false);
            UnityEditor.PrefabUtility.RecordPrefabInstancePropertyModifications(other.gameObject);
        }
        DisableAmbientFire();
        victim.transform.position = TestFloor + Vector3.up;
        Field(victim, "radiusX").SetValue(victim, 9f);
        Field(victim, "radiusZ").SetValue(victim, 9f);
        Field(victim, "idleDuration").SetValue(victim, 4f);
        Field(victim, "walkDuration").SetValue(victim, 1.2f);
        Field(victim, "maxHealth").SetValue(victim, 40f);
        UnityEditor.PrefabUtility.RecordPrefabInstancePropertyModifications(victim);
        UnityEditor.PrefabUtility.RecordPrefabInstancePropertyModifications(victim.transform);
        var zone = (Component)Object.FindObjectOfType(RuntimeType("SafeZoneTrigger"));
        Assert.IsNotNull(zone, "Rescue must use the safe zone already in the scene");
        zone.transform.position = TestFloor + Vector3.forward * 20f + Vector3.up * .168f;
        var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
        floor.name = "Survivor flow test floor";
        floor.transform.position = TestFloor + Vector3.forward * 8f - Vector3.up * .25f;
        floor.transform.localScale = new Vector3(62f, .5f, 62f);
        yield return new EnterPlayMode();
        CreateTestNavigation();
        yield return ExerciseSurvivorFlow();
    }

    private static void CreateTestNavigation()
    {
        var floor = GameObject.Find("Survivor flow test floor");
        Assert.IsNotNull(floor);
        var settings = NavMesh.GetSettingsByID(0);
        settings.agentRadius = .36f;
        settings.agentHeight = 1.08f;
        settings.agentClimb = .23f;
        var sources = new System.Collections.Generic.List<NavMeshBuildSource>
        {
            new NavMeshBuildSource
            {
                shape = NavMeshBuildSourceShape.Box,
                transform = Matrix4x4.Translate(floor.transform.position),
                size = floor.transform.localScale
            }
        };
        testNavigation = NavMeshBuilder.BuildNavMeshData(settings, sources,
            new Bounds(floor.transform.position, new Vector3(62f, 4f, 62f)), Vector3.zero,
            Quaternion.identity);
        Assert.IsNotNull(testNavigation, "The isolated floor must bake into a NavMesh");
        testNavigationInstance = NavMesh.AddNavMeshData(testNavigation);
        Assert.IsTrue(testNavigationInstance.valid);
        Assert.IsTrue(NavMesh.SamplePosition(TestFloor, out _, .1f, NavMesh.AllAreas));
    }

    // Build the closures after Unity reloads the domain on Play Mode entry.
    private static IEnumerator ExerciseSurvivorFlow()
    {
        var victim = GameObject.Find("Victim").GetComponent(RuntimeType("VictimAI"));
        var zone = (Component)Object.FindObjectOfType(RuntimeType("SafeZoneTrigger"));
        var animator = (Animator)Field(victim, "animator").GetValue(victim);
        var agent = victim.GetComponent<NavMeshAgent>();
        Assert.IsNotNull(agent, "The saved Tupai prefab must include its navigation agent");
        var liftable = victim.GetComponent(RuntimeType("HInteractions.Liftable"));
        var actor = GameObject.Find("Player1").GetComponent(RuntimeType("HPlayer.InteractionController"));
        var manager = (Component)Object.FindObjectOfType(RuntimeType("GameManager"));
        // Exercise the rescue objective independently of any round fire spread.
        Field(manager, "requireAllFiresExtinguishedToWin").SetValue(manager, false);
        yield return WaitFor(() => ((IList)Field(manager, "activeVictims").GetValue(manager)).Contains(victim),
            3f, "The round objective must discover the saved survivor");
        Assert.AreEqual("Playing", Property(manager, "CurrentState").ToString());
        yield return WaitFor(() => agent.isActiveAndEnabled && agent.isOnNavMesh, 3f,
            "The survivor must bind to the walkable surface");
        yield return WaitFor(() => State(victim) == "Calm" && HasPose(animator, "Idle"), 3f,
            "The survivor must idle without fire nearby");
        Field(victim, "idleDuration").SetValue(victim, .65f);
        Field(victim, "calmUntil").SetValue(victim, Time.time + .15f);
        Vector3 idle = victim.transform.position;
        yield return WaitFor(() => State(victim) == "Walking" && HasPose(animator, "Walk") &&
                                   Vector3.ProjectOnPlane(victim.transform.position - idle, Vector3.up).magnitude > .15f, 4f,
            "The survivor must use its walk clip and move when the area is clear");

        float panicRadius = (float)Field(victim, "panicRadius").GetValue(victim);
        var fire = CreateFire(victim.transform.position + Vector3.right * (panicRadius * .52f), Vector3.one * .35f, 40f);
        var heat = fire.GetComponent<BoxCollider>();
        Vector3 beforePanic = victim.transform.position;
        yield return WaitFor(() => State(victim) == "Panic" && HasPose(animator, "Panic") &&
                                   victim.transform.position.x < beforePanic.x - .25f, 3f,
            "An active nearby fire must trigger the panic clip and flight away from it");
        Assert.That((float)Field(victim, "currentHealth").GetValue(victim), Is.EqualTo(40f).Within(.001f),
            "Fire outside the heat range should scare the survivor without causing damage");
        yield return VerifyObstacleDetour(victim, agent);

        // Widen the fire trigger so the fleeing survivor receives continuous exposure.
        heat.size = new Vector3(32f, 5f, 32f);
        Physics.SyncTransforms();
        yield return Wait(.2f);
        Assert.AreNotEqual("Downed", State(victim), "A short exposure must not drop the survivor immediately");
        Assert.Less((float)Field(victim, "currentHealth").GetValue(victim), 40f);
        yield return WaitFor(() => State(victim) == "Downed" && HasPose(animator, "Collapse") &&
                                   animator.GetCurrentAnimatorStateInfo(0).normalizedTime >= 1f, 7f,
            "Sustained fire contact must play the complete collapse animation");
        Assert.IsFalse(agent.enabled, "The agent must suspend while the survivor is down");
        Assert.IsTrue((bool)Call(fire, "TryExtinguish", 2f));
        Assert.IsFalse(IsSafe(victim));

        yield return PickUp(actor, victim, liftable);
        Assert.AreEqual("Downed", State(victim), "Carrying must keep the collapsed pose");
        Assert.IsFalse(agent.enabled, "Navigation must not pull the carried survivor off the player");
        Call(actor, "ReleaseHeldObject");
        yield return Wait(.35f);
        Assert.AreEqual("Downed", State(victim), "Release outside the safe zone must not revive the survivor");
        Assert.IsFalse(IsSafe(victim));

        yield return PickUp(actor, victim, liftable);
        Vector3 route = zone.transform.position - Vector3.right * .8f - actor.transform.position;
        route.y = 0f;
        Position(actor, actor.transform.position + route, actor.transform.rotation);
        Position(victim, zone.transform.position + Vector3.up * .7f, victim.transform.rotation);
        yield return Wait(.12f);
        Assert.IsFalse(IsSafe(victim), "A held survivor has not yet been delivered");
        Assert.AreEqual("Downed", State(victim));
        Call(actor, "BeginPlaceDown");
        Assert.IsTrue((bool)Property(actor, "IsPlacingDown"), "The safe zone floor must support normal placement");
        yield return WaitFor(() => Property(actor, "HeldObject") == null && State(victim) == "Recovering" &&
                                   IsSafe(victim) && HasPose(animator, "Recover"),
            6f, "Placing the survivor in the real safe zone must start its recovery animation");
        yield return WaitFor(() => State(victim) == "Rescued" && HasPose(animator, "Idle"), 6f,
            "Recovery must finish and leave the saved survivor upright and idle");
        Assert.IsFalse(agent.enabled, "The rescued survivor must stay in the safe zone");
        Assert.IsFalse(((Behaviour)liftable).enabled, "A rescued survivor must no longer be offered for pickup");
        yield return WaitFor(() => Property(manager, "CurrentState").ToString() == "Victory", 3f,
            "Completing the rescue objective must finish a rescue-only round");
        var objectives = ((IList)Field(manager, "activeVictims").GetValue(manager)).Cast<Component>().ToArray();
        var counter = (Component)Field(manager, "victimText").GetValue(manager);
        Assert.AreEqual(objectives.Length, objectives.Count(IsSafe));
        Assert.AreEqual($"{objectives.Length} / {objectives.Length}", Property(counter, "text"));
    }

    [UnityTest]
    public IEnumerator BothPlayersBlendIntoSurvivorCarryAndKeepTheirGripOnTurns()
    {
        EditorSceneManager.OpenScene(Scene);
        DisableAmbientFire();
        yield return new EnterPlayMode();
        yield return ExerciseSurvivorCarry();
    }

    private static IEnumerator ExerciseSurvivorCarry()
    {
        var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
        floor.name = "Survivor carry test floor";
        floor.transform.position = TestFloor - Vector3.up * .25f;
        floor.transform.localScale = new Vector3(48f, .5f, 48f);
        var victimType = RuntimeType("VictimAI");
        var interactionType = RuntimeType("HPlayer.InteractionController");
        var liftableType = RuntimeType("HInteractions.Liftable");
        var gripType = RuntimeType("TA.AdaptiveAnimation.HeldObjectGripController");
        var survivors = Object.FindObjectsOfType(victimType).Cast<Component>()
            .Where(subject => subject.GetComponent(RuntimeType("TA.AdaptiveAnimation.SurvivorGripProvider")))
            .Take(2).ToArray();
        Assert.AreEqual(2, survivors.Length, "Both players need a single-player Tupai");
        var players = new[] { GameObject.Find("Player1"), GameObject.Find("Player2") }
            .Select(subject => subject.GetComponent(interactionType)).ToArray();
        var items = survivors.Select(subject => subject.GetComponent(liftableType)).ToArray();
        var grips = players.Select(player => player.GetComponentInChildren(gripType)).ToArray();
        var playerAnimators = players.Select(player => (Animator)Field(player, "animator").GetValue(player)).ToArray();
        var defaultClips = playerAnimators.Select(animator => animator.runtimeAnimatorController.animationClips.Distinct().ToArray()).ToArray();
        var uprightSupport = new Vector3[survivors.Length];
        for (int i = 0; i < survivors.Length; i++)
        {
            var start = TestFloor + Vector3.right * (8f * i);
            var survivor = survivors[i];
            var player = players[i];
            Position(survivor, start + Vector3.up * .54f, Quaternion.identity);
            var capsule = player.GetComponent<CapsuleCollider>();
            float playerFloorOffset = player.transform.position.y - capsule.bounds.min.y;
            Position(player, start + Vector3.up * (playerFloorOffset + .01f) - Vector3.forward * .8f,
                Quaternion.identity);
            uprightSupport[i] = LeftSupportPoint(survivor);
            Call(survivor, "ApplyFireDamage", float.MaxValue);
        }

        yield return Wait(.8f);
        var fallingSupport = survivors.Select(LeftSupportPoint).ToArray();
        yield return WaitFor(() => survivors.All(subject =>
        {
            var animator = (Animator)Field(subject, "animator").GetValue(subject);
            return State(subject) == "Downed" && HasPose(animator, "Collapse") &&
                   animator.GetCurrentAnimatorStateInfo(0).normalizedTime >= 1f;
        }), 10f, "Both survivors must be in their final collapse pose before pickup");
        for (int i = 0; i < survivors.Length; i++)
        {
            Assert.Greater(Vector3.Distance(fallingSupport[i], uprightSupport[i]), .005f);
            Assert.Greater(Vector3.Distance(fallingSupport[i], LeftSupportPoint(survivors[i])), .05f,
                "A survivor who is still falling must use an intermediate support point");
        }

        var resting = survivors.Select(subject => subject.transform.position).ToArray();
        for (int i = 0; i < players.Length; i++) Call(players[i], "BeginPickup", items[i]);
        yield return WaitFor(() => Enumerable.Range(0, players.Length).All(i =>
            PlayingSurvivorClip(playerAnimators[i], 0, i == 0 ? "Rubah" : "Kucing", "Pickup")), 2f,
            "Both players must play their own imported survivor pickup, through the normal Pickup state");
        yield return WaitFor(() => Enumerable.Range(0, players.Length).All(i =>
            ReferenceEquals(Property(players[i], "HeldObject"), items[i])), 6f,
            "Both authored pickup animation events must attach their survivor");
        var initialTravel = survivors.Select((subject, i) => Vector3.Distance(resting[i], subject.transform.position)).ToArray();
        // The imported pickup lifts for 2.333 s after its contact event.
        yield return Wait(.6f);
        var blendedTravel = survivors.Select((subject, i) => Vector3.Distance(resting[i], subject.transform.position)).ToArray();

        yield return WaitFor(() => players.All(player => !(bool)Property(player, "IsPickingUp")), 4f,
            "Both pickup animations must finish without interrupting carry");
        yield return Wait(.3f);
        for (int i = 0; i < survivors.Length; i++)
            CaptureShoulderPose(players[i], survivors[i], grips[i], playerAnimators[i], i);
        for (int i = 0; i < survivors.Length; i++)
        {
            var survivor = survivors[i];
            float totalTravel = Vector3.Distance(resting[i], survivor.transform.position);
            Assert.Greater(totalTravel, .18f, survivor.name + " must lift off the floor");
            Assert.Less(initialTravel[i], totalTravel * .6f, survivor.name + " must not snap at the grab event");
            Assert.That(blendedTravel[i], Is.InRange(initialTravel[i] + .015f, totalTravel - .015f),
                survivor.name + " must advance through an intermediate carry pose");
            Assert.AreEqual("Downed", State(survivor));
            AssertSurvivorGrip(grips[i]);
            AssertShoulderSupport(players[i], survivor);
            Assert.IsTrue(PlayingSurvivorClip(playerAnimators[i], playerAnimators[i].GetLayerIndex("Carry Layer"),
                i == 0 ? "Rubah" : "Kucing", "Hold"), "Each appearance must use its own imported Hold clip");
        }

        var startPositions = players.Select(player => player.transform.position).ToArray();
        var holdPhases = playerAnimators.Select(animator => animator.GetCurrentAnimatorStateInfo(animator.GetLayerIndex("Carry Layer")).normalizedTime).ToArray();
        try
        {
            SurvivorCarryKeys("W", "UpArrow");
            yield return Wait(.45f);
            var headings = players.Select(player => player.transform.forward).ToArray();
            SurvivorCarryKeys("D", "RightArrow");
            yield return Wait(.55f);
            for (int i = 0; i < players.Length; i++)
            {
                Assert.Greater(Vector3.Distance(startPositions[i], players[i].transform.position), .15f);
                Assert.Greater(Vector3.Angle(headings[i], players[i].transform.forward), 40f);
                Assert.AreSame(items[i], Property(players[i], "HeldObject"));
                AssertSurvivorGrip(grips[i]);
                AssertShoulderSupport(players[i], survivors[i]);
                Assert.Greater(playerAnimators[i].GetCurrentAnimatorStateInfo(playerAnimators[i].GetLayerIndex("Carry Layer")).normalizedTime,
                    holdPhases[i] + .05f, "The new Hold must advance during movement instead of freezing at its first frame");
            }
        }
        finally
        {
            typeof(CooperativeHoseTests).GetMethod("ResetKeyboard", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, null);
        }
        yield return Wait(.2f);
        foreach (var player in players) Call(player, "BeginPlaceDown");
        yield return WaitFor(() => players.All(player => Property(player, "HeldObject") == null &&
            !(bool)Property(player, "IsPickingUp")), 7f, "Both players must place their Tupai using the normal guarded release");
        yield return Wait(.2f);
        for (int i = 0; i < players.Length; i++)
        {
            Assert.Greater(Vector3.Dot(survivors[i].transform.up, Vector3.up), .99f,
                "Placed Tupai must restore its upright gameplay root instead of retaining the shoulder pitch");
            CollectionAssert.AreEquivalent(defaultClips[i], playerAnimators[i].runtimeAnimatorController.animationClips.Distinct().ToArray(),
                "Survivor animation overrides must be removed before ordinary furniture pickup");
        }
    }

    private static bool PlayingSurvivorClip(Animator animator, int layer, string species, string phase)
    {
        if (layer < 0) return false;
        return animator.GetCurrentAnimatorClipInfo(layer).Concat(animator.GetNextAnimatorClipInfo(layer)).Any(info =>
            info.clip && info.clip.name.Contains(species) && info.clip.name.Contains("CarrySurvivor") && info.clip.name.Contains(phase));
    }

    private static void CaptureShoulderPose(Component actor, Component survivor, Component grip, Animator animator, int index)
    {
        var slot = actor.GetComponent(RuntimeType("TA.AdaptiveAnimation.CharacterModelSlot"));
        var visuals = (GameObject)Field(slot, "generatedVisuals").GetValue(slot);
        var playerBones = visuals.GetComponentsInChildren<Transform>();
        var npcBones = survivor.GetComponentsInChildren<Transform>();
        var shoulder = playerBones.First(bone => bone.name == "upper_arm.R");
        Vector3 torso = (npcBones.First(bone => bone.name == "spine").position +
            npcBones.First(bone => bone.name == "spine.003").position) * .5f;
        string landmarks = string.Join("; ", new[] { "upper_arm.R", "spine.006", "hand.L", "hand.R" }.Select(name =>
        {
            Vector3 world = playerBones.First(bone => bone.name == name).position;
            return name + " world=" + world.ToString("F3") + " actorLocal=" + actor.transform.InverseTransformPoint(world).ToString("F3");
        }));
        TestContext.WriteLine(actor.name + " root=" + actor.transform.position.ToString("F3") +
            " holdClips=" + string.Join(", ", animator.GetCurrentAnimatorClipInfo(animator.GetLayerIndex("Carry Layer")).Select(info => info.clip.name)) +
            " grip=" + Field(grip, "status").GetValue(grip) + " weight=" + Field(grip, "currentWeight").GetValue(grip) +
            " Tupai torso=" + torso.ToString("F3") + " actorLocal=" + actor.transform.InverseTransformPoint(torso).ToString("F3") + "; " + landmarks);
        var provider = survivor.GetComponent(RuntimeType("TA.AdaptiveAnimation.SurvivorGripProvider"));
        var vectorRef = typeof(Vector3).MakeByRefType();
        object[] supportPoints = { Vector3.zero, Vector3.zero };
        bool hasSupport = (bool)provider.GetType().GetMethod("TryGetGripPoints", new[] { vectorRef, vectorRef })
            .Invoke(provider, supportPoints);
        TestContext.WriteLine(actor.name + " Tupai root actorLocal=" + actor.transform.InverseTransformPoint(survivor.transform.position).ToString("F3") +
            " support valid=" + hasSupport + " pointA actorLocal=" + actor.transform.InverseTransformPoint((Vector3)supportPoints[0]).ToString("F3") +
            " pointB actorLocal=" + actor.transform.InverseTransformPoint((Vector3)supportPoints[1]).ToString("F3"));
        foreach (string side in new[] { "left", "right" })
        {
            var constraint = Field(grip, side + "ArmIK").GetValue(grip);
            Type type = constraint.GetType();
            FieldInfo dataField = null;
            while (type != null && dataField == null)
            {
                dataField = type.GetField("m_Data", InstanceFields);
                type = type.BaseType;
            }
            object data = dataField.GetValue(constraint);
            var root = (Transform)data.GetType().GetProperty("root").GetValue(data);
            var gripTarget = (Transform)data.GetType().GetProperty("target").GetValue(data);
            TestContext.WriteLine(actor.name + " " + side + " gameplay arm root actorLocal=" + actor.transform.InverseTransformPoint(root.position).ToString("F3") +
                " target actorLocal=" + actor.transform.InverseTransformPoint(gripTarget.position).ToString("F3") +
                " distance=" + Vector3.Distance(root.position, gripTarget.position).ToString("F3") +
                " max=" + Field(grip, side + "MaximumReach").GetValue(grip));
        }

        var cameraObject = new GameObject("Shoulder carry verification camera");
        var target = new RenderTexture(640, 640, 24);
        var image = new Texture2D(640, 640, TextureFormat.RGB24, false);
        var previousTarget = RenderTexture.active;
        try
        {
            var camera = cameraObject.AddComponent<Camera>();
            camera.enabled = false;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(.18f, .2f, .23f);
            camera.orthographic = true;
            camera.orthographicSize = 1.25f;
            camera.nearClipPlane = .05f;
            camera.farClipPlane = 20f;
            Vector3 focus = (shoulder.position + torso) * .5f - Vector3.up * .15f;
            camera.transform.position = focus + (actor.transform.forward + actor.transform.right).normalized * 3f + Vector3.up * .7f;
            camera.transform.LookAt(focus);
            camera.targetTexture = target;
            camera.Render();
            RenderTexture.active = target;
            image.ReadPixels(new Rect(0, 0, 640, 640), 0, 0);
            image.Apply();
            string output = System.IO.Path.GetFullPath(System.IO.Path.Combine(Application.dataPath, "../Temp/shoulder-player-" + index + ".png"));
            System.IO.File.WriteAllBytes(output, image.EncodeToPNG());
            TestContext.WriteLine("Shoulder pose capture: " + output);
            camera.transform.position = focus + (-actor.transform.forward + actor.transform.right).normalized * 3f + Vector3.up * .7f;
            camera.transform.LookAt(focus);
            camera.Render();
            RenderTexture.active = target;
            image.ReadPixels(new Rect(0, 0, 640, 640), 0, 0);
            image.Apply();
            System.IO.File.WriteAllBytes(output.Replace(".png", "-back.png"), image.EncodeToPNG());
        }
        finally
        {
            RenderTexture.active = previousTarget;
            target.Release();
            Object.DestroyImmediate(cameraObject);
            Object.DestroyImmediate(image);
            Object.DestroyImmediate(target);
        }
    }

    private static void AssertShoulderSupport(Component actor, Component survivor)
    {
        var slot = actor.GetComponent(RuntimeType("TA.AdaptiveAnimation.CharacterModelSlot"));
        var visuals = (GameObject)Field(slot, "generatedVisuals").GetValue(slot);
        var shoulder = visuals.GetComponentsInChildren<Transform>().First(bone => bone.name == "upper_arm.R");
        var bones = survivor.GetComponentsInChildren<Transform>();
        var pelvis = bones.First(bone => bone.name == "spine");
        var chest = bones.First(bone => bone.name == "spine.003");
        Vector3 torso = (pelvis.position + chest.position) * .5f;
        Assert.Greater(torso.y, shoulder.position.y - .12f, actor.name + " must support Tupai at shoulder height");
        Assert.Less(Vector3.ProjectOnPlane(torso - shoulder.position, Vector3.up).magnitude, .65f,
            actor.name + " must keep the survivor's torso supported near its shoulder while walking and turning");
    }

    private static Vector3 LeftSupportPoint(Component victim)
    {
        var provider = victim.GetComponent(RuntimeType("TA.AdaptiveAnimation.SurvivorGripProvider"));
        var vectorRef = typeof(Vector3).MakeByRefType();
        object[] outputs = { Vector3.zero, Vector3.zero };
        Assert.IsTrue((bool)provider.GetType().GetMethod("TryGetGripPoints", new[] { vectorRef, vectorRef })
            .Invoke(provider, outputs));
        return victim.transform.InverseTransformPoint((Vector3)outputs[0]);
    }

    [UnityTest]
    public IEnumerator BadakRequiresTwoPlayersAndIsSupportedAboveBothHelmets()
    {
        EditorSceneManager.OpenScene(Scene);
        DisableAmbientFire();
        yield return new EnterPlayMode();
        yield return ExerciseOverheadCarry();
    }

    private static IEnumerator ExerciseOverheadCarry()
    {
        var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
        floor.transform.position = TestFloor - Vector3.up * .25f;
        floor.transform.localScale = new Vector3(40f, .5f, 40f);
        var victim = GameObject.Find("Badak - Survivor").GetComponent(RuntimeType("VictimAI"));
        var team = victim.GetComponent(RuntimeType("TA.AdaptiveAnimation.CooperativeCarryObject"));
        Assert.IsNotNull(team);
        Assert.AreEqual(1, victim.GetComponents(RuntimeType("HInteractions.Liftable")).Length);
        Position(victim, TestFloor + Vector3.up * .54f, Quaternion.identity);
        Call(victim, "ApplyFireDamage", float.MaxValue);
        var npcAnimator = (Animator)Field(victim, "animator").GetValue(victim);
        yield return WaitFor(() => HasPose(npcAnimator, "Collapse") && npcAnimator.speed == 0f, 10f, "Badak must finish falling");
        var actors = new[] { "Player1", "Player2" }.Select(name =>
            GameObject.Find(name).GetComponent(RuntimeType("HPlayer.InteractionController"))).ToArray();
        float groundY = team.transform.position.y;
        for (int i = 0; i < actors.Length; i++)
        {
            var actor = actors[i];
            float y = TestFloor.y + actor.transform.position.y - actor.GetComponent<CapsuleCollider>().bounds.min.y + .01f;
            var facing = i == 0 ? Vector3.back : Vector3.forward;
            var point = (Vector3)Property(victim, "PickupCenter") - facing * .85f;
            point.y = y;
            Position(actor, point, Quaternion.LookRotation(facing));
            yield return Wait(.15f);
            Call(actor, "BeginInteraction");
            Call(actor, "EndInteraction");
            yield return WaitFor(() => ReferenceEquals(Property(actor, "HeldObject"), team) && !(bool)Property(actor, "IsPickingUp"),
                6f, actor.name + " must pick up Badak through the regular interaction");
            if (i == 0) Assert.That(team.transform.position.y, Is.LessThan(groundY + .18f), "One holder must wait on the ground");
        }
        float lastRiseHeight = groundY;
        float previousRiseHeight = groundY;
        int riseSamples = 0;
        float liftDeadline = Time.realtimeSinceStartup + 10f;
        while (Property(team, "State").ToString() != "Carrying" && Time.realtimeSinceStartup < liftDeadline)
        {
            yield return null;
            float height = team.transform.position.y;
            Assert.GreaterOrEqual(height, previousRiseHeight - .025f, "The lift must progress upward without a vertical rebound");
            previousRiseHeight = height;
            if (height < lastRiseHeight + .1f || Property(team, "State").ToString() == "Carrying") continue;
            AssertTeamSupport(actors, team);
            lastRiseHeight = height;
            riseSamples++;
        }
        Assert.AreEqual("Carrying", Property(team, "State").ToString(), "Two rescuers must raise Badak");
        Assert.GreaterOrEqual(riseSamples, 3, "Badak must rise through intermediate supported poses");
        yield return Wait(.5f);
        GameloopCarryMotionTests.VerifySharedControls(team);
        yield return Wait(.25f);
        foreach (var actor in actors)
        {
            var actorAnimator = (Animator)Field(actor, "animator").GetValue(actor);
            Assert.IsFalse(actorAnimator.GetCurrentAnimatorClipInfo(actorAnimator.GetLayerIndex("Carry Layer"))
                .Any(info => info.clip && info.clip.name.Contains("CarrySurvivor")),
                "Two-player Badak support must retain its existing overhead pose rather than the Tupai shoulder clip");
            AssertSurvivorGrip(actor.GetComponentInChildren(RuntimeType("TA.AdaptiveAnimation.HeldObjectGripController")));
            var slot = actor.GetComponent(RuntimeType("TA.AdaptiveAnimation.CharacterModelSlot"));
            var visuals = (GameObject)Field(slot, "generatedVisuals").GetValue(slot);
            var helmet = visuals.GetComponentsInChildren<SkinnedMeshRenderer>().Single(s =>
                s.name == (string)Field(slot, "headgearMeshName").GetValue(slot));
            var mesh = new Mesh();
            helmet.BakeMesh(mesh, true);
            float helmetTop = mesh.vertices.Max(v => helmet.transform.TransformPoint(v).y);
            Object.Destroy(mesh);
            foreach (string side in new[] { "L", "R" })
                Assert.Greater(visuals.GetComponentsInChildren<Transform>().First(t => t.name == "hand." + side).position.y,
                    helmetTop, actor.name + " hands must support the survivor above its helmet");
        }
        var start = team.transform.position;
        try
        {
            SurvivorCarryKeys("W", "UpArrow");
            yield return Wait(.7f);
            Assert.Greater(Vector3.ProjectOnPlane(team.transform.position - start, Vector3.up).magnitude, .12f);
            CheckOverheadElbows(actors);
            typeof(CooperativeHoseTests).GetMethod("ResetKeyboard", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, null);
            yield return Wait(.1f);
            var heading = team.transform.forward;
            var steeringActor = (Component)Field(team, "frontHolder").GetValue(team);
            var anchorActor = (Component)Field(team, "backHolder").GetValue(team);
            Vector3 anchorBefore = anchorActor.transform.position;
            SurvivorCarryKeys();
            for (int sample = 0; sample < 5; sample++)
            {
                Vector3 span = steeringActor.transform.position - anchorActor.transform.position;
                Vector3 tangent = Vector3.Cross(Vector3.up, Vector3.ProjectOnPlane(span, Vector3.up).normalized);
                var input = new Vector2(tangent.x, tangent.z);
                var previousMode = Physics.simulationMode;
                Physics.simulationMode = SimulationMode.Script;
                try
                {
                    for (int step = 0; step < 18; step++)
                    {
                        Call(team, "MoveTogether", input, Vector2.zero);
                        Physics.Simulate(Time.fixedDeltaTime);
                    }
                }
                finally { Physics.simulationMode = previousMode; }
                SurvivorCarryKeys();
                yield return Wait(.18f);
                Assert.Less(Vector3.ProjectOnPlane(anchorActor.transform.position - anchorBefore, Vector3.up).magnitude,
                    .03f, "The second rescuer must stay planted while the first steers");
                CheckOverheadElbows(actors);
            }
            Assert.Greater(Vector3.Angle(heading, team.transform.forward), 20f);
        }
        finally { SurvivorCarryKeys(); }
        // Releasing with the normal action requests a coordinated descent first.
        float lastLowerHeight = team.transform.position.y;
        var lastSupportedCenter = (Vector3)Property(victim, "PickupCenter");
        Call(actors[0], "BeginInteraction");
        Call(actors[0], "EndInteraction");
        Assert.AreSame(team, Property(actors[0], "HeldObject"), "Releasing in the air must begin lowering without letting go");
        Assert.AreSame(team, Property(actors[1], "HeldObject"));
        Assert.That(team.transform.position.y, Is.EqualTo(lastLowerHeight).Within(.025f), "A release request must not snap Badak downward");
        Call(actors[1], "BeginInteraction");
        Call(actors[1], "EndInteraction");
        float previousLowerHeight = lastLowerHeight;
        int lowerSamples = 0;
        float descentDeadline = Time.realtimeSinceStartup + 10f;
        while (Property(actors[0], "HeldObject") != null && Time.realtimeSinceStartup < descentDeadline)
        {
            yield return null;
            Assert.AreSame(team, Property(actors[1], "HeldObject"), "The partner must support Badak during lowering");
            float height = team.transform.position.y;
            Assert.LessOrEqual(height, previousLowerHeight + .025f, "The descent must progress toward the floor without bouncing");
            previousLowerHeight = height;
            if (height > lastLowerHeight - .1f || Property(actors[0], "HeldObject") == null) continue;
            AssertTeamSupport(actors, team);
            lastLowerHeight = height;
            lastSupportedCenter = (Vector3)Property(victim, "PickupCenter");
            lowerSamples++;
        }
        Assert.IsNull(Property(actors[0], "HeldObject"), "The requesting holder must release after landing");
        Assert.AreSame(team, Property(actors[1], "HeldObject"));
        Assert.GreaterOrEqual(lowerSamples, 3, "Both rescuers must support intermediate lowering poses");
        Assert.That(victim.GetComponent<CapsuleCollider>().bounds.min.y,
            Is.EqualTo(floor.GetComponent<Collider>().bounds.max.y).Within(.04f), "Badak must reach the floor before either holder lets go");
        yield return Wait(.2f);
        var settledCenter = (Vector3)Property(victim, "PickupCenter");
        Assert.Less(Vector3.ProjectOnPlane(settledCenter - lastSupportedCenter, Vector3.up).magnitude, .12f,
            "Badak's visible body should stay where the two rescuers set it down");
        var zone = (Component)Object.FindObjectOfType(RuntimeType("SafeZoneTrigger"));
        zone.transform.position = team.transform.position - Vector3.up * .35f;
        Physics.SyncTransforms();
        yield return Wait(.15f);
        Call(actors[1], "BeginPlaceDown");
        yield return WaitFor(() => Property(actors[1], "HeldObject") == null && IsSafe(victim), 7f, "The final rescuer must deliver Badak");
    }

    private static void AssertTeamSupport(Component[] actors, Component team)
    {
        var provider = team.GetComponent(RuntimeType("TA.AdaptiveAnimation.OverheadSurvivorGrip"));
        var vectorRef = typeof(Vector3).MakeByRefType();
        var getPoints = provider.GetType().GetMethod("TryGetGripPoints",
            new[] { actors[0].GetType(), vectorRef, vectorRef });
        foreach (var actor in actors)
        {
            Assert.AreSame(team, Property(actor, "HeldObject"), actor.name + " must keep its support during the transition");
            var grip = actor.GetComponentInChildren(RuntimeType("TA.AdaptiveAnimation.HeldObjectGripController"));
            Assert.Greater((float)Field(grip, "currentWeight").GetValue(grip), .95f, actor.name + " upper-body IK must stay engaged");
            object[] args = { actor, Vector3.zero, Vector3.zero };
            Assert.IsTrue((bool)getPoints.Invoke(provider, args), actor.name + " must retain live support points on Badak");
            bool swapped = (bool)Field(grip, "swapHands").GetValue(grip);
            var slot = actor.GetComponent(RuntimeType("TA.AdaptiveAnimation.CharacterModelSlot"));
            var visuals = (GameObject)Field(slot, "generatedVisuals").GetValue(slot);
            var bones = visuals.GetComponentsInChildren<Transform>();
            // The coroutine can see the latest physics step before the next visual IK update.
            for (int hand = 0; hand < 2; hand++)
            {
                string wristName = hand == 0 ? "hand.L" : "hand.R";
                var wrist = bones.First(t => t.name == wristName);
                var support = (Vector3)args[swapped ? 2 - hand : 1 + hand];
                Assert.Less(Vector3.Distance(wrist.position, support), .09f,
                    actor.name + " wrist must follow Badak during the transition");
            }
        }
    }

    private static void CheckOverheadElbows(Component[] actors)
    {
        foreach (var actor in actors)
        {
            CooperativeHoseTests.CheckMovingContacts(actor.gameObject);
            var slot = actor.GetComponent(RuntimeType("TA.AdaptiveAnimation.CharacterModelSlot"));
            var visuals = (GameObject)Field(slot, "generatedVisuals").GetValue(slot);
            var bones = visuals.GetComponentsInChildren<Transform>();
            foreach (var side in new[] { "L", "R" })
            {
                var shoulder = bones.First(t => t.name == "upper_arm." + side);
                var elbow = bones.First(t => t.name == "forearm." + side);
                var wrist = bones.First(t => t.name == "hand." + side);
                float bend = Vector3.Angle(elbow.position - shoulder.position, wrist.position - elbow.position);
                Assert.That(bend, Is.InRange(12f, 75f), actor.name + " visible elbow " + side);
            }
        }
    }

    private static void AssertSurvivorGrip(Component grip)
    {
        Assert.IsNotNull(grip);
        float leftDistance = (float)Field(grip, "leftDistance").GetValue(grip);
        float rightDistance = (float)Field(grip, "rightDistance").GetValue(grip);
        float leftReach = (float)Field(grip, "leftMaximumReach").GetValue(grip);
        float rightReach = (float)Field(grip, "rightMaximumReach").GetValue(grip);
        Assert.Greater((float)Field(grip, "currentWeight").GetValue(grip), .8f,
            $"{grip.transform.root.name} carry grip: {Field(grip, "status").GetValue(grip)} " +
            $"(left {leftDistance:F3}/{leftReach:F3}, right {rightDistance:F3}/{rightReach:F3})");
        CooperativeHoseTests.CheckMovingContacts(grip.transform.root.gameObject);
    }

    private static void SurvivorCarryKeys(params string[] keys)
    {
        typeof(CooperativeHoseTests).GetMethod("KeyboardState", BindingFlags.Static | BindingFlags.NonPublic)
            .Invoke(null, new object[] { keys });
    }

    [UnityTest]
    public IEnumerator ConsciousMovingTupaiCanBeShoulderCarriedAndSetDownByEitherPlayer()
    {
        EditorSceneManager.OpenScene(Scene);
        DisableAmbientFire();
        yield return new EnterPlayMode();
        var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
        floor.name = "Survivor flow test floor";
        floor.transform.position = TestFloor - Vector3.up * .25f;
        floor.transform.localScale = new Vector3(30f, .5f, 30f);
        CreateTestNavigation();
        var victim = GameObject.Find("Victim").GetComponent(RuntimeType("VictimAI"));
        victim.GetComponent<NavMeshAgent>().enabled = false;
        Position(victim, TestFloor + Vector3.up * .54f, Quaternion.identity);
        Field(victim, "home").SetValue(victim, victim.transform.position);
        Field(victim, "idleDuration").SetValue(victim, .25f);
        Field(victim, "walkDuration").SetValue(victim, 4f);
        var fire = CreateFire(TestFloor + Vector3.right * 2.8f, Vector3.one * .3f, 10f);
        try
        {
            yield return ExerciseConsciousPickup(victim, "Player1", "Panic", "F", "W", "D");
            Assert.IsTrue((bool)Call(fire, "TryExtinguish", 2f));
            yield return ExerciseConsciousPickup(victim, "Player2", "Walking", "RightCtrl", "UpArrow", "RightArrow");
        }
        finally
        {
            typeof(CooperativeHoseTests).GetMethod("ResetKeyboard", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, null);
        }
    }

    private static IEnumerator ExerciseConsciousPickup(Component victim, string playerName, string movingState,
        string grab, string forward, string turn)
    {
        var actor = GameObject.Find(playerName).GetComponent(RuntimeType("HPlayer.InteractionController"));
        var item = victim.GetComponent(RuntimeType("HInteractions.Liftable"));
        var agent = victim.GetComponent<NavMeshAgent>();
        var body = victim.GetComponent<Rigidbody>();
        yield return WaitFor(() => State(victim) == movingState && agent.isActiveAndEnabled &&
                                   Vector3.ProjectOnPlane(body.velocity, Vector3.up).magnitude > .25f,
            6f, playerName + " must approach a conscious survivor already moving");

        // Beside a moving survivor, press the player's actual grab binding.
        Vector3 stance = victim.transform.position + Vector3.right * .83f;
        stance.y = TestFloor.y + actor.transform.position.y - actor.GetComponent<CapsuleCollider>().bounds.min.y + .01f;
        Position(actor, stance, Quaternion.identity);
        var bones = victim.GetComponentsInChildren<Transform>();
        var pelvis = bones.First(t => t.name == "spine");
        var head = bones.First(t => t.name == "spine.006");
        var slot = actor.GetComponent(RuntimeType("TA.AdaptiveAnimation.CharacterModelSlot"));
        var visuals = (GameObject)Field(slot, "generatedVisuals").GetValue(slot);
        var arms = visuals.GetComponentsInChildren<Transform>();
        var leftWrist = arms.First(t => t.name == "hand.L");
        var rightWrist = arms.First(t => t.name == "hand.R");
        SurvivorCarryKeys(grab);
        yield return WaitFor(() => ReferenceEquals(Property(actor, "PendingPickupObject"), item), 1f,
            playerName + " must select the moving Tupai from the side on the first press");
        SurvivorCarryKeys();
        float deadline = Time.realtimeSinceStartup + 6f;
        while ((bool)Property(actor, "IsPickingUp") && Time.realtimeSinceStartup < deadline)
        {
            Vector3 torso = (head.position + pelvis.position) * .5f;
            Assert.Less(Vector3.Distance(torso, (leftWrist.position + rightWrist.position) * .5f), 1.6f,
                playerName + " pickup must not send the animated body flying away");
            yield return null;
        }
        Assert.AreSame(item, Property(actor, "HeldObject"), playerName + " must attach Tupai on the animation event");
        Assert.IsFalse(agent.enabled);
        Assert.AreNotEqual("Downed", State(victim));
        var origin = actor.transform.position;
        SurvivorCarryKeys(forward);
        yield return Wait(.45f);
        var heading = actor.transform.forward;
        SurvivorCarryKeys(turn);
        for (int sample = 0; sample < 5; sample++)
        {
            yield return Wait(.12f);
            // The shoulder clip drapes the torso diagonally instead of the old horizontal cradle.
            Assert.AreNotEqual("Downed", State(victim), playerName + " must preserve conscious survivor state");
            AssertShoulderSupport(actor, victim);
            AssertSurvivorGrip(actor.GetComponentInChildren(RuntimeType("TA.AdaptiveAnimation.HeldObjectGripController")));
        }
        Assert.Greater(Vector3.Distance(actor.transform.position, origin), .15f);
        Assert.Greater(Vector3.Angle(heading, actor.transform.forward), 40f);
        SurvivorCarryKeys(grab);
        yield return WaitFor(() => (bool)Property(actor, "IsPlacingDown"), 1f, playerName + " must begin placing Tupai");
        SurvivorCarryKeys();
        yield return WaitFor(() => Property(actor, "HeldObject") == null && agent.isActiveAndEnabled &&
                (head.position - pelvis.position).normalized.y > .6f, 5f,
            "A conscious Tupai must stand up again on the floor and resume navigation");
        Position(actor, TestFloor - Vector3.forward * 8f + Vector3.up, Quaternion.identity);
    }

    [UnityTest]
    public IEnumerator DownedTupaiStopsTurningAndWinsPickupOverNearbyProps()
    {
        EditorSceneManager.OpenScene(Scene);
        DisableAmbientFire();
        yield return new EnterPlayMode();
        yield return ExerciseDownedTupaiPickup();
    }

    private static IEnumerator ExerciseDownedTupaiPickup()
    {
        var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
        floor.transform.position = TestFloor - Vector3.up * .25f;
        floor.transform.localScale = new Vector3(15f, .5f, 15f);
        var victim = GameObject.Find("Victim").GetComponent(RuntimeType("VictimAI"));
        var actor = GameObject.Find("Player1").GetComponent(RuntimeType("HPlayer.InteractionController"));
        var body = victim.GetComponent<Rigidbody>();
        var liftableType = RuntimeType("HInteractions.Liftable");
        var tupai = victim.GetComponent(liftableType);
        var animator = (Animator)Field(victim, "animator").GetValue(victim);
        Position(victim, TestFloor + Vector3.up * .54f, Quaternion.identity);
        body.angularVelocity = Vector3.up * 7f;
        var headingAtCollapse = body.rotation;
        Call(victim, "ApplyFireDamage", float.MaxValue);
        yield return WaitFor(() => HasPose(animator, "Collapse") && animator.speed == 0f, 8f,
            "Tupai must finish collapsing");
        Assert.AreEqual("Downed", State(victim));
        Assert.Less(Quaternion.Angle(headingAtCollapse, body.rotation), 2f,
            "Angular momentum must not turn Tupai during collapse");

        var stance = (Vector3)Property(victim, "PickupCenter") - Vector3.right * 1.15f;
        stance.y = TestFloor.y + actor.transform.position.y - actor.GetComponent<CapsuleCollider>().bounds.min.y + .01f;
        Position(actor, stance, Quaternion.LookRotation(Vector3.right));
        var hand = (Transform)Field(actor, "handTransform").GetValue(actor);
        var prop = GameObject.CreatePrimitive(PrimitiveType.Cube);
        prop.transform.localScale = Vector3.one * .14f;
        prop.transform.position = hand.position + actor.transform.right * .12f;
        var propBody = prop.AddComponent<Rigidbody>();
        propBody.isKinematic = true;
        var nearbyLiftable = prop.AddComponent(liftableType);
        Physics.SyncTransforms();

        // Check the prop actually reaches the normal interaction trigger.
        var victimBehaviour = (Behaviour)victim;
        victimBehaviour.enabled = false;
        yield return WaitFor(() => ReferenceEquals(Property(actor, "SelectedObject"), nearbyLiftable), 2f,
            "The nearer prop must be selectable from this stance");
        victimBehaviour.enabled = true;
        var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
        wall.transform.position = stance + Vector3.right * .87f + Vector3.up;
        wall.transform.localScale = new Vector3(.08f, 2.5f, 3f);
        Physics.SyncTransforms();
        yield return Wait(.1f);
        Assert.AreSame(nearbyLiftable, Property(actor, "SelectedObject"),
            "The extra rescue reach must not select Tupai through a wall");
        wall.SetActive(false);
        Object.Destroy(wall);
        Physics.SyncTransforms();
        Call(actor, "BeginInteraction");
        Call(actor, "EndInteraction");
        Assert.AreSame(tupai, Property(actor, "PendingPickupObject"),
            "A reachable downed survivor must take priority over the nearer prop");
        yield return WaitFor(() => ReferenceEquals(Property(actor, "HeldObject"), tupai) &&
                                   !(bool)Property(actor, "IsPickingUp"), 6f,
            "The normal pickup animation must attach Tupai");
        Call(actor, "ReleaseHeldObject");
        yield return Wait(.25f);
        var headingOnRelease = body.rotation;
        body.AddTorque(Vector3.up * 4f, ForceMode.VelocityChange);
        yield return Wait(.35f);
        Assert.AreEqual("Downed", State(victim));
        Assert.Less(Quaternion.Angle(headingOnRelease, body.rotation), 2f,
            "A released downed Tupai must stay facing the same way after a collision impulse");

        victim.gameObject.SetActive(false);
        var standing = Object.FindObjectsOfType(RuntimeType("VictimAI")).Cast<Component>()
            .First(other => other != victim && other.GetComponent(RuntimeType("TA.AdaptiveAnimation.SurvivorGripProvider")));
        Position(standing, new Vector3(stance.x + .95f, TestFloor.y + .54f, stance.z), Quaternion.identity);
        prop.transform.position = hand.position + actor.transform.right * .22f;
        Physics.SyncTransforms();
        yield return WaitFor(() => ReferenceEquals(Property(actor, "SelectedObject"), standing.GetComponent(liftableType)), 2f,
            "A standing Tupai within the normal rescue area must also win over nearby props");
    }

    [UnityTest]
    public IEnumerator BothPlayersCanLiftCollapsedTupaiInTheirGameplayRooms()
    {
        EditorSceneManager.OpenScene(Scene);
        DisableAmbientFire();
        yield return new EnterPlayMode();
        yield return ExerciseRoomPickups();
    }

    private static IEnumerator ExerciseRoomPickups()
    {
        var names = new[] { "Tupai - Area Kantor", "Tupai - Lorong Masuk", "Victim" };
        var victims = names.Select(name => GameObject.Find(name).GetComponent(RuntimeType("VictimAI"))).ToArray();
        foreach (var victim in victims) Call(victim, "ApplyFireDamage", float.MaxValue);
        // Keep the hall survivor alive. The other two finish their exposure where they fell.
        foreach (var victim in new[] { victims[0], victims[2] })
            CreateFire(victim.transform.position, Vector3.one, 20f);
        yield return WaitFor(() => State(victims[0]) == "Dead" && State(victims[2]) == "Dead", 14f,
            "The office and lower-room survivors must reach fatal heat before pickup");
        Assert.AreEqual("Downed", State(victims[1]));
        try
        {
            for (int i = 0; i < victims.Length; i++)
            {
                var victim = victims[i];
                var actor = GameObject.Find(i == 2 ? "Player2" : "Player1")
                    .GetComponent(RuntimeType("HPlayer.InteractionController"));
                string key = i == 2 ? "RightCtrl" : "F";
                var item = victim.GetComponent(RuntimeType("HInteractions.Liftable"));
                Vector3 center = (Vector3)Property(victim, "PickupCenter");
                var playerShape = actor.GetComponent<CapsuleCollider>();
                float playerFloorOffset = actor.transform.position.y - playerShape.bounds.min.y;
                float floor = victim.GetComponent<CapsuleCollider>().bounds.min.y;
                // Approach from an available patch of floor. A player cannot stand inside a desk or chair.
                var sides = new[] { -victim.transform.right, victim.transform.right,
                    victim.transform.forward, -victim.transform.forward };
                var stance = sides.Select(side => new Vector3(center.x, floor + playerFloorOffset + .01f, center.z)
                    + side * .80f).First(point =>
                    {
                        var shapeCenter = point + playerShape.bounds.center - actor.transform.position;
                        var radius = playerShape.bounds.extents.x;
                        var axis = Vector3.up * Mathf.Max(0f, playerShape.bounds.extents.y - radius);
                        return Physics.OverlapCapsule(shapeCenter - axis, shapeCenter + axis, radius,
                            ~0, QueryTriggerInteraction.Ignore).All(collider => collider.attachedRigidbody == playerShape.attachedRigidbody);
                    });
                Position(actor, stance, Quaternion.LookRotation(Vector3.ProjectOnPlane(center - stance, Vector3.up)));
                SurvivorCarryKeys(key);
                yield return WaitFor(() => ReferenceEquals(Property(actor, "PendingPickupObject"), item), 1.5f,
                    actor.name + " must select " + victim.name + " on the first press in its furnished room");
                SurvivorCarryKeys();
                yield return WaitFor(() => ReferenceEquals(Property(actor, "HeldObject"), item) &&
                    !(bool)Property(actor, "IsPickingUp"), 6f, "Pickup contact must attach " + victim.name);
                yield return Wait(.35f);
                AssertSurvivorGrip(actor.GetComponentInChildren(RuntimeType("TA.AdaptiveAnimation.HeldObjectGripController")));
                if (i == 2)
                {
                    var zone = (Component)Object.FindObjectOfType(RuntimeType("SafeZoneTrigger"));
                    Vector3 destination = zone.transform.position - Vector3.forward * .65f;
                    destination.y += playerFloorOffset + .03f;
                    Position(actor, destination, Quaternion.identity);
                    yield return Wait(.3f);
                    SurvivorCarryKeys(key);
                    yield return WaitFor(() => (bool)Property(actor, "IsPlacingDown"), 1.5f, "Begin safe-zone placement");
                    SurvivorCarryKeys();
                    yield return WaitFor(() => Property(actor, "HeldObject") == null, 5f, "Finish safe-zone placement");
                    yield return Wait(.45f);
                    Assert.IsTrue(zone.GetComponent<Collider>().bounds.Intersects(victim.GetComponent<Collider>().bounds));
                }
                else Call(actor, "ReleaseHeldObject");
                Assert.AreEqual(i == 1 ? "Downed" : "Dead", State(victim), victim.name);
                Assert.IsFalse(IsSafe(victim), victim.name + " must not earn rescue credit");
            }
        }
        finally
        {
            typeof(CooperativeHoseTests).GetMethod("ResetKeyboard", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, null);
        }
    }

    [UnityTest]
    public IEnumerator BothPlayersCanLiftBadakAfterItFallsBesideAThinWall()
    {
        EditorSceneManager.OpenScene(Scene);
        DisableAmbientFire();
        yield return new EnterPlayMode();
        yield return ExerciseBadakWallPickup();
    }

    private static IEnumerator ExerciseBadakWallPickup()
    {
        var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
        floor.transform.SetPositionAndRotation(TestFloor - Vector3.up * .25f, Quaternion.identity);
        floor.transform.localScale = new Vector3(20f, .5f, 20f);
        var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
        wall.name = "Badak pickup partition";
        wall.transform.position = TestFloor + Vector3.up * 2f - Vector3.forward * .06f;
        wall.transform.localScale = new Vector3(12f, 4f, .12f);
        var victim = GameObject.Find("Badak - Survivor").GetComponent(RuntimeType("VictimAI"));
        var team = victim.GetComponent(RuntimeType("TA.AdaptiveAnimation.CooperativeCarryObject"));
        var animator = victim.GetComponentInChildren<Animator>();
        var models = animator.GetComponentsInChildren<SkinnedMeshRenderer>().Where(model => model.enabled).ToArray();
        Assert.IsNotEmpty(models);
        victim.GetComponent<NavMeshAgent>().enabled = false;
        Position(victim, TestFloor + Vector3.up * .54f + Vector3.forward * 1.05f, Quaternion.identity);
        Physics.SyncTransforms();
        float wallFace = wall.GetComponent<Collider>().bounds.max.z;
        var actors = new[] { "Player1", "Player2" }.Select(name => GameObject.Find(name)
            .GetComponent(RuntimeType("HPlayer.InteractionController"))).ToArray();
        var baked = new Mesh();
        var vertices = new System.Collections.Generic.List<Vector3>();

        void CheckMesh(string phase)
        {
            foreach (var model in models)
            {
                model.BakeMesh(baked, true);
                baked.GetVertices(vertices);
                var world = model.transform.localToWorldMatrix;
                float nearest = float.PositiveInfinity;
                foreach (var vertex in vertices)
                    nearest = Mathf.Min(nearest, world.MultiplyPoint3x4(vertex).z);
                Assert.GreaterOrEqual(nearest, wallFace - .015f,
                    $"{model.name} crossed the room face of the wall during {phase} by {wallFace - nearest:F3} m");
            }
        }

        IEnumerator UntilSupported(Func<bool> condition, float timeout, string phase)
        {
            float deadline = Time.realtimeSinceStartup + timeout;
            while (!condition() && Time.realtimeSinceStartup < deadline)
            {
                CheckMesh(phase);
                yield return null;
            }
            Assert.IsTrue(condition(), phase);
            CheckMesh(phase);
        }

        void PlacePlayer(Component actor, Vector3 location, Vector3 heading)
        {
            var capsule = actor.GetComponent<CapsuleCollider>();
            location.y = TestFloor.y + (actor.transform.position.y - capsule.bounds.min.y) + .025f;
            Position(actor, location, Quaternion.LookRotation(heading));
        }

        try
        {
            Call(victim, "ApplyFireDamage", float.MaxValue);
            yield return UntilSupported(() => HasPose(animator, "Collapse") && animator.speed == 0f, 12f, "collapse");
            var center = (Vector3)Property(victim, "PickupCenter");
            PlacePlayer(actors[0], new Vector3(center.x, 0f, wallFace - .55f), Vector3.forward);
            SurvivorCarryKeys("F");
            yield return Wait(.25f);
            SurvivorCarryKeys();
            Assert.IsFalse((bool)Property(actors[0], "IsPickingUp"), "The opposite room cannot reach through the partition");
            yield return Wait(.1f);

            // Both players can approach from the open side without aiming at opposite grip markers.
            for (int i = 0; i < actors.Length; i++)
            {
                var actor = actors[i];
                center = (Vector3)Property(victim, "PickupCenter");
                var approach = center + Vector3.right * (i == 0 ? -.83f : .83f);
                approach.z = Mathf.Max(approach.z + .2f, wallFace + .60f);
                PlacePlayer(actor, approach, Vector3.forward);
                SurvivorCarryKeys(i == 0 ? "F" : "RightCtrl");
                yield return UntilSupported(() => ReferenceEquals(Property(actor, "PendingPickupObject"), team), 2f,
                    actor.name + " must select Badak on the first press");
                SurvivorCarryKeys();
                yield return UntilSupported(() => ReferenceEquals(Property(actor, "HeldObject"), team), 7f,
                    actor.name + " must attach from the room side");
            }
            yield return UntilSupported(() => Property(team, "State").ToString() == "Carrying", 12f, "paired lift");
            yield return Wait(.3f);
            AssertTeamSupport(actors, team);
            SurvivorCarryKeys("S", "DownArrow", "L");
            float moveEnd = Time.time + 1f;
            yield return UntilSupported(() => Time.time >= moveEnd, 6f, "move and turn toward partition");
            SurvivorCarryKeys();
            yield return Wait(.1f);
            SurvivorCarryKeys("F");
            yield return UntilSupported(() => Property(actors[0], "HeldObject") == null, 10f, "lower beside partition");
            SurvivorCarryKeys();
            Assert.AreSame(team, Property(actors[1], "HeldObject"));
        }
        finally
        {
            SurvivorCarryKeys();
            Object.Destroy(baked);
        }
    }

    [UnityTest]
    public IEnumerator BothPlayersCanLiftFallenBadakInItsGameplayRoom()
    {
        EditorSceneManager.OpenScene(Scene);
        DisableAmbientFire();
        yield return new EnterPlayMode();
        yield return ExerciseFallenBadakInRoom();
    }

    private static IEnumerator ExerciseFallenBadakInRoom()
    {
        var victim = GameObject.Find("Badak - Survivor").GetComponent(RuntimeType("VictimAI"));
        var team = victim.GetComponent(RuntimeType("TA.AdaptiveAnimation.CooperativeCarryObject"));
        var actors = new[] { "Player1", "Player2" }.Select(name =>
            GameObject.Find(name).GetComponent(RuntimeType("HPlayer.InteractionController"))).ToArray();
        var body = victim.GetComponent<Rigidbody>();
        body.angularVelocity = Vector3.up * 7f;
        Call(victim, "ApplyFireDamage", float.MaxValue);
        // The fall can choose a direction along the wall. It must stay there
        // despite the pre-existing angular momentum and subsequent pickup.
        Quaternion facing = body.rotation;
        CreateFire(body.position, Vector3.one, 20f);
        yield return WaitFor(() => State(victim) == "Dead", 14f, "Fire must reach the fallen Badak at its authored location");
        Assert.Less(Quaternion.Angle(facing, body.rotation), 2f, "Badak must not spin during collapse");
        float groundY = body.position.y;
        try
        {
            for (int i = 0; i < actors.Length; i++)
            {
                var actor = actors[i];
                Vector3 center = (Vector3)Property(victim, "PickupCenter");
                var shape = actor.GetComponent<CapsuleCollider>();
                float floor = victim.GetComponent<CapsuleCollider>().bounds.min.y;
                var preferred = victim.transform.forward * (i == 0 ? 1f : -1f);
                var approach = new[] { 0f, 35f, -35f, 75f, -75f, 110f, -110f, 180f }.Select(angle =>
                {
                    var point = center + Quaternion.Euler(0f, angle, 0f) * preferred * .85f;
                    point.y = floor + actor.transform.position.y - shape.bounds.min.y + .025f;
                    return point;
                }).Where(point =>
                {
                    float radius = shape.bounds.extents.x;
                    var middle = point + shape.bounds.center - actor.transform.position;
                    var axis = Vector3.up * Mathf.Max(0f, shape.bounds.extents.y - radius);
                    return Physics.OverlapCapsule(middle - axis, middle + axis, radius, ~0, QueryTriggerInteraction.Ignore)
                        .All(collider => collider.attachedRigidbody == shape.attachedRigidbody);
                }).ToArray();
                Assert.IsNotEmpty(approach, actor.name + " needs a clear approach beside the visible body");
                Position(actor, approach[0], Quaternion.LookRotation(Vector3.ProjectOnPlane(center - approach[0], Vector3.up)));
                SurvivorCarryKeys(i == 0 ? "F" : "RightCtrl");
                yield return WaitFor(() => ReferenceEquals(Property(actor, "PendingPickupObject"), team), 2f,
                    actor.name + " must select Badak in its furnished room");
                SurvivorCarryKeys();
                yield return WaitFor(() => ReferenceEquals(Property(actor, "HeldObject"), team), 6f, actor.name + " must grab Badak");
                if (i == 0)
                {
                    yield return Wait(.5f);
                    Assert.Less(Quaternion.Angle(facing, body.rotation), 2f, "The grounded body must wait without turning");
                    Assert.That(body.position.y, Is.EqualTo(groundY).Within(.06f));
                }
            }
            yield return WaitFor(() => Property(team, "State").ToString() == "Carrying", 9f,
                "The two rescuers must finish the overhead lift beside the room furniture");
            yield return Wait(.35f);
            AssertTeamSupport(actors, team);
            var bones = victim.GetComponentInChildren<Animator>().GetComponentsInChildren<Transform>();
            var head = bones.First(bone => bone.name == "spine.006").position;
            var pelvis = bones.First(bone => bone.name == "spine").position;
            var eyes = (bones.First(bone => bone.name == "EyeClose.L").position +
                bones.First(bone => bone.name == "EyeClose.R").position) * .5f;
            Assert.Less(Mathf.Abs((head - pelvis).normalized.y), .5f, "Badak must be carried horizontally");
            Assert.Greater(eyes.y, head.y, "Badak's face should point upwards");

            var zone = (Component)Object.FindObjectOfType(RuntimeType("SafeZoneTrigger"));
            zone.transform.position = body.position + Vector3.up * (groundY - body.position.y - .35f);
            Physics.SyncTransforms();
            SurvivorCarryKeys("F");
            yield return WaitFor(() => Property(actors[0], "HeldObject") == null, 8f, "Player 1 must lower Badak");
            SurvivorCarryKeys();
            yield return Wait(.15f);
            SurvivorCarryKeys("RightCtrl");
            yield return WaitFor(() => Property(actors[1], "HeldObject") == null, 7f, "Player 2 must release Badak");
            yield return Wait(.4f);
            Assert.IsTrue(zone.GetComponent<Collider>().bounds.Intersects(victim.GetComponent<CapsuleCollider>().bounds));
            Assert.AreEqual("Dead", State(victim));
            Assert.IsFalse(IsSafe(victim), "Transporting the body must not award rescue credit");
        }
        finally { SurvivorCarryKeys(); }
    }

    [UnityTest]
    public IEnumerator BadakManualControlsKeepSupportAcrossTheAuthoredDoorway()
    {
        EditorSceneManager.OpenScene(Scene);
        DisableAmbientFire();
        yield return new EnterPlayMode();
        yield return ExerciseBadakRoomExit();
    }

    private static IEnumerator ExerciseBadakRoomExit()
    {
        var victim = GameObject.Find("Badak - Survivor").GetComponent(RuntimeType("VictimAI"));
        var team = victim.GetComponent(RuntimeType("TA.AdaptiveAnimation.CooperativeCarryObject"));
        var door = GameObject.Find("PF_InteractiveDoor (2)").GetComponent(RuntimeType("HGame.Objects.DoorInteractable"));
        var actors = new[] { "Player1", "Player2" }.Select(name =>
            GameObject.Find(name).GetComponent(RuntimeType("HPlayer.InteractionController"))).ToArray();
        var roomFurniture = Physics.OverlapBox(new Vector3(14.6f, .65f, -15.8f), new Vector3(2.4f, .65f, 2.2f),
                Quaternion.identity, ~0, QueryTriggerInteraction.Ignore)
            .Where(shape => shape.name.Contains("Chair") || shape.name.Contains("Table"))
            .Select(shape => shape.attachedRigidbody ? shape.attachedRigidbody.transform : shape.transform)
            .Distinct().ToArray();
        Assert.IsTrue(roomFurniture.Any(prop => prop.name.Contains("Chair")), "Use the room's authored chairs");
        Assert.IsTrue(roomFurniture.Any(prop => prop.name.Contains("Table")), "Use the room's authored tables");
        var furniturePositions = roomFurniture.Select(prop => prop.position).ToArray();
        // Start where Badak is authored and leave all of the actual room obstacles in play.
        Call(victim, "ApplyFireDamage", float.MaxValue);
        var animator = victim.GetComponentInChildren<Animator>();
        yield return WaitFor(() => HasPose(animator, "Collapse") && animator.speed == 0f, 10f, "Badak must finish falling");

        float roomFloor = victim.GetComponent<CapsuleCollider>().bounds.min.y;
        for (int i = 0; i < actors.Length; i++)
        {
            var actor = actors[i];
            var pickCenter = (Vector3)Property(victim, "PickupCenter");
            var shape = actor.GetComponent<CapsuleCollider>();
            var preferred = victim.transform.forward * (i == 0 ? 1f : -1f);
            float playerY = roomFloor + actor.transform.position.y - shape.bounds.min.y + .025f;
            float radius = shape.bounds.extents.x;
            var axis = Vector3.up * Mathf.Max(0f, shape.bounds.extents.y - radius);
            var approaches = new[] { 0f, 35f, -35f, 75f, -75f, 110f, -110f, 180f }.Select(angle =>
            {
                var point = pickCenter + Quaternion.Euler(0f, angle, 0f) * preferred * .85f;
                point.y = playerY;
                return point;
            }).Where(point =>
            {
                var middle = point + shape.bounds.center - actor.transform.position;
                return point.x > 12.4f && Physics.OverlapCapsule(middle - axis, middle + axis, radius,
                    ~0, QueryTriggerInteraction.Ignore).All(other => other.attachedRigidbody == shape.attachedRigidbody);
            }).ToArray();
            Assert.IsNotEmpty(approaches, actor.name + " must have a clear approach inside the furnished room");
            Vector3 facing = Vector3.ProjectOnPlane(pickCenter - approaches[0], Vector3.up);
            Position(actor, approaches[0], Quaternion.LookRotation(facing));
            Call(actor, "BeginInteraction");
            Call(actor, "EndInteraction");
            yield return WaitFor(() => ReferenceEquals(Property(actor, "HeldObject"), team) &&
                !(bool)Property(actor, "IsPickingUp"), 7f, actor.name + " must grab Badak");
        }
        yield return WaitFor(() => Property(team, "State").ToString() == "Carrying", 9f, "Both players must raise Badak");

        Assert.Greater(team.transform.position.x, 13.4f, "Carry must start inside the room");
        Assert.IsTrue((bool)Call(door, "TryReserve", actors[0], true));
        Assert.IsTrue((bool)Call(door, "PerformReservedAction", actors[0]));
        yield return WaitFor(() => (bool)Property(door, "IsOpen"), 3f, "The room door must open with its real hinge");
        Call(door, "Release", actors[0]);

        // Place the supported group across the threshold to isolate the final
        // manual crossing. The in-room lift above still uses its authored floor.
        // No route or automatic steering is required by the current control scheme.
        var loadBody = team.GetComponent<Rigidbody>();
        var heading = Quaternion.LookRotation(Vector3.left);
        Field(team, "survivorStanceInset").SetValue(team, .29f);
        Position(victim, new Vector3(12.35f, loadBody.position.y, -15.3525f), heading);
        Field(team, "levelRotation").SetValue(team, heading);
        Field(team, "currentYaw").SetValue(team, heading.eulerAngles.y);
        foreach (var actor in actors)
        {
            var role = Call(team, "GetRole", actor);
            var target = (Vector3)Call(team, "GetStance", role, actor.GetComponent<Rigidbody>().position.y);
            Position(actor, target, Quaternion.LookRotation(Vector3.ProjectOnPlane(loadBody.position - target, Vector3.up)));
        }
        var provider = team.GetComponent(RuntimeType("TA.AdaptiveAnimation.OverheadSurvivorGrip"));
        Assert.IsTrue((bool)Call(provider, "IsApproachingDoor", Vector3.left));
        yield return WaitFor(() => (bool)provider.GetType().GetProperty("DoorPoseReady", InstanceFields).GetValue(provider),
            2f, "Badak must narrow its pose before crossing the open leaf");
        yield return Wait(.25f);

        var jambs = Physics.OverlapBox(door.transform.position, new Vector3(.4f, .8f, 1.25f),
                Quaternion.identity, ~0, QueryTriggerInteraction.Ignore)
            .OfType<BoxCollider>().Where(collider => collider.bounds.size.y > 1.25f).ToArray();
        Assert.GreaterOrEqual(jambs.Length, 2, "The doorway needs its authored wall colliders");
        var pieces = animator.GetComponentsInChildren<SkinnedMeshRenderer>().Where(model => model.enabled).ToArray();
        var mesh = new Mesh();
        var vertices = new System.Collections.Generic.List<Vector3>();
        var simulationMode = Physics.simulationMode;
        Physics.simulationMode = SimulationMode.Script;
        try
        {
            // Exercise the same movement entry point as the live player loop.
            // Explicit commands avoid losing paired keyboard input to the Unity Test Runner window.
            var stopped = loadBody.position;
            var stoppedFacing = loadBody.rotation;
            var backHolder = (Component)Field(team, "backHolder").GetValue(team);
            var anchorBefore = backHolder.GetComponent<Rigidbody>().position;
            for (int step = 0; step < 8; step++)
            {
                Call(team, "MoveTogether", Vector2.left, Vector2.right);
                Physics.Simulate(Time.fixedDeltaTime);
            }
            Assert.Less(Vector3.ProjectOnPlane(loadBody.position - stopped, Vector3.up).magnitude, .005f,
                "Conflicting input at the door must stop the group");
            Assert.Less(Quaternion.Angle(stoppedFacing, loadBody.rotation), .1f);
            for (int step = 0; step < 3; step++)
            {
                Call(team, "MoveTogether", Vector2.up, Vector2.zero);
                Physics.Simulate(Time.fixedDeltaTime);
            }
            Assert.Less(Vector3.ProjectOnPlane(backHolder.GetComponent<Rigidbody>().position - anchorBefore, Vector3.up).magnitude,
                .005f, "The player waiting at the doorway remains the anchor");
            // Reverse the small turn through the same controller before translating.
            for (int step = 0; step < 3; step++)
            {
                Call(team, "MoveTogether", Vector2.down, Vector2.zero);
                Physics.Simulate(Time.fixedDeltaTime);
            }
            float deadline = Time.realtimeSinceStartup + 12f;
            while (actors.Any(actor => actor.transform.position.x > 11.5f) && Time.realtimeSinceStartup < deadline)
            {
                if (Mathf.Abs(team.transform.position.x - door.transform.position.x) <= 1.5f)
                    AssertTeamSupport(actors, team);
                for (int step = 0; step < 3; step++)
                {
                    var beforeRotation = loadBody.rotation;
                    Call(team, "MoveTogether", Vector2.left, Vector2.left);
                    Physics.Simulate(Time.fixedDeltaTime);
                    Assert.Less(Quaternion.Angle(beforeRotation, loadBody.rotation), .1f,
                        "Matching movement must preserve the players' manually chosen heading");
                }
                if (Mathf.Abs(team.transform.position.x - door.transform.position.x) <= 1.5f)
                    foreach (var model in pieces)
                    {
                        model.BakeMesh(mesh, true);
                        mesh.GetVertices(vertices);
                        foreach (var jamb in jambs)
                        {
                            var meshToJamb = jamb.transform.worldToLocalMatrix * model.transform.localToWorldMatrix;
                            var half = jamb.size * .5f - Vector3.one * .02f;
                            Assert.IsFalse(vertices.Any(vertex =>
                            {
                                var local = meshToJamb.MultiplyPoint3x4(vertex) - jamb.center;
                                return Mathf.Abs(local.x) < half.x && Mathf.Abs(local.y) < half.y && Mathf.Abs(local.z) < half.z;
                            }), model.name + " must clear " + jamb.name + " while the pair crosses");
                        }
                    }
                yield return null;
            }
            Assert.IsTrue(team.transform.position.x < 11.5f && actors.All(actor => actor.transform.position.x < 11.5f),
                $"Badak and both players must finish crossing from the doorway. Badak at {team.transform.position}, " +
                $"players at {string.Join(", ", actors.Select(actor => actor.transform.position))}.");
            foreach (var actor in actors)
            {
                Assert.AreSame(team, Property(actor, "HeldObject"), actor.name + " must keep carrying Badak");
            }
            AssertTeamSupport(actors, team);
            for (int i = 0; i < roomFurniture.Length; i++)
                Assert.Less(Vector3.ProjectOnPlane(roomFurniture[i].position - furniturePositions[i], Vector3.up).magnitude,
                    .025f, roomFurniture[i].name + " should stay at its original floor position");
        }
        finally
        {
            Physics.simulationMode = simulationMode;
            Object.Destroy(mesh);
        }
    }

    [UnityTest]
    public IEnumerator SustainedContactAndNearbyHeatCanKillBothSurvivorModels()
    {
        EditorSceneManager.OpenScene(Scene);
        DisableAmbientFire();
        yield return new EnterPlayMode();
        yield return ExerciseFatalHeat();
    }

    private static IEnumerator ExerciseFatalHeat()
    {
        var victimType = RuntimeType("VictimAI");
        var tupai = GameObject.Find("Victim").GetComponent(victimType);
        var badak = GameObject.Find("Badak - Survivor").GetComponent(victimType);
        var victims = new[] { tupai, badak };
        for (int i = 0; i < victims.Length; i++)
        {
            // Keep each authored model in its test exposure while using its real collider.
            victims[i].GetComponent<Rigidbody>().isKinematic = true;
            Position(victims[i], TestFloor + Vector3.up + Vector3.right * (8f * i), Quaternion.identity);
        }

        const float fireWidth = .4f;
        const float openGap = .2f;
        var tupaiShape = tupai.GetComponent<CapsuleCollider>();
        var badakShape = badak.GetComponent<CapsuleCollider>();
        var contact = CreateFire(tupaiShape.bounds.center, Vector3.one * fireWidth, 20f);
        var nearCenter = badakShape.bounds.center + Vector3.right * (badakShape.bounds.extents.x + fireWidth * .5f + openGap);
        var nearby = CreateFire(nearCenter, Vector3.one * fireWidth, 20f);
        Assert.IsTrue(tupaiShape.bounds.Intersects(contact.GetComponent<Collider>().bounds));
        Assert.IsFalse(badakShape.bounds.Intersects(nearby.GetComponent<Collider>().bounds),
            "The Badak fixture must test heat beyond the actual fire trigger");

        yield return Wait(.2f);
        foreach (var victim in victims)
        {
            float health = (float)Field(victim, "currentHealth").GetValue(victim);
            Assert.Less(health, (float)Field(victim, "maxHealth").GetValue(victim), victim.name);
            Assert.AreNotEqual("Dead", State(victim), "Heat must leave time to rescue " + victim.name);
        }

        yield return WaitFor(() => victims.All(victim => State(victim) == "Downed"), 8f,
            "Both types of sustained exposure must knock down their survivor before causing death");
        yield return WaitFor(() => victims.All(victim => State(victim) == "Dead"), 14f,
            "Staying in burning or near-fire heat must kill the downed survivor");

        Assert.IsTrue((bool)Call(contact, "TryExtinguish", 2f));
        Assert.IsTrue((bool)Call(nearby, "TryExtinguish", 2f));
        foreach (var victim in victims)
        {
            var animator = (Animator)Field(victim, "animator").GetValue(victim);
            Assert.IsTrue(HasPose(animator, "Collapse"), victim.name);
            Assert.That(animator.GetCurrentAnimatorStateInfo(0).normalizedTime, Is.GreaterThanOrEqualTo(1f), victim.name);
            Assert.IsFalse(victim.GetComponent<NavMeshAgent>().enabled, victim.name);
            Assert.IsTrue(((Behaviour)victim.GetComponent(RuntimeType("HInteractions.Liftable"))).enabled,
                victim.name + " should remain transportable after fatal heat");
            Assert.IsFalse(IsSafe(victim), "The rescue count must exclude " + victim.name);
        }
    }

    [UnityTearDown]
    public IEnumerator Cleanup()
    {
        if (testNavigationInstance.valid) testNavigationInstance.Remove();
        if (testNavigation) Object.DestroyImmediate(testNavigation);
        if (Application.isPlaying) yield return new ExitPlayMode();
        EditorSceneManager.OpenScene(Scene);
    }
}
