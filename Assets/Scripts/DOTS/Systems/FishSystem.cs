using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Burst;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine;
using System.Numerics;
using System.ComponentModel;
using ReadOnly = Unity.Collections.ReadOnlyAttribute;
using UnityEngine.UIElements;
using Unity.Physics;
using Unity.Physics.Systems;
using Random = Unity.Mathematics.Random;
using System;
using UnityEditor.Experimental.GraphView;




//Note :: You can use Debug.Log() if you disable the job's [BurstCompile]
namespace DCR2
{
    [RequireMatchingQueriesForUpdate]
    [UpdateInGroup(typeof(SimulationSystemGroup))]
    [UpdateBefore(typeof(TransformSystemGroup))]
    [UpdateAfter(typeof(Unity.Physics.Systems.PhysicsSystemGroup))]
    public partial struct FishSystem : ISystem
    {
        EntityQuery schoolQuery; // query with all school spawners
        int schoolCount; // count school spawners
        NativeArray<Entity> schoolArray; // array of school spawners

        static Random myRandom;

        [BurstCompile]

        public void OnCreate(ref SystemState state)
        {
            schoolCount = 0;
        }

        public void OnUpdate(ref SystemState state)
        {
            // var targetQuery = SystemAPI.QueryBuilder().WithAll<FishTarget, LocalToWorld>().Build();
            // //Count the amount of entities that fit that query
            // var targetCount = targetQuery.CalculateEntityCount();



            //Note:: I was having a problem where the GetAllUniqueComponents function was telling me that it didnt find any entities with 
            //SemiStaticSchool component and that I couoldnt fiter with multiple shared components, 
            //which no longer appeared when I added the SemiStaticSchool component in the EntityQuery, but I'm not sure why that happened...
            var fishQuery = SystemAPI.QueryBuilder().WithAll<SemiStaticSchool>().WithAll<Fish>().WithAll<DynamicSchool>().WithAllRW<LocalToWorld>().Build();

            //Collision world is a read-only used for collisions
            var collisionWorld = SystemAPI.GetSingleton<PhysicsWorldSingleton>().CollisionWorld;

            var world = state.WorldUnmanaged;
            float dt = math.min(0.05f, SystemAPI.Time.DeltaTime);

            // getting ammount of schools
            var manager = SystemAPI.GetSingleton<SchoolManagerSingleton>();

            schoolQuery = SystemAPI.QueryBuilder().WithAll<SchoolRecord>().Build();
            schoolCount = manager.schoolCount;
            schoolArray = schoolQuery.ToEntityArray(Allocator.Temp);
            
            // [CENTROID-MODE] Static: the centroid keeps its spawn position. Moving: it is recalculated every frame.
            // Set by CentroidModeAuthoring; falls back to CentroidSettings.DefaultMode when the scene has none.
            var centroidMode = SystemAPI.TryGetSingleton<CentroidSettings>(out var centroidSettings) ? centroidSettings.mode : CentroidSettings.DefaultMode;
            bool movingCentroid = centroidMode == CentroidMode.Moving;

            
            state.EntityManager.GetAllUniqueSharedComponents(out NativeList<SemiStaticSchool> uniqueFishComponents, world.UpdateAllocator.ToAllocator);
            foreach (var fishSettings in uniqueFishComponents)
            {
                fishQuery.AddSharedComponentFilter(fishSettings);

                var fishCount = fishQuery.CalculateEntityCount();
                //Default value in shared component filter
                if (fishCount == 0)
                {
                    fishQuery.ResetFilter();
                    continue;
                }

                var fishChunkBaseEntityIndexArray = fishQuery.CalculateBaseEntityIndexArrayAsync(
                world.UpdateAllocator.ToAllocator, state.Dependency,
                out var fishChunkBaseIndexJobHandle);
                
                //Get weights and alpha from the semi-static component
                float couzinDirectionWeight = fishSettings.couzinDirectionWeight;
                float centroidFollowingDirectionWeight = fishSettings.centroidFollowingDirectionWeight;
                float targetFollowingWeight = fishSettings.targetFollowingWeight;
                int minCentroidDistance = fishSettings.minCentroidDistance;
                int maxCentroidDistance = fishSettings.maxCentroidDistance;
                float alpha = fishSettings.alpha;
                float rho = fishSettings.rho;
                float obstacleAvoidance = fishSettings.obstacleAvoidance;
                float normalSpeed = fishSettings.normalSpeed;
                float acceleration = fishSettings.acceleration;
                float rotationSpeed = fishSettings.rotationSpeed;
                float obstacleAvoidRotation = fishSettings.obstacleAvoidRotation;
                float targetFollowing = fishSettings.targetFollowing;
                int schoolID = fishSettings.schoolID;

                //Create an array that contains each entity in this school
                NativeArray<Entity> fishEntities = fishQuery.ToEntityArray(Allocator.TempJob); 

                //Get a list of components of type LocalToWorld (positions and angle of entities), one can lookup a specific component by entity 
                //  ex: fishPositions[entity]
                //ComponentLookup<LocalToWorld> fishPositions = GetComponentLookup<LocalToWorld>(isReadOnly = true);

                //Create arrays where you're going to store the results from jobs
                var couzinDirections = CollectionHelper.CreateNativeArray<CouzinValues, RewindableAllocator>(fishCount, ref world.UpdateAllocator);
                var centroidFollowingDirections = CollectionHelper.CreateNativeArray<float3, RewindableAllocator>(fishCount, ref world.UpdateAllocator);
                
                // fishCountPerSchool :: NativeArray that stores the amount 
                //var fishCountPerSchool = CollectionHelper.CreateNativeArray<int, RewindableAllocator>(schoolCount, ref world.UpdateAllocator); 

                 // [CENTROID-MODE] The centroid buffers and jobs only exist in Moving mode. In Static mode the two job
                // handles stay default (= already complete), so the job chain further down runs unchanged.
                NativeArray<int> fishCountPerSchool = default; // fishCountPerSchool :: NativeArray that stores the amount
                NativeArray<float3> newCentroid = default;
                JobHandle calculateCentroidMeanJobHandle = default;
                JobHandle assignCentroidJobHandle = default;

                if (movingCentroid)
                {
                    fishCountPerSchool = CollectionHelper.CreateNativeArray<int, RewindableAllocator>(schoolCount, ref world.UpdateAllocator);
                    newCentroid = CollectionHelper.CreateNativeArray<float3, RewindableAllocator>(schoolCount, ref world.UpdateAllocator);
    
                for (int i = 0; i < schoolCount; i++)
                {
                    newCentroid[i] = float3.zero;
                    fishCountPerSchool[i] = 0;
                }
            }

                

                var obstacleAvoidanceDirections = CollectionHelper.CreateNativeArray<ObstacleValues, RewindableAllocator>(fishCount, ref world.UpdateAllocator);

                //=====================================================================================
                //HashMap Variables
                //=====================================================================================

                float cellSize = rho;

                var hashMap = new NativeParallelMultiHashMap<int3, int>(fishCount, world.UpdateAllocator.ToAllocator);
                var positions = CollectionHelper.CreateNativeArray<float3, RewindableAllocator>(fishCount, ref world.UpdateAllocator);
                var forwards = CollectionHelper.CreateNativeArray<float3, RewindableAllocator>(fishCount, ref world.UpdateAllocator);


                var buildGridJob = new BuildFishGridJob
                {
                    chunkBaseEntityIndices = fishChunkBaseEntityIndexArray,
                    positions = positions,
                    forwards = forwards,
                    parallelHashMap = hashMap.AsParallelWriter(),
                    cellSize = cellSize,

                };

                var buildGridHandle = buildGridJob.ScheduleParallel(fishQuery, fishChunkBaseIndexJobHandle);

                var checkCollisionsJob = new CheckCollisionsJob
                {
                    chunkBaseEntityIndices = fishChunkBaseEntityIndexArray,
                    collisionWorld = collisionWorld,
                    obstacleAvoidance = obstacleAvoidance,
                    obstacleAvoidanceDirections = obstacleAvoidanceDirections,
                };
                var checkCollisionsHandle = checkCollisionsJob.ScheduleParallel(fishQuery, fishChunkBaseIndexJobHandle);

                if(movingCentroid)
                {
                
                    //Is it alright to name the variables same?
                    var calculateCentroidJob = new CalculateCentroidJob
                    {
                        newCentroid = newCentroid,
                        schoolID = schoolID,
                        fishCountPerSchool = fishCountPerSchool,
                    };
                    var calculateCentroidJobHandle = calculateCentroidJob.Schedule(fishQuery, fishChunkBaseIndexJobHandle);

                    var calculateCentroidMeanJob = new CalculateCentroidMeanJob
                    {
                        newCentroid = newCentroid,
                        schoolID = schoolID,
                        fishCountPerSchool = fishCountPerSchool,

                    };
        
                    calculateCentroidMeanJobHandle = calculateCentroidMeanJob.Schedule(calculateCentroidJobHandle);
                }
                var getCentroidFollowingDirectionJob = new GetCentroidFollowingDirectionJob
                {
                    chunkBaseEntityIndices = fishChunkBaseEntityIndexArray,
                    centroidFollowingDirectionWeight = centroidFollowingDirectionWeight,
                    minCentroidDistance = minCentroidDistance,
                    maxCentroidDistance = maxCentroidDistance,
                    centroidFollowingDirections = centroidFollowingDirections,
                };
                var getCentroidFollowingDirectionJobHandle = getCentroidFollowingDirectionJob.ScheduleParallel(fishQuery, fishChunkBaseIndexJobHandle);

                var getCouzinDirectionJob = new GetCouzinDirectionJob
                {
                    chunkBaseEntityIndices = fishChunkBaseEntityIndexArray,
                    //fishPositions = SystemAPI.GetComponentLookup<LocalToWorld>(true),
                    // fishEntities = fishEntities,
                    // fishCount = fishCount,


                    //============================================================
                    //HashmapVars
                    //============================================================
                    positions = positions,
                    forwards = forwards,
                    cellSize = rho,

                    hashMap = hashMap, //Read only map, so it does not need to be parallel    
                    
                    alpha = alpha,
                    rho = rho,
                    couzinDirections = couzinDirections,
                    couzinDirectionWeight = couzinDirectionWeight,
                };

                //var getCouzinDirectionJobHandle = getCouzinDirectionJob.ScheduleParallel(fishQuery, fishChunkBaseIndexJobHandle);


                //=================================
                //HASHMAP VER
                //====================================
                var getCouzinDirectionJobHandle = getCouzinDirectionJob.ScheduleParallel(fishQuery, buildGridHandle);

                var centroidsBarrierJobHandle = JobHandle.CombineDependencies(calculateCentroidMeanJobHandle, getCentroidFollowingDirectionJobHandle);
                var centroidCouzinBarrierJobHandle = JobHandle.CombineDependencies(centroidsBarrierJobHandle,getCouzinDirectionJobHandle);
                var directionsBarrier = JobHandle.CombineDependencies(centroidCouzinBarrierJobHandle, checkCollisionsHandle);
                
                
                var assignFinalDirectionJob = new AssignFinalDirectionJob
                {
                    chunkBaseEntityIndices = fishChunkBaseEntityIndexArray,
                    couzinDirectionWeight = couzinDirectionWeight,
                    centroidFollowingDirectionWeight = centroidFollowingDirectionWeight,
                    targetFollowingWeight = targetFollowingWeight,
                    couzinDirections = couzinDirections,
                    centroidFollowingDirections = centroidFollowingDirections,
                    deltaTime = dt,
                    rotationSpeed = rotationSpeed,
                    obstacleAvoidRotation = obstacleAvoidRotation,

                    obstacleAvoidance = obstacleAvoidance,
                    obstacleAvoidanceDirections = obstacleAvoidanceDirections,
                };
                var assignFinalDirectionJobHandle = assignFinalDirectionJob.ScheduleParallel(fishQuery, directionsBarrier);

                if (movingCentroid)
                {
                    var assignCentroidJob = new AssignCentroidJob
                    {
                        newCentroid = newCentroid,
                        schoolID = schoolID,
                    };
                    assignCentroidJobHandle = assignCentroidJob.ScheduleParallel(fishQuery, centroidsBarrierJobHandle);
                }
                var assignCentroidFinalDirectionBarrierJobHandle = JobHandle.CombineDependencies(assignCentroidJobHandle, assignFinalDirectionJobHandle);

                state.Dependency = assignCentroidFinalDirectionBarrierJobHandle;

                fishQuery.AddDependency(state.Dependency);
                fishQuery.ResetFilter();

            }
            //state.Dependency.Complete();
            uniqueFishComponents.Dispose();
        }


