// using Unity.Burst;
// using Unity.Collections;
// using Unity.Entities;
// using Unity.Jobs;
// using Unity.Mathematics;
// using Unity.Transforms;
// using UnityEngine;

// //Note :: You can use Debug.Log() if you disable the job's [BurstCompile]
// namespace DCR2
// {
//     //===================================================================================
//     //Shared grid data
//     //===================================================================================

//     //What the *other* fish is to the fish doing the looking. Same species is not in this table on purpose: that path is an
//     //explicit species compare, so a relation mistake can never make a tuna align with a sardine.
//     //Filled from SemiStaticSchool.preyMask: each species lists what it hunts, and the prey side is derived from that.
//     public enum Relation : byte
//     {
//         Neutral = 0,
//         Predator = 1,   //other hunts me  -> flee
//         Prey = 2,       //I hunt other    -> pursue
//     }

//     //Per-species query settings. Built on the main thread from the live schools, never per fish.
//     public struct SpeciesSettings
//     {
//         public float alpha;
//         public float rho;
//         //reach² (reach = rho, or alpha if alpha is ever set past rho) plus a hair of slack.
//         //Only a candidate filter: the exact d < alpha / d < rho tests still decide who counts.
//         public float reachSqCull;
//         //Stencil half-width in cells, ceil(reach / s). ceil is required: floor would miss neighbours near the edge
//         public int r;
//         //Rings that fully contain the alpha sphere, ceil(alpha / s)
//         public int rAlpha;
//         //False for species with predators or prey: flee/pursue need the full rho scan even while separating
//         public bool allowSeparationEarlyOut;
//     }

//     //The universal grid. Rebuilt every frame by SpatialGridSystem over every fish of every school and species.
//     //All arrays are indexed by the base-entity-index of FishGridQuery.
//     //Any job that reads these containers must depend on buildHandle.
//     public struct SpatialGrid : IComponentData
//     {
//         //Struct-of-arrays payload. The map's value stays a single int: the fish index into the arrays below
//         public NativeParallelMultiHashMap<int3, int> hashMap;
//         public NativeArray<float3> positions;
//         public NativeArray<float3> forwards;
//         public NativeArray<int> species;
//         public NativeArray<bool> isInformed;

//         //Shared with PerceptionSystem so both agree on which fish "index i" is
//         public NativeArray<int> chunkBaseEntityIndices;

//         //relationTable[mySpecies * speciesCount + otherSpecies]
//         public NativeArray<SpeciesSettings> speciesSettings;
//         public NativeArray<Relation> relationTable;
//         public int speciesCount;

//         public float cellSize;
//         public int fishCount;
//         public JobHandle buildHandle;

//         //The indices above only mean something for the chunk layout they were built on. Readers check both.
//         public bool isBuilt;
//         public int fishOrderVersion;
//         //Goes up by one per build. The containers only live for two frames (UpdateAllocator), so a reader that sees the
//         //same buildVersion twice knows this build is old and must not touch it
//         public uint buildVersion;

//         public NeighborIterator Neighbors => new NeighborIterator(hashMap, cellSize);
//     }

//     //SpatialGridSystem and PerceptionSystem share one base-entity-index array, so they must iterate the exact same query.
//     //Building it in one place guarantees that.
//     public static class FishGridQuery
//     {
//         public static EntityQuery Build(ref SystemState state)
//         {
//             return new EntityQueryBuilder(Allocator.Temp)
//                 .WithAll<Fish, SemiStaticSchool, LocalToWorld, Perception>()
//                 .Build(ref state);
//         }
//     }

//     //===================================================================================
//     //System
//     //===================================================================================

//     //Builds ONE grid over all fish, all schools, all species, once per frame, before FishSystem's per-school loop.
//     //Cell size is decoupled from rho: rho lives in the query (each species' r), not in the grid.
//     [UpdateInGroup(typeof(SimulationSystemGroup))]
//     [UpdateBefore(typeof(PerceptionSystem))]
//     public partial struct SpatialGridSystem : ISystem
//     {
//         EntityQuery fishQuery;              //what the grid is built over (FishGridQuery)
//         EntityQuery anyFishQuery;           //every fish, with or without Perception
//         EntityQuery missingPerceptionQuery; //fish that arrived since last frame
//         int reportedIssues;                 //one bit per problem already logged, so each error prints once
//         uint buildVersion;                  //SpatialGrid.buildVersion of the last build

