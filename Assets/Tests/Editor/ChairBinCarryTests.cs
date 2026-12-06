using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools;

public class ChairBinCarryTests
{
    const BindingFlags Flags = BindingFlags.Static | BindingFlags.NonPublic;
    static object Helper(string method, params object[] args) => typeof(GameloopMigrationTests).GetMethod(method, Flags).Invoke(null, args);
    static Type T(string name) => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name)).First(t => t != null);
    static object P(object o, string name) => o.GetType().GetProperty(name).GetValue(o);
    static object Call(object o, string name, params object[] args) => o.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Invoke(o, args);
    static void Position(GameObject go, Vector3 position, Quaternion rotation) => Helper("Position", go, position, rotation);
    static void Keys(params string[] keys) => typeof(CooperativeHoseTests).GetMethod("KeyboardState", Flags).Invoke(null, new object[] { keys });
    static IEnumerator Wait(float seconds) { for(float until=Time.time+seconds; Time.time<until;) yield return null; }

    [UnityTest]
    public IEnumerator BothPlayersCarryChairAndBinVariantsWithSurfaceContacts()
    {
        EditorSceneManager.OpenScene("Assets/Scenes/Gameloop_Demo.unity");
        yield return new EnterPlayMode();
        Keys(); yield return Wait(.5f);
        var floor=GameObject.CreatePrimitive(PrimitiveType.Cube);
        floor.transform.position=new Vector3(30,-.1f,30);floor.transform.localScale=new Vector3(20,.2f,20);
        var items=UnityEngine.Object.FindObjectsOfType(T("TA.AdaptiveAnimation.AdaptiveSceneProp")).Cast<Component>().Where(c=>c.name.StartsWith("Carry_Props_Chair_")||c.name.StartsWith("Carry_Props_Garbage")).Select(c=>c.gameObject).ToArray();
        Assert.AreEqual(36,items.Length);
        foreach(var obj in items) Assert.AreEqual("ManualSingle",P(obj.GetComponentInChildren(T("TA.AdaptiveAnimation.ScenePropCarrySettings")),"GripKind").ToString());
        var variants=items.GroupBy(o=>o.GetComponentInChildren<MeshFilter>().sharedMesh.name+o.GetComponent<BoxCollider>().size.ToString("F2")).Select(g=>g.First()).ToArray();
        Debug.Log("CHAIR BIN VARIANTS="+variants.Length);
        foreach(var item in variants)
        foreach(string playerName in new[]{"Player1","Player2"})
        {
            string plant=item.name;var player=GameObject.Find(playerName);
            var actor=player.GetComponent(T("HPlayer.InteractionController"));
            var liftable=item.GetComponent(T("HInteractions.Liftable"));
            var settings=item.GetComponentInChildren(T("TA.AdaptiveAnimation.ScenePropCarrySettings"));
            Assert.AreEqual("ManualSingle",P(settings,"GripKind").ToString());
            var shape=item.GetComponent<BoxCollider>();Vector3 size=shape.size;float mass=item.GetComponent<Rigidbody>().mass;
            Position(GameObject.Find(playerName=="Player1"?"Player2":"Player1"),new Vector3(35,.35f,28),Quaternion.identity);
            Position(player,new Vector3(30,.35f,28),Quaternion.identity);
            Position(item,new Vector3(30,size.y*.5f+.01f,28.6f),Quaternion.identity);
            yield return Wait(.2f);
            Call(actor,"BeginPickup",liftable);yield return Wait(2f);
            Assert.AreSame(liftable,P(actor,"HeldObject"));
            CheckContacts(player,item);
            Keys(playerName=="Player1"?"D":"RightArrow");yield return Wait(.45f);
            CheckContacts(player,item);
            Keys(playerName=="Player1"?"S":"DownArrow");yield return Wait(.45f);
            CheckContacts(player,item);Keys();yield return Wait(.3f);
            CooperativeHoseTests.Capture("Temp/ChairBin-"+plant+"-"+playerName+".png",player.transform.position+Vector3.up*.6f);
            Keys(playerName=="Player1"?"F":"RightCtrl");yield return Wait(.12f);Keys();yield return Wait(3f);
            Assert.IsNull(P(actor,"HeldObject"),"Chair/bin must release through the interaction button");
            Assert.IsFalse((bool)P(actor,"IsPickingUp"));
            Assert.AreEqual(size,shape.size);Assert.AreEqual(mass,item.GetComponent<Rigidbody>().mass);
            // Each variant owns this test lane. Previously placed props must
            // not become obstacles for the next variant's placement check.
            if(playerName=="Player2") item.SetActive(false);
        }
    }

    static void CheckContacts(GameObject player,GameObject item)
    {
        // A posed chair can present its backrest at an angle to the carry root.
        // Measure against visible triangles instead of assuming one ray direction.
        typeof(OtherPropCarryTests).GetMethod("CheckContacts", Flags).Invoke(null, new object[] { player, item });
    }

    [UnityTest]
    public IEnumerator BothPlayersCarryPropsWithoutBodyPenetration()
        => VerifyBodyClearance(false);

    [UnityTest]
    public IEnumerator BothPlayersCarryFallenChairsWithoutBodyPenetration()
        => VerifyBodyClearance(true);

    static IEnumerator VerifyBodyClearance(bool fallenChairsOnly)
    {
        EditorSceneManager.OpenScene("Assets/Scenes/Gameloop_Demo.unity");
        yield return new EnterPlayMode();
        Keys(); yield return Wait(.5f);
        var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
        floor.name = "BodyClearanceTestFloor";
        floor.transform.position = new Vector3(30, -.1f, 30);
        floor.transform.localScale = new Vector3(20, .2f, 20);
        var props = UnityEngine.Object.FindObjectsOfType(T("TA.AdaptiveAnimation.AdaptiveSceneProp"))
            .Cast<Component>().Select(c => c.gameObject).ToArray();
        var variants = props.Where(o => o.name.StartsWith("Carry_Props_Chair_") || o.name.StartsWith("Carry_Props_Garbage"))
            .GroupBy(o => o.GetComponentInChildren<MeshFilter>().sharedMesh.name + o.GetComponent<BoxCollider>().size.ToString("F2"))
            .Select(g => g.First()).OrderBy(o => o.name).ToList();
        Assert.AreEqual(8, variants.Count, "Include upright and scene-authored fallen chair/bin variants");
        foreach (string prefix in new[] { "Carry_Props_Lamp", "Carry_Props_Poster", "Carry_Props_Plant_01" })
        {
            var representative = props.FirstOrDefault(o => o.name.StartsWith(prefix));
            Assert.IsNotNull(representative, "Missing representative " + prefix);
            variants.Add(representative);
        }
        if (fallenChairsOnly)
        {
            variants = props.Where(o => o.name.StartsWith("Carry_Props_Chair_") &&
                Vector3.Dot(o.GetComponentInChildren<MeshFilter>().transform.forward, Vector3.up) < .95f).ToList();
            Assert.AreEqual(4, variants.Count, "Cover every authored fallen chair instance");
        }
        foreach (var item in variants)
        foreach (string playerName in new[] { "Player1", "Player2" })
        {
            var player = GameObject.Find(playerName);
            var actor = player.GetComponent(T("HPlayer.InteractionController"));
            var liftable = item.GetComponent(T("HInteractions.Liftable"));
            var settings = item.GetComponentInChildren(T("TA.AdaptiveAnimation.ScenePropCarrySettings"));
            string gripKind = P(settings, "GripKind").ToString();
            Assert.AreEqual("ManualSingle", gripKind);
            var shape = item.GetComponent<BoxCollider>();
            var body = item.GetComponent<Rigidbody>();
            Vector3 size = shape.size;
            float mass = body.mass;
            Position(GameObject.Find(playerName == "Player1" ? "Player2" : "Player1"), new Vector3(35, .35f, 28), Quaternion.identity);
            Position(player, new Vector3(30, .35f, 28), Quaternion.identity);
            if (!body.isKinematic) { body.velocity = Vector3.zero; body.angularVelocity = Vector3.zero; }
            body.isKinematic = true;
            // The imported child retains its authored upright/fallen orientation.
            Position(item, new Vector3(30, size.y * .5f + .01f, 28.6f), Quaternion.identity);
            yield return Wait(.2f);
            Call(actor, "BeginPickup", liftable); yield return Wait(2f);
            Assert.AreSame(liftable, P(actor, "HeldObject"));
            CheckBodyAndContacts(player, item, "idle");
            string[] directions = playerName == "Player1" ? new[] { "W", "D", "A" } : new[] { "UpArrow", "RightArrow", "LeftArrow" };
            string[] phases = { "straight", "90 degree turn", "U-turn" };
            for (int i = 0; i < directions.Length; i++)
            {
                Vector3 before = player.transform.position;
                Keys(directions[i]);
                yield return Wait(.2f);
                CheckBodyAndContacts(player, item, phases[i] + " transition");
                yield return Wait(.45f);
                Assert.Greater(Vector3.ProjectOnPlane(player.transform.position - before, Vector3.up).magnitude, .03f,
                    item.name + " " + playerName + " must move during " + phases[i]);
                CheckBodyAndContacts(player, item, phases[i]);
            }
            Keys(); yield return Wait(.3f);
            CheckBodyAndContacts(player, item, "stopped");
            Keys(playerName == "Player1" ? "F" : "RightCtrl"); yield return Wait(.12f); Keys();
            for (float until = Time.time + 4f; Time.time < until &&
                (P(actor, "HeldObject") != null || (bool)P(actor, "IsPlacingDown") || (bool)P(actor, "IsPickingUp"));) yield return null;
            Assert.IsNull(P(actor, "HeldObject"), "Button release: " + item.name + " " + playerName);
            Assert.IsFalse((bool)P(actor, "IsPickingUp"));
            Assert.IsFalse((bool)P(actor, "IsPlacingDown"));
            Assert.AreEqual(size, shape.size);
            Assert.AreEqual(mass, body.mass);
            Assert.AreEqual(gripKind, P(settings, "GripKind").ToString());
            if (playerName == "Player2") item.SetActive(false);
        }
    }

    public static void CheckBodyAndContacts(GameObject player, GameObject item, string phase)
    {
        // Keep this independent of the production clearance solver and its proxies.
        float depth = MeasureBodyPenetration(player, item);
        if (phase == "idle" || depth >= .015f)
        {
            typeof(OtherPropCarryTests).GetMethod("CaptureProfile", Flags).Invoke(null, new object[] { player });
            System.IO.File.Copy("Temp/Poster-Profile-" + player.name + ".png",
                "Temp/BodyClearance-" + item.name + "-" + player.name + ".png", true);
        }
        typeof(OtherPropCarryTests).GetMethod("CheckContacts", Flags).Invoke(null, new object[] { player, item });
        Assert.Less(depth, .015f, item.name + " penetrates " + player.name + " during " + phase);
    }

    public static float MeasureBodyPenetration(GameObject player, GameObject item)
    {
        var slot = player.GetComponent(T("TA.AdaptiveAnimation.CharacterModelSlot"));
        var visuals = (GameObject)slot.GetType().GetField("generatedVisuals", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).GetValue(slot);
        Assert.IsNotNull(visuals, "Character visuals required for body clearance");
        var probes = new System.Collections.Generic.List<GameObject>();
        var meshes = new System.Collections.Generic.List<Mesh>();
        var bodyColliders = new System.Collections.Generic.List<MeshCollider>();
        var propColliders = new System.Collections.Generic.List<MeshCollider>();
        try
        {
            foreach (var skin in visuals.GetComponentsInChildren<SkinnedMeshRenderer>())
            {
                if (!skin.enabled || !IsBodyPart(skin.name)) continue;
                var mesh = new Mesh { name = "Clearance baked " + skin.name };
                meshes.Add(mesh);
                skin.BakeMesh(mesh, true);
                mesh.vertices = mesh.vertices.Select(skin.transform.TransformPoint).ToArray();
                mesh.RecalculateBounds();
                Assert.Less(mesh.bounds.size.magnitude, skin.bounds.size.magnitude * 1.15f,
                    "Baked world geometry has an invalid import scale: " + skin.name);
                // Clothing/body meshes include the arms. Support contacts are
                // checked separately; this oracle measures torso/head clipping.
                if (IsTorsoPart(skin.name)) RemoveArmTriangles(skin, mesh);
                if (mesh.triangles.Length == 0) continue;
                bodyColliders.Add(CreateProbe(skin.name, mesh, true, probes));
            }
            foreach (var filter in visuals.GetComponentsInChildren<MeshFilter>())
            {
                var renderer = filter.GetComponent<MeshRenderer>();
                if (!renderer || !renderer.enabled || !filter.sharedMesh || !IsBodyPart(filter.name)) continue;
                var mesh = CopyWorldMesh(filter);
                meshes.Add(mesh);
                bodyColliders.Add(CreateProbe(filter.name, mesh, true, probes));
            }
            Assert.GreaterOrEqual(bodyColliders.Count, 2, "Need visible head and torso geometry, not a player capsule");
            Assert.IsTrue(bodyColliders.Any(c => IsHeadPart(c.name)), "Missing visible head geometry");
            Assert.IsTrue(bodyColliders.Any(c => IsTorsoPart(c.name)), "Missing visible torso geometry");
            foreach (var filter in item.GetComponentsInChildren<MeshFilter>())
            {
                var renderer = filter.GetComponent<MeshRenderer>();
                if (!renderer || !renderer.enabled || !filter.sharedMesh) continue;
                var mesh = CopyWorldMesh(filter);
                meshes.Add(mesh);
                // Preserve open spaces between chair legs, seat and backrest.
                propColliders.Add(CreateProbe(filter.name, mesh, false, probes));
            }
            Assert.Greater(propColliders.Count, 0, "Missing prop geometry");
            Physics.SyncTransforms();
            float maximum = 0f;
            string worst = "none";
            foreach (var bodyCollider in bodyColliders)
            foreach (var propCollider in propColliders)
            {
                if (!bodyCollider.bounds.Intersects(propCollider.bounds)) continue;
                if (Physics.ComputePenetration(propCollider, propCollider.transform.position, Quaternion.identity,
                    bodyCollider, bodyCollider.transform.position, Quaternion.identity, out var direction, out float depth) && depth > maximum)
                { maximum = depth; worst = bodyCollider.name + " / " + propCollider.name; }
            }
            Debug.Log("BODY CLEARANCE " + item.name + " " + player.name + " depth=" + maximum + " part=" + worst);
            return maximum;
        }
        finally
        {
            foreach (var probe in probes) UnityEngine.Object.DestroyImmediate(probe);
            foreach (var mesh in meshes) UnityEngine.Object.DestroyImmediate(mesh);
        }
    }

    static bool IsHeadPart(string name)
    {
        name = name.ToLowerInvariant();
        return name.Contains("kepala") || name.Contains("head");
    }

    static void RemoveArmTriangles(SkinnedMeshRenderer skin, Mesh baked)
    {
        var weights = skin.sharedMesh.boneWeights;
        var bones = skin.bones;
        bool Arm(int index)
        {
            string name = bones[index].name.ToLowerInvariant();
            return name.Contains("upper_arm") || name.Contains("forearm") || name.Contains("hand")
                || name.Contains("thigh") || name.Contains("shin") || name.Contains("foot")
                || name.Contains("toe") || name.Contains("spine.006");
        }
        bool ArmVertex(int index)
        {
            var w = weights[index];
            return (Arm(w.boneIndex0) ? w.weight0 : 0f) + (Arm(w.boneIndex1) ? w.weight1 : 0f)
                + (Arm(w.boneIndex2) ? w.weight2 : 0f) + (Arm(w.boneIndex3) ? w.weight3 : 0f) > .5f;
        }
        var kept = new System.Collections.Generic.List<int>();
        var triangles = baked.triangles;
        for (int i = 0; i < triangles.Length; i += 3)
            if (!ArmVertex(triangles[i]) && !ArmVertex(triangles[i + 1]) && !ArmVertex(triangles[i + 2]))
            { kept.Add(triangles[i]); kept.Add(triangles[i + 1]); kept.Add(triangles[i + 2]); }
        var source = baked.vertices;
        var used = kept.Distinct().ToArray();
        var remap = used.Select((old, index) => new { old, index }).ToDictionary(x => x.old, x => x.index);
        baked.Clear();
        baked.vertices = used.Select(index => source[index]).ToArray();
        baked.triangles = kept.Select(index => remap[index]).ToArray();
        baked.RecalculateBounds();
    }

    static bool IsTorsoPart(string name)
    {
        name = name.ToLowerInvariant();
        return name.Contains("badan") || name.Contains("body") || name.Contains("torso") || name.Contains("baju");
    }

    static bool IsBodyPart(string name)
    {
        string lower = name.ToLowerInvariant();
        return IsHeadPart(name) || IsTorsoPart(name) || lower.Contains("topi") || lower.Contains("hat") || lower.Contains("helmet");
    }

    static MeshCollider CreateProbe(string name, Mesh mesh, bool convex, System.Collections.Generic.List<GameObject> probes)
    {
        if (convex)
        {
            // PhysX allows 256 hull faces. Keep directional extrema instead of
            // asking it to silently truncate a detailed skinned mesh's hull.
            var source = mesh.vertices;
            var extremes = new System.Collections.Generic.HashSet<Vector3>();
            for (int x = -2; x <= 2; x++)
            for (int y = -2; y <= 2; y++)
            for (int z = -2; z <= 2; z++)
            {
                if (Mathf.Max(Mathf.Abs(x), Mathf.Abs(y), Mathf.Abs(z)) != 2) continue;
                Vector3 direction = new Vector3(x, y, z), best = source[0];
                float maximum = Vector3.Dot(best, direction);
                foreach (var point in source)
                    if (Vector3.Dot(point, direction) > maximum)
                    { best = point; maximum = Vector3.Dot(point, direction); }
                extremes.Add(best);
            }
            var hull = extremes.ToArray();
            mesh.Clear(); mesh.vertices = hull;
            var faces = new System.Collections.Generic.List<int>();
            for (int i = 1; i < hull.Length - 1; i++) { faces.Add(0); faces.Add(i); faces.Add(i + 1); }
            mesh.triangles = faces.ToArray(); mesh.RecalculateBounds();
        }
        var probe = new GameObject("Clearance probe " + name);
        probes.Add(probe);
        Vector3 center = mesh.bounds.center;
        mesh.vertices = mesh.vertices.Select(v => v - center).ToArray();
        mesh.RecalculateBounds();
        probe.transform.position = center;
        var collider = probe.AddComponent<MeshCollider>();
        collider.convex = convex;
        collider.sharedMesh = mesh;
        Assert.Greater(collider.bounds.size.sqrMagnitude, .000001f, "Mesh probe failed to cook: " + name);
        return collider;
    }

    static Mesh CopyWorldMesh(MeshFilter filter)
    {
        // Editor-only inspection supports imported meshes without changing Read/Write settings.
        using (var data = UnityEditor.MeshUtility.AcquireReadOnlyMeshData(filter.sharedMesh))
        using (var vertices = new Unity.Collections.NativeArray<Vector3>(data[0].vertexCount, Unity.Collections.Allocator.Temp))
        {
            data[0].GetVertices(vertices);
            var world = vertices.ToArray();
            for (int i = 0; i < world.Length; i++) world[i] = filter.transform.TransformPoint(world[i]);
            var triangles = new System.Collections.Generic.List<int>();
            for (int sub = 0; sub < data[0].subMeshCount; sub++)
            {
                if (filter.sharedMesh.GetTopology(sub) != MeshTopology.Triangles) continue;
                using (var indices = new Unity.Collections.NativeArray<int>((int)filter.sharedMesh.GetIndexCount(sub), Unity.Collections.Allocator.Temp))
                {
                    data[0].GetIndices(indices, sub);
                    triangles.AddRange(indices.ToArray());
                }
            }
            var mesh = new Mesh { name = "Clearance actual " + filter.name, indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            mesh.vertices = world;
            mesh.triangles = triangles.ToArray();
            mesh.RecalculateBounds();
            return mesh;
        }
    }

    [UnityTearDown]
    public IEnumerator Cleanup()
    {
        if(Application.isPlaying){Keys();yield return new ExitPlayMode();}
        EditorSceneManager.OpenScene("Assets/Scenes/MainMenu.unity");
    }
}

