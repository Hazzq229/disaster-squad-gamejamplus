using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools;

public class OtherPropCarryTests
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
    public IEnumerator BothPlayersCarryOtherCalibratedPropsWithSurfaceContacts() => Verify();

    [UnityTest]
    public IEnumerator BothPlayersPickupTimingAndCarryContinuity()
    {
        EditorSceneManager.OpenScene("Assets/Scenes/Gameloop_Demo.unity");
        yield return new EnterPlayMode();
        Keys(); yield return Wait(.5f);
        var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
        floor.transform.position = new Vector3(30, -.1f, 30);
        floor.transform.localScale = new Vector3(20, .2f, 20);
        var item = UnityEngine.Object.FindObjectsOfType(T("TA.AdaptiveAnimation.AdaptiveSceneProp")).Cast<Component>()
            .First(c => c.name.StartsWith("Carry_Props_Garbage")).gameObject;
        Assert.IsNotNull(item);
        var liftable = item.GetComponent(T("HInteractions.Liftable"));
        var shape = item.GetComponent<BoxCollider>();
        var body = item.GetComponent<Rigidbody>();
        foreach (string name in new[] { "Player1", "Player2" })
        {
            var player = GameObject.Find(name);
            var actor = player.GetComponent(T("HPlayer.InteractionController"));
            Position(GameObject.Find(name == "Player1" ? "Player2" : "Player1"), new Vector3(35, .35f, 28), Quaternion.identity);
            Position(player, new Vector3(30, .35f, 28), Quaternion.identity);
            if (!body.isKinematic) { body.velocity = Vector3.zero; body.angularVelocity = Vector3.zero; }
            body.isKinematic = true;
            Position(item, new Vector3(30, shape.size.y * .5f + .01f, 28.6f), Quaternion.identity);
            yield return Wait(.3f);
            float start = Time.time, entered = -1, grabbed = -1, completed = -1;
            var carrier = player.GetComponent<Rigidbody>();
            var capsule = player.GetComponent<CapsuleCollider>();
            bool ignoredBefore = Physics.GetIgnoreCollision(shape, capsule);
            Vector3 pickupStart = carrier.position;
            float pickupTravel = 0f;
            Keys(name == "Player1" ? "F" : "RightCtrl");
            while (Time.time - start < 3f)
            {
                yield return null;
                float elapsed = Time.time - start;
                pickupTravel = Mathf.Max(pickupTravel, Vector3.ProjectOnPlane(carrier.position - pickupStart, Vector3.up).magnitude);
                if (elapsed > .08f) Keys();
                if (entered < 0 && (bool)P(actor, "IsPickingUp")) entered = elapsed;
                if (grabbed < 0 && P(actor, "HeldObject") != null) grabbed = elapsed;
                if (grabbed >= 0 && !(bool)P(actor, "IsPickingUp")) { completed = elapsed; break; }
            }
            Debug.Log("PICKUP_TIMING " + name + " input=" + entered.ToString("F3") + " grab=" + grabbed.ToString("F3") + " ready=" + completed.ToString("F3"));
            Assert.AreSame(liftable, P(actor, "HeldObject"));
            Assert.Greater(completed, 0f);
            Assert.IsTrue(Physics.GetIgnoreCollision(shape, capsule), "Held bin must be isolated from its carrier");
            Assert.Less(grabbed, .5f, "Generic pickup should reach the grab event promptly");
            Assert.Less(completed, .85f, "Pickup must resume locomotion without the old long tail");
            yield return Wait(.25f);
            pickupTravel = Mathf.Max(pickupTravel, Vector3.ProjectOnPlane(carrier.position - pickupStart, Vector3.up).magnitude);
            Debug.Log("Stationary bin pickup " + name + " horizontal displacement=" + pickupTravel);
            Assert.Less(pickupTravel, .015f, "Picking up the bin without movement input must not push its carrier");
            CheckContacts(player, item);
            foreach (string direction in name == "Player1" ? new[] { "W", "D", "A" } : new[] { "UpArrow", "RightArrow", "LeftArrow" })
            {
                Vector3 before = player.transform.position;
                Keys(direction); yield return Wait(.45f);
                Assert.Greater(Vector3.ProjectOnPlane(player.transform.position - before, Vector3.up).magnitude, .03f);
                CheckContacts(player, item);
            }
            Keys(); yield return Wait(.2f);
            CooperativeHoseTests.Capture("Temp/PickupPolish-" + name + ".png", player.transform.position + Vector3.up * .6f);
            Keys(name == "Player1" ? "F" : "RightCtrl"); yield return Wait(.12f);
            Keys(); yield return Wait(3f);
            Assert.IsNull(P(actor, "HeldObject"));
            Assert.IsFalse((bool)P(actor, "IsPickingUp"));
            Assert.IsFalse((bool)P(actor, "IsPlacingDown"));
            Assert.AreEqual(ignoredBefore, Physics.GetIgnoreCollision(shape, capsule), "Restore the original collision pair after placement");
            // Capture a separate pickup so rendering does not bias timing measurements.
            Position(player, new Vector3(30, .35f, 28), Quaternion.identity);
            body.isKinematic = true;
            Position(item, new Vector3(30, shape.size.y * .5f + .01f, 28.6f), Quaternion.identity);
            yield return Wait(.3f);
            Keys(name == "Player1" ? "F" : "RightCtrl");
            for (int frame = 0; frame < 9; frame++)
            {
                yield return Wait(.08f);
                Keys();
                CapturePickupFrame(player, frame);
            }
            yield return Wait(.3f);
            Assert.AreSame(liftable, P(actor, "HeldObject"));
            CheckContacts(player, item);
            Keys(name == "Player1" ? "F" : "RightCtrl"); yield return Wait(.12f);
            Keys(); yield return Wait(3f);
            Assert.IsNull(P(actor, "HeldObject"));
            Assert.IsFalse((bool)P(actor, "IsPickingUp"));
        }
    }

    static void CapturePickupFrame(GameObject player, int frame)
    {
        var go = new GameObject("PickupTimingCamera");
        var camera = go.AddComponent<Camera>();
        var focus = player.transform.position + Vector3.up * .65f + player.transform.forward * .2f;
        go.transform.position = focus + player.transform.right * 2.5f + player.transform.forward * 1.5f + Vector3.up * .25f;
        go.transform.LookAt(focus);
        camera.orthographic = true; camera.orthographicSize = .95f;
        var rt = new RenderTexture(640, 640, 24);
        var old = RenderTexture.active;
        var texture = new Texture2D(640, 640, TextureFormat.RGB24, false);
        try
        {
            camera.targetTexture = rt; camera.Render(); RenderTexture.active = rt;
            texture.ReadPixels(new Rect(0, 0, 640, 640), 0, 0); texture.Apply();
            System.IO.File.WriteAllBytes("Temp/PickupSequence-" + player.name + "-" + frame + ".png", texture.EncodeToPNG());
        }
        finally
        {
            RenderTexture.active = old; camera.targetTexture = null;
            UnityEngine.Object.Destroy(go); UnityEngine.Object.Destroy(rt); UnityEngine.Object.Destroy(texture);
        }
    }

    static IEnumerator Verify()
    {
        EditorSceneManager.OpenScene("Assets/Scenes/Gameloop_Demo.unity");
        yield return new EnterPlayMode();
        Keys(); yield return Wait(.5f);
        var floor=GameObject.CreatePrimitive(PrimitiveType.Cube);
        floor.transform.position=new Vector3(30,-.1f,30);floor.transform.localScale=new Vector3(20,.2f,20);
        var items=UnityEngine.Object.FindObjectsOfType(T("TA.AdaptiveAnimation.AdaptiveSceneProp")).Cast<Component>().Where(c=>!c.name.StartsWith("Carry_Props_Chair_") && !c.name.StartsWith("Carry_Props_Garbage") && !c.name.StartsWith("Carry_Props_Plant_") && P(c.GetComponentInChildren(T("TA.AdaptiveAnimation.ScenePropCarrySettings")),"GripKind").ToString()=="ManualSingle").Select(c=>c.gameObject).ToArray();
        Assert.AreEqual(25,items.Length);
        foreach(var obj in items) Assert.AreEqual("ManualSingle",P(obj.GetComponentInChildren(T("TA.AdaptiveAnimation.ScenePropCarrySettings")),"GripKind").ToString());
        var variants=items.GroupBy(o=>o.GetComponentInChildren<MeshFilter>().sharedMesh.name+o.GetComponent<BoxCollider>().size.ToString("F2")).Select(g=>g.First()).ToArray();
        Debug.Log("OTHER PROP VARIANTS="+variants.Length);
        foreach(var item in items.OrderBy(o=>o.name=="Carry_Props_Lamp"?0:1).ThenBy(o=>o.name))
        foreach(string playerName in new[]{"Player1","Player2"})
        {
            string propName=item.name;var player=GameObject.Find(playerName);
            Debug.Log("BEGIN PROP "+propName+" "+playerName);
            var actor=player.GetComponent(T("HPlayer.InteractionController"));
            var liftable=item.GetComponent(T("HInteractions.Liftable"));
            var settings=item.GetComponentInChildren(T("TA.AdaptiveAnimation.ScenePropCarrySettings"));
            Assert.AreEqual("ManualSingle",P(settings,"GripKind").ToString());
            var shape=item.GetComponent<BoxCollider>();Vector3 size=shape.size;float mass=item.GetComponent<Rigidbody>().mass;
            Position(GameObject.Find(playerName=="Player1"?"Player2":"Player1"),new Vector3(35,.35f,28),Quaternion.identity);
            Position(player,new Vector3(30,.35f,28),Quaternion.identity);
            // Each player starts from the scene's authored resting pose. A prop
            // dropped by the previous case can still carry angular momentum.
            var body=item.GetComponent<Rigidbody>();
            if(!body.isKinematic){body.velocity=Vector3.zero;body.angularVelocity=Vector3.zero;}
            body.isKinematic=true;
            Position(item,new Vector3(30,size.y*.5f+.01f,28.6f),Quaternion.identity);
            yield return Wait(.2f);
            Call(actor,"BeginPickup",liftable);yield return Wait(2f);
            Assert.AreSame(liftable,P(actor,"HeldObject"));
            CheckContacts(player,item);
            var moveStart=player.transform.position;
            Keys(playerName=="Player1"?"D":"RightArrow");yield return Wait(.45f);
            Debug.Log("TRAVEL "+propName+" "+playerName+" "+Vector3.ProjectOnPlane(player.transform.position-moveStart,Vector3.up).magnitude);
            Assert.Greater(Vector3.ProjectOnPlane(player.transform.position-moveStart,Vector3.up).magnitude,.03f,"Carry must permit actual movement");
            CheckContacts(player,item);
            moveStart=player.transform.position;
            Keys(playerName=="Player1"?"S":"DownArrow");yield return Wait(.45f);
            Assert.Greater(Vector3.ProjectOnPlane(player.transform.position-moveStart,Vector3.up).magnitude,.03f,"Carry must permit movement after changing direction");
            CheckContacts(player,item);Keys();yield return Wait(.3f);
            var effects=UnityEngine.Object.FindObjectsOfType<ParticleSystemRenderer>().Where(r=>r.enabled).ToArray();
            try
            {
                foreach(var effect in effects)effect.enabled=false;
                typeof(GameloopCarryMotionTests).GetMethod("CaptureTable",Flags).Invoke(null,new object[]{"Temp/OtherProp-"+propName+"-"+playerName+".png",item.transform.position,true});
                if(propName.Contains("Poster")) CaptureProfile(player);
            }
            finally { foreach(var effect in effects)if(effect)effect.enabled=true; }
            Keys(playerName=="Player1"?"F":"RightCtrl");yield return Wait(.12f);Keys();yield return Wait(3f);
            Assert.IsNull(P(actor,"HeldObject"),"Object must release through the interaction button");
            Assert.IsFalse((bool)P(actor,"IsPickingUp"));
            Assert.AreEqual(size,shape.size);Assert.AreEqual(mass,item.GetComponent<Rigidbody>().mass);
            // Each variant owns this test lane. Previously placed props must
            // not become obstacles for the next variant's placement check.
            if(playerName=="Player2") item.SetActive(false);
        }
    }

    static void CaptureProfile(GameObject player)
    {
        var go=new GameObject("PropProfileTestCamera");var camera=go.AddComponent<Camera>();
        var point=player.transform.position+Vector3.up*.7f;
        go.transform.position=point+player.transform.right*3f+Vector3.up*.3f;
        go.transform.LookAt(point);camera.orthographic=true;camera.orthographicSize=1.2f;
        var rt=new RenderTexture(960,960,24);var old=RenderTexture.active;
        var texture=new Texture2D(960,960,TextureFormat.RGB24,false);
        try{camera.targetTexture=rt;camera.Render();RenderTexture.active=rt;texture.ReadPixels(new Rect(0,0,960,960),0,0);texture.Apply();System.IO.File.WriteAllBytes("Temp/Poster-Profile-"+player.name+".png",texture.EncodeToPNG());}
        finally{RenderTexture.active=old;camera.targetTexture=null;UnityEngine.Object.Destroy(go);UnityEngine.Object.Destroy(rt);UnityEngine.Object.Destroy(texture);}
    }

    static void CheckContacts(GameObject player,GameObject item)
    {
        var grip=player.GetComponentInChildren(T("TA.AdaptiveAnimation.HeldObjectGripController"));
        var flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
        Debug.Log(item.name+" "+player.name+" grip="+grip.GetType().GetField("status",flags).GetValue(grip));
        Helper("VisiblePropContacts",player);
        foreach(string side in new[]{"L","R"})
        {
            var hand=(Transform)Helper("VisibleBone",player,"hand."+side);
            float distance=float.PositiveInfinity;
            foreach(var filter in item.GetComponentsInChildren<MeshFilter>())
            using(var meshData=UnityEditor.MeshUtility.AcquireReadOnlyMeshData(filter.sharedMesh))
            using(var vertices=new Unity.Collections.NativeArray<Vector3>(meshData[0].vertexCount,Unity.Collections.Allocator.Temp))
            {
                meshData[0].GetVertices(vertices);
                var world=vertices.ToArray();
                for(int i=0;i<world.Length;i++) world[i]=filter.transform.TransformPoint(world[i]);
                for(int sub=0;sub<meshData[0].subMeshCount;sub++)
                using(var indices=new Unity.Collections.NativeArray<int>((int)filter.sharedMesh.GetIndexCount(sub),Unity.Collections.Allocator.Temp))
                {
                    meshData[0].GetIndices(indices,sub);
                    for(int i=0;i<indices.Length;i+=3)
                    {
                        var point=(Vector3)Helper("ClosestTriangle",hand.position,world[indices[i]],world[indices[i+1]],world[indices[i+2]]);
                        distance=Mathf.Min(distance,Vector3.Distance(hand.position,point));
                    }
                }
            }
            Debug.Log(item.name+" "+player.name+" "+side+" surface contact distance="+distance);
            Assert.Less(distance,.025f,"Visible hand must touch the object mesh, not merely the grip target");
        }
    }
    [UnityTearDown]
    public IEnumerator Cleanup()
    {
        if(Application.isPlaying){Keys();yield return new ExitPlayMode();}
        EditorSceneManager.OpenScene("Assets/Scenes/MainMenu.unity");
    }
}
