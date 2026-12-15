using System;
using System.Buffers.Binary;
using System.IO;
using NVector3 = System.Numerics.Vector3;

namespace GtaV.ManagedReader;

internal sealed class PackedNavMesh
{
	internal const int NoMesh = 0x3fff, NoPolygon = 0x7fff;
	const int HeaderSize = 0x154;
	const int TreeSize = 84;
	const int PolygonSize = 48, EdgeSize = 8, LinkSize = 28;
	readonly ReadOnlyMemory<byte> resource;
	readonly SplitArray vertices, indices, edges, polygons;
	readonly ulong links, linkIndices;
	readonly int linkCount, linkIndexCount, neighbourCount;
	readonly NVector3 origin, scale;
	internal int Id { get; }
	internal int PolygonCount => polygons.Count;
	internal int VertexCount => vertices.Count;

	internal PackedNavMesh( ReadOnlyMemory<byte> resource, int version )
	{
		this.resource = resource;
		var header = At( resource, RscResource.SystemBase, HeaderSize );
		if ( version != 2 || U32( header, 0x14 ) != 0x10011 )
			throw new InvalidDataException( "Unsupported GTA navigation resource version." );

		Id = Count( header, 0x140, NoMesh - 1 );
		neighbourCount = Count( header, 0x94, 32 );
		int edgeCount = Count( header, 0x90, ushort.MaxValue );
		int vertexCount = Count( header, 0x138, ushort.MaxValue + 1 );
		int polygonCount = Count( header, 0x13c, NoPolygon );
		ulong tree = U64( header, 0x120 );
		links = U64( header, 0x128 );
		linkIndices = U64( header, 0x130 );
		linkCount = Count( header, 0x14c, ushort.MaxValue );
		linkIndexCount = Count( header, 0x150, ushort.MaxValue );
		if ( linkCount != 0 ) At( resource, links, linkCount * LinkSize );
		if ( linkIndexCount != 0 ) At( resource, linkIndices, linkIndexCount * 2 );

		vertices = new( resource, U64( header, 0x70 ), vertexCount, 6 );
		indices = new( resource, U64( header, 0x80 ), edgeCount, 2 );
		edges = new( resource, U64( header, 0x88 ), edgeCount, EdgeSize );
		polygons = new( resource, U64( header, 0x118 ), polygonCount, PolygonSize );
		if ( polygonCount == 0 ) return;
		var bounds = At( resource, tree, TreeSize );
		origin = V3( bounds, 0 );
		scale = V3( header, 0x60 ) / 65536f;
		if ( !Finite( origin ) || !Finite( scale ) || scale.X <= 0 || scale.Y <= 0 || scale.Z < 0 )
			throw new InvalidDataException( "Invalid GTA navigation bounds." );
	}

	internal readonly record struct Polygon( int First, int VertexCount, uint Flags, uint SurfaceFlags, int FirstLink, int LinkCount )
	{
		internal bool Walkable => VertexCount >= 3 && (Flags & 0x8000) == 0;
		internal bool IsPavement => (Flags & 0x04) != 0;
		internal bool IsSteep => (Flags & 0x40) != 0;
		internal bool IsWater => (Flags & 0x80) != 0;
		internal bool IsInterior => (SurfaceFlags & (1u << 6)) != 0;
		internal bool IsRoad => (SurfaceFlags & (1u << 10)) != 0;
		internal bool IsTrainTrack => (SurfaceFlags & (1u << 12)) != 0;
		internal bool IsShallow => (SurfaceFlags & (1u << 13)) != 0;
	}

	internal readonly record struct Connection( int Mesh, int Polygon, int Type, bool Disabled );
	internal readonly record struct SpecialLink( int FromMesh, int FromPolygon, int ToMesh, int ToPolygon,
		NVector3 Start, NVector3 End, byte Type, byte Flags, bool Disabled );

	internal Polygon GetPolygon( int index )
	{
		var row = polygons.At( index );
		uint flags = U32( row, 0 ), extra = U32( row, 44 );
		int count = (int)((flags >> 21) & 15);
		int first = U16( row, 4 );
		int firstLink = (int)((extra >> 15) & 511);
		int countLinks = (int)((extra >> 12) & 7);
		if ( first + count > indices.Count || firstLink + countLinks > linkIndexCount )
			throw new InvalidDataException( "GTA navigation polygon points outside its lists." );
		return new( first, count, flags, U32( row, 36 ), firstLink, countLinks );
	}

	internal int GetVertexIndex( Polygon polygon, int edge ) => U16( indices.At( polygon.First + edge ), 0 );
	internal NVector3 GetVertex( int index ) => Unpack( vertices.At( index ) );

