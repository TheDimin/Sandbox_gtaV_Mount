using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;

namespace GtaV.ManagedReader;

internal static class AwcMpegFrames
{
	internal readonly record struct Frame( int Offset, int Bytes, int SampleRate, int Samples, int ReservoirBytes );
	static ReadOnlySpan<int> Mpeg1Rates => [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320];
	static ReadOnlySpan<int> LowRates => [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160];
	static ReadOnlySpan<int> SampleRates => [44100, 48000, 32000];

	internal static uint CountSamples( ReadOnlySpan<byte> segment, CancellationToken token )
	{
		uint samples = 0;
		for ( int offset = 0; offset < segment.Length; )
		{
			token.ThrowIfCancellationRequested();
			int required = Math.Min( 8, segment.Length - offset );
			var frame = Parse( segment.Slice( offset, required ), offset );
			if ( frame.Bytes > segment.Length - offset )
				throw new InvalidDataException( $"MPEG frame at {offset} extends past its AWC segment." );
			if ( offset == 0 && frame.ReservoirBytes != 0 )
				throw new InvalidDataException( "The AWC MPEG block cannot be decoded independently." );
			samples = checked(samples + (uint)frame.Samples);
			offset += frame.Bytes;
		}
		return samples;
	}

	static Frame Parse( ReadOnlySpan<byte> bytes, int offset )
	{
		if ( bytes.Length < 4 ) throw InvalidHeader( offset );
		uint header = BinaryPrimitives.ReadUInt32BigEndian( bytes );
		int version = (int)(header >> 19) & 3;
		int layer = (int)(header >> 17) & 3;
		int bitrate = (int)(header >> 12) & 15;
		int rate = (int)(header >> 10) & 3;
		if ( (header >> 21) != 0x7ff || layer != 1 || version == 1 || bitrate is 0 or 15 || rate == 3 )
			throw InvalidHeader( offset );

		bool mpeg1 = version == 3;
		int sampleRate = SampleRates[rate] >> (version == 0 ? 2 : mpeg1 ? 0 : 1);
		int length = (mpeg1 ? 144000 * Mpeg1Rates[bitrate] : 72000 * LowRates[bitrate]) / sampleRate + ((int)(header >> 9) & 1);
		int sideInfo = (header & 0x10000) == 0 ? 6 : 4;
		if ( bytes.Length < sideInfo + (mpeg1 ? 2 : 1) ) throw InvalidHeader( offset );
		int reservoir = mpeg1 ? (bytes[sideInfo] << 1) | (bytes[sideInfo + 1] >> 7) : bytes[sideInfo];
		return new( offset, length, sampleRate, mpeg1 ? 1152 : 576, reservoir );
	}

	static InvalidDataException InvalidHeader( int offset ) => new( $"Invalid Layer III header at AWC segment byte {offset}." );
}
