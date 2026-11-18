// using Unity.Burst;
// using Unity.Collections;
// using Unity.Entities;
// using Unity.Jobs;
// using Unity.Mathematics;

// //Note :: You can use Debug.Log() if you disable the job's [BurstCompile]
// namespace DCR2
// {
//     //===================================================================================
//     //Perception
//     //===================================================================================

//     //One per fish. Raw sums from the neighbour walk, sorted into relation buckets. Behaviour is not resolved here:
//     //weights are per school and are applied later in FishSystem.
//     //
//     //Note :: This is a component, not an array indexed by the base-entity-index. FishSystem's per-school jobs index fish
//     //through the filtered per-school query, the grid through the unfiltered one, so the same number points at different
//     //fish in the two. A component travels with its entity, so nobody has to translate indices.
//     public struct Perception : IComponentData
//     {
//         public float3 separation;       //same species, d < alpha:        sum of offset / d
//         public float3 alignment;        //same species, alpha <= d < rho: sum of offset / d
//         public float3 alignmentHeading; //same species, alpha <= d < rho: sum of neighbour forwards
//         public float3 fleeVector;       //predator species, d < rho:      sum of -offset / d
//         public float3 pursueVector;     //prey species, d < rho:          sum of offset / d
//         public float3 informedTarget;   //same-species informed fish, d < rho: sum of offset / d
//         public int alignCount, sepCount;
//     }

//     //===================================================================================
//     //System
//     //===================================================================================

//     //The single universal traversal. Runs once, over every fish, before FishSystem's per-school loop.
//     [UpdateInGroup(typeof(SimulationSystemGroup))]
//     [UpdateAfter(typeof(SpatialGridSystem))]
//     [UpdateBefore(typeof(FishSystem))]
//     public partial struct PerceptionSystem : ISystem
//     {
//         EntityQuery fishQuery;
//         uint lastBuildVersion; //the grid build this system last consumed

//         [BurstCompile]
//         public void OnCreate(ref SystemState state)
//         {
//             fishQuery = FishGridQuery.Build(ref state);
//             state.RequireForUpdate(fishQuery);
//             state.RequireForUpdate<SpatialGrid>();
//             lastBuildVersion = 0;
//         }

//         public void OnUpdate(ref SystemState state)
//         {
//             var grid = SystemAPI.GetSingleton<SpatialGrid>();

//             //The grid's indices only mean something for the chunk layout they were built on. If it wasn't built this frame,
//             //or a structural change moved fish since, index i may be a different fish: keep last frame's perception instead.
//             //A build that was already consumed is from an earlier frame (SpatialGridSystem didn't run), and its containers
//             //may already be freed.
//             if (!grid.isBuilt || 
//                 (grid.buildVersion == lastBuildVersion) ||
//                 (grid.fishOrderVersion != state.EntityManager.GetComponentOrderVersion<Fish>()))
//             {
//                 return;
//             }
//             lastBuildVersion = grid.buildVersion;

//             var perceptionJob = new PerceptionJob
//             {
//                 chunkBaseEntityIndices = grid.chunkBaseEntityIndices,
//                 neighbors = grid.Neighbors,
//                 positions = grid.positions,
//                 forwards = grid.forwards,
//                 species = grid.species,
//                 isInformed = grid.isInformed,
//                 speciesSettings = grid.speciesSettings,
//                 relationTable = grid.relationTable,
//                 speciesCount = grid.speciesCount,
//             };

//             //The grid's containers live in a singleton
//             state.Dependency = perceptionJob.ScheduleParallel(fishQuery, JobHandle.CombineDependencies(state.Dependency, grid.buildHandle));
//         }

//         //===================================================================================
//         //Perception job
//         //===================================================================================

//         [BurstCompile]
//         //Walks the stencil once per fish and accumulates into relation buckets. Purely species-driven: per-school tuning
//         //can't live here, because a universal job can't use AddSharedComponentFilter.
//         partial struct PerceptionJob : IJobEntity
//         {
//             [ReadOnly] public NativeArray<int> chunkBaseEntityIndices;
//             [ReadOnly] public NeighborIterator neighbors;
//             [ReadOnly] public NativeArray<float3> positions;
//             [ReadOnly] public NativeArray<float3> forwards;
//             [ReadOnly] public NativeArray<int> species;
//             [ReadOnly] public NativeArray<bool> isInformed;
//             [ReadOnly] public NativeArray<SpeciesSettings> speciesSettings;
//             [ReadOnly] public NativeArray<Relation> relationTable;
//             [ReadOnly] public int speciesCount;

//             void Execute([ChunkIndexInQuery] int chunkIndexInQuery, [EntityIndexInChunk] int entityIndexInChunk, ref Perception perception, ref Fish fish)
//             {
//                 int curIndex = chunkBaseEntityIndices[chunkIndexInQuery] + entityIndexInChunk;
//                 float3 position = positions[curIndex];
//                 int mySpecies = species[curIndex];
//                 SpeciesSettings settings = speciesSettings[mySpecies];

