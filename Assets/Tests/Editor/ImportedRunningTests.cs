using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

public class ImportedRunningTests
{
    protected virtual string Scene => "Assets/Scenes/Gameloop_IJUN.unity";
    const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static Type T(string name) => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name)).First(t => t != null);
    static object F(object component, string name) => component.GetType().GetField(name, Flags).GetValue(component);
    static void Keys(params string[] keys) => typeof(CooperativeHoseTests).GetMethod("KeyboardState", BindingFlags.Static | BindingFlags.NonPublic)
        .Invoke(null, new object[] { keys });
    static IEnumerator Wait(float seconds) { for (float end = Time.time + seconds; Time.time < end;) yield return null; }

    [UnityTest]
    public IEnumerator BothSpeciesKeepSoleContactDuringTurns()
    {
        EditorSceneManager.OpenScene(Scene);
        yield return new EnterPlayMode();
        yield return (IEnumerator)typeof(WalkingPresentationTests).GetMethod("VerifySoleContact", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, null);
    }

    [UnityTest]
    public IEnumerator BothSpeciesKeepSmoothStartStopTransitions()
    {
        EditorSceneManager.OpenScene(Scene);
        yield return new EnterPlayMode();
        yield return (IEnumerator)typeof(WalkingPresentationTests).GetMethod("VerifyWalkTransitions", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, null);
    }

    [UnityTest]
    public IEnumerator BothPlayersUseNewRunningWithoutChangingMovement()
    {
        EditorSceneManager.OpenScene(Scene);
        yield return new EnterPlayMode();
        yield return Wait(.4f);
        var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
        floor.transform.position = new Vector3(100f, 19.75f, 100f);
        floor.transform.localScale = new Vector3(50f, .5f, 50f);
        var players = new[] { GameObject.Find("Player1"), GameObject.Find("Player2") };
        var animators = players.Select(p => p.GetComponent<Animator>()).ToArray();
        var visuals = players.Select(p => (GameObject)F(p.GetComponent(T("TA.AdaptiveAnimation.CharacterModelSlot")), "generatedVisuals")).ToArray();
        var legs = visuals.Select(v => v.GetComponentsInChildren<Transform>().First(t => t.name == "shin.L")).ToArray();
        for (int i = 0; i < players.Length; i++)
        {
            var player = players[i];
            var mover = player.GetComponent(T("ThirdPersonPlayerController"));
            Assert.AreEqual(1f, (float)F(mover, "_moveSpeed"));
            Assert.AreEqual(1.5f, (float)F(mover, "_unladenWalkSpeedMultiplier"));
            Assert.AreEqual(6f, (float)F(mover, "_dashSpeed"));
            float offset = player.transform.position.y - player.GetComponent<CapsuleCollider>().bounds.min.y;
            var point = new Vector3(100f + i * 5f, 20f + offset + .02f, 100f);
            player.transform.SetPositionAndRotation(point, Quaternion.identity);
            var body = player.GetComponent<Rigidbody>();
            body.position = point; body.rotation = Quaternion.identity; body.velocity = Vector3.zero;
            string species = i == 0 ? "Rubah" : "Kucing";
            var clip = animators[i].runtimeAnimatorController.animationClips.FirstOrDefault(c => c.name == species + "_Running_Loop");
            Assert.NotNull(clip, "Each player must retain its running override under the runtime survivor override");
            Assert.IsTrue(clip.isLooping);
            foreach (var binding in AnimationUtility.GetCurveBindings(clip))
            {
                var curve = AnimationUtility.GetEditorCurve(clip, binding);
                Assert.That(curve.Evaluate(0f), Is.EqualTo(curve.Evaluate(clip.length)).Within(.002f), "Loop seam " + binding.path);
                Assert.That(curve.keys[0].outTangent, Is.EqualTo(curve.keys[curve.length - 1].inTangent).Within(.0001f), "Loop velocity seam " + binding.path);
            }
        }
        Physics.SyncTransforms();
        yield return Wait(.5f);
        Vector3 still = players[1].transform.position;
        Keys("W"); yield return Wait(.4f);
        Assert.Less(Vector3.ProjectOnPlane(players[1].transform.position - still, Vector3.up).magnitude, .04f);
        Keys("W", "UpArrow"); yield return Wait(.45f);
        var before = players.Select(p => p.transform.position).ToArray();
        var phases = animators.Select(a => a.GetCurrentAnimatorStateInfo(0).normalizedTime).ToArray();
        var boneRotations = legs.Select(t => t.localRotation).ToArray();
        var feet = visuals.Select(v => F(v.GetComponent(T("TA.AdaptiveAnimation.CharacterModelAnimatorMirror")), "walkFeet")).ToArray();
        var footPhases = feet.Select(f => (float)F(f, "phase")).ToArray();
        float[] footCycles = new float[2];
        float[] swing = new float[2];
        float start = Time.time;
        for (int frame = 0; frame < 12; frame++)
        {
            yield return Wait(.05f);
            for (int i = 0; i < 2; i++)
            {
                var animator = animators[i];
                Assert.IsTrue(animator.GetCurrentAnimatorStateInfo(0).IsName("Base Layer.Walking"));
                Assert.IsTrue(animator.GetCurrentAnimatorClipInfo(0).Any(c => c.clip.name == (i == 0 ? "Rubah" : "Kucing") + "_Running_Loop"));
                swing[i] = Mathf.Max(swing[i], Quaternion.Angle(boneRotations[i], legs[i].localRotation));
                float phase = (float)F(feet[i], "phase");
                footCycles[i] += Mathf.Repeat(phase - footPhases[i], 1f);
                footPhases[i] = phase;
                Capture(players[i], i, frame);
            }
        }
        for (int i = 0; i < 2; i++)
        {
            float elapsed = Time.time - start;
            float cyclesPerSecond = (animators[i].GetCurrentAnimatorStateInfo(0).normalizedTime - phases[i]) / elapsed;
            float speed = Vector3.ProjectOnPlane(players[i].transform.position - before[i], Vector3.up).magnitude / elapsed;
            TestContext.WriteLine(players[i].name + " speed=" + speed + " cycles/s=" + cyclesPerSecond + " shin swing=" + swing[i]);
            Assert.That(speed, Is.InRange(1.35f, 1.65f), "Animation replacement must not change physical movement speed");
            Assert.That(cyclesPerSecond, Is.InRange(2.35f, 2.65f), "The new running cadence must match the 0.60 m procedural gait at 1.5 m/s");
            Assert.That(footCycles[i] / elapsed, Is.EqualTo(cyclesPerSecond).Within(.2f), "Body and procedural feet must share the same steady cadence");
            Assert.Greater(swing[i], 8f, "The visible legs must still take steps");
        }
        var headings = players.Select(p => p.transform.forward).ToArray();
        Keys("D", "RightArrow");
        for (int frame = 0; frame < 8; frame++)
        {
            yield return Wait(.08f);
            for (int i = 0; i < 2; i++) Capture(players[i], i, 100 + frame);
        }
        for (int i = 0; i < 2; i++) Assert.Greater(Vector3.Angle(headings[i], players[i].transform.forward), 60f);
        var turnStart = players.Select(p => p.transform.forward).ToArray();
        Keys("A", "LeftArrow");
        for (int frame = 0; frame < 8; frame++)
        {
            yield return Wait(.08f);
            for (int i = 0; i < 2; i++) Capture(players[i], i, 200 + frame);
        }
        for (int i = 0; i < 2; i++) Assert.Greater(Vector3.Angle(turnStart[i], players[i].transform.forward), 170f);
        Keys(); yield return Wait(.65f);
        foreach (var animator in animators)
        {
            Assert.IsFalse(animator.GetBool("isWalking"));
            Assert.IsTrue(animator.GetCurrentAnimatorStateInfo(0).IsName("Base Layer.Idle 0"));
        }
    }

    static void Capture(GameObject player, int playerIndex, int frame)
    {
        var go = new GameObject("Running verification camera");
        var target = new RenderTexture(480, 480, 24);
        var image = new Texture2D(480, 480, TextureFormat.RGB24, false);
        var previous = RenderTexture.active;
        try
        {
            var camera = go.AddComponent<Camera>(); camera.enabled = false;
            camera.orthographic = true; camera.orthographicSize = 1f;
            camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = Color.gray;
            camera.nearClipPlane = .05f; camera.farClipPlane = 20f;
            Vector3 center = player.transform.position + Vector3.up * .55f;
            camera.transform.position = center + player.transform.right * 3f + player.transform.forward + Vector3.up * .15f;
            camera.transform.LookAt(center); camera.targetTexture = target; camera.Render();
            RenderTexture.active = target; image.ReadPixels(new Rect(0, 0, 480, 480), 0, 0); image.Apply();
            System.IO.File.WriteAllBytes(System.IO.Path.GetFullPath(Application.dataPath + "/../Temp/new-running-" + playerIndex + "-" + frame + ".png"), image.EncodeToPNG());
        }
        finally
        {
            RenderTexture.active = previous; target.Release();
            Object.DestroyImmediate(go); Object.DestroyImmediate(image); Object.DestroyImmediate(target);
        }
    }

    [UnityTearDown]
    public IEnumerator Cleanup()
    {
        typeof(CooperativeHoseTests).GetMethod("ResetKeyboard", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, null);
        if (Application.isPlaying) yield return new ExitPlayMode();
        EditorSceneManager.OpenScene(Scene);
    }
}
