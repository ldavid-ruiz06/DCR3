using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine;
using Unity.Rendering;

namespace DCR2
{
    // * This script just run the debugging tool to visualize the fish to its centroid
    // * Just that, it doesn't provide any other funcionality
    [RequireMatchingQueriesForUpdate]
    [UpdateAfter(typeof(FishSystem))] // needs up-to-date centroids/positions from this frame
    [UpdateAfter(typeof(SchoolManagerSystem))]

    
    public partial struct DebugDrawSystem : ISystem
    {
        [BurstCompile]
        public void OnUpdate(ref SystemState state)
        {
            var fishQuery = SystemAPI.QueryBuilder().WithAll<DynamicSchool>().WithAll<SemiStaticSchool>().WithAll<Fish>().Build();
            var fishArray = fishQuery.ToEntityArray(Allocator.TempJob);

            foreach (var fish in fishArray)
            {
                var transform = SystemAPI.GetComponent<LocalToWorld>(fish);
                var centroidData = SystemAPI.GetComponent<DynamicSchool>(fish);

                Debug.DrawLine(transform.Position, centroidData.centroid);
            }
        }
    }
}