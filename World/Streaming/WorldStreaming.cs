using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Sandbox;
using Sandbox.Mounting;
using Sandbox.Diagnostics;

namespace GtaV;

internal sealed class WorldLoader : SceneLoader<GtaMount>
{
	static readonly Vector3 StartPosition = new Vector3( 202.8f, -1327.65f, 32 ) * PacketReader.UnitsPerMetre;

	protected override void BuildScene()
	{
		new GameObject( true, "GTA World" ).AddComponent<GtaWorld>();
		var spawn = new GameObject( true, "Player Spawn" ) { WorldPosition = StartPosition };
		spawn.AddComponent<SpawnPoint>();
#if GTAV_STOCK_ENGINE
		var daylight = new GameObject( true, "Daylight" ) { WorldRotation = Rotation.From( 50, 35, 0 ) };
		daylight.AddComponent<AmbientLight>().Color = new Color( 0.32f, 0.36f, 0.42f );
		var sun = daylight.AddComponent<DirectionalLight>();
		sun.LightColor = new Color( 1f, 0.95f, 0.88f );
		sun.Intensity = 2f;
#endif
	}
}

internal sealed record WorldArea( uint File, uint Name, uint Parent, uint Flags, uint Content, BBox Streaming, BBox Entities, string Collision )
{
	internal bool HasVehicleGenerators { get; init; }
	internal int[] ExternalParentIndices { get; init; }
	internal BBox GrassBounds { get; init; }
	internal uint GrassDistance { get; init; }

	public override int GetHashCode() => (int)File;
}

internal sealed class AreaIndex( Func<WorldArea, BBox> queryBounds = null )
{
	const int CellSize = 256;
	readonly Dictionary<(int, int), List<WorldArea>> cells = new();
	readonly List<WorldArea> large = new();

	static int Cell( float value ) => (int)MathF.Floor( value / CellSize );

	public void Add( WorldArea area )
	{
		var box = queryBounds?.Invoke( area ) ?? area.Entities;
		int x0 = Cell( box.Mins.x ), x1 = Cell( box.Maxs.x ), y0 = Cell( box.Mins.y ), y1 = Cell( box.Maxs.y );
		if ( ((long)x1 - x0 + 1) * ((long)y1 - y0 + 1) > 256 )
		{
			large.Add( area );
			return;
		}
		for ( int x = x0; x <= x1; x++ )
			for ( int y = y0; y <= y1; y++ )
			{
				if ( !cells.TryGetValue( (x, y), out var list ) ) cells[(x, y)] = list = new();
				list.Add( area );
			}
	}

	public bool NearSurface( Vector3 p, float clearance )
	{
		bool ContainsSurface( WorldArea area )
		{
			var bounds = area.Entities;
			return p.x >= bounds.Mins.x && p.x <= bounds.Maxs.x && p.y >= bounds.Mins.y && p.y <= bounds.Maxs.y
				&& p.z >= bounds.Mins.z - clearance && p.z <= bounds.Maxs.z + clearance;
		}
		return (cells.TryGetValue( (Cell( p.x ), Cell( p.y )), out var local ) && local.Any( ContainsSurface ))
			|| large.Any( ContainsSurface );
	}

	public HashSet<WorldArea> Query( Vector3 p, float radius )
	{
		var result = new HashSet<WorldArea>();
		QueryInto( p, radius, result );
		return result;
	}

	internal void QueryInto( Vector3 p, float radius, HashSet<WorldArea> result )
	{
		float radiusSquared = radius * radius;
		AddMatches( large, p, radiusSquared, result );
		int minY = Cell( p.y - radius ), maxY = Cell( p.y + radius ), maxX = Cell( p.x + radius );
		for ( int x = Cell( p.x - radius ); x <= maxX; x++ )
			for ( int y = minY; y <= maxY; y++ )
				if ( cells.TryGetValue( (x, y), out var list ) ) AddMatches( list, p, radiusSquared, result );
	}

	void AddMatches( List<WorldArea> list, Vector3 p, float radiusSquared, HashSet<WorldArea> result )
	{
		foreach ( var area in list )
			if ( !result.Contains( area ) && (queryBounds?.Invoke( area ) ?? area.Entities).ClosestPoint( p ).DistanceSquared( p ) <= radiusSquared ) result.Add( area );
	}
}

internal sealed record WorldCatalog( AreaIndex Maps, AreaIndex Collision )
{
	static readonly uint CasinoEntranceDoors = ManagedReader.ArchiveIndex.HashName( "vw_dlc_casino_door" );
	const uint ContainsInteriors = 1 << 3;
	internal readonly List<WorldArea> RenderMaps = new();
	readonly List<(WorldArea Area, bool Default)> allMaps = new();
	readonly AreaIndex optionalInteriors = new();
	readonly List<WorldArea> exteriorCollision = new();
	internal readonly AreaIndex AuthoredRenderIndex = new( area => area.Streaming.AddBBox( area.Entities ) );
	readonly AreaIndex authoredGrassIndex = new( area => GrassBounds( area, 1f ) );

	static bool DefaultCollisionEnabled( string name ) => name is not
		( "hei_vw_dlc_casino_door_replay_1" or "hei_dlc_casino_door_broken_1" );

	internal readonly HashSet<uint> ActiveMapNames = new();
	internal readonly Dictionary<uint, List<WorldArea>> LodChildMaps = new();
	internal readonly Dictionary<LodEntityId, List<WorldArea>> ExactLodChildMaps = new();
	internal readonly HashSet<uint> UnindexedLodParents = new();
	internal readonly AreaIndex VehicleMaps = new( area => area.Streaming.AddBBox( area.Entities ) );

	void AddMap( WorldArea area )
	{
		Maps.Add( area );
		ActiveMapNames.Add( area.Name );
		if ( area.Parent != 0 && area.Parent != area.Name )
		{
			if ( !LodChildMaps.TryGetValue( area.Parent, out var children ) ) LodChildMaps.Add( area.Parent, children = new() );
			children.Add( area );
			if ( area.ExternalParentIndices is null ) UnindexedLodParents.Add( area.Parent );
			else foreach ( int index in area.ExternalParentIndices )
			{
				var id = new LodEntityId( area.Parent, index );
				if ( !ExactLodChildMaps.TryGetValue( id, out var exact ) ) ExactLodChildMaps.Add( id, exact = new() );
				exact.Add( area );
			}
		}
		if ( area.HasVehicleGenerators ) VehicleMaps.Add( area );
		RenderMaps.Add( area );
		AuthoredRenderIndex.Add( area );
		if ( area.GrassDistance != 0 ) authoredGrassIndex.Add( area );
	}

	internal HashSet<uint> FindPortalMaps( IReadOnlyList<Vector3> positions )
	{
		var maps = new HashSet<uint>();
		foreach ( var position in positions )
			foreach ( var map in optionalInteriors.Query( position / PacketReader.UnitsPerMetre, 1 ) )
				maps.Add( map.File );
		return maps;
	}

	internal WorldCatalog WithVariants( string active, IReadOnlyList<GtaWorldVariant> variants, HashSet<uint> portalMaps )
	{
		if ( variants is not { Count: > 0 } && portalMaps.Count == 0 ) return this;
		var maps = new Dictionary<uint, bool>();
		var collision = new Dictionary<string, bool>( StringComparer.OrdinalIgnoreCase );
		foreach ( var variant in variants ?? [] )
		{
			if ( variant is null ) continue;
			bool enabled = string.Equals( variant.Name, active, StringComparison.OrdinalIgnoreCase );
			foreach ( var name in variant.Maps ?? [] )
			{
				if ( string.IsNullOrWhiteSpace( name ) ) continue;
				uint hash = ManagedReader.ArchiveIndex.HashName( name );
				maps[hash] = enabled || maps.GetValueOrDefault( hash );
			}
			foreach ( var name in variant.Collision ?? [] )
				if ( !string.IsNullOrWhiteSpace( name ) ) collision[name] = enabled || collision.GetValueOrDefault( name );
		}
		var result = new WorldCatalog( new(), new() ) { Coast = Coast };
		foreach ( var (area, enabled) in allMaps )
			if ( maps.GetValueOrDefault( area.Name, enabled || portalMaps.Contains( area.File ) ) )
				result.AddMap( area );
		foreach ( var area in exteriorCollision )
			if ( collision.GetValueOrDefault( area.Collision, DefaultCollisionEnabled( area.Collision ) ) ) result.Collision.Add( area );
		return result;
	}

	internal AreaIndex BuildRenderIndex( float scale )
	{
		if ( scale <= 1 ) return AuthoredRenderIndex;
		var index = new AreaIndex( area =>
		{
			var bounds = area.Streaming.AddBBox( area.Entities );
			return new BBox( bounds.Mins + (bounds.Mins - area.Entities.Maxs) * (scale - 1),
				bounds.Maxs + (bounds.Maxs - area.Entities.Mins) * (scale - 1) );
		} );
		foreach ( var map in RenderMaps ) index.Add( map );
		return index;
	}

	internal AreaIndex BuildGrassIndex( float scale )
	{
		if ( scale == 1f ) return authoredGrassIndex;
		var index = new AreaIndex( area => GrassBounds( area, scale ) );
		foreach ( var map in RenderMaps )
			if ( map.GrassDistance != 0 ) index.Add( map );
		return index;
	}

	static BBox GrassBounds( WorldArea area, float scale )
	{
		var padding = new Vector3( area.GrassDistance * scale );
		return new BBox( area.GrassBounds.Mins - padding, area.GrassBounds.Maxs + padding );
	}
	internal Shoreline[] Coast { get; private set; } = [];
	internal ManagedReader.WorldZone[] Zones { get; private set; } = [];

	public static WorldCatalog Read( MountArchive archive, GtaWorldMapMode mode = GtaWorldMapMode.Online )
	{
		using var r = archive.Read( -3, mode == GtaWorldMapMode.Story ? 1u : 0u, 0 );
		var result = new WorldCatalog( new(), new() );
		int count = r.ReadInt32();
		for ( int i = 0; i < count; i++ )
		{
			uint file = r.ReadUInt32(), name = r.ReadUInt32(), parent = r.ReadUInt32(), flags = r.ReadUInt32(), content = r.ReadUInt32();
			byte group = r.ReadByte(), readable = r.ReadByte();
			bool hasVehicles = r.ReadBoolean();
			var stream = new BBox( r.Vector(), r.Vector() );
			var entities = new BBox( r.Vector(), r.Vector() );
			uint grassDistance = r.ReadUInt32();
			var grassBounds = grassDistance != 0 ? new BBox( r.Vector(), r.Vector() ) : default;
			int linkCount = r.ReadInt32();
			int[] links = linkCount < 0 ? null : new int[linkCount];
			for ( int j = 0; j < linkCount; j++ ) links[j] = r.ReadInt32();
			if ( readable != 0 )
			{
				var area = new WorldArea( file, name, parent, flags, content, stream, entities, null )
				{
					HasVehicleGenerators = hasVehicles,
					ExternalParentIndices = links,
					GrassBounds = grassBounds,
					GrassDistance = grassDistance
				};
				bool enabled = (group == 0 && (flags & 1) == 0)
					|| name == CasinoEntranceDoors;
				result.allMaps.Add( (area, enabled) );
				if ( enabled ) result.AddMap( area );
				else if ( group == 0 && (content & ContainsInteriors) != 0 ) result.optionalInteriors.Add( area );
			}
		}
		count = r.ReadInt32();
		for ( int i = 0; i < count; i++ )
		{
			uint file = r.ReadUInt32();
			string name = Path.GetFileNameWithoutExtension( r.Text() );
			uint interior = r.ReadUInt32();
			var box = new BBox( r.Vector(), r.Vector() );
			if ( interior == 0 )
			{
				var area = new WorldArea( file, 0, 0, 0, 0, box, box, name );
				result.exteriorCollision.Add( area );
				if ( DefaultCollisionEnabled( name ) ) result.Collision.Add( area );
			}
		}
		if ( r.BaseStream.Position < r.BaseStream.Length ) result.Coast = Shoreline.Read( r );
		try { result.Zones = archive.ReadWorldZones(); }
		catch ( Exception exception ) when ( exception is IOException or InvalidDataException )
		{
			WorldSession.StreamingLog.Warning( exception );
		}
		return result;
	}
}

internal readonly record struct WorldEntity( uint Hash, Transform Transform, int Parent, int Level, float Distance, float ChildDistance, uint Children, uint Flags, bool IsStatic, int Priority, bool IsInterior, bool IsStructural, string ModelPath, IReadOnlyList<ArchetypeExtension> Extensions )
{
	internal uint ArchetypeMask { get; init; }
	internal bool HasEmbeddedCollision => (Flags & (uint)PlacementFlags.SuppressEmbeddedCollision) == 0;
	internal uint ActiveHours { get; init; }
	internal bool IsObject { get; init; }
	internal float RenderRadius { get; init; }
	internal string[] DefaultInteriorSets { get; init; }
	internal BBox[] TunnelRooms { get; init; }
	internal GateMotion GateMotion { get; init; }
	internal bool IsAutomaticGate => GateMotion != GateMotion.None;
	internal bool UsesProp => IsObject || (!IsAutomaticGate && !IsStatic) || Extensions.Contains( DestroyExplosion.Instance );

	internal static MapRecords Read( MountArchive archive, uint file, CancellationToken cancellation = default )
	{
		cancellation.ThrowIfCancellationRequested();
		using var r = archive.Read( -4, file, 0 );
		var entities = new WorldEntity[r.ReadInt32()];
		for ( int i = 0; i < entities.Length; i++ )
		{
			if ( (i & 63) == 0 ) cancellation.ThrowIfCancellationRequested();
			uint hash = r.ReadUInt32();
			var p = r.Vector();
			var q = new Rotation( r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle() );
			float xy = r.ReadSingle(), z = r.ReadSingle();
			int parent = r.ReadInt32(), level = r.ReadInt32();
			float distance = r.ReadSingle(), childDistance = r.ReadSingle();
			uint children = r.ReadUInt32(), flags = r.ReadUInt32();
			bool isStatic = r.ReadBoolean();
			bool isObject = r.ReadBoolean();
			int priority = r.ReadInt32();
			bool interior = r.ReadBoolean();
			bool structural = r.ReadBoolean();
			float renderRadius = r.ReadSingle();
			uint dictionary = r.ReadUInt32();
			uint activeHours = r.ReadUInt32();
			var transform = new Transform( p * PacketReader.UnitsPerMetre, q, new Vector3( xy, xy, z ) );
			string modelPath = r.Text();
			string[] defaults = interior ? new string[r.ReadInt32()] : [];
			for ( int j = 0; j < defaults.Length; j++ ) defaults[j] = r.ReadUInt32().ToString( "x8" );
			BBox[] tunnelRooms = interior ? new BBox[r.ReadInt32()] : [];
			for ( int j = 0; j < tunnelRooms.Length; j++ )
				tunnelRooms[j] = new( r.Vector() * PacketReader.UnitsPerMetre, r.Vector() * PacketReader.UnitsPerMetre );
			entities[i] = new( hash, transform, parent, level, distance, childDistance, children, flags, isStatic, priority, interior, structural, modelPath, archive.GetExtensions( dictionary, hash ) )
			{
				ActiveHours = activeHours,
				IsObject = isObject,
				RenderRadius = renderRadius,
				DefaultInteriorSets = defaults,
				TunnelRooms = tunnelRooms
			};
		}
		var dependencies = new uint[r.ReadInt32()];
		for ( int i = 0; i < dependencies.Length; i++ ) dependencies[i] = r.ReadUInt32();
		var batches = new MapInstanceBatch[r.ReadInt32()];
		for ( int i = 0; i < batches.Length; i++ )
		{
			cancellation.ThrowIfCancellationRequested();
			batches[i] = MapInstanceBatch.Read( r );
		}
		if ( r.BaseStream.Position < r.BaseStream.Length )
		{
			if ( r.BaseStream.Length - r.BaseStream.Position != entities.Length * sizeof( uint ) )
				throw new InvalidDataException( "Invalid placement flag table." );
			for ( int i = 0; i < entities.Length; i++ )
			{
				uint mask = r.ReadUInt32();
				var motion = (mask & (uint)ArchetypeFlags.DoorPhysics) != 0 ? archive.GetGateMotion( entities[i].Hash ) : GateMotion.None;
				entities[i] = entities[i] with { ArchetypeMask = mask, GateMotion = motion };
			}
		}
		return new MapRecords( entities, dependencies, batches );
	}
}

internal sealed record MapRecords( WorldEntity[] Entities, uint[] PhysicsDictionaries, MapInstanceBatch[] Batches );

internal sealed class StreamingIdleBudget
{
	const long Capacity = 32 * 1024 * 1024;
	readonly LinkedList<(long Bytes, Action Evict)> entries = new();
	long bytes;

	internal LinkedListNode<(long Bytes, Action Evict)> Add( long size, Action evict )
	{
		bytes += size;
		return entries.AddLast( (size, evict) );
	}

	internal void Remove( LinkedListNode<(long Bytes, Action Evict)> node )
	{
		bytes -= node.Value.Bytes;
		entries.Remove( node );
	}

	internal void Trim()
	{
		while ( (bytes > Capacity || entries.Count > 256) && entries.First is { } oldest )
		{
			Remove( oldest );
			oldest.Value.Evict();
		}
	}

	internal void Clear()
	{
		while ( entries.First is { } oldest )
		{
			Remove( oldest );
			oldest.Value.Evict();
		}
	}
}

internal sealed class PlacementCache( MountArchive archive, StreamingIdleBudget budget )
{
	readonly Dictionary<uint, Entry> entries = new();

	sealed class Entry
	{
		internal readonly CancellationTokenSource Cancellation = new();
		internal readonly Task<MapRecords> Task;

		internal Entry( MountArchive archive, uint file )
		{
			var token = Cancellation.Token;
			Task = System.Threading.Tasks.Task.Run( () => WorldEntity.Read( archive, file, token ), token );
		}
		internal int Users;
		internal long Bytes;
		internal LinkedListNode<(long Bytes, Action Evict)> IdleNode;
	}

	internal Task<MapRecords> Acquire( uint file )
	{
		if ( !entries.TryGetValue( file, out var entry ) )
			entries.Add( file, entry = new( archive, file ) );
		if ( entry.IdleNode is { } node )
		{
			budget.Remove( node );
			entry.IdleNode = null;
		}
		entry.Users++;
		return entry.Task;
	}

	internal void Release( uint file )
	{
		var entry = entries[file];
		if ( --entry.Users != 0 ) return;
		if ( !entry.Task.IsCompletedSuccessfully )
		{
			entries.Remove( file );
			entry.Cancellation.Cancel();
			_ = entry.Task.ContinueWith( task =>
			{
				_ = task.Exception;
				entry.Cancellation.Dispose();
			}, TaskScheduler.Default );
			return;
		}

		if ( entry.Bytes == 0 )
		{
			entry.Cancellation.Dispose();
			var records = entry.Task.Result;
			entry.Bytes = 64L + records.Entities.LongLength * System.Runtime.CompilerServices.Unsafe.SizeOf<WorldEntity>()
				+ records.PhysicsDictionaries.LongLength * sizeof( uint );
			foreach ( var entity in records.Entities )
				if ( entity.ModelPath.Length != 0 ) entry.Bytes += 24L + entity.ModelPath.Length * sizeof( char );
			foreach ( var batch in records.Batches )
				entry.Bytes += 96L + batch.Transforms.LongLength * System.Runtime.CompilerServices.Unsafe.SizeOf<Transform>();
		}
		entry.IdleNode = budget.Add( entry.Bytes, () => entries.Remove( file ) );
		budget.Trim();
	}

	internal void ClearIdle()
	{
		foreach ( var (file, entry) in entries )
		{
			if ( entry.IdleNode is not { } node ) continue;
			budget.Remove( node );
			entries.Remove( file );
		}
	}
}

internal sealed class FocusSet : List<Vector3>
{
	internal bool UpdateQuery( IReadOnlyList<Vector3> next, float step )
	{
		bool moved = Count != next.Count;
		for ( int i = 0; !moved && i < Count; i++ )
			moved = this[i] != next[i] && this[i].DistanceSquared( next[i] ) >= step * step;
		if ( !moved ) return false;
		Clear();
		AddRange( next );
		return true;
	}

	internal HashSet<WorldArea> Query( AreaIndex index, float radius )
	{
		var wanted = new HashSet<WorldArea>();
		foreach ( var p in this ) index.QueryInto( p, radius, wanted );
		return wanted;
	}

	internal float DistanceSquared( BBox bounds )
	{
		float best = float.PositiveInfinity;
		foreach ( var p in this )
		{
			float distance = bounds.ClosestPoint( p ).DistanceSquared( p );
			if ( distance == 0 ) return 0;
			best = Math.Min( best, distance );
		}
		return best;
	}

	internal float DistanceSquared( Vector3 point )
	{
		float best = float.PositiveInfinity;
		foreach ( var p in this )
		{
			float distance = point.DistanceSquared( p );
			if ( distance == 0 ) return 0;
			best = Math.Min( best, distance );
		}
		return best;
	}
}

internal interface ISubStreamSystem : IDisposable
{
	bool WorkReady { get; }
	void Update( WorldCatalog catalog, IReadOnlyList<Vector3> positions );
}

internal sealed partial class WorldSession : IGtaWorldSession
{
	internal static readonly Logger StreamingLog = new( "GTA world" );
	readonly GameObject owner;
	readonly Scene scene;
	readonly MountArchive archive;
	Task<WorldCatalog> requestedCatalog, failedCatalog;
	WorldCatalog catalog;
	readonly GtaMount host;
	bool disposed;
	WorldCatalog selectedCatalog;
	string activeVariant;
	IReadOnlyList<GtaWorldVariant> worldVariants;
	int variantSignature;
	bool catalogChanged;
	IReadOnlyList<Vector3> portalPositions = [];
	HashSet<uint> portalMaps;

	public void SetNavigationPortalPositions( IReadOnlyList<Vector3> positions )
	{
		portalPositions = positions;
		portalMaps = null;
		selectedCatalog = null;
	}

	public void SetMapMode( GtaWorldMapMode mode ) => requestedCatalog = host.GetWorldCatalog( archive, mode );

	public void SetWorldVariants( string active, IReadOnlyList<GtaWorldVariant> variants )
	{
		activeVariant = active;
		worldVariants = variants;
	}

	void ApplyWorldSelection()
	{
		if ( requestedCatalog.IsFaulted && requestedCatalog != failedCatalog )
		{
			failedCatalog = requestedCatalog;
			StreamingLog.Warning( requestedCatalog.Exception );
		}
		var nextCatalog = requestedCatalog.IsCompletedSuccessfully ? requestedCatalog.Result : catalog;
		if ( nextCatalog is null ) return;
		var signature = new HashCode();
		signature.Add( activeVariant, StringComparer.OrdinalIgnoreCase );
		foreach ( var variant in worldVariants ?? [] )
		{
			if ( variant is null ) continue;
			signature.Add( variant.Name, StringComparer.OrdinalIgnoreCase );
			signature.Add( variant.Maps?.Count ?? 0 );
			foreach ( var name in variant.Maps ?? [] ) signature.Add( name, StringComparer.OrdinalIgnoreCase );
			signature.Add( variant.Collision?.Count ?? 0 );
			foreach ( var name in variant.Collision ?? [] ) signature.Add( name, StringComparer.OrdinalIgnoreCase );
		}
		int next = signature.ToHashCode();
		if ( ReferenceEquals( nextCatalog, catalog ) && selectedCatalog is not null && next == variantSignature ) return;
		variantSignature = next;
		if ( !ReferenceEquals( catalog, nextCatalog ) ) portalMaps = null;
		catalog = nextCatalog;
		regions.Zones = catalog.Zones;
		portalMaps ??= catalog.FindPortalMaps( portalPositions );
		selectedCatalog = catalog.WithVariants( activeVariant, worldVariants, portalMaps );
		catalogChanged = true;
	}
	readonly Dictionary<Shoreline, GameObject> waterBodies = new();
	CoastalSurface distantSea;
	Material seaMaterial;
#if !GTAV_STOCK_ENGINE
	WaterSurfaceBatch nearSea;
#endif
	readonly ShoreFoam surf = new();
	readonly PriorityQueue<Shoreline, float> pendingWater = new();
	readonly FocusSet waterCamera = new(), waterPlayers = new();
	readonly RenderStreamSystem render;
	readonly WorldReflectionProbes reflectionProbes;
	readonly PhysicsStreamSystem physics;
	readonly PhysicsPlacementStream props;
	readonly FocusSet renderOrigin = new(), collisionOrigin = new(), propOrigin = new(), ladderOrigin = new();
	readonly FocusSet navigationFocus = new(), navigationOrigin = new();
	IReadOnlyList<Vector3> navigationDestinations = [];

	public void SetNavigationDestinations( IReadOnlyList<Vector3> positions ) => navigationDestinations = positions;
	readonly NavigationStreamSystem navigation;
	readonly LadderStreamSystem ladders;
	readonly PlacementHierarchy placements;
	readonly WorldRegions regions;
	readonly PlacementCache maps;

	readonly VehicleStreamSystem vehicles;

	internal WorldSession( GtaMount host, MountArchive archive, GameObject root )
	{
		this.host = host;
		owner = root;
		scene = root.Scene;
		this.archive = archive;
		SetMapMode( GtaWorldMapMode.Online );
		var idleBudget = host.IdleBudget;
		maps = new PlacementCache( archive, idleBudget );
		var destructibles = new StreamedDestructibles();
#if !GTAV_STOCK_ENGINE
		root.Flags |= GameObjectFlags.GroupRoots;
#endif
		regions = new WorldRegions( root );
#if GTAV_STOCK_ENGINE
		navigation = new NavigationStreamSystem( scene );
#else
	navigation = new NavigationStreamSystem( archive, scene );
#endif
		placements = new PlacementHierarchy( regions, host, destructibles, navigation );
		render = Application.IsDedicatedServer ? null : new RenderStreamSystem( host, maps, root, placements, regions );
		if ( render is not null ) reflectionProbes = new( root );
		ladders = new LadderStreamSystem( maps, placements );
		physics = new PhysicsStreamSystem( archive, root, idleBudget, regions );
		props = new PhysicsPlacementStream( host, maps, root, ladders, placements, regions, render );
		vehicles = new VehicleStreamSystem( host, archive, root, physics.GetReadiness, physics.DescribeFocus, regions, navigation );
	}

	public bool IsCollisionReady( Vector3 worldPosition ) => CollisionCatalogReady &&
		physics.IsReady( worldPosition / PacketReader.UnitsPerMetre );

	bool CollisionCatalogReady => requestedCatalog.IsCompletedSuccessfully && ReferenceEquals( catalog, requestedCatalog.Result ) && !catalogChanged;

	readonly FocusSet physical = new(), interaction = new(), visual = new();
	uint hourBit = 1u << 12;

	public void SetTimeOfDay( float hours )
	{
		if ( !float.IsFinite( hours ) ) hours = 12;
		int hour = (int)MathF.Floor( hours % 24f );
		hourBit = 1u << ((hour + 24) % 24);
		render?.SetHourBit( hourBit );
	}
	public void SetCameraView( Vector3 forward ) => render?.SetViewDirection( forward );
	public void SetCollisionTrajectories( IReadOnlyList<(Vector3 Position, Vector3 Velocity)> trajectories )
		=> physics.SetTrajectories( trajectories );

	internal static bool HoldEditorStreamingForCapture { get; set; } =
		Environment.GetCommandLineArgs().Contains( "-gtav-hold-editor-streaming", StringComparer.OrdinalIgnoreCase );

	public void Update( Vector3? camera, IReadOnlyList<Vector3> focuses, IReadOnlyList<Vector3> interactions )
	{
		if ( disposed || owner.IsDestroyed || owner.Scene != scene || scene.IsDestroyed ) return;
		if ( scene.IsEditor && HoldEditorStreamingForCapture ) return;
		using var scope = scene.Push();
		UpdateStreamingPanel();
		long started = debugPanel is null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
		UpdateWorld( camera, focuses, interactions );
#if DEBUG
		CheckStationaryStreaming( camera, focuses );
#endif
		if ( debugPanel is null ) return;
		debugPanel.Sample( started );
		if ( debugPanel.RefreshDue ) debugPanel.Show( GetStreamingRows( camera ) );
	}

	static readonly Sandbox.Diagnostics.ProfileScope SelectWorldScope = new( "GtaV.World.SelectCatalog" );
	static readonly Sandbox.Diagnostics.ProfileScope StreamCollisionScope = new( "GtaV.World.StreamCollision" );
	static readonly Sandbox.Diagnostics.ProfileScope StreamPropCollisionScope = new( "GtaV.World.StreamPropCollision" );
	static readonly Sandbox.Diagnostics.ProfileScope StreamRenderScope = new( "GtaV.World.StreamRender" );

	void UpdateWorld( Vector3? camera, IReadOnlyList<Vector3> focuses, IReadOnlyList<Vector3> interactions )
	{
		using ( SelectWorldScope.Start() ) ApplyWorldSelection();
		if ( catalog is null ) return;
		physical.Clear();
		foreach ( var point in focuses ) physical.Add( point / PacketReader.UnitsPerMetre );
		using ( StreamCollisionScope.Start() ) Dispatch( physics, physical, collisionOrigin, 2 );
		using ( StreamPropCollisionScope.Start() ) Dispatch( props, physical, propOrigin, 4 );
		interaction.Clear();
		foreach ( var point in interactions ) interaction.Add( point / PacketReader.UnitsPerMetre );
		navigationFocus.Clear();
		navigationFocus.AddRange( interaction.Count != 0 ? interaction : physical );
		if ( interaction.Count != 0 )
			foreach ( var destination in navigationDestinations ) navigationFocus.Add( destination / PacketReader.UnitsPerMetre );
		if ( navigationFocus.Count == 0 && camera.HasValue ) navigationFocus.Add( camera.Value / PacketReader.UnitsPerMetre );
		Dispatch( navigation, navigationFocus, navigationOrigin, 1 );
		visual.Clear();
		if ( camera.HasValue ) visual.Add( camera.Value / PacketReader.UnitsPerMetre );
		if ( render is not null )
		{
			using var profile = StreamRenderScope.Start();
			render.TrackCamera( visual.Count == 0 ? null : visual[0], selectedCatalog.Collision );
			Dispatch( render, visual, renderOrigin, 4 );
			if ( catalogChanged ) reflectionProbes.Dispose();
			reflectionProbes.Update( render.LimitsCoverage ? null : camera, render.HasGeometry, render.NeedsCoverage, render.PrioritizingArrival );
			if ( GtaWorldStreamingSystem.LodDebug && camera is { } eye ) render.DrawLodOverlay( eye );
		}
		vehicles.AllowNewParking = render?.NeedsArrivalCoverage != true;
		vehicles.Update( selectedCatalog ?? catalog, interaction );
		Dispatch( ladders, interaction, ladderOrigin, ladders.WakeDistance );
		if ( render is not null && catalog.Coast.Length > 0 )
			distantSea ??= new CoastalSurface( scene, catalog.Coast );
		if ( waterCamera.UpdateQuery( visual, 16 ) | waterPlayers.UpdateQuery( physical, 16 ) )
		{
			pendingWater.Clear();
			foreach ( var region in catalog.Coast )
			{
				float distance = Math.Min( physical.DistanceSquared( region.Bounds ), visual.DistanceSquared( region.Bounds ) );
				if ( distance <= 160f * 160f )
				{
					if ( !waterBodies.ContainsKey( region ) ) pendingWater.Enqueue( region, distance );
				}
				else if ( distance > 200f * 200f && waterBodies.Remove( region, out var previous ) )
				{
					distantSea?.Show( region );
					previous.Destroy();
				}
			}
		}
		if ( pendingWater.TryDequeue( out var next, out _ ) && !waterBodies.ContainsKey( next ) )
		{
			if ( render is not null && seaMaterial is null )
			{
				seaMaterial = Material.Load( "materials/water/water.vmat" ).CreateCopy();
				seaMaterial.Set( "g_fRoughness", 0.16f );
			}
#if !GTAV_STOCK_ENGINE
			if ( render is not null && WaterSurfaceBatch.UseForGtaWorld && !nearSea.IsValid() )
				nearSea = new GameObject( owner, true, "Near water surface" )
				{
					Flags = GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked
				}.Components.Create<WaterSurfaceBatch>();
#endif
			var parent = regions.GetGroup( next.Bounds.Center * PacketReader.UnitsPerMetre, "Water" );
#if GTAV_STOCK_ENGINE
			waterBodies.Add( next, next.Create( parent, seaMaterial ) );
#else
			waterBodies.Add( next, next.Create( parent, seaMaterial, nearSea ) );
#endif
			distantSea?.Hide( next );
		}
		if ( distantSea is not null ) surf.Update( scene, regions, waterBodies.Count > 0 ? camera : null );
		placements.UpdateMoved( physical, camera, hourBit );
		placements.FlushInstances();
		navigation.UpdateBlockers();
		regions.Prune();
		catalogChanged = false;
	}

	void Dispatch( ISubStreamSystem stream, FocusSet focus, FocusSet origin, float step )
	{
		bool moved = origin.UpdateQuery( focus, step );
		if ( !moved && !catalogChanged && !stream.WorkReady ) return;
		if ( !moved ) { origin.Clear(); origin.AddRange( focus ); }
		stream.Update( selectedCatalog, focus );
	}
	public void Dispose()
	{
		if ( disposed ) return;
		disposed = true;
		CloseStreamingPanel();
		reflectionProbes?.Dispose();
		surf.Dispose();
		distantSea?.Dispose();
#if !GTAV_STOCK_ENGINE
		if ( nearSea.IsValid() ) nearSea.GameObject.Destroy();
#endif
		foreach ( var water in waterBodies.Values ) water.Destroy();
		waterBodies.Clear();
		pendingWater.Clear();
		render?.Dispose();
		props.Dispose();
		physics.Dispose();
		ladders.Dispose();
		navigation.Dispose();
		vehicles.Dispose();
		placements.Dispose();
		regions.Dispose();
		maps.ClearIdle();
	}
}

internal enum WorldCollisionReadiness
{
	Ready,
	OutsideStreamingRange,
	AreaPending,
	AreaReadFailed,
	ChunkPending,
	ChunkFailed,
	NoSurfaceBounds
}

internal sealed partial class PhysicsStreamSystem( MountArchive archive, GameObject root, StreamingIdleBudget budget, WorldRegions regions ) : ISubStreamSystem
{
	readonly float radius = root.Scene.IsEditor ? 40f : 80f;
	const int CellSize = 32;
	const int MaxTriangles = 512;
	static readonly uint[] ChunkIndices = Enumerable.Range( 0, MaxTriangles * 3 ).Select( i => (uint)i ).ToArray();

	sealed class Chunk( BBox bounds, PhysicsBodyBuilder body, int vertices )
	{
		internal readonly BBox Bounds = bounds;
		internal PhysicsBodyBuilder Body = body;
		internal int Vertices = vertices;
		internal byte[] TriangleMaterials;
		internal ushort[] CookedTriangleMaterials;
		internal IReadOnlyList<string> MaterialNames;
		internal bool AuthoredLayout;
		internal string CacheKey;
		internal bool Cached;
		internal PhysicsGroupDescription Physics;
		internal LinkedListNode<(long Bytes, Action Evict)> IdlePhysics;
		internal GameObject Object;
		internal bool Failed;
	}

	readonly Dictionary<WorldArea, Chunk[]> loaded = new();
	const int ChunksPerBlock = 16;
	sealed class ChunkBlock( BBox bounds )
	{
		internal readonly BBox Bounds = bounds;
		internal bool VisitOnExit = true;
	}
	readonly ConditionalWeakTable<Chunk[], ChunkBlock[]> chunkBlocks = new();

	static ChunkBlock[] IndexChunks( Chunk[] chunks )
	{
		var blocks = new ChunkBlock[(chunks.Length + ChunksPerBlock - 1) / ChunksPerBlock];
		for ( int b = 0; b < blocks.Length; b++ )
		{
			int first = b * ChunksPerBlock;
			var bounds = chunks[first].Bounds;
			for ( int j = first + 1; j < Math.Min( first + ChunksPerBlock, chunks.Length ); j++ )
				bounds = bounds.AddBBox( chunks[j].Bounds );
			blocks[b] = new( bounds );
		}
		return blocks;
	}
	readonly StreamingIdleBudget nativeIdle = new();
	readonly Dictionary<uint, (Chunk[] Chunks, LinkedListNode<(long Bytes, Action Evict)> Node)> idle = new();
	readonly PriorityQueue<(WorldArea Area, int Index), (float Deadline, float Distance)> queue = new();
	HashSet<WorldArea> wanted = new();
	readonly FocusSet last = new();
	readonly Dictionary<WorldArea, Task<Chunk[]>> requests = new();
	readonly CancellationTokenSource readLifetime = new();
	readonly List<WorldArea> completed = new();
	WorldCatalog collisionCatalog;
	readonly List<(Vector3 Position, Vector3 Velocity)> trajectories = new();

	internal int DecodedAreaCount => loaded.Values.Count( static chunks => chunks is not null );
	internal int WantedAreaCount => wanted.Count;
	internal int PendingAreaCount => requests.Count;
	internal int QueuedChunkCount => queue.Count;
	internal int CachedAreaCount => idle.Count;

	internal void CollectUnfinishedDemand( Dictionary<string, string> issues )
	{
		foreach ( var area in wanted )
		{
			var key = $"collision:{area.File:X8}";
			if ( !loaded.TryGetValue( area, out var chunks ) || chunks is null )
			{
				string state = requests.ContainsKey( area ) ? "reading" : loaded.ContainsKey( area ) ? "read failed" : "awaiting read";
				issues[key] = $"World collision: {area.Collision} ({area.File:X8}): {state}.";
				continue;
			}

			int failed = 0, pending = 0;
			foreach ( var chunk in chunks )
			{
				if ( chunk.Object.IsValid() || last.DistanceSquared( chunk.Bounds ) > radius * radius &&
					!float.IsFinite( TrajectoryDeadline( chunk.Bounds ) ) ) continue;
				if ( chunk.Failed ) failed++;
				else pending++;
			}
			if ( failed > 0 || pending > 0 )
				issues[key] = $"World collision: {area.Collision} ({area.File:X8}): {pending} demanded chunks pending, {failed} failed.";
		}
	}

	internal void SetTrajectories( IReadOnlyList<(Vector3 Position, Vector3 Velocity)> value )
	{
		trajectories.Clear();
		foreach ( var (position, velocity) in value )
			trajectories.Add( (position / PacketReader.UnitsPerMetre, velocity / PacketReader.UnitsPerMetre) );
	}

	public bool WorkReady => queue.Count > 0 || requests.Values.Any( task => task.IsCompleted ) ||
		(requests.Count < 2 && wanted.Count > loaded.Count + requests.Count);

	const int CollisionLookaheadSteps = 4;
	const float CollisionLookaheadStepSeconds = 0.5f;

	(float Deadline, float Distance) Priority( BBox bounds ) => (TrajectoryDeadline( bounds ), last.DistanceSquared( bounds ));

	float TrajectoryDeadline( BBox bounds )
	{
		const float lookAhead = CollisionLookaheadSteps * CollisionLookaheadStepSeconds;
		const float corridor = 3f;
		float best = float.PositiveInfinity;
		foreach ( var (position, velocity) in trajectories )
		{
			float enter = 0, exit = lookAhead;
			if ( IntersectAxis( position.x, velocity.x, bounds.Mins.x - corridor, bounds.Maxs.x + corridor, ref enter, ref exit )
				&& IntersectAxis( position.y, velocity.y, bounds.Mins.y - corridor, bounds.Maxs.y + corridor, ref enter, ref exit )
				&& IntersectAxis( position.z, velocity.z, bounds.Mins.z - 4, bounds.Maxs.z + 4, ref enter, ref exit ) )
			{
				if ( enter == 0 ) return 0;
				best = Math.Min( enter, best );
			}
		}
		return best;
	}

	static bool IntersectAxis( float point, float speed, float min, float max, ref float enter, ref float exit )
	{
		if ( MathF.Abs( speed ) < 0.001f ) return point >= min && point <= max;
		float a = (min - point) / speed, b = (max - point) / speed;
		enter = Math.Max( enter, Math.Min( a, b ) );
		exit = Math.Min( exit, Math.Max( a, b ) );
		return enter <= exit;
	}

	internal string DescribeFocus( Vector3 point )
	{
		if ( last.Count == 0 ) return "No active physics focus.";
		var nearest = last.MinBy( focus => focus.DistanceSquared( point ) );
		return $"Nearest physics focus: {nearest:F1} m, {MathF.Sqrt( nearest.DistanceSquared( point ) ):F1} m away, radius {radius:F0} m.";
	}

	internal bool IsReady( Vector3 point ) => GetReadiness( point ) == WorldCollisionReadiness.Ready;

	internal WorldCollisionReadiness GetReadiness( Vector3 point )
	{
		if ( last.DistanceSquared( point ) > radius * radius ) return WorldCollisionReadiness.OutsideStreamingRange;
		bool BelowFocus( BBox bounds )
		{
			var nearest = bounds.ClosestPoint( point );
			return nearest.x >= point.x - 2 && nearest.x <= point.x + 2
				&& nearest.y >= point.y - 2 && nearest.y <= point.y + 2
				&& bounds.Mins.z <= point.z + 2 && nearest.DistanceSquared( point ) <= radius * radius;
		}

		bool hasSurface = false;
		foreach ( var area in wanted )
		{
			if ( !BelowFocus( area.Entities ) ) continue;
			if ( !loaded.TryGetValue( area, out var chunks ) ) return WorldCollisionReadiness.AreaPending;
			if ( chunks is null ) return WorldCollisionReadiness.AreaReadFailed;
			foreach ( var chunk in chunks )
			{
				if ( !BelowFocus( chunk.Bounds ) ) continue;
				if ( !chunk.Object.IsValid() ) return chunk.Failed ? WorldCollisionReadiness.ChunkFailed : WorldCollisionReadiness.ChunkPending;
				hasSurface = true;
			}
		}
		return hasSurface ? WorldCollisionReadiness.Ready : WorldCollisionReadiness.NoSurfaceBounds;
	}

	static readonly ProfileScope CollisionSelectionScope = new( "GtaV.Collision.SelectDemand" );
	static readonly ProfileScope CollisionPublishScope = new( "GtaV.Collision.PublishChunk" );

	public void Update( WorldCatalog catalog, IReadOnlyList<Vector3> positions )
	{
		bool moved = last.UpdateQuery( positions, 2 );
		moved |= !ReferenceEquals( collisionCatalog, catalog );
		collisionCatalog = catalog;
		if ( moved )
		{
			using var profile = CollisionSelectionScope.Start();
			wanted = last.Query( catalog.Collision, radius );
			foreach ( var (position, velocity) in trajectories )
			{
				var step = (velocity * CollisionLookaheadStepSeconds).ClampLength( radius );
				if ( step == Vector3.Zero )
				{
					catalog.Collision.QueryInto( position, radius, wanted );
					continue;
				}
				for ( int i = 1; i <= CollisionLookaheadSteps; ++i )
					catalog.Collision.QueryInto( position + step * i, radius, wanted );
			}
			queue.Clear();
			foreach ( var (area, chunks) in loaded )
			{
				if ( !wanted.Contains( area ) )
				{
					Retain( area.File, chunks );
					loaded.Remove( area );
				}
				else Select( area );
			}
		}
		foreach ( var (area, task) in requests )
			if ( task.IsCompleted ) completed.Add( area );
		foreach ( var area in completed )
		{
			requests.Remove( area, out var task );
			if ( task.IsFaulted ) WorldSession.StreamingLog.Warning( task.Exception );
			if ( wanted.Contains( area ) )
			{
				if ( loaded.GetValueOrDefault( area ) is { } previous )
				{
					if ( task.IsCompletedSuccessfully && task.Result.Length == previous.Length )
					{
						for ( int i = 0; i < previous.Length; i++ )
						{
							if ( previous[i].Physics.IsValid() || previous[i].Cached ) continue;
							previous[i].Body = task.Result[i].Body;
							previous[i].Vertices = task.Result[i].Vertices;
							previous[i].TriangleMaterials = task.Result[i].TriangleMaterials;
						}
					}
					else
					{
						foreach ( var chunk in previous )
							if ( chunk.Body is null && !chunk.Cached && !chunk.Physics.IsValid() ) chunk.Failed = true;
					}
				}
				else loaded[area] = task.IsCompletedSuccessfully ? task.Result : null;
				Select( area );
			}
		}
		completed.Clear();
		while ( requests.Count < 2 )
		{
			WorldArea pending = null;
			var best = default(((float Deadline, float Distance) Focus, uint File));
			foreach ( var area in wanted )
			{
				if ( loaded.ContainsKey( area ) || requests.ContainsKey( area ) ) continue;
				var priority = (Priority( area.Entities ), area.File);
				if ( pending is not null && priority.CompareTo( best ) >= 0 ) continue;
				pending = area;
				best = priority;
			}
			if ( pending is null ) break;
			uint file = pending.File;
			if ( idle.Remove( file, out var retained ) )
			{
				budget.Remove( retained.Node );
				loaded[pending] = retained.Chunks;
				Select( pending );
			}
			else
			{
				bool cache = PhysicsChunkCache.Enabled;
				bool direct = DirectCollision && !cache;
				bool authored = AuthoredCollision && direct;
				requests.Add( pending, QueueAreaRead( archive, file, cache, direct, authored, readLifetime.Token ) );
			}
		}

		long start = System.Diagnostics.Stopwatch.GetTimestamp();
		while ( queue.TryDequeue( out var item, out _ ) )
		{
			var chunk = loaded[item.Area][item.Index];
			if ( chunk.Object.IsValid() || chunk.Failed ) continue;
			using var profile = CollisionPublishScope.Start();
			try
			{
				if ( chunk.IdlePhysics is { } idlePhysics )
				{
					nativeIdle.Remove( idlePhysics );
					chunk.IdlePhysics = null;
				}
				if ( chunk.Cached && !chunk.Physics.IsValid() )
				{
					chunk.Physics = PhysicsChunkCache.Load( chunk.CacheKey, item.Index );
					chunk.Cached = chunk.Physics.IsValid();
				}
				if ( !chunk.Physics.IsValid() && chunk.Body is null )
				{
					if ( !requests.ContainsKey( item.Area ) )
					{
						if ( requests.Count >= 2 )
						{
							queue.Enqueue( item, Priority( chunk.Bounds ) );
							break;
						}
						uint file = item.Area.File;
						requests.Add( item.Area, QueueAreaRead( archive, file, false, chunk.MaterialNames is not null, chunk.AuthoredLayout, readLifetime.Token ) );
					}
					continue;
				}
				var physics = chunk.Physics;
				if ( !physics.IsValid() && chunk.CacheKey is { } key )
				{
					physics = PhysicsChunkCache.Cook( key, item.Index, chunk.Body, chunk.TriangleMaterials, out chunk.CookedTriangleMaterials, out chunk.Cached );
					chunk.Physics = physics;
				}
				if ( chunk.Cached )
				{
					chunk.Body = null;
					chunk.TriangleMaterials = null;
				}
				if ( !physics.IsValid() )
				{
					using var stage = new StreamMeasurements.Stage( "collision.build_runtime" );
					physics = PhysicsGroupDescription.Create( $"gtav/{item.Area.Collision}/{item.Index}.vphys", [chunk.Body] );
					if ( RetainNativeCollision ) chunk.Physics = physics;
				}
				var position = chunk.Bounds.Center * PacketReader.UnitsPerMetre;
				chunk.Object = new GameObject( regions.GetGroup( position, "Collision" ), false, item.Area.Collision );
				chunk.Object.Tags.Add( "noweld" );
				chunk.Object.WorldPosition = position;
				chunk.Object.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
				var collider = chunk.Object.AddComponent<PhysicsCollider>();
				collider.Static = true;
				collider.Physics = physics;
				if ( chunk.CookedTriangleMaterials is null && chunk.TriangleMaterials is { } triangleMaterials )
					chunk.CookedTriangleMaterials = GtaCollisionMaterials.MatchCookedMesh( chunk.Body, physics, triangleMaterials );
				if ( chunk.CookedTriangleMaterials is { } cookedMaterials )
					chunk.Object.AddComponent<GtaCollisionMaterials>().Initialize( cookedMaterials, chunk.MaterialNames );
				using ( new StreamMeasurements.Stage( "collision.attach" ) )
					chunk.Object.Enabled = true;
			}
			catch ( Exception e )
			{
				Detach( chunk );
				chunk.Failed = true;
				WorldSession.StreamingLog.Warning( e, $"GTA collision {item.Area.Collision} ({item.Area.File:X8}), chunk {item.Index}, bounds {chunk.Bounds}: activation failed." );
			}
			if ( System.Diagnostics.Stopwatch.GetElapsedTime( start ).TotalMilliseconds >= 1 ) break;
		}
	}

	void Select( WorldArea area )
	{
		if ( loaded[area] is not { } chunks ) return;
		var blocks = chunks.Length >= ChunksPerBlock ? chunkBlocks.GetValue( chunks, IndexChunks ) : null;
		bool reading = requests.ContainsKey( area );
		for ( int i = 0; i < chunks.Length; i++ )
		{
			if ( blocks is not null && i % ChunksPerBlock == 0 )
			{
				var block = blocks[i / ChunksPerBlock];
				bool inRange = last.DistanceSquared( block.Bounds ) <= radius * radius || float.IsFinite( TrajectoryDeadline( block.Bounds ) );
				bool visit = inRange || block.VisitOnExit;
				block.VisitOnExit = inRange;
				if ( !visit )
				{
					i += ChunksPerBlock - 1;
					continue;
				}
			}
			var chunk = chunks[i];
			float distance = last.DistanceSquared( chunk.Bounds );
			bool needsAttach = chunk.Object is null && !chunk.Failed &&
				(chunk.Body is not null || chunk.Cached || chunk.Physics.IsValid() || !reading);
			if ( !needsAttach && distance <= radius * radius ) continue;

			float deadline = TrajectoryDeadline( chunk.Bounds );
			if ( distance > radius * radius && !float.IsFinite( deadline ) )
				Detach( chunk );
			else if ( needsAttach )
				queue.Enqueue( (area, i), (deadline, distance) );
		}
	}

	static Task<Chunk[]> QueueAreaRead( MountArchive archive, uint file, bool cache, bool direct, bool authored, CancellationToken cancellation )
		=> Task.Run( () => ReadArea( archive, file, cache, direct, authored ), cancellation );

	static Chunk[] ReadArea( MountArchive archive, uint file, bool cache, bool direct, bool authored )
	{
		if ( !cache ) return DecodeChunks( archive, file, direct, authored );
		var key = PhysicsChunkCache.Key( archive, file, direct, authored );
		if ( PhysicsChunkCache.ReadBounds( key ) is { } bounds )
		{
			var cached = new Chunk[bounds.Length];
			var names = direct ? archive.CollisionMaterialNames : null;
			for ( int i = 0; i < bounds.Length; i++ )
			{
				bool hasShape = PhysicsChunkCache.HasShape( key, i );
				var materials = direct && hasShape ? PhysicsChunkCache.ReadMaterials( key, i, bounds[i].Vertices / 3 ) : null;
				cached[i] = new( bounds[i].Bounds, null, bounds[i].Vertices )
				{
					CacheKey = key, Cached = hasShape && (!direct || materials is not null),
					MaterialNames = names, CookedTriangleMaterials = materials, AuthoredLayout = authored
				};
			}
			return cached;
		}

		var chunks = DecodeChunks( archive, file, direct, authored );
		foreach ( var chunk in chunks ) chunk.CacheKey = key;
		PhysicsChunkCache.WriteBounds( key, chunks.Select( x => (x.Bounds, x.Vertices) ).ToArray() );
		return chunks;
	}

	static Chunk[] ReadChunks( MountArchive archive, uint file )
	{
		using var stage = new StreamMeasurements.Stage( "collision.decode_chunks" );
		using var r = archive.Read( (int)Kind.Collision, file, 0 );
		int count = r.ReadInt32();
		var trianglesByCell = new Dictionary<(int, int), List<int>>();
		var firstTriangle = r.BaseStream.Position;
		for ( int i = 0; i < count; i++ )
		{
			var centre = (r.Vector() + r.Vector() + r.Vector()) / 3f;
			var key = ((int)MathF.Floor( centre.x / CellSize ), (int)MathF.Floor( centre.y / CellSize ));
			if ( !trianglesByCell.TryGetValue( key, out var triangles ) ) trianglesByCell[key] = triangles = new();
			triangles.Add( i );
		}

		var vertices = new Vector3[Math.Min( count, MaxTriangles ) * 3];
		var chunks = new List<Chunk>();
		foreach ( var triangles in trianglesByCell.Values )
		{
			for ( int offset = 0; offset < triangles.Count; offset += MaxTriangles )
			{
				int triangleCount = Math.Min( triangles.Count - offset, MaxTriangles );
				int length = triangleCount * 3;
				for ( int i = 0; i < triangleCount; i++ )
				{
					r.BaseStream.Position = firstTriangle + (long)triangles[offset + i] * 9 * sizeof( float );
					vertices[i * 3] = r.Vector();
					vertices[i * 3 + 1] = r.Vector();
					vertices[i * 3 + 2] = r.Vector();
				}
				var bounds = new BBox( vertices[0], vertices[0] );
				for ( int i = 1; i < length; i++ )
					bounds = bounds.AddPoint( vertices[i] );
				var centre = bounds.Center;
				for ( int i = 0; i < length; i++ )
					vertices[i] = (vertices[i] - centre) * PacketReader.UnitsPerMetre;
				chunks.Add( new( bounds, new PhysicsBodyBuilder().AddMesh( vertices.AsSpan( 0, length ), ChunkIndices.AsSpan( 0, length ), default ), length ) );
			}
		}
		return chunks.ToArray();
	}

	static void Release( Chunk[] chunks )
	{
		if ( chunks is null ) return;
		foreach ( var chunk in chunks ) chunk.Object?.Destroy();
	}

	void Detach( Chunk chunk )
	{
		chunk.Object?.Destroy();
		chunk.Object = null;
		if ( chunk.CacheKey is not null || !chunk.Physics.IsValid() || chunk.IdlePhysics is not null ) return;
		if ( !RetainNativeCollision )
		{
			chunk.Physics = null;
			return;
		}

		long bytes = 2048 + chunk.Vertices * 64L;
		chunk.IdlePhysics = nativeIdle.Add( bytes, () =>
		{
			chunk.Physics = null;
			chunk.IdlePhysics = null;
		} );
		nativeIdle.Trim();
	}

	void EvictIdleArea( uint file, Chunk[] chunks )
	{
		idle.Remove( file );
		foreach ( var chunk in chunks )
		{
			if ( chunk.IdlePhysics is not { } node ) continue;
			nativeIdle.Remove( node );
			chunk.IdlePhysics = null;
			chunk.Physics = null;
		}
	}

	void Retain( uint file, Chunk[] chunks )
	{
		if ( chunks is null ) return;
		long bytes = 24;
		foreach ( var chunk in chunks )
		{
			Detach( chunk );
			chunk.Failed = false;
			bytes += 256L + chunk.Vertices * 16L;
		}
		if ( idle.TryGetValue( file, out var previous ) )
		{
			budget.Remove( previous.Node );
			EvictIdleArea( file, previous.Chunks );
		}
		idle.Add( file, (chunks, budget.Add( bytes, () => EvictIdleArea( file, chunks ) )) );
		budget.Trim();
	}

	public void Dispose()
	{
		readLifetime.Cancel();
		readLifetime.Dispose();
		foreach ( var chunks in loaded.Values ) Release( chunks );
		nativeIdle.Clear();
		foreach ( var item in idle.Values ) budget.Remove( item.Node );
		idle.Clear();
		foreach ( var task in requests.Values )
			_ = task.ContinueWith( finished => { _ = finished.Exception; }, TaskScheduler.Default );
		requests.Clear();
		loaded.Clear();
		queue.Clear();
	}
}

internal abstract class PlacementStream( GtaMount host, PlacementCache cache, GameObject root, float radius, WorldRegions regions ) : ISubStreamSystem
{
	protected virtual (float Radius, float Scale) Selection => (radius, 1f);
	(float Radius, float Scale) appliedSelection;
	protected virtual float QueryStep => 4f;
	protected virtual bool RequiredOnly => false;
	bool appliedCap;
	public virtual bool WorkReady => RequiredOnly != appliedCap || Selection != appliedSelection || retiring.Count > 0 ||
		mapReads.Any( read => read.Read.IsCompleted ) || (mapReads.Count < MapReadWindow && (missingMaps.Count > 0 || MapRetryDue)) ||
		InteriorRetryDue ||
		upcoming.Values.Any( x => x.Speculative && x.Textures is null && x.Packet.IsCompletedSuccessfully ) ||
		(pendingPlacements.Values.Any( x => x.Ready ) || (pendingPlacements.Count < PlacementReadWindow && queue.Count > 0));
	protected virtual bool TryGetModel( AssetLoader asset, WorldEntity entity, out Model model )
	{
		model = asset.PreparedModel;
		return model is { IsValid: true };
	}
	protected virtual bool ReadPhysicsPacket( WorldEntity entity ) => false;
	protected virtual Model Complete( AssetLoader asset, PreparedModelData packet, WorldEntity entity ) => asset.LoadPrepared( packet );
	protected abstract GameObject ActivateModel( Model model, WorldEntity entity, LodEntityId id );
	protected abstract GameObject Activate( PrefabFile prefab, WorldEntity entity, GameObject owner, (WorldArea Map, int Index) key );
	protected virtual bool Eligible( WorldEntity e ) => !appliedCap || e.Priority == 0 || e.IsStatic || e.IsInterior || e.Children > 0;
	protected virtual bool InRange( WorldEntity e, float d ) => e.Level is 0 or 5;
	protected readonly Dictionary<WorldArea, WorldEntity[]> loaded = new();
	protected virtual void ResetGroups() { }
	protected virtual void IncludeRelated( WorldArea map, int index, float distance ) { }
	protected virtual void ResolveLinks( WorldArea map, int index ) { }
	protected virtual void MapLoaded( WorldArea map, MapRecords records ) { }
	protected virtual void MapRemoved( WorldArea map ) { }
	protected GameObject WorldRoot => root;
	protected readonly Dictionary<(WorldArea, int), GameObject> active = new();
	readonly Dictionary<(WorldArea, int), (int Attempts, long Due)> interiorRetries = new();
	bool InteriorRetryDue => interiorRetries.Values.Any( retry => retry.Due <= Environment.TickCount64 );
	readonly PriorityQueue<(WorldArea, int), (int Rank, float ViewCost, float Distance, uint File, int Index)> queue = new();
	readonly List<((WorldArea, int) Key, (int Rank, float ViewCost, float Distance, uint File, int Index) Priority)> waitingForSharedModel = new();
	static readonly Sandbox.Diagnostics.ProfileScope SharedModelWaitScope = new( "GtaV.Placements.DeferSharedModel" );
	readonly LinkedList<GameObject> retiring = new();
	readonly Stack<LinkedListNode<GameObject>> spareRetirements = new();
	protected LinkedListNode<GameObject> QueueRetirement( GameObject obj )
	{
		if ( !spareRetirements.TryPop( out var node ) ) return retiring.AddLast( obj );
		node.Value = obj;
		retiring.AddLast( node );
		return node;
	}
	protected void RemoveRetirement( LinkedListNode<GameObject> node )
	{
		retiring.Remove( node );
		node.Value = null;
		if ( spareRetirements.Count < 128 ) spareRetirements.Push( node );
	}
	protected virtual void Retire( GameObject obj ) => QueueRetirement( obj );
	protected virtual void RestoreDemandedPrefabs() { }
	protected virtual void DestroyRetired( GameObject obj ) => obj.Destroy();

	void DrainRetirements( int limit )
	{
		while ( limit-- > 0 && retiring.First is { } node )
		{
			var obj = node.Value;
			RemoveRetirement( node );
			DestroyRetired( obj );
		}
	}
	protected virtual long StartLoad() => 0;
	protected virtual bool PipelineModelReads => false;
	protected virtual bool PrefetchUpcomingTextures => true;
	protected virtual int InitialTextureLimit => 256;
	protected virtual double PlacementWorkBudgetMs => 1.0;
	sealed class UpcomingModel( Task<PreparedModelData> packet, WorldEntity entity, bool speculative = false, CancellationTokenSource cancellation = null )
	{
		internal readonly Task<PreparedModelData> Packet = packet;
		internal readonly WorldEntity Entity = entity;
		internal readonly bool Speculative = speculative;
		internal readonly CancellationTokenSource Cancellation = cancellation;
		internal Queue<(AssetLoader Asset, Task<BinaryReader> Read)> Textures;
		internal void Release()
		{
			CancelQueuedRead( Packet, Cancellation );
			ReleaseRead( Packet );
			if ( Textures is not null )
				foreach ( var item in Textures ) ReleaseRead( item.Read );
		}
	}
	const int ModelReadWindow = 8;
	const int QueueLookahead = 24;
	readonly ConditionalWeakTable<string, AssetLoader> modelAssets = new();
	protected AssetLoader ModelAsset( WorldEntity entity )
	{
		if ( entity.ModelPath.Length == 0 ) return null;
		return modelAssets.GetOrAdd( entity.ModelPath, static (path, mount) =>
			mount.GetByPath( $"mount://gtav/models/{path}.vmdl" ) as AssetLoader, Mount );
	}
	readonly Dictionary<AssetLoader, UpcomingModel> upcoming = new();
	readonly HashSet<AssetLoader> wantedUpcoming = new();
	static readonly Sandbox.Diagnostics.ProfileScope PrefetchLodScope = new( "GtaV.Placements.PrefetchLod" );

	protected virtual void PrefetchModels() { }
	protected virtual bool KeepPrefetchedModel( WorldEntity entity ) => false;

	protected bool PrefetchModel( WorldEntity entity )
	{
		if ( upcoming.Count >= ModelReadWindow || upcoming.Values.Count( x => x.Speculative ) >= 2 ||
			ModelAsset( entity ) is not { } asset || upcoming.ContainsKey( asset ) ||
			HasPendingModel( asset ) || TryGetModel( asset, entity, out _ ) ) return false;
		using var profile = PrefetchLodScope.Start();
		upcoming.Add( asset, StartModelRead( asset, entity, speculative: true ) );
		return true;
	}

	bool HasPendingModel( AssetLoader asset )
	{
		foreach ( var placement in pendingPlacements.Values )
			if ( placement.Asset == asset ) return true;
		return false;
	}
	readonly Dictionary<uint, Dictionary<AssetLoader, WorldEntity>> dictionaryDemand = new();
	readonly Stack<Dictionary<AssetLoader, WorldEntity>> spareDictionaryDemand = new();
	readonly Dictionary<uint, DictionaryModelRead> dictionaryReads = new();
	readonly List<((WorldArea, int) Key, (int Rank, float ViewCost, float Distance, uint File, int Index) Priority)> inspected = new( QueueLookahead );
	readonly HashSet<(WorldArea, int)> inspectedKeys = new( QueueLookahead );
	static readonly ProfileScope RebuildPlacementDemandScope = new( "GtaV.World.RebuildPlacementDemand" );
	static readonly ProfileScope PrefabActivationScope = new( "GtaV.World.ActivatePrefab" );
	static readonly System.Diagnostics.Metrics.Meter LodCaptureMeter = new( "GtaV.LodCapture" );
	internal static readonly System.Diagnostics.Metrics.Histogram<double> LodEvents = LodCaptureMeter.CreateHistogram<double>( "gtav.lod.event", "ms" );
	readonly Dictionary<(WorldArea, int), WorldEntity> lodCaptureDemand = new();

	protected static void RecordLodEvent( WorldArea map, int index, WorldEntity entity, string stage, double elapsedMs = 0 )
	{
		var tags = new System.Diagnostics.TagList
		{
			{ "event", stage }, { "timestamp", System.Diagnostics.Stopwatch.GetTimestamp() },
			{ "map", map.Name }, { "index", index }, { "lod", entity.Level }, { "model", entity.ModelPath },
			{ "parentMap", (entity.Flags & 8) != 0 ? map.Parent : map.Name }, { "parentIndex", entity.Parent }
		};
		LodEvents.Record( elapsedMs, tags );
	}

	protected static void ReleaseRead<T>( Task<T> read ) where T : IDisposable
	{
		if ( read is null ) return;
		if ( read.IsCompletedSuccessfully ) { read.Result.Dispose(); return; }
		_ = read.ContinueWith( t =>
		{
			if ( t.IsCompletedSuccessfully ) t.Result.Dispose();
			else _ = t.Exception;
		}, TaskScheduler.Default );
	}

	static void CancelQueuedRead( Task read, CancellationTokenSource cancellation )
	{
		if ( !read.IsCompleted ) cancellation?.Cancel();
		cancellation?.Dispose();
	}

	static UpcomingModel StartModelRead( AssetLoader asset, WorldEntity entity, bool speculative = false )
	{
		var (packet, cancellation) = QueuePlacementRead( asset, physics: false );
		return new( packet, entity, speculative, cancellation );
	}

	void ClearUpcoming()
	{
		foreach ( var model in upcoming.Values ) model.Release();
		upcoming.Clear();
	}

	void StartUpcoming()
	{
		if ( !PipelineModelReads || upcoming.Count >= ModelReadWindow ) return;
		foreach ( var (file, read) in dictionaryReads )
			if ( read.IsClosed ) dictionaryReads.Remove( file );
		try
		{
			for ( int scanned = 0; scanned < QueueLookahead && upcoming.Count < ModelReadWindow &&
				queue.TryDequeue( out var key, out var priority ); scanned++ )
			{
				if ( active.ContainsKey( key ) || pendingPlacements.ContainsKey( key ) ||
					!desired.TryGetValue( key, out var distance ) || distance != priority.Distance ) continue;
				if ( !inspectedKeys.Add( key ) ) continue;
				inspected.Add( (key, priority) );
				if ( priority.Rank >= 0 && upcoming.Count >= ModelReadWindow - 2 ) break;
				if ( WaitsForPlacementCoverage( key ) ) continue;
				var entity = loaded[key.Item1][key.Item2];
				if ( ModelAsset( entity ) is not { } asset ||
					HasPendingModel( asset ) || upcoming.ContainsKey( asset ) || TryGetModel( asset, entity, out _ ) ) continue;
				if ( asset.SourceEntry.Kind == Kind.DictionaryModel ) StartDictionary( asset, key, entity, priority.Rank < 0 );
				else upcoming.Add( asset, StartModelRead( asset, entity ) );
			}
		}
		finally
		{
			foreach ( var item in inspected ) queue.Enqueue( item.Key, item.Priority );
			inspected.Clear();
			inspectedKeys.Clear();
		}
	}

	void StartDictionary( AssetLoader first, (WorldArea Map, int Index) key, WorldEntity entity, bool coverage )
	{
		uint file = first.SourceEntry.File;
		dictionaryReads.TryGetValue( file, out var read );
		DictionaryModelRead start = null;
		void Add( AssetLoader asset, WorldEntity placement )
		{
			var member = new DictionaryModelRead.Member( asset.SourceEntry );
			if ( read is null || !read.TryAdd( member ) )
			{
				dictionaryReads[file] = read = start = new( file );
				read.TryAdd( member );
			}
			upcoming.Add( asset, new( member.Completion.Task, placement ) );
		}

		Add( first, entity );
		if ( coverage )
		{
			foreach ( var sibling in CoverageReadGroup( key ) )
			{
				if ( upcoming.Count >= ModelReadWindow ) break;
				if ( sibling == key || !desired.ContainsKey( sibling ) || active.ContainsKey( sibling ) || pendingPlacements.ContainsKey( sibling ) ) continue;
				var placement = loaded[sibling.Map][sibling.Index];
				if ( ModelAsset( placement ) is not { } asset || asset.SourceEntry.Kind != Kind.DictionaryModel ||
					asset.SourceEntry.File != file || upcoming.ContainsKey( asset ) ||
					HasPendingModel( asset ) || TryGetModel( asset, placement, out _ ) ) continue;
				Add( asset, placement );
			}
		}
		else if ( dictionaryDemand.TryGetValue( file, out var members ) )
		{
			foreach ( var (asset, placement) in members )
			{
				if ( upcoming.Count >= ModelReadWindow - 2 ) break;
			if ( upcoming.ContainsKey( asset ) || HasPendingModel( asset ) ||
					TryGetModel( asset, placement, out _ ) ) continue;
				Add( asset, placement );
			}
		}
		if ( start is not null ) host.StartDictionaryModels( start );
	}
	long loadStarted;
	protected long LoadStarted => loadStarted;
	protected virtual void OnAdded( WorldArea map, int index, WorldEntity entity, GameObject obj ) { }
	protected virtual void OnRemoved( WorldArea map, int index ) { }
	HashSet<WorldArea> wanted = new();
	readonly PriorityQueue<WorldArea, (int Rank, float Distance, uint File)> missingMaps = new();
	protected void RequireLinkedMap( WorldArea map )
	{
		if ( wanted.Add( map ) ) missingMaps.Enqueue( map, MapReadPriority( map ) );
	}
	readonly List<(WorldArea Map, Task<MapRecords> Read)> mapReads = new( 4 );
	readonly Dictionary<WorldArea, (int Failures, long RetryAt)> mapReadFailures = new();
	const long NoMapRetry = long.MaxValue;
	int MapReadWindow => PipelineModelReads ? 4 : 1;
	bool MapRetryDue => mapReadFailures.Values.Any( failure => failure.RetryAt != 0 && failure.RetryAt <= Environment.TickCount64 );
	protected readonly FocusSet last = new();
	readonly Dictionary<WorldArea, WorldEntity[]> tunnelMaps = new();
	IReadOnlyList<Vector3> tunnelFocus = [];
	readonly HashSet<WorldEntity> requestedTunnels = new();
	protected virtual float TunnelApproachMetres => 0;

	bool IsTunnelInRange( WorldEntity entity )
	{
		foreach ( var position in tunnelFocus )
		{
			var local = entity.Transform.PointToLocal( position * PacketReader.UnitsPerMetre );
			foreach ( var room in entity.TunnelRooms )
				if ( room.Grow( TunnelApproachMetres * PacketReader.UnitsPerMetre ).Contains( local ) ) return true;
		}
		return false;
	}

	bool UpdateTunnelDemand()
	{
		bool changed = false;
		foreach ( var entries in tunnelMaps.Values )
		foreach ( var entity in entries )
			changed |= IsTunnelInRange( entity ) ? requestedTunnels.Add( entity ) : requestedTunnels.Remove( entity );
		return changed;
	}
	protected GtaMount Mount => host;
	protected bool CoverageQueued => queue.TryPeek( out _, out var priority ) && priority.Rank <= 0;
	protected bool NearbyCoveragePending => (queue.TryPeek( out _, out var priority ) && priority.Rank < 0) ||
		pendingPlacements.Keys.Any( key => RequestPriority( key.Item1, key.Item2 ) < 0 );
	protected bool StreamsPending => mapReads.Count > 0 || missingMaps.Count > 0 || CoverageQueued || pendingPlacements.Count > 0 ||
		mapReadFailures.Values.Any( failure => failure.RetryAt is > 0 and < NoMapRetry );

	protected IEnumerable<(WorldArea Map, string State)> UnloadedMaps()
	{
		foreach ( var map in wanted )
		{
			if ( loaded.ContainsKey( map ) ) continue;
			yield return (map, MapRecordState( map ));
		}
	}

	protected string MapRecordState( WorldArea map )
	{
		if ( loaded.ContainsKey( map ) ) return "records loaded";
		if ( !wanted.Contains( map ) ) return "not requested";
		var failure = mapReadFailures.GetValueOrDefault( map );
		return failure.RetryAt == NoMapRetry ? $"read failed after {failure.Failures} attempts"
			: failure.RetryAt > 0 ? $"waiting to retry read after {failure.Failures} attempts"
			: mapReads.Exists( read => read.Map == map ) ? "reading map records" : "queued for map read";
	}

	protected string UnreadyPlacementState( (WorldArea, int) key, bool includeReadyTime = true )
	{
		if ( active.TryGetValue( key, out var obj ) ) return obj.IsValid() ? "active without a resident LOD" : "activation produced no object";
		if ( pendingPlacements.TryGetValue( key, out var placement ) )
		{
			if ( placement.Prefab is { } prefab ) return prefab.IsCompleted ? "prefab ready for activation" : "preparing prefab";
			if ( !placement.Packet.IsCompleted ) return "reading model";
			if ( !placement.Packet.IsCompletedSuccessfully ) return "model read failed";
			if ( !placement.Ready ) return "reading preview textures";
			if ( !includeReadyTime ) return "ready for activation";
			double waitMs = placement.ReadySince == 0 ? 0 : System.Diagnostics.Stopwatch.GetElapsedTime( placement.ReadySince ).TotalMilliseconds;
			return $"ready for activation for {waitMs:F0} ms ({(publicationDeferred ? "render output busy at last update" : "waiting for placement scheduling")})";
		}
		return !desired.ContainsKey( key ) ? "not requested" : WaitsForPlacementCoverage( key ) ? "waiting for structural siblings" : "queued for model or prefab";
	}

	internal void CollectUnfinishedDemand( string subsystem, Dictionary<string, string> issues )
	{
		foreach ( var (map, state) in UnloadedMaps() )
			issues[$"{subsystem}:map:{map.File:X8}"] = $"{subsystem}: {Mount.MapNames.GetValueOrDefault( map.File, "unknown YMAP" )} ({map.File:X8}): {state}.";

		foreach ( var group in desired.Keys.Where( key => !active.TryGetValue( key, out var obj ) || PipelineModelReads && !obj.IsValid() )
			.GroupBy( key => (Map: key.Item1, State: UnreadyPlacementState( key, includeReadyTime: false )) ) )
		{
			string examples = string.Join( ", ", group.Take( 4 ).Select( key => $"{key.Item2} {loaded[key.Item1][key.Item2].ModelPath}" ) );
			var (map, state) = group.Key;
			issues[$"{subsystem}:placement:{map.File:X8}:{state}"] =
				$"{subsystem}: {Mount.MapNames.GetValueOrDefault( map.File, "unknown YMAP" )} ({map.File:X8}): {group.Count()} placements {state}. Examples: {examples}.";
		}
	}

	internal string MapProgress => $"{loaded.Count:N0} / {wanted.Count:N0}";
	internal string PlacementProgress => $"{active.Count:N0} / {desired.Count:N0}";
	internal int ActiveCount => active.Count;
	internal int MapReads => mapReads.Count;
	protected bool DiscoveringMaps => mapReads.Count != 0 || missingMaps.Count != 0;
	internal int QueuedCount => queue.Count;
	internal int PreparingCount => pendingPlacements.Count;
	internal int RetiringCount => retiring.Count;

	internal (int Wanted, int Active, int Preparing) GetInteriorCounts()
	{
		int wanted = 0, instances = 0, preparing = 0;
		foreach ( var key in desired.Keys )
			if ( IsInterior( key ) ) wanted++;
		foreach ( var (key, obj) in active )
			if ( obj.IsValid() && IsInterior( key ) ) instances++;
		foreach ( var key in pendingPlacements.Keys )
			if ( IsInterior( key ) ) preparing++;
		return (wanted, instances, preparing);
	}

	bool IsInterior( (WorldArea Map, int Index) key ) =>
		loaded.TryGetValue( key.Map, out var entities ) && entities[key.Index].IsInterior;

	WorldCatalog placementCatalog;
	public virtual void Update( WorldCatalog catalog, IReadOnlyList<Vector3> positions )
	{
		tunnelFocus = positions;
		bool moved = last.UpdateQuery( positions, QueryStep );
		moved |= UpdateTunnelDemand();
		moved |= !ReferenceEquals( placementCatalog, catalog );
		placementCatalog = catalog;
		var selection = Selection;
		moved |= selection != appliedSelection || RequiredOnly != appliedCap || MapQueryChanged;
		appliedCap = RequiredOnly;
		appliedSelection = selection;
		if ( moved )
		{
			wanted = QueryMaps( catalog, selection.Radius );
			foreach ( var map in loaded.Keys.Where( x => !wanted.Contains( x ) ).ToArray() )
			{
				cache.Release( map.File );
				MapRemoved( map );
				if ( tunnelMaps.Remove( map, out var tunnels ) )
					foreach ( var tunnel in tunnels ) requestedTunnels.Remove( tunnel );
				loaded.Remove( map );
			}
			for ( int i = mapReads.Count - 1; i >= 0; i-- )
			{
				var map = mapReads[i].Map;
				if ( wanted.Contains( map ) ) continue;
				cache.Release( map.File );
				mapReads.RemoveAt( i );
			}
			foreach ( var map in mapReadFailures.Keys )
				if ( !wanted.Contains( map ) ) mapReadFailures.Remove( map );
			missingMaps.Clear();
			foreach ( var map in wanted )
				if ( !loaded.ContainsKey( map ) && !mapReads.Exists( read => read.Map == map )
					&& mapReadFailures.GetValueOrDefault( map ).RetryAt == 0 )
					missingMaps.Enqueue( map, MapReadPriority( map ) );
			RebuildQueue();
			foreach ( var (asset, model) in upcoming )
			{
				if ( wantedUpcoming.Contains( asset ) || (model.Speculative && KeepPrefetchedModel( model.Entity )) ) continue;
				model.Release();
				upcoming.Remove( asset );
			}
			wantedUpcoming.Clear();
			foreach ( var (key, stale) in pendingPlacements )
			{
				if ( desired.ContainsKey( key ) ) continue;
				pendingPlacements.Remove( key );
				stale.Release();
			}
		}
		QueueInteriorRetries();
		bool receivedMap = ApplyReadyMaps();
		if ( receivedMap && mapReads.Count == 0 && missingMaps.Count == 0 && queue.Count > desired.Count ) RankPending();
		if ( receivedMap ) RestoreDemandedPrefabs();
		DrainRetirements( 4 );
		var start = System.Diagnostics.Stopwatch.GetTimestamp();
		StartUpcoming();
		PrefetchModels();
		if ( PrefetchUpcomingTextures ) WarmUpcomingTextures( start );
		if ( PipelineModelReads )
		{
			foreach ( var (key, placement) in pendingPlacements )
			{
				placement.ObserveReadiness();
				if ( !placement.DecalsPrefetched && placement.Packet?.IsCompletedSuccessfully == true )
					PrefetchPlacementDecals( key, placement );
			}
			publicationDeferred = MountRendering.ShouldDeferFrameOutput;
			PublicationChecks++;
			if ( publicationDeferred )
			{
				PublicationDeferrals++;
				return;
			}
		}

		double budgetMs = PlacementWorkBudgetMs;
		try
		{
			AdvanceReadyPlacements( start, budgetMs );
		}
		finally
		{
			foreach ( var (key, priority) in waitingForSharedModel ) queue.Enqueue( key, priority );
			waitingForSharedModel.Clear();
		}
	}

	void WarmUpcomingTextures( long start )
	{
		foreach ( var (asset, model) in upcoming )
		{
			if ( model.Textures is not null || !model.Packet.IsCompletedSuccessfully ) continue;
			using var stage = new StreamMeasurements.Stage( "texture.prefetch_queue" );
			model.Textures = new();
			try { QueueInitialTextures( asset, model.Packet.Result, model.Entity, model.Textures ); }
			catch ( Exception ex )
			{
				if ( model.Packet.Result.Packet is { } packet ) packet.BaseStream.Position = 0;
				WorldSession.StreamingLog.Warning( ex );
			}
			if ( System.Diagnostics.Stopwatch.GetElapsedTime( start ).TotalMilliseconds >= 1 ) break;
		}
	}

	void AdvanceReadyPlacements( long start, double budgetMs )
	{
		foreach ( var (key, placement) in pendingPlacements )
		{
			if ( !WaitsForPlacementCoverage( key ) ) continue;
			pendingPlacements.Remove( key );
			placement.Release();
			waitingForSharedModel.Add( (key, PlacementPriority( key.Item1, key.Item2, desired[key] )) );
		}
		for ( int i = 0; i < (PipelineModelReads ? 64 : 8); i++ )
		{
			if ( queue.Count == 0 && pendingPlacements.Count == 0 )
			{
				foreach ( var (asset, model) in upcoming )
				{
					if ( model.Speculative ) continue;
					model.Release();
					upcoming.Remove( asset );
				}
				break;
			}
			bool hasReady = false;
			(WorldArea, int) ready = default;
			(int Rank, float ViewCost, float Distance, uint File, int Index) best = default;
			foreach ( var (key, placement) in pendingPlacements )
			{
				if ( !placement.Ready ) continue;
				var priority = PlacementPriority( key.Item1, key.Item2, desired[key] );
				if ( hasReady && priority.CompareTo( best ) >= 0 ) continue;
				hasReady = true;
				ready = key;
				best = priority;
			}
			if ( queue.TryPeek( out _, out var queued ) && pendingPlacements.Count < ReadLimit( queued.Rank ) &&
				(!hasReady || queued.Rank < best.Rank) ) ActivateNext();
			else if ( hasReady ) AdvancePlacement( ready, pendingPlacements[ready] );
			else break;
			if ( System.Diagnostics.Stopwatch.GetElapsedTime( start ).TotalMilliseconds >= budgetMs ) break;
		}
	}

	(int Rank, float Distance, uint File) MapReadPriority( WorldArea map ) => (MapRequestRank( map ), MapRequestDistance( map ), map.File);

	protected void RankMissingMaps()
	{
		if ( missingMaps.Count < 2 ) return;
		var pending = missingMaps.UnorderedItems.Select( item => item.Element ).ToArray();
		missingMaps.Clear();
		foreach ( var map in pending )
			missingMaps.Enqueue( map, MapReadPriority( map ) );
	}

	bool ApplyReadyMaps()
	{
		bool receivedMap = false;
		int window = MapReadWindow;
		long start = System.Diagnostics.Stopwatch.GetTimestamp();
		if ( mapReads.Count < window && MapRetryDue )
		{
			long now = Environment.TickCount64;
			foreach ( var (map, failure) in mapReadFailures )
			{
				if ( failure.RetryAt == 0 || failure.RetryAt > now ) continue;
				mapReadFailures[map] = (failure.Failures, 0);
				missingMaps.Enqueue( map, MapReadPriority( map ) );
			}
		}
		for ( int applied = 0; applied <= window; applied++ )
		{
			while ( mapReads.Count < window && missingMaps.TryDequeue( out var area, out _ ) )
				mapReads.Add( (area, cache.Acquire( area.File )) );

			if ( applied == window || (receivedMap && System.Diagnostics.Stopwatch.GetElapsedTime( start ).TotalMilliseconds >= 1) ) break;

			int best = -1;
			(int Rank, float Distance, uint File) priority = default;
			for ( int i = 0; i < mapReads.Count; i++ )
			{
				var (map, read) = mapReads[i];
				if ( !read.IsCompleted ) continue;
				var candidate = MapReadPriority( map );
				if ( best >= 0 && candidate.CompareTo( priority ) >= 0 ) continue;
				best = i;
				priority = candidate;
			}
			if ( best < 0 ) break;

			var (ready, completed) = mapReads[best];
			mapReads.RemoveAt( best );
			if ( !completed.IsCompletedSuccessfully )
			{
				RecordMapReadFailure( ready, completed );
				continue;
			}
			mapReadFailures.Remove( ready );
			var records = completed.Result;
			loaded[ready] = records.Entities;
			var tunnels = records.Entities.Where( entity => entity.TunnelRooms is { Length: > 0 } ).ToArray();
			if ( tunnels.Length > 0 )
			{
				tunnelMaps.Add( ready, tunnels );
				foreach ( var tunnel in tunnels )
					if ( IsTunnelInRange( tunnel ) ) requestedTunnels.Add( tunnel );
			}
			receivedMap = true;
			MapLoaded( ready, records );
			SelectMap( ready, resolvePendingLinks: true );
		}
		return receivedMap;
	}

	void RecordMapReadFailure( WorldArea map, Task<MapRecords> completed )
	{
		cache.Release( map.File );
		var error = completed.Exception?.GetBaseException();
		int failures = mapReadFailures.GetValueOrDefault( map ).Failures + 1;
		bool retry = failures < 3 && (completed.IsCanceled || error is IOException && error is not InvalidDataException);
		long retryAt = retry ? Environment.TickCount64 + 100L * failures : NoMapRetry;
		mapReadFailures[map] = (failures, retryAt);
		if ( !retry )
			WorldSession.StreamingLog.Warning( $"GTA map {map.File:X8} read failed: {error?.Message ?? "Canceled."}" );
	}

	void AdvancePlacement( (WorldArea, int) key, PendingPlacement placement )
	{
		var entity = loaded[key.Item1][key.Item2];
		if ( placement.Prefab is { } prefab )
		{
			pendingPlacements.Remove( key );
			loadStarted = placement.Started;
			if ( prefab.IsFaulted ) WorldSession.StreamingLog.Warning( prefab.Exception );
			FinishPrefab( key, entity, prefab.IsCompletedSuccessfully ? prefab.Result as PrefabFile : null );
			return;
		}
		try
		{
			if ( !placement.Packet.IsCompletedSuccessfully )
			{
				WorldSession.StreamingLog.Warning( placement.Packet.Exception );
				pendingPlacements.Remove( key );
				placement.Release();
				Finish( key, entity, null, placement.Packet.IsCanceled ? "model_read_canceled" : "model_read_failed" );
				return;
			}
			placement.Textures ??= new();
			if ( !placement.DecalsPrefetched ) PrefetchPlacementDecals( key, placement );
			if ( !placement.TexturesQueued )
			{
				QueueInitialTextures( placement.Asset, placement.Packet.Result, entity, placement.Textures );
				placement.TexturesQueued = true;
			}
			if ( placement.Textures.TryPeek( out var head ) && head.Read.IsCompleted )
			{
				placement.Textures.Dequeue();
				if ( head.Read.IsCompletedSuccessfully )
				{
					using var packet = head.Read.Result;
					if ( !head.Asset.HasStreamingTexture ) head.Asset.UploadStage( packet, InitialTextureLimit );
				}
				else WorldSession.StreamingLog.Warning( head.Read.Exception );
			}
			if ( placement.Textures.Count > 0 ) return;

			loadStarted = placement.Started;
			var model = TryGetModel( placement.Asset, entity, out var cached )
				? cached : Complete( placement.Asset, placement.Packet.Result, entity );
			Finish( key, entity, ActivateModel( model, entity, new( key.Item1.Name, key.Item2 ) ) );
			pendingPlacements.Remove( key );
			placement.Release();
		}
		catch
		{
			if ( PipelineModelReads && LodEvents.Enabled ) RecordLodEvent( key.Item1, key.Item2, entity, "model_publish_exception" );
			pendingPlacements.Remove( key );
			placement.Release();
			throw;
		}
	}

	void ActivateNext()
	{
		if ( !queue.TryDequeue( out var key, out var priority ) ) return;
		if ( active.ContainsKey( key ) || pendingPlacements.ContainsKey( key ) || !desired.TryGetValue( key, out var distance ) || distance != priority.Distance ) return;
		int rank = RequestPriority( key.Item1, key.Item2 );
		if ( rank != priority.Rank )
		{
			queue.Enqueue( key, PlacementPriority( key.Item1, key.Item2, distance ) );
			return;
		}
		var entity = loaded[key.Item1][key.Item2];
		if ( WaitsForPlacementCoverage( key ) || (entity.IsInterior && WaitsForExterior( key.Item1, entity )) )
		{
			waitingForSharedModel.Add( (key, priority) );
			return;
		}
		loadStarted = StartLoad();
		if ( ModelAsset( entity ) is { } asset )
		{
			if ( TryGetModel( asset, entity, out var model ) )
			{
				if ( upcoming.Remove( asset, out var unused ) ) unused.Release();
				if ( PipelineModelReads && LodEvents.Enabled ) RecordLodEvent( key.Item1, key.Item2, entity, "started_cached" );
				Finish( key, entity, ActivateModel( model, entity, new( key.Item1.Name, key.Item2 ) ) );
			}
			else
			{
				if ( PipelineModelReads && asset.SourceEntry.Kind == Kind.DictionaryModel && !upcoming.ContainsKey( asset ) )
				{
					if ( HasPendingModel( asset ) )
					{
						using var profile = SharedModelWaitScope.Start();
						waitingForSharedModel.Add( (key, priority) );
						return;
					}
					StartDictionary( asset, key, entity, priority.Rank < 0 );
				}
				upcoming.Remove( asset, out var modelRead );
				var (read, cancellation) = modelRead is null
					? QueuePlacementRead( asset, ReadPhysicsPacket( entity ) )
					: (modelRead.Packet, modelRead.Cancellation);
				pendingPlacements.Add( key, new( asset, read, modelRead?.Textures, loadStarted, cancellation ) );
				if ( PipelineModelReads && LodEvents.Enabled ) RecordLodEvent( key.Item1, key.Item2, entity, "started_model" );
			}
			return;
		}
		var path = host.FindPrefabPath( entity.Hash );
		if ( PipelineModelReads && LodEvents.Enabled ) RecordLodEvent( key.Item1, key.Item2, entity, "started_prefab" );
		if ( path is null )
		{
			Finish( key, entity, null, "missing_asset" );
			return;
		}

		#if GTAV_STOCK_ENGINE
		if ( ResourceLibrary.TryGet<PrefabFile>( path, out var cachedPrefab ) && cachedPrefab.IsValid && !cachedPrefab.IsError )
#else
		if ( ResourceLibrary.TryGet<PrefabFile>( path, out var cachedPrefab ) && !cachedPrefab.IsPromise )
#endif
			FinishPrefab( key, entity, cachedPrefab );
		else
			pendingPlacements.Add( key, new( null, null, null, loadStarted, null ) { Prefab = LoadMountedPrefab( path ) } );
	}

	static async Task<object> LoadMountedPrefab( string path ) => await ResourceLibrary.LoadAsync<PrefabFile>( path );

	void FinishPrefab( (WorldArea, int) key, WorldEntity entity, PrefabFile prefab )
	{
		if ( prefab is { IsValid: true, IsError: false } )
		{
			using var profile = PrefabActivationScope.Start();
			interiorRetries.Remove( key );
			Finish( key, entity, Activate( prefab, entity, regions.GetGroup( entity.Transform.Position, "Placements" ), key ) );
			return;
		}
		Finish( key, entity, null, "prefab_failed" );
		if ( entity.IsInterior && PipelineModelReads )
		{
			int attempts = interiorRetries.GetValueOrDefault( key ).Attempts + 1;
			interiorRetries[key] = (attempts, attempts < 3 ? Environment.TickCount64 + 500L * attempts : long.MaxValue);
		}
	}

	void QueueInteriorRetries()
	{
		if ( !InteriorRetryDue ) return;
		var now = Environment.TickCount64;
		foreach ( var (key, retry) in interiorRetries.ToArray() )
		{
			if ( retry.Due > now ) continue;
			interiorRetries[key] = (retry.Attempts, long.MaxValue);
			if ( !desired.TryGetValue( key, out var distance ) ) continue;
			active.Remove( key );
			queue.Enqueue( key, PlacementPriority( key.Item1, key.Item2, distance ) );
		}
	}

	sealed class PendingPlacement( AssetLoader asset, Task<PreparedModelData> packet, Queue<(AssetLoader Asset, Task<BinaryReader> Read)> textures, long started, CancellationTokenSource cancellation )
	{
		internal readonly AssetLoader Asset = asset;
		internal readonly Task<PreparedModelData> Packet = packet;
		internal Task<object> Prefab { get; init; }
		internal readonly long Started = started;
		internal Queue<(AssetLoader Asset, Task<BinaryReader> Read)> Textures = textures;
		internal bool TexturesQueued = textures is not null;
		internal bool DecalsPrefetched;
		internal bool Ready => Prefab?.IsCompleted ?? (Packet.IsCompleted && (Textures is null || !Textures.TryPeek( out var head ) || head.Read.IsCompleted));
		internal long ReadySince { get; private set; }

		internal void ObserveReadiness()
		{
			if ( !Ready ) ReadySince = 0;
			else if ( ReadySince == 0 ) ReadySince = System.Diagnostics.Stopwatch.GetTimestamp();
		}

		internal void Release()
		{
			if ( Prefab is { } prefab )
			{
				_ = prefab.ContinueWith( task => _ = task.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default );
				return;
			}
			CancelQueuedRead( Packet, cancellation );
			ReleaseRead( Packet );
			if ( Textures is not null )
				while ( Textures.TryDequeue( out var texture ) ) ReleaseRead( texture.Read );
		}
	}

	[System.Diagnostics.CodeAnalysis.SuppressMessage( "Reliability", "CA2000", Justification = "The placement request owns and disposes the returned cancellation source." )]
	static (Task<PreparedModelData> Packet, CancellationTokenSource Cancellation) QueuePlacementRead( AssetLoader asset, bool physics )
	{
		var cancellation = new CancellationTokenSource();
		return (Task.Run( () => physics ? new PreparedModelData( asset.ReadPhysics() ) : asset.ReadModel(), cancellation.Token ), cancellation);
	}

	int PlacementReadWindow => PipelineModelReads ? ModelReadWindow : 1;
	int ReadLimit( int rank ) => PipelineModelReads && rank >= 0 ? ModelReadWindow - 2 : PlacementReadWindow;
	bool publicationDeferred;
	internal long PublicationChecks { get; private set; }
	internal long PublicationDeferrals { get; private set; }
	readonly Dictionary<(WorldArea, int), PendingPlacement> pendingPlacements = new();

	void QueueInitialTextures( AssetLoader asset, PreparedModelData packet, WorldEntity entity, Queue<(AssetLoader, Task<BinaryReader>)> reads )
	{
		if ( GetTextures( asset, packet, entity ) is { } textures )
			host.Textures.ReadMany( textures, reads );
	}
	protected virtual Queue<AssetLoader> GetTextures( AssetLoader asset, PreparedModelData packet, WorldEntity entity ) => null;
	protected virtual Queue<AssetLoader> GetEarlyDecalTextures( WorldArea map, WorldEntity entity, AssetLoader asset, PreparedModelData packet ) => null;
	static readonly ProfileScope RoadDecalPrefetchScope = new( "GtaV.World.RoadDecalPrefetch" );

	void PrefetchPlacementDecals( (WorldArea, int) key, PendingPlacement placement )
	{
		placement.DecalsPrefetched = true;
		Queue<(AssetLoader, Task<BinaryReader>)> reads = null;
		try
		{
			if ( GetEarlyDecalTextures( key.Item1, loaded[key.Item1][key.Item2], placement.Asset, placement.Packet.Result ) is { Count: > 0 } decals )
			{
				using var profile = RoadDecalPrefetchScope.Start();
				reads = new();
				host.Textures.ReadMany( decals, reads, roadPriority: true );
			}
		}
		catch ( Exception ex )
		{
			if ( placement.Packet.Result.Packet is { } packet ) packet.BaseStream.Position = 0;
			WorldSession.StreamingLog.Warning( ex );
		}
		finally
		{
			if ( reads is not null )
				foreach ( var (_, read) in reads ) ReleaseRead( read );
		}
	}

	protected readonly Dictionary<(WorldArea, int), float> desired = new();

	void Finish( (WorldArea, int) key, WorldEntity e, GameObject obj, string failure = "activation_failed" )
	{
		if ( PipelineModelReads && LodEvents.Enabled ) RecordLodEvent( key.Item1, key.Item2, e, obj.IsValid() ? "activated" : failure );
		if ( obj.IsValid() ) obj.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		if ( obj.IsValid() )
		{
			GtaFlagTags.AddPlacement( obj, e.Flags, e.ArchetypeMask );
			GtaFlagTags.AddArchetype( obj, e.ArchetypeMask );
		}
		if ( e.IsInterior && obj.IsValid() && obj.GetComponent<GtaInteriorVisibility>() is { } interior )
			interior.EnabledSets.AddRange( e.DefaultInteriorSets ?? [] );
		active[key] = obj;
		if ( obj.IsValid() ) OnAdded( key.Item1, key.Item2, e, obj );
	}

	protected virtual int MapRequestRank( WorldArea map ) => 0;
	protected virtual int RequestPriority( WorldArea map, int index ) => 0;
	protected virtual IEnumerable<(WorldArea Map, int Index)> CoverageReadGroup( (WorldArea Map, int Index) key ) => [];
	protected virtual bool WaitsForPlacementCoverage( (WorldArea Map, int Index) key ) => false;
	protected virtual bool WaitsForExterior( WorldArea map, WorldEntity interior ) => false;
	protected virtual float ViewCost( WorldEntity entity, float distance ) => distance;
	(int Rank, float ViewCost, float Distance, uint File, int Index) PlacementPriority( WorldArea map, int index, float distance )
		=> (RequestPriority( map, index ), ViewCost( loaded[map][index], distance ), distance, map.File, index);

	protected void Request( WorldArea map, int index, float distance, bool promoted = false )
	{
		var key = (map, index);
		var entity = loaded[map][index];
		if ( !Eligible( entity ) || (entity.TunnelRooms is { Length: > 0 } && !requestedTunnels.Contains( entity )) ) return;
		if ( desired.TryGetValue( key, out var previous ) )
		{
			if ( previous <= distance && !promoted ) return;
			if ( promoted ) distance = Math.Min( previous, distance );
		}
		desired[key] = distance;
		if ( PipelineModelReads && LodEvents.Enabled && lodCaptureDemand.TryAdd( key, entity ) )
			RecordLodEvent( map, index, entity, "requested" );
		if ( active.ContainsKey( key ) ) return;
		if ( PipelineModelReads && ModelAsset( entity ) is { } asset )
		{
			if ( asset.SourceEntry.Kind == Kind.DictionaryModel )
			{
				uint file = asset.SourceEntry.File;
				if ( !dictionaryDemand.TryGetValue( file, out var members ) )
				{
					if ( !spareDictionaryDemand.TryPop( out members ) ) members = new();
					dictionaryDemand.Add( file, members );
				}
				if ( members.TryAdd( asset, entity ) && upcoming.Count < ModelReadWindow - 2 &&
					dictionaryReads.TryGetValue( file, out var read ) && !read.IsClosed &&
					!upcoming.ContainsKey( asset ) && !HasPendingModel( asset ) && !TryGetModel( asset, entity, out _ ) )
				{
					var member = new DictionaryModelRead.Member( asset.SourceEntry );
					if ( read.TryAdd( member ) ) upcoming.Add( asset, new( member.Completion.Task, entity ) );
				}
			}
			if ( rebuilding && upcoming.ContainsKey( asset ) ) wantedUpcoming.Add( asset );
		}
		if ( !rebuilding )
			queue.Enqueue( key, PlacementPriority( map, index, distance ) );
	}

	protected virtual bool MapQueryChanged => false;
	protected virtual float MapRequestDistance( WorldArea map ) => last.DistanceSquared( map.Entities );
	protected virtual bool IsDirectMap( WorldArea map ) => true;
	protected virtual bool HasPriorityPlacements( WorldArea map ) => false;
	protected virtual bool PrioritizesDirectPlacement( WorldArea map, WorldEntity entity ) => false;

	protected virtual HashSet<WorldArea> QueryMaps( WorldCatalog catalog, float radius ) => last.Query( catalog.Maps, radius );

	static float DistanceLimit( float distance, float radius, float scale ) =>
		distance > 0 ? Math.Min( radius, distance * scale ) : radius;

	const int PlacementsPerBlock = 32;
	readonly record struct PlacementBlock( BBox Bounds, float MaxDistance, bool HasTunnel );
	static readonly ConditionalWeakTable<WorldEntity[], PlacementBlock[]> PlacementBlocks = new();

	static PlacementBlock[] IndexPlacements( WorldEntity[] entities )
	{
		var blocks = new PlacementBlock[(entities.Length + PlacementsPerBlock - 1) / PlacementsPerBlock];
		for ( int b = 0; b < blocks.Length; b++ )
		{
			int first = b * PlacementsPerBlock;
			var point = entities[first].Transform.Position / PacketReader.UnitsPerMetre;
			var bounds = new BBox( point, point );
			float max = 0;
			bool hasTunnel = false;
			for ( int j = first; j < Math.Min( first + PlacementsPerBlock, entities.Length ); j++ )
			{
				ref readonly var entity = ref entities[j];
				bounds = bounds.AddPoint( entity.Transform.Position / PacketReader.UnitsPerMetre );
				max = entity.Distance > 0 ? Math.Max( max, entity.Distance ) : float.PositiveInfinity;
				hasTunnel |= entity.TunnelRooms is { Length: > 0 };
			}
			blocks[b] = new( bounds, max, hasTunnel );
		}
		return blocks;
	}

	void SelectMap( WorldArea map, bool resolvePendingLinks = false )
	{
		bool direct = IsDirectMap( map );
		bool hasPriorityPlacements = HasPriorityPlacements( map );
		if ( !direct && !resolvePendingLinks ) return;

		var entities = loaded[map];
		var blocks = !resolvePendingLinks && !hasPriorityPlacements && entities.Length >= PlacementsPerBlock
			? PlacementBlocks.GetValue( entities, IndexPlacements ) : null;
		for ( int i = 0; i < entities.Length; i++ )
		{
			if ( blocks is not null && i % PlacementsPerBlock == 0 )
			{
				var block = blocks[i / PlacementsPerBlock];
				float range = DistanceLimit( block.MaxDistance, appliedSelection.Radius, appliedSelection.Scale );
				if ( !block.HasTunnel && last.DistanceSquared( block.Bounds ) > range * range )
				{
					i += PlacementsPerBlock - 1;
					continue;
				}
			}
			if ( resolvePendingLinks ) ResolveLinks( map, i );
			var e = entities[i];
			if ( !direct || !Eligible( e ) ) continue;
			bool priorityPlacement = hasPriorityPlacements && PrioritizesDirectPlacement( map, e );
			float d = last.DistanceSquared( e.Transform.Position / PacketReader.UnitsPerMetre );
			if ( e.TunnelRooms is { Length: > 0 } )
			{
				if ( requestedTunnels.Contains( e ) ) Request( map, i, d );
				continue;
			}
			float limit = DistanceLimit( e.Distance, appliedSelection.Radius, appliedSelection.Scale );
			if ( !priorityPlacement && (d > limit * limit || !InRange( e, d / (appliedSelection.Scale * appliedSelection.Scale) )) ) continue;
			Request( map, i, d );
			IncludeRelated( map, i, d );
		}
	}

	bool rebuilding;

	protected void RankPending()
	{
		queue.Clear();
		foreach ( var (key, distance) in desired )
			if ( !active.ContainsKey( key ) && !pendingPlacements.ContainsKey( key ) )
				queue.Enqueue( key, PlacementPriority( key.Item1, key.Item2, distance ) );
	}

	void RebuildQueue()
	{
		using var profile = RebuildPlacementDemandScope.Start();
		wantedUpcoming.Clear();
		queue.Clear();
		desired.Clear();
		foreach ( var members in dictionaryDemand.Values )
		{
			if ( spareDictionaryDemand.Count >= 128 ) break;
			if ( members.EnsureCapacity( 0 ) > 128 ) continue;
			members.Clear();
			spareDictionaryDemand.Push( members );
		}
		dictionaryDemand.Clear();
		ResetGroups();
		rebuilding = true;
		try
		{
			foreach ( var map in loaded.Keys ) SelectMap( map );
		}
		finally
		{
			rebuilding = false;
		}
		RestoreDemandedPrefabs();
		RankPending();
		foreach ( var (key, entity) in lodCaptureDemand )
		{
			if ( desired.ContainsKey( key ) ) continue;
			lodCaptureDemand.Remove( key );
			if ( LodEvents.Enabled ) RecordLodEvent( key.Item1, key.Item2, entity, "demand_ended" );
		}
		foreach ( var (key, old) in active )
		{
			if ( desired.ContainsKey( key ) ) continue;
			OnRemoved( key.Item1, key.Item2 );
			if ( old is not null ) Retire( old );
			active.Remove( key );
		}
		foreach ( var key in interiorRetries.Keys )
			if ( !desired.ContainsKey( key ) ) interiorRetries.Remove( key );
	}

	public virtual void Dispose()
	{
		foreach ( var obj in active.Values ) if ( obj.IsValid() ) Retire( obj );
		DrainRetirements( int.MaxValue );
		foreach ( var map in loaded.Keys ) cache.Release( map.File );
		foreach ( var read in mapReads ) cache.Release( read.Map.File );
		mapReads.Clear();
		mapReadFailures.Clear();
		missingMaps.Clear();
		ClearUpcoming();
		dictionaryReads.Clear();
		dictionaryDemand.Clear();
		foreach ( var placement in pendingPlacements.Values ) placement.Release();
		pendingPlacements.Clear();
		loaded.Clear();
		tunnelMaps.Clear();
		requestedTunnels.Clear();
		active.Clear();
		interiorRetries.Clear();
		modelAssets.Clear();
		queue.Clear();
	}
}

internal sealed partial class RenderStreamSystem( GtaMount host, PlacementCache cache, GameObject root, PlacementHierarchy placements, WorldRegions regions ) : PlacementStream( host, cache, root, float.PositiveInfinity, regions )
{
	internal bool HasGeometry => active.Count > 0;
	internal bool NeedsCoverage => StreamsPending;
	internal bool PrioritizingArrival => ColdLodPriority && coldArrival;
	internal bool NeedsArrivalCoverage => coldArrival && (!HasGeometry || StreamsPending);

	[ConVar( "gtav_cold_lod_priority", Help = "Prioritize destination LOD coverage and defer movement prefetch for up to four seconds after arrival." )]
	internal static bool ColdLodPriority { get; set; }

	[ConVar( "gtav_defer_arrival_refinement", Help = "Defer high texture mips and decals for up to four seconds after arrival." )]
	internal static bool DeferArrivalRefinement { get; set; }

	[ConVar( "gtav_intermediate_lod_priority", Help = "Prioritize nearby intermediate LODs that can replace a visible coarse parent." )]
	internal static bool IntermediateLodPriority { get; set; }

	bool coldArrival;
	const double ArrivalPrioritySeconds = 4;
	long arrivalStarted;
	Vector3? lastArrivalView;

	internal int[][] SampleLodRegions( Vector3 worldPosition, Vector3 forward, List<string> visiblePlacements, ulong[] visibleSignatures )
	{
		var rows = new int[4 * 4 * 7][];
		for ( int i = 0; i < rows.Length; i++ ) rows[i] = new int[3];
		var origin = worldPosition / PacketReader.UnitsPerMetre;
		var right = Vector3.Cross( forward, Vector3.Up );
		foreach ( var (map, index) in desired.Keys )
		{
			var entity = loaded[map][index];
			if ( entity.Level is < 0 or > 6 || IsOptionalLodProp( entity ) ) continue;
			var offset = entity.Transform.Position / PacketReader.UnitsPerMetre - origin;
			float distance = offset.LengthSquared;
			int band = distance < 120 * 120 ? 0 : distance < 350 * 350 ? 1 : distance < 1000 * 1000 ? 2 : 3;
			float front = Vector3.Dot( offset, forward );
			float side = Vector3.Dot( offset, right );
			int sector = MathF.Abs( front ) >= MathF.Abs( side ) ? (front >= 0 ? 0 : 2) : (side >= 0 ? 1 : 3);
			int row = (band * 4 + sector) * 7 + entity.Level;
			var counts = rows[row];
			counts[0]++;
			if ( !active.TryGetValue( (map, index), out var obj ) || !obj.IsValid() ) continue;
			counts[1]++;
			if ( !placements.IsVisible( new( map.Name, index ), obj ) ) continue;
			counts[2]++;
			ulong id = ((ulong)map.Name << 32) | (uint)index;
			id = unchecked((id ^ (id >> 30)) * 0xBF58476D1CE4E5B9UL);
			id = unchecked((id ^ (id >> 27)) * 0x94D049BB133111EBUL);
			visibleSignatures[row] = unchecked(visibleSignatures[row] + (id ^ (id >> 31)));
			visiblePlacements?.Add( $"{row}/{map.Name:X8}/{index}" );
		}
		return rows;
	}

	internal (int Requested, int Activated, int Visible) GetNearbyBuildingDetailCounts()
	{
		int requested = 0, activated = 0, visible = 0;
		foreach ( var (map, index) in desired.Keys )
		{
			var entity = loaded[map][index];
			if ( !entity.IsStructural || entity.Level is not (0 or 5) || entity.ModelPath.Length == 0 ||
				last.DistanceSquared( entity.Transform.Position / PacketReader.UnitsPerMetre ) > NearDetailDistance * NearDetailDistance ) continue;
			requested++;
			if ( !active.TryGetValue( (map, index), out var obj ) || !obj.IsValid() ) continue;
			activated++;
			if ( placements.IsVisible( new( map.Name, index ), obj ) ) visible++;
		}
		return (requested, activated, visible);
	}
	internal bool LimitsCoverage => RequiredOnly;

	protected override bool PipelineModelReads => true;
	protected override bool PrefetchUpcomingTextures => !PrioritizingArrival;

	[ConVar( "gtav_render_stream_work_ms", Min = 0.25f, Max = 12f, Help = "Time budget for publishing GTA render placements per update, in milliseconds." )]
	internal static float RenderStreamWorkMs { get; set; } = 2f;

	protected override double PlacementWorkBudgetMs => float.IsFinite( RenderStreamWorkMs ) ? Math.Clamp( RenderStreamWorkMs, 0.25f, 12f ) : 2f;
	AreaIndex renderIndex, grassIndex;
	WorldCatalog indexedCatalog;
	readonly Dictionary<WorldArea, float?> submergedMaps = new();

	bool DeepMapIsDistant( WorldArea map )
	{
		if ( indexedCatalog is null || last.Count == 0 ) return false;
		if ( !submergedMaps.TryGetValue( map, out var level ) )
		{
			level = null;
			var bounds = map.Entities;
			foreach ( var region in indexedCatalog.Coast )
			{
				var water = region.Bounds;
				if ( bounds.Maxs.z + 12 >= water.Center.z || bounds.Mins.x < water.Mins.x ||
					bounds.Maxs.x > water.Maxs.x || bounds.Mins.y < water.Mins.y || bounds.Maxs.y > water.Maxs.y ) continue;
				level = water.Center.z;
				break;
			}
			submergedMaps.Add( map, level );
		}
		return level.HasValue && last[0].z > level.Value + 2 && last.DistanceSquared( map.Entities ) > 100 * 100;
	}
	float indexScale;
	Vector3 viewDirection, rankedDirection;

	internal void SetViewDirection( Vector3 forward ) => viewDirection = forward;
	bool ViewChanged => (viewDirection - rankedDirection).LengthSquared >= 0.03f;

	protected override float ViewCost( WorldEntity entity, float distance )
	{
		if ( last.Count == 0 ) return distance;
		var offset = entity.Transform.Position / PacketReader.UnitsPerMetre - last[0];
		float range = MathF.Max( 1f, offset.Length );
		float radius = MathF.Max( 0.25f, entity.RenderRadius );
		float alignment = Math.Clamp( Vector3.Dot( rankedDirection, offset / range ), -1f, 1f );
		return range / radius * (2f - alignment);
	}
	const float EnterFlightHeight = 65f;
	const float LeaveFlightHeight = 40f;

	bool airborne;
	long lastMovement;
	Vector3? movementAnchor, surfaceSample;
	Vector3? cameraSample, predictedFocus, queriedPrediction;
	Vector3 decalVelocity;
	long lastTextureMotion;
	bool refiningAtRest;
	bool ViewSettled => cameraSample.HasValue && Environment.TickCount64 - lastTextureMotion >= 550;
	long cameraSampleTime;
	HashSet<WorldArea> directMaps = new();
	readonly HashSet<WorldArea> linkedMaps = new();
	readonly Dictionary<LodEntityId, WorldArea[]> discoveredChildMaps = new();
	HashSet<WorldArea> predictedMaps = new();
	const float RoadLookaheadWidth = 24f;
	AreaIndex roadIndex;
	readonly HashSet<WorldArea> roadDemand = new();
	readonly HashSet<uint> roadParentMaps = new();
	Vector3 roadDemandOrigin, roadDemandAhead;
	Vector3 RoadAhead => (decalVelocity * 2.5f).ClampLength( 110f );
	protected override int InitialTextureLimit => decalVelocity.LengthSquared switch
	{
		>= 22f * 22f => 64,
		>= 8f * 8f => 128,
		_ => 256
	};
	protected override bool HasPriorityPlacements( WorldArea map ) => roadDemand.Contains( map );

	protected override bool PrioritizesDirectPlacement( WorldArea map, WorldEntity entity )
	{
		if ( entity.Level != 0 || entity.IsInterior || entity.RenderRadius <= 2.5f || IsOptionalLodProp( entity ) ||
			!roadDemand.Contains( map ) || !entity.IsStructural && !entity.ModelPath.Contains( "_rd", StringComparison.OrdinalIgnoreCase ) ) return false;
		var offset = entity.Transform.Position / PacketReader.UnitsPerMetre - roadDemandOrigin;
		float along = Math.Clamp( Vector3.Dot( offset, roadDemandAhead ) / MathF.Max( 1f, roadDemandAhead.LengthSquared ), 0f, 1f );
		float range = RoadLookaheadWidth + MathF.Min( entity.RenderRadius, 24f );
		return (offset - roadDemandAhead * along).LengthSquared <= range * range;
	}

	bool IsRoadMap( WorldArea map )
	{
		if ( Mount.MapNames.GetValueOrDefault( map.File ) is not { } name ) return false;
		int marker = name.LastIndexOf( "_rd", StringComparison.OrdinalIgnoreCase );
		if ( marker < 0 ) return false;
		foreach ( char character in name.AsSpan( marker + 3 ) )
			if ( !char.IsAsciiDigit( character ) ) return false;
		return true;
	}

	internal int[] SampleRoadPlacements()
	{
		var counts = new int[3];
		foreach ( var (map, index) in desired.Keys )
		{
			if ( !roadDemand.Contains( map ) || IsOptionalLodProp( loaded[map][index] ) ) continue;
			counts[0]++;
			if ( !active.TryGetValue( (map, index), out var obj ) || !obj.IsValid() ) continue;
			counts[1]++;
			if ( placements.IsVisible( new( map.Name, index ), obj ) ) counts[2]++;
		}
		return counts;
	}

	internal int[] SampleRoadLod0()
	{
		var counts = new int[3];
		foreach ( var key in desired.Keys )
		{
			if ( !PrioritizesDirectPlacement( key.Item1, loaded[key.Item1][key.Item2] ) ) continue;
			counts[0]++;
			if ( !active.TryGetValue( key, out var obj ) || !obj.IsValid() ) continue;
			counts[1]++;
			if ( placements.IsVisible( new( key.Item1.Name, key.Item2 ), obj ) ) counts[2]++;
		}
		return counts;
	}

	protected override int MapRequestRank( WorldArea map )
	{
		if ( roadDemand.Contains( map ) || roadParentMaps.Contains( map.Name ) ) return -2;
		if ( roadParentMaps.Contains( map.Parent ) && MapDistanceWithoutView( map ) <= RoadLookaheadWidth * RoadLookaheadWidth ) return -1;
		if ( !PrioritizingArrival ) return 0;

		return (map.Content & SkylineMapContent) != 0 &&
			base.MapRequestDistance( map ) <= NearStructureDistance * NearStructureDistance ? 0 : 1;
	}
	const uint SkylineMapContent = 4;
	readonly PriorityQueue<WorldEntity, float> predictedModels = new();
	bool prefetchDirty;

	uint hourBit = 1u << 12, queriedHourBit = 1u << 12;

	internal void SetHourBit( uint value ) => hourBit = value;

	protected override bool MapQueryChanged => hourBit != queriedHourBit || predictedFocus.HasValue != queriedPrediction.HasValue ||
		(predictedFocus is { } next && queriedPrediction is { } previous && next.DistanceSquared( previous ) >= 144f) ||
		(!RequiredOnly && RoadAhead.DistanceSquared( roadDemandAhead ) >= 144f);

	protected override float MapRequestDistance( WorldArea map )
	{
		float distance = MapDistanceWithoutView( map );
		if ( PrioritizingArrival && last.Count > 0 )
		{
			var offset = map.Entities.ClosestPoint( last[0] ) - last[0];
			float alignment = Vector3.Dot( rankedDirection, offset ) / MathF.Max( 1f, offset.Length );
			return distance * (1f + 0.5f * MathF.Max( 0f, -alignment ));
		}
		return distance;
	}

	float MapDistanceWithoutView( WorldArea map )
	{
		float distance = base.MapRequestDistance( map );
		if ( linkedMaps.Contains( map ) ) distance = Math.Min( distance, NearStructureDistance * NearStructureDistance );
		return predictedFocus is { } point
			? Math.Min( distance, map.Entities.ClosestPoint( point ).DistanceSquared( point ) )
			: distance;
	}

	protected override bool IsDirectMap( WorldArea map ) => directMaps.Contains( map );

	protected override (float Radius, float Scale) Selection =>
		(float.PositiveInfinity, GtaWorldStreamingSystem.LodScale);
	protected override float QueryStep => RequiredOnly ? 48f : 12f;
	protected override bool RequiredOnly => airborne && System.Diagnostics.Stopwatch.GetElapsedTime( lastMovement ).TotalSeconds < 1.0;

	internal void TrackCamera( Vector3? metres, AreaIndex collision )
	{

		if ( metres is not { } position )
		{
			movementAnchor = surfaceSample = cameraSample = predictedFocus = null;
			decalVelocity = default;
			lastArrivalView = null;
			coldArrival = false;
			airborne = false;
			return;
		}
		if ( lastArrivalView is not { } lastView || lastView.DistanceSquared( position ) > 100 * 100 )
		{
			coldArrival = true;
			arrivalStarted = System.Diagnostics.Stopwatch.GetTimestamp();
			if ( ColdLodPriority ) predictedFocus = null;
		}
		lastArrivalView = position;
			long now = System.Diagnostics.Stopwatch.GetTimestamp();
		if ( cameraSample is { } previous )
		{
			float elapsed = (float)System.Diagnostics.Stopwatch.GetElapsedTime( cameraSampleTime, now ).TotalSeconds;
			if ( elapsed >= 0.1f )
			{
				var displacement = position - previous;
				var velocity = displacement / elapsed;
				var nextDecalVelocity = displacement.LengthSquared <= 10000f ? velocity : default;
				if ( (decalVelocity - nextDecalVelocity).LengthSquared >= 16f ||
					(decalVelocity.LengthSquared > SmallDecalFastSpeedSquared) != (nextDecalVelocity.LengthSquared > SmallDecalFastSpeedSquared) )
					remaining = textureScan.Count;
				decalVelocity = nextDecalVelocity;
				if ( nextDecalVelocity.LengthSquared > 1f ) lastTextureMotion = Environment.TickCount64;
				predictedFocus = !PrioritizingArrival && displacement.LengthSquared <= 10000f && velocity.LengthSquared >= 25f
					? position + velocity.ClampLength( 75f )
					: null;
				cameraSample = position;
				cameraSampleTime = now;
			}
		}
		else
		{
			cameraSample = position;
			cameraSampleTime = now;
			lastTextureMotion = Environment.TickCount64;
		}
		if ( movementAnchor is not { } anchor || anchor.DistanceSquared( position ) >= 0.25f )
		{
			movementAnchor = position;
			lastMovement = System.Diagnostics.Stopwatch.GetTimestamp();
		}
		if ( surfaceSample is { } sample && sample.DistanceSquared( position ) < 4 ) return;
		surfaceSample = position;
		float clearance = airborne ? LeaveFlightHeight : EnterFlightHeight;
		airborne = position.z > clearance && !collision.NearSurface( position, clearance );
	}

	long nextOverlaySample;
	internal void DrawLodOverlay( Vector3 camera )
	{
		long now = Environment.TickCount64;
		if ( now < nextOverlaySample ) return;
		nextOverlaySample = now + 250;
		Span<int> resident = stackalloc int[8 * 5];
		Span<int> visible = stackalloc int[8 * 5];
		resident.Clear();
		visible.Clear();
		foreach ( var ((map, index), obj) in active )
		{
			if ( !obj.IsValid() || !loaded.TryGetValue( map, out var records ) ) continue;
			int level = records[index].Level;
			float distance = camera.Distance( obj.WorldPosition ) / PacketReader.UnitsPerMetre;
			int band = distance switch { < 100 => 0, < 350 => 1, < 1000 => 2, < 3000 => 3, _ => 4 };
			int slot = (level is >= 0 and <= 6 ? level : 7) * 5 + band;
			resident[slot]++;
			if ( placements.IsVisible( new( map.Name, index ), obj ) ) visible[slot]++;
		}
		var text = new System.Text.StringBuilder( "GTA LOD   selected/resident   |   camera to placement origin (m)\nLOD      <100      100-350      350-1000      1000-3000      3000+" );
		for ( int level = 0; level < 8; level++ )
		{
			if ( level == 7 && !resident.Slice( 35 ).ContainsAnyExcept( 0 ) ) continue;
			text.AppendLine().Append( level == 7 ? "Other" : level.ToString() );
			for ( int band = 0; band < 5; band++ )
			{
				int slot = level * 5 + band;
				text.Append( "       " ).Append( visible[slot] ).Append( "/" ).Append( resident[slot] );
			}
		}
		WorldRoot.DebugOverlay.ScreenText( new Vector2( 18, 85 ), text.ToString(), 15, TextFlag.LeftTop, duration: 0.25f );
	}

	static bool IsSkylineLod( int level ) => level is 3 or 4 or 6;

	protected override HashSet<WorldArea> QueryMaps( WorldCatalog catalog, float radius )
	{
		float scale = Selection.Scale;
		if ( renderIndex is null || indexScale != scale || !ReferenceEquals( indexedCatalog, catalog ) )
		{
			if ( !ReferenceEquals( indexedCatalog, catalog ) ) discoveredChildMaps.Clear();
			renderIndex = catalog.BuildRenderIndex( scale );
			grassIndex = catalog.BuildGrassIndex( scale );
			roadIndex = new();
			foreach ( var map in catalog.RenderMaps )
				if ( IsRoadMap( map ) ) roadIndex.Add( map );
			submergedMaps.Clear();
			indexedCatalog = catalog;
			indexScale = scale;
		}
		directMaps = last.Query( renderIndex, 0 );
		var maps = new HashSet<WorldArea>( directMaps );
		if ( RequiredOnly ) linkedMaps.Clear();
		else if ( linkedMaps.Count > 0 )
		{
			var directNames = directMaps.Select( map => map.Name ).ToHashSet();
			linkedMaps.RemoveWhere( map => !catalog.LodChildMaps.TryGetValue( map.Parent, out var children ) || !children.Contains( map ) ||
				!directNames.Contains( map.Parent ) && last.DistanceSquared( map.Entities ) > CoarseHandoffDistance * CoarseHandoffDistance );
			maps.UnionWith( linkedMaps );
		}
		if ( !RequiredOnly ) maps.UnionWith( last.Query( grassIndex, QueryStep ) );
		queriedPrediction = predictedFocus;
		queriedHourBit = hourBit;
		predictedMaps = queriedPrediction is { } point ? renderIndex.Query( point, 0 ) : new();
		maps.UnionWith( predictedMaps );
		roadDemand.Clear();
		roadParentMaps.Clear();
		roadDemandAhead = Vector3.Zero;
		if ( !RequiredOnly && cameraSample is { } origin )
		{
			roadDemandOrigin = origin;
			roadDemandAhead = RoadAhead;
			for ( int i = 0; i <= 4; i++ )
				roadDemand.UnionWith( roadIndex.Query( origin + roadDemandAhead * (i / 4f), RoadLookaheadWidth ) );
			roadDemand.IntersectWith( directMaps );
			foreach ( var road in roadDemand )
				if ( road.Parent != 0 ) roadParentMaps.Add( road.Parent );
		}
		prefetchDirty = true;
		if ( RequiredOnly ) maps.RemoveWhere( map => (map.Content & SkylineMapContent) == 0 );
		return maps;
	}

	protected override bool KeepPrefetchedModel( WorldEntity entity ) => !RequiredOnly && Eligible( entity ) &&
		queriedPrediction is { } point && point.DistanceSquared( entity.Transform.Position / PacketReader.UnitsPerMetre ) <= NearStructureDistance * NearStructureDistance;

	protected override void PrefetchModels()
	{
		if ( !prefetchDirty ) return;
		prefetchDirty = false;
		if ( RequiredOnly || queriedPrediction is not { } point ) return;
		foreach ( var map in roadDemand.Union( predictedMaps ) )
		{
			if ( !loaded.TryGetValue( map, out var entities ) ) continue;
			for ( int i = 0; i < entities.Length; i++ )
			{
				var entity = entities[i];
				bool road = roadDemand.Contains( map );
				if ( (road ? IsOptionalLodProp( entity ) : entity.Level is not (0 or 5) || !entity.IsStructural) ||
					desired.ContainsKey( (map, i) ) || !KeepPrefetchedModel( entity ) ) continue;
				float distance = point.DistanceSquared( entity.Transform.Position / PacketReader.UnitsPerMetre );
				if ( distance <= entity.Distance * entity.Distance * Selection.Scale * Selection.Scale || entity.Distance <= 0 )
					predictedModels.Enqueue( entity, road ? distance - NearStructureDistance * NearStructureDistance : distance );
			}
		}
		for ( int started = 0, inspected = 0; started < 2 && inspected < 16 && predictedModels.TryDequeue( out var entity, out _ ); inspected++ )
			if ( PrefetchModel( entity ) ) started++;
		predictedModels.Clear();
	}

	protected override bool Eligible( WorldEntity e ) => (e.ActiveHours & hourBit) != 0 && (!RequiredOnly || IsSkylineLod( e.Level ));



	protected override Queue<AssetLoader> GetTextures( AssetLoader asset, PreparedModelData packet, WorldEntity entity )
		=> asset.ExternalTextures( packet, colorOnly: entity.Level is 0 or 5 );

	protected override Queue<AssetLoader> GetEarlyDecalTextures( WorldArea map, WorldEntity entity, AssetLoader asset, PreparedModelData packet )
		=> PrioritizesDirectPlacement( map, entity ) ? asset.ExternalTextures( packet, colorOnly: true, decalsOnly: true ) : null;

	readonly System.Diagnostics.Metrics.Meter meter = new( "GtaV.WorldStreaming" );
	System.Diagnostics.Metrics.Histogram<double> activationMs;
	System.Diagnostics.Metrics.Counter<long> selected;

	readonly Dictionary<LodEntityId, (string Region, int Level, long Start)> selectedSince = new();
	readonly Dictionary<LodEntityId, (WorldArea Map, WorldEntity Entity, long Start)> lodCaptureSelected = new();
	System.Diagnostics.Metrics.Histogram<double> dwellMs;

	void EndSelection( LodEntityId id, string reason )
	{
		if ( lodCaptureSelected.Remove( id, out var selection ) && LodEvents.Enabled )
			RecordLodEvent( selection.Map, id.Index, selection.Entity, "deselected",
				System.Diagnostics.Stopwatch.GetElapsedTime( selection.Start ).TotalMilliseconds );
		if ( !selectedSince.Remove( id, out var previous ) || !dwellMs.Enabled ) return;
		if ( reason == "removed" ) reason = fades.Visibility.ReplacementAfterRemoval( id );
		var tags = new System.Diagnostics.TagList { { "ymap", previous.Region }, { "lod", previous.Level }, { "exit", reason } };
		dwellMs.Record( System.Diagnostics.Stopwatch.GetElapsedTime( previous.Start ).TotalMilliseconds, tags );
	}

	void CountSelection( LodEntityId id )
	{
		if ( TryGetIntermediateHandoff( id, out var members ) )
		{
			foreach ( var member in members )
			{
				if ( !desired.TryGetValue( member, out float distance ) || IsOptionalLodProp( loaded[member.Map][member.Index] ) ) continue;
				Request( member.Map, member.Index, distance, promoted: true );
			}
		}
		if ( textureUsers.TryGetValue( id, out var use ) && use.Detailed )
		{
			using var profile = use.Road ? RoadLodSelectedScope.Start() : default;
			if ( use.Model.HasDeferredDecals ) remaining = textureScan.Count;
		}
		if ( !(selected.Enabled || dwellMs.Enabled || LodEvents.Enabled) || !residentMaps.TryGetValue( id.Map, out var map ) ) return;
		if ( LodEvents.Enabled )
		{
			var entity = loaded[map][id.Index];
			lodCaptureSelected[id] = (map, entity, System.Diagnostics.Stopwatch.GetTimestamp());
			RecordLodEvent( map, id.Index, entity, "selected" );
		}
		if ( dwellMs.Enabled ) selectedSince[id] = (Mount.MapNames.GetValueOrDefault( map.File ), loaded[map][id.Index].Level, System.Diagnostics.Stopwatch.GetTimestamp());
		var tags = new System.Diagnostics.TagList
		{
			{ "ymap", Mount.MapNames.GetValueOrDefault( map.File ) },
			{ "lod", loaded[map][id.Index].Level }
		};
		selected.Add( 1, tags );
	}

	protected override long StartLoad()
	{
		if ( activationMs is null )
		{
			selected = meter.CreateCounter<long>( "gtav.render.selected", description: "Render placements selected for display, including reselection." );
			dwellMs = meter.CreateHistogram<double>( "gtav.render.dwell", "ms", "Time a placement was selected before refinement, coarsening, or removal." );
			fades.Visibility.SelectionEnded = EndSelection;
			fades.OnSelected = CountSelection;
			activationMs = meter.CreateHistogram<double>( "gtav.render.activation", "ms", "Elapsed time from dequeue to successful render placement activation." );
		}
		return activationMs.Enabled ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
	}

	readonly LodFades fades = new( placements );
	readonly Dictionary<WorldArea, MapInstanceBatch[]> instanceBatches = new();
	readonly Dictionary<MapInstanceBatch, MapInstanceBatch.RenderBatch> renderedBatches = new();
	(MapInstanceBatch Batch, AssetLoader Asset, Task<PreparedModelData> Packet) instanceRead;
	static readonly ProfileScope PublishInstanceBatchScope = new( "GtaV.World.PublishInstanceBatch" );
	static readonly ProfileScope RoadLodSelectedScope = new( "GtaV.World.RoadLod0Selected" );
	static readonly ProfileScope RoadDecalRequestScope = new( "GtaV.World.RoadDecalPreviewRequested" );
	internal int RenderedBatchCount => renderedBatches.Count;
	bool instanceWorkPending;
	readonly Dictionary<LodEntityId, (GameObject Object, AssetLoader Model, float Radius, bool Detailed, bool Road)> textureUsers = new();
	readonly Dictionary<AssetLoader, HashSet<LodEntityId>> usersByTexture = new();
	readonly Queue<LodEntityId> textureScan = new();
	Task<BinaryReader> detailRead;
	AssetLoader detailAsset;
	readonly HashSet<LodEntityId> queuedUsers = new();
	readonly FocusSet textureFocus = new();
	int remaining;
	long lastScan;

	bool ScanDue => remaining > 0 && !RequiredOnly && Environment.TickCount64 - lastScan >= 16;
	bool coverageWasQueued;
	bool videoMemoryPressure;
	long nextVideoMemorySample;
	bool nearbyCoveragePending;
	bool fadesWerePending;
	static readonly Sandbox.Diagnostics.ProfileScope RequestNearbyDecalsScope = new( "GtaV.Decals.RequestNearby" );
	public override bool WorkReady => ViewChanged || MapQueryChanged || fades.Pending || base.WorkReady || instanceWorkPending || instanceRead.Packet?.IsCompleted == true ||
		(textureScan.Count > 0 && refiningAtRest != ViewSettled) ||
		detailRead?.IsCompleted == true || (detailRead is null && ScanDue) ||
		(videoMemoryPressure && textureScan.Count > 0 && Environment.TickCount64 >= nextVideoMemorySample);
	public override void Update( WorldCatalog catalog, IReadOnlyList<Vector3> positions )
	{
		if ( refiningAtRest != ViewSettled )
		{
			refiningAtRest = ViewSettled;
			remaining = textureScan.Count;
		}
		UpdateVideoMemoryPressure();
		bool arrivalExpired = coldArrival && System.Diagnostics.Stopwatch.GetElapsedTime( arrivalStarted ).TotalSeconds >= ArrivalPrioritySeconds;
		if ( arrivalExpired ) coldArrival = false;
		fades.Visibility.RequiredCoverageReady ??= RequiredCoverageReady;
		fades.Visibility.CoverageHandoffWithoutOptionalProps ??= RecordCoverageHandoffWithoutOptionalProps;
		if ( ViewChanged || arrivalExpired )
		{
			rankedDirection = viewDirection;
			RankPending();
			if ( PrioritizingArrival || (arrivalExpired && ColdLodPriority) ) RankMissingMaps();
			remaining = textureScan.Count;
		}
		fades.Update();
		bool hourChanged = hourBit != queriedHourBit;
		if ( hourChanged )
		{
			foreach ( var (map, index) in active.Keys )
				if ( loaded.TryGetValue( map, out var entities ) && (entities[index].ActiveHours & hourBit) == 0 )
					fades.Visibility.Remove( new( map.Name, index ) );
			fades.RemoveInactiveFades( hourBit );
		}
		base.Update( catalog, positions );
		if ( hourChanged )
			foreach ( var parent in siblings.Keys ) fades.Visibility.RefreshCoverage( parent );
		if ( coldArrival && !StreamsPending ) coldArrival = false;
		UpdateInstanceBatches();
		bool coverageQueued = CoverageQueued;
		bool nearbyPending = textureScan.Count > 0 && NearbyCoveragePending;
		if ( textureFocus.UpdateQuery( positions, 8 ) || fades.Pending || fadesWerePending ||
			(coverageWasQueued && !coverageQueued) || (nearbyCoveragePending && !nearbyPending) ) remaining = textureScan.Count;
		fadesWerePending = fades.Pending;
		nearbyCoveragePending = nearbyPending;
		coverageWasQueued = coverageQueued;
		Refine( coldArrival && (ColdLodPriority || DeferArrivalRefinement) );
	}

	void UpdateVideoMemoryPressure()
	{
		var now = Environment.TickCount64;
		if ( now < nextVideoMemorySample ) return;
		nextVideoMemorySample = now + 250;
		var budget = Graphics.VideoMemoryBudget;
		var used = Graphics.VideoMemoryUsed;
		bool pressured = budget > 0 && used >= budget * (videoMemoryPressure ? 0.87 : 0.93);
		if ( pressured == videoMemoryPressure ) return;
		videoMemoryPressure = pressured;
		remaining = textureScan.Count;
		if ( pressured ) Mount.IdleBudget.Clear();
	}

	void UpdateInstanceBatches()
	{
		float pendingRange = (instanceRead.Batch?.Distance ?? 0) * Selection.Scale;
		if ( instanceRead.Packet?.IsCompleted == true && (instanceRead.Batch is not { } pending ||
			RequiredOnly || last.DistanceSquared( pending.Bounds ) > pendingRange * pendingRange) )
		{
			ReleaseRead( instanceRead.Packet );
			instanceRead = default;
		}
		instanceWorkPending = false;
		bool created = false;
		bool canPublish = !MountRendering.ShouldDeferFrameOutput;
		foreach ( var batches in instanceBatches.Values )
		foreach ( var batch in batches )
		{
			if ( batch.ModelPath.Length == 0 || batch.Transforms.Length == 0 ) continue;
			float range = batch.Distance * Selection.Scale;
			if ( RequiredOnly || last.DistanceSquared( batch.Bounds ) > range * range )
			{
				if ( renderedBatches.Remove( batch, out var departed ) ) departed?.Delete();
				continue;
			}
			if ( renderedBatches.ContainsKey( batch ) ) continue;
			if ( created || !canPublish ) { instanceWorkPending = true; continue; }
			if ( instanceRead.Batch == batch )
			{
				if ( !instanceRead.Packet.IsCompleted ) continue;
				var (_, asset, packet) = instanceRead;
				instanceRead = default;
				using var profile = PublishInstanceBatchScope.Start();
				try
				{
					using var data = packet.GetAwaiter().GetResult();
					var model = asset.LoadPrepared( data );
					renderedBatches.Add( batch, model.IsValid() && !model.IsError ? new( WorldRoot.Scene.SceneWorld, batch, model ) : null );
				}
				catch ( Exception error )
				{
					WorldSession.StreamingLog.Warning( error, $"GTA instance batch {batch.ModelPath}: activation failed." );
					renderedBatches.Add( batch, null );
				}
			}
			else
			{
				var path = $"mount://gtav/models/{batch.ModelPath}.vmdl";
				if ( Mount.GetByPath( path ) is not AssetLoader asset )
					renderedBatches.Add( batch, null );
				else if ( asset.PreparedModel is { IsValid: true } model )
				{
					using var profile = PublishInstanceBatchScope.Start();
					renderedBatches.Add( batch, model.IsError ? null : new( WorldRoot.Scene.SceneWorld, batch, model ) );
				}
				else
				{
					if ( instanceRead.Packet is null ) instanceRead = (batch, asset, Task.Run( asset.ReadModel ));
					continue;
				}
			}
			created = true;
		}
	}

	int Target( LodEntityId id )
	{
		if ( videoMemoryPressure || RequiredOnly || !textureUsers.TryGetValue( id, out var use ) || !use.Object.IsValid() || !placements.IsVisible( id, use.Object ) ) return 0;
		if ( last.Count == 0 ) return 0;
		var offset = use.Object.WorldPosition / PacketReader.UnitsPerMetre - last[0];
		float radius = MathF.Max( 0.25f, use.Radius );
		float range = MathF.Max( radius, offset.Length );
		if ( Vector3.Dot( viewDirection, offset ) < -radius ) return 0;
		float pixels = 1600f * radius / range;
		return pixels > 1024f ? int.MaxValue : pixels > 512f ? 1024 : pixels > 256f ? 512 : 256;
	}

	int SharedTarget( AssetLoader asset )
	{
		int target = 0;
		if ( usersByTexture.TryGetValue( asset, out var users ) )
			foreach ( var id in users )
				target = Math.Max( target, Target( id ) );
		return target;
	}

	void RemoveTextureUser( LodEntityId id )
	{
		if ( !textureUsers.Remove( id, out var use ) ) return;
		foreach ( var texture in use.Model.PreviewDependencies )
			if ( usersByTexture.TryGetValue( texture, out var users ) && users.Remove( id ) && users.Count == 0 )
				usersByTexture.Remove( texture );
	}

	void Refine( bool roadPreviewsOnly )
	{
		if ( detailRead is not null )
		{
			if ( !detailRead.IsCompleted || MountRendering.ShouldDeferFrameOutput ) return;
			var read = detailRead;
			detailRead = null;
			try
			{
				using var packet = read.GetAwaiter().GetResult();
				int target = SharedTarget( detailAsset );
				if ( refiningAtRest && !roadPreviewsOnly && detailAsset.NeedsDetail( target ) ) detailAsset.UploadStage( packet, detailAsset.NextStage( target ) );
				remaining = Math.Max( remaining, textureScan.Count );
			}
			catch ( Exception ex ) { WorldSession.StreamingLog.Warning( ex ); }
			return;
		}
		if ( !ScanDue || MountRendering.ShouldDeferFrameOutput ) return;
		lastScan = Environment.TickCount64;
		AssetLoader best = null;
		float bestDistance = float.MaxValue;
		for ( int i = Math.Min( 48, Math.Min( remaining, textureScan.Count ) ); i > 0; i-- )
		{
			remaining--;
			var id = textureScan.Dequeue();
			queuedUsers.Remove( id );
			if ( !textureUsers.TryGetValue( id, out var use ) ) continue;
			bool hasDeferredDecals = use.Detailed && use.Model.HasDeferredDecals;
			if ( hasDeferredDecals && (use.Road || (!roadPreviewsOnly && !nearbyCoveragePending)) && use.Object.IsValid() && !fades.IsTransitioning( use.Object ) &&
				fades.Visibility.IsSelected( id ) && placements.IsVisible( id, use.Object ) &&
				last.Count > 0 && DecalInRange( (use.Road ? use.Object.WorldPosition :
					use.Model.ClosestDecalPoint( use.Object.WorldTransform, last[0] * PacketReader.UnitsPerMetre )) / PacketReader.UnitsPerMetre,
					use.Radius, use.Road ) is { } previewOnly )
			{
				using var request = RequestNearbyDecalsScope.Start();
				use.Model.RequestDecals( previewOnly || roadPreviewsOnly || !refiningAtRest, roadPriority: use.Road );
				hasDeferredDecals = use.Model.HasDeferredDecals;
			}
			if ( !hasDeferredDecals && !use.Model.PreviewDependencies.Any( a => !a.TextureReady ) )
			{
				RemoveTextureUser( id );
				continue;
			}
			if ( queuedUsers.Add( id ) ) textureScan.Enqueue( id );
			if ( !refiningAtRest || roadPreviewsOnly || CoverageQueued ) continue;
			int target = Target( id );
			if ( target == 0 ) continue;
			foreach ( var asset in use.Model.PreviewDependencies )
			{
				if ( !asset.NeedsDetail( target ) ) continue;
				float distance = last.DistanceSquared( use.Object.WorldPosition / PacketReader.UnitsPerMetre );
				if ( best is not null && (asset.Resolution > best.Resolution ||
					(asset.Resolution == best.Resolution && distance >= bestDistance)) ) continue;
				best = asset;
				bestDistance = distance;
			}
		}
		if ( best is not null )
		{
			detailAsset = best;
			detailRead = best.ReadDetail();
		}
		if ( textureScan.Count == 0 ) remaining = 0;
	}

	const float SmallDecalFastSpeedSquared = 12f * 12f;

	bool? DecalInRange( Vector3 position, float radius, bool road )
	{
		if ( last.Count == 0 ) return null;
		var offset = position - last[0];
		float distance = offset.Length;
		if ( road )
		{
			float edge = MathF.Min( MathF.Max( radius, 0f ), 24f );
			if ( distance <= edge + 20f && !videoMemoryPressure ) return false;
			var ahead = RoadAhead;
			float along = Math.Clamp( Vector3.Dot( offset, ahead ) / MathF.Max( 1f, ahead.LengthSquared ), 0f, 1f );
			return (offset - ahead * along).LengthSquared <= (edge + 32f) * (edge + 32f) ? true : null;
		}
		bool movingFast = decalVelocity.LengthSquared > SmallDecalFastSpeedSquared;
		float range = movingFast ? 24f : 42f;
		float pixels = 1600f * radius / MathF.Max( 1f, distance );
		if ( distance > range || pixels < 16f || Vector3.Dot( viewDirection, offset ) < -radius ) return null;
		return videoMemoryPressure || movingFast || distance > 18f || pixels < 128f;
	}
	protected override void Retire( GameObject obj )
	{
		if ( !fades.RetireAfterFade( obj ) && !placements.Release( obj, physics: false ) ) base.Retire( obj );
	}

	public override void Dispose()
	{
		base.Dispose();
		fades.Dispose();
		ReleaseRead( instanceRead.Packet );
		instanceRead = default;
		foreach ( var batch in renderedBatches.Values ) batch?.Delete();
		renderedBatches.Clear();
		instanceBatches.Clear();
		meter.Dispose();
		textureUsers.Clear();
		usersByTexture.Clear();
		textureScan.Clear();
		if ( detailRead is { } read )
			_ = read.ContinueWith( t => { if ( t.IsCompletedSuccessfully ) t.Result.Dispose(); else _ = t.Exception; }, TaskScheduler.Default );
	}

	protected override bool InRange( WorldEntity e, float d ) => e.Level is 0 or 5 || e.Children != 0 || d >= e.ChildDistance * e.ChildDistance;

	readonly Dictionary<LodEntityId, List<(WorldArea Map, int Index)>> siblings = new();
	readonly Dictionary<uint, WorldArea> residentMaps = new();

	static LodEntityId? ParentOf( WorldArea map, WorldEntity entity ) =>
		entity.Parent < 0 ? null : new( (entity.Flags & 8) != 0 ? map.Parent : map.Name, entity.Parent );

	readonly HashSet<LodEntityId> visitedParents = new();

	bool TryGetIntermediateHandoff( LodEntityId parent, out List<(WorldArea Map, int Index)> members )
	{
		members = null;
		return IntermediateLodPriority &&
			groupDemand.TryGetValue( parent, out float distance ) && distance <= NearStructureDistance * NearStructureDistance &&
			residentMaps.TryGetValue( parent.Map, out var map ) && (uint)parent.Index < loaded[map].Length &&
			loaded[map][parent.Index].Level is >= 3 and <= 4 &&
			siblings.TryGetValue( parent, out members );
	}

	protected override IEnumerable<(WorldArea Map, int Index)> CoverageReadGroup( (WorldArea Map, int Index) key )
	{
		if ( ParentOf( key.Map, loaded[key.Map][key.Index] ) is { } parent &&
			fades.Visibility.IsSelected( parent ) && TryGetIntermediateHandoff( parent, out var members ) )
		{
			foreach ( var member in members )
				if ( !IsOptionalLodProp( loaded[member.Map][member.Index] ) ) yield return member;
		}
	}

	protected override int RequestPriority( WorldArea map, int index )
	{
		var entity = loaded[map][index];
		if ( entity.IsInterior ) return 5;
		bool coversChildren = entity.Children > 0;
		bool structure = structures.Contains( (map, index) );
		var directParent = ParentOf( map, entity );
		if ( PrioritizesDirectPlacement( map, entity ) ) return -8;
		if ( coversChildren && roadParentMaps.Contains( map.Name ) &&
			siblings.TryGetValue( new( map.Name, index ), out var roadChildren ) &&
			roadChildren.Any( member => roadDemand.Contains( member.Map ) ) ) return -7;
		if ( roadDemand.Contains( map ) && !IsOptionalLodProp( entity ) ) return -6;
		if ( directParent is { } roadParent && roadParentMaps.Contains( roadParent.Map ) &&
			siblings.TryGetValue( roadParent, out var roadGroup ) &&
			roadGroup.Any( member => roadDemand.Contains( member.Map ) ) &&
			!IsOptionalLodProp( entity ) ) return -5;
		if ( coldArrival && entity.Level == 1 && entity.Children > 0 &&
			last.DistanceSquared( entity.Transform.Position / PacketReader.UnitsPerMetre ) <= NearStructureDistance * NearStructureDistance ) return -4;
		if ( !IsOptionalLodProp( entity ) && directParent is { } coarseParent &&
			fades.Visibility.IsSelected( coarseParent ) && TryGetIntermediateHandoff( coarseParent, out _ ) ) return -4;
		if ( !IsOptionalLodProp( entity ) && directParent is { } handoff && fades.Visibility.IsSelected( handoff ) &&
			groupDemand.TryGetValue( handoff, out var handoffDistance ) &&
			residentMaps.TryGetValue( handoff.Map, out var handoffMap ) &&
			(uint)handoff.Index < loaded[handoffMap].Length &&
			handoffDistance <= MathF.Pow( ChildMapDiscoveryRange( loaded[handoffMap][handoff.Index] ), 2 ) &&
			siblings.TryGetValue( handoff, out var members ) )
		{
			int remaining = 0;
			foreach ( var member in members )
			{
				var child = loaded[member.Map][member.Index];
				if ( !Eligible( child ) || IsOptionalLodProp( child ) || active.ContainsKey( member ) ) continue;
				if ( ++remaining > 2 ) break;
			}
			return remaining <= 2 ? -3 : -1;
		}
		bool nearDetail = entity.Level is 0 or 5 && last.DistanceSquared( entity.Transform.Position / PacketReader.UnitsPerMetre ) <= NearDetailDistance * NearDetailDistance;
		bool localFallback = coversChildren && groupDemand.TryGetValue( new( map.Name, index ), out var demandDistance ) &&
			demandDistance <= NearStructureDistance * NearStructureDistance;
		if ( ColdLodPriority && coldArrival && localFallback )
		{
			return entity.Level >= 3 ? -4 : -3;
		}
		if ( localFallback ) return -2;
		int detailRank = nearDetail ? (entity.IsStructural ? 2 : 3) : structure ? 4 : 6;
		if ( !coversChildren && !structure && entity.Level is 0 or 5 && DeepMapIsDistant( map ) ) detailRank = 7;
		if ( !coversChildren && (nearDetail && entity.IsStructural || !IsOptionalLodProp( entity ) && directParent is { } group && structuralGroups.Contains( group ) &&
			groupDemand.GetValueOrDefault( group, float.PositiveInfinity ) <= NearStructureDistance * NearStructureDistance) ) return -1;
		bool ancestorRequested = false;
		visitedParents.Clear();
		while ( ParentOf( map, loaded[map][index] ) is { } parent &&
			residentMaps.TryGetValue( parent.Map, out map ) && (uint)parent.Index < loaded[map].Length )
		{
			if ( !visitedParents.Add( parent ) ) break;
			if ( fades.Visibility.IsSelected( parent ) )
			{
				if ( directParent == parent && structuralGroups.Contains( parent ) && !IsOptionalLodProp( entity ) ) return 2;
				return detailRank;
			}
			index = parent.Index;
			ancestorRequested |= desired.ContainsKey( (map, index) );
		}
		if ( !ancestorRequested && coversChildren ) return 0;
		return ancestorRequested || detailRank == 7 ? detailRank : Math.Min( detailRank, 5 );
	}

	protected override void MapLoaded( WorldArea map, MapRecords records )
	{
		prefetchDirty |= predictedMaps.Contains( map );
		var entities = records.Entities;
		if ( records.Batches.Length != 0 ) instanceBatches.Add( map, records.Batches );
		residentMaps[map.Name] = map;
		for ( int i = 0; i < entities.Length; i++ )
		{
			if ( ParentOf( map, entities[i] ) is not { } parent ) continue;
			if ( !siblings.TryGetValue( parent, out var group ) ) siblings[parent] = group = new();
			group.Add( (map, i) );
			if ( residentMaps.TryGetValue( parent.Map, out var parentMap ) && (uint)parent.Index < loaded[parentMap].Length &&
				group.Count == loaded[parentMap][parent.Index].Children )
				fades.Visibility.RefreshCoverage( parent );
		}
	}

	static bool IsOptionalLodProp( WorldEntity entity ) => entity.Priority is >= 1 and <= 3 && entity.Children == 0 &&
		!entity.IsStructural && !entity.IsInterior && entity.RenderRadius is > 0 and <= 2.5f;

	protected override bool WaitsForExterior( WorldArea map, WorldEntity interior ) => ExteriorPending( map, interior );

	internal bool ExteriorPending( WorldArea map, WorldEntity interior )
	{
		if ( RequiredOnly ) return false;
		if ( last.Count == 0 ) return true;
		var position = interior.Transform.Position / PacketReader.UnitsPerMetre;
		if ( last.DistanceSquared( position ) > NearStructureDistance * NearStructureDistance && !loaded.ContainsKey( map ) ) return false;

		bool linked = false;
		if ( ParentOf( map, interior ) is { } parent && siblings.TryGetValue( parent, out var group ) )
		{
			foreach ( var key in group )
			{
				var exterior = loaded[key.Map][key.Index];
				if ( exterior.IsInterior || exterior.Level != 0 || IsOptionalLodProp( exterior ) || !desired.ContainsKey( key ) ) continue;
				linked = true;
				if ( !active.ContainsKey( key ) ) return true;
			}
		}
		if ( linked ) return false;

		foreach ( var key in structures )
		{
			if ( !desired.ContainsKey( key ) || active.ContainsKey( key ) ) continue;
			var exterior = loaded[key.Item1][key.Item2];
			if ( exterior.IsInterior || !exterior.IsStructural || exterior.Level is not (0 or 5) ) continue;
			float radius = MathF.Max( 8f, interior.RenderRadius + exterior.RenderRadius );
			if ( position.DistanceSquared( exterior.Transform.Position / PacketReader.UnitsPerMetre ) <= radius * radius ) return true;
		}
		return DiscoveringMaps && last.DistanceSquared( position ) <= NearStructureDistance * NearStructureDistance;
	}

	protected override bool WaitsForPlacementCoverage( (WorldArea Map, int Index) key )
	{
		var entity = loaded[key.Map][key.Index];
		if ( coldArrival && entity.Level == 0 && !PrioritizesDirectPlacement( key.Map, entity ) &&
			ParentOf( key.Map, entity ) is { } lod && residentMaps.TryGetValue( lod.Map, out var lodMap ) &&
			(uint)lod.Index < loaded[lodMap].Length && loaded[lodMap][lod.Index].Level == 1 &&
			desired.ContainsKey( (lodMap, lod.Index) ) && !active.ContainsKey( (lodMap, lod.Index) ) ) return true;
		if ( !IsOptionalLodProp( entity ) || ParentOf( key.Map, entity ) is not { } parent ||
			!structuralGroups.Contains( parent ) || !siblings.TryGetValue( parent, out var group ) ) return false;

		foreach ( var sibling in group )
		{
			if ( !loaded[sibling.Map][sibling.Index].IsStructural ) continue;
			if ( desired.ContainsKey( sibling ) && !active.ContainsKey( sibling ) ) return true;
		}
		return false;
	}
	static readonly Sandbox.Diagnostics.ProfileScope HandoffWithoutOptionalPropsScope = new( "GtaV.Placements.HandoffWithoutOptionalProps" );
	static void RecordCoverageHandoffWithoutOptionalProps()
	{
		using var profile = HandoffWithoutOptionalPropsScope.Start();
	}

	bool RequiredCoverageReady( LodEntityId parent, uint authoredChildren )
	{
		if ( !siblings.TryGetValue( parent, out var group ) || group.Count != authoredChildren ) return false;
		if ( !discoveredChildMaps.ContainsKey( parent ) )
			discoveredChildMaps.Add( parent, group.Select( child => child.Map ).Where( map => map.Name != parent.Map ).Distinct().ToArray() );
		bool structureReady = false;
		bool anyReady = false;
		bool optionalMissing = false;
		foreach ( var (map, index) in group )
		{
			var entity = loaded[map][index];
			if ( (entity.ActiveHours & hourBit) == 0 ) continue;
			bool ready = fades.Visibility.IsResident( new( map.Name, index ) );
			if ( !ready )
			{
				if ( !IsOptionalLodProp( entity ) ) return false;
				optionalMissing = true;
				continue;
			}
			anyReady = true;
			structureReady |= entity.IsStructural || PrioritizesDirectPlacement( map, entity );
		}
		return anyReady && (!optionalMissing || structureReady);
	}

	protected override void MapRemoved( WorldArea map )
	{
		if ( instanceBatches.Remove( map, out var batches ) )
			foreach ( var batch in batches )
			{
				if ( instanceRead.Batch == batch ) instanceRead.Batch = null;
				if ( renderedBatches.Remove( batch, out var rendered ) ) rendered?.Delete();
			}
		residentMaps.Remove( map.Name );
		foreach ( var entity in loaded[map] )
		{
			if ( ParentOf( map, entity ) is not { } parent || !siblings.TryGetValue( parent, out var group ) ) continue;
			group.RemoveAll( x => x.Map == map );
			if ( group.Count == 0 ) siblings.Remove( parent );
		}
	}

	readonly Dictionary<LodEntityId, float> groupDemand = new();

	const float NearDetailDistance = 75f;
	const float NearStructureDistance = 120f;
	const float CoarseHandoffDistance = 350f;

	float ChildMapDiscoveryRange( WorldEntity parent )
	{
		float authoredRange = parent.ChildDistance * Selection.Scale;
		float limit = parent.Level is 3 or 4 ? CoarseHandoffDistance : NearStructureDistance;
		return Math.Clamp( authoredRange, 0, limit );
	}
	readonly HashSet<(WorldArea, int)> structures = new();
	readonly HashSet<LodEntityId> structuralGroups = new();

	protected override void ResetGroups()
	{
		groupDemand.Clear();
		structuralGroups.Clear();
		structures.Clear();
	}

	void RequestMember( WorldArea map, int index, float distance, bool structural )
	{
		bool promoted = structural && structures.Add( (map, index) );
		Request( map, index, distance, promoted );
	}

	protected override void ResolveLinks( WorldArea map, int index )
	{
		var entity = loaded[map][index];
		if ( ParentOf( map, entity ) is { } parent && groupDemand.TryGetValue( parent, out var distance ) )
			RequestMember( map, index, distance, structuralGroups.Contains( parent ) );
		if ( groupDemand.TryGetValue( new( map.Name, index ), out distance ) )
		{
			bool structural = structuralGroups.Contains( new( map.Name, index ) );
			RequestMember( map, index, distance, structural );
			ExpandGroup( map, index, distance, structural );
		}
	}

	protected override void IncludeRelated( WorldArea map, int index, float distance )
	{
		var entity = loaded[map][index];
		float childRange = ChildMapDiscoveryRange( entity );
		if ( !RequiredOnly && entity.Children > 0 && childRange > 0 &&
			distance <= childRange * childRange )
		{
			var id = new LodEntityId( map.Name, index );
			if ( distance < groupDemand.GetValueOrDefault( id, float.PositiveInfinity ) )
			{
				groupDemand[id] = distance;
				RequestChildMaps( id, entity, distance );
				if ( siblings.TryGetValue( id, out var children ) )
					foreach ( var child in children ) RequestMember( child.Map, child.Index, distance, structural: false );
			}
		}
		bool structural = entity.IsStructural && (entity.Level is 0 or 5 || entity.IsInterior) &&
			distance <= NearStructureDistance * NearStructureDistance;
		if ( structural ) RequestMember( map, index, distance, true );
		ExpandGroup( map, index, distance, structural );
	}

	void ExpandGroup( WorldArea map, int index, float distance, bool structural )
	{
		while ( ParentOf( map, loaded[map][index] ) is { } parent )
		{
			bool promoted = structural && structuralGroups.Add( parent );
			if ( groupDemand.TryGetValue( parent, out var previous ) )
			{
				if ( previous <= distance && !promoted ) break;
				distance = Math.Min( distance, previous );
			}
			groupDemand[parent] = distance;
			foreach ( var sibling in siblings[parent] )
				RequestMember( sibling.Map, sibling.Index, distance, structural );

			if ( !residentMaps.TryGetValue( parent.Map, out map ) || (uint)parent.Index >= loaded[map].Length ) break;
			index = parent.Index;
			RequestChildMaps( parent, loaded[map][index], distance );
			RequestMember( map, index, distance, structural );
		}
	}

	IReadOnlyList<WorldArea> ChildMapCandidates( LodEntityId parent )
	{
		if ( discoveredChildMaps.TryGetValue( parent, out var exact ) ) return exact;
		if ( indexedCatalog is null ) return null;
		if ( indexedCatalog.UnindexedLodParents.Contains( parent.Map ) )
			return indexedCatalog.LodChildMaps.GetValueOrDefault( parent.Map );
		return indexedCatalog.ExactLodChildMaps.GetValueOrDefault( parent );
	}

	void RequestChildMaps( LodEntityId parent, WorldEntity entity, float distance )
	{
		float range = ChildMapDiscoveryRange( entity );
		if ( RequiredOnly || range <= 0 || distance > range * range ||
			(siblings.TryGetValue( parent, out var known ) ? known.Count : 0) >= entity.Children ||
			ChildMapCandidates( parent ) is not { } candidates ) return;

		foreach ( var candidate in candidates )
		{
			linkedMaps.Add( candidate );
			RequireLinkedMap( candidate );
		}
	}

	protected override void OnAdded( WorldArea map, int index, WorldEntity entity, GameObject obj )
	{
		if ( LoadStarted != 0 && activationMs.Enabled )
		{
			var tags = new System.Diagnostics.TagList
			{
				{ "ymap", Mount.MapNames.GetValueOrDefault( map.File ) },
				{ "lod", entity.Level }
			};
			activationMs.Record( System.Diagnostics.Stopwatch.GetElapsedTime( LoadStarted ).TotalMilliseconds, tags );
		}

		var parent = ParentOf( map, entity );
		var id = new LodEntityId( map.Name, index );
		bool detailed = entity.Level is 0 or 5;
		if ( ModelAsset( entity ) is { } asset && (asset.PreviewDependencies.Count > 0 || (detailed && asset.HasDeferredDecals)) )
		{
			RemoveTextureUser( id );
			bool road = IsRoadMap( map );
			textureUsers[id] = (obj, asset, entity.RenderRadius, detailed, road);
			if ( detailed && asset.HasDeferredDecals && roadDemand.Contains( map ) &&
				DecalInRange( entity.Transform.Position / PacketReader.UnitsPerMetre, entity.RenderRadius, road: true ).HasValue )
			{
				using var profile = RoadDecalRequestScope.Start();
				asset.RequestDecals( previewOnly: true, roadPriority: true );
			}
			foreach ( var texture in asset.PreviewDependencies )
			{
				if ( !usersByTexture.TryGetValue( texture, out var users ) )
					usersByTexture.Add( texture, users = new() );
				users.Add( id );
			}
			if ( queuedUsers.Add( id ) ) textureScan.Enqueue( id );
		}
		remaining = textureScan.Count;
		fades.Reacquire( obj );
		fades.Visibility.Add( id, (id, obj, entity.ActiveHours), entity.Children, parent );
	}

	protected override void OnRemoved( WorldArea map, int index )
	{
		var id = new LodEntityId( map.Name, index );
		RemoveTextureUser( id );
		fades.Visibility.Remove( id );
	}
	protected override GameObject ActivateModel( Model model, WorldEntity entity, LodEntityId id )
	{
		if ( model is null || model.IsError ) return null;
		return placements.AddModel( id, entity, model, physics: false );
	}
	protected override Model Complete( AssetLoader asset, PreparedModelData packet, WorldEntity entity ) => asset.LoadPrepared( packet, deferDecals: true );
	protected override GameObject Activate( PrefabFile prefab, WorldEntity entity, GameObject owner, (WorldArea Map, int Index) key )
	{
		var obj = GameObject.Clone( prefab, entity.Transform, owner, startEnabled: !entity.IsInterior );
		obj.IsStatic = entity.IsStatic;
		if ( !entity.HasEmbeddedCollision ) Placements.SuppressEmbeddedCollision( obj );
		if ( entity.IsInterior )
		{
			foreach ( var bounds in obj.GetComponentsInChildren<ModelCollider>( true )
				.Select( collider => collider.GameObject )
				.Where( child => child.Tags.Has( ArchetypeLoader.InteriorCollisionTag ) ).Distinct().ToArray() )
				bounds.Destroy();
			obj.Enabled = true;
		}
		GtaFoliage.DetachAll( obj );
		GtaFlagTags.ApplyShadows( obj.GetComponent<ModelRenderer>( includeDisabled: true ), entity.ArchetypeMask, entity.Flags );
		return obj;
	}
}

internal sealed class PhysicsPlacementStream( GtaMount host, PlacementCache cache, GameObject root, LadderStreamSystem ladders, PlacementHierarchy placements, WorldRegions regions, RenderStreamSystem render = null ) : PlacementStream( host, cache, root, 80, regions )
{
	protected override bool WaitsForExterior( WorldArea map, WorldEntity interior ) => render?.ExteriorPending( map, interior ) == true;

	sealed class PrefabColliders( PrefabScene template )
	{
		internal readonly object Generation = new();
		internal readonly Collider[] Volumes = template.GetComponentsInChildren<Collider>( true ).Where( GtaFoliage.IsVolume ).ToArray();
		internal readonly ModelCollider[] Models = template.GetComponentsInChildren<ModelCollider>( true ).ToArray();
		internal readonly BoxCollider[] Ladders = template.GetComponentsInChildren<BoxCollider>( true ).Where( x => x.IsTrigger && x.Tags.Has( "ladder" ) ).ToArray();
	}

	static readonly ConditionalWeakTable<object, PrefabColliders> Templates = new();
#if GTAV_STOCK_ENGINE
	static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PrefabScene, PrefabColliders> StockTemplates = new();
#endif
	static PrefabColliders CollidersFor( PrefabScene template )
	{
#if GTAV_STOCK_ENGINE
		return StockTemplates.GetValue( template, static scene => new( scene ) );
#else
		if ( template is not PrefabCacheScene { FullPrefabInstanceJson: { } snapshot } ) return new( template );
		if ( Templates.TryGetValue( snapshot, out var saved ) ) return saved;
		return Templates.GetValue( snapshot, _ => new( template ) );
#endif
	}

	sealed record PrefabPlacement( (WorldArea Map, int Index) Key, WorldEntity[] Records, PrefabFile Prefab, object Generation );
	readonly ConditionalWeakTable<GameObject, PrefabPlacement> prefabPlacements = new();
	readonly Dictionary<(WorldArea Map, int Index), LinkedListNode<GameObject>> retiringPrefabs = new();

	protected override void RestoreDemandedPrefabs()
	{
		foreach ( var (key, node) in retiringPrefabs )
		{
			var obj = node.Value;
			if ( !obj.IsValid() || !prefabPlacements.TryGetValue( obj, out var saved ) ) continue;
			if ( !desired.ContainsKey( key ) || active.ContainsKey( key ) ||
				!ReferenceEquals( loaded.GetValueOrDefault( key.Map ), saved.Records ) ||
				!saved.Prefab.IsValid || saved.Prefab.IsError || !ResourceLibrary.TryGet<PrefabFile>( saved.Prefab.ResourcePath, out var current ) ||
				!ReferenceEquals( current, saved.Prefab ) ||
				CollidersFor( SceneUtility.GetPrefabScene( saved.Prefab ) ).Generation != saved.Generation ) continue;
			RemoveRetirement( node );
			retiringPrefabs.Remove( key );
			active.Add( key, obj );
			StreamMeasurements.RecordColliderReuse( key.Map.File, key.Index );
		}
	}

	protected override void DestroyRetired( GameObject obj )
	{
		if ( prefabPlacements.TryGetValue( obj, out var saved ) ) retiringPrefabs.Remove( saved.Key );
		base.DestroyRetired( obj );
	}
	protected override float TunnelApproachMetres => 8;
	static readonly Sandbox.Diagnostics.ProfileScope DeferredUpdateScope = new( "GtaV.World.PropCollisionDeferred" );
	bool updateDeferred;

	public override bool WorkReady => updateDeferred || base.WorkReady;

	public override void Update( WorldCatalog catalog, IReadOnlyList<Vector3> positions )
	{
		if ( MountRendering.ShouldDeferFrameOutput )
		{
			using var scope = DeferredUpdateScope.Start();
			updateDeferred = true;
			return;
		}

		updateDeferred = false;
		base.Update( catalog, positions );
	}

	protected override bool Eligible( WorldEntity entity ) => base.Eligible( entity ) &&
		(entity.IsInterior || entity.HasEmbeddedCollision);

	protected override bool TryGetModel( AssetLoader asset, WorldEntity entity, out Model model ) => entity.UsesProp ? base.TryGetModel( asset, entity, out model ) : asset.TryGetPhysics( out model );
	protected override bool ReadPhysicsPacket( WorldEntity entity ) => !entity.UsesProp;
	protected override Model Complete( AssetLoader asset, PreparedModelData packet, WorldEntity entity ) => entity.UsesProp ? asset.LoadPrepared( packet, deferDecals: true ) : asset.LoadPhysics( packet.Packet );
	protected override GameObject ActivateModel( Model model, WorldEntity entity, LodEntityId id )
	{
		if ( !entity.HasEmbeddedCollision ) return null;
		if ( model?.Physics?.Parts.Count is not > 0 && !GtaFoliage.HasVolumes( model ) ) return null;
		return placements.AddModel( id, entity, model, physics: true );
	}

	protected override void Retire( GameObject obj )
	{
		if ( prefabPlacements.TryGetValue( obj, out var saved ) )
			retiringPrefabs.Add( saved.Key, QueueRetirement( obj ) );
		else if ( !placements.Release( obj, physics: true ) ) base.Retire( obj );
	}

	protected override GameObject Activate( PrefabFile prefab, WorldEntity entity, GameObject owner, (WorldArea Map, int Index) key )
	{
		var template = SceneUtility.GetPrefabScene( prefab );
		var colliders = CollidersFor( template );
		if ( retiringPrefabs.Remove( key, out var stale ) )
		{
			var previous = stale.Value;
			RemoveRetirement( stale );
			previous.Destroy();
		}
		long started = StreamMeasurements.Work.Enabled ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
		int models = 0, shapes = 0;
		GameObject group = null;
		foreach ( var source in colliders.Volumes )
		{
			if ( !entity.HasEmbeddedCollision && source.GameObject.Parent?.Parent == template.Root ) continue;
			group ??= new GameObject( owner, true, prefab.ResourceName ) { WorldTransform = entity.Transform, IsStatic = entity.IsStatic };
			GtaFoliage.CopyVolume( source, group, entity.Transform );
		}
		foreach ( var source in colliders.Models )
		{
			if ( entity.IsInterior && !Application.IsDedicatedServer &&
				!source.GameObject.Tags.Has( ArchetypeLoader.InteriorCollisionTag ) ) continue;
			if ( !entity.HasEmbeddedCollision && source.GameObject == template.Root ) continue;
			group ??= new GameObject( owner, true, prefab.ResourceName ) { WorldTransform = entity.Transform };
			var child = new GameObject( group, false, source.GameObject.Name );
			child.IsStatic = entity.IsStatic || source.GameObject.IsStatic;
			if ( child.IsStatic || source.Static ) child.Tags.Add( "noweld" );
			child.WorldTransform = entity.Transform.ToWorld( source.WorldTransform );
			var collider = child.AddComponent<ModelCollider>();
			collider.Model = source.Model;
			collider.Static = source.Static;
			collider.IsTrigger = source.IsTrigger;
			child.Enabled = true;
			models++;
#if !GTAV_STOCK_ENGINE
			if ( started != 0 ) shapes += collider.Shapes.Count;
#endif
		}
		foreach ( var source in colliders.Ladders )
		{
			group ??= new GameObject( owner, true, prefab.ResourceName ) { WorldTransform = entity.Transform };
			var child = new GameObject( group, false, source.GameObject.Name );
			child.IsStatic = entity.IsStatic || source.GameObject.IsStatic;
			child.WorldTransform = entity.Transform.ToWorld( source.WorldTransform );
			child.Tags.Add( "ladder" );
			var box = child.AddComponent<BoxCollider>();
			box.Center = source.Center;
			box.Scale = source.Scale;
			box.IsTrigger = true;
			ladders.TrackInterior( child, box.Scale.z );
		}
		if ( group is not null ) prefabPlacements.Add( group, new( key, loaded[key.Map], prefab, colliders.Generation ) );
		if ( started != 0 ) StreamMeasurements.RecordColliderAttach( prefab.ResourcePath, key.Map.File, key.Index, models, shapes, started );
		return group;
	}
}
