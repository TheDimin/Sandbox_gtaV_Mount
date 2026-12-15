using Sandbox;
using Sandbox.Mounting;

namespace GtaV;

internal sealed class TrevorClothing( string title, string model, Clothing.ClothingCategory category, Clothing.Slots slots )
	: ResourceLoader<GtaMount>
{
	protected override object Load() => slots == Clothing.Slots.None
		? new Clothing { Title = title, Type = Clothing.ClothingType.PlayerModel, BodyModel = model, BodyTags = ["trevor"] }
		: new Clothing { Title = title, Category = category, SlotsOver = slots, ConditionalModels = new() { ["trevor"] = model } };

	internal static void Register( MountContext context )
	{
		const string character = "characters/trevor";
		context.Add( ResourceType.Model, $"models/{character}", new AssetLoader( new( Kind.Character, 0, 0, character ) ) );
		TrevorNpcPrefab.Register( context );
		context.Add( ResourceType.Model, $"models/{character}/body", new AssetLoader( new( Kind.CharacterBody, 0, 0, $"{character}/body" ) ) );
		context.Add( ResourceType.GameResource, "clothing/trevor/body.clothing",
			new TrevorClothing( "Trevor", $"mount://gtav/models/{character}/body.vmdl", Clothing.ClothingCategory.Skin, Clothing.Slots.None ) );

		foreach ( var (garment, name, category, slots) in new[]
		{
			(TrevorGarment.Shirt, "shirt", Clothing.ClothingCategory.Shirt, Clothing.Slots.Chest | Clothing.Slots.LeftArm | Clothing.Slots.RightArm),
			(TrevorGarment.Pants, "pants", Clothing.ClothingCategory.Trousers, Clothing.Slots.Groin | Clothing.Slots.LeftThigh | Clothing.Slots.RightThigh
				| Clothing.Slots.LeftKnee | Clothing.Slots.RightKnee | Clothing.Slots.LeftShin | Clothing.Slots.RightShin),
			(TrevorGarment.Shoes, "shoes", Clothing.ClothingCategory.Shoes, Clothing.Slots.LeftFoot | Clothing.Slots.RightFoot)
		} )
		{
			for ( uint variant = 0; variant < 2; variant++ )
			{
				char letter = (char)('a' + variant);
				string model = $"{character}/{name}_{letter}";
				context.Add( ResourceType.Model, $"models/{model}", new AssetLoader( new( Kind.CharacterGarment, variant, (uint)garment, model ) ) );
				context.Add( ResourceType.GameResource, $"clothing/trevor/{name}_{letter}.clothing",
					new TrevorClothing( $"Trevor {name} {char.ToUpperInvariant( letter )}", $"mount://gtav/models/{model}.vmdl", category, slots ) );
			}
		}
	}
}
