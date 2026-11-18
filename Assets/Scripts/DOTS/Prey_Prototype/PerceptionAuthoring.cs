// using Unity.Entities;
// using UnityEngine;

// namespace DCR2
// {
//     //Put this on every fish prefab, It bakes the Perception component (defined in
//     //PerceptionSystem.cs) into the fish, so the fish is ready for the perception pass from its first frame.

//     //Note :: There is nothing to set here. Perception holds no settings: PerceptionSystem overwrites it every frame.
//     [DisallowMultipleComponent]
//     public class PerceptionAuthoring : MonoBehaviour
//     {
//         class Baker : Baker<PerceptionAuthoring>
//         {
//             public override void Bake(PerceptionAuthoring authoring)
//             {
//                 //None :: Perception doesn't need any transform data. FishAuthoring on the same GameObject already asks for
//                 //Dynamic, and the flags from both bakers are combined, so this doesn't downgrade anything
//                 var entity = GetEntity(TransformUsageFlags.None);

//                 //Adds an empty Perception component to this entity
//                 AddComponent(entity, new Perception());
//             }
//         }
//     }
// }