    //===================================================================================
    //Hashmap Job
    //==================================================================================

    [BurstCompile]
    //This jobs creates the hashmap and initializes the values and arrays to be used on GetCouzinDirectionJob
    partial struct BuildFishGridJob : IJobEntity
        {
            [ReadOnly] public NativeArray<int> chunkBaseEntityIndices;

            //Keep track of this, may cause two threads to write on the same index
            [NativeDisableParallelForRestriction] public NativeArray<float3> positions;
            [NativeDisableParallelForRestriction] public NativeArray<float3> forwards;
            public NativeParallelMultiHashMap<int3, int>.ParallelWriter parallelHashMap;
            public float cellSize;

            //in Local to World passes by reference but ReadOnly 
            void Execute([ChunkIndexInQuery] int chunkIndexInQuery, [EntityIndexInChunk] int entityIndexChunk, in LocalToWorld localToWorld)
            {
                // Populates a hash map, where each bucket contains the indices of all Boids whose positions quantize to the same value for a given cell radius

                int index = chunkBaseEntityIndices[chunkIndexInQuery] + entityIndexChunk;
                float3 pos = localToWorld.Position;
                positions[index] = pos;
                forwards[index] = localToWorld.Forward;

                int3 cell = (int3)math.floor(pos/cellSize);
                // ParallelHashMap.Add() :: Adds the coordinates as the hash key and the index as the value
                parallelHashMap.Add(cell, index);
            }
        }

