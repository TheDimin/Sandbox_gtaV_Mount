using System;
using System.Collections.Generic;
using System.IO;
using GtaV.ManagedReader;
using NVector3 = System.Numerics.Vector3;

namespace GtaV;

internal sealed class PedestrianCrossings( MountArchive archive )
{
	const int Size = 512;
	const int Grid = 32;
	const int WorldMin = -8192;
	readonly Dictionary<int, Crossing[]> cache = new();

	internal readonly record struct Crossing( uint From, uint To, NVector3 Start, NVector3 End, bool Bidirectional );

	internal Crossing[] ReadTile( float left, float bottom, float size )
	{
		float right = left + size, top = bottom + size;
		List<Crossing> result = null;
		for ( int y = Coordinate( bottom ); y <= Coordinate( top ); y++ )
		for ( int x = Coordinate( left ); x <= Coordinate( right ); x++ )
		{
			foreach ( var crossing in ReadRegion( x + y * Grid ) )
			{
				var p = crossing.Start;
				if ( p.X >= left && p.X < right && p.Y >= bottom && p.Y < top )
					(result ??= new()).Add( crossing );
			}
		}
		return result?.ToArray() ?? [];
	}

	Crossing[] ReadRegion( int id )
	{
		if ( cache.TryGetValue( id, out var cached ) ) return cached;
		try
		{
			var source = archive.ReadRoadRegion( id );
			if ( source is null || source.PedestrianNodeCount == 0 ) return cache[id] = [];
			Dictionary<int, PackedRoadRegion> neighbours = new() { [id] = source };
			var crossings = new HashSet<Crossing>();
			for ( int i = source.VehicleNodeCount; i < source.VehicleNodeCount + source.PedestrianNodeCount; i++ )
			{
				var from = source.GetPedestrianNode( i );
				if ( !from.IsStreetCrossing ) continue;
				for ( int j = 0; j < from.LinkCount; j++ )
				{
					uint address = source.GetLink( from.FirstLink + j ).Address;
					int region = PackedRoadRegion.RegionOf( address ), index = PackedRoadRegion.IndexOf( address );
					if ( region >= Grid * Grid || address == from.Address ) continue;
					if ( !neighbours.TryGetValue( region, out var target ) ) neighbours[region] = target = archive.ReadRoadRegion( region );
					if ( target is null || !target.IsPedestrianNode( index ) ) continue;
					var to = target.GetPedestrianNode( index );
					if ( !to.IsStreetCrossing || from.Position == to.Position ) continue;
					bool reverse = HasLink( target, to, from.Address );
					if ( reverse && from.Address > address ) continue;
					crossings.Add( new( from.Address, address, from.Position, to.Position, reverse ) );
				}
			}
			var result = new Crossing[crossings.Count];
			crossings.CopyTo( result );
			return cache[id] = result;
		}
		catch ( Exception e ) when ( e is IOException or InvalidDataException )
		{
			WorldSession.StreamingLog.Warning( $"GTA pedestrian crossing region {id}: {e.Message}" );
			return cache[id] = [];
		}
	}

	static bool HasLink( PackedRoadRegion region, PackedRoadRegion.Node from, uint target )
	{
		for ( int i = 0; i < from.LinkCount; i++ )
			if ( region.GetLink( from.FirstLink + i ).Address == target ) return true;
		return false;
	}

	static int Coordinate( float metres ) => Math.Clamp( (int)MathF.Floor( (metres - WorldMin) / Size ), 0, Grid - 1 );
}
