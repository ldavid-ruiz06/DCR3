//  ==================================================================================================================================
//   PREVIOUS IMPLEMENTATION WITH FOR EACH LOOP
//  ==================================================================================================================================
// * This implementation what scrapped after the implementation of the FishGrid, which instead of comparing each fish with every other fish
// * it compares the fish that are at a given distance/ inside the grid
// [ReadOnly] public NativeArray<int> chunkBaseEntityIndices;
// [ReadOnly] public ComponentLookup<LocalToWorld> fishPositions;
// [ReadOnly] public NativeArray<Entity> fishEntities;
// [ReadOnly] public int fishCount;
// [ReadOnly] public float couzinDirectionWeight;
// [ReadOnly] public float alpha;
// [ReadOnly] public float rho;

// [NativeDisableParallelForRestriction] public NativeArray<CouzinValues> couzinDirections;
// void Execute([ChunkIndexInQuery] int chunkIndexInQuery, [EntityIndexInChunk] int entityIndexInChunk, in LocalToWorld localToWorld)
// {
//     int curFishIndex = chunkBaseEntityIndices[chunkIndexInQuery] + entityIndexInChunk;
//     int seperationCount = 0;
//     int allignmentCount = 0;
//     float3 position = localToWorld.Position;
//     float3 distance;
//     float3 v = float3.zero;
//     float3 seperation = float3.zero;
//     float3 allignment = float3.zero;

//     /*if (curFishIndex == 0)
//         {
//             Debug.LogFormat("Fish 1 -> Position: {0}", 
//             fishPositions[fishEntities[0]].Position);
//         }
//     else if (curFishIndex == 1)
//     {
//             Debug.LogFormat("Fish 2 -> Position: {0}", 
//             fishPositions[fishEntities[1]].Position);
//     }*/
    
//     //seperation = couzinDirections[curFishIndex].Seperation;
//     //allignment = couzinDirections[curFishIndex].Allignment;

//     if (couzinDirectionWeight > 0)
//     {
//         for (int i = 0; i < fishCount; i++)
//         {
//             //Debug.LogFormat("Amount of fish it checks in Couzin Function: {0}", fishCount);
//             if (i != curFishIndex)
//             {
//                 //Debug.LogFormat("currentFish: {0}, iteration: {1}", curFishIndex, i);

//                 distance = fishPositions[fishEntities[i]].Position - fishPositions[fishEntities[curFishIndex]].Position;
//                 if (math.length(distance) < alpha)
//                 {
//                     seperation += distance/math.length(distance);  
//                     seperationCount += 1;
//                 }
//                 else if (math.length(distance) < rho)
//                 {
//                     allignment += distance/math.length(distance);
//                     v += fishPositions[fishEntities[i]].Forward/math.length(fishPositions[fishEntities[i]].Forward);
//                     allignmentCount += 1;
//                 }
//             }
//         }
        
//         /*if (curFishIndex == 0)
//         {
//             Debug.LogFormat("Fish 1 -> Position: {0},Seperation: {1}, Allignment: {2}", 
//             fishPositions[fishEntities[0]].Position,
//             seperation,
//             allignment);
//         }
//         else if (curFishIndex == 1)
//         {
//             Debug.LogFormat("Fish 2 -> Position: {0},Seperation: {1}, Allignment: {2}", 
//             fishPositions[fishEntities[1]].Position,
//             seperation,
//             allignment);
//         }*/

//         seperation = -seperation;
//         allignment += v;

//         if (seperationCount > 0)
//         {
//             seperation /= math.length(seperation);  
//         }
//         if (allignmentCount > 0)
//         {
//             allignment /= math.length(allignment);
//         }

//         /*
//         if (curFishIndex == 0)
//         {
//             Debug.LogFormat("Fish 1 -> Seperation: {0}, Allignment: {1}", 
//             seperation,
//             allignment);
//         }
//         else if (curFishIndex == 1)
//         {
//             Debug.LogFormat("Fish 2 -> Seperation: {0}, Allignment: {1}", 
//             seperation,
//             allignment);
//         }
//         */

//         couzinDirections[curFishIndex] = new CouzinValues
//         {
//             Seperation = seperation,
//             Allignment = allignment,
//         };
//     }
// }