        //===================================================================================
        //Collisions Job
        //==================================================================================
        [BurstCompile]
        partial struct CheckCollisionsJob : IJobEntity
        {
            [ReadOnly] public NativeArray<int> chunkBaseEntityIndices;
            [ReadOnly] public CollisionWorld collisionWorld;
            [ReadOnly] public float obstacleAvoidance;

            [NativeDisableParallelForRestriction] public NativeArray <ObstacleValues> obstacleAvoidanceDirections;


            void Execute([ChunkIndexInQuery] int chunkIndexInQuery, [EntityIndexInChunk] int entityIndexInChunk, in LocalToWorld localToWorld)
            {
                int entityIndexInQuery = chunkBaseEntityIndices[chunkIndexInQuery] + entityIndexInChunk;

                float3 position = localToWorld.Position;
                //clean forward unaffected by scale
                //float3 forward = math.normalizesafe(localToWorld.Value.c2.xyz);

                float3 surfaceNormal = float3.zero;
                float surfaceDistance = float.MaxValue;
                

                if (obstacleAvoidance > 0f)
                {

                    var input = new PointDistanceInput
                    {
                        Position = position,
                        MaxDistance = obstacleAvoidance,
                        Filter = CollisionFilter.Default,
                    };

                    //Debug.Log($"query returned hit: {collisionWorld.CalculateDistance(input, out DistanceHit hit)}");

                    if (collisionWorld.CalculateDistance(input, out DistanceHit hit))
                    {
                        surfaceNormal = hit.SurfaceNormal;
                        surfaceDistance = hit.Distance;

                        //Debug.Log($"hit ={hit.Distance}");

                    }
                }

                obstacleAvoidanceDirections[entityIndexInQuery] = new ObstacleValues
                {
                    Normal = surfaceNormal,
                    Distance = surfaceDistance,
                };
            }
        }

