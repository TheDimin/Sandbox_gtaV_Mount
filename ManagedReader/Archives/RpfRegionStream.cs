using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace GtaV.ManagedReader;

internal sealed class RpfRegionStream : Stream
{
	SafeFileHandle file;
	readonly long start, length;
	long read;

	internal RpfRegionStream( SafeFileHandle file, long start, long length )
	{
		bool acquired = false;
		file.DangerousAddRef( ref acquired );
		this.file = file;
		this.start = start;
		this.length = length;
	}

	~RpfRegionStream() => Dispose( false );

	public override bool CanRead => file is not null;
	public override bool CanSeek => file is not null;
	public override bool CanWrite => false;
	public override long Length => length;
	public override long Position { get => read; set => Seek( value, SeekOrigin.Begin ); }

	public override int Read( byte[] buffer, int offset, int count ) => Read( buffer.AsSpan( offset, count ) );

	public override int Read( Span<byte> buffer )
	{
		ObjectDisposedException.ThrowIf( file is null, this );
		int count = (int)Math.Min( Length - read, buffer.Length );
		if ( count == 0 ) return 0;
		int actual = RandomAccess.Read( file, buffer[..count], start + read );
		if ( actual == 0 ) throw new EndOfStreamException( "Archive entry was truncated." );
		read += actual;
		return actual;
	}

	public override void Flush() { }
	public override long Seek( long offset, SeekOrigin origin )
	{
		ObjectDisposedException.ThrowIf( file is null, this );
		long basis = origin switch
		{
			SeekOrigin.Begin => 0,
			SeekOrigin.Current => read,
			SeekOrigin.End => length,
			_ => throw new ArgumentOutOfRangeException( nameof( origin ) )
		};
		if ( offset < -basis || offset > length - basis )
			throw new IOException( "The seek is outside the archive entry." );
		return read = basis + offset;
	}

	public override async ValueTask<int> ReadAsync( Memory<byte> buffer, CancellationToken cancellationToken = default )
	{
		ObjectDisposedException.ThrowIf( file is null, this );
		cancellationToken.ThrowIfCancellationRequested();
		int count = (int)Math.Min( length - read, buffer.Length );
		if ( count == 0 ) return 0;
		int actual = await RandomAccess.ReadAsync( file, buffer[..count], start + read, cancellationToken ).ConfigureAwait( false );
		if ( actual == 0 ) throw new EndOfStreamException( "Archive entry was truncated." );
		read += actual;
		return actual;
	}
	public override void SetLength( long value ) => throw new NotSupportedException();
	public override void Write( byte[] buffer, int offset, int count ) => throw new NotSupportedException();

	protected override void Dispose( bool disposing )
	{
		var handle = file;
		file = null;
		handle?.DangerousRelease();
		base.Dispose( disposing );
	}
}