//         const int IssueInvalidSchool = 1 << 0;
//         const int IssueSpeciesMismatch = 1 << 1;
//         const int IssueRadiusTooLarge = 1 << 2;
//         const int IssueRhoSpread = 1 << 3;
//         const int IssueSelfPrey = 1 << 4;
//         const int IssueMutualPrey = 1 << 5;
//         const int IssueMissingPerception = 1 << 6;

//         //Problems FillRelationTable can report back
//         const int RelationSelf = 1 << 0;
//         const int RelationMutual = 1 << 1;
//         //preyMask is a uint, so prey species ids 0-31 can be named
//         const int MaxPreySpecies = 32;

//         //(2r+1)³ grows fast: r = 3 is already 343 cells per fish. Past that something is mistuned
//         const int MaxStencilRadius = 3;
//         //Past roughly 3x rho spread one cell size can't serve both ends
//         const float MaxRhoSpread = 3f;
//         //Relative slack on reach². Float rounding is ~1e-7, so this can never drop a fish the exact test would keep
//         const float CullSlack = 1e-5f;

//         public void OnCreate(ref SystemState state)
//         {
//             fishQuery = FishGridQuery.Build(ref state);
//             anyFishQuery = SystemAPI.QueryBuilder().WithAll<Fish, SemiStaticSchool, LocalToWorld>().Build();
//             missingPerceptionQuery = SystemAPI.QueryBuilder().WithAll<Fish, SemiStaticSchool, LocalToWorld>().WithNone<Perception>().Build();

//             var gridEntity = state.EntityManager.CreateEntity(typeof(SpatialGrid));
//             state.EntityManager.SetName(gridEntity, "SpatialGrid");

//             state.RequireForUpdate(anyFishQuery);
//             reportedIssues = 0;
//             buildVersion = 0; //0 means "never built"; the first build is 1
//         }

//         public void OnUpdate(ref SystemState state)
//         {
//             var world = state.WorldUnmanaged;

//             //Safety net :: fish normally get Perception baked in by PerceptionAuthoring on their prefab, so this does nothing.
//             //A fish without it would be skipped by the grid and by FishSystem's query, so it is added here instead and the
//             //missing prefab is reported once.
//             if (!missingPerceptionQuery.IsEmptyIgnoreFilter)
//             {
//                 Report(IssueMissingPerception, $"[SpatialGridSystem] {missingPerceptionQuery.CalculateEntityCount()} fish spawned without a Perception component. " +
//                                                "Add PerceptionAuthoring to their prefab; until then it is added at runtime, which costs a sync point on the frames they spawn.", false);
//                 //state.EntityManager.AddComponent<Perception>(missingPerceptionQuery);
//             }

//             //=====================================================================================
//             //Species table
//             //=====================================================================================
//             //Everything it needs (speciesID, alpha, rho, preyMask) comes from each school's SemiStaticSchool
//             if (!BuildSpeciesTables(ref state, out var speciesSettings, out var relationTable, out int speciesCount, out float cellSize))
//             {
//                 //Mark the grid invalid so PerceptionSystem keeps last frame's perception instead of reading stale containers
//                 SystemAPI.SetSingleton(new SpatialGrid { isBuilt = false });
//                 return;
//             }

//             //=====================================================================================
//             //Universal grid build
//             //=====================================================================================
//             int fishCount = fishQuery.CalculateEntityCount();

//             var fishChunkBaseEntityIndexArray = fishQuery.CalculateBaseEntityIndexArrayAsync(
//                 world.UpdateAllocator.ToAllocator, state.Dependency,
//                 out var fishChunkBaseIndexJobHandle);

//             var hashMap = new NativeParallelMultiHashMap<int3, int>(fishCount, world.UpdateAllocator.ToAllocator);
//             var positions = CollectionHelper.CreateNativeArray<float3, RewindableAllocator>(fishCount, ref world.UpdateAllocator);
//             var forwards = CollectionHelper.CreateNativeArray<float3, RewindableAllocator>(fishCount, ref world.UpdateAllocator);
//             var species = CollectionHelper.CreateNativeArray<int, RewindableAllocator>(fishCount, ref world.UpdateAllocator);
//             var isInformed = CollectionHelper.CreateNativeArray<bool, RewindableAllocator>(fishCount, ref world.UpdateAllocator);