        // [BurstCompile]
        // partial struct targetFollowingJob: IJobEntity
        // {
        //     [ReadOnly] public NativeArray<int> chunkBaseEntityIndices;
        //     [ReadOnly] public NativeArray<float3> positions;
        //     [ReadOnly] public NativeArray<float3> targetPositions;
        //     [ReadOnly] public float targetFollowing;
        //     void Execute ([ChunkIndexInQuery] int chunkIndexInQuery, [EntityIndexInChunk] int entityIndexInChunk, in LocalToWorld localToWorld)
        //     {
        //         int curIndex = chunkBaseEntityIndices[chunkIndexInQuery] + entityIndexInChunk;
        //         float3 position = localToWorld.Position;
                
        //     }
        // }



        //TODO :: define calcuate distance from centroid job
        //Calculate distance from centroid and update the goToCentroid variable if need be (Too close, just right or too far)
        [BurstCompile]
        partial struct GetCentroidFollowingDirectionJob : IJobEntity
        {
            [ReadOnly] public NativeArray<int> chunkBaseEntityIndices;
            [ReadOnly] public float centroidFollowingDirectionWeight;
            [ReadOnly] public int minCentroidDistance;
            [ReadOnly] public int maxCentroidDistance;

            [NativeDisableParallelForRestriction] public NativeArray<float3> centroidFollowingDirections;

