#if GTAV_STOCK_ENGINE
using System;
using System.Buffers.Binary;
using System.IO;

namespace GtaV;

internal sealed record MountWave( ushort Format, ushort Channels, uint SampleRate, ushort BitsPerSample, byte[] PCMData )
{
	internal static MountWave FromWav( ReadOnlySpan<byte> wave )
	{
		if ( wave.Length < 12 || !wave[..4].SequenceEqual( "RIFF"u8 ) || !wave[8..12].SequenceEqual( "WAVE"u8 ) )
			throw new InvalidDataException( "Expected a RIFF WAVE file." );

		ReadOnlySpan<byte> format = default;
		ReadOnlySpan<byte> samples = default;
		bool hasSamples = false;
		var chunks = wave[12..];
		while ( chunks.Length >= 8 )
		{
			var kind = chunks[..4];
			uint size = BinaryPrimitives.ReadUInt32LittleEndian( chunks[4..] );
			if ( size > chunks.Length - 8 )
				throw new InvalidDataException( "Truncated WAVE chunk." );

			var data = chunks.Slice( 8, (int)size );
			if ( kind.SequenceEqual( "fmt "u8 ) && format.IsEmpty ) format = data;
			if ( kind.SequenceEqual( "data"u8 ) && !hasSamples )
			{
				samples = data;
				hasSamples = true;
			}

			chunks = chunks[(8 + (int)size)..];
			if ( (size & 1) != 0 && !chunks.IsEmpty ) chunks = chunks[1..];
		}

		if ( format.Length < 16 || !hasSamples )
			throw new InvalidDataException( "WAVE format or sample data is missing." );

		return new( BinaryPrimitives.ReadUInt16LittleEndian( format ), BinaryPrimitives.ReadUInt16LittleEndian( format[2..] ),
			BinaryPrimitives.ReadUInt32LittleEndian( format[4..] ), BinaryPrimitives.ReadUInt16LittleEndian( format[14..] ), samples.ToArray() );
	}
}
#endif