//             var buildGridJob = new BuildFishGridJob
//             {
//                 chunkBaseEntityIndices = fishChunkBaseEntityIndexArray,
//                 positions = positions,
//                 forwards = forwards,
//                 species = species,
//                 isInformed = isInformed,
//                 parallelHashMap = hashMap.AsParallelWriter(),
//                 cellSize = cellSize,
//             };
//             var buildGridHandle = buildGridJob.ScheduleParallel(fishQuery, fishChunkBaseIndexJobHandle);
//             state.Dependency = buildGridHandle;

//             //Everything goes out through the singleton, together with the handle readers must depend on
//             buildVersion++;
//             SystemAPI.SetSingleton(new SpatialGrid
//             {
//                 hashMap = hashMap,
//                 positions = positions,
//                 forwards = forwards,
//                 species = species,
//                 isInformed = isInformed,
//                 chunkBaseEntityIndices = fishChunkBaseEntityIndexArray,
//                 speciesSettings = speciesSettings,
//                 relationTable = relationTable,
//                 speciesCount = speciesCount,
//                 cellSize = cellSize,
//                 fishCount = fishCount,
//                 buildHandle = buildGridHandle,
//                 isBuilt = true,
//                 fishOrderVersion = state.EntityManager.GetComponentOrderVersion<Fish>(),
//                 buildVersion = buildVersion,
//             });
//         }

//         //Builds the per-species settings and the flat relation table from the schools that currently have fish.
//         //Runs on the main thread every frame: O(schools + species²), nothing per fish. Schools are spawned at runtime, so
//         //bake / OnCreate can't see them; doing it here also picks up new schools and live rho tweaks.
//         bool BuildSpeciesTables(ref SystemState state,
//             out NativeArray<SpeciesSettings> speciesSettings, out NativeArray<Relation> relationTable, out int speciesCount, out float cellSize)
//         {
//             var world = state.WorldUnmanaged;
//             speciesSettings = default;
//             relationTable = default;
//             speciesCount = 0;
//             cellSize = 0f;

//             state.EntityManager.GetAllUniqueSharedComponents(out NativeList<SemiStaticSchool> uniqueSchools, Allocator.Temp);
//             var liveSchools = new NativeList<SemiStaticSchool>(uniqueSchools.Length, Allocator.Temp);
//             float minRho = float.MaxValue;
//             float maxRho = 0f;

//             foreach (var school in uniqueSchools)
//             {
//                 //Default value in shared component filter (same check FishSystem does)
//                 anyFishQuery.AddSharedComponentFilter(school);
//                 int schoolFishCount = anyFishQuery.CalculateEntityCount();
//                 anyFishQuery.ResetFilter();
//                 if (schoolFishCount == 0) continue;

//                 if (school.speciesID < 0 || school.rho <= 0f)
//                 {
//                     Report(IssueInvalidSchool, $"[SpatialGridSystem] School {school.schoolID} has speciesID {school.speciesID} and rho {school.rho}. " +
//                                                "speciesID must be >= 0 and rho > 0. The grid is not built until this is fixed.");
//                     return false;
//                 }

//                 liveSchools.Add(school);
//                 speciesCount = math.max(speciesCount, school.speciesID + 1);
//                 minRho = math.min(minRho, school.rho);
//                 maxRho = math.max(maxRho, school.rho);
//             }
//             if (liveSchools.Length == 0) return false;

//             //Cell size is the smallest rho among live schools: that species keeps r = 1 (identical cost to the old 27 cells)
//             //and the larger ones land on r = 2 or 3
//             cellSize = minRho;

//             speciesSettings = CollectionHelper.CreateNativeArray<SpeciesSettings, RewindableAllocator>(speciesCount, ref world.UpdateAllocator);
//             relationTable = CollectionHelper.CreateNativeArray<Relation, RewindableAllocator>(speciesCount * speciesCount, ref world.UpdateAllocator);
//             var speciesSeen = new NativeArray<bool>(speciesCount, Allocator.Temp);
//             var preyMasks = new NativeArray<uint>(speciesCount, Allocator.Temp);
//             var speciesUsesTargets = new NativeArray<bool>(speciesCount, Allocator.Temp);

//             //alpha, rho and preyMask are per species, so every school of a species must agree on them
//             foreach (var school in liveSchools)
//             {
//                 int id = school.speciesID;

