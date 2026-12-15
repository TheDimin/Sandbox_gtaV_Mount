using System;
using System.Collections.Generic;
using System.IO;
using NumericsVector4 = System.Numerics.Vector4;
using static GtaV.ManagedReader.MetaResource;

namespace GtaV.ManagedReader;

internal static class AnimationFrames
{
	internal readonly record struct Track( ushort Bone, byte Kind );
	internal readonly record struct Animation( float Duration, Track[] Tracks, NumericsVector4[,] Frames );
	readonly record struct Channel( int Track, int Component, int Type, NumericsVector4 Constant,
		int Bits, float Scale, float Offset, float[] Values );

	internal static Animation Read( RscResource resource, ulong address )
	{
		var header = resource.At( address, 0x60 );
		int frameCount = Short( header, 0x14 );
		int sequenceLimit = Short( header, 0x16 );
		float duration = Float( header, 0x18 );
		int sequenceCount = Short( header, 0x48 );
		int trackCount = Short( header, 0x58 );
		if ( frameCount == 0 || sequenceLimit == 0 || sequenceCount == 0
			|| (sequenceCount - 1) * (long)sequenceLimit >= frameCount
			|| sequenceCount * (long)sequenceLimit + 1 < frameCount
			|| !float.IsFinite( duration ) || duration < 0 || (long)frameCount * trackCount > 4_000_000 )
			throw new InvalidDataException( $"Invalid animation dimensions ({frameCount} frames, {sequenceLimit} limit, {sequenceCount} sequences, {trackCount} tracks, {duration} seconds)." );

		var tracks = new Track[trackCount];
		var trackData = resource.At( Pointer( header, 0x50 ), trackCount * 4 );
		for ( int i = 0; i < tracks.Length; i++ )
			tracks[i] = new( Short( trackData, i * 4 ), trackData[i * 4 + 3] );

		var frames = new NumericsVector4[frameCount, trackCount];
		var sequences = resource.At( Pointer( header, 0x40 ), sequenceCount * 8 );
		for ( int i = 0; i < sequenceCount; i++ )
		{
			int first = i * sequenceLimit;
			int count = i + 1 == sequenceCount ? frameCount - first : sequenceLimit;
			ReadSequence( resource, Pointer( sequences, i * 8 ), frames, first, count );
		}

		return new( duration, tracks, frames );
	}

	static void ReadSequence( RscResource resource, ulong address, NumericsVector4[,] frames, int first, int outputCount )
	{
		var header = resource.At( address, 32 );
		var data = resource.At( address + 32, checked((int)Word( header, 4 )) );
		int frameStart = checked((int)Word( header, 12 ));
		int frameCount = Short( header, 22 );
		int stride = Short( header, 24 );
		int tableStart = checked(frameStart + frameCount * stride);
		int descriptors = checked(tableStart + 18);
		if ( frameCount < outputCount || frameCount > outputCount + 1 || descriptors > data.Length )
			throw new InvalidDataException( "Invalid animation sequence length." );

		var parameters = data[..frameStart];
		var channels = new List<Channel>();
		var reconstructed = new bool[frames.GetLength( 1 )];
		int position = 0;
		int bitsPerFrame = 0;
		for ( int type = 0; type < 9; type++ )
		{
			int count = Short( data, tableStart + type * 2 );
			int paddedSize = ((count + 3) & ~3) * 2;
			if ( paddedSize > data.Length - descriptors )
				throw new InvalidDataException( "Invalid animation channel table." );
			for ( int i = 0; i < count; i++ )
			{
				int descriptor = Short( data, descriptors + i * 2 );
				int track = descriptor >> 2;
				if ( track >= frames.GetLength( 1 ) )
					throw new InvalidDataException( "Animation channel refers to a missing track." );
				if ( type >= 7 )
				{
					if ( reconstructed[track] ) continue;
					reconstructed[track] = true;
				}
				var channel = ReadChannel( parameters, ref position, type, track, descriptor & 3, frameCount, header[30] );
				channels.Add( channel );
				bitsPerFrame += channel.Bits;
			}
			descriptors += paddedSize;
		}
		if ( bitsPerFrame > stride * 8 )
			throw new InvalidDataException( "Animation channels exceed their frame size." );

		for ( int frame = first; frame < first + outputCount; frame++ )
		{
			int bit = 0;
			var packed = data.Slice( frameStart + (frame - first) * stride, stride );
			foreach ( var channel in channels )
			{
				ref var value = ref frames[frame, channel.Track];
				if ( channel.Type is 0 or 1 )
					value = channel.Constant;
				else if ( channel.Type < 7 )
					value[channel.Component] = Sample( channel, packed, ref bit, frame - first );
			}
			foreach ( var channel in channels )
			{
				if ( channel.Type < 7 ) continue;
				ref var value = ref frames[frame, channel.Track];
				float missing = MathF.Sqrt( MathF.Max( 0, 1 - value.X * value.X - value.Y * value.Y - value.Z * value.Z ) );
				for ( int component = 3; component > channel.Component; component-- )
					value[component] = value[component - 1];
				value[channel.Component] = missing;
			}
		}
	}

