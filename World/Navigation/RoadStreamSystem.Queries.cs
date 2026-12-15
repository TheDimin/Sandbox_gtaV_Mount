using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using GtaV.ManagedReader;
using Sandbox;
using NVector3 = System.Numerics.Vector3;

namespace GtaV;

internal sealed partial class RoadStreamSystem
{
	const float SnapRadius = 80;
	const float SnapHeight = 14;
	const int SearchLimit = 32768;

	readonly record struct SearchNode( uint Parent, float Cost, float LaneCenter );
	readonly record struct RoadPoint( PackedRoadRegion.Node Node, float LaneCenter );

	public GtaRoadRoute FindRoute( Vector3 start, Vector3 forward, Vector3 target, CancellationToken cancellation )
	{
		var regions = Volatile.Read( ref snapshot );
		float units = PacketReader.UnitsPerMetre;
		try
		{
			if ( !FindNearest( regions, start / units, forward, out var from ) ) return null;
			bool hasTarget = FindNearest( regions, target / units, default, out var to );
			return Search( regions, from, to, hasTarget, target / units, cancellation );
		}
		catch ( InvalidDataException )
		{
			return null;
		}
	}

	static GtaRoadRoute Search( PackedRoadRegion[] regions, PackedRoadRegion.Node start,
		PackedRoadRegion.Node end, bool hasTarget, NVector3 requested, CancellationToken cancellation )
	{
		var open = new PriorityQueue<(uint Address, float Cost), float>();
		var nodes = new Dictionary<uint, SearchNode> { [start.Address] = new( start.Address, 0, 0 ) };
		uint closest = start.Address;
		bool complete = false;
		var target = hasTarget ? end.Position : requested;
		float closestDistance = NVector3.DistanceSquared( start.Position, target );
		open.Enqueue( (start.Address, 0), 0 );

		int visited = 0;
		while ( visited < SearchLimit && open.TryDequeue( out var item, out _ ) )
		{
			if ( nodes[item.Address].Cost != item.Cost ) continue;
			if ( (++visited & 127) == 0 ) cancellation.ThrowIfCancellationRequested();

			Resolve( regions, item.Address, out var region, out var node );
			if ( hasTarget && item.Address == end.Address )
			{
				complete = true;
				closest = item.Address;
				break;
			}
			float distance = NVector3.DistanceSquared( node.Position, target );
			if ( distance < closestDistance ) (closest, closestDistance) = (item.Address, distance);

			for ( int i = 0; i < node.LinkCount; ++i )
			{
				var link = region.GetLink( node.FirstLink + i );
				if ( !link.IsDrivable || !Resolve( regions, link.Address, out _, out var next ) ) continue;
				float step = NVector3.Distance( node.Position, next.Position );
				float cost = item.Cost + MathF.Max( step, link.Distance );
				if ( nodes.TryGetValue( link.Address, out var old ) && old.Cost <= cost ) continue;
				nodes[link.Address] = new( item.Address, cost, link.LaneCenter );
				open.Enqueue( (link.Address, cost), cost + NVector3.Distance( next.Position, target ) );
			}
		}

		cancellation.ThrowIfCancellationRequested();
		if ( closest == start.Address && !complete ) return null;
		var route = new List<RoadPoint>();
		for ( uint address = closest; ; address = nodes[address].Parent )
		{
			Resolve( regions, address, out _, out var node );
			route.Add( new( node, nodes[address].LaneCenter ) );
			if ( address == start.Address ) break;
		}
		route.Reverse();
		var points = new GtaRoadWaypoint[route.Count];
		for ( int i = 0; i < points.Length; ++i )
		{
			var point = route[i].Node.Position;
			NVector3 offset = default;
			int count = 0;
			if ( i > 0 )
			{
				offset += LaneOffset( route[i - 1].Node.Position, point, route[i].LaneCenter );
				++count;
			}
			if ( i + 1 < route.Count )
			{
				offset += LaneOffset( point, route[i + 1].Node.Position, route[i + 1].LaneCenter );
				++count;
			}
			points[i] = new( route[i].Node.Address, (Vector3)(point + offset / Math.Max( count, 1 )) * PacketReader.UnitsPerMetre );
		}
		return new( points, complete );
	}

	static NVector3 LaneOffset( NVector3 from, NVector3 to, float offset )
	{
		var delta = to - from;
		var right = new NVector3( delta.Y, -delta.X, 0 );
		float length = right.Length();
		return length > 0.001f ? right * (offset / length) : default;
	}

	static bool FindNearest( PackedRoadRegion[] regions, NVector3 point, NVector3 heading, out PackedRoadRegion.Node best )
	{
		best = default;
		bool found = false;
		float max = SnapRadius * SnapRadius;
		float bestScore = float.PositiveInfinity;
		for ( int y = Coordinate( point.Y - SnapRadius ); y <= Coordinate( point.Y + SnapRadius ); ++y )
		for ( int x = Coordinate( point.X - SnapRadius ); x <= Coordinate( point.X + SnapRadius ); ++x )
		{
			if ( regions[x + y * GridSize] is not { } region ) continue;
			for ( int i = 0; i < region.VehicleNodeCount; ++i )
			{
				var node = region.GetNode( i );
				var delta = node.Position - point;
				float horizontal = delta.X * delta.X + delta.Y * delta.Y;
				if ( !node.IsRoad || horizontal > max || MathF.Abs( delta.Z ) > SnapHeight ) continue;
				float score = horizontal + 4 * delta.Z * delta.Z;
				if ( NVector3.Dot( heading, delta ) < -1 ) score += 16;
				if ( score >= bestScore ) continue;
				best = node;
				bestScore = score;
				found = true;
			}
		}
		return found;
	}

	static bool Resolve( PackedRoadRegion[] regions, uint address, out PackedRoadRegion region, out PackedRoadRegion.Node node )
	{
		node = default;
		int id = PackedRoadRegion.RegionOf( address );
		int index = PackedRoadRegion.IndexOf( address );
		region = (uint)id < regions.Length ? regions[id] : null;
		return region is not null && (uint)index < region.VehicleNodeCount && (node = region.GetNode( index )).IsRoad;
	}
}
