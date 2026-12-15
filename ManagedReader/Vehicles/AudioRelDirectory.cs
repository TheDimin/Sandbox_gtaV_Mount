using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace GtaV.ManagedReader;

internal sealed class AudioRelDirectory
{
	internal readonly record struct Record( uint Hash, string Name, int Offset, int Length );
	internal readonly record struct Reference( int FileOffset, uint Hash );
	internal readonly record struct SpeechLink( Record Record, uint? TargetHash, uint? BankHash, uint? NameTableOffset );
	internal uint Family { get; }
	internal uint? NamedIndexFlags { get; }
	internal Record[] Records { get; }
	internal Reference[] HashReferences { get; }
	internal Reference[] BankReferences { get; }
	readonly ReadOnlyMemory<byte> data;

	AudioRelDirectory( uint family, uint? namedIndexFlags, Record[] records, ReadOnlyMemory<byte> data, Reference[] sounds, Reference[] banks )
	{
		Family = family;
		NamedIndexFlags = namedIndexFlags;
		Records = records;
		this.data = data;
		HashReferences = sounds;
		BankReferences = banks;
	}

	internal ReadOnlySpan<byte> ReadRecord( Record record ) => data.Span.Slice( record.Offset, record.Length );

	internal IEnumerable<SpeechLink> ReadSpeechLinks()
	{
		if ( Family != 4 || NamedIndexFlags.HasValue ) yield break;
		var sounds = new Dictionary<int, uint>( HashReferences.Length );
		var banks = new Dictionary<int, uint>( BankReferences.Length );
		foreach ( var reference in HashReferences ) sounds[reference.FileOffset - 8] = reference.Hash;
		foreach ( var reference in BankReferences ) banks[reference.FileOffset - 12] = reference.Hash;
		foreach ( var record in Records )
		{
			if ( record.Length == 8 && banks.TryGetValue( record.Offset, out var bank ) )
				yield return new( record, null, bank, ReadSpeechNameOffset( record ) );
			else if ( record.Length == 4 && sounds.TryGetValue( record.Offset, out var sound ) )
				yield return new( record, sound, null, null );
		}
	}

	uint ReadSpeechNameOffset( Record record ) => BinaryPrimitives.ReadUInt32LittleEndian( ReadRecord( record ) ) >> 8;

	internal static AudioRelDirectory Read( ReadOnlyMemory<byte> bytes )
	{
		var source = bytes.Span;
		uint family = ReadWord( ref source );
		int dataLength = Bound( ReadWord( ref source ), source.Length );
		var data = bytes.Slice( 8, dataLength );
		source = source[dataLength..];
		int nameTableBytes = Bound( ReadWord( ref source ), source.Length );
		source = source[nameTableBytes..];
		uint count = ReadWord( ref source );
		bool named = family == 4 && nameTableBytes == 4;
		uint? namedIndexFlags = named && count != 0 ? ReadWord( ref source ) : null;
		var records = new Record[Bound( count, source.Length / (named ? 9 : 12) )];
		for ( int i = 0; i < records.Length; i++ )
		{
			string name = null;
			uint hash;
			if ( named )
			{
				if ( source.IsEmpty ) throw InvalidDirectory();
				int length = Bound( source[0], source.Length - 1 );
				name = Encoding.Latin1.GetString( source.Slice( 1, length ) ).Replace( "\0", "" );
				source = source[(length + 1)..];
				hash = ArchiveIndex.HashName( name );
			}
			else
			{
				hash = ReadWord( ref source );
			}
			int offset = Bound( ReadWord( ref source ), dataLength );
			int size = Bound( ReadWord( ref source ), dataLength - offset );
			records[i] = new( hash, name, offset, size );
		}
		var sounds = ReadReferences( ref source, bytes.Span );
		var banks = ReadReferences( ref source, bytes.Span );
		return new( family, namedIndexFlags, records, data, sounds, banks );
	}

	static Reference[] ReadReferences( ref ReadOnlySpan<byte> source, ReadOnlySpan<byte> file )
	{
		uint count = ReadWord( ref source );
		var references = new Reference[Bound( count, source.Length / sizeof(uint) )];
		for ( int i = 0; i < references.Length; i++ )
		{
			int offset = Bound( ReadWord( ref source ), file.Length - sizeof(uint) );
			references[i] = new( offset, BinaryPrimitives.ReadUInt32LittleEndian( file[offset..] ) );
		}
		return references;
	}

	static uint ReadWord( ref ReadOnlySpan<byte> source )
	{
		if ( source.Length < 4 ) throw InvalidDirectory();
		uint value = BinaryPrimitives.ReadUInt32LittleEndian( source );
		source = source[4..];
		return value;
	}

	static int Bound( uint value, int max ) => value <= (uint)max ? (int)value : throw InvalidDirectory();
	static InvalidDataException InvalidDirectory() => new( "The REL directory extends outside its file or record data." );
}