//                 //Any school of the species that steers by targets needs every leader in rho found (see allowSeparationEarlyOut)
//                 if (school.informedFraction > 0f && school.targetFollowingWeight > 0f) speciesUsesTargets[id] = true;

//                 if (!speciesSeen[id])
//                 {
//                     speciesSeen[id] = true;
//                     speciesSettings[id] = MakeSpeciesSettings(school.alpha, school.rho, cellSize);
//                     preyMasks[id] = school.preyMask;
//                 }
//                 else if (speciesSettings[id].alpha != school.alpha || speciesSettings[id].rho != school.rho || preyMasks[id] != school.preyMask)
//                 {
//                     Report(IssueSpeciesMismatch, $"[SpatialGridSystem] Species {id}: school {school.schoolID} has alpha {school.alpha} / rho {school.rho} / preyMask {school.preyMask}, " +
//                                                  $"but another school of the same species has alpha {speciesSettings[id].alpha} / rho {speciesSettings[id].rho} / preyMask {preyMasks[id]}. " +
//                                                  "These are per species; the first school's values are used for all of them.");
//                 }
//             }

//             //Flat relation table, filled from each species' prey mask. Anything not listed stays Neutral
//             int relationProblems = FillRelationTable(preyMasks, speciesSeen, speciesCount, relationTable, out int selfPreySpecies, out int2 mutualPair);
//             if ((relationProblems & RelationSelf) != 0)
//             {
//                 Report(IssueSelfPrey, $"[SpatialGridSystem] Species {selfPreySpecies} lists itself as prey. Same-species fish only use the Couzin rules; ignored.", false);
//             }
//             if ((relationProblems & RelationMutual) != 0)
//             {
//                 Report(IssueMutualPrey, $"[SpatialGridSystem] Species {mutualPair.x} and {mutualPair.y} both list each other as prey. A fish can't flee from and chase " +
//                                         $"the same neighbour, so only species {mutualPair.y} hunting {mutualPair.x} is kept.", false);
//             }

//             for (int me = 0; me < speciesCount; me++)
//             {
//                 if (!speciesSeen[me]) continue;

//                 bool hasCrossSpeciesRelation = false;
//                 for (int other = 0; other < speciesCount; other++)
//                 {
//                     hasCrossSpeciesRelation |= relationTable[me * speciesCount + other] != Relation.Neutral;
//                 }

//                 //The early-out stops a crowded fish's search at the inner rings. That's fine for Couzin, but it would hide
//                 //predators, prey and leaders sitting in the outer rings, so species that use any of them search every ring
//                 var settings = speciesSettings[me];
//                 settings.allowSeparationEarlyOut = !hasCrossSpeciesRelation && !speciesUsesTargets[me];
//                 speciesSettings[me] = settings;

//                 //Cost is (2r+1)³, so a mistuned radius doesn't break anything, it just gets mysteriously slow. Say so loudly.
//                 if (settings.r > MaxStencilRadius)
//                 {
//                     int cells = (2 * settings.r + 1) * (2 * settings.r + 1) * (2 * settings.r + 1);
//                     Report(IssueRadiusTooLarge, $"[SpatialGridSystem] Species {me} (rho {settings.rho}) needs r = {settings.r} at cell size {cellSize}, " +
//                                                 $"{cells} cells per fish. Max is r = {MaxStencilRadius}. The cell size is the smallest rho, so this means rho " +
//                                                 "varies too much between species; bring the rho values closer or split the grid.");
//                 }
//             }

//             if (maxRho > MaxRhoSpread * minRho)
//             {
//                 Report(IssueRhoSpread, $"[SpatialGridSystem] rho ranges from {minRho} to {maxRho}, more than {MaxRhoSpread}x. One grid can't serve " +
//                                        "both ends well; consider two grids at different cell sizes.", false);
//             }

//             return true;
//         }

//         //Turns each species' prey mask into the flat relation table. Only reads its inputs, so it can be tested on its own.
//         //Bit p of preyMasks[predator] set means "predator hunts p". One bit fills two cells: the prey sees a Predator, the predator sees Prey.
//         //Returns which problems it skipped (RelationSelf / RelationMutual), with the first offender of each for the log.
//         static int FillRelationTable(NativeArray<uint> preyMasks, NativeArray<bool> speciesSeen, int speciesCount, NativeArray<Relation> relationTable,
//             out int selfPreySpecies, out int2 mutualPair)
//         {
//             int problems = 0;
//             selfPreySpecies = -1;
//             mutualPair = new int2(-1, -1);
//             int nameableSpecies = math.min(speciesCount, MaxPreySpecies);

