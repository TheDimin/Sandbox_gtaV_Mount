using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace GtaV.ManagedReader;

internal sealed class AudioCurveRelations
{
	internal abstract record Shape;
	internal sealed record Constant( float Value ) : Shape;
	internal readonly record struct Point( float X, float Y );
	internal sealed record Linear( bool Decibels, Point Left, Point Right ) : Shape;
	internal sealed record PiecewiseLinear( IReadOnlyList<Point> Points ) : Shape;
	internal sealed record EqualPower( int Flip ) : Shape;
	internal sealed record ValueTable( bool DistanceAttenuation, IReadOnlyList<float> Values ) : Shape;
	internal sealed record Exponential( int Flip, float Exponent ) : Shape;
	internal sealed record HorizontalScale( float Value ) : Shape;
	internal sealed record Sine( float StartPhase, float EndPhase, float Frequency, float Scale, float Offset ) : Shape;
	internal sealed record DefaultDistanceAttenuation : Shape;
	internal sealed record Curve( byte Kind, uint Flags, uint NameOffset, float Minimum, float Maximum, Shape Value );

	readonly Dictionary<uint, Curve> curves = new();
	internal IReadOnlyDictionary<uint, Curve> Curves { get; }

	internal AudioCurveRelations( ArchiveIndex index, ArchiveContent content )
	{
		var files = index.Files.ToArray().Where( file => index.Ranks[file.Rank].Active && file.Extension == ".rel"
			&& file.Stem.EndsWith( ".dat16", StringComparison.Ordinal ) );
		foreach ( var file in files.OrderBy( file => index.Ranks[file.Rank] ).ThenBy( file => file.ScanOrder ) )
		{
			var directory = AudioRelDirectory.Read( content.Extract( file ) );
			if ( directory.Family != 16 ) continue;
			foreach ( var row in directory.Records )
				curves[row.Hash] = Read( directory.ReadRecord( row ) );
		}
		Curves = new System.Collections.ObjectModel.ReadOnlyDictionary<uint, Curve>( curves );
	}

	internal static Curve Read( ReadOnlySpan<byte> data )
	{
		using var stream = new MemoryStream( data.ToArray(), writable: false );
		using var reader = new BinaryReader( stream );
		uint header = reader.ReadUInt32();
		byte kind = (byte)header;
		uint flags = reader.ReadUInt32();
		float minimum = reader.ReadSingle();
		float maximum = reader.ReadSingle();
		Shape shape = kind switch
		{
			1 => new Constant( reader.ReadSingle() ),
			2 or 3 => new Linear( kind == 3, ReadPoint( reader ), ReadPoint( reader ) ),
			4 => new PiecewiseLinear( ReadItems( reader, 8, ReadPoint ) ),
			5 => new EqualPower( reader.ReadInt32() ),
			6 or 15 => new ValueTable( kind == 15, ReadItems( reader, 4, static input => input.ReadSingle() ) ),
			7 => new Exponential( reader.ReadInt32(), reader.ReadSingle() ),
			8 or 9 or 12 => new HorizontalScale( reader.ReadSingle() ),
			10 => new Sine( reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle() ),
			13 => new DefaultDistanceAttenuation(),
			_ => throw new NotSupportedException( $"Unsupported DAT16 curve type {kind}." )
		};
		if ( stream.Position != stream.Length )
			throw new InvalidDataException( $"Unexpected data after DAT16 curve type {kind}." );
		return new( kind, flags, header >> 8, minimum, maximum, shape );
	}

	static Point ReadPoint( BinaryReader reader ) => new( reader.ReadSingle(), reader.ReadSingle() );

	static IReadOnlyList<T> ReadItems<T>( BinaryReader reader, int size, Func<BinaryReader, T> read )
	{
		int count = reader.ReadInt32();
		var stream = reader.BaseStream;
		if ( count < 0 || count > (stream.Length - stream.Position) / size )
			throw new InvalidDataException( "The DAT16 curve list extends past its record." );
		var items = new T[count];
		for ( int i = 0; i < items.Length; i++ ) items[i] = read( reader );
		return Array.AsReadOnly( items );
	}
}
