#if !GTAV_STOCK_ENGINE
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GtaV.ManagedReader;
using Nav;
using Sandbox.Engine.Resources;
using Sandbox.Navigation;
using NativeMesh = Sandbox.Navigation.NavMesh;
using NVector3 = System.Numerics.Vector3;

namespace GtaV;

internal static class NavigationTileImport
{
	const int GridSize = 100;
	const int WorldOriginTile = 40;

	readonly record struct Fragment( int Polygon, int[] Corners );
	readonly record struct LinkTypes( NavMeshLinkType Climb, NavMeshLinkType Drop, NavMeshLinkType Ladder );
	enum Surface : byte { Ground, Pavement, Road, Track, ShallowWater, Water, Interior, Steep }
	internal static ulong CrossingAttachmentFilter( byte firstArea ) => ~(1ul << (firstArea + (int)Surface.Pavement));

	internal static NavMeshAreaDefinition[] CreateAreas() =>
	[
		Area( "ground", 1.5f, new( 0.18f, 0.32f, 0.48f ) ),
		Area( "pavement", 1f, new( 0.17f, 0.68f, 0.33f ) ),
		Area( "road", 6f, new( 0.82f, 0.39f, 0.14f ) ),
		Area( "rail_track", 12f, new( 0.63f, 0.23f, 0.15f ) ),
		Area( "shallow_water", 3f, new( 0.18f, 0.57f, 0.68f ) ),
		Area( "water", 8f, new( 0.13f, 0.32f, 0.80f ) ),
		Area( "interior", 1f, new( 0.45f, 0.39f, 0.65f ) ),
		Area( "steep_ground", 2f, new( 0.65f, 0.54f, 0.25f ) )
	];

	static NavMeshAreaDefinition Area( string name, float cost, Color color )
	{
		var area = new NavMeshAreaDefinition { CostMultiplier = cost, Color = color };
		area.SetResourceIdentity( $"gtav/navigation/{name}.navarea" );
		return area;
	}

	static Surface GetSurface( PackedNavMesh.Polygon polygon )
	{
		if ( polygon.IsWater ) return polygon.IsShallow ? Surface.ShallowWater : Surface.Water;
		if ( polygon.IsTrainTrack ) return Surface.Track;
		if ( polygon.IsPavement ) return Surface.Pavement;
		if ( polygon.IsRoad ) return Surface.Road;
		if ( polygon.IsSteep ) return Surface.Steep;
		return polygon.IsInterior ? Surface.Interior : Surface.Ground;
	}

	internal static (int X, int Y) Coordinates( int id ) => (id % GridSize - WorldOriginTile, id / GridSize - WorldOriginTile);

