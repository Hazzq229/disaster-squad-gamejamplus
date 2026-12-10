using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools;

/// <summary>
/// Evaluates the AdaptiveAnimation_Demo showcase stations by comparing
/// Baseline A (Procedural Layer OFF) vs Adaptive System (Procedural Layer ON)
/// across all 4 interaction categories and logs quantitative metrics + screenshots.
/// </summary>
public class ProceduralShowcaseEvaluationTests
{
    private const string DemoScene = "Assets/Scenes/AdaptiveAnimation_Demo.unity";
    private const string OutputDir = "Temp/EvalShowcase";
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static Type T(string name) =>
        AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name)).First(t => t != null);

    private static Component C(GameObject go, string typeName) => go.GetComponent(T(typeName));
    private static object Prop(object o, string name) => o.GetType().GetProperty(name, Flags).GetValue(o);
    private static object Field(object o, string name) => o.GetType().GetField(name, Flags).GetValue(o);

    private static object Call(object o, string name, params object[] args)
    {
        var method = o.GetType().GetMethods(Flags).First(m =>
            m.Name == name &&
            m.GetParameters().Length == args.Length &&
            m.GetParameters().Select((p, i) => args[i] == null || p.ParameterType.IsInstanceOfType(args[i])).All(v => v));
        return method.Invoke(o, args);
    }

    private static IEnumerator Wait(float seconds)
    {
        for (float until = Time.time + seconds; Time.time < until;) yield return null;
    }

    private static void Place(GameObject go, Vector3 pos, Quaternion rot)
    {
        go.transform.SetPositionAndRotation(pos, rot);
        var rb = go.GetComponent<Rigidbody>();
        if (rb)
        {
            rb.position = pos;
            rb.rotation = rot;
            if (!rb.isKinematic)
            {
                rb.velocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
            }
        }
        Physics.SyncTransforms();
    }

    private static Transform FindBone(Transform root, string boneName)
    {
        foreach (var t in root.GetComponentsInChildren<Transform>(true))
            if (t.name == boneName) return t;
        return null;
    }

    private static void MeasurePose(GameObject player, Component provider, out float avgHandError, out float spinePitchDeg, out float ikWeight)
    {
        var actor = C(player, "HPlayer.InteractionController");
        var gripCtrl = player.GetComponentInChildren(T("TA.AdaptiveAnimation.HeldObjectGripController"), true);
        object carryRig = Field(gripCtrl, "carryRig");
        ikWeight = carryRig != null ? (float)Prop(carryRig, "weight") : 0f;

        Transform visualRoot = player.transform.Find("CharacterAppearance");
        Transform searchRoot = visualRoot ? visualRoot : player.transform.Find("IDLE");
        Transform leftTip = FindBone(searchRoot, "hand.L");
        Transform rightTip = FindBone(searchRoot, "hand.R");

        avgHandError = -1f;
        if (provider != null && leftTip && rightTip)
        {
            var args = new object[] { actor, Vector3.zero, Vector3.zero };
            var m = provider.GetType().GetMethod("TryGetGripPoints", new[] { actor.GetType(), typeof(Vector3).MakeByRefType(), typeof(Vector3).MakeByRefType() });
            if (m != null && (bool)m.Invoke(provider, args))
            {
                Vector3 a = (Vector3)args[1];
                Vector3 b = (Vector3)args[2];
                bool swap = (bool)Field(gripCtrl, "swapHands");
                Vector3 targetL = swap ? b : a;
                Vector3 targetR = swap ? a : b;
                avgHandError = (Vector3.Distance(leftTip.position, targetL) + Vector3.Distance(rightTip.position, targetR)) * 0.5f;
            }
        }

        Transform chest = FindBone(searchRoot, "spine.003");
        Vector3 localUp = player.transform.InverseTransformDirection(chest ? chest.up : Vector3.up);
        // Signed backward/forward pitch in player local YZ plane (negative Z = leaning backward).
        spinePitchDeg = Mathf.Atan2(-localUp.z, localUp.y) * Mathf.Rad2Deg;
    }

    private static void CaptureCloseUp(string fileName, Vector3 focus, Vector3 offset)
    {
        Directory.CreateDirectory(OutputDir);
        var camGo = new GameObject("EvalShotCam");
        var cam = camGo.AddComponent<Camera>();
        cam.clearFlags = CameraClearFlags.Skybox;
        cam.fieldOfView = 45f;
        cam.transform.position = focus + offset;
        cam.transform.LookAt(focus);

        var rt = new RenderTexture(800, 500, 24);
        cam.targetTexture = rt;
        var prev = RenderTexture.active;
        RenderTexture.active = rt;
        cam.Render();

        var tex = new Texture2D(800, 500, TextureFormat.RGB24, false);
        tex.ReadPixels(new Rect(0, 0, 800, 500), 0, 0);
        tex.Apply();
        File.WriteAllBytes(Path.Combine(OutputDir, fileName), tex.EncodeToPNG());

        RenderTexture.active = prev;
        cam.targetTexture = null;
        UnityEngine.Object.DestroyImmediate(tex);
        UnityEngine.Object.DestroyImmediate(rt);
        UnityEngine.Object.DestroyImmediate(camGo);
    }

    [UnityTearDown]
    public IEnumerator TearDown()
    {
        if (Application.isPlaying) yield return new ExitPlayMode();
        EditorSceneManager.OpenScene(DemoScene);
    }

    [UnityTest]
    public IEnumerator EvaluateProceduralLayerOffVsOnAcrossAllShowcaseStations()
    {
        EditorSceneManager.OpenScene(DemoScene);
        yield return new EnterPlayMode();
        yield return Wait(0.4f);

        var toggleGo = GameObject.Find("Adaptive Animation System");
        Assert.NotNull(toggleGo, "Adaptive Animation System must exist");
        var toggle = C(toggleGo, "TA.AdaptiveAnimation.ProceduralLayerDemoToggle");
        Assert.NotNull(toggle, "ProceduralLayerDemoToggle must be attached");
        Assert.IsTrue((bool)Prop(toggle, "ProceduralLayerEnabled"));

        var p1 = GameObject.Find("Player1");
        var p2 = GameObject.Find("Player2");
        var actor1 = C(p1, "HPlayer.InteractionController");
        var actor2 = C(p2, "HPlayer.InteractionController");

        // Confirm AdaptiveAnimationManager is active on both players in AdaptiveAnimation_Demo.
        var mgr1 = p1.GetComponent(T("TA.AdaptiveAnimation.AdaptiveAnimationManager")) as Behaviour;
        var mgr2 = p2.GetComponent(T("TA.AdaptiveAnimation.AdaptiveAnimationManager")) as Behaviour;
        Assert.NotNull(mgr1, "Player1 must have AdaptiveAnimationManager attached in AdaptiveAnimation_Demo");
        Assert.NotNull(mgr2, "Player2 must have AdaptiveAnimationManager attached in AdaptiveAnimation_Demo");
        Assert.IsTrue(mgr1.isActiveAndEnabled, "Player1 AdaptiveAnimationManager must be enabled");
        Assert.IsTrue(mgr2.isActiveAndEnabled, "Player2 AdaptiveAnimationManager must be enabled");

        var report = new System.Text.StringBuilder();
        report.AppendLine("=== ADAPTIVE ANIMATION COMPACT 3-ROOM TUTORIAL EVALUATION (OFF vs ON) ===");

        // 0a. Verify P1 & P2 Input Scheme Isolation (Bug 1 Fix: WASD must NOT move P2!)
        {
            var pi1 = p1.GetComponent(T("UnityEngine.InputSystem.PlayerInput"));
            var pi2 = p2.GetComponent(T("UnityEngine.InputSystem.PlayerInput"));
            string s1 = (string)Prop(pi1, "currentControlScheme");
            string s2 = (string)Prop(pi2, "currentControlScheme");
            report.AppendLine($"[InputIsolation] P1 scheme='{s1}' | P2 scheme='{s2}'");
            Assert.AreEqual("KeyboardWASD", s1, "Player1 must be bound exclusively to KeyboardWASD");
            Assert.AreEqual("KeyboardArrows", s2, "Player2 must be bound exclusively to KeyboardArrows");
        }

        // 0b. Overview & room close-ups of the Gameloop-style Modular 3-Room Tutorial
        CaptureCloseUp("Eval_Overview_3Rooms.png", new Vector3(1.5f, 0.5f, 0f), new Vector3(0f, 14.8f, -14.5f));
        CaptureCloseUp("Eval_Room1_Blockade.png", new Vector3(-6.2f, 0.7f, 0f), new Vector3(-5.8f, 5.2f, -4.4f));
        CaptureCloseUp("Eval_Dividers_Grounded.png", new Vector3(-1.8f, 1.0f, -0.5f), new Vector3(-4.2f, 1.2f, -4.6f));

        // 0b1. Verify all 4 interior glass dividers sit flush on the floor (minY == 0.50)
        foreach (string divName in new[] { "DividerGlass_1_North", "DividerGlass_1_South", "DividerGlass_2_North", "DividerGlass_2_South" })
        {
            var div = GameObject.Find(divName);
            Assert.NotNull(div, divName);
            Bounds b = default; bool has = false;
            foreach (var r in div.GetComponentsInChildren<Renderer>(true))
                if (!has) { b = r.bounds; has = true; } else b.Encapsulate(r.bounds);
            Assert.That(b.min.y, Is.InRange(0.47f, 0.53f), divName + " must sit flush on floor (Y=0.50)");
        }

        // 0b2. Verify Room 1 messy two-stage barricade seals the corridor (no bypass without moving objects!)
        {
            int clearLanes = 0;
            for (float z = -3.55f; z <= 3.56f; z += 0.25f)
            {
                Vector3 pBottom = new Vector3(-8.8f, 0.75f, z);
                Vector3 pTop    = new Vector3(-8.8f, 1.35f, z);
                bool hit = Physics.CapsuleCast(pBottom, pTop, 0.22f, Vector3.right, 4.6f, ~0, QueryTriggerInteraction.Ignore);
                if (!hit) clearLanes++;
            }
            report.AppendLine($"[Room1:MessyBlockadeSeal] Clear bypass lanes across Z=[-3.55..+3.55] = {clearLanes} (must be 0)");
            Assert.AreEqual(0, clearLanes, "Room 1 obstacle barricade must completely block players from walking around without moving objects");
        }

        // 0b3. Verify Room 2 NPCs walk/panic inside confined post-fire pocket while players are in Room 1,
        //      never cross fire (X > 2.3), and do NOT collapse until 5 seconds after player enters Room 2!
        {
            var tupaiNpc = GameObject.Find("Demo_TupaiSurvivor");
            var badakNpc = GameObject.Find("Demo_BadakSurvivor");
            var r2Ctrl = C(toggleGo, "TA.AdaptiveAnimation.DemoRoom2NpcController");
            Assert.NotNull(r2Ctrl, "DemoRoom2NpcController must be attached");
            Vector3 tStart = tupaiNpc.transform.position;
            Vector3 bStart = badakNpc.transform.position;
            float tMaxDist = 0f, bMaxDist = 0f;
            float tMinX = tStart.x, bMinX = bStart.x;

            for (float until = Time.time + 1.8f; Time.time < until;)
            {
                tMaxDist = Mathf.Max(tMaxDist, Vector3.Distance(tStart, tupaiNpc.transform.position));
                bMaxDist = Mathf.Max(bMaxDist, Vector3.Distance(bStart, badakNpc.transform.position));
                tMinX = Mathf.Min(tMinX, tupaiNpc.transform.position.x);
                bMinX = Mathf.Min(bMinX, badakNpc.transform.position.x);
                yield return null;
            }
            var tAi = C(tupaiNpc, "VictimAI");
            var bAi = C(badakNpc, "VictimAI");
            string tStateBefore = Field(tAi, "currentState").ToString();
            string bStateBefore = Field(bAi, "currentState").ToString();
            report.AppendLine($"[Room2:NpcConfinedPatrol] Tupai moved={tMaxDist:0.00}m minX={tMinX:0.00} state={tStateBefore} | Badak moved={bMaxDist:0.00}m minX={bMinX:0.00} state={bStateBefore}");
            Assert.That(tMaxDist, Is.GreaterThan(0.15f), "Tupai should walk/panic in Room 2 post-fire zone");
            Assert.That(bMaxDist, Is.GreaterThan(0.15f), "Badak should walk/panic in Room 2 post-fire zone");
            Assert.That(tMinX, Is.GreaterThan(2.2f), "Tupai must stay confined behind the fire wall");
            Assert.That(bMinX, Is.GreaterThan(2.2f), "Badak must stay confined behind the fire wall");
            Assert.AreNotEqual("Downed", tStateBefore, "Tupai must NOT collapse before player enters Room 2");
            Assert.AreNotEqual("Downed", bStateBefore, "Badak must NOT collapse before player enters Room 2");

            // Now enter Room 2 with Player1 -> wait 5.3s -> BOTH NPCs must collapse (Downed)!
            Vector3 p1Orig = p1.transform.position;
            Place(p1, new Vector3(-2.0f, 0.68f, 0.0f), Quaternion.Euler(0f, 90f, 0f));
            yield return Wait(0.25f);
            Assert.IsTrue((bool)Prop(r2Ctrl, "Room2Entered"), "Entering Room 2 must arm the 5s collapse timer");
            Assert.IsFalse((bool)Prop(r2Ctrl, "CollapseTriggered"), "NPCs must not collapse instantaneously on entry");
            yield return Wait(5.15f);
            Assert.IsTrue((bool)Prop(r2Ctrl, "CollapseTriggered"), "5s after entering Room 2, collapse must trigger");
            string tStateAfter = Field(tAi, "currentState").ToString();
            string bStateAfter = Field(bAi, "currentState").ToString();
            CaptureCloseUp("Eval_Room2_Npcs_Collapsed_5s.png", new Vector3(4.3f, 0.8f, 0f), new Vector3(2.8f, 4.4f, -4.6f));
            report.AppendLine($"[Room2:NpcCollapse5s] After 5s in Room 2 -> Tupai={tStateAfter}, Badak={bStateAfter}");
            Assert.AreEqual("Downed", tStateAfter, "Tupai must be Downed (pingsan) 5s after player enters Room 2");
            Assert.AreEqual("Downed", bStateAfter, "Badak must be Downed (pingsan) 5s after player enters Room 2");
            Place(p1, p1Orig, Quaternion.Euler(0f, 90f, 0f));
            yield return Wait(0.15f);
        }

        // 0c. Verify Room 2 Mixed Big+Small Fire Barrier blocks while lit and opens when extinguished
        {
            var f1 = GameObject.Find("Demo_BigFire_1");
            Assert.NotNull(f1, "Room 2 Demo_BigFire_1 must exist");
            var blocker = f1.transform.Find("FireBarrierCollider")?.GetComponent<Collider>();
            Assert.NotNull(blocker, "FireBarrierCollider must exist on Room 2 BigFire");
            Assert.IsTrue(blocker.enabled, "Fire barrier must block players while fire is lit");
            var fireComp = C(f1, "Fire");
            Call(fireComp, "TryExtinguish", 10f);
            yield return Wait(0.15f);
            Assert.IsFalse(blocker.enabled, "Fire barrier must automatically unlock once fire is extinguished");
            report.AppendLine("[Room2:BigFireBarrier] Locked while lit=True -> Unlocked after extinguish=True");
        }

        // 1. Room 1 Single Carry: Box_Small (2), Box_Medium (2), Demo_BigWoodenBox, Box_Big (2)
        foreach (string boxName in new[] { "Box_Small (2)", "Box_Medium (2)", "Demo_BigWoodenBox", "Box_Big (2)" })
        {
            var box = GameObject.Find(boxName);
            Assert.NotNull(box, boxName);
            Vector3 origPos = box.transform.position;
            Quaternion origRot = box.transform.rotation;
            var liftable = C(box, "HInteractions.Liftable");
            var provider = C(box, "TA.AdaptiveAnimation.GripPointProvider");
            var load = C(box, "TA.AdaptiveAnimation.CarryAnimationLoad");
            float kg = (float)Prop(load, "WeightKg");
            float speedPenalty = (float)Prop(liftable, "SpeedPenalty");
            float speedMult = 1f - speedPenalty;

            // Place in clean open spot in Room 1 far-left spawn lane
            Place(p1, new Vector3(-10.1f, 0.68f, -0.4f), Quaternion.identity);
            Place(box, new Vector3(-10.1f, origPos.y + 0.03f, 0.35f), Quaternion.identity);
            yield return Wait(0.15f);

            Call(toggle, "SetProceduralEnabled", true);
            Call(actor1, "PickUpObject", liftable);
            yield return Wait(1.2f);
            MeasurePose(p1, provider, out float errOn, out float pitchOn, out float ikOn);
            var leanCtrl = p1.GetComponentInChildren(T("TA.AdaptiveAnimation.HeldObjectBodyLeanController"), true);
            float braceW = (float)Prop(leanCtrl, "HeavyLegBraceWeight");
            CaptureCloseUp($"Eval_{boxName.Replace(" ", "_")}_ON.png", p1.transform.position + Vector3.up * 0.52f, new Vector3(2.3f, 0.55f, 0.15f));

            Call(toggle, "SetProceduralEnabled", false);
            yield return Wait(0.35f);
            MeasurePose(p1, provider, out float errOff, out float pitchOff, out float ikOff);
            CaptureCloseUp($"Eval_{boxName.Replace(" ", "_")}_OFF.png", p1.transform.position + Vector3.up * 0.52f, new Vector3(2.3f, 0.55f, 0.15f));

            report.AppendLine($"[CarryObject:{boxName} ({kg:0}kg, speed={speedMult:0.00}x, legBrace={braceW:0.00})] ON: handErr={errOn:0.000}m, spinePitch={pitchOn:0.0}deg, ikW={ikOn:0.00} | OFF: handErr={errOff:0.000}m, spinePitch={pitchOff:0.0}deg, ikW={ikOff:0.00} | deltaPitch={pitchOn - pitchOff:0.0}deg");
            Assert.That(ikOn, Is.GreaterThan(0.95f), boxName + " ON should reach full IK weight");
            Assert.That(ikOff, Is.LessThan(0.01f), boxName + " OFF should zero IK weight");
            if (boxName == "Box_Small (2)") Assert.That(speedMult, Is.GreaterThanOrEqualTo(0.93f), "Light object should use faster action speed");
            if (boxName == "Box_Medium (2)") Assert.That(speedMult, Is.GreaterThanOrEqualTo(0.76f), "Medium object should use faster action speed");
            if (kg >= 50f)
            {
                Assert.That(errOn, Is.LessThan(0.04f), boxName + " hands must stay flush on grip");
                Assert.That(braceW, Is.GreaterThan(0.85f), boxName + " heavy leg brace should engage");
                Assert.That(pitchOn - pitchOff, Is.GreaterThan(15f), boxName + " heavy backward lean should be clearly readable");
            }

            Call(toggle, "SetProceduralEnabled", true);
            Call(actor1, "ReleaseHeldObject");
            yield return Wait(0.15f);
            Place(box, origPos, origRot);
            yield return Wait(0.15f);
        }

        // 2. Cylinder Grip: Demo_FireExtinguisher
        {
            var apar = GameObject.Find("Demo_FireExtinguisher");
            Assert.NotNull(apar, "Demo_FireExtinguisher must exist");
            Vector3 origPos = apar.transform.position;
            Quaternion origRot = apar.transform.rotation;
            var liftable = C(apar, "HInteractions.Liftable");
            var provider = C(apar, "TA.AdaptiveAnimation.CylinderGripProvider");
            Assert.NotNull(provider);

            Place(p1, new Vector3(-9.8f, 0.68f, -0.4f), Quaternion.identity);
            Place(apar, new Vector3(-9.8f, 0.78f, 0.35f), Quaternion.Euler(-90f, 0f, 0f));
            yield return Wait(0.2f);

            Call(toggle, "SetProceduralEnabled", true);
            Call(actor1, "PickUpObject", liftable);
            yield return Wait(1.0f);
            MeasurePose(p1, provider, out float errOn, out float pitchOn, out float ikOn);
            CaptureCloseUp("Eval_Cylinder_APAR_ON.png", p1.transform.position + Vector3.up * 0.55f, new Vector3(1.8f, 0.6f, 0.1f));

            Call(toggle, "SetProceduralEnabled", false);
            yield return Wait(0.3f);
            MeasurePose(p1, provider, out float errOff, out float pitchOff, out float ikOff);

            report.AppendLine($"[Cylinder:APAR (10kg)] ON: handErr={errOn:0.000}m, spinePitch={pitchOn:0.0}deg, ikW={ikOn:0.00} | OFF: handErr={errOff:0.000}m, spinePitch={pitchOff:0.0}deg, ikW={ikOff:0.00}");
            Call(toggle, "SetProceduralEnabled", true);
            Call(actor1, "ReleaseHeldObject");
            yield return Wait(0.15f);
            Place(apar, origPos, origRot);
            yield return Wait(0.15f);
        }

        // 3. Cooperative Carry: Coop_HeavyCrate (2 Players)
        {
            var crate = GameObject.Find("Coop_HeavyCrate");
            Assert.NotNull(crate);
            var coop = C(crate, "TA.AdaptiveAnimation.CooperativeCarryObject");
            var provider = C(crate, "TA.AdaptiveAnimation.CooperativeGripProvider");
            var roleEnum = T("TA.AdaptiveAnimation.CarryRole");
            Vector3 backStance = (Vector3)Call(coop, "GetStance", Enum.Parse(roleEnum, "Back"), 0.68f);
            Vector3 frontStance = (Vector3)Call(coop, "GetStance", Enum.Parse(roleEnum, "Front"), 0.68f);

            Place(p1, backStance, Quaternion.identity);
            Place(p2, frontStance, Quaternion.Euler(0f, 180f, 0f));
            yield return Wait(0.2f);

            Call(toggle, "SetProceduralEnabled", true);
            Call(actor1, "PickUpObject", coop);
            Call(actor2, "PickUpObject", coop);
            yield return Wait(1.2f);
            MeasurePose(p1, provider, out float errOn1, out float pitchOn1, out float ikOn1);
            MeasurePose(p2, provider, out float errOn2, out float pitchOn2, out float ikOn2);
            CaptureCloseUp("Eval_Coop_Crate_ON.png", crate.transform.position + Vector3.up * 0.45f, new Vector3(2.4f, 1.5f, -2.0f));

            Call(toggle, "SetProceduralEnabled", false);
            yield return Wait(0.35f);
            MeasurePose(p1, provider, out float errOff1, out float pitchOff1, out float ikOff1);
            MeasurePose(p2, provider, out float errOff2, out float pitchOff2, out float ikOff2);
            CaptureCloseUp("Eval_Coop_Crate_OFF.png", crate.transform.position + Vector3.up * 0.45f, new Vector3(2.4f, 1.5f, -2.0f));

            report.AppendLine($"[CoopCarry:HeavyCrate (30kg/p)] P1 ON: handErr={errOn1:0.000}m, pitch={pitchOn1:0.0}deg, ikW={ikOn1:0.00} | OFF: handErr={errOff1:0.000}m, pitch={pitchOff1:0.0}deg, ikW={ikOff1:0.00}");
            report.AppendLine($"[CoopCarry:HeavyCrate (30kg/p)] P2 ON: handErr={errOn2:0.000}m, pitch={pitchOn2:0.0}deg, ikW={ikOn2:0.00} | OFF: handErr={errOff2:0.000}m, pitch={pitchOff2:0.0}deg, ikW={ikOff2:0.00}");

            Call(toggle, "SetProceduralEnabled", true);
            Call(actor1, "ReleaseHeldObject");
            Call(actor2, "ReleaseHeldObject");
            yield return Wait(0.3f);
        }

        // 4. Carry Survivor: Demo_TupaiSurvivor (1P fast Gameloop shoulder carry + dynamic motion)
        {
            var tupai = GameObject.Find("Demo_TupaiSurvivor");
            Assert.NotNull(tupai);
            var liftable = C(tupai, "HInteractions.Liftable");
            var provider = C(tupai, "TA.AdaptiveAnimation.SurvivorGripProvider");
            var survAnim1 = C(p1, "TA.AdaptiveAnimation.SurvivorCarryAnimation");
            Assert.NotNull(survAnim1, "Player1 must have SurvivorCarryAnimation from Gameloop_Demo");

            Place(p1, tupai.transform.position + Vector3.back * 0.48f + Vector3.up * (0.68f - tupai.transform.position.y), Quaternion.identity);
            yield return Wait(0.15f);

            Call(toggle, "SetProceduralEnabled", true);
            float t0 = Time.time;
            Call(actor1, "BeginPickup", liftable);
            yield return null;
            for (float until = Time.time + 4f; ((bool)Prop(actor1, "IsPickingUp") || Prop(actor1, "HeldObject") == null) && Time.time < until;) yield return null;
            float pickupDuration = Time.time - t0;
            yield return Wait(0.45f);

            bool shoulderPose = (bool)Prop(survAnim1, "UsesShoulderPose");
            MeasurePose(p1, provider, out float errOn, out float pitchOn, out float ikOn);
            CaptureCloseUp("Eval_Survivor_Tupai_ON.png", p1.transform.position + Vector3.up * 0.55f, new Vector3(1.6f, 0.9f, -1.4f));

            report.AppendLine($"[Survivor1P:Tupai (12kg, shoulderPose={shoulderPose}, pickup={pickupDuration:0.00}s)] ON: handErr={errOn:0.000}m, spinePitch={pitchOn:0.0}deg, ikW={ikOn:0.00}");
            Assert.NotNull(Prop(actor1, "HeldObject"), "Player1 should hold Tupai after BeginPickup");
            Assert.IsTrue(shoulderPose, "1P Tupai must use Gameloop_Demo shoulder carry animation");
            Assert.That(pickupDuration, Is.LessThan(1.8f), "Tupai pickup animation should be accelerated");

            Call(actor1, "ReleaseHeldObject");
            yield return Wait(0.35f);
            // Keep released Tupai clear of the Z=0 Door 2 corridor before testing Badak's straight walk-through
            Place(tupai, new Vector3(4.2f, 1.0f, -2.6f), Quaternion.identity);
            yield return Wait(0.1f);
        }

        // 5. Carry Survivor 2P: Demo_BadakSurvivor (Side-by-Side "Dipapah Berdua" + Room 3 SafeZone Delivery!)
        {
            var badak = GameObject.Find("Demo_BadakSurvivor");
            Assert.NotNull(badak);
            var coop = C(badak, "TA.AdaptiveAnimation.CooperativeCarryObject");
            var sbs = C(badak, "TA.AdaptiveAnimation.SideBySideSurvivorGrip");
            Assert.NotNull(sbs, "Demo_BadakSurvivor must have SideBySideSurvivorGrip");
            var survAnim1 = C(p1, "TA.AdaptiveAnimation.SurvivorCarryAnimation");
            var survAnim2 = C(p2, "TA.AdaptiveAnimation.SurvivorCarryAnimation");

            // Face Badak cleanly toward Room 3 (+X) before 2P pickup so formation walks straight through Door 2
            Place(badak, new Vector3(4.8f, 1.15f, 0.0f), Quaternion.Euler(0f, 90f, 0f));
            yield return Wait(0.15f);
            // Approach Badak from left & right sides facing inward (like real gameplay),
            // then CooperativeCarryObject aligns both players side-by-side facing +X!
            Vector3 approachLeft = badak.transform.position - badak.transform.right * 0.65f;
            approachLeft.y = 0.68f;
            Vector3 approachRight = badak.transform.position + badak.transform.right * 0.65f;
            approachRight.y = 0.68f;
            Place(p1, approachLeft, Quaternion.LookRotation(badak.transform.right, Vector3.up));
            Place(p2, approachRight, Quaternion.LookRotation(-badak.transform.right, Vector3.up));
            yield return Wait(0.2f);

            Call(toggle, "SetProceduralEnabled", true);
            Call(actor1, "BeginPickup", coop);
            Call(actor2, "BeginPickup", coop);
            yield return null;
            for (float until = Time.time + 4f; ((bool)Prop(actor1, "IsPickingUp") || (bool)Prop(actor2, "IsPickingUp") || Prop(actor1, "HeldObject") == null || Prop(actor2, "HeldObject") == null) && Time.time < until;) yield return null;
            yield return Wait(1.5f);

            float facingDiff = Quaternion.Angle(p1.transform.rotation, p2.transform.rotation);
            bool p1SideAnim = (bool)Prop(survAnim1, "UsesSideBySidePose");
            bool p2SideAnim = (bool)Prop(survAnim2, "UsesSideBySidePose");
            MeasurePose(p1, sbs, out float errOn1, out float pitchOn1, out float ikOn1);
            MeasurePose(p2, sbs, out float errOn2, out float pitchOn2, out float ikOn2);

            // Verify Bug 2 Fix: Badak head bone must NEVER spin across frames!
            Transform badakVisual = badak.transform.Find("Badak");
            Transform badakHead = FindBone(badakVisual ? badakVisual : badak.transform, "spine.006");
            Assert.NotNull(badakHead, "Badak spine.006 head bone must exist");
            Quaternion headStart = badakHead.rotation;
            float maxHeadDelta = 0f;
            for (int f = 0; f < 25; f++)
            {
                yield return null;
                maxHeadDelta = Mathf.Max(maxHeadDelta, Quaternion.Angle(headStart, badakHead.rotation));
            }
            Assert.That(maxHeadDelta, Is.LessThan(15f), "Badak head must remain stable and never spin uncontrollably");

            // Verify Bug 3 Fix: P2 (Right, Front) head tilt must be procedurally mirrored vs P1 (Left, Back)!
            Transform p1Head = FindBone(p1.transform.Find("CharacterAppearance"), "spine.006");
            Transform p2Head = FindBone(p2.transform.Find("CharacterAppearance"), "spine.006");
            float p1HeadRollX = p1.transform.InverseTransformDirection(p1Head.up).x;
            float p2HeadRollX = p2.transform.InverseTransformDirection(p2Head.up).x;
            float p1HeadYawX = p1.transform.InverseTransformDirection(p1Head.forward).x;
            float p2HeadYawX = p2.transform.InverseTransformDirection(p2Head.forward).x;

            // Capture Front-3/4 (looking straight at the trio like the reference image!) and Side-3/4
            Vector3 fwd = badak.transform.forward;
            Vector3 right = badak.transform.right;
            CaptureCloseUp("Eval_Badak_SideBySide_Front.png", badak.transform.position + Vector3.up * 0.25f, fwd * 2.4f + Vector3.up * 0.55f);
            CaptureCloseUp("Eval_Badak_SideBySide_Angle.png", badak.transform.position + Vector3.up * 0.25f, fwd * 2.0f + right * 1.4f + Vector3.up * 0.85f);

            report.AppendLine($"[Survivor2P:Badak SideBySide] facingDiff={facingDiff:0.0}deg, sideAnim=({p1SideAnim},{p2SideAnim}), maxHeadDrift={maxHeadDelta:0.0}deg | P1: err={errOn1:0.000}m, ikW={ikOn1:0.00}, headUpX={p1HeadRollX:0.000}, headFwdX={p1HeadYawX:0.000} | P2: err={errOn2:0.000}m, ikW={ikOn2:0.00}, headUpX={p2HeadRollX:0.000}, headFwdX={p2HeadYawX:0.000}");
            Assert.That(facingDiff, Is.LessThan(15f), "Both side-by-side rescuers must face the same forward direction");
            Assert.IsTrue(p1SideAnim && p2SideAnim, "Both rescuers must use CarrySurvivor base animation for side-by-side carry");
            Assert.That(ikOn1, Is.GreaterThan(0.9f), "Left rescuer IK must be active");
            Assert.That(ikOn2, Is.GreaterThan(0.9f), "Right rescuer IK must be active");
            Assert.That(p1HeadRollX * p2HeadRollX, Is.LessThan(0f), "Right-side rescuer head roll must mirror left-side rescuer");

            // Open BOTH leaves of Double Door 2 (Room 2 -> Room 3), then ACTUALLY WALK 2P Badak through Door 2 into SafeZone!
            var door2S = GameObject.Find("Door2_South");
            var door2N = GameObject.Find("Door2_North");
            Assert.NotNull(door2S, "Door2_South must exist");
            Assert.NotNull(door2N, "Door2_North must exist");
            var doorCtrl1 = C(p1, "HPlayer.DoorInteractionController");
            foreach (var dObj in new[] { door2S, door2N })
            {
                var di = C(dObj, "HGame.Objects.DoorInteractable");
                Call(di, "TryReserve", doorCtrl1, true);
                Call(di, "PerformReservedAction", doorCtrl1);
                Call(di, "Release", doorCtrl1);
            }
            yield return Wait(0.75f);

            // Center trio on Z=0 lane in Room 2 right (X=5.1), then drive MoveTogether(+X) straight through Double Door 2 (X=6.5) into SafeZone!
            Vector3 startLane = new Vector3(5.1f, badak.transform.position.y, 0.0f);
            Vector3 shift = startLane - badak.transform.position;
            Place(badak, startLane, Quaternion.Euler(0f, 90f, 0f));
            Place(p1, p1.transform.position + shift, Quaternion.Euler(0f, 90f, 0f));
            Place(p2, p2.transform.position + shift, Quaternion.Euler(0f, 90f, 0f));
            yield return Wait(0.25f);

            bool capturedMidDoor = false;
            var safeZone = GameObject.Find("SafeZone");
            Assert.NotNull(safeZone, "Room 3 SafeZone must exist");
            for (float until = Time.time + 22.0f; badak.transform.position.x < 9.0f && Time.time < until;)
            {
                Call(coop, "MoveTogether", new Vector2(1f, 0f), new Vector2(1f, 0f));
                if (!capturedMidDoor && badak.transform.position.x >= 6.4f)
                {
                    CaptureCloseUp("Eval_Badak_Through_DoubleDoor2.png", badak.transform.position + Vector3.up * 0.4f, new Vector3(2.8f, 3.2f, -3.5f));
                    capturedMidDoor = true;
                }
                yield return null;
            }
            float walkedX = badak.transform.position.x;
            report.AppendLine($"[DoubleDoor2:BadakWalkThrough] Final Badak X={walkedX:0.00} (Door2 at X=6.50, SafeZone at X={safeZone.transform.position.x:0.00})");
            Assert.That(walkedX, Is.GreaterThan(8.20f), "2P side-by-side Badak must physically walk cleanly through open Double Door 2 into Room 3 SafeZone!");

            Call(actor1, "ReleaseHeldObject");
            Call(actor2, "ReleaseHeldObject");
            yield return Wait(0.55f);

            var victimAi = C(badak, "VictimAI");
            bool isSafe = (bool)Field(victimAi, "isSafe");
            CaptureCloseUp("Eval_Room3_SafeZone_Rescued.png", safeZone.transform.position + Vector3.up * 0.5f, new Vector3(-3.5f, 3.2f, -4.0f));
            report.AppendLine($"[Room3:SafeZone Delivery] Badak isSafe={isSafe}, state={Field(victimAi, "currentState")}");
            Assert.IsTrue(isSafe, "Dropping survivor inside Room 3 SafeZone must mark survivor as safe/rescued");
        }

        // 6. Fire Hose Interaction: Front + Rear
        {
            var nozzle = GameObject.Find("HoseNozzle");
            var rear = GameObject.Find("Hose_RearGrip");
            Assert.NotNull(nozzle);
            Assert.NotNull(rear);
            var frontGrip = C(nozzle, "TA.AdaptiveAnimation.CooperativeHoseGrip");
            var rearGrip = C(rear, "TA.AdaptiveAnimation.CooperativeHoseGrip");
            var frontProvider = C(nozzle, "TA.AdaptiveAnimation.HoseGripProvider");

            Place(p1, new Vector3(nozzle.transform.position.x, 0.68f, nozzle.transform.position.z - 0.45f), Quaternion.identity);
            Place(p2, new Vector3(rear.transform.position.x, 0.68f, rear.transform.position.z - 0.45f), Quaternion.identity);
            yield return Wait(0.2f);

            Call(toggle, "SetProceduralEnabled", true);
            Call(actor1, "PickUpObject", frontGrip);
            Call(actor2, "PickUpObject", rearGrip);
            yield return Wait(0.8f);
            MeasurePose(p1, frontProvider, out float errOn, out float pitchOn, out float ikOn);
            CaptureCloseUp("Eval_FireHose_ON.png", nozzle.transform.position + Vector3.up * 0.3f, new Vector3(2.2f, 1.4f, -2.0f));

            Call(toggle, "SetProceduralEnabled", false);
            yield return Wait(0.35f);
            MeasurePose(p1, frontProvider, out float errOff, out float pitchOff, out float ikOff);
            CaptureCloseUp("Eval_FireHose_OFF.png", nozzle.transform.position + Vector3.up * 0.3f, new Vector3(2.2f, 1.4f, -2.0f));

            report.AppendLine($"[FireHose:FrontNozzle] ON: handErr={errOn:0.000}m, spinePitch={pitchOn:0.0}deg, ikW={ikOn:0.00} | OFF: handErr={errOff:0.000}m, spinePitch={pitchOff:0.0}deg, ikW={ikOff:0.00}");

            Call(toggle, "SetProceduralEnabled", true);
            Call(actor1, "ReleaseHeldObject");
            Call(actor2, "ReleaseHeldObject");
            yield return Wait(0.25f);
        }

        // 7. Object Interaction: Props_Lamp_Interactive (verify whether Procedural Layer changes pose)
        {
            var lamp = GameObject.Find("Props_Lamp_Interactive");
            Assert.NotNull(lamp);
            var lampComp = C(lamp, "HGame.Objects.LampInteractable");
            var doorCtrl = C(p1, "HPlayer.DoorInteractionController");
            var pt = (Transform)Call(lampComp, "GetInteractionPoint", 0);

            Place(p1, new Vector3(pt.position.x, 0.68f, pt.position.z), pt.rotation);
            yield return Wait(0.15f);

            Call(toggle, "SetProceduralEnabled", true);
            Call(doorCtrl, "TryInteract");
            yield return Wait(0.35f);
            MeasurePose(p1, null, out _, out float pitchOn, out float ikOn);
            for (float until = Time.time + 4f; (bool)Prop(doorCtrl, "IsInteractingWithObject") && Time.time < until;) yield return null;

            Call(toggle, "SetProceduralEnabled", false);
            Call(doorCtrl, "TryInteract");
            yield return Wait(0.35f);
            MeasurePose(p1, null, out _, out float pitchOff, out float ikOff);
            for (float until = Time.time + 4f; (bool)Prop(doorCtrl, "IsInteractingWithObject") && Time.time < until;) yield return null;

            report.AppendLine($"[ObjectInteraction:LampSwitch] ON: spinePitch={pitchOn:0.0}deg, ikW={ikOn:0.00} | OFF: spinePitch={pitchOff:0.0}deg, ikW={ikOff:0.00} | deltaPitch={pitchOn - pitchOff:0.0}deg");
            Call(toggle, "SetProceduralEnabled", true);
        }

        // Write full quantitative report to Temp/EvalShowcase/evaluation_metrics.txt
        Directory.CreateDirectory(OutputDir);
        File.WriteAllText(Path.Combine(OutputDir, "evaluation_metrics.txt"), report.ToString());
        Debug.Log(report.ToString());
    }
}
