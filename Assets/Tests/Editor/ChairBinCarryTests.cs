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
        Helper("VisiblePropContacts",player);
        var filter=item.GetComponentInChildren<MeshFilter>();
        var probe=new GameObject("PropSurfaceTestProbe");
        try
        {
            probe.transform.SetPositionAndRotation(filter.transform.position,filter.transform.rotation);
            probe.transform.localScale=filter.transform.lossyScale;
            var mesh=probe.AddComponent<MeshCollider>();mesh.sharedMesh=filter.sharedMesh;
            Physics.SyncTransforms();
            foreach(string side in new[]{"L","R"})
            {
                var hand=(Transform)Helper("VisibleBone",player,"hand."+side);
                RaycastHit hit;
                Assert.IsTrue(mesh.Raycast(new Ray(hand.position-item.transform.forward*.5f,item.transform.forward),out hit,1f));
                float distance=Vector3.Distance(hand.position,hit.point);
                Debug.Log(item.name+" "+player.name+" "+side+" surface contact distance="+distance);
                Assert.Less(distance,.025f,"Visible hand must touch the pot mesh, not merely the grip target");



            }
        }
        finally { UnityEngine.Object.DestroyImmediate(probe); }
    }

    [UnityTearDown]
    public IEnumerator Cleanup()
    {
        if(Application.isPlaying){Keys();yield return new ExitPlayMode();}
        EditorSceneManager.OpenScene("Assets/Scenes/MainMenu.unity");
    }
}

