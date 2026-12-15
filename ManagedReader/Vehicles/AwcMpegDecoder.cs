using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using NLayer;

namespace GtaV.ManagedReader;

internal sealed class AwcMpegDecoder : IDisposable
{
	readonly float[] samples = new float[1152];
	Stream input;
	MpegFile decoder;
	internal bool IsOpen => decoder is not null;

	internal void Open( byte[] bytes, int length, int? sampleRate = null )
		=> Open( new MemoryStream( bytes, 0, length, writable: false ), sampleRate );

	internal void Open( Stream stream, int? sampleRate = null )
	{
		Dispose();
		input = stream;
		try
		{
			decoder = new MpegFile( input );
			if ( decoder.Channels != 1 || (sampleRate.HasValue && decoder.SampleRate != sampleRate.Value) )
				throw new InvalidDataException( "The AWC MPEG channel format differs from its metadata." );
		}
		catch
		{
			Dispose();
			throw;
		}
	}

	internal int Discard( uint count ) => ReadSamples( (int)Math.Min( samples.Length, count ) );

	internal int Read( Span<byte> destination, CancellationToken token )
	{
		token.ThrowIfCancellationRequested();
		int count = ReadSamples( Math.Min( samples.Length, destination.Length / sizeof(short) ) );
		for ( int i = 0; i < count; i++ )
		{
			var sample = (short)Math.Clamp( (int)MathF.Round( samples[i] * 32768f ), short.MinValue, short.MaxValue );
			BinaryPrimitives.WriteInt16LittleEndian( destination[(2 * i)..], sample );
		}
		return count;
	}

	int ReadSamples( int count )
	{
		int read = decoder.ReadSamples( samples, 0, count );
		if ( read == 0 ) throw new InvalidDataException( "An AWC MPEG channel ended before its authored boundary." );
		return read;
	}

	public void Dispose()
	{
		decoder?.Dispose();
		decoder = null;
		input?.Dispose();
		input = null;
	}
}
