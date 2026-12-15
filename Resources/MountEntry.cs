namespace GtaV;

internal enum Kind { Invalid = -2, Scene = 0, Prefab, Model, DictionaryModel, Texture, Collision, Fragment, FragmentGroup, VehicleBody, VehicleWheel, Character, VehicleRoadCollision, CharacterBody, CharacterGarment, VehicleDoorCollision, WeaponHands, ParticleModel }

internal enum TrevorGarment { Shirt, Pants, Shoes }

internal readonly record struct Entry( Kind Kind, uint File, uint Member, string Name )
{
	internal string WeaponId { get; init; }
	internal string MagazineComponent { get; init; }
	internal string WeaponAnimationModel { get; init; }
}
