using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine.Profiling;

//These are used to enable test things like Debug.Log()
using UnityEngine;
using Unity.Rendering;

//Summary :: Once the SchoolSpawner controller entity updates, it spawns its corresponding fish,
//  afterwards, this entity is deleted so that it doesn't spawn again
namespace DCR2
{
    // RequireMatcingQueriesForUpdates :: Skips the OnUpdate system if there are no entities found in the EntityQueries that you do
    //  Basically, this doens't run OnUpdate until there are entities that match the quesries done in this system (Until we've defined our entity spawner)
    [RequireMatchingQueriesForUpdate]
    [BurstCompile]
    public partial struct SchoolSpawnSystem : ISystem
    {
        public bool alreadySpawned;
        public void OnCreate(ref SystemState state)
        {
            alreadySpawned = false;
        }
        public void OnUpdate(ref SystemState state)
        {
            //ecb (Entity Command Buffer): This buffer acts as a handle to the EntityManager, the EntityManager can create or remove entities; add, change or remove copmonents.
            //  The problem with doing these types of command in a for loop is that these commands can affect the structure of the list we're iterating, if we change it while iterating we might get some bugs
            //  Or it might take longer to do than doing it after the for loop is done.
            //Allocator.Temp: Memory is allocated to this value for a temporary amount of time, around 4 frames of time.
            //world :: This is the scene that we're accessing with all its entities(?)
            //  Unmanaged :: Unmanaged components are the ones that are used most of the time
            //         unike managed components, unmanaged components can be used for  brst compoiling and for jobs
            //testSpawnComponents :: This has the required elements for looking up the values of component of a specific type on an entity
            var localToWorldLookup = SystemAPI.GetComponentLookup<LocalToWorld>();
            var ecb = new EntityCommandBuffer(Allocator.Temp);
            var world = state.World.Unmanaged;
            var testSpawnComponents = SystemAPI.GetComponentLookup<TestSpawn>();

            var centroidSpawnComponents = SystemAPI.GetComponentLookup<centroidGizmo>();


            // check if fish has already been spawned
            if (alreadySpawned)
            {
                // ecb.AddComponent<Disabled>(entity);
                Debug.Log("Spawn stopped");
                return;
            }
            else
            {
                alreadySpawned = true;
            }

            var managerEntity = SystemAPI.GetSingletonEntity<SchoolManagerSingleton>();
            var manager = SystemAPI.GetComponentRW<SchoolManagerSingleton>(managerEntity);
            // This assures that the bottom code only runs once

            //Testing
            //var gizmoComponents = SystemAPI.GetComponentLookup<Gizmo>();

            //RefRO: Read only these components
            //.WithEntityAccess(): Give direct access to these entities
            //Searches for the all the entities that contain the BoidSchool and LocalToWorld Components, and also returns the entity ID fo each one 
            foreach (var (school, schoolLocalToWorld, entity) in
                     SystemAPI.Query<RefRW<SchoolSpawn>, RefRO<LocalToWorld>>()
                         .WithEntityAccess())
            {
                /*NativeArray<ComponentType> componentTypes = state.EntityManager.GetComponentTypes(school.ValueRO.schoolPrefab, Allocator.Temp);
                for (int i = 0; i < componentTypes.Length; i++)
                {
                    Debug.LogFormat("Component #{0} of gameObject: {1}", i, componentTypes[i]);
                    if (i == 18)
                    {
                        //Because its a shared component you need to use the GetSharedComponentManaged function instead of simply GetComponent function
                        Debug.LogFormat("Mesh Array: {0}", state.EntityManager.GetSharedComponentManaged<RenderMeshArray>(school.ValueRO.schoolPrefab).ComputeHash128());
                    }
                }*/
                //List<ComponentType> componentTypes = EntityManager.GetComponentTypes(school.ValueRO.schoolPrefab, RewindableAllocator);
                //Checks 
                if (testSpawnComponents.HasComponent(entity))
                {
                    Debug.Log("Test Spawn");
                    return;
                }
                if (entity.Index == 204)
                {
                    //Debug.Log("Getting out of loop");
                    ecb.DestroyEntity(entity);
                    return;
                }
                Debug.Log("Normal Spawn");
                
                

                float4x4 matrix = schoolLocalToWorld.ValueRO.Value;
                float3 translation = matrix.c3.xyz;
                quaternion rotation = new quaternion(matrix);
                float3 scale = new float3(math.length(matrix.c0.xyz), math.length(matrix.c1.xyz), math.length(matrix.c2.xyz));
                /*
                Debug.LogFormat("School: {0}, SchoolLocalToWorld {1}, Entity: {2}", school.ValueRO, schoolLocalToWorld.ValueRO, entity);
                Debug.LogFormat("School -> SpawnRadius: {0}, SpawnCount: {1} :: LocalToWorld -> Position: {2}, Rotation: {3}, Scale: {4}, InstanceID: {5}",
                    school.ValueRO.spawnRadius,
                    school.ValueRO.spawnCount,
                    translation,
                    rotation,
                    scale,
                    school.ValueRO.schoolPrefab);
                */

                var centroidQuery = SystemAPI.QueryBuilder().WithAll<centroidGizmo>().WithAll<LocalToWorld>().Build();
                if (centroidQuery.CalculateEntityCount() > 0)
                {
                    Debug.Log("Instantiate Gizmo");
                    NativeArray<Entity> centroidEntityArray = centroidQuery.ToEntityArray(Allocator.TempJob);

                    state.EntityManager.Instantiate(centroidSpawnComponents[centroidEntityArray[0]].centroidPrefab);
                    Debug.Log("Instantiate Gizmo2");
                }
                
                //CreateNativeArray<T>(NativeArray<T> array, AllocatorManager.AllocatorHandle allocator)
                //  This creates a copy of the other native array with the allocator
                //  so it returns a List of the amount of individuals for each school
                //      Allocator is what lets us know how long that memory should last
                //          world.UpdateAllocator: Do not need to be explicitly disposed, all alocations made here last around two full world updates
                //Rewindable Allocator :: dynamic memory, doubles block of memory it can use 
                //Define boidsEntities as an array with boidSchool.ValueRO.Count amount of spaces in the array, right now its an empty array.

                var schoolEntities =
                    CollectionHelper.CreateNativeArray<Entity, RewindableAllocator>(school.ValueRO.spawnCount,
                        ref world.UpdateAllocator);

                //Creates clones of the boidSchool Prefabs and stores them into the boidEntities array
                //  Note: boidSchool has prefabs for the fish that it spawns, the prefabs are of boids type
                state.EntityManager.Instantiate(school.ValueRO.schoolPrefab, schoolEntities);

                // Instantiate the SetBoidLocalToWorld job
                //  This job moves the fish entities in boidEntities into random positions
                int spawnSeed = UnityEngine.Random.Range(1, int.MaxValue); // new value every run and every spawner
                var SetSchoolLocalToWorldJob = new SetSchoolLocalToWorld
                {
                    LocalToWorldFromEntity = localToWorldLookup,
                    Entities = schoolEntities,
                    Center = schoolLocalToWorld.ValueRO.Position,
                    Radius = school.ValueRO.spawnRadius,
                    schoolID = school.ValueRO.schoolID,
                    seed = (uint)spawnSeed,
                };

                //Schuedule:: Schedule job
                //  1: Number of iterations in the job
                //  2: Job batch size
                //  3: Define that you put it in the state.Dependency queue(kinda), basically, if you have another job in there beforehand then it does that job first and then this one
                //      so its kind of like a queue for jobs
                
                //Debug.LogFormat("School spawn count: {0}", school.ValueRO.spawnCount);
                
                state.Dependency = SetSchoolLocalToWorldJob.Schedule(school.ValueRO.spawnCount, 64, state.Dependency);
                
                //state.Dependency.Complete() :: waits for all jobs to complete in order to go to th next line
                state.Dependency.Complete();

                // [FROZEN-SCHOOLS] Pin every new fish's DynamicSchool centroid to the spawn point, once.
                // FishSystem no longer recalculates centroids, so this is the value the school keeps for the whole run
                // (the same point SchoolRecord.centroid is given below).
                for (int i = 0; i < schoolEntities.Length; i++)
                {
                    var dynamicSchool = state.EntityManager.GetComponentData<DynamicSchool>(schoolEntities[i]);
                    dynamicSchool.centroid = translation;
                    ecb.SetComponent(schoolEntities[i], dynamicSchool);
                }


                // create persistent school-data entity School Record
                int schoolID = school.ValueRO.schoolID;
                var schoolDataEntity = ecb.CreateEntity();
                ecb.AddComponent(schoolDataEntity, new SchoolRecord
                {
                    schoolID = schoolID,
                    centroid = schoolLocalToWorld.ValueRO.Position,
                    memberCount = school.ValueRO.spawnCount,
                });

                // Fill its member buffer with every fish we just spawned
                var memberBuffer = ecb.AddBuffer<SchoolMemberElement>(schoolDataEntity);
                for (int i = 0; i < schoolEntities.Length; i++)
                {
                    memberBuffer.Add(new SchoolMemberElement { FishEntity = schoolEntities[i] });
                }

                manager.ValueRW.schoolCount++;
                if (schoolID >= manager.ValueRW.nextSchoolID)
                {
                    manager.ValueRW.nextSchoolID = schoolID + 1;
                }

                //puts the Deletes the the entity command into a queue
                //ecb.DestroyEntity(entity);
                
                
            }

            //Deletes the entity ID's after the for loop is done
            ecb.Playback(state.EntityManager);
            ecb.Dispose();
        }
    }
    