//                 var visitor = new PerceptionVisitor
//                 {
//                     positions = positions,
//                     forwards = forwards,
//                     species = species,
//                     isInformed = isInformed,
//                     relationTable = relationTable,
//                     relationRowStart = mySpecies * speciesCount,
//                     curIndex = curIndex,
//                     mySpecies = mySpecies,
//                     position = position,
//                     alpha = settings.alpha,
//                     rho = settings.rho,
//                     reachSqCull = settings.reachSqCull,
//                     result = default,
//                 };

//                 if (settings.allowSeparationEarlyOut && settings.rAlpha < settings.r)
//                 {
//                     //Two-phase scan. Rings 0..rAlpha hold every fish inside alpha. If any is found, separation wins in
//                     //AssignFinalDirectionJob and the alignment sum is thrown away, so the outer rings can't change the result.
//                     //This is only behaviour-preserving because separation currently OVERRIDES alignment. If the two are
//                     //ever summed instead, delete this branch.
//                     //Note :: when this fires, informedTarget only covers the inner rings. The target term is added on top of
//                     //separation rather than overridden by it, so crowded fish follow only the leaders closest to them.
//                     neighbors.ForEach(position, 0, settings.rAlpha, settings.reachSqCull, ref visitor);
//                     if (visitor.result.sepCount == 0)
//                     {
//                         neighbors.ForEach(position, settings.rAlpha + 1, settings.r, settings.reachSqCull, ref visitor);
//                     }
//                 }
//                 else
//                 {
//                     neighbors.ForEach(position, 0, settings.r, settings.reachSqCull, ref visitor);
//                 }

//                 perception = visitor.result;

//                 //Uninformed fish head for the average direction of the informed fish around them. Informed fish keep the
//                 //waypoint TargetSystem gave them. It is stored as a position so AssignFinalDirectionJob derives the direction
//                 //from where the fish is at that moment. No informed neighbour -> targetPosition = position -> pure Couzin.
//                 if (!fish.isInformed)
//                 {
//                     float3 leaderDirection = math.normalizesafe(visitor.result.informedTarget);
//                     if (math.lengthsq(leaderDirection) > 0f)
//                     {
//                         fish.targetPosition = position + leaderDirection * settings.rho;
//                     }
//                     else
//                     {
//                         //No leader in range (or leaders exactly on opposite sides): head for the fallback waypoint TargetSystem
//                         //picked for this fish, so it doesn't just swim in a straight line.
//                         //No fallback -> targetPosition = position -> no pull, pure Couzin.
//                         fish.targetPosition = fish.hasFallbackTarget ? fish.fallbackTarget : position;
//                     }
//                  }
//             }
//         }

//         //Per-fish accumulator handed to NeighborIterator. Visit() runs once for every fish found in the visited cells.
//         struct PerceptionVisitor : INeighborVisitor
//         {
//             public NativeArray<float3> positions;
//             public NativeArray<float3> forwards;
//             public NativeArray<int> species;
//             public NativeArray<bool> isInformed;
//             public NativeArray<Relation> relationTable;
//             public int relationRowStart;

//             public int curIndex;
//             public int mySpecies;
//             public float3 position;
//             public float alpha;
//             public float rho;
//             public float reachSqCull;

//             public Perception result;

//             //This function is used for the neighbor iterator.
//             //It receives the entitie passed into it and it decides allignment
//             //This keeps allignment decisions per-fish
//             public void Visit(int other)
//             {
//                 if (other == curIndex) return;
//                 float3 offset = positions[other] - position;

//                 //Defer the sqrt: at r >= 2 most candidates are out of range, so reject on squared distance first.
//                 //reachSqCull has a hair of slack, so this can only let extra fish through to the exact test, never drop one.
//                 float dSq = math.lengthsq(offset);
//                 if (dSq > reachSqCull) return;

//                 //Straight line between self and neighbor. Bit-identical to math.length(offset), which is sqrt(dot(x, x))
//                 float d = math.sqrt(dSq);

//                 int otherSpecies = species[other];
//                 if (otherSpecies == mySpecies)
//                 {
//                     //Interspecies allignment and separation. The species check above is mandatory: the grid holds every species now
//                     if (d < alpha)
//                     {
//                         result.separation += offset / d;
//                         result.sepCount++;
//                     }
//                     else if (d < rho)
//                     {
//                         result.alignment += offset / d;
//                         result.alignmentHeading += forwards[other];
//                         result.alignCount++;
//                     }

//                     //Informed-minority leadership rides on the same walk: one predicated add, no comparison chain
//                     if (d < rho)
//                     {
//                         result.informedTarget += math.select(float3.zero, offset / d, isInformed[other]);
//                     }
//                 }
//                 else if (d < rho)
//                 {
//                     //Cross-species: flat table lookup, no branch chain per species pair
//                     Relation relation = relationTable[relationRowStart + otherSpecies];
//                     if (relation == Relation.Predator)
//                     {
//                         result.fleeVector -= offset / d;
//                     }
//                     else if (relation == Relation.Prey)
//                     {
//                         result.pursueVector += offset / d;
//                     }
//                 }
//             }
//         }
//     }
// }