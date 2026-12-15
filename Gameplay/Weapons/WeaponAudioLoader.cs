using System;
using System.Globalization;
using System.Threading.Tasks;
using GtaV.ManagedReader;
using Sandbox;
using Sandbox.Mounting;

namespace GtaV;

internal sealed class WeaponAudioLoader( uint cue = 0, int layerIndex = -1 ) : ResourceLoader<GtaMount>
{
	internal const string RootPath = "weapon-audio";

	internal static string PathFor( VehicleAudioCatalog.WeaponAudioLayer layer ) =>
		FormattableString.Invariant( $"mount://gtav/{RootPath}/{layer.Root:x8}-{layer.Index}.sound" );

	protected override Sandbox.Mounting.ResourceLoader ResolveChild( string name, out ResourceType type )
	{
		type = ResourceType.GameResource;
		if ( cue != 0 || name.Length < 14 || !name.EndsWith( ".sound", StringComparison.OrdinalIgnoreCase ) ||
			!uint.TryParse( name.AsSpan( 0, 8 ), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint id ) || id == 0 )
			return null;
		if ( name.Length == 14 ) return new WeaponAudioLoader( id );
		if ( name[8] != '-' || !int.TryParse( name.AsSpan( 9, name.Length - 15 ), NumberStyles.None, CultureInfo.InvariantCulture, out int index ) )
			return null;
		return new WeaponAudioLoader( id, index );
	}

	protected override Task<object> LoadAsync() =>
		cue == 0 ? Task.FromResult<object>( null ) : Host.LoadWeaponSampleAsync( cue, layerIndex, Path );
}
