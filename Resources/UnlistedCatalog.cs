using System;
using System.Collections.Generic;
using Sandbox.Mounting;

namespace GtaV;

[Sandbox.SkipHotload]
internal sealed class UnlistedCatalog
{
	internal readonly record struct Folder( string Name, string Extension, ResourceType Type, Kind Kind );

	private static readonly Folder[] Folders =
	[
		new( "textures", ".vtex", ResourceType.Texture, Kind.Texture ),
		new( "models", ".vmdl", ResourceType.Model, Kind.Model ),
		new( "collision", ".vmdl", ResourceType.Model, Kind.Collision ),
		new( "archetypes", ".prefab", ResourceType.PrefabFile, Kind.Prefab ),
		new( "maps", ".scene", ResourceType.Scene, Kind.Scene )
	];

	private readonly Dictionary<Kind, Dictionary<string, Entry>> _entries = new()
	{
		[Kind.Texture] = new( StringComparer.OrdinalIgnoreCase ),
		[Kind.Model] = new( StringComparer.OrdinalIgnoreCase ),
		[Kind.Collision] = new( StringComparer.OrdinalIgnoreCase ),
		[Kind.Prefab] = new( StringComparer.OrdinalIgnoreCase ),
		[Kind.Scene] = new( StringComparer.OrdinalIgnoreCase )
	};

	internal void Add( Entry entry )
	{
		var kind = entry.Kind is Kind.DictionaryModel or Kind.Fragment or Kind.FragmentGroup or Kind.VehicleBody ? Kind.Model : entry.Kind;
		_entries[kind][entry.Name] = entry;
	}

	internal bool TryFind( ReadOnlySpan<char> path, out Entry entry, out Folder folder )
	{
		entry = default;
		folder = default;
		var slash = path.IndexOf( '/' );
		if ( slash <= 0 ) return false;

		var prefix = path[..slash];
		var file = path[(slash + 1)..];
		foreach ( var candidate in Folders )
		{
			if ( !prefix.Equals( candidate.Name, StringComparison.OrdinalIgnoreCase ) ||
				!file.EndsWith( candidate.Extension, StringComparison.OrdinalIgnoreCase ) ) continue;

			folder = candidate;
			var names = _entries[candidate.Kind].GetAlternateLookup<ReadOnlySpan<char>>();
			return names.TryGetValue( file[..^candidate.Extension.Length], out entry );
		}

		return false;
	}
#if GTAV_STOCK_ENGINE
	internal void Register( MountContext context )
	{
		foreach ( var folder in Folders )
		{
			foreach ( var entry in _entries[folder.Kind].Values )
			{
				ResourceLoader loader = entry.Kind switch
				{
					Kind.Scene => new MapLoader( entry ),
					Kind.Prefab => new ArchetypeLoader( entry ),
					_ => new AssetLoader( entry )
				};
				context.Add( folder.Type, $"{folder.Name}/{entry.Name}", loader );
			}
		}
	}
#endif
}
