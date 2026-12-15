using System;
using System.IO;
using System.Threading;

namespace GtaV.ManagedReader;

internal sealed class AwcMpegTrackStream( Stream bank, int start, int length, bool ownsBank = false ) : Stream
{
	readonly byte[] buffer = new byte[Math.Min( 8192, length )];
	long position;
	long bufferStart = -1;
	int buffered;

	internal CancellationToken Cancellation { get; set; }
	public override bool CanRead => true;
	public override bool CanSeek => false;
	public override bool CanWrite => false;
	public override long Length => length;
	public override long Position { get => position; set => throw new NotSupportedException(); }

	public override int Read( byte[] destination, int offset, int count ) => Read( destination.AsSpan( offset, count ) );

	public override int Read( Span<byte> destination )
	{
		Cancellation.ThrowIfCancellationRequested();
		if ( destination.IsEmpty || position == length ) return 0;
		if ( position < bufferStart || position >= bufferStart + buffered )
		{
			buffered = 0;
			bank.Position = start + position;
			int count = (int)Math.Min( buffer.Length, length - position );
			bank.ReadExactly( buffer.AsSpan( 0, count ) );
			bufferStart = position;
			buffered = count;
		}

		int offset = (int)(position - bufferStart);
		int read = Math.Min( destination.Length, buffered - offset );
		buffer.AsSpan( offset, read ).CopyTo( destination );
		position += read;
		return read;
	}

	public override long Seek( long offset, SeekOrigin origin ) => throw new NotSupportedException();
	public override void Flush() { }
	public override void SetLength( long value ) => throw new NotSupportedException();
	public override void Write( byte[] source, int offset, int count ) => throw new NotSupportedException();

	protected override void Dispose( bool disposing )
	{
		if ( disposing && ownsBank ) bank.Dispose();
		base.Dispose( disposing );
	}
}
