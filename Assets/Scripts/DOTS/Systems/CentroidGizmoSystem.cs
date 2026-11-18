// using Unity.Burst;
// using Unity.Collections;
// using Unity.Collections.LowLevel.Unsafe;
// using Unity.Entities;
// using Unity.Jobs;
// using Unity.Mathematics;
// using Unity.Transforms;
// using UnityEngine.Profiling;
// using UnityEngine;
// using Unity.Rendering;



// namespace DCR2
// {
//     // RequireMatcingQueriesForUpdates :: Skips the OnUpdate system if 
//     // there are no entities found in the EntityQueries that you do
//     // Basically, this doens't run OnUpdate until there are entities that match the quesries done in this system (Until we've defined our entity spawner)
//     [RequireMatchingQueriesForUpdate]
//     [UpdateAfter(typeof(FishSystem))]
//     [UpdateAfter(typeof(SchoolManagerSystem))]
//     [UpdateBefore(typeof(CompanionGameObjectUpdateTransformSystem))]
//     [BurstCompile]


//     // * This script focuses on moving the centroid's gizmos (red sphere) to the center of its fish school
//     // ? It currently only works with a fixed amount of schools
//     // TODO: Make it work with a dynamic amount of schools
//     public partial struct CentroidGizmoSystem : ISystem
//     {
//         public void OnUpdate(ref SystemState state)
//         {
//             // get amount of gizmos, if there are none, bail out early
//             var centroidQuery = SystemAPI.QueryBuilder().WithAll<centroidGizmoComponent>().WithAll<LocalToWorld>().Build();
//             var schoolRecordQuery = SystemAPI.QueryBuilder().WithAll<SchoolRecord>().Build();
//             if (centroidQuery.CalculateEntityCount() <= 0) return;

//             if (centroidQuery.CalculateEntityCount() < schoolRecordQuery.CalculateEntityCount()) return;
            
//             // get query of gizmo to have each centroidID
//             var gizmoQuery = SystemAPI.QueryBuilder().WithAll<centroidGizmo>().Build();

//             // query and array of fish entities
//             var fishQuery = SystemAPI.QueryBuilder().WithAll<DynamicSchool>().Build();
//             NativeArray<Entity> entityArray = fishQuery.ToEntityArray(Allocator.TempJob);
            


//             var localToWorldLookup = SystemAPI.GetComponentLookup<LocalToWorld>();
//             //I think this could be done in the SchoolSpawner (instantiating the centroids)
//             //Array to store the amount of gizmos
//             //TODO :: Right now it only stores 1 entity, it should store the same amount as the amount of schoolSpawners

//             //Instantiate the sphere prefab and put it in the centroidGizmoArray
//             //state.EntityManager.Instantiate(centerGizmo.ValueRO.spherePrefab);
//             NativeArray<Entity> centroidEntityArray = centroidQuery.ToEntityArray(Allocator.TempJob);


//             // this block of code searches for a fish from each school just to have a reference for the gizmo
//             // TODO: Refactor this so it isn't a linear search and it is done more efficiently
//             //          maybe use a hasp map???
//             var world = state.WorldUnmanaged;
//             NativeArray<Entity> fishEntities = fishQuery.ToEntityArray(Allocator.Temp);
//             int centroidCount = centroidQuery.CalculateEntityCount();
//             NativeArray<int> uniqueFishID = CollectionHelper.CreateNativeArray<int, RewindableAllocator>(centroidCount, ref world.UpdateAllocator);
//             int id = -1;
//             int i = 0;
//             foreach (var entity in fishEntities)
//             {
//                 SemiStaticSchool school = state.EntityManager.GetSharedComponentManaged<SemiStaticSchool>(entity);
//                 //Debug.Log(FixedString.Format("Entity {1} schoolID: {0}", school.schoolID, i));
//                 if (id != school.schoolID)
//                 {
//                     id = school.schoolID;
//                     uniqueFishID[id] = i;
//                 }
//                 i++;
//             }

            
//             // Put the entity on the position of the centroid of one of the schools
//             // This code is what makes the gizmo move
//             using NativeArray<centroidGizmo> gizmos = gizmoQuery.ToComponentDataArray<centroidGizmo>(Allocator.TempJob);
//             for (int g = 0; g < centroidCount; g++)
//             {
//                 int x = uniqueFishID[g];
//                 var centroidVal = state.EntityManager.GetComponentData<DynamicSchool>(entityArray[x]).centroid;
//                 var localToWorld = new LocalToWorld
//                         {                       // position,    rotation,                                                     scale
//                             Value = float4x4.TRS(centroidVal, quaternion.LookRotationSafe(new float3(0f,0f,0f), math.up()), new float3(1.0f, 1.0f, 1.0f))
//                         };
//                 localToWorldLookup[centroidEntityArray[g]] = localToWorld;
//             }

            
//         }

//     }
// }

