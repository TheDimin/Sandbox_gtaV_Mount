#if !GTAV_STOCK_ENGINE
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Sandbox.Engine.Resources;
using Sandbox.Navigation;
using Sandbox.Volumes;
using Sandbox;

namespace GtaV;

internal sealed class NavigationStreamSystem( MountArchive archive, Scene scene ) : ISubStreamSystem
{
	internal const float TileSize = 150;
	internal const float LoadRadius = 100;
	internal const float UnloadMargin = 10;
	const float WorldMin = -6000;
	const int GridSize = 100;
	static readonly float TileRadius = TileSize * MathF.Sqrt( 0.5f );

	readonly record struct Region( int X, int Y )
	{
		internal int Id => X + Y * GridSize;
		internal float DistanceSquared( Vector3 point )
		{
			float dx = point.x - (WorldMin + (X + 0.5f) * TileSize);
			float dy = point.y - (WorldMin + (Y + 0.5f) * TileSize);
			return dx * dx + dy * dy;
		}
	}

	readonly HashSet<Region> resident = new();
	readonly List<Region> retired = new();
	readonly HashSet<Region> unavailable = new();
	readonly Dictionary<Region, float> wanted = new();
	readonly NavMesh.ImportedTiles tiles = scene.NavMesh.BeginImportedTiles( TileSize * PacketReader.UnitsPerMetre, NavigationTileImport.CreateAreas() );
	readonly PedestrianCrossings crossings = new( archive );
	readonly CancellationTokenSource readLifetime = new();
	readonly Dictionary<Region, GameObject> crossingObjects = new();
	readonly List<(NavMeshArea Area, Prop Prop, ModelCollider Collider)> blockers = new();
	Task<(NavMesh.ImportedTile Tile, PedestrianCrossings.Crossing[] Crossings)> reading;
	Region requested;
	bool disposed;

	internal int ResidentCount => resident.Count;
	internal int RequestCount => wanted.Count;
	internal bool ReadPending => reading is not null;

	public bool WorkReady => reading?.IsCompleted == true || (reading is null && wanted.Count != 0);

	internal NavMeshArea TrackBlocker( GameObject obj, BBox bounds, Prop prop, ModelCollider collider )
	{
		var area = obj.Components.Create<NavMeshArea>( false );
		area.Flags |= ComponentFlags.NotSaved | ComponentFlags.NotNetworked | ComponentFlags.NotCloned;
		area.IsBlocker = true;
		area.Margin = scene.NavMesh.AgentRadius;
		area.SceneVolume = new SceneVolume
		{
			Type = SceneVolume.VolumeTypes.Box,
			Box = new BBox( bounds.Mins - Vector3.Up * 8, bounds.Maxs )
		};
		blockers.Add( (area, prop, collider) );
		return area;
	}

	internal void UpdateBlockers()
	{
		blockers.RemoveAll( static blocker => !blocker.Area.IsValid() );
		foreach ( var (area, prop, collider) in blockers )
		{
			bool enabled = false;
			if ( area.GameObject.Active && (prop.IsValid() ? prop.Active && prop.PhysicsEnabled : collider.IsValid() && collider.Active) )
			{
				var body = area.GetComponent<Rigidbody>();
				enabled = (!body.IsValid() || !body.MotionEnabled || body.Sleeping) && HasResidentTile( area );
			}
			if ( area.Enabled != enabled ) area.Enabled = enabled;
		}
	}

	bool HasResidentTile( NavMeshArea area )
	{
		if ( resident.Count == 0 || !Nav.Build.VolumeMarker.WorldBounds( area.CreateVolume(), out var min, out var max ) ) return false;
		const float units = PacketReader.UnitsPerMetre;
		int minX = GridCoordinate( min.X / units ), maxX = GridCoordinate( max.X / units );
		int minY = GridCoordinate( min.Y / units ), maxY = GridCoordinate( max.Y / units );
		for ( int y = minY; y <= maxY; ++y )
			for ( int x = minX; x <= maxX; ++x )
				if ( resident.Contains( new Region( x, y ) ) ) return true;
		return false;
	}

	public void Update( WorldCatalog catalog, IReadOnlyList<Vector3> positions )
	{
		if ( disposed ) return;
		float loadDistance = LoadRadius + TileRadius;
		float unloadDistance = loadDistance + UnloadMargin;
		wanted.Clear();
		foreach ( var position in positions )
		{
			if ( !float.IsFinite( position.x ) || !float.IsFinite( position.y ) ) continue;
			int minX = GridCoordinate( position.x - loadDistance ), maxX = GridCoordinate( position.x + loadDistance );
			int minY = GridCoordinate( position.y - loadDistance ), maxY = GridCoordinate( position.y + loadDistance );
			for ( int y = minY; y <= maxY; ++y )
			for ( int x = minX; x <= maxX; ++x )
			{
				var region = new Region( x, y );
				if ( resident.Contains( region ) || unavailable.Contains( region ) ) continue;
				float distance = region.DistanceSquared( position );
				if ( distance < loadDistance * loadDistance && (!wanted.TryGetValue( region, out var prior ) || distance < prior) )
					wanted[region] = distance;
			}
		}

		foreach ( var region in resident )
		{
			if ( InRange( region, positions, unloadDistance ) ) continue;
			retired.Add( region );
		}
		foreach ( var region in retired )
		{
			resident.Remove( region );
			if ( crossingObjects.Remove( region, out var group ) ) group.Destroy();
			var (x, y) = NavigationTileImport.Coordinates( region.Id );
			tiles.Unload( x, y );
		}
		retired.Clear();

		if ( reading?.IsCompleted == true )
		{
			if ( reading.IsCompletedSuccessfully )
			{
				var (tile, pairs) = reading.Result;
				if ( tile is null ) unavailable.Add( requested );
				else if ( InRange( requested, positions, unloadDistance ) )
				{
					tiles.Load( tile );
					AddCrossings( requested, pairs );
					resident.Add( requested );
				}
			}
			else
			{
				unavailable.Add( requested );
				WorldSession.StreamingLog.Warning( $"GTA navigation region {requested.Id}: {reading.Exception?.GetBaseException().Message}" );
			}
			wanted.Remove( requested );
			reading = null;
		}

		if ( reading is not null || wanted.Count == 0 ) return;
		float nearest = float.PositiveInfinity;
		foreach ( var (region, distance) in wanted )
		{
			if ( distance >= nearest ) continue;
			nearest = distance;
			requested = region;
		}
		Region load = requested;
		var settings = tiles.Settings;
		var firstArea = tiles.AreaId( 0 );
		var climb = NavMeshLinkType.Climb;
		var drop = NavMeshLinkType.Drop;
		var ladder = NavMeshLinkType.Ladder;
		var source = archive;
		var crossingSource = crossings;
		var cancellation = readLifetime.Token;
		reading = Task.Run( () =>
		{
			var tile = NavigationTileImport.Create( source.ReadNavigation( load.X, load.Y ), settings, firstArea, climb, drop, ladder );
			cancellation.ThrowIfCancellationRequested();
			return (tile, tile is null ? [] : crossingSource.ReadTile( WorldMin + load.X * TileSize, WorldMin + load.Y * TileSize, TileSize ));
		}, cancellation );
	}

	void AddCrossings( Region region, PedestrianCrossings.Crossing[] pairs )
	{
		if ( pairs.Length == 0 ) return;
		const GameObjectFlags transient = GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		var group = new GameObject( scene, true, $"GTA Crosswalks {region.Id}" ) { Flags = transient };
		crossingObjects.Add( region, group );
		foreach ( var pair in pairs )
		{
			var obj = new GameObject( group, true, $"Crosswalk {pair.From:x8}-{pair.To:x8}" )
			{
				Flags = transient,
				WorldPosition = (Vector3)(pair.Start * PacketReader.UnitsPerMetre)
			};
			obj.Tags.Add( "gta-crosswalk" );
			var link = obj.Components.Create<NavMeshLink>( false );
			link.WorldEndPosition = (Vector3)(pair.End * PacketReader.UnitsPerMetre);
			link.IsBiDirectional = pair.Bidirectional;
			link.ConnectionRadius = 2 * PacketReader.UnitsPerMetre;
			link.ForbiddenAttachmentAreas = NavigationTileImport.CrossingAttachmentFilter( tiles.AreaId( 0 ) );
			link.Enabled = true;
		}
	}

	static int GridCoordinate( float metres ) => (int)Math.Clamp( MathF.Floor( (metres - WorldMin) / TileSize ), 0, GridSize - 1 );

	static bool InRange( Region region, IReadOnlyList<Vector3> positions, float radius )
	{
		foreach ( var position in positions )
			if ( region.DistanceSquared( position ) < radius * radius ) return true;
		return false;
	}

	public void Dispose()
	{
		if ( disposed ) return;
		disposed = true;
		readLifetime.Cancel();
		readLifetime.Dispose();
		foreach ( var (area, _, _) in blockers )
			if ( area.IsValid() ) area.Enabled = false;
		blockers.Clear();
		resident.Clear();
		wanted.Clear();
		unavailable.Clear();
		foreach ( var group in crossingObjects.Values ) group.Destroy();
		crossingObjects.Clear();
		tiles.Dispose();
		if ( reading is { } pending )
			_ = pending.ContinueWith( static task => { _ = task.Exception; }, CancellationToken.None,
				TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default );
		reading = null;
	}
}

#endif
