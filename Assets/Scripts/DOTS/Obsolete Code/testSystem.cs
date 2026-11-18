// using Unity.Burst;
// using Unity.Collections;
// using Unity.Collections.LowLevel.Unsafe;
// using Unity.Entities;
// using Unity.Jobs;
// using Unity.Mathematics;
// using Unity.Transforms;
// using UnityEngine.Profiling;

// //These are used to enable test things like Debug.Log()
// using UnityEngine;
// using Unity.Rendering;

// //Summary :: Once the SchoolSpawner controller entity updates, it spawns its corresponding fish,
// //  afterwards, this entity is deleted so that it doesn't spawn again
// namespace DCR2
// {
//     // RequireMatcingQueriesForUpdates :: Skips the OnUpdate system if there are no entities found in the EntityQueries that you do
//     //  Basically, this doens't run OnUpdate until there are entities that match the quesries done in this system (Until we've defined our entity spawner)
//     [BurstCompile]
//     public partial struct TestSystem : ISystem
//     {
//         public void OnUpdate(ref SystemState state)
//         {
//             Debug.Log("This test system is running");
//         }
//     }
// }