	static Channel ReadChannel( ReadOnlySpan<byte> data, ref int offset, int type, int track, int component, int frames, int chunk )
	{
		int size = type switch { 0 or 1 => 12, 2 => 4, 4 => 12, 5 => 20, 6 => 16, _ => 0 };
		if ( size > data.Length - offset )
			throw new InvalidDataException( "Truncated animation channel parameters." );
		var row = data.Slice( offset, size );
		NumericsVector4 constant = default;
		int bits = 0;
		float scale = 0, bias = 0;
		float[] values = null;
		switch ( type )
		{
			case 0:
			case 1:
				constant = new( Float( row, 0 ), Float( row, 4 ), Float( row, 8 ), 0 );
				if ( type == 0 ) constant.W = MathF.Sqrt( MathF.Max( 0, 1 - constant.LengthSquared() ) );
				break;
			case 2:
				bias = Float( row, 0 );
				break;
			case 3:
				bits = 32;
				break;
			case 4:
				bits = Width( Word( row, 0 ) );
				scale = Float( row, 4 );
				bias = Float( row, 8 );
				break;
			case 5:
				bits = Width( Word( row, 0 ) );
				int width = Width( Word( row, 4 ) );
				var table = ReadWords( data, offset + size, Word( row, 8 ) );
				scale = Float( row, 12 );
				bias = Float( row, 16 );
				if ( width == 0 ) throw new InvalidDataException( "Invalid animation lookup width." );
				int count = (int)Math.Min( (ulong)table.Length * 8 / (uint)width, 1ul << bits );
				values = new float[count];
				int bit = 0;
				for ( int i = 0; i < count; i++ )
					values[i] = ReadBits( table, ref bit, width ) * scale + bias;
				size += table.Length;
				break;
			case 6:
				var payload = ReadWords( data, offset, Word( row, 0 ) );
				if ( payload.Length < size || chunk == 0 )
					throw new InvalidDataException( "Invalid linear animation channel." );
				values = ReadLinear( payload[size..], Word( row, 4 ), Float( row, 8 ), Float( row, 12 ), frames, chunk );
				size = payload.Length;
				break;
		}
		offset += size;
		return new( track, component, type, constant, bits, scale, bias, values );
	}

	static float Sample( Channel channel, ReadOnlySpan<byte> data, ref int bit, int frame )
	{
		uint encoded = ReadBits( data, ref bit, channel.Bits );
		return channel.Type switch
		{
			3 => BitConverter.UInt32BitsToSingle( encoded ),
			4 => encoded * channel.Scale + channel.Offset,
			5 when encoded < channel.Values.Length => channel.Values[encoded],
			5 => throw new InvalidDataException( "Invalid animation lookup index." ),
			6 => channel.Values[frame],
			_ => channel.Offset
		};
	}

	static float[] ReadLinear( ReadOnlySpan<byte> data, uint widths, float scale, float bias, int frames, int chunkSize )
	{
		int offsetWidth = Width( widths & 255 );
		int startWidth = Width( (widths >> 8) & 255 );
		int deltaWidth = Width( (widths >> 16) & 255 );
		int chunks = (frames + chunkSize - 1) / chunkSize;
		int deltaStart = chunks * (offsetWidth + startWidth);
		var result = new float[frames];
		for ( int chunk = 0; chunk < chunks; chunk++ )
		{
			int offset = chunk * offsetWidth;
			int start = chunks * offsetWidth + chunk * startWidth;
			int bit = checked(deltaStart + (int)ReadBits( data, ref offset, offsetWidth ));
			long value = ReadBits( data, ref start, startWidth );
			long speed = 0;
			int end = Math.Min( (chunk + 1) * chunkSize, frames );
			for ( int frame = chunk * chunkSize; frame < end; frame++ )
			{
				result[frame] = value * scale + bias;
				if ( frame + 1 == end ) break;
				long delta = ReadBits( data, ref bit, deltaWidth );
				int zeros = 0;
				while ( ReadBits( data, ref bit, 1 ) == 0 )
				{
					if ( ++zeros > (uint.MaxValue >> deltaWidth) )
						throw new InvalidDataException( "Invalid linear animation delta." );
				}
				delta += (long)zeros << deltaWidth;
				speed += delta != 0 && ReadBits( data, ref bit, 1 ) != 0 ? -delta : delta;
				value += speed;
			}
		}
		return result;
	}

	static ReadOnlySpan<byte> ReadWords( ReadOnlySpan<byte> data, int offset, uint words )
	{
		if ( words > (data.Length - offset) / 4 )
			throw new InvalidDataException( "Truncated animation channel payload." );
		return data.Slice( offset, (int)words * 4 );
	}

	static int Width( uint width ) => width <= 32
		? (int)width : throw new InvalidDataException( "Invalid animation bit width." );

	static uint ReadBits( ReadOnlySpan<byte> data, ref int bit, int width )
	{
		if ( bit < 0 || (long)bit + width > (long)data.Length * 8 )
			throw new InvalidDataException( "Truncated animation bit stream." );
		uint value = 0;
		for ( int shift = 0; shift < width; )
		{
			int available = Math.Min( width - shift, 8 - (bit & 7) );
			uint mask = (1u << available) - 1;
			value |= (((uint)data[bit >> 3] >> (bit & 7)) & mask) << shift;
			bit += available;
			shift += available;
		}
		return value;
	}
}
