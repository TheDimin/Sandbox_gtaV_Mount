using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using NumericsVector3 = System.Numerics.Vector3;

namespace GtaV.ManagedReader;

internal readonly record struct WorldZone( string Name, NumericsVector3 Min, NumericsVector3 Max )
{
	float Volume => (Max.X - Min.X) * (Max.Y - Min.Y) * (Max.Z - Min.Z);

	internal bool Contains( NumericsVector3 p ) =>
		p.X >= Min.X && p.X < Max.X && p.Y >= Min.Y && p.Y < Max.Y && p.Z >= Min.Z && p.Z < Max.Z;

	internal static WorldZone[] Read( ArchiveIndex index, ArchiveContent content )
	{
		if ( index.Find( ArchiveIndex.HashName( "popzone" ), ".ipl" ) is not { } file ) return [];

		using var reader = new StringReader( Encoding.UTF8.GetString( content.Extract( file ) ) );
		var zones = new List<WorldZone>();
		var bounds = new float[6];
		while ( reader.ReadLine() is { } line )
		{
			var fields = line.Split( ',', StringSplitOptions.TrimEntries );
			if ( fields.Length < 8 || fields[0].Length == 0 ) continue;
			bool valid = true;
			for ( int i = 0; i < bounds.Length; i++ )
				valid &= float.TryParse( fields[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out bounds[i] ) && float.IsFinite( bounds[i] );
			if ( valid ) zones.Add( new( fields[0], new( bounds[0], bounds[1], bounds[2] ), new( bounds[3], bounds[4], bounds[5] ) ) );
		}
		return zones.OrderBy( zone => zone.Volume ).ToArray();
	}
}