	internal static NativeMesh.ImportedTile Create( PackedNavMesh source, NavSettings settings, byte firstArea, NavMeshLinkType climb, NavMeshLinkType drop, NavMeshLinkType ladder )
	{
		if ( source is null || source.PolygonCount == 0 ) return null;
		var (x, y) = Coordinates( source.Id );
		var vertices = new NVector3[source.VertexCount];
		for ( int i = 0; i < vertices.Length; ++i ) vertices[i] = source.GetVertex( i ) * PacketReader.UnitsPerMetre;

		var fragments = new List<Fragment>( source.PolygonCount );
		var polygons = new PackedNavMesh.Polygon[source.PolygonCount];
		var ranges = new (int First, int Count)[polygons.Length];
		var sourceVertices = new int[polygons.Length][];
		for ( int i = 0; i < polygons.Length; ++i )
		{
			var polygon = polygons[i] = source.GetPolygon( i );
			if ( !polygon.Walkable ) continue;
			int[] corners = sourceVertices[i] = new int[polygon.VertexCount];
			for ( int j = 0; j < corners.Length; ++j ) corners[j] = source.GetVertexIndex( polygon, j );
			int first = fragments.Count;
			Split( i, corners, vertices, fragments );
			ranges[i] = (first, fragments.Count - first);
		}
		if ( fragments.Count == 0 ) return null;
		if ( fragments.Count > settings.MaxTilePolygons )
			throw new InvalidDataException( $"GTA navigation region {source.Id} exceeds the tile polygon limit." );

		var polyVertices = new ushort[fragments.Count * Poly.MaxVerts];
		var neighbors = new ushort[polyVertices.Length];
		Array.Fill( polyVertices, Poly.Wall );
		Array.Fill( neighbors, Poly.Wall );
		var areas = new byte[fragments.Count];
		var imported = new List<ImportedPortal>();
		var traversals = new HashSet<NativeMesh.ImportedTraversal>();
		var types = new LinkTypes( climb, drop, ladder );
		Span<NVector3> shape = stackalloc NVector3[Poly.MaxVerts];
		for ( int i = 0; i < fragments.Count; ++i )
		{
			var piece = fragments[i];
			var polygon = polygons[piece.Polygon];
			areas[i] = (byte)(firstArea + (byte)GetSurface( polygon ));
			var corners = sourceVertices[piece.Polygon];
			int offset = i * Poly.MaxVerts;
			for ( int j = 0; j < piece.Corners.Length; ++j )
			{
				int a = piece.Corners[j], b = piece.Corners[(j + 1) % piece.Corners.Length];
				polyVertices[offset + j] = (ushort)corners[a];
				int sourceEdge = (a + 1) % corners.Length == b ? a : (b + 1) % corners.Length == a ? b : -1;
				if ( sourceEdge < 0 )
				{
					var (first, count) = ranges[piece.Polygon];
					for ( int k = first; k < first + count; ++k )
					{
						if ( k != i && HasEdge( fragments[k].Corners, b, a ) )
						{
							neighbors[offset + j] = (ushort)k;
							break;
						}
					}
					continue;
				}

				var connection = source.GetConnection( polygon, sourceEdge );
				if ( connection.Disabled || connection.Mesh >= GridSize * GridSize || connection.Polygon == PackedNavMesh.NoPolygon ) continue;
				var start = vertices[corners[a]];
				var end = vertices[corners[b]];
				if ( connection.Type != 0 )
				{
					var midpoint = (start + end) * 0.5f;
					AddTraversal( traversals, source.Id, piece.Polygon, connection.Mesh, connection.Polygon,
						midpoint, midpoint, connection.Type == 3 ? types.Drop : types.Climb, penalty: EdgePenalty( connection.Type ) );
					continue;
				}

				if ( connection.Mesh != source.Id )
				{
					var (targetX, targetY) = Coordinates( connection.Mesh );
					int side = targetX > x ? 0 : targetX < x ? 2 : targetY > y ? 1 : 3;
					neighbors[offset + j] = (ushort)(Poly.Border + side);
					imported.Add( new( i, j, targetX, targetY, connection.Polygon ) );
					continue;
				}

				if ( (uint)connection.Polygon >= (uint)ranges.Length ) continue;
				var (targetFirst, targetCount) = ranges[connection.Polygon];
				float best = 0;
				for ( int k = targetFirst; k < targetFirst + targetCount; ++k )
				{
					var target = fragments[k].Corners;
					var indices = sourceVertices[connection.Polygon];
					for ( int m = 0; m < target.Length; ++m ) shape[m] = vertices[indices[target[m]]];
					if ( !ImportedGeometry.Overlap( start, end, shape[..target.Length], out float lo, out float hi ) || hi - lo <= best ) continue;
					best = hi - lo;
					neighbors[offset + j] = (ushort)k;
				}
			}
		}

		for ( int i = 0; i < polygons.Length; ++i )
		{
			if ( ranges[i].Count == 0 ) continue;
			var polygon = polygons[i];
			for ( int j = 0; j < polygon.LinkCount; ++j )
			{
				var link = source.GetSpecialLink( polygon, j );
				if ( link.Disabled || link.FromMesh != source.Id || link.FromPolygon != i || link.ToMesh >= GridSize * GridSize ) continue;
				var type = link.Type switch { 1 or 2 => types.Ladder, 3 => types.Climb, _ => null };
				float heading = link.Flags * (MathF.Tau / byte.MaxValue);
				var facing = link.Type is 1 or 2 ? new NVector3( -MathF.Sin( heading ), MathF.Cos( heading ), 0 ) : default;
				AddTraversal( traversals, link.FromMesh, link.FromPolygon, link.ToMesh, link.ToPolygon,
					link.Start * PacketReader.UnitsPerMetre, link.End * PacketReader.UnitsPerMetre, type, facing );
			}
		}

		var tile = new TileAssembler().Create( x, y, vertices, polyVertices, neighbors, areas, settings, out var error,
			fragments.Select( f => f.Polygon ).ToArray(), imported.ToArray() );
		return tile is null ? throw new InvalidDataException( error ) : new( tile, traversals.ToArray() );
	}

