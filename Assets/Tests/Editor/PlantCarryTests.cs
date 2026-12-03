using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools;

public class PlantCarryTests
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
    public IEnumerator BothPlayersCarryBothPlantModelsWithHandsOnPotAndCanPlace()
    {
        EditorSceneManager.OpenScene("Assets/Scenes/Gameloop_Demo.unity");
        yield return new EnterPlayMode();
        Keys(); yield return Wait(.5f);
        var floor=GameObject.CreatePrimitive(PrimitiveType.Cube);
        floor.transform.position=new Vector3(30,-.1f,30);floor.transform.localScale=new Vector3(20,.2f,20);
        foreach(string plant in new[]{"Carry_Props_Plant_01","Carry_Props_Plant_02"})
        foreach(string playerName in new[]{"Player1","Player2"})
        {
            var item=GameObject.Find(plant);var player=GameObject.Find(playerName);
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
            CooperativeHoseTests.Capture("Temp/Plant-"+plant+"-"+playerName+".png",player.transform.position+Vector3.up*.6f);
            Keys(playerName=="Player1"?"F":"RightCtrl");yield return Wait(.12f);Keys();yield return Wait(3f);
            Assert.IsNull(P(actor,"HeldObject"),"Pot must release through the interaction button");
            Assert.IsFalse((bool)P(actor,"IsPickingUp"));
            Assert.AreEqual(size,shape.size);Assert.AreEqual(mass,item.GetComponent<Rigidbody>().mass);
            if(playerName=="Player2") item.SetActive(false); // Keep the next variant's placement lane clear.
        }
    }

    static void CheckContacts(GameObject player,GameObject item)
    {
        Helper("VisiblePropContacts",player);
        var filter=item.GetComponentInChildren<MeshFilter>();
        var probe=new GameObject("PlantSurfaceTestProbe");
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
                Debug.Log(item.name+" "+player.name+" "+side+" pot contact distance="+distance);
                Assert.Less(distance,.025f,"Visible hand must touch the pot mesh, not merely the grip target");
                var bounds=item.GetComponent<BoxCollider>();
                float height=item.transform.InverseTransformPoint(hand.position).y-bounds.center.y+bounds.size.y*.5f;
                Assert.That(height,Is.InRange(.24f,.32f),"Hand must support the pot below the leaves, measured in the carried object's space");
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
