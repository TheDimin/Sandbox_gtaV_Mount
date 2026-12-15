using System.Threading.Tasks;
using GtaV.ManagedReader;
using Sandbox;
using Sandbox.Mounting;

namespace GtaV;

internal sealed class VehicleOptionsLoader( VehicleArchetypes.Definition definition ) : ResourceLoader<GtaMount>
{
	protected override async Task<object> LoadAsync()
	{
		var options = Host.ReadVehicleOptionsAsync( definition.Model );
		var handling = Host.ReadVehicleHandlingAsync( definition.Model );
		await Task.WhenAll( options, handling );
		await GameTask.MainThread();
		return new MountedVehicleOptions
		{
			Options = options.Result,
			BodyHealth = definition.DefaultBodyHealth,
			CollisionDamageMultiplier = handling.Result?.CollisionDamageMultiplier,
			WeaponDamageMultiplier = handling.Result?.WeaponDamageMultiplier
		};
	}
}