	static float EdgePenalty( int type ) => (type switch { 1 => 400f, 2 => 800f, 3 => 100f, _ => 0f }) * (PacketReader.UnitsPerMetre / 5f);

	static void AddTraversal( HashSet<NativeMesh.ImportedTraversal> links, int fromMesh, int fromPoly, int toMesh, int toPoly,
		NVector3 start, NVector3 end, NavMeshLinkType type, NVector3 facing = default, float penalty = 0 )
	{
		if ( type is null || toPoly == PackedNavMesh.NoPolygon ) return;
		var (x, y) = Coordinates( fromMesh );
		var (tx, ty) = Coordinates( toMesh );
		var link = NavLink.Create( start, end, 8, bidirectional: false );
		link.ImportedStart = new( x, y, fromPoly );
		link.ImportedEnd = new( tx, ty, toPoly );
		link.ImportedFacing = facing;
		link.ImportedPenalty = penalty;
		links.Add( new( link, type ) );
	}

	static bool HasEdge( int[] corners, int first, int second )
	{
		for ( int i = 0; i < corners.Length; ++i )
			if ( corners[i] == first && corners[(i + 1) % corners.Length] == second ) return true;
		return false;
	}

	static void Split( int index, int[] indices, NVector3[] vertices, List<Fragment> result )
	{
		var corners = Enumerable.Range( 0, indices.Length ).ToList();
		for ( int i = corners.Count - 1; i > 0; --i )
			if ( vertices[indices[corners[i]]] == vertices[indices[corners[i - 1]]] ) corners.RemoveAt( i );
		if ( corners.Count > 2 && vertices[indices[corners[0]]] == vertices[indices[corners[^1]]] ) corners.RemoveAt( corners.Count - 1 );
		if ( corners.Count < 3 ) return;

		NVector3 Position( int i ) => vertices[indices[corners[i]]];
		var origin = Position( 0 );
		float area = 0;
		for ( int j = 1; j + 1 < corners.Count; ++j ) area += ImportedGeometry.Cross( Position( j ) - origin, Position( j + 1 ) - origin );
		if ( MathF.Abs( area ) <= 0.0001f ) return;
		if ( area > 0 ) corners.Reverse();

		bool convex = true;
		for ( int j = 0; j < corners.Count && convex; ++j )
		{
			var a = Position( j );
			var b = Position( (j + 1) % corners.Count );
			var c = Position( (j + 2) % corners.Count );
			convex = ImportedGeometry.Cross( b - a, c - b ) <= 0.0001f;
		}
		if ( convex && corners.Count <= Poly.MaxVerts )
		{
			result.Add( new( index, corners.ToArray() ) );
			return;
		}

		int first = result.Count;
		while ( corners.Count > 3 )
		{
			bool found = false;
			for ( int j = 0; j < corners.Count; ++j )
			{
				int previous = (j + corners.Count - 1) % corners.Count, next = (j + 1) % corners.Count;
				var a = Position( previous );
				var b = Position( j );
				var c = Position( next );
				if ( ImportedGeometry.Cross( b - a, c - b ) >= -0.0001f ) continue;
				bool contains = false;
				for ( int k = 0; k < corners.Count && !contains; ++k )
				{
					if ( k == previous || k == j || k == next ) continue;
					var p = Position( k );
					contains = ImportedGeometry.Cross( b - a, p - a ) <= 0 && ImportedGeometry.Cross( c - b, p - b ) <= 0
						&& ImportedGeometry.Cross( a - c, p - c ) <= 0;
				}
				if ( contains ) continue;
				result.Add( new( index, [corners[previous], corners[j], corners[next]] ) );
				corners.RemoveAt( j );
				found = true;
				break;
			}
			if ( found ) continue;
			result.RemoveRange( first, result.Count - first );
			return;
		}
		result.Add( new( index, corners.ToArray() ) );
	}
}

#endif