            //in LocalToWorld localToWorld :: Access the LocalToWorld component as a read only value
            //ref Fish fish :: Access to the Fish component as read and write value
            void Execute([ChunkIndexInQuery] int chunkIndexInQuery, [EntityIndexInChunk] int entityIndexInChunk, in LocalToWorld localToWorld, in DynamicSchool dynamicSchool, ref Fish fish)
            {
                int entityIndexInQuery = chunkBaseEntityIndices[chunkIndexInQuery] + entityIndexInChunk;
                float3 position = localToWorld.Position;
                float3 centroid = dynamicSchool.centroid;
                bool goToCentroid = fish.goToCentroid; //Does this change the entity?
                float3 centroidFollowingDirection = float3.zero;
                
                if (centroidFollowingDirectionWeight > 0)
                {
                    if (math.length(centroid - position) > maxCentroidDistance)
                    {
                        goToCentroid = true;
                        centroidFollowingDirection = math.normalizesafe(centroid - position);
                    }
                    else if (goToCentroid && math.length(centroid - position) > minCentroidDistance)
                    {
                        centroidFollowingDirection = math.normalizesafe(centroid - position);
                    }
                    else
                    {
                        fish.goToCentroid = false;
                    }
                }
                
                /*
                if (entityIndexInQuery == 0)
                {
                        Debug.LogFormat("Fish 1 -> goToCentroid:{0}, Position: {1}, CentroidFollowingDirection {2}", 
                        fish.goToCentroid,
                        position,
                        centroidFollowingDirection);
                }
                */

                centroidFollowingDirections[entityIndexInQuery] = centroidFollowingDirection;
            }      
        }
        //TODO :: define seperation and allignment job
        //  Calculate the vectors for the seperation and allignment job
        [BurstCompile]
        partial struct GetCouzinDirectionJob : IJobEntity
        {
            //=================================================================================================================================
            //NEW IMPLEMENTATION WITH SPATIAL HASH GRID
            //=================================================================================================================================

            [ReadOnly] public NativeArray<int> chunkBaseEntityIndices;
            [ReadOnly] public NativeArray<float3> positions;
            [ReadOnly] public NativeArray<float3> forwards;
            [ReadOnly] public NativeParallelMultiHashMap<int3, int> hashMap;

            [ReadOnly] public float cellSize;
            [ReadOnly] public float alpha;
            [ReadOnly] public float rho;
            [ReadOnly] public float couzinDirectionWeight;
            [NativeDisableParallelForRestriction] public NativeArray<CouzinValues> couzinDirections;

            void Execute([ChunkIndexInQuery] int chunkIndexInQuery, [EntityIndexInChunk] int entityIndexChunk, in LocalToWorld localToWorld)
            {
                int curIndex = chunkBaseEntityIndices[chunkIndexInQuery] + entityIndexChunk;
                if (couzinDirectionWeight <= 0) return;

                float3 position = positions[curIndex];

                //The base cell is the cell the fish is currently in
                int3 baseCell = (int3)math.floor(position / cellSize);

                float3 seperation = float3.zero;
                float3 allignment = float3.zero;
                float3 v = float3.zero;
                int separationCount = 0, allignmentCount = 0;

                //This external loops iterates over a 3x3x3 cell radius around the base cell
                for (int x = -1; x<= 1; x++)
                for (int y = -1; y<= 1; y++)
                for (int z = -1; z<= 1; z++)
                {
                    int3 cell = baseCell + new int3 (x,y,z);

                    //Check if anything is on the cell. if yes continue
                    if (!hashMap.TryGetFirstValue(cell, out int other, out var it)) continue;

                    //For each cell: Lookup a neighbor and calculate the distance until no more neighbors are found 
                    do
                    {
                        if (other==curIndex) continue;
                        float3 offset = positions[other] - position;

                        //Straight line between self and neighbor
                        float d = math.length(offset);
                        if (d < alpha)
                        {
                            seperation += offset /d;
                            separationCount++;
                            
                        }
                        else if (d < rho)
                        {
                            allignment += offset / d;
                            v += forwards[other];
                            allignmentCount++;
                        }
                            
                    }while (hashMap.TryGetNextValue(out other, ref it));
                }

                // Debug.LogFormat("Fish 1 -> Seperation: {0}, Allignment: {1}", 
                //                 seperation,
                //                 allignment);

                seperation = -seperation;
                allignment += v;
                if (separationCount > 0)
                {
                    seperation /= math.length(seperation);
                    //Debug.LogFormat("seperation", seperation);
                }
                if (allignmentCount > 0)
                {
                    allignment /= math.length(allignment);
                }

                couzinDirections[curIndex] = new CouzinValues
                {
                    Seperation = seperation,
                    Allignment = allignment,
                };
            }



           
        }