	internal Connection GetConnection( Polygon polygon, int edge )
	{
		var row = edges.At( polygon.First + edge );
		uint packed = U32( row, 0 );
		int lookup = (int)(packed & 31);
		if ( lookup >= neighbourCount ) throw new InvalidDataException( "Invalid GTA navigation neighbor index." );
		int mesh = (int)U32( At( resource, RscResource.SystemBase + 0x98u + (uint)lookup * 4, 4 ), 0 );
		return new( mesh, (int)((packed >> 5) & NoPolygon), (int)((packed >> 20) & 3), (U32( row, 4 ) & (1u << 20)) != 0 );
	}

	internal SpecialLink GetSpecialLink( Polygon polygon, int slot )
	{
		int index = U16( At( resource, linkIndices + (uint)(polygon.FirstLink + slot) * 2, 2 ), 0 );
		if ( index >= linkCount ) throw new InvalidDataException( "Invalid GTA navigation special link index." );
		var row = At( resource, links + (uint)(index * LinkSize), LinkSize );
		uint meshes = U32( row, 24 );
		return new( (int)(meshes & NoMesh), U16( row, 18 ), (int)((meshes >> 14) & NoMesh), U16( row, 22 ),
			Unpack( row[4..] ), Unpack( row[10..] ), row[0], row[1], (meshes & (1u << 30)) != 0 );
	}

	NVector3 Unpack( ReadOnlySpan<byte> row ) => origin + new NVector3( U16( row, 0 ), U16( row, 2 ), U16( row, 4 ) ) * scale;
	static NVector3 V3( ReadOnlySpan<byte> row, int at ) => new( F32( row, at ), F32( row, at + 4 ), F32( row, at + 8 ) );
	static bool Finite( NVector3 v ) => float.IsFinite( v.X ) && float.IsFinite( v.Y ) && float.IsFinite( v.Z );
	static float F32( ReadOnlySpan<byte> row, int at ) => BinaryPrimitives.ReadSingleLittleEndian( row[at..] );
	static ushort U16( ReadOnlySpan<byte> row, int at ) => BinaryPrimitives.ReadUInt16LittleEndian( row[at..] );
	static uint U32( ReadOnlySpan<byte> row, int at ) => BinaryPrimitives.ReadUInt32LittleEndian( row[at..] );
	static ulong U64( ReadOnlySpan<byte> row, int at ) => BinaryPrimitives.ReadUInt64LittleEndian( row[at..] );

	static ReadOnlySpan<byte> At( ReadOnlyMemory<byte> resource, ulong pointer, int size )
	{
		if ( pointer < RscResource.SystemBase || size > resource.Length || pointer - RscResource.SystemBase > (ulong)(resource.Length - size) )
			throw new InvalidDataException( "Invalid GTA navigation resource pointer." );
		return resource.Span.Slice( (int)(pointer - RscResource.SystemBase), size );
	}

	static int Count( ReadOnlySpan<byte> row, int at, int limit )
	{
		uint count = U32( row, at );
		return count <= limit ? (int)count : throw new InvalidDataException( "Invalid GTA navigation list size." );
	}

	readonly struct SplitArray
	{
		readonly ReadOnlyMemory<byte> resource;
		readonly ulong parts;
		readonly int stride, blockSize;
		internal int Count { get; }

		internal SplitArray( ReadOnlyMemory<byte> resource, ulong pointer, int count, int stride )
		{
			this.resource = resource;
			this.stride = stride;
			Count = count;
			blockSize = 16384 / stride;
			if ( count == 0 ) return;

			var header = PackedNavMesh.At( resource, pointer, 40 );
			int blockCount = (count + blockSize - 1) / blockSize;
			if ( U32( header, 8 ) != count || U32( header, 32 ) != blockCount )
				throw new InvalidDataException( "Invalid GTA navigation split array header." );
			parts = U64( header, 16 );
			var blocks = PackedNavMesh.At( resource, parts, blockCount * 16 );
			for ( int i = 0; i < blockCount; ++i )
			{
				int expected = Math.Min( blockSize, count - i * blockSize );
				if ( U32( blocks, i * 16 + 8 ) != expected )
					throw new InvalidDataException( "Invalid GTA navigation split array block." );
				PackedNavMesh.At( resource, U64( blocks, i * 16 ), expected * stride );
			}
		}

		internal ReadOnlySpan<byte> At( int index )
		{
			if ( (uint)index >= (uint)Count ) throw new InvalidDataException( "Invalid GTA navigation element index." );
			int block = index / blockSize;
			ulong pointer = U64( PackedNavMesh.At( resource, parts + (uint)(block * 16), 8 ), 0 );
			return PackedNavMesh.At( resource, pointer + (uint)((index - block * blockSize) * stride), stride );
		}
	}
}
