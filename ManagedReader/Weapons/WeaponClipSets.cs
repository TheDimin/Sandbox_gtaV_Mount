using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace GtaV.ManagedReader;

internal sealed class WeaponClipSets
{
	readonly Dictionary<uint, Set> sets = new();

	readonly record struct Set( uint Dictionary, uint Fallback, HashSet<uint> Clips );

	internal static uint Id( string name )
	{
		if ( string.IsNullOrWhiteSpace( name ) || name == "0" ) return 0;
		return name.StartsWith( "hash_", StringComparison.OrdinalIgnoreCase )
			&& uint.TryParse( name.AsSpan( 5 ), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hash )
			? hash : ArchiveIndex.HashName( name );
	}

	internal IEnumerable<uint> Dictionaries( uint setId, uint clipId )
	{
		var visited = new HashSet<uint>();
		while ( setId != 0 && visited.Add( setId ) && sets.TryGetValue( setId, out var set ) )
		{
			if ( set.Dictionary != 0 && (set.Clips.Count == 0 || set.Clips.Contains( clipId )) )
				yield return set.Dictionary;
			setId = set.Fallback;
		}
	}

	internal static WeaponClipSets Read( ArchiveIndex index, ArchiveContent content )
	{
		var result = new WeaponClipSets();
		foreach ( var file in index.Files.ToArray()
			.Where( file => file.Extension is ".ymt" or ".meta" or ".xml" && index.Ranks[file.Rank].Active &&
				file.Stem.StartsWith( "clip_sets", StringComparison.Ordinal ) )
			.OrderBy( file => index.Ranks[file.Rank] ).ThenBy( file => file.ScanOrder ) )
		{
			try
			{
				var bytes = content.Extract( file );
				if ( PsoResource.HasHeader( bytes ) )
					result.ReadPso( new PsoResource( bytes ) );
				else
				{
					using var input = new MemoryStream( bytes, writable: false );
					result.ReadXml( XDocument.Load( input ).Root );
				}
			}
			catch ( Exception error ) when ( error is IOException or InvalidDataException or System.Xml.XmlException or OverflowException )
			{
				WorldSession.StreamingLog.Warning( $"Could not read GTA clip sets {file.Directory}/{file.Stem}{file.Extension}: {error.Message}" );
			}
		}
		return result;
	}

	void ReadPso( PsoResource pso )
	{
		foreach ( var (id, row) in ReadMap( pso, pso.Root, "clipSets" ) )
		{
			if ( id == 0 ) continue;
			uint dictionary = ReadHash( pso, row, "clipDictionaryName" );
			uint fallback = ReadHash( pso, row, "fallbackId" );
			var clips = ReadMap( pso, row, "clipItems" )
				.Select( item => item.Key ).Where( key => key != 0 ).ToHashSet();
			sets[id] = new( dictionary, fallback, clips );
		}

		static (uint Key, PsoResource.Item Value)[] ReadMap( PsoResource data, PsoResource.Item item, string name )
		{
			var entries = data.NamedPointerMap( item, PsoResource.Hash( name ) );
			return entries.Length > 0 ? entries : data.NamedPointerMap( item, PsoResource.Hash( "m_" + name ) );
		}

		static uint ReadHash( PsoResource data, PsoResource.Item item, string name )
		{
			uint hash = data.GetHash( item, PsoResource.Hash( name ) );
			return hash != 0 ? hash : data.GetHash( item, PsoResource.Hash( "m_" + name ) );
		}
	}

	void ReadXml( XElement root )
	{
		foreach ( var row in Field( root, "clipSets" )?.Elements( "Item" ) ?? [] )
		{
			uint id = Id( (string)row.Attribute( "key" ) );
			if ( id == 0 ) continue;
			uint dictionary = Id( (string)Field( row, "clipDictionaryName" ) );
			uint fallback = Id( (string)Field( row, "fallbackId" ) );
			var clips = (Field( row, "clipItems" )?.Elements( "Item" ) ?? [])
				.Select( clip => Id( (string)clip.Attribute( "key" ) ) ).Where( key => key != 0 ).ToHashSet();
			sets[id] = new( dictionary, fallback, clips );
		}

		static XElement Field( XElement row, string name ) => row?.Elements().FirstOrDefault( field =>
			string.Equals( field.Name.LocalName, name, StringComparison.OrdinalIgnoreCase ) ||
			string.Equals( field.Name.LocalName, "m_" + name, StringComparison.OrdinalIgnoreCase ) );
	}
}
