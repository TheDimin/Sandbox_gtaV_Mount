using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using static GtaV.ManagedReader.MetaResource;

namespace GtaV.ManagedReader;

internal sealed partial class WorldMetadata
{
	static readonly uint MapTypes = ArchiveIndex.HashName( "CMapTypes", lower: false );
	readonly System.Collections.Concurrent.ConcurrentDictionary<uint, (System.Numerics.Vector3 Min, System.Numerics.Vector3 Max)[]> tunnelRooms = new();

	void WriteTunnelRooms( BinaryWriter writer, bool tunnelMap, ArchiveIndex.ArchetypeEntry? definition )
	{
		if ( !tunnelMap || definition is not { } entry || entry.Data.Type != YtypCatalog.Kind.Interior )
		{
			writer.Write( 0 );
			return;
		}

		var rooms = tunnelRooms.GetOrAdd( entry.Data.Name, _ => ReadTunnelRooms( entry ) );
		writer.Write( rooms.Length );
		foreach ( var (min, max) in rooms )
		{
			WriteVector( writer, min );
			WriteVector( writer, max );
		}
	}

	(System.Numerics.Vector3 Min, System.Numerics.Vector3 Max)[] ReadTunnelRooms( ArchiveIndex.ArchetypeEntry entry )
	{
		using var resource = new RscResource( content.Extract( index.Files[entry.File] ) );
		var meta = new MetaResource( resource );
		var definitions = meta.Array( meta.Root( MapTypes, 80 )[24..], sizeof(ulong) );
		for ( int at = 0; at < definitions.Length; at += sizeof(ulong) )
		{
			ulong pointer = Pointer( definitions, at );
			if ( Word( meta.At( pointer, 92 ), 88 ) != entry.Data.Name ) continue;
			var rooms = meta.Array( meta.At( pointer, 240 )[168..], 112 );
			var bounds = new (System.Numerics.Vector3, System.Numerics.Vector3)[Math.Max( 0, rooms.Length / 112 - 1 )];
			for ( int i = 0; i < bounds.Length; i++ )
			{
				var room = rooms.Slice( (i + 1) * 112, 112 );
				bounds[i] = (Vector( room, 32 ), Vector( room, 48 ));
			}
			return bounds;
		}
		return [];
	}

	internal BinaryReader ReadPrefab( uint archetypeName )
	{
		var definition = index.FindArchetype( archetypeName ) ?? throw new InvalidDataException( $"Missing archetype {archetypeName:X8}." );
		var archetype = definition.Data;
		using var packet = new MountPacket();
		var writer = packet.Writer;
		WriteText( writer, index.DrawablePath( archetype ) );
		writer.Write( archetype.Flags );
		bool door = (archetype.Flags & Door) != 0;
		bool interior = archetype.Type == YtypCatalog.Kind.Interior;
		if ( !door && !interior )
		{
			writer.Write( 0 ); writer.Write( IsStatic( archetype ) ); writer.Write( 0 );
			return packet.Finish();
		}

		using var resource = new RscResource( content.Extract( index.Files[definition.File] ) );
		var meta = new MetaResource( resource );
		var root = meta.Root( MapTypes, 80 );
		var definitions = meta.Array( root[24..], sizeof(ulong) );
		for ( int at = 0; at < definitions.Length; at += sizeof(ulong) )
		{
			ulong pointer = Pointer( definitions, at );
			var row = meta.At( pointer, 92 );
			if ( Word( row, 88 ) != archetypeName ) continue;
			writer.Write( door ? Word( row, 16 ) : 0 );
			writer.Write( IsStatic( archetype ) );
			if ( interior )
			{
				WriteInterior( writer, meta, meta.At( pointer, 240 ) );
				var files = manifest.Value.InteriorBounds[archetypeName].Select( hash => index.Find( hash, ".ybn" ) )
					.Where( file => file.HasValue ).Select( file => file.Value.Stem ).ToArray();
				writer.Write( files.Length );
				foreach ( var file in files ) WriteText( writer, file );
			}
			else writer.Write( 0 );
			return packet.Finish();
		}
		throw new InvalidDataException( $"Archetype {archetypeName:X8} is missing from its YTYP." );
	}

	void WriteInterior( BinaryWriter writer, MetaResource meta, ReadOnlySpan<byte> row )
	{
		WritePlacements( writer, meta, row[152..] );
		var rooms = meta.Array( row[168..], 112 );
		writer.Write( rooms.Length / 112 );
		for ( int at = 0; at < rooms.Length; at += 112 )
		{
			var room = rooms.Slice( at, 112 );
			WriteVector( writer, Vector( room, 32 ) );
			WriteVector( writer, Vector( room, 48 ) );
			uint modifier = Word( room, 68 );
			var lighting = modifier != 0 ? roomLighting.Value.GetValueOrDefault( modifier ) : default;
			lighting.Write( writer );
			WriteWords( writer, meta.Array( room[96..], sizeof(uint) ) );
		}
		var portals = meta.Array( row[184..], 64 );
		writer.Write( portals.Length / 64 );
		for ( int at = 0; at < portals.Length; at += 64 )
		{
			var portal = portals.Slice( at, 64 );
			writer.Write( Word( portal, 8 ) ); writer.Write( Word( portal, 12 ) );
			var corners = meta.Array( portal[32..], 16 );
			writer.Write( corners.Length / 16 );
			for ( int i = 0; i < corners.Length; i += 16 ) WriteVector( writer, Vector( corners, i ) );
			WriteWords( writer, meta.Array( portal[48..], sizeof(uint) ) );
		}
		var sets = meta.Array( row[200..], 48 );
		writer.Write( sets.Length / 48 );
		for ( int at = 0; at < sets.Length; at += 48 )
		{
			var set = sets.Slice( at, 48 );
			writer.Write( Word( set, 8 ) );
			WriteWords( writer, meta.Array( set[16..], sizeof(uint) ) );
			WritePlacements( writer, meta, set[32..] );
		}
	}
}
