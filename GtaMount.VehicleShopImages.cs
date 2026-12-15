using System;
using System.Collections.Generic;

namespace GtaV;

public sealed partial class GtaMount
{
	internal static void IndexVehicleShopImage( string path, Dictionary<string, (string Path, int Priority)> images )
	{
		int separator = path.IndexOf( '/' );
		if ( separator <= 0 ) return;

		var dictionary = path.AsSpan( 0, separator );
		int priority = dictionary switch
		{
			_ when dictionary.StartsWith( "lgm_", StringComparison.Ordinal ) => 0,
			_ when dictionary.StartsWith( "sssa_", StringComparison.Ordinal ) => 1,
			_ when dictionary.StartsWith( "candc_", StringComparison.Ordinal ) => 2,
			_ when dictionary.StartsWith( "elt_", StringComparison.Ordinal ) => 3,
			_ when dictionary.StartsWith( "dock_", StringComparison.Ordinal ) => 4,
			_ when dictionary.StartsWith( "lsc_", StringComparison.Ordinal ) || dictionary is "mba_vehicles" or "mpaircraft" => 5,
			_ => -1
		};
		if ( priority < 0 ) return;

		string name = path[(separator + 1)..];
		if ( !images.TryGetValue( name, out var current ) || priority < current.Priority
			|| (priority == current.Priority && string.CompareOrdinal( path, current.Path ) < 0) )
			images[name] = (path, priority);
	}
}
