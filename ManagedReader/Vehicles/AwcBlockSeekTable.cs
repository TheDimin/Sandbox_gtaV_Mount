using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace GtaV.ManagedReader;

internal sealed class AwcBlockSeekTable( uint[] starts )
{
	internal int FindBlock( uint frame )
	{
		int block = Array.BinarySearch( starts, frame );
		return block < 0 ? ~block - 1 : block;
	}

	internal uint Start( int block ) => starts[block];
	internal uint End( int block, uint channelFrames )
		=> block + 1 < starts.Length ? Math.Min( starts[block + 1], channelFrames ) : channelFrames;

	internal static async ValueTask<AwcBlockSeekTable> ReadAsync( Stream bank, AwcDirectory directory, uint blockCount, CancellationToken token )
	{
		var table = Array.Find( directory.Tracks[0].Chunks, chunk => chunk.Type == 0xa3 );
		if ( table.Length != sizeof(uint) * (long)blockCount )
			throw new InvalidDataException( "Invalid AWC block seek table length." );
		var starts = new uint[blockCount];
		var bytes = new byte[Math.Min( table.Length, 8192 )];
		bank.Position = table.Offset;
		for ( int offset = 0; offset < starts.Length; )
		{
			token.ThrowIfCancellationRequested();
			int count = Math.Min( starts.Length - offset, bytes.Length / sizeof(uint) );
			await bank.ReadExactlyAsync( bytes.AsMemory( 0, count * sizeof(uint) ), token ).ConfigureAwait( false );
			for ( int i = 0; i < count; i++ )
			{
				var word = bytes.AsSpan( i * sizeof(uint), sizeof(uint) );
				int index = offset + i;
				starts[index] = directory.BigEndian ? BinaryPrimitives.ReadUInt32BigEndian( word ) : BinaryPrimitives.ReadUInt32LittleEndian( word );
				if ( index == 0 ? starts[index] != 0 : starts[index] <= starts[index - 1] )
					throw new InvalidDataException( "AWC block seek positions are out of order." );
			}
			offset += count;
		}
		return new( starts );
	}
}
