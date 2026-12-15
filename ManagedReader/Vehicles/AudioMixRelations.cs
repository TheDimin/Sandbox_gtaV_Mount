using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace GtaV.ManagedReader;

internal sealed class AudioMixRelations
{
	internal abstract record Node;
	internal sealed record Patch( short FadeIn, short FadeOut, float PreDelay, float Duration, uint Curve, uint Variable,
		float SmoothRate, CategoryMix[] Categories ) : Node;
	internal readonly record struct CategoryMix( uint Category, short Volume, byte VolumeInvert, short LowPass, short HighPass,
		short Pitch, float Frequency, byte PitchInvert, float Rolloff );
	internal readonly record struct Link( uint From, uint To );
	internal sealed record SceneState( Link[] Scenes ) : Node;
	internal sealed record Scene( uint OnStop, Link[] PatchGroups ) : Node;
	internal sealed record Group( uint ReferenceCount, float FadeTime, uint Map ) : Node;
	internal sealed record GroupList( uint[] Groups ) : Node;
	internal sealed record DynamicModule( ushort FadeIn, ushort FadeOut, uint Variable, uint DurationBits, uint Settings ) : Node;
	internal sealed record VariableModule( uint Variable, uint Curve, byte Input, float Minimum, float Maximum ) : Node;
	internal sealed record TransitionModule( byte Input, float Threshold, uint Transition ) : Node;
	internal sealed record CollisionModule( byte Input, uint Transition ) : Node;
	internal sealed record GroupMap( Link[] Categories ) : Node;
	internal readonly record struct Entry( byte Kind, uint Flags, uint NameOffset, Node Value );
	internal readonly record struct Reference<T>( uint Id, uint Flags, T Value ) where T : Node;
	internal readonly record struct PatchRoute( Reference<Patch> Patch, Reference<Group> Group, Reference<GroupMap> Map );
	internal sealed record ResolvedScene( Reference<Scene> Scene, Reference<Scene> OnStop, IReadOnlyList<PatchRoute> Routes );

	readonly Dictionary<uint, Entry> entries = new();
	internal int Count => entries.Count;
	internal bool TryGet( uint id, out Entry entry ) => entries.TryGetValue( id, out entry );

	internal ResolvedScene ResolveScene( uint id )
	{
		var scene = Resolve<Scene>( id );
		if ( scene.Value is null ) return null;

		var routes = new PatchRoute[scene.Value.PatchGroups.Length];
		for ( int i = 0; i < routes.Length; i++ )
		{
			var link = scene.Value.PatchGroups[i];
			var patch = Resolve<Patch>( link.From );
			var group = Resolve<Group>( link.To );
			var map = Resolve<GroupMap>( group.Value?.Map ?? 0 );
			routes[i] = new( patch, group, map );
		}
		return new( scene, Resolve<Scene>( scene.Value.OnStop ), Array.AsReadOnly( routes ) );
	}

	Reference<T> Resolve<T>( uint id ) where T : Node
		=> id != 0 && entries.TryGetValue( id, out var entry ) && entry.Value is T value
			? new( id, entry.Flags, value ) : new( id, 0, null );

	internal AudioMixRelations( ArchiveIndex index, ArchiveContent content )
	{
		var files = index.Files.ToArray().Where( file => index.Ranks[file.Rank].Active && file.Extension == ".rel"
			&& file.Stem.EndsWith( ".dat15", StringComparison.Ordinal ) );
		foreach ( var file in files.OrderBy( file => index.Ranks[file.Rank] ).ThenBy( file => file.ScanOrder ) )
		{
			var directory = AudioRelDirectory.Read( content.Extract( file ) );
			if ( directory.Family != 15 ) continue;
			foreach ( var record in directory.Records )
				entries[record.Hash] = Read( directory.ReadRecord( record ) );
		}
	}

	internal static Entry Read( ReadOnlySpan<byte> data )
	{
		using var stream = new MemoryStream( data.ToArray(), writable: false );
		using var reader = new BinaryReader( stream );
		uint header = reader.ReadUInt32();
		byte kind = (byte)header;
		uint flags = reader.ReadUInt32();
		Node value = kind switch
		{
			0 => ReadPatch( reader ),
			1 => new SceneState( ReadItems( reader, reader.ReadByte(), 8, ReadLink ) ),
			2 => new Scene( reader.ReadUInt32(), ReadItems( reader, reader.ReadByte(), 8, ReadLink ) ),
			3 => new Group( reader.ReadUInt32(), reader.ReadSingle(), reader.ReadUInt32() ),
			4 => new GroupList( ReadItems( reader, reader.ReadByte(), 4, static item => item.ReadUInt32() ) ),
			5 => new DynamicModule( reader.ReadUInt16(), reader.ReadUInt16(), reader.ReadUInt32(), reader.ReadUInt32(), reader.ReadUInt32() ),
			6 => new VariableModule( reader.ReadUInt32(), reader.ReadUInt32(), reader.ReadByte(), reader.ReadSingle(), reader.ReadSingle() ),
			7 => new TransitionModule( reader.ReadByte(), reader.ReadSingle(), reader.ReadUInt32() ),
			8 => new CollisionModule( reader.ReadByte(), reader.ReadUInt32() ),
			9 => new GroupMap( ReadItems( reader, reader.ReadUInt16(), 8, ReadLink ) ),
			_ => throw new NotSupportedException( $"Unsupported DAT15 mixer record type {kind}." )
		};
		if ( stream.Position != stream.Length )
			throw new InvalidDataException( $"Unexpected data after DAT15 mixer record type {kind}." );
		return new( kind, flags, header >> 8, value );
	}

	static Patch ReadPatch( BinaryReader reader )
		=> new( reader.ReadInt16(), reader.ReadInt16(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadUInt32(),
			reader.ReadUInt32(), reader.ReadSingle(), ReadItems( reader, reader.ReadByte(), 22, ReadCategoryMix ) );

	static CategoryMix ReadCategoryMix( BinaryReader reader )
		=> new( reader.ReadUInt32(), reader.ReadInt16(), reader.ReadByte(), reader.ReadInt16(), reader.ReadInt16(),
			reader.ReadInt16(), reader.ReadSingle(), reader.ReadByte(), reader.ReadSingle() );

	static Link ReadLink( BinaryReader reader ) => new( reader.ReadUInt32(), reader.ReadUInt32() );

	static T[] ReadItems<T>( BinaryReader reader, int count, int size, Func<BinaryReader, T> read )
	{
		var stream = reader.BaseStream;
		if ( count > (stream.Length - stream.Position) / size )
			throw new InvalidDataException( "The DAT15 mixer list extends past its record." );
		var items = new T[count];
		for ( int i = 0; i < items.Length; i++ ) items[i] = read( reader );
		return items;
	}
}
