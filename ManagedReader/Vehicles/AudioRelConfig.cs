using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;

namespace GtaV.ManagedReader;

internal static class AudioRelConfig
{
	internal readonly record struct Entry( string Name, byte Kind, uint NameOffset, uint Flags, object Value );
	internal readonly record struct Variable( uint Name, float Value );
	internal readonly record struct WaveSlot( int LoadType, uint MaxHeader, uint Size, uint StaticBank, uint MaxMetadata, uint MaxData );
	internal readonly record struct ReflectionPass( float Value, int Mode );
	internal sealed record EarlyReflections( float RoomSize, Vector3 Dimensions, Vector3 Listener,
		ReflectionPass[] Passes, Vector4[] Matrix, Vector4 FirstGain, Vector4 SecondGain, Vector4 ThirdGain,
		Vector4[] FirstFilters, Vector4[] SecondFilters, Vector4[] ThirdFilters );
	internal sealed record Configuration( ArchiveIndex.FileEntry Source, IReadOnlyDictionary<string, Entry> Entries );

	internal static Configuration ReadActive( ArchiveIndex index, ArchiveContent content )
	{
		var file = index.Files.ToArray()
			.Where( file => file.Stem == "audioconfig.dat4" && file.Extension == ".rel" && index.Ranks[file.Rank].Active )
			.OrderBy( file => index.Ranks[file.Rank] ).ThenBy( file => file.ScanOrder )
			.LastOrDefault();
		if ( file.Stem is null ) return null;

		var directory = AudioRelDirectory.Read( content.Extract( file ) );
		if ( directory.Family != 4 || !directory.NamedIndexFlags.HasValue )
			throw new InvalidDataException( "The active audioconfig file does not contain a named DAT4 index." );

		var entries = Read( directory ).ToDictionary( entry => entry.Name, StringComparer.OrdinalIgnoreCase );
		return new( file, new System.Collections.ObjectModel.ReadOnlyDictionary<string, Entry>( entries ) );
	}

	internal static IEnumerable<Entry> Read( AudioRelDirectory directory )
	{
		if ( directory.Family != 4 || !directory.NamedIndexFlags.HasValue ) yield break;
		foreach ( var record in directory.Records )
			yield return ReadEntry( record.Name, directory.ReadRecord( record ) );
	}

	static Entry ReadEntry( string name, ReadOnlySpan<byte> data )
	{
		using var memory = new MemoryStream( data.ToArray(), writable: false );
		using var reader = new BinaryReader( memory );
		uint header = reader.ReadUInt32();
		byte kind = (byte)header;
		uint flags = reader.ReadUInt32();
		object value = kind switch
		{
			0 => reader.ReadInt32(),
			1 => reader.ReadUInt32(),
			2 => reader.ReadSingle(),
			3 => ReadString( reader ),
			5 => ReadAlignedVector( reader ),
			7 => ReadArray( reader, 8, static input => new Variable( input.ReadUInt32(), input.ReadSingle() ) ),
			8 => new WaveSlot( reader.ReadInt32(), reader.ReadUInt32(), reader.ReadUInt32(),
				reader.ReadUInt32(), reader.ReadUInt32(), reader.ReadUInt32() ),
			9 => ReadArray( reader, 4, static input => input.ReadUInt32() ),
			10 => ReadReflections( reader ),
			_ => throw new NotSupportedException( $"Unsupported DAT4 config type {kind} in {name}." )
		};
		if ( memory.Position != memory.Length )
			throw new InvalidDataException( $"Unexpected data after DAT4 config value {name}." );
		return new( name, kind, header >> 8, flags, value );
	}

	static string ReadString( BinaryReader reader )
	{
		var bytes = reader.ReadBytes( 64 );
		if ( bytes.Length != 64 ) throw new EndOfStreamException();
		int end = Array.IndexOf( bytes, (byte)0 );
		return Encoding.Latin1.GetString( bytes, 0, end < 0 ? bytes.Length : end );
	}

	static Vector3 ReadAlignedVector( BinaryReader reader )
	{
		reader.ReadUInt64();
		var vector = ReadVector3( reader );
		reader.ReadUInt32();
		return vector;
	}

	static EarlyReflections ReadReflections( BinaryReader reader )
	{
		float size = reader.ReadSingle();
		var dimensions = ReadVector3( reader );
		var listener = ReadVector3( reader );
		var passes = ReadArray( reader, 8, static input => new ReflectionPass( input.ReadSingle(), input.ReadInt32() ) );
		var matrix = new Vector4[6];
		for ( int i = 0; i < matrix.Length; i++ ) matrix[i] = ReadVector4( reader );
		return new( size, dimensions, listener, passes, matrix, ReadVector4( reader ), ReadVector4( reader ), ReadVector4( reader ),
			ReadArray( reader, 16, ReadVector4 ), ReadArray( reader, 16, ReadVector4 ), ReadArray( reader, 16, ReadVector4 ) );
	}

	static Vector3 ReadVector3( BinaryReader reader ) => new( reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle() );
	static Vector4 ReadVector4( BinaryReader reader ) => new( reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle() );

	static T[] ReadArray<T>( BinaryReader reader, int rowSize, Func<BinaryReader, T> read )
	{
		int count = reader.ReadInt32();
		var stream = reader.BaseStream;
		if ( count < 0 || count > (stream.Length - stream.Position) / rowSize )
			throw new InvalidDataException( "The DAT4 config list extends past its record." );
		var items = new T[count];
		for ( int i = 0; i < count; i++ ) items[i] = read( reader );
		return items;
	}
}