    [BurstCompile]
    struct SetSchoolLocalToWorld : IJobParallelFor
    {
        //[NativeDisableContainerSafetyRestriction] :: This disables safety checks on the system, gives you errors if it finds some
        // If the game has an error the game just crashes
        //[NativeDisableParallelForRestriction] :: In the same way this one disables safety checks for parralel processing
        [NativeDisableContainerSafetyRestriction] [NativeDisableParallelForRestriction]
        
        // Looks up the LocalToWorld component in the LocalToWorldFromEntity entity
        public ComponentLookup<LocalToWorld> LocalToWorldFromEntity;

        // Entities :: Array of the school prefab
        // Center :: center of where the fish are going to spawn
        // Radius :: Spawn radius
        public NativeArray<Entity> Entities;
        public float3 Center;
        public float Radius;
        public int schoolID;
        public uint seed;

        // Execute :: Built in function for jobs which is looped for each value in the school List
        public void Execute(int i)
        {
            var entity = Entities[i];
            // spawn seed + index -> independent random stream per fish; "| 1u" because Random rejects a seed of 0
            var random = new Unity.Mathematics.Random(math.hash(new uint2(seed, (uint)i)) | 1u);
            var randDir = math.normalizesafe(random.NextFloat3() - new float3(0.5f, 0.5f, 0.5f));
            // entity :: the entity we want to spawn
            // random :: We use this vairable to create a random seed
            // dir :: create a random direction
            // pos :: create a random position
            // localToWorld :: Define the position and direction into the world coordinates
            // Define the random position and direction of each fish spawned beforehand. 
            // Old position: component-wise product of two directions, which bunched fish near the center.
            // Replaced by the uniform point-in-sphere below (cube root keeps the density even out to Radius).
            // var randPos = Radius * math.normalizesafe(random.NextFloat3() - new float3(0.5f, 0.5f, 0.5f));
            // var pos = Center + (randDir * randPos);
            var pos = Center + random.NextFloat3Direction() * (Radius * math.pow(random.NextFloat(), 1f / 3f));


            // Read the existing baked matrix to extract its scale
            float4x4 existing = LocalToWorldFromEntity[entity].Value;
            float3 bakedScale = new float3(
                math.length(existing.c0.xyz),
                math.length(existing.c1.xyz),
                math.length(existing.c2.xyz));


            var localToWorld = new LocalToWorld
            {
                Value = float4x4.TRS(pos, quaternion.LookRotationSafe(randDir, math.up()), bakedScale)
            };
            LocalToWorldFromEntity[entity] = localToWorld;
            //Debug.Log(FixedString.Format("Position Spawn: ({0}. {1}, {2})", LocalToWorldFromEntity[entity].Position.x, LocalToWorldFromEntity[entity].Position.y, LocalToWorldFromEntity[entity].Position.z));
        }
    }
}