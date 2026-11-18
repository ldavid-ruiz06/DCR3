using Unity.Entities;
using UnityEngine;

namespace DCR2
{
    // [CENTROID-MODE] Chooses whether a school's centroid follows its fish or stays where the school spawned.
    public enum CentroidMode : byte
    {
        Static, // centroid keeps its spawn position for the whole run
        Moving, // centroid is recalculated every frame from the fish positions (original behaviour)
    }

    // Singleton read every frame by FishSystem (centroid jobs) and SchoolManagerSystem (SchoolRecord.centroid refresh).
    public struct CentroidSettings : IComponentData
    {
        public CentroidMode mode;

        // Used when the scene has no CentroidModeAuthoring
        public const CentroidMode DefaultMode = CentroidMode.Static;
    }

    // Put this on ONE GameObject in the subscene (for example the one that holds the school manager).
    // With the subscene open for editing, changing the mode during Play mode re-bakes it and takes effect next frame.
    // From code: SystemAPI.SetSingleton(new CentroidSettings { mode = CentroidMode.Moving });
    public class CentroidModeAuthoring : MonoBehaviour
    {
        public CentroidMode mode = CentroidSettings.DefaultMode;

        class Baker : Baker<CentroidModeAuthoring>
        {
            public override void Bake(CentroidModeAuthoring authoring)
            {
                var entity = GetEntity(TransformUsageFlags.None);
                AddComponent(entity, new CentroidSettings { mode = authoring.mode });
            }
        }
    }
}
