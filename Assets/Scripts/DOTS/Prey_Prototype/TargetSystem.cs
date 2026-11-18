// using Unity.Burst;
// using Unity.Collections;
// using Unity.Entities;
// using Unity.Jobs;
// using Unity.Mathematics;
// using Unity.Transforms;

// //Note :: You can use Debug.Log() if you disable the job's [BurstCompile]
// namespace DCR2
// {
//     //===================================================================================
//     //Target policy
//     //===================================================================================

//     //Policy only: which fish are informed, rotating that set over time, and which static waypoint (FishTarget) the informed
//     //fish of each school head for. Per-frame steering is not in here: uninformed fish find informed neighbours during the
//     //perception walk, and FishSystem turns Fish.targetPosition into a direction.
//     //Settings are per school, on SemiStaticSchool: informedFraction (0 = no leaders) and leaderReselectInterval.
//     //It also gives every fish a fallback waypoint, used by PerceptionSystem when that fish has no leader in range.
//     //Runs at its own cadence: it only does work when some school's leaders reshuffle, or fish / waypoints were spawned.
//     [UpdateInGroup(typeof(SimulationSystemGroup))]
//     [UpdateBefore(typeof(SpatialGridSystem))]
//     public partial struct TargetSystem : ISystem
//     {
//         EntityQuery fishQuery;
//         EntityQuery waypointQuery;
//         uint lastEpochSignature;      //sums up which epoch every leading school was in last run
//         int lastFishOrderVersion;     //changes when fish spawn, die or change school
//         int lastWaypointOrderVersion; //changes when waypoints appear or disappear

//         //Shortest reshuffle interval allowed, so a school left at 0 doesn't reshuffle every frame
//         const float MinReselectInterval = 0.1f;

//         [BurstCompile]
//         public void OnCreate(ref SystemState state)
//         {
//             fishQuery = SystemAPI.QueryBuilder().WithAll<Fish, SemiStaticSchool>().Build();
//             waypointQuery = SystemAPI.QueryBuilder().WithAll<FishTarget, LocalToWorld>().Build();
//             state.RequireForUpdate(fishQuery);
//             lastEpochSignature = 0;
//             lastFishOrderVersion = -1;
//             lastWaypointOrderVersion = -1;
//         }

//         public void OnUpdate(ref SystemState state)
//         {
//             var world = state.WorldUnmanaged;
//             double elapsedTime = SystemAPI.Time.ElapsedTime;

//             //Each school reshuffles on its own clock. One number sums up which epoch every school with leaders is in, so a frame
//             //where no school changed epoch costs one loop over the schools and nothing per fish.
//             state.EntityManager.GetAllUniqueSharedComponents(out NativeList<SemiStaticSchool> uniqueSchools, Allocator.Temp);
//             uint epochSignature = 0;
//             foreach (var school in uniqueSchools)
//             {
//                 //Schools without leaders never need a re-roll (this also skips the default value in the shared component list)
//                 if (school.informedFraction <= 0f) continue;
//                 epochSignature = math.hash(new uint3(epochSignature, (uint)school.schoolID, (uint)EpochOf(elapsedTime, school.leaderReselectInterval)));
//             }

//             //Between epochs there is nothing to do, unless fish or waypoints were spawned: schools spawn at runtime, and without
//             //this their fish would wait up to leaderReselectInterval to be rolled. Changing a school's informedFraction also lands
//             //here, because a new shared component value moves its fish.
//             //Re-running inside an epoch is safe: the roll only depends on entity + school + epoch, so fish already rolled get the same answer.
//             //Note :: waypoints are treated as static. If FishTarget entities start moving, run this every frame instead.
//             int fishOrderVersion = state.EntityManager.GetComponentOrderVersion<Fish>();
//             int waypointOrderVersion = state.EntityManager.GetComponentOrderVersion<FishTarget>();
//             if (epochSignature == lastEpochSignature && fishOrderVersion == lastFishOrderVersion && waypointOrderVersion == lastWaypointOrderVersion) return;
//             lastEpochSignature = epochSignature;
//             lastFishOrderVersion = fishOrderVersion;
//             lastWaypointOrderVersion = waypointOrderVersion;

//             var waypoints = waypointQuery.ToComponentDataListAsync<LocalToWorld>(world.UpdateAllocator.ToAllocator, state.Dependency, out var waypointsHandle);

//             var assignInformedJob = new AssignInformedJob
//             {
//                 waypoints = waypoints.AsDeferredJobArray(),
//                 elapsedTime = elapsedTime,
//             };
//             state.Dependency = assignInformedJob.ScheduleParallel(fishQuery, waypointsHandle);
//         }

//         //Which reshuffle period a school is in. The main thread and the job both use this, so they always agree.
//         static int EpochOf(double elapsedTime, float reselectInterval)
//         {
//             return (int)(elapsedTime / math.max(reselectInterval, MinReselectInterval));
//         }

//         [BurstCompile]
//         //Rolls each fish in or out of the informed set and gives informed fish their school's waypoint
//         partial struct AssignInformedJob : IJobEntity
//         {
//             [ReadOnly] public NativeArray<LocalToWorld> waypoints;
//             [ReadOnly] public double elapsedTime;

//             void Execute(Entity entity, ref Fish fish, in SemiStaticSchool school)
//             {
//                 //One seed per school and epoch. Same entity + same seed always rolls the same number: stable inside an epoch,
//                 //reshuffled at the next one
//                 uint epochSeed = math.hash(new uint2((uint)EpochOf(elapsedTime, school.leaderReselectInterval), (uint)school.schoolID));
//                 var random = Unity.Mathematics.Random.CreateFromIndex(math.hash(new uint2((uint)entity.Index, epochSeed)));
//                 bool informed = waypoints.Length > 0 && random.NextFloat() < school.informedFraction;
//                 fish.isInformed = informed;

//                 //Fallback for when this fish ends up with no leader in range: a random waypoint of its own, so it doesn't just
//                 //swim in a straight line. Picked once per epoch, so it heads somewhere steady instead of zigzagging.
//                 //Schools with informedFraction 0 don't use targets at all, so they get none.
//                 fish.hasFallbackTarget = waypoints.Length > 0 && school.informedFraction > 0f;
//                 if (fish.hasFallbackTarget)
//                 {
//                     fish.fallbackTarget = waypoints[random.NextInt(waypoints.Length)].Position;
//                 }

//                 if (!informed) return;

//                 //Every informed fish of a school gets the same waypoint, so a school's leaders pull the same way
//                 uint waypointIndex = epochSeed % (uint)waypoints.Length;
//                 fish.targetPosition = waypoints[(int)waypointIndex].Position;
//             }
//         }
//     }
// }