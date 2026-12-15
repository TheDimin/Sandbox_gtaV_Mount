using System;
using System.Collections.Concurrent;
using System.IO;
using static GtaV.ManagedReader.MetaResource;
using NumericsVector3 = System.Numerics.Vector3;
using NumericsVector4 = System.Numerics.Vector4;

namespace GtaV.ManagedReader;

internal sealed partial class WorldMetadata
{
	readonly ArchiveIndex index;
	readonly ArchiveContent content;
	readonly ConcurrentDictionary<uint, Lazy<bool>> hasMoverCollision = new();

	internal WorldMetadata( ArchiveIndex index, ArchiveContent content )
	{
		this.index = index;
		this.content = content;
		audio = new( () => ReadDestructionAudio( index, content ) );
		manifest = new( ReadManifests );
		roomLighting = new( ReadRoomLighting );
	}

	static readonly uint MapData = ArchiveIndex.HashName( "CMapData", lower: false );
	static readonly uint EntityType = ArchiveIndex.HashName( "CEntityDef", lower: false );
	static readonly uint InteriorEntityType = ArchiveIndex.HashName( "CMloInstanceDef", lower: false );
	const uint Fixed = 1u << 5;
	const uint Object = 1u << 17;
	const uint Door = 1u << 26;

	readonly record struct Entity( uint Hash, uint Flags, NumericsVector3 Position, NumericsVector4 Rotation,
		float ScaleXY, float ScaleZ, int Parent, float Lod, float ChildLod, int Level, uint Children, int Priority, bool Interior );
	internal readonly record struct MapHeader( uint Parent, uint Flags, uint Content,
		NumericsVector3 StreamingMin, NumericsVector3 StreamingMax, NumericsVector3 EntitiesMin, NumericsVector3 EntitiesMax,
		bool HasVehicleGenerators, NumericsVector3 GrassMin, NumericsVector3 GrassMax, uint GrassDistance, int[] ExternalParentIndices );

	internal MapHeader ReadMapHeader( in ArchiveIndex.FileEntry file )
	{
		using var resource = new RscResource( content.Extract( file ) );
		var meta = new MetaResource( resource );
		var row = meta.Root( MapData, 512 );
		ReadGrassCoverage( meta, row, out var grassMin, out var grassMax, out var grassDistance );
		return new MapHeader( Word( row, 12 ), Word( row, 16 ), Word( row, 20 ), Vector( row, 32 ), Vector( row, 48 ), Vector( row, 64 ), Vector( row, 80 ),
			ArrayTypeIs( meta, row[240..], CarGenerator ), grassMin, grassMax, grassDistance, ReadExternalParentIndices( meta, row ) );
	}

	static int[] ReadExternalParentIndices( MetaResource meta, ReadOnlySpan<byte> root )
	{
		if ( Word( root, 12 ) == 0 ) return [];
		try
		{
			var entities = meta.Array( root[96..], sizeof(ulong) );
			var indices = new System.Collections.Generic.HashSet<int>();
			for ( int at = 0; at < entities.Length; at += sizeof(ulong) )
			{
				EntityAt( meta, Pointer( entities, at ), out var entity );
				if ( (entity.Flags & 8) != 0 && entity.Parent >= 0 ) indices.Add( entity.Parent );
			}
			var result = new int[indices.Count];
			indices.CopyTo( result );
			Array.Sort( result );
			return result;
		}
		catch ( Exception e ) when ( IsCatalogReadError( e ) )
		{
			return null;
		}
	}

	internal BinaryReader ReadScene( in ArchiveIndex.FileEntry file )
	{
		using var resource = new RscResource( content.Extract( file ) );
		var meta = new MetaResource( resource );
		var root = meta.Root( MapData, 512 );
		using var packet = new MountPacket();
		var writer = packet.Writer;
		WritePlacements( writer, meta, root[96..] );
		var collisions = meta.Array( root[160..], sizeof(uint) );
		writer.Write( collisions.Length / sizeof(uint) );
		for ( int at = 0; at < collisions.Length; at += sizeof(uint) ) WriteText( writer, index.NameOf( Word( collisions, at ) ) );
		WriteSceneLights( writer, meta, root );
		return packet.Finish();
	}

	internal BinaryReader ReadPlacements( in ArchiveIndex.FileEntry file )
	{
		bool tunnelMap = file.Stem.StartsWith( "v_tunnels_interior_", StringComparison.OrdinalIgnoreCase );
		using var resource = new RscResource( content.Extract( file ) );
		var meta = new MetaResource( resource );
		var root = meta.Root( MapData, 512 );
		var entities = meta.Array( root[96..], sizeof(ulong) );
		int count = entities.Length / sizeof(ulong);
		Span<uint> masks = count <= 256 ? stackalloc uint[count] : new uint[count];
		using var packet = new MountPacket( count * 84 + 12 );
		var writer = packet.Writer;
		writer.Write( count );
		for ( int at = 0; at < entities.Length; at += sizeof(ulong) )
		{
			var row = EntityAt( meta, Pointer( entities, at ), out var entity );
			var archetype = index.FindArchetype( entity.Hash );
			var a = archetype.GetValueOrDefault().Data;
			masks[at / sizeof(ulong)] = a.Flags;
			bool isStatic = archetype.HasValue && IsStatic( a );
			float width = MathF.Abs( (a.Max.X - a.Min.X) * entity.ScaleXY );
			float depth = MathF.Abs( (a.Max.Y - a.Min.Y) * entity.ScaleXY );
			float height = MathF.Abs( (a.Max.Z - a.Min.Z) * entity.ScaleZ );
			writer.Write( entity.Hash );
			WriteVector( writer, entity.Position );
			WriteRotation( writer, entity.Rotation );
			writer.Write( entity.ScaleXY ); writer.Write( entity.ScaleZ );
			writer.Write( entity.Parent ); writer.Write( entity.Level );
			writer.Write( entity.Lod > 0 || !archetype.HasValue ? entity.Lod : a.LodDistance );
			writer.Write( entity.ChildLod ); writer.Write( entity.Children ); writer.Write( entity.Flags );
			writer.Write( (entity.Flags & Fixed) != 0 || isStatic );
			writer.Write( (a.Flags & Object) != 0 );
			writer.Write( entity.Priority ); writer.Write( entity.Interior );
			writer.Write( entity.Interior || (isStatic && MathF.Max( width, depth ) >= 8 && MathF.Min( width, depth ) >= 3) );
			writer.Write( archetype.HasValue ? 0.5f * MathF.Sqrt( width * width + depth * depth + height * height ) : 0f );
			writer.Write( archetype.HasValue ? (uint)archetype.Value.File : uint.MaxValue );
			writer.Write( archetype.HasValue ? a.ActiveHours : 0x00FFFFFFu );
			WriteText( writer, archetype.HasValue && a.Type != YtypCatalog.Kind.Interior ? index.DrawablePath( a ) : string.Empty );
			if ( entity.Interior )
			{
				WriteWords( writer, meta.Array( row[136..], sizeof(uint) ) );
				WriteTunnelRooms( writer, tunnelMap, archetype );
			}
		}
		WriteWords( writer, meta.Array( root[160..], sizeof(uint) ) );
		WriteInstances( writer, meta, root );
		foreach ( uint mask in masks ) writer.Write( mask );
		return packet.Finish();
	}

	static ReadOnlySpan<byte> EntityAt( MetaResource meta, ulong pointer, out Entity entity )
	{
		uint type = meta.TypeAt( pointer );
		bool interior = type == InteriorEntityType;
		if ( type != EntityType && !interior ) throw new InvalidDataException( $"Unknown placement type {type:X8}." );
		var row = meta.At( pointer, interior ? 160 : 128 );
		var rotation = Vector4( row, 48 );
		if ( !interior ) rotation = new( -rotation.X, -rotation.Y, -rotation.Z, rotation.W );
		entity = new Entity( Word( row, 8 ), Word( row, 12 ), Vector( row, 32 ), rotation, Float( row, 64 ), Float( row, 68 ), Int( row, 72 ),
			Float( row, 76 ), Float( row, 80 ), Int( row, 84 ), Word( row, 88 ), Int( row, 92 ), interior );
		return row;
	}

	static void WritePlacements( BinaryWriter writer, MetaResource meta, ReadOnlySpan<byte> descriptor )
	{
		var entities = meta.Array( descriptor, sizeof(ulong) );
		writer.Write( entities.Length / sizeof(ulong) );
		for ( int at = 0; at < entities.Length; at += sizeof(ulong) )
		{
			EntityAt( meta, Pointer( entities, at ), out var entity );
			writer.Write( entity.Hash ); writer.Write( entity.Flags );
			WriteVector( writer, entity.Position );
			WriteRotation( writer, entity.Rotation );
			writer.Write( entity.ScaleXY ); writer.Write( entity.ScaleZ ); writer.Write( (entity.Flags & Fixed) != 0 );
		}
	}

	void WriteSceneLights( BinaryWriter writer, MetaResource meta, ReadOnlySpan<byte> root )
	{
		var local = root[256..392];
		var distant = root[392..440];
		var falloff = meta.Array( local[24..], sizeof(float) );
		var positions = meta.Array( distant[8..], 12 );
		var colors = meta.Array( distant[24..], sizeof(uint) );
		int count = Math.Max( positions.Length / 12, meta.Array( local[8..], 12 ).Length / 12 );
		if ( !HasArray( distant[8..] ) && !HasArray( distant[24..] ) )
		{
			uint parentName = Word( root, 12 );
			if ( count > 0 && parentName != 0 && index.Find( parentName, ".ymap" ) is { } parent )
			{
				using var resource = new RscResource( content.Extract( parent ) );
				var parentMeta = new MetaResource( resource );
				var parentRoot = parentMeta.Root( MapData, 512 );
				var parentPositions = parentMeta.Array( parentRoot[400..], 12 );
				var parentColors = parentMeta.Array( parentRoot[416..], sizeof(uint) );
				int available = parentPositions.IsEmpty && parentColors.IsEmpty ? 0 :
					Math.Max( parentPositions.Length / 12, parentMeta.Array( parentRoot[264..], 12 ).Length / 12 );
				WriteLights( writer, parentPositions, parentColors, falloff, available, count );
				return;
			}
			writer.Write( 0 );
			return;
		}
		WriteLights( writer, positions, colors, falloff, count, count );
	}

	static void WriteLights( BinaryWriter writer, ReadOnlySpan<byte> positions, ReadOnlySpan<byte> colors, ReadOnlySpan<byte> falloff, int available, int requested )
	{
		int count = Math.Min( available, requested );
		writer.Write( count );
		for ( int i = 0; i < count; i++ )
		{
			WriteVector( writer, i < positions.Length / 12 ? Vector( positions, 12 * i ) : default );
			writer.Write( i < colors.Length / 4 ? Word( colors, 4 * i ) : 0 );
			writer.Write( i < falloff.Length / 4 ? Float( falloff, 4 * i ) : 0f );
		}
	}

	bool IsStatic( in YtypCatalog.Archetype archetype )
	{
		if ( (archetype.Flags & Fixed) != 0 ) return true;
		if ( archetype.Type is not (YtypCatalog.Kind.Base or YtypCatalog.Kind.Time) ) return false;
		if ( (archetype.Flags & Door) != 0 ) return false;
		if ( (archetype.Flags & Object) == 0 ) return true;
		if ( archetype.Physics != 0 ) return false;

		return !hasMoverCollision.GetOrAdd( archetype.Name, (_, definition) =>
			new Lazy<bool>( () => HasMoverCollision( definition ) ), archetype ).Value;
	}

	bool HasMoverCollision( in YtypCatalog.Archetype archetype )
	{
		if ( index.FindDrawable( archetype ) is not { } drawable ) return true;
		try
		{
			using var resource = new RscResource( content, drawable.File );
			ulong bound = drawable.File.Extension == ".yft"
				? new FragmentPhysics( resource ).Bound
				: CollisionReader.ReadDrawableBound( resource, drawable.File.Extension == ".ydd", drawable.Draw, requireMember: true );
			return new CollisionBounds( resource ).HasMoverBound( bound );
		}
		catch ( Exception e ) when ( e is IOException or InvalidDataException or OverflowException )
		{
			return true;
		}
	}

	static void WriteWords( BinaryWriter writer, ReadOnlySpan<byte> words )
	{
		writer.Write( words.Length / sizeof(uint) );
		writer.Write( words );
	}

	static void WriteVector( BinaryWriter writer, NumericsVector3 v ) { writer.Write( v.X ); writer.Write( v.Y ); writer.Write( v.Z ); }
	static void WriteRotation( BinaryWriter writer, NumericsVector4 v ) { writer.Write( v.X ); writer.Write( v.Y ); writer.Write( v.Z ); writer.Write( v.W ); }
	static void WriteText( BinaryWriter writer, string value ) => MountPacket.WriteText( writer, value );
}
