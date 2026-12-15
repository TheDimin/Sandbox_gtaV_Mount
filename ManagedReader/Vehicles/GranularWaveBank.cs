using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace GtaV.ManagedReader;

internal static class GranularWaveBank
{
	internal readonly record struct Grain( int Sample, float Hertz );
	internal sealed record Stream( uint Id, Grain[] Grains, int[][] Loops );

	internal static async Task<Stream[]> ReadSelectedAsync( System.IO.Stream bank, AwcDirectory directory, uint[] streams )
	{
		var selected = new HashSet<uint>();
		foreach ( uint id in streams ) selected.Add( id & 0x1fffffff );
		var result = new List<Stream>( selected.Count );
		foreach ( var track in directory.Tracks )
		{
			if ( !selected.Contains( track.Id ) ) continue;
			var grainChunk = Array.Find( track.Chunks, chunk => chunk.Type == 0x5a );
			if ( grainChunk.Length == 0 ) continue;
			var grains = ReadGrains( await ReadChunkAsync( grainChunk ).ConfigureAwait( false ) );
			var loopChunk = Array.Find( track.Chunks, chunk => chunk.Type == 0xd9 );
			var loops = ReadLoops( await ReadChunkAsync( loopChunk ).ConfigureAwait( false ), grains.Length );
			result.Add( new( track.Id, grains, loops ) );
		}
		return result.ToArray();

		async ValueTask<byte[]> ReadChunkAsync( AwcDirectory.Chunk chunk )
		{
			if ( chunk.Length == 0 ) return [];
			var bytes = new byte[chunk.Length];
			bank.Position = chunk.Offset;
			await bank.ReadExactlyAsync( bytes ).ConfigureAwait( false );
			return bytes;
		}
	}

	internal static Stream[] ReadEncrypted( ReadOnlySpan<byte> bank, ReadOnlySpan<byte> key )
	{
		var decoded = bank.ToArray();
		DecryptContainer( decoded, key );
		return Read( decoded );
	}

	internal static void DecryptContainer( Span<byte> bank, ReadOnlySpan<byte> key, CancellationToken token = default )
	{
		token.ThrowIfCancellationRequested();
		if ( key.Length != 16 ) throw new ArgumentException( "AWC requires a 128-bit key.", nameof(key) );
		if ( bank.Length < 16 || bank.Length % 4 != 0 ) throw InvalidBank();
		if ( !BitConverter.IsLittleEndian ) throw new PlatformNotSupportedException( "Enhanced AWC decoding requires a little-endian host." );
		var words = MemoryMarshal.Cast<byte, uint>( bank );
		Span<uint> keyWords = stackalloc uint[4];
		for ( int i = 0; i < keyWords.Length; i++ ) keyWords[i] = Word( key[(4 * i)..] );

		const uint delta = 0x9e3779b9;
		const uint tweak = 0x7b3a207f;
		unchecked
		{
			uint sum = delta * (uint)(6 + 52 / words.Length);
			uint next = words[0];
			while ( sum != 0 )
			{
				int selector = (int)((sum >> 2) & 3);
				for ( int i = words.Length - 1; i >= 0; i-- )
				{
					if ( (i & 0xffff) == 0 ) token.ThrowIfCancellationRequested();
					uint previous = words[i == 0 ? words.Length - 1 : i - 1];
					uint mix = (((previous >> 5) ^ (next << 2)) + ((next >> 3) ^ (previous << 4)))
						^ ((sum ^ next) + (keyWords[(i & 3) ^ selector] ^ previous ^ tweak));
					next = words[i] -= mix;
				}
				sum -= delta;
			}
		}

	}

	internal static Stream[] Read( ReadOnlySpan<byte> bank )
	{
		if ( bank.Length < 16 || !bank[..4].SequenceEqual( "ADAT"u8 ) )
			throw new InvalidDataException( "Expected a decoded little-endian AWC bank." );
		int flags = BinaryPrimitives.ReadUInt16LittleEndian( bank[6..] );
		bool indexed = (flags & 1) != 0;
		int count = BoundedInt( bank[8..], (bank.Length - 16) / (indexed ? 6 : 4) );
		int heads = 16 + (indexed ? count * 2 : 0);
		int chunks = heads + count * 4;
		if ( chunks > bank.Length ) throw InvalidBank();
		var streams = new List<Stream>();
		for ( int i = 0; i < count; i++ )
		{
			uint header = Word( bank[(heads + 4 * i)..] );
			ReadOnlySpan<byte> grains = default, loops = default;
			for ( int j = 0; j < header >> 29; j++ )
			{
				ulong entry = BinaryPrimitives.ReadUInt64LittleEndian( Take( bank, ref chunks, 8 ) );
				int offset = (int)(entry & 0xfffffff);
				int size = (int)((entry >> 28) & 0xfffffff);
				var payload = Take( bank, ref offset, size );
				if ( entry >> 56 == 0x5a ) grains = payload;
				if ( entry >> 56 == 0xd9 ) loops = payload;
			}
			if ( grains.IsEmpty ) continue;
			var grainTable = ReadGrains( grains );
			streams.Add( new( header & 0x1fffffff, grainTable, ReadLoops( loops, grainTable.Length ) ) );
		}
		return streams.ToArray();
	}

	static Grain[] ReadGrains( ReadOnlySpan<byte> bytes )
	{
		if ( bytes.Length < 16 || (bytes.Length - 4) % 12 != 0 ) throw InvalidBank();
		var grains = new Grain[(bytes.Length - 4) / 12];
		for ( int i = 0; i < grains.Length; i++ )
		{
			var row = bytes[(i * 12)..];
			int sample = BoundedInt( row, int.MaxValue );
			float hertz = BinaryPrimitives.ReadSingleLittleEndian( row[4..] );
			if ( !float.IsFinite( hertz ) || hertz <= 0 || (i > 0 && sample <= grains[i - 1].Sample) )
				throw InvalidBank();
			grains[i] = new( sample, hertz );
		}
		return grains;
	}

	static int[][] ReadLoops( ReadOnlySpan<byte> bytes, int grainCount )
	{
		if ( bytes.IsEmpty ) return [];
		int offset = 0;
		int count = BoundedInt( Take( bytes, ref offset, 4 ), (bytes.Length - 4) / 16 );
		var loops = new int[count][];
		for ( int i = 0; i < count; i++ )
		{
			var header = Take( bytes, ref offset, 12 );
			int length = BoundedInt( header[4..], (bytes.Length - offset) / 4 );
			if ( length == 0 ) throw InvalidBank();
			var indices = loops[i] = new int[length];
			for ( int j = 0; j < length; j++ )
				indices[j] = BoundedInt( Take( bytes, ref offset, 4 ), grainCount - 1 );
		}
		if ( offset != bytes.Length ) throw InvalidBank();
		return loops;
	}

	static ReadOnlySpan<byte> Take( ReadOnlySpan<byte> source, scoped ref int offset, int count )
	{
		if ( offset > source.Length || count > source.Length - offset ) throw InvalidBank();
		var result = source.Slice( offset, count );
		offset += count;
		return result;
	}

	static uint Word( ReadOnlySpan<byte> bytes ) => BinaryPrimitives.ReadUInt32LittleEndian( bytes );
	static int BoundedInt( ReadOnlySpan<byte> bytes, int max ) => Word( bytes ) <= (uint)max ? (int)Word( bytes ) : throw InvalidBank();
	static InvalidDataException InvalidBank() => new( "Invalid AWC grain or loop metadata." );
}
