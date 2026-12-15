using System.Collections.Generic;
using System.IO;
using System.Text;
using static GtaV.ManagedReader.MetaResource;

namespace GtaV.ManagedReader;

internal static class AnimationDictionary
{
	internal readonly record struct Clip( uint Hash, string Name, uint Type, ulong Address );
	internal readonly record struct Segment( ulong Animation, float StartTime, float EndTime, float Rate );
	internal readonly record struct Tag( uint Name, float StartPhase, float EndPhase, HashAttribute[] Attributes );
	internal readonly record struct HashAttribute( uint Name, uint Value );
	internal readonly record struct AudioCue( float Phase, uint Sound );

	internal static AudioCue[] ReadAudioCues( RscResource resource, Clip clip )
	{
		const uint audioTag = 0xB80C6AE8;
		const uint cueAttribute = 0x1B60404D;
		var cues = new List<AudioCue>();
		foreach ( var tag in ReadTags( resource, clip ) )
		{
			if ( tag.Name != audioTag || !float.IsFinite( tag.StartPhase ) || tag.StartPhase is < 0f or > 1f )
				continue;
			foreach ( var attribute in tag.Attributes )
			{
				if ( attribute.Name != cueAttribute || attribute.Value == 0 ) continue;
				cues.Add( new( tag.StartPhase, attribute.Value ) );
			}
		}
		cues.Sort( ( left, right ) => left.Phase.CompareTo( right.Phase ) );
		return cues.ToArray();
	}

	internal static Tag[] ReadTags( RscResource resource, Clip clip )
	{
		var header = resource.At( clip.Address, 0x50 );
		ulong listAddress = Pointer( header, 0x38 );
		if ( listAddress == 0 ) return [];

		var list = resource.At( listAddress, 0x20 );
		var pointers = resource.Array( Pointer( list, 0 ), Short( list, 8 ), sizeof(ulong) );
		var tags = new List<Tag>( pointers.Length / sizeof(ulong) );
		for ( int offset = 0; offset < pointers.Length; offset += sizeof(ulong) )
		{
			ulong address = Pointer( pointers, offset );
			if ( address == 0 ) continue;
			var tag = resource.At( address, 0x50 );
			var attributes = resource.Array( Pointer( tag, 0x20 ), Short( tag, 0x28 ), sizeof(ulong) );
			var hashes = new List<HashAttribute>();
			for ( int i = 0; i < attributes.Length; i += sizeof(ulong) )
			{
				ulong attributeAddress = Pointer( attributes, i );
				if ( attributeAddress == 0 ) continue;
				var attribute = resource.At( attributeAddress, 0x20 );
				if ( Word( attribute, 8 ) != 12 ) continue;
				hashes.Add( new( Word( attribute, 0x18 ), Word( resource.At( attributeAddress, 0x24 ), 0x20 ) ) );
			}
			tags.Add( new( Word( tag, 0x18 ), Float( tag, 0x40 ), Float( tag, 0x44 ), hashes.ToArray() ) );
		}
		return tags.ToArray();
	}

	internal static Segment[] ReadSegments( RscResource resource, Clip clip )
	{
		var header = resource.At( clip.Address, 0x70 );
		if ( clip.Type == 1 )
			return [new( Pointer( header, 0x50 ), Float( header, 0x58 ), Float( header, 0x5C ), Float( header, 0x60 ) )];
		if ( clip.Type != 2 )
			throw new InvalidDataException( $"Unknown animation clip type {clip.Type}." );

		var segments = new Segment[Short( header, 0x58 )];
		if ( segments.Length == 0 ) return segments;
		var table = resource.At( Pointer( header, 0x50 ), segments.Length * 24 );
		for ( int i = 0; i < segments.Length; i++ )
		{
			var row = table.Slice( i * 24, 24 );
			segments[i] = new( Pointer( row, 16 ), Float( row, 0 ), Float( row, 4 ), Float( row, 8 ) );
		}
		return segments;
	}

	internal static Clip[] ReadClips( RscResource resource )
	{
		var root = resource.At( RscResource.SystemBase, 0x40 );
		int capacity = Short( root, 0x30 );
		int count = Short( root, 0x32 );
		var buckets = resource.Array( Pointer( root, 0x28 ), capacity, sizeof(ulong) );
		var clips = new List<Clip>( count );
		var visited = new HashSet<ulong>();
		for ( int offset = 0; offset < buckets.Length; offset += sizeof(ulong) )
		{
			ulong entryAddress = Pointer( buckets, offset );
			while ( entryAddress != 0 )
			{
				if ( visited.Count == count || !visited.Add( entryAddress ) )
					throw new InvalidDataException( "Invalid animation dictionary clip chain." );

				var entry = resource.At( entryAddress, 0x20 );
				ulong address = Pointer( entry, 0x08 );
				var clip = resource.At( address, 0x50 );
				int nameLength = Short( clip, 0x20 );
				string name = nameLength == 0
					? string.Empty
					: Encoding.UTF8.GetString( resource.At( Pointer( clip, 0x18 ), nameLength ) );
				clips.Add( new Clip( Word( entry, 0 ), name, Word( clip, 0x10 ), address ) );
				entryAddress = Pointer( entry, 0x10 );
			}
		}

		if ( clips.Count != count )
			throw new InvalidDataException( "Animation dictionary clip count mismatch." );
		return clips.ToArray();
	}
}
