using System;
using System.Buffers.Binary;
using System.IO;
using Sandbox;
using Sandbox.Mounting;

namespace GtaV;

internal static class TextureMipPreview
{
	internal static Texture Create( BinaryReader reader, int limit, out int resolution )
	{
		resolution = 0;
		var stream = reader.BaseStream;
		Span<byte> header = stackalloc byte[128];
		try
		{
			if ( stream.Length < header.Length ) return null;
			stream.ReadExactly( header );
			int width = Read( header, 16 ), height = Read( header, 12 ), levels = Read( header, 28 );
			if ( Read( header, 0 ) != 0x20534444 || Read( header, 4 ) != 124 || Read( header, 76 ) != 32 ||
				Read( header, 112 ) != 0 || (Read( header, 8 ) & 0x20000) == 0 ||
				width is <= 0 or > 32768 || height is <= 0 or > 32768 || levels is < 2 or > 16 ||
				Math.Max( width, height ) <= limit ) return null;
			var format = Read( header, 84 ) switch
			{
				0x31545844 => ImageFormat.DXT1,
				0x33545844 => ImageFormat.DXT3,
				0x35545844 => ImageFormat.DXT5,
				_ => ImageFormat.Default
			};
			if ( format == ImageFormat.Default ) return null;
			int block = format == ImageFormat.DXT1 ? 8 : 16;
			long offset = 128;
			while ( Math.Max( width, height ) > limit && levels > 1 )
			{
				offset += Size( width, height, block );
				width = Math.Max( 1, width / 2 );
				height = Math.Max( 1, height / 2 );
				levels--;
			}
			int size = Math.Max( width, height );
			if ( size > limit || size > short.MaxValue || levels > 1 + System.Numerics.BitOperations.Log2( (uint)size ) ) return null;
			int length = 0;
			for ( int i = 0; i < levels; i++ )
				length = checked(length + Size( Math.Max( 1, width >> i ), Math.Max( 1, height >> i ), block ));
			if ( offset + length != stream.Length ) return null;
			var pixels = GC.AllocateUninitializedArray<byte>( length );
			stream.Position = offset;
			for ( int i = 0, end = length; i < levels; i++ )
			{
				int mipSize = Size( Math.Max( 1, width >> i ), Math.Max( 1, height >> i ), block );
				end -= mipSize;
				stream.ReadExactly( pixels.AsSpan( end, mipSize ) );
			}
			resolution = size;
			return MountTextureUpload.Create( width, height, format, levels, pixels );
		}
		finally { stream.Position = 0; }
	}

	static int Size( int w, int h, int block ) => ((w + 3) / 4) * ((h + 3) / 4) * block;
	static int Read( ReadOnlySpan<byte> bytes, int offset ) => BinaryPrimitives.ReadInt32LittleEndian( bytes[offset..] );
}
