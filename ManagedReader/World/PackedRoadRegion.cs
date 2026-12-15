using System;
using System.Buffers.Binary;
using System.IO;
using NVector3 = System.Numerics.Vector3;

namespace GtaV.ManagedReader;

internal sealed class PackedRoadRegion
{
	const int HeaderSize = 0x60;
	const int NodeSize = 40;
	const int LinkSize = 8;
	readonly ReadOnlyMemory<byte> data;
	readonly int nodes, links, linkCount;

	internal int Id { get; }
	internal int VehicleNodeCount { get; }
	internal int PedestrianNodeCount { get; }

	internal PackedRoadRegion( ReadOnlyMemory<byte> data, int version, int id )
	{
		if ( version != 1 || data.Length < HeaderSize )
			throw new InvalidDataException( "Unsupported GTA road resource version." );

		this.data = data;
		Id = id;
		var header = data.Span;
		int nodeCount = Count( header, 0x18, ushort.MaxValue + 1 );
		VehicleNodeCount = Count( header, 0x1c, nodeCount );
		PedestrianNodeCount = Count( header, 0x20, nodeCount );
		linkCount = Count( header, 0x30, ushort.MaxValue + 1 );
		if ( VehicleNodeCount + PedestrianNodeCount != nodeCount )
			throw new InvalidDataException( "Invalid GTA road node counts." );
		nodes = ReadOffset( header, 0x10, nodeCount * NodeSize );
		links = ReadOffset( header, 0x28, linkCount * LinkSize );
	}

	internal readonly record struct Node( uint Address, NVector3 Position, int FirstLink, int LinkCount, uint Flags, int SpecialFunction )
	{
		internal bool IsStreetCrossing => SpecialFunction == 10;
		internal bool IsRoad => (Flags & 0xa0) == 0 && LinkCount != 0;
		internal int SpeedClass => (int)((Flags >> 9) & 3);
	}

	internal readonly record struct Link( uint Address, uint Flags )
	{
		internal int OutboundLanes => (int)((Flags >> 21) & 7);
		internal int InboundLanes => (int)((Flags >> 18) & 7);
		internal int Distance => (int)(Flags >> 24);
		internal bool IsDrivable => OutboundLanes > 0 && (Flags & (3u << 16)) == 0;

		internal float LaneCenter
		{
			get
			{
				int median = (int)((Flags >> 12) & 15);
				if ( median == 15 ) return 0;
				float laneWidth = (Flags & (1 << 9)) != 0 ? 4f : 5.4f;
				return InboundLanes == 0 ? laneWidth * (0.5f - OutboundLanes * 0.5f) : (laneWidth + median) * 0.5f;
			}
		}
	}

	internal Node GetNode( int index )
	{
		if ( (uint)index >= (uint)VehicleNodeCount ) throw new ArgumentOutOfRangeException( nameof( index ) );
		return ReadNode( index );
	}

	internal bool IsPedestrianNode( int index ) => index >= VehicleNodeCount && index - VehicleNodeCount < PedestrianNodeCount;

	internal Node GetPedestrianNode( int index )
	{
		if ( !IsPedestrianNode( index ) ) throw new ArgumentOutOfRangeException( nameof( index ) );
		return ReadNode( index );
	}

	Node ReadNode( int index )
	{
		var node = data.Span.Slice( nodes + index * NodeSize, NodeSize );
		uint address = U32( node, 16 );
		uint flags = U32( node, 36 );
		int first = BinaryPrimitives.ReadUInt16LittleEndian( node[26..] );
		int count = (int)((flags >> 11) & 31);
		if ( RegionOf( address ) != Id || IndexOf( address ) != index || first + count > linkCount )
			throw new InvalidDataException( "Invalid GTA path node address or link range." );

		return new( address,
			new( I16( node, 28 ) * 0.25f, I16( node, 30 ) * 0.25f, I16( node, 34 ) * (1f / 32) ),
			first, count, flags, BinaryPrimitives.ReadUInt16LittleEndian( node[32..] ) >> 11 );
	}

	internal Link GetLink( int index )
	{
		if ( (uint)index >= (uint)linkCount ) throw new ArgumentOutOfRangeException( nameof( index ) );
		var link = data.Span.Slice( links + index * LinkSize, LinkSize );
		return new( U32( link, 0 ), U32( link, 4 ) );
	}

	internal static int RegionOf( uint address ) => (ushort)address;
	internal static int IndexOf( uint address ) => (int)(address >> 16);

	static int Count( ReadOnlySpan<byte> header, int offset, int limit )
	{
		uint count = U32( header, offset );
		if ( count > limit ) throw new InvalidDataException( "Invalid GTA road resource count." );
		return (int)count;
	}

	static int ReadOffset( ReadOnlySpan<byte> data, int offset, int size )
	{
		if ( size == 0 ) return 0;
		ulong pointer = BinaryPrimitives.ReadUInt64LittleEndian( data[offset..] );
		if ( pointer < RscResource.SystemBase || size > data.Length || pointer - RscResource.SystemBase > (ulong)(data.Length - size) )
			throw new InvalidDataException( "Invalid GTA road resource pointer." );
		return (int)(pointer - RscResource.SystemBase);
	}

	static short I16( ReadOnlySpan<byte> item, int offset ) => BinaryPrimitives.ReadInt16LittleEndian( item[offset..] );
	static uint U32( ReadOnlySpan<byte> item, int offset ) => BinaryPrimitives.ReadUInt32LittleEndian( item[offset..] );
}