        // TODO :: Define the Job to Calculate the new position of each fish
        // Calculate the final direction for each fish and add to the new centroid calculation base on this
        // TODO :: Maybe add delta time to calculating the new position
        [BurstCompile]
        partial struct AssignFinalDirectionJob : IJobEntity
        {
            [ReadOnly] public NativeArray<int> chunkBaseEntityIndices;
            [ReadOnly] public float couzinDirectionWeight;
            [ReadOnly] public float centroidFollowingDirectionWeight;
            [ReadOnly] public float targetFollowingWeight;
            
            [ReadOnly] public NativeArray<CouzinValues> couzinDirections;
            [ReadOnly] public NativeArray<float3> centroidFollowingDirections;

            [ReadOnly] public float deltaTime;
            [ReadOnly] public float rotationSpeed;
            [ReadOnly] public float obstacleAvoidRotation;


            [ReadOnly] public float obstacleAvoidance;
            [ReadOnly] public NativeArray<ObstacleValues> obstacleAvoidanceDirections;
            

            void Execute([ChunkIndexInQuery] int chunkIndexInQuery, [EntityIndexInChunk] int entityIndexInChunk,ref Fish fish, ref LocalToWorld localToWorld)
            {
                int curFishIndex = chunkBaseEntityIndices[chunkIndexInQuery] + entityIndexInChunk;

                ObstacleValues avoidObstacle = obstacleAvoidanceDirections[curFishIndex];

                float3 avoidDirection = math.normalizesafe(avoidObstacle.Normal);

                bool obstacleDetected = avoidObstacle.Distance < obstacleAvoidance;
                
                //read position
                float3 curPosition = localToWorld.Position;

                //clean forward unaffected by scale
                float3 forward = math.normalizesafe(localToWorld.Value.c2.xyz);


                // Extract baked scale once
                float4x4 existing = localToWorld.Value;
                float3 bakedScale = new float3(
                    math.length(existing.c0.xyz),
                    math.length(existing.c1.xyz),
                    math.length(existing.c2.xyz));


                float3 couzinDirection = float3.zero;
                float3 preferredDirection;
                //float3 steeredDirection;

                
                if (couzinDirections[curFishIndex].Seperation.Equals(float3.zero) != true)
                {
                    couzinDirection = couzinDirections[curFishIndex].Seperation;
                }
                else if (couzinDirections[curFishIndex].Allignment.Equals(float3.zero) != true)
                {
                    couzinDirection = couzinDirections[curFishIndex].Allignment;
                }
                

                //couzinDirection = couzinDirections[curFishIndex].Seperation;


                preferredDirection = couzinDirection * couzinDirectionWeight
                                     + centroidFollowingDirections[curFishIndex] * centroidFollowingDirectionWeight;

                //if the obstacle is within obstacle avoidance distance, steer away, otherwise go to preffered direction. This creates a hard avoid
                // steeredDirection = math.select(preferredDirection, avoidObstacle.Normal, avoidObstacle.Distance < obstacleAvoidance);

                //The code below implements obstacle avoidance as a "soft avoidance"
                //obstacles are taken intop account in the sum that decides directions
                //but unless the obstacleAvoidance is big enough, fishes still go trhotugh the walls
                // preferredDirection = couzinDirection * couzinDirectionWeight
                //                     + centroidFollowingDirections[curFishIndex] * centroidFollowingDirectionWeight
                //                     + obstacleAvoidanceDirections[curFishIndex] * obstacleAvoidance;
                
                bool was_zero = false;
                if (preferredDirection.Equals(float3.zero))
                {
                    preferredDirection = forward;
                    was_zero = true;
                }
                else
                {
                    preferredDirection = math.normalizesafe(preferredDirection);
                }
                
                
                //preferredDirection /= math.length(preferredDirection);
                /*
                // Actualizar la rapidez
                currentSpeed = Mathf.Lerp(currentSpeed, speed, schoolController.acceleration * Time.deltaTime);

                // Actualizar la rotacion
                Vector3 delayDirection = Vector3.Lerp(transform.forward, direction, schoolController.rotationSpeed * Time.deltaTime);
                transform.LookAt(transform.position + delayDirection);

                // Calcula la nueva posicion
                transform.position += currentSpeed * Time.deltaTime * transform.forward;
                */
                
                //This doesn't count because the speed variable isnt being calculated because there isn't anything that affects it yet (predators, obstacles, etc...)
                //fish.currentSpeed = Mathf.Lerp(fish.currentSpeed, speed, 1f * deltaTime);

                //float3 delayDirection = math.lerp(forward, preferredDirection,rotationSpeed * deltaTime);
                float3 finalDirection = float3.zero;

                 // random generator
                float noiseMagnitud = 1.0f;
                long milliseconds = DateTime.Now.Ticks / TimeSpan.TicksPerMillisecond;
                uint seed = (uint) (math.hash(curPosition) * milliseconds);
                Random myRandom = new Unity.Mathematics.Random(seed);
                float3 noise = new float3(myRandom.NextFloat(-noiseMagnitud, noiseMagnitud), myRandom.NextFloat(-noiseMagnitud, noiseMagnitud), myRandom.NextFloat(-noiseMagnitud, noiseMagnitud));

                if (obstacleDetected) 
                {
                    finalDirection = math.lerp(forward, avoidDirection, obstacleAvoidRotation * deltaTime);
                }
                else if (!was_zero)
                {
                    finalDirection = math.lerp(forward, preferredDirection + noise ,rotationSpeed * deltaTime);
                    //Debug.Log("1. Me alineo");
                }
                else
                {
                    //finalDirection = math.lerp(forward, forward + noise, rotationSpeed * obstacleAvoidRotation * deltaTime);
                    finalDirection += noise * deltaTime;
                    //Debug.Log("1. Merodeo");
                }

                //float3 delayDirection = math.lerp(forward, steeredDirection,rotationSpeed * deltaTime);


                finalDirection = math.normalizesafe(finalDirection);

                // New position: clean unit forward, scaled by speed
                float3 newPosition = curPosition + fish.currentSpeed * forward;

                localToWorld = new LocalToWorld
                {
                    Value = float4x4.TRS(
                        newPosition,
                        quaternion.LookRotationSafe(finalDirection, math.up()),
                        bakedScale)
                };
            }
        }