//             for (int predator = 0; predator < speciesCount; predator++)
//             {
//                 if (!speciesSeen[predator]) continue;
//                 uint mask = preyMasks[predator];
//                 if (mask == 0) continue;

//                 for (int prey = 0; prey < nameableSpecies; prey++)
//                 {
//                     if ((mask & (1u << prey)) == 0) continue;

//                     //Same species is the Couzin path, never the table
//                     if (prey == predator)
//                     {
//                         if ((problems & RelationSelf) == 0) selfPreySpecies = predator;
//                         problems |= RelationSelf;
//                         continue;
//                     }

//                     //A species with no school alive yet has nobody to interact with. The relation turns on once it spawns,
//                     //because this table is rebuilt every frame.
//                     if (!speciesSeen[prey]) continue;

//                     //Both hunt each other: the pair written first (lower predator id) is kept
//                     if (relationTable[predator * speciesCount + prey] == Relation.Predator)
//                     {
//                         if ((problems & RelationMutual) == 0) mutualPair = new int2(predator, prey);
//                         problems |= RelationMutual;
//                         continue;
//                     }

//                     relationTable[prey * speciesCount + predator] = Relation.Predator; //prey sees the predator -> flee
//                     relationTable[predator * speciesCount + prey] = Relation.Prey;     //predator sees the prey -> pursue
//                 }
//             }
//             return problems;
//         }

//         static SpeciesSettings MakeSpeciesSettings(float alpha, float rho, float cellSize)
//         {
//             //Reach is rho, unless alpha is ever set past rho: then the separation zone is the outer edge
//             float reach = math.max(alpha, rho);
//             float reachSq = reach * reach;

//             return new SpeciesSettings
//             {
//                 alpha = alpha,
//                 rho = rho,
//                 reachSqCull = reachSq + reachSq * CullSlack,
//                 r = (int)math.ceil(reach / cellSize),
//                 rAlpha = (int)math.ceil(alpha / cellSize),
//                 allowSeparationEarlyOut = false, //set once the relation table is known
//             };
//         }

//         void Report(int issue, string message, bool isError = true)
//         {
//             if ((reportedIssues & issue) != 0) return;
//             reportedIssues |= issue;

//             if (isError) Debug.LogError(message);
//             else Debug.LogWarning(message);
//         }

//         //===================================================================================
//         //Grid build job
//         //===================================================================================

//         [BurstCompile]
//         //Writes every fish of every school into one grid. No shared-component filter: that is what lets a predator and its
//         //prey, which live in different schools, appear in each other's neighbourhood at all.
//         partial struct BuildFishGridJob : IJobEntity
//         {
//             [ReadOnly] public NativeArray<int> chunkBaseEntityIndices;

//             //Each fish only writes its own index, so parallel writes never collide
//             [NativeDisableParallelForRestriction] public NativeArray<float3> positions;
//             [NativeDisableParallelForRestriction] public NativeArray<float3> forwards;
//             [NativeDisableParallelForRestriction] public NativeArray<int> species;
//             [NativeDisableParallelForRestriction] public NativeArray<bool> isInformed;
//             public NativeParallelMultiHashMap<int3, int>.ParallelWriter parallelHashMap;
//             [ReadOnly] public float cellSize;

//             void Execute([ChunkIndexInQuery] int chunkIndexInQuery, [EntityIndexInChunk] int entityIndexInChunk, in LocalToWorld localToWorld, in Fish fish, in SemiStaticSchool school)
//             {
//                 int index = chunkBaseEntityIndices[chunkIndexInQuery] + entityIndexInChunk;
//                 float3 pos = localToWorld.Position;
//                 positions[index] = pos;
//                 forwards[index] = localToWorld.Forward;
//                 species[index] = school.speciesID;
//                 isInformed[index] = fish.isInformed;

//                 // ParallelHashMap.Add() :: Adds the cell coordinates as the hash key and the index as the value
//                 parallelHashMap.Add(NeighborIterator.CellOf(pos, cellSize), index);
//             }
//         }
//     }
// }