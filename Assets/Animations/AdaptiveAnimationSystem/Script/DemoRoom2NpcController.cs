using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

namespace TA.AdaptiveAnimation
{
    /// <summary>
    /// Demo-only controller for Room 2's survivors in AdaptiveAnimation_Demo:
    /// 1. Builds a compact runtime NavMesh strictly behind the Room 2 fire wall so Tupai & Badak
    ///    patrol (Walk) and panic-run (Panic) like Gameloop_Demo without ever crossing the fire.
    /// 2. Starts a 5-second countdown once either player enters Room 2, then knocks down (pingsan)
    ///    unrescued survivors using VictimAI.ApplyFireDamage().
    /// </summary>
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(-50)]
    [AddComponentMenu("TA/Adaptive Animation/Demo Room 2 NPC Controller")]
    public sealed class DemoRoom2NpcController : MonoBehaviour
    {
        [Header("Confined Post-Fire NavMesh Area")]
        [SerializeField] private Vector3 navAreaCenter = new Vector3(4.25f, 0.50f, 0.0f);
        [SerializeField] private Vector3 navAreaSize = new Vector3(3.3f, 2.0f, 6.4f);

        [Header("Room 2 Entry & 5-Second Collapse")]
        [SerializeField] private float room2EntryX = -3.1f;
        [SerializeField, Min(0.5f)] private float collapseDelaySeconds = 5.0f;
        [SerializeField] private Transform player1;
        [SerializeField] private Transform player2;
        [SerializeField] private VictimAI[] room2Survivors;

        private NavMeshData navData;
        private NavMeshDataInstance navInstance;
        private bool room2Entered;
        private bool collapseTriggered;
        private float entryTime;

        public bool Room2Entered => room2Entered;
        public bool CollapseTriggered => collapseTriggered;
        public float SecondsUntilCollapse => !room2Entered ? collapseDelaySeconds
            : collapseTriggered ? 0f
            : Mathf.Max(0f, collapseDelaySeconds - (Time.time - entryTime));

        private void OnEnable()
        {
            BuildConfinedNavMesh();
        }

        private void Start()
        {
            ResolveReferences();
        }

        private void OnDisable()
        {
            if (navInstance.valid)
                NavMesh.RemoveNavMeshData(navInstance);
            if (navData)
            {
                Destroy(navData);
                navData = null;
            }
        }

        private void ResolveReferences()
        {
            if (!player1)
            {
                var p1 = GameObject.Find("Player1");
                if (p1) player1 = p1.transform;
            }
            if (!player2)
            {
                var p2 = GameObject.Find("Player2");
                if (p2) player2 = p2.transform;
            }
            if (room2Survivors == null || room2Survivors.Length == 0)
            {
                var list = new List<VictimAI>();
                foreach (var v in FindObjectsOfType<VictimAI>(true))
                    if (v) list.Add(v);
                room2Survivors = list.ToArray();
            }
        }

        private void BuildConfinedNavMesh()
        {
            var settings = NavMesh.GetSettingsByID(0);
            settings.agentRadius = 0.28f;
            settings.agentHeight = 1.2f;
            settings.agentSlope = 35f;
            settings.agentClimb = 0.25f;

            // Single clean floor quad matching the exact confined post-fire pocket behind the flames.
            var sources = new List<NavMeshBuildSource>
            {
                new NavMeshBuildSource
                {
                    shape = NavMeshBuildSourceShape.Box,
                    transform = Matrix4x4.TRS(
                        new Vector3(navAreaCenter.x, navAreaCenter.y - 0.10f, navAreaCenter.z),
                        Quaternion.identity,
                        Vector3.one),
                    size = new Vector3(navAreaSize.x, 0.20f, navAreaSize.z),
                    area = 0
                }
            };

            var bounds = new Bounds(navAreaCenter, new Vector3(navAreaSize.x + 1f, navAreaSize.y + 1f, navAreaSize.z + 1f));
            navData = NavMeshBuilder.BuildNavMeshData(settings, sources, bounds, Vector3.zero, Quaternion.identity);
            if (navData)
                navInstance = NavMesh.AddNavMeshData(navData);
        }

        private void Update()
        {
            if (collapseTriggered) return;

            if (!room2Entered)
            {
                bool p1In = player1 && player1.position.x > room2EntryX;
                bool p2In = player2 && player2.position.x > room2EntryX;
                if (p1In || p2In)
                {
                    room2Entered = true;
                    entryTime = Time.time;
                }
                return;
            }

            if (Time.time - entryTime >= collapseDelaySeconds)
            {
                collapseTriggered = true;
                TriggerSurvivorsCollapse();
            }
        }

        private void TriggerSurvivorsCollapse()
        {
            if (room2Survivors == null) return;
            for (int i = 0; i < room2Survivors.Length; i++)
            {
                var v = room2Survivors[i];
                if (!v || !v.isActiveAndEnabled || v.isSafe) continue;
                if (v.currentState == VictimAI.VictimState.Downed || v.currentState == VictimAI.VictimState.Dead) continue;
                v.ApplyFireDamage(v.maxHealth + 10f);
            }
        }

        private void OnDrawGizmosSelected()
        {
            Gizmos.color = new Color(0.2f, 0.85f, 1f, 0.35f);
            Gizmos.DrawWireCube(navAreaCenter, navAreaSize);
        }
    }
}
