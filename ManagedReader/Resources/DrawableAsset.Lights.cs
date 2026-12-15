using System;
using System.Collections.Generic;
using static GtaV.ManagedReader.MetaResource;
using Vec3 = System.Numerics.Vector3;

namespace GtaV.ManagedReader;

internal sealed partial class DrawableAsset
{
	internal readonly record struct Fixture( Vec3 Position, Vec3 Direction, Vec3 Color, float Intensity, float Range, float Inner, float Outer );

	internal Fixture[] ReadLights()
	{
		if ( drawableRoot == 0 ) return null;
		var header = resource.At( drawableRoot + 176, 16 );
		int count = Short( header, 8 );
		if ( count == 0 || count > Short( header, 10 ) || count > 4096 ) return null;
		const int stride = 168;
		var pointer = Pointer( header, 0 );
		if ( pointer < RscResource.SystemBase || pointer >= RscResource.GraphicsBase ) return null;
		var rows = resource.Remaining( pointer );
		if ( rows.Length < count * stride ) return null;
		var fixtures = new List<Fixture>( count );
		for ( int i = 0; i < count; i++ )
		{
			var row = rows.Slice( i * stride, stride );
			if ( row[38] is not (1 or 2 or 4) ) continue;
			var position = Vector( row, 8 );
			var color = new Vec3( row[24], row[25], row[26] ) / 255f;
			float intensity = Float( row, 28 ), range = Float( row, 44 );
			if ( !float.IsFinite( position.LengthSquared() ) || color == Vec3.Zero ||
				!float.IsFinite( intensity ) || intensity <= 0 || !float.IsFinite( range ) || range <= 0 ) continue;
			var direction = Vec3.Zero;
			float inner = 0, outer = 0;
			if ( row[38] == 2 )
			{
				direction = Vector( row, 116 );
				inner = Float( row, 140 );
				outer = Float( row, 144 );
				if ( !float.IsFinite( direction.LengthSquared() ) || direction.LengthSquared() < 0.001f ||
					!float.IsFinite( inner ) || !float.IsFinite( outer ) || outer <= 0 ) continue;
				direction = Vec3.Normalize( direction );
				outer = Math.Min( outer, 89f );
				inner = Math.Clamp( inner, 0, outer );
			}
			fixtures.Add( new( position, direction, color, intensity, range, inner, outer ) );
		}
		return fixtures.Count > 0 ? fixtures.ToArray() : null;
	}
}
