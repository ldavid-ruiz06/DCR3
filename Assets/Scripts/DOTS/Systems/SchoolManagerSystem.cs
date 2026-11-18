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
    // gets attribute from SchoolSpawner to have "static" access to it at all time
    [RequireMatchingQueriesForUpdate]
    [UpdateAfter(typeof(FishSystem))] // needs up-to-date centroids/positions from this frame

    // [FROZEN-SCHOOLS] Split, merge and the SchoolRecord centroid refresh are commented out, so fish never change
    // school and centroids stay where they spawned. Search for FROZEN-SCHOOLS to switch them back on.
    public partial struct SchoolManagerSystem : ISystem
    {
        [BurstCompile]

        public void OnUpdate(ref SystemState state)
        {
            // make sure singleton exists before running anything
            if (!SystemAPI.HasSingleton<SchoolManagerSingleton>()) return;

            
            // Managers and EntityCommandBuffer
            var manager = SystemAPI.GetSingleton<SchoolManagerSingleton>();
            var managerEntity = SystemAPI.GetSingletonEntity<SchoolManagerSingleton>();
            var managerRW = SystemAPI.GetComponentRW<SchoolManagerSingleton>(managerEntity);
            var ecb = new EntityCommandBuffer(Allocator.Temp);
            
            // set count of school and next free id
            manager.schoolCount = SystemAPI.QueryBuilder().WithAll<SchoolRecord>().Build().CalculateEntityCount();
            manager.nextSchoolID = manager.schoolCount;
            

            // set to ensure that two schools arent splitting and merging in the same frame
            var modifiedSchools = new NativeParallelHashSet<int>(manager.schoolCount, Allocator.TempJob);

            // Building MultiHashMap
            // key: Fish.schoolID (int) -> SchoolRecord (Entity)
            var schoolMap = new NativeHashMap<int, SchoolRecord>(manager.schoolCount, Allocator.TempJob);
            var schoolEntityMap = new NativeHashMap<int, Entity>(manager.schoolCount, Allocator.TempJob);
            var schoolRecordQuery = SystemAPI.QueryBuilder().WithAll<SchoolRecord>().Build();
            var schoolRecordArray = schoolRecordQuery.ToEntityArray(Allocator.Temp);
            // TODO: Turn this into a job
            foreach(var schoolEntity in schoolRecordArray)
            {
                var schoolComponent = SystemAPI.GetComponent<SchoolRecord>(schoolEntity);
                schoolMap.Add(schoolComponent.schoolID, schoolComponent);
                schoolEntityMap.Add(schoolComponent.schoolID, schoolEntity);
            }


            // var populateHashMapJob = new PopulateHashMapJob
            // {
            //     schoolMap = schoolMap.AsParallelWriter(),
            // }; 
            // var populateHashMapJobHandler = populateHashMapJob.Schedule(state.Dependency);

            // * SPLIT SYSTEM
            // check for stray fish
            float splitDistance = manager.splitDistance; // minimun distance for fish to abandon the school
            var straySplitRequestQueue = new NativeQueue<StraySplitRequest>(Allocator.TempJob); // we use a queue so we can easily add and remove elements
            var detectStrayJob = new DetectStrayFishJob
            {
                strayDistance = splitDistance,
                strayRequestWriter = straySplitRequestQueue.AsParallelWriter(),
                schoolMap = schoolMap,
                schoolEntityMap = schoolEntityMap,
            };

            var detectStrayJobHandler = detectStrayJob.ScheduleParallel(state.Dependency);
            state.Dependency = detectStrayJobHandler;
            state.Dependency.Complete();


            // if theres fish in the queue, split into new school
            while (straySplitRequestQueue.TryDequeue(out StraySplitRequest request))
            {
                SplitFishIntoNewSchool(ref state, ecb, request, ref managerRW.ValueRW, ref modifiedSchools, ref schoolEntityMap);
            }
            straySplitRequestQueue.Dispose();
            
            
            // control if centroid moves or stays static
            var centroidMode = SystemAPI.TryGetSingleton<CentroidSettings>(out var centroidSettings) ? centroidSettings.mode : CentroidSettings.DefaultMode;
            if (centroidMode == CentroidMode.Moving)
            {
                // update schoolRecord.centroid to the actual centroid
                foreach (var (schoolRecord, memberBuffer) in
                             SystemAPI.Query<RefRW<SchoolRecord>, DynamicBuffer<SchoolMemberElement>>())
                {
                    if (memberBuffer.Length == 0)
                    {
                        continue; // handled separately by the empty-school cleanup
                    }
                    Entity anyFish = memberBuffer[0].FishEntity;
                    if (!state.EntityManager.Exists(anyFish))
                    {
                        continue; // safety guard
                    }

                    var dynamicSchool = state.EntityManager.GetComponentData<DynamicSchool>(anyFish);
                    schoolRecord.ValueRW.centroid = dynamicSchool.centroid;
                }
            }



            // * MERGING SYSTEM
            // check if there are more than one school
            if (manager.schoolCount < 2)
            {
                // there's only one school, so apply changes and skip to the next frame
                ecb.Playback(state.EntityManager);


                // DEBUG
                var schoolRecords1 = SystemAPI.QueryBuilder().WithAll<SchoolRecord>().Build().ToComponentDataArray<SchoolRecord>(Allocator.TempJob);
                foreach (var schoolComponent in schoolRecords1)
                {
                    Debug.Log(FixedString.Format("School #{0} has {1} fish", schoolComponent.schoolID, schoolComponent.memberCount));
                }
                return;
            }

            // setting necessary variables
            float mergeDistance = manager.mergeDistance; // max distance between centroids for merging
            var schoolQuery = SystemAPI.QueryBuilder().WithAll<SchoolRecord>().Build();
            var schoolEntities = schoolQuery.ToEntityArray(Allocator.TempJob);
            var schoolRecords = schoolQuery.ToComponentDataArray<SchoolRecord>(Allocator.TempJob);
            var mergeRequestQueue = new NativeQueue<MergeSchoolRequest>(Allocator.TempJob);


            // make sure that all RecordSchool have the correct values of the centroids

            foreach (var (schoolRecord, memberBuffer) in
                             SystemAPI.Query<RefRW<SchoolRecord>, DynamicBuffer<SchoolMemberElement>>())
                {
                    if (memberBuffer.Length == 0) 
                    {
                        continue; // handled separately by the empty-school cleanup
                    }
                    Entity anyFish = memberBuffer[0].FishEntity;
                    if (!state.EntityManager.Exists(anyFish))
                    {
                        continue; // safety guard
                    } 

                    var dynamicSchool = state.EntityManager.GetComponentData<DynamicSchool>(anyFish);
                    schoolRecord.ValueRW.centroid = dynamicSchool.centroid;
                }


            var alreadyMerged = new NativeHashSet<int>(schoolEntities.Length, Allocator.Temp);
            var detectMergingSchoolJob = new DetectMergingSchoolJob
            { 
                mergeDistance = mergeDistance,
                schoolEntities = schoolEntities,
                mergeRequestQueue = mergeRequestQueue.AsParallelWriter(),
                schoolRecords = schoolRecords,
            };
            var detectMergingSchoolJobHandler = detectMergingSchoolJob.Schedule(schoolEntities.Length, 64, state.Dependency);
            state.Dependency = detectMergingSchoolJobHandler;
            state.Dependency.Complete();
            

            // from this point onward, it is assumed schools are close enough to merge
            while (mergeRequestQueue.TryDequeue(out MergeSchoolRequest request))
            {
                MergeSchools(ref state, ecb, ref manager, request, ref schoolEntities, schoolRecords, ref alreadyMerged, ref modifiedSchools);
            }

            // free memory than wont be used anymore
            mergeRequestQueue.Dispose();
            alreadyMerged.Dispose();
            modifiedSchools.Dispose();
            schoolMap.Dispose(); // disposing school map as it wont be used anymore

            // apply changes
            Debug.Log(FixedString.Format("Amount of schools: {0}", manager.schoolCount));
            ecb.Playback(state.EntityManager);
            ecb.Dispose();


            // DEBUGGING: making sure the memberCount is fixed
            schoolRecords = SystemAPI.QueryBuilder().WithAll<SchoolRecord>().Build().ToComponentDataArray<SchoolRecord>(Allocator.TempJob);
            foreach (var schoolComponent in schoolRecords)
            {
                Debug.Log(FixedString.Format("School #{0} has {1} fish", schoolComponent.schoolID, schoolComponent.memberCount));
            }
        }

        // jobs 
        partial struct DetectStrayFishJob: IJobEntity
        {
            [ReadOnly] public float strayDistance;
            public NativeQueue<StraySplitRequest>.ParallelWriter strayRequestWriter; // start as an empty queue
            public SemiStaticSchool oldSchool;
            [ReadOnly] public NativeHashMap<int, SchoolRecord> schoolMap;
            [ReadOnly] public NativeHashMap<int, Entity> schoolEntityMap;

            
            
            void Execute(Entity entity, in LocalToWorld localToWorld, in DynamicSchool dynamicSchool, in SemiStaticSchool semiStaticSchool)
            {
                // get distance from fish to school centroid
                float distanceFromCentroid = math.distance(localToWorld.Position, dynamicSchool.centroid);
                
                
                // if fish is too far, add to the queue
                if (distanceFromCentroid > strayDistance)
                {
                    int schoolID = semiStaticSchool.schoolID;
                    var schoolComponent = GetSchoolRecordComponent(schoolID, ref schoolMap);
                    var schoolEntity = GetSchoolRecordEntity(schoolID, ref schoolEntityMap);

                    strayRequestWriter.Enqueue(new StraySplitRequest
                    {
                        fishEntity = entity,
                        fishPosition = localToWorld.Position,
                        oldSchoolSettings = oldSchool, // copy of the blittable shared-component value
                        oldSchoolRecord = schoolComponent,
                    });
                }
            }
        }

        partial struct DetectMergingSchoolJob: IJobParallelFor
        {
            [ReadOnly] public float mergeDistance;
            [ReadOnly] public NativeArray<Entity> schoolEntities;
            public NativeQueue<MergeSchoolRequest>.ParallelWriter mergeRequestQueue;
            [ReadOnly] public NativeArray<SchoolRecord> schoolRecords;
            
            // // private vars
            public int amountOfCentroid;

            public void Execute(int i)
            {
                amountOfCentroid = schoolEntities.Length;
                for (int j = i + 1; j < amountOfCentroid; j++)
                {
                    // calculate distance between centroids
                    float distance = math.distance(schoolRecords[i].centroid, schoolRecords[j].centroid);
                    if (distance > mergeDistance) continue;

                    var request = new MergeSchoolRequest
                    {
                        i = i,
                        j = j,
                    };

                    // request merge request
                    mergeRequestQueue.Enqueue(request);
                }
                
            }
            
        }

        // This struct records the information of the fish that have strayed to far from 
        // the school's centroid and are now queue to split
        partial struct StraySplitRequest
        {
            public Entity fishEntity;
            public float3 fishPosition;
            public SemiStaticSchool oldSchoolSettings;
            public SchoolRecord oldSchoolRecord;
            
        }

        // This struck record the information of the schools that are merging into a single one
        partial struct MergeSchoolRequest
        {
            public int i; // receiving school
            public int j; // deleting school
        }
        // partial struct PopulateHashMapJob: IJobEntity
        // {
        //     [WriteOnly] 
        //     public NativeParallelMultiHashMap<int, Entity>.ParallelWriter schoolMap;

        //     public void Execute(Entity entity, in SchoolRecord schoolRecord)
        //     {
        //         schoolMap.Add(schoolRecord.schoolID, entity);
        //     }
        // }


        // function that separates the stray fish into their own school
        // it cannot be turned into a job due that it spawns a centroidGizmo for
        // each new school
        private void SplitFishIntoNewSchool(ref SystemState state, EntityCommandBuffer ecb, StraySplitRequest request, ref SchoolManagerSingleton manager, ref NativeParallelHashSet<int> modifiedSchool, ref NativeHashMap<int, Entity> schoolEntityMap)
        {
            // check if fish's original school has already been modified
            int currentSchoolID = request.oldSchoolSettings.schoolID;
            if (modifiedSchool.Contains(currentSchoolID)) return;

            // ? From this point, it is assumed that the fish's school hasn't been changed
            modifiedSchool.Add(currentSchoolID);

            // get new id
            int newSchoolID = manager.nextSchoolID;
            manager.nextSchoolID++;
            manager.schoolCount++;
            
            // Copy the settings captured by the job, just stamp in the new ID.
            var newSchoolSettings = request.oldSchoolSettings;
            newSchoolSettings.schoolID = newSchoolID;

            ecb.SetSharedComponent(request.fishEntity, newSchoolSettings);
            ecb.SetComponent(request.fishEntity, new DynamicSchool { centroid = request.fishPosition });

            // Persistent school-data entity, same as before.
            var newSchoolEntity = ecb.CreateEntity();
            ecb.AddComponent(newSchoolEntity, new SchoolRecord
            {
                schoolID = newSchoolID,
                centroid = request.fishPosition,
                memberCount = 1,
            });
            var buffer = ecb.AddBuffer<SchoolMemberElement>(newSchoolEntity);
            buffer.Add(new SchoolMemberElement { FishEntity = request.fishEntity });

            // set dynamic centroid to fish position
            ecb.SetComponent(request.fishEntity, new DynamicSchool
            {
                centroid = request.fishPosition,
            });

            // TODO: Fix member count of old school
            // adjust new member count
            var oldSchoolRecordEntity = GetSchoolRecordEntity(request.oldSchoolRecord.schoolID, ref schoolEntityMap);
            var newRecordSchool = request.oldSchoolRecord;
            newRecordSchool.memberCount--;
            Debug.Log(FixedString.Format("NewSchoolFishCount: {0}", newRecordSchool.memberCount));
            //ecb.RemoveComponent<SchoolRecord>(oldSchoolRecordEntity);
            ecb.SetComponent(oldSchoolRecordEntity, newRecordSchool);
        }

        // function that merge two school together,
        // School I: School Record stays, it takes the fish that belonged to the other school
        // School J: School Record is deleted after passing all it's fish to school I, id becomes unavailable
        private void MergeSchools(ref SystemState state, EntityCommandBuffer ecb, ref SchoolManagerSingleton manager, MergeSchoolRequest request, ref NativeArray<Entity> schoolEntities, NativeArray<SchoolRecord> schoolRecords, ref NativeHashSet<int> alreadyMerged, ref NativeParallelHashSet<int> modifiedSchool)
        {
            // get the ideas saved on the request
            int i = request.i;
            int j = request.j; 

            // check if either school has already been merged this frame
            if (alreadyMerged.Contains(i) || alreadyMerged.Contains(j) || modifiedSchool.Contains(i) || modifiedSchool.Contains(j)) return; // early bail-out

            // // get school's I settings
            // var keepBuffer = state.EntityManager.GetBuffer<SchoolMemberElement>(schoolEntities[i]);
            // if (keepBuffer.Length == 0) return; // safety guard: makes sure school has fish
            // Entity templateFish = keepBuffer[0].FishEntity;
            // var keepSettings = state.EntityManager.GetSharedComponentManaged<SemiStaticSchool>(templateFish);

            // // reassign school J members to school I
            // var removeBuffer = state.EntityManager.GetBuffer<SchoolMemberElement>(schoolEntities[j]);
            // var mergedBuffer = ecb.SetBuffer<SchoolMemberElement>(schoolEntities[i]);

            // for (int f = 0; f < keepBuffer.Length; f++)
            //     mergedBuffer.Add(keepBuffer[f]);

            // for (int f = 0; f < removeBuffer.Length; f++)
            // {
            //     Entity fish = removeBuffer[f].FishEntity;
            //     ecb.SetSharedComponent(fish, keepSettings);
            //     mergedBuffer.Add(removeBuffer[f]);
            // }

            // update school I record
            ecb.SetComponent(schoolEntities[i], new SchoolRecord
            {
                schoolID = schoolRecords[i].schoolID,
                centroid = (schoolRecords[i].centroid + schoolRecords[j].centroid) * 0.5f,
                memberCount = schoolRecords[i].memberCount + schoolRecords[j].memberCount,
            });

            // add school J to alreadyMerged Set
            alreadyMerged.Add(j);

            // destroy absorbed school record
            ecb.DestroyEntity(schoolEntities[j]);

            // reduce amount of schools
            manager.schoolCount--;


            Debug.Log(FixedString.Format("School {0} and {1} have merged", i, j));
        }

        // returns the school's SchoolRecord Component given a fishEntity
        // AKA fish -> SchoolRecordComponent of fish's school
        private static SchoolRecord GetSchoolRecordComponent(int targetID, ref NativeHashMap<int, SchoolRecord> schoolMap)
        {
            // return first value related with the key
            if (schoolMap.ContainsKey(targetID))
            {
                return schoolMap[targetID];
            }

            return new SchoolRecord
            {
                schoolID = -1,
                memberCount = -1,
            };
        }

        private static Entity GetSchoolRecordEntity(int targetID, ref NativeHashMap<int, Entity> schoolEntityMap)
        {
            // return first value related with the key
            if (schoolEntityMap.ContainsKey(targetID))
            {
                return schoolEntityMap[targetID];
            }

            return Entity.Null;
        }
    }
}
