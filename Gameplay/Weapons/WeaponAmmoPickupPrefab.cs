using GtaV.ManagedReader;
using Sandbox;
using Sandbox.Mounting;

namespace GtaV;

internal sealed class WeaponAmmoPickupPrefab( WeaponDefinitions.AmmoPickup pickup ) : ResourceLoader<GtaMount>
{
	PrefabFile prefab;

	protected override object Load()
	{
		string modelPath = $"mount://gtav/models/{pickup.Model}.vmdl";
		var model = Model.Load( modelPath );
		var ammo = GameResource.Load<BaseAmmoResource>( $"mount://gtav/{WeaponAmmoLoader.PathFor( pickup.Award.Ammo )}" );
		if ( !model.IsValid() || model.IsError || !ammo.IsValid() ) return null;

		var builder = new PrefabBuilder().WithName( Path )
			.WithMetadata( "Title", $"{ammo.Title} Ammo" ).WithMetadata( "PreviewModel", modelPath );
		using ( builder.Scope() )
		{
			var root = new GameObject( true, pickup.Name ) { LocalScale = Vector3.One * pickup.Scale };
			root.AddComponent<ModelRenderer>().Model = model;
			var collider = root.AddComponent<BoxCollider>();
			collider.Center = model.Bounds.Center;
			collider.Scale = model.Bounds.Size;
			collider.Static = true;

			var item = root.AddComponent<BaseAmmoPickup>();
			item.DisplayName = $"{ammo.Title} Ammo";
			item.AmmoType = ammo;
			item.Amount = pickup.Award.Amount;
		}
		return prefab = builder.Create();
	}

	protected override void Shutdown() => PrefabBuilder.Destroy( prefab );
}
