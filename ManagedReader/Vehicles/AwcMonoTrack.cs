using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace GtaV.ManagedReader;

internal sealed class AwcMonoTrack( Stream bank, AwcDirectory directory, AwcDirectory.Track track,
	AwcDirectory.Chunk data, AwcDirectory.WaveFormat format, int storedFrames, byte[] key,
	AwcBankCache cache, ArchiveIndex.FileEntry file ) : IDisposable
{
	byte[] decoded;
	AwcIma.TrackReader ima;
	AwcMpegDecoder mpeg;
	AwcMpegTrackStream mpegInput;
	int mpegCursor;

	internal AwcDirectory.WaveFormat Format { get; } = format;
	internal int FrameCount => (int)Format.Samples;
	internal int SampleRate => Format.SampleRate;
	internal byte Codec => Format.Codec;

	internal ValueTask<AwcDirectory.Marker[]> ReadMarkersAsync( CancellationToken token )
		=> directory.ReadMarkersAsync( bank, track, token );

	internal static AwcMonoTrack TryOpen( Stream bank, AwcDirectory directory, uint stream, Func<byte[]> readKey = null,
		bool containerDecoded = false, AwcBankCache cache = null, ArchiveIndex.FileEntry file = default )
	{
		bool protectedPayload = !containerDecoded && (directory.Flags & 0x00080000) != 0;
		if ( protectedPayload && readKey is null ) return null;
		uint trackId = stream & 0x1fffffff;
		if ( trackId == 0 || (directory.Tracks.Length > 0 && directory.Tracks[0].Id == 0) ) return null;
		foreach ( var track in directory.Tracks )
		{
			if ( track.Id != trackId ) continue;
			var data = Array.Find( track.Chunks, chunk => chunk.Type == 0x55 );
			if ( data.Length == 0 || directory.ReadWaveFormat( bank, track ) is not { } format ) return null;
			byte codec = format.Codec;
			if ( codec is not (0 or 1 or 4 or 7) ) return null;
			uint count = format.Samples;
			int rate = format.SampleRate;
			long required = codec switch { 4 => AwcIma.RequiredBytes( count ), 7 => 4, _ => 2L * count };
			bool omittedTail = codec == 4 && (count & 1) != 0 && required == data.Length + 1L
				&& AwcIma.RequiredBytes( count - 1 ) == data.Length;
			if ( rate == 0 || count == 0 || count > int.MaxValue || (required > data.Length && !omittedTail) )
				throw new InvalidDataException( $"Invalid format for AWC track {trackId:x8}." );
			byte[] key = null;
			if ( protectedPayload )
			{
				if ( data.Length is < 16 or > AwcBankCache.MaxTrackBytes || data.Length % 4 != 0 ) return null;
				key = readKey();
				if ( key?.Length != 16 ) return null;
			}
			return new( bank, directory, track, data, format, (int)count - (omittedTail ? 1 : 0), key, cache, file );
		}
		return null;
	}

	internal async ValueTask<int> ReadFramesAsync( int firstFrame, Memory<byte> destination, CancellationToken cancellationToken = default )
	{
		ArgumentOutOfRangeException.ThrowIfNegative( firstFrame );
		ArgumentOutOfRangeException.ThrowIfGreaterThan( firstFrame, FrameCount );
		int count = Math.Min( FrameCount - firstFrame, destination.Length / 2 );
		if ( count == 0 ) return 0;
		cancellationToken.ThrowIfCancellationRequested();
		int available = Math.Min( count, Math.Max( 0, storedFrames - firstFrame ) );
		destination = destination[..(2 * count)];
		destination.Span[(2 * available)..].Clear();
		if ( available == 0 ) return count;
		if ( key is null && Codec == 7 )
		{
			ReadMpeg( firstFrame, destination.Span, cancellationToken );
			return count;
		}
		if ( key is not null )
		{
			decoded ??= cache is null
				? await AwcBankCache.ReadProtectedAsync( bank, data.Offset, data.Length, key, cancellationToken ).ConfigureAwait( false )
				: await cache.GetTrackAsync( file, bank, data, key, cancellationToken ).ConfigureAwait( false );
			if ( Codec == 7 )
			{
				ReadMpeg( firstFrame, destination.Span, cancellationToken );
				return count;
			}
			using var clear = new MemoryStream( decoded, writable: false );
			await DecodeAsync( clear, 0, firstFrame, destination[..(2 * available)], cancellationToken ).ConfigureAwait( false );
			return count;
		}
		await DecodeAsync( bank, data.Offset, firstFrame, destination[..(2 * available)], cancellationToken ).ConfigureAwait( false );
		return count;
	}

	void ReadMpeg( int firstFrame, Span<byte> destination, CancellationToken token )
	{
		mpeg ??= new();
		try
		{
			DecodeMpeg( firstFrame, destination, token );
		}
		catch ( OperationCanceledException )
		{
			mpeg.Dispose();
			mpegInput = null;
			throw;
		}
	}

	void DecodeMpeg( int firstFrame, Span<byte> destination, CancellationToken token )
	{
		if ( !mpeg.IsOpen || firstFrame < mpegCursor )
		{
			mpegInput = decoded is null
				? new( bank, data.Offset, data.Length )
				: new( new MemoryStream( decoded, writable: false ), 0, decoded.Length, ownsBank: true );
			mpegInput.Cancellation = token;
			mpeg.Open( mpegInput );
			mpegCursor = 0;
		}
		if ( mpegInput is not null ) mpegInput.Cancellation = token;
		while ( mpegCursor < firstFrame )
		{
			token.ThrowIfCancellationRequested();
			mpegCursor += mpeg.Discard( (uint)(firstFrame - mpegCursor) );
		}
		while ( !destination.IsEmpty )
		{
			int count = mpeg.Read( destination, token );
			mpegCursor += count;
			destination = destination[(2 * count)..];
		}
	}

	public void Dispose() => mpeg?.Dispose();

	async ValueTask DecodeAsync( Stream source, int offset, int firstFrame, Memory<byte> bytes, CancellationToken cancellationToken )
	{
		if ( Codec == 4 )
		{
			ima ??= new( storedFrames );
			await ima.ReadAsync( source, offset, firstFrame, bytes, cancellationToken ).ConfigureAwait( false );
			return;
		}
		source.Position = offset + 2L * firstFrame;
		await source.ReadExactlyAsync( bytes, cancellationToken ).ConfigureAwait( false );
		if ( directory.BigEndian )
		{
			var samples = bytes.Span;
			for ( int i = 0; i < samples.Length; i += 2 )
				(samples[i], samples[i + 1]) = (samples[i + 1], samples[i]);
		}
	}
}