        // [CENTROID-MODE] CalculateCentroidJob, CalculateCentroidMeanJob and AssignCentroidJob are only scheduled
        // in Moving mode (see CentroidSettings / CentroidModeAuthoring).        //  Remember to do centroid/fishCount after finishing this job
        [BurstCompile]
        partial struct CalculateCentroidJob : IJobEntity
        {
            public NativeArray<float3> newCentroid;
            [ReadOnly] public int schoolID;
            public NativeArray<int> fishCountPerSchool;

            void Execute(in LocalToWorld localToWorld)
            {
                if (schoolID < newCentroid.Length)
                {
                    newCentroid[schoolID] = newCentroid[schoolID] + localToWorld.Position;
                    fishCountPerSchool[schoolID]++;
                }
                else
                {
                    Debug.Log(FixedString.Format("ID {0} out of range {1}", schoolID, newCentroid.Length));
                }
            }
        }

        [BurstCompile]
        partial struct CalculateCentroidMeanJob : IJob
        {
            public NativeArray<float3> newCentroid;
            [ReadOnly] public int schoolID;
            [ReadOnly] public NativeArray<int> fishCountPerSchool;

            public void Execute ()
            {
                newCentroid[schoolID] = newCentroid[schoolID] / (float) fishCountPerSchool[schoolID];
            }
        }
        //TODO :: Put new Centroid Job
        [BurstCompile]
        partial struct AssignCentroidJob : IJobEntity
        {
            [ReadOnly] public NativeArray<float3> newCentroid;
            [ReadOnly] public int schoolID;

            void Execute(ref DynamicSchool dynamicSchool)
            {
                dynamicSchool.centroid = newCentroid[schoolID];
                //Debug.Log(FixedString.Format("Centroid: ({0}, {1}, {2})", dynamicSchool.centroid.x, dynamicSchool.centroid.y, dynamicSchool.centroid.z));
            }
        }

        struct CouzinValues
        {
            public float3 Seperation;
            public float3 Allignment;
        }

        struct ObstacleValues
        {
            public float3 Normal;
            public float Distance;
        }
    }
}
