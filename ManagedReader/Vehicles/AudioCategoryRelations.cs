using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace GtaV.ManagedReader;

internal sealed class AudioCategoryRelations
{
	internal readonly record struct Filter( short Cutoff, uint DistanceCurve );
	internal readonly record struct EnvironmentMix( short Occlusion, short Filter, short SourceReverb, short DistanceReverb,
		short InteriorReverb, short Loudness, short UnderwaterWet, short StonedWet );
	internal sealed record Category( uint Flags, uint NameOffset, short ParentOverrides, short Volume, short Pitch,
		Filter LowPass, Filter HighPass, short DistanceRolloff, short PlateauRolloff, EnvironmentMix Environment, byte Timer,
		IReadOnlyList<uint> Children );

	readonly Dictionary<uint, Category> categories = new();
	internal IReadOnlyDictionary<uint, Category> Categories { get; }

	internal AudioCategoryRelations( ArchiveIndex index, ArchiveContent content )
	{
		var files = index.Files.ToArray().Where( file => index.Ranks[file.Rank].Active && file.Extension == ".rel"
			&& file.Stem.EndsWith( ".dat22", StringComparison.Ordinal ) );
		foreach ( var file in files.OrderBy( file => index.Ranks[file.Rank] ).ThenBy( file => file.ScanOrder ) )
		{
			var directory = AudioRelDirectory.Read( content.Extract( file ) );
			if ( directory.Family != 22 ) continue;
			foreach ( var row in directory.Records )
				categories[row.Hash] = Read( directory.ReadRecord( row ) );
		}
		Categories = new System.Collections.ObjectModel.ReadOnlyDictionary<uint, Category>( categories );
	}

	internal static Category Read( ReadOnlySpan<byte> data )
	{
		using var stream = new MemoryStream( data.ToArray(), writable: false );
		using var reader = new BinaryReader( stream );
		uint header = reader.ReadUInt32();
		if ( (byte)header != 0 ) throw new NotSupportedException( $"Unsupported DAT22 category type {(byte)header}." );

		uint flags = reader.ReadUInt32();
		short parentOverrides = reader.ReadInt16();
		short volume = reader.ReadInt16();
		short pitch = reader.ReadInt16();
		var lowPass = new Filter( reader.ReadInt16(), reader.ReadUInt32() );
		var highPass = new Filter( reader.ReadInt16(), reader.ReadUInt32() );
		short distanceRolloff = reader.ReadInt16();
		short plateauRolloff = reader.ReadInt16();
		var environment = new EnvironmentMix( reader.ReadInt16(), reader.ReadInt16(), reader.ReadInt16(), reader.ReadInt16(),
			reader.ReadInt16(), reader.ReadInt16(), reader.ReadInt16(), reader.ReadInt16() );
		byte timer = reader.ReadByte();
		int count = reader.ReadByte();
		if ( stream.Length - stream.Position != count * sizeof(uint) )
			throw new InvalidDataException( "Unexpected length for DAT22 child category list." );

		var children = new uint[count];
		for ( int i = 0; i < children.Length; i++ ) children[i] = reader.ReadUInt32();
		return new( flags, header >> 8, parentOverrides, volume, pitch, lowPass, highPass, distanceRolloff, plateauRolloff,
			environment, timer, Array.AsReadOnly( children ) );
	}
}
