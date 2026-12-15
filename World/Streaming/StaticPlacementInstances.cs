using System.Collections.Generic;
using System.Linq;
using Sandbox;

namespace GtaV;

internal sealed class StaticPlacementInstances
{
	readonly record struct Key( SceneWorld World, Model Model, int X, int Y, int Z );

	sealed class Group
	{
		internal readonly HashSet<ModelRenderer> Members = new();
		internal SceneModelInstances Instances;
	}

	readonly Dictionary<Key, Group> groups = new();
	readonly Dictionary<ModelRenderer, Key> membership = new();
	readonly HashSet<Key> dirty = new();
	bool reported;

	internal void Add( ModelRenderer renderer )
	{
		if ( membership.ContainsKey( renderer ) ) return;
		var position = renderer.WorldPosition / (128 * PacketReader.UnitsPerMetre);
		var key = new Key( renderer.Scene.SceneWorld, renderer.Model,
			(int)System.MathF.Floor( position.x ), (int)System.MathF.Floor( position.y ), (int)System.MathF.Floor( position.z ) );
		if ( !groups.TryGetValue( key, out var group ) ) groups.Add( key, group = new() );
		group.Members.Add( renderer );
		membership.Add( renderer, key );
		dirty.Add( key );
	}

	internal bool Remove( ModelRenderer renderer )
	{
		if ( !membership.Remove( renderer, out var key ) ) return false;
		groups[key].Members.Remove( renderer );
		dirty.Add( key );
		return true;
	}

	internal void Flush()
	{
		foreach ( var key in dirty )
		{
			var group = groups[key];
			if ( group.Members.Count < 2 )
			{
				group.Instances?.Delete();
				group.Instances = null;
				foreach ( var renderer in group.Members ) renderer.Enabled = true;
				if ( group.Members.Count == 0 ) groups.Remove( key );
				continue;
			}
			group.Instances ??= new SceneModelInstances( key.World, key.Model );
			group.Instances.SetInstances( group.Members.Select( x => x.WorldTransform ).ToArray() );
			foreach ( var renderer in group.Members ) renderer.Enabled = false;
			if ( !reported )
			{
				WorldSession.StreamingLog.Info( $"GTA static instancing active: first batch contains {group.Members.Count} placements." );
				reported = true;
			}
		}
		dirty.Clear();
	}

	internal void Dispose()
	{
		foreach ( var group in groups.Values ) group.Instances?.Delete();
		groups.Clear();
		membership.Clear();
		dirty.Clear();
	}
}
