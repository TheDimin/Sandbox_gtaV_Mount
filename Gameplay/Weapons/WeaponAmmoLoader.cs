using GtaV.ManagedReader;
using Sandbox;
using Sandbox.Mounting;

namespace GtaV;

internal sealed class WeaponAmmoLoader( WeaponDefinitions.AmmoDefinition ammo ) : ResourceLoader<GtaMount>
{
	internal static string PathFor( string name ) => $"weapon-ammo/{name.ToLowerInvariant()}.ammo";

	protected override object Load()
	{
		return new MountedAmmoResource( ammo.NetworkCapacity )
		{
			Title = ammo.Name["AMMO_".Length..].Replace( '_', ' ' ),
			MaxReserve = ammo.Capacity
		};
	}

	sealed class MountedAmmoResource( int? networkCapacity ) : BaseAmmoResource
	{
		public override int MaxReserve
		{
			get => Networking.IsActive ? networkCapacity ?? base.MaxReserve : base.MaxReserve;
			set => base.MaxReserve = value;
		}
	}
}
