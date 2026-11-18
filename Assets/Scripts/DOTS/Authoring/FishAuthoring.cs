using System;
using Unity.Entities;
using Unity.Mathematics;
using Unity.Transforms;
using UnityEngine;
using System.Collections.Generic;


namespace DCR2
{
    public class FishAuthoring : MonoBehaviour
    {
        [Header("School caracteristics")]
        //For now, get the schoolID manually
        //TODO :: Make a unique ID for each school when its created
        public int schoolID;

        [Header("Species Characteristics")]
        public float normalSpeed;
        public float acceleration;
        public float rotationSpeed;

        [Header("Direction Weights")]
        public float couzinDirectionWeight;
        public float centroidFollowingDirectionWeight;
        public float targetFollowingWeight;
        public float obstacleAvoidance;
        //how hard the fishs rotates to avoid an obstacle
        public float obstacleAvoidRotation;
        public float targetFollowing;
        [Header("Cohesion, seperation and alignment variables")]
        public int minCentroidDistance;
        public int maxCentroidDistance;
        public float alpha;
        public float rho;

        [Header("Species")]
        [Tooltip("0, 1, 2... Every school of a species must use the same alpha, rho and prey list.")]
        public int speciesID;
        [Tooltip("Species ids this species hunts (0-31). Use the same list on every school of the species.")]
        public List<int> preySpecies = new List<int>();

        [Header("Leaders")]
        [Range(0f, 1f)]
        [Tooltip("Share of this school's fish that lead toward a FishTarget. 0 = no leaders, 1 = every fish leads.")]
        public float informedFraction = 0.1f;
        [Min(0.1f)]
        [Tooltip("Seconds between reshuffles of this school's leaders.")]
        public float leaderReselectInterval = 10f;

        class Baker : Baker<FishAuthoring>
        {
            // Function to bake the entity that contains the BoidSchool component
            // authoring :: This is the value that has the inputs that the user gave 
            public override void Bake(FishAuthoring authoring)
            {
                var entity = GetEntity(TransformUsageFlags.Dynamic);

                //The prey list becomes a bit mask: bit i set = this species hunts species i.
                //A List can't live in a shared component (it must be unmanaged), a uint can
                uint preyMask = 0;
                foreach (int prey in authoring.preySpecies)
                {
                    if (prey >= 0 && prey < 32) preyMask |= 1u << prey;
                }
                
                //Adds the SemiStaticSchool component to this entity
                AddSharedComponent(entity, new SemiStaticSchool
                {
                    schoolID = authoring.schoolID,
                    couzinDirectionWeight = authoring.couzinDirectionWeight,
                    centroidFollowingDirectionWeight = authoring.centroidFollowingDirectionWeight,
                    targetFollowingWeight = authoring.targetFollowingWeight,
                    minCentroidDistance = authoring.minCentroidDistance,
                    maxCentroidDistance = authoring.maxCentroidDistance,
                    alpha = authoring.alpha,
                    rho = authoring.rho,

                    obstacleAvoidance = authoring.obstacleAvoidance,
                    acceleration = authoring.acceleration,
                    normalSpeed = authoring.normalSpeed,
                    rotationSpeed = authoring.rotationSpeed,
                    obstacleAvoidRotation = authoring.obstacleAvoidRotation,
                    targetFollowing = authoring.targetFollowing,

                    speciesID = authoring.speciesID,
                    preyMask = preyMask,

                    informedFraction = authoring.informedFraction,
                    leaderReselectInterval = authoring.leaderReselectInterval,
                });

                //Adds the DynamicSchool component to this entity
                AddComponent(entity, new DynamicSchool
                {
                    centroid = authoring.transform.position
                });

                //Adds the Fish component to this entity
                AddComponent(entity, new Fish{
                    currentSpeed = authoring.normalSpeed
                });
            }
        }
    }

    
    //Define each of the components that apply to the fish
    //semiStaticSchool :: Store class caracteristics that don't change often during run time
    //  The reason for that is because for ISharedComponentData its not advised to put values that will change often
    //  that is because it will affect the location where each fish of that class is going to be stored, which will take time processing, and if its done ofthen then that time will stack up
    //
    [Serializable]
    [WriteGroup(typeof(LocalToWorld))]
    public struct SemiStaticSchool : ISharedComponentData
    {
        public int schoolID;
        public float couzinDirectionWeight;
        public float centroidFollowingDirectionWeight;
        public float targetFollowingWeight;
        public int minCentroidDistance;
        public int maxCentroidDistance;
        public float alpha;
        public float rho;


        public float obstacleAvoidance;
        public float acceleration;
        public float normalSpeed;
        public float rotationSpeed;
        public float obstacleAvoidRotation;
        public float targetFollowing;

        //Species :: alpha, rho and preyMask are per species, so every school of a species must agree on them
        public int speciesID;
        public uint preyMask;

        public float informedFraction;
        public float leaderReselectInterval;
    }

    // Component that stores dynamic school data, things that are going to be changed constantly
    // IComponentData vr. ISharedComponentData :: As opposed to ISharedComponents, IComponents are designed to be used for an individual entity, and is good to use for vraibles that change often
    //  The centroid is something that is shared with the whole school but it changes constantly, that is why its an IComponents instead of  a ISharedComponent 
    public struct DynamicSchool : IComponentData
    {
        public Vector3 centroid;
        

    }

    //Stores data that each fish uses and changes individually
    public struct Fish : IComponentData
    {
        public float currentSpeed;
        public bool goToCentroid;

        public bool isInformed;
        public float3 targetPosition;

        //Fallback :: written by TargetSystem, used by PerceptionSystem when this fish has no leader in range
        public bool hasFallbackTarget;
        public float3 fallbackTarget;   //a random waypoint, picked once per epoch
    }
}