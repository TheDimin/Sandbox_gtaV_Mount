using System;
using System.Collections.Generic;
using System.IO;
using static GtaV.ManagedReader.MetaResource;
using NumericsVector3 = System.Numerics.Vector3;

namespace GtaV.ManagedReader;

internal sealed partial class CollisionBounds( RscResource resource )
{
	const int MaxDepth = 64;
	const int BoundSize = 0x70;
	const int ChildMatrixSize = 64;
	const int PolygonSize = 16;
	const uint MapWeaponType = 1u << 1;

	enum Shape : byte { Sphere = 0, Capsule = 1, Geometry = 4, GeometryBvh = 8, Composite = 10 }
	const uint FoliageType = 1u << 19;

	internal readonly record struct FoliageBound( NumericsVector3 Start, NumericsVector3 End, float Radius, bool Conceals );

	readonly record struct Affine( NumericsVector3 X, NumericsVector3 Y, NumericsVector3 Z, NumericsVector3 Translation )
	{
		internal static Affine Identity => new( NumericsVector3.UnitX, NumericsVector3.UnitY, NumericsVector3.UnitZ, NumericsVector3.Zero );
		internal static Affine Read( ReadOnlySpan<byte> data ) =>
			new( Vector( data, 0 ), Vector( data, 16 ), Vector( data, 32 ), Vector( data, 48 ) );

		internal NumericsVector3 Axes( NumericsVector3 point ) => X * point.X + Y * point.Y + Z * point.Z;
		internal NumericsVector3 Point( NumericsVector3 point ) => Axes( point ) + Translation;
		internal Affine Compose( in Affine next ) => new( Axes( next.X ), Axes( next.Y ), Axes( next.Z ), Point( next.Translation ) );
	}

	readonly ref struct ChildList
	{
		internal ReadOnlySpan<byte> Pointers { get; }
		internal ReadOnlySpan<byte> Matrices { get; }
		internal ReadOnlySpan<byte> ChildFlags { get; }
		internal int Count => Pointers.Length / sizeof(ulong);

		internal ChildList( RscResource resource, ulong pointer )
		{
			var row = resource.At( pointer + BoundSize, 0x32 );
			int count = Short( row, 0x30 );
			Pointers = resource.Array( Pointer( row, 0 ), count, sizeof(ulong) );
			if ( count != 0 && Pointers.IsEmpty ) throw new InvalidDataException( "Composite collision bound has no child list." );
			ulong matrices = Pointer( row, 8 );
			if ( matrices == 0 ) matrices = Pointer( row, 16 );
			Matrices = resource.Array( matrices, count, ChildMatrixSize );
			ChildFlags = resource.Array( Pointer( row, 0x20 ), count, sizeof(ulong) );
		}

		internal uint TypeFlagsAt( int index ) => ChildFlags.IsEmpty ? 0 : Word( ChildFlags, index * sizeof(ulong) );
		internal ulong PointerAt( int index ) => Pointer( Pointers, index * sizeof(ulong) );
		internal Affine TransformAt( int index ) => Matrices.IsEmpty ? Affine.Identity : Affine.Read( Matrices[(index * ChildMatrixSize)..] );
		internal bool IsFoliage( int index ) => (TypeFlagsAt( index ) & FoliageType) != 0;
	}

	internal NumericsVector3 ReadChildMaximum( ulong root, int index, int expectedCount )
	{
		if ( root == 0 || (Shape)resource.At( root, BoundSize )[0x10] != Shape.Composite ) return default;
		var children = new ChildList( resource, root );
		if ( children.Count != expectedCount || (uint)index >= (uint)children.Count ) return default;
		ulong child = children.PointerAt( index );
		return child == 0 ? default : Vector( resource.At( child, BoundSize ), 0x20 );
	}

	internal void Write( BinaryWriter output, ulong root, bool hulls = false, List<FoliageBound> foliage = null )
	{
		var stream = output.BaseStream;
		long start = stream.Position;
		output.Write( 0 );
		if ( root == 0 ) return;

		Span<ulong> path = stackalloc ulong[MaxDepth];
		Span<Affine> transforms = stackalloc Affine[MaxDepth];
		int count = WriteNode( output, root, Affine.Identity, hulls, path, transforms, 0, foliage: foliage, foliageTransform: Affine.Identity );
		WriteCount( output, start, hulls ? -count : count );
	}

	internal bool HasMoverBound( ulong root )
	{
		Span<ulong> path = stackalloc ulong[MaxDepth];
		return HasMoverBound( root, path, 0 );
	}

	bool HasMoverBound( ulong pointer, Span<ulong> path, int depth )
	{
		if ( pointer == 0 ) return false;
		Visit( path, depth, pointer );
		if ( (Shape)resource.At( pointer, BoundSize )[0x10] != Shape.Composite ) return true;

		var children = new ChildList( resource, pointer );
		for ( int i = 0; i < children.Count; i++ )
		{
			if ( children.TypeFlagsAt( i ) != MapWeaponType && HasMoverBound( children.PointerAt( i ), path, depth + 1 ) )
				return true;
		}
		return false;
	}

	internal void ReadTriangles( ulong root, Action<NumericsVector3, NumericsVector3, NumericsVector3, byte> triangle, Action endLeaf,
		bool includeMaterial = false )
	{
		if ( root == 0 ) return;
		Span<ulong> path = stackalloc ulong[MaxDepth];
		WriteNode( null, root, Affine.Identity, false, path, [], 0, triangle, endLeaf, includeMaterial: includeMaterial );
	}

	internal void WriteSelectedHulls( BinaryWriter output, ulong root, ReadOnlySpan<bool> selected, bool requireMatchingCounts = false )
	{
		long start = output.BaseStream.Position;
		output.Write( 0 );
		if ( root == 0 || (Shape)resource.At( root, BoundSize )[0x10] != Shape.Composite ) return;

		var children = new ChildList( resource, root );
		if ( requireMatchingCounts && children.Count != selected.Length ) return;
		Span<ulong> path = stackalloc ulong[MaxDepth];
		Span<Affine> transforms = stackalloc Affine[MaxDepth];
		path[0] = root;
		int count = 0;
		for ( int i = 0; i < Math.Min( children.Count, selected.Length ); i++ )
		{
			if ( !selected[i] ) continue;
			ulong child = children.PointerAt( i );
			if ( child == 0 ) continue;
			transforms[0] = children.TransformAt( i );
			count = checked(count + WriteNode( output, child, Affine.Identity, true, path, transforms, 1 ));
		}
		WriteCount( output, start, -count );
	}

	int WriteNode( BinaryWriter output, ulong pointer, in Affine transform, bool hulls, Span<ulong> path, Span<Affine> transforms, int depth,
		Action<NumericsVector3, NumericsVector3, NumericsVector3, byte> triangle = null, Action endLeaf = null,
		List<FoliageBound> foliage = null, Affine foliageTransform = default, bool foliageOnly = false, bool includeMaterial = false )
	{
		Visit( path, depth, pointer );
		var row = resource.At( pointer, BoundSize );
		var shape = (Shape)row[0x10];
		if ( shape == Shape.Composite )
		{
			var children = new ChildList( resource, pointer );
			int count = 0;
			for ( int i = 0; i < children.Count; i++ )
			{
				if ( children.TypeFlagsAt( i ) == MapWeaponType ) continue;
				ulong child = children.PointerAt( i );
				if ( child == 0 ) continue;
				var placement = children.TransformAt( i );
				var foliagePlacement = foliage is null ? default : foliageTransform.Compose( placement );
				if ( hulls ) transforms[depth] = placement;
				var next = hulls ? transform : transform.Compose( placement );
				count = checked(count + WriteNode( output, child, next, hulls, path, transforms, depth + 1, triangle, endLeaf,
					foliage, foliagePlacement, foliageOnly || (foliage is not null && children.IsFoliage( i )), includeMaterial ));
			}
			return count;
		}

		if ( foliageOnly )
		{
			var center = Vector( row, 0x50 );
			float extent = Float( row, 0x14 );
			switch ( shape )
			{
				case Shape.Sphere:
					AddFoliage( foliage, foliageTransform, center, center, extent, extent );
					break;
				case Shape.Capsule:
					float radius = Float( row, 0x2C );
					var axis = NumericsVector3.UnitY * MathF.Max( 0f, extent - radius );
					AddFoliage( foliage, foliageTransform, center - axis, center + axis, radius, extent );
					break;
				case Shape.GeometryBvh:
					ReadFoliageGeometry( pointer, foliageTransform, foliage );
					break;
			}
			return 0;
		}

		long start = hulls ? output.BaseStream.Position : 0;
		if ( hulls ) output.Write( 0 );
		var triangles = new TriangleWriter( output, transform, hulls ? transforms[..depth] : [], triangle );
		if ( includeMaterial ) triangles.Material = row[0x4C];
		switch ( shape )
		{
			case Shape.Geometry:
			case Shape.GeometryBvh:
				WriteGeometry( pointer, ref triangles, includeMaterial );
				break;
			case Shape.Sphere:
				triangles.Sphere( Vector( row, 0x50 ), Float( row, 0x14 ) );
				break;
			default:
				var min = Vector( row, 0x30 );
				var size = Vector( row, 0x20 ) - min;
				triangles.Box( min, new( size.X, 0, 0 ), new( 0, size.Y, 0 ), new( 0, 0, size.Z ) );
				break;
		}

		if ( !hulls )
		{
			endLeaf?.Invoke();
			return triangles.Count;
		}
		if ( triangles.Count < 2 )
		{
			output.BaseStream.SetLength( start );
			output.BaseStream.Position = start;
			return 0;
		}
		WriteCount( output, start, checked(triangles.Count * 3) );
		return 1;
	}

	void WriteGeometry( ulong pointer, scoped ref TriangleWriter sink, bool includeMaterial )
	{
		var geometry = resource.At( pointer, 0x122 );
		int count = checked((int)Word( geometry, 0xD4 ));
		var polygons = resource.Array( Pointer( geometry, 0x88 ), count, PolygonSize );
		if ( count != 0 && polygons.IsEmpty ) throw new InvalidDataException( "Collision geometry has no polygon list." );
		var vertices = resource.Array( Pointer( geometry, 0xB0 ), checked((int)Word( geometry, 0xD0 )), 6 );
		var quantum = Vector( geometry, 0x90 );
		var center = Vector( geometry, 0xA0 );
		var materialIndices = includeMaterial ? resource.Array( Pointer( geometry, 0x118 ), count, 1 ) : default;
		var materials = includeMaterial ? GeometryMaterials( geometry ) : default;
		byte defaultMaterial = sink.Material;

		for ( int at = 0; at < polygons.Length; at += PolygonSize )
		{
			var polygon = polygons.Slice( at, PolygonSize );
			if ( includeMaterial )
			{
				int polygonIndex = at / PolygonSize;
				int offset = polygonIndex < materialIndices.Length ? materialIndices[polygonIndex] * 8 : -1;
				sink.Material = (uint)offset < (uint)materials.Length ? materials[offset] : defaultMaterial;
			}
			int type = polygon[0] & 7;
			switch ( type )
			{
				case 0:
					sink.Triangle( Vertex( vertices, Short( polygon, 4 ) & 0x7FFF, quantum, center ),
						Vertex( vertices, Short( polygon, 6 ) & 0x7FFF, quantum, center ),
						Vertex( vertices, Short( polygon, 8 ) & 0x7FFF, quantum, center ) );
					break;
				case 1:
					sink.Sphere( Vertex( vertices, Short( polygon, 2 ), quantum, center ), Float( polygon, 4 ) );
					break;
				case 2:
				case 4:
					var a = Vertex( vertices, Short( polygon, 2 ), quantum, center );
					var b = Vertex( vertices, Short( polygon, 8 ), quantum, center );
					float radius = Float( polygon, 4 );
					sink.Cylinder( a, b, radius, caps: type == 4 );
					if ( type == 2 )
					{
						sink.Sphere( a, radius );
						sink.Sphere( b, radius );
					}
					break;
				case 3:
					var p1 = Vertex( vertices, Short( polygon, 4 ), quantum, center );
					var p2 = Vertex( vertices, Short( polygon, 6 ), quantum, center );
					var p3 = Vertex( vertices, Short( polygon, 8 ), quantum, center );
					var p4 = Vertex( vertices, Short( polygon, 10 ), quantum, center );
					var edge = ((p3 + p4) - (p1 + p2)) * 0.5f;
					sink.Box( p1, edge, (p3 - edge) - p1, (p4 - edge) - p1 );
					break;
			}
		}
	}

	static NumericsVector3 Vertex( ReadOnlySpan<byte> vertices, int index, NumericsVector3 quantum, NumericsVector3 center )
	{
		if ( index >= vertices.Length / 6 ) return center;
		int offset = index * 6;
		var position = new NumericsVector3( unchecked((short)Short( vertices, offset )),
			unchecked((short)Short( vertices, offset + 2 )), unchecked((short)Short( vertices, offset + 4 )) );
		return position * quantum + center;
	}

	void ReadFoliageGeometry( ulong pointer, in Affine transform, List<FoliageBound> foliage )
	{
		var geometry = resource.At( pointer, 0xD8 );
		var polygons = resource.Array( Pointer( geometry, 0x88 ), checked((int)Word( geometry, 0xD4 )), PolygonSize );
		var vertices = resource.Array( Pointer( geometry, 0xB0 ), checked((int)Word( geometry, 0xD0 )), 6 );
		var quantum = Vector( geometry, 0x90 );
		var center = Vector( geometry, 0xA0 );
		for ( int at = 0; at < polygons.Length; at += PolygonSize )
		{
			var polygon = polygons.Slice( at, PolygonSize );
			int type = polygon[0] & 7;
			if ( type is not (1 or 2) ) continue;
			var start = Vertex( vertices, Short( polygon, 2 ), quantum, center );
			var end = type == 1 ? start : Vertex( vertices, Short( polygon, 8 ), quantum, center );
			float radius = Float( polygon, 4 );
			AddFoliage( foliage, transform, start, end, radius, radius );
		}
	}

	static void AddFoliage( List<FoliageBound> foliage, in Affine transform, NumericsVector3 start, NumericsVector3 end, float radius, float concealmentExtent )
	{
		float scale = MathF.Max( transform.X.Length(), MathF.Max( transform.Y.Length(), transform.Z.Length() ) );
		radius *= scale;
		if ( !float.IsFinite( radius ) || radius <= 0f ) return;
		foliage.Add( new( transform.Point( start ), transform.Point( end ), radius, concealmentExtent * scale > 0.9f ) );
	}

	static void Visit( Span<ulong> path, int depth, ulong pointer )
	{
		if ( depth >= path.Length || path[..depth].Contains( pointer ) )
			throw new InvalidDataException( "Collision bounds have an invalid composite hierarchy." );
		path[depth] = pointer;
	}

	static void WriteCount( BinaryWriter output, long start, int count )
	{
		long end = output.BaseStream.Position;
		output.BaseStream.Position = start;
		output.Write( count );
		output.BaseStream.Position = end;
	}
}
