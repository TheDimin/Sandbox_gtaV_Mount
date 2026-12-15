using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace GtaV.ManagedReader;

internal static class AwcIma
{
	internal const int BlockBytes = 2048;
	const int HeaderBytes = 4;
	internal const int BlockFrames = (BlockBytes - HeaderBytes) * 2;

	static ReadOnlySpan<int> StepAdjust => [-1, -1, -1, -1, 2, 4, 6, 8];
	static ReadOnlySpan<int> Steps =>
	[
		7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31, 34, 37, 41, 45,
		50, 55, 60, 66, 73, 80, 88, 97, 107, 118, 130, 143, 157, 173, 190, 209, 230,
		253, 279, 307, 337, 371, 408, 449, 494, 544, 598, 658, 724, 796, 876, 963, 1060,
		1166, 1282, 1411, 1552, 1707, 1878, 2066, 2272, 2499, 2749, 3024, 3327, 3660,
		4026, 4428, 4871, 5358, 5894, 6484, 7132, 7845, 8630, 9493, 10442, 11487,
		12635, 13899, 15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794, 32767
	];

	internal static long RequiredBytes( uint frames )
	{
		int tail = (int)(frames % BlockFrames);
		return (long)(frames / BlockFrames) * BlockBytes + (tail == 0 ? 0 : HeaderBytes + (tail + 1) / 2);
	}

	internal sealed class TrackReader( int storedFrames )
	{
		readonly byte[] compressed = new byte[BlockBytes];
		readonly byte[] pcm = new byte[BlockFrames * sizeof(short)];
		int cachedBlock = -1;

		internal async ValueTask ReadAsync( Stream bank, int offset, int firstFrame, Memory<byte> destination, CancellationToken token )
		{
			int block = firstFrame / BlockFrames;
			int skip = firstFrame % BlockFrames;
			while ( !destination.IsEmpty )
			{
				token.ThrowIfCancellationRequested();
				int blockFrames = Math.Min( BlockFrames, storedFrames - block * BlockFrames );
				if ( cachedBlock != block )
				{
					int bytes = HeaderBytes + (blockFrames + 1) / 2;
					bank.Position = offset + (long)block * BlockBytes;
					await bank.ReadExactlyAsync( compressed.AsMemory( 0, bytes ), token ).ConfigureAwait( false );
					token.ThrowIfCancellationRequested();
					Decode( compressed, 0, pcm.AsSpan( 0, blockFrames * sizeof(short) ) );
					cachedBlock = block;
				}
				int frames = Math.Min( blockFrames - skip, destination.Length / sizeof(short) );
				pcm.AsMemory( skip * sizeof(short), frames * sizeof(short) ).CopyTo( destination );
				destination = destination[(frames * sizeof(short))..];
				block++;
				skip = 0;
			}
		}
	}

	internal static void Decode( ReadOnlySpan<byte> block, int skip, Span<byte> destination )
	{
		int stepIndex = Math.Clamp( (int)BinaryPrimitives.ReadInt16LittleEndian( block ), 0, Steps.Length - 1 );
		int sample = BinaryPrimitives.ReadInt16LittleEndian( block[2..] );
		int end = skip + destination.Length / 2;
		for ( int i = 0; i < end; i++ )
		{
			int nibble = (block[HeaderBytes + i / 2] >> ((i & 1) * 4)) & 15;
			int step = Steps[stepIndex];
			int magnitude = nibble & 7;
			int delta = ((2 * magnitude + 1) * step) >> 3;
			sample = Math.Clamp( sample + ((nibble & 8) != 0 ? -delta : delta), short.MinValue, short.MaxValue );
			stepIndex = Math.Clamp( stepIndex + StepAdjust[magnitude], 0, Steps.Length - 1 );
			if ( i >= skip ) BinaryPrimitives.WriteInt16LittleEndian( destination[(2 * (i - skip))..], (short)sample );
		}
	}
}
