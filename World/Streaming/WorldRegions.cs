using System;
using System.Collections.Generic;
using GtaV.ManagedReader;
using Sandbox;

namespace GtaV;

internal sealed class WorldRegions( GameObject world )
{
	const int CellSize = 512;

	readonly record struct Region( string Name, int X = 0, int Y = 0 )
	{
		public override string ToString() => Name ?? FormattableString.Invariant( $"Region ({X}, {Y})" );
	}

	readonly Dictionary<Region, GameObject> regions = new();
	readonly Dictionary<Region, GameObject> networkRegions = new();
	readonly Dictionary<(Region Region, string Category), GameObject> groups = new();
	readonly Dictionary<(int X, int Y), WorldZone[]> zoneCells = new();
	float nextPrune;
	GameObject networkRoot, movedProps, streamRoot;

	internal WorldZone[] Zones { private get; set; } = [];

	Region Locate( Vector3 worldPosition )
	{
		var position = worldPosition / PacketReader.UnitsPerMetre;
		int x = (int)MathF.Floor( position.x / CellSize );
		int y = (int)MathF.Floor( position.y / CellSize );
		if ( !zoneCells.TryGetValue( (x, y), out var zones ) )
		{
			float minX = x * (float)CellSize, minY = y * (float)CellSize;
			zones = Array.FindAll( Zones, zone => zone.Min.X < minX + CellSize && zone.Max.X > minX
				&& zone.Min.Y < minY + CellSize && zone.Max.Y > minY );
			zoneCells.Add( (x, y), zones );
		}
		var point = new System.Numerics.Vector3( position.x, position.y, position.z );
		foreach ( var zone in zones )
			if ( zone.Contains( point ) ) return new( zone.Name );
		return new( null, x, y );
	}

	GameObject GetStreamRoot()
	{
		if ( streamRoot.IsValid() ) return streamRoot;
		if ( !world.IsStatic ) return world;

		return streamRoot = CreateGroup( world.Scene, $"{world.Name} streamed objects" );
	}

	internal GameObject GetGroup( Vector3 worldPosition, string category )
	{
		var region = Locate( worldPosition );
		var key = (region, category);
		if ( groups.TryGetValue( key, out var group ) && group.IsValid() ) return group;
		if ( !regions.TryGetValue( region, out var parent ) || !parent.IsValid() )
			regions[region] = parent = CreateGroup( GetStreamRoot(), region.ToString() );
		return groups[key] = CreateGroup( parent, category );
	}

	internal GameObject GetMovedProps()
	{
		if ( !movedProps.IsValid() ) movedProps = CreateGroup( GetStreamRoot(), "Moved props" );
		return movedProps;
	}

	internal GameObject GetNetworkRegion( Vector3 position )
	{
		if ( !networkRoot.IsValid() )
			networkRoot = SpawnNetworkGroup( GetStreamRoot(), "Networked objects" );
		if ( !networkRoot.IsValid() ) return null;

		var region = Locate( position );
		if ( networkRegions.TryGetValue( region, out var group ) && group.IsValid() ) return group;
		group = SpawnNetworkGroup( networkRoot, region.ToString() );
		if ( group.IsValid() ) networkRegions[region] = group;
		return group;
	}

	static GameObject SpawnNetworkGroup( GameObject parent, string name )
	{
#if GTAV_STOCK_ENGINE
		var group = new GameObject( parent, true, name ) { Flags = GameObjectFlags.NotSaved };
#else
		var group = new GameObject( parent, true, name ) { Flags = GameObjectFlags.NotSaved | GameObjectFlags.GroupRoots };
#endif
		if ( group.NetworkSpawn( new NetworkSpawnOptions { StartEnabled = true, AlwaysTransmit = true } ) ) return group;
		group.Destroy();
		return null;
	}

	static GameObject CreateGroup( GameObject parent, string name ) => new( parent, true, name )
	{
#if GTAV_STOCK_ENGINE
		Flags = GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked
#else
		Flags = GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked | GameObjectFlags.GroupRoots
#endif
	};

	internal void Prune()
	{
		if ( RealTime.Now < nextPrune ) return;
		nextPrune = RealTime.Now + 1;
		PruneEmpty( groups );
		PruneEmpty( regions );
		PruneEmpty( networkRegions );
		if ( movedProps.IsValid() && movedProps.Children.Count == 0 )
		{
			movedProps.Destroy();
			movedProps = null;
		}
		if ( networkRoot.IsValid() && networkRoot.Children.Count == 0 )
		{
			networkRoot.Destroy();
			networkRoot = null;
		}
	}

	static void PruneEmpty<TKey>( Dictionary<TKey, GameObject> objects )
	{
		foreach ( var (key, obj) in objects )
		{
			if ( obj.IsValid() && obj.Children.Count > 0 ) continue;
			if ( obj.IsValid() ) obj.Destroy();
			objects.Remove( key );
		}
	}

	internal void Dispose()
	{
		foreach ( var region in regions.Values )
			if ( region.IsValid() ) region.Destroy();
		if ( movedProps.IsValid() ) movedProps.Destroy();
		if ( networkRoot.IsValid() ) networkRoot.Destroy();
		if ( streamRoot.IsValid() ) streamRoot.Destroy();
		regions.Clear();
		networkRegions.Clear();
		groups.Clear();
		zoneCells.Clear();
	}
}
