using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GtaV.ManagedReader;
using Sandbox;
using Sandbox.Mounting;

namespace GtaV;

internal sealed class VehicleStreamSystem( GtaMount host, MountArchive archive, GameObject root, Func<Vector3, WorldCollisionReadiness> collisionReadiness, Func<Vector3, string> describeCollisionFocus, WorldRegions regions, NavigationStreamSystem navigation ) : ISubStreamSystem
{
	const float SpawnRange = 90;
	const float ReleaseRange = 120;
	const float PreparationWait = 2;
	const float SearchStep = 8;
	const float GroundSearchDepth = 2.5f;
	const int MaxCars = 48;

	sealed class Slot( VehicleGenerator generator, bool enabledByProbability = true )
	{
		internal readonly VehicleGenerator Generator = generator;
		internal readonly bool EnabledByProbability = enabledByProbability;
		internal readonly Vector3 Position = new( generator.Position.X, generator.Position.Y, generator.Position.Z );
		internal GameObject Car;
		internal uint Schedule;
		internal float RetryAt;
		internal bool Loaded = true;
		internal int AllocationPeriod = -1;
		internal VehiclePopulation.Allocation Allocation;
	}

	sealed record VehicleRequest( Slot Slot, Task<(PrefabFile Prefab, BBox? Bounds)> Read );

	readonly Dictionary<WorldArea, Slot[]> loaded = new();
	readonly List<GameObject> released = new();
	readonly FocusSet origin = new(), focus = new();
	readonly Queue<WorldArea> queue = new();
	readonly AreaIndex scenarioIndex = new();
	readonly Dictionary<uint, VehicleGenerator[]> scenarioPoints = new();
	Task<ScenarioParking.Region[]> scenarioRead;
	bool scenarioIndexed;
	readonly Random random = new();
	HashSet<WorldArea> wanted = new();
	WorldCatalog previousCatalog;
	WorldArea pendingMap;
	Task<VehicleGenerator[]> mapRead;
	Task<VehiclePopulation> population;
	VehicleRequest vehicleRequest;
	Slot candidateSlot;
	Slot blockedParkingSlot;
	IEnumerator<VehiclePopulation.Vehicle> candidates;
	float nextSearch;
	int hour = -1;
	bool multiplayer;

	internal bool AllowNewParking { get; set; } = true;
	internal int LoadedAreaCount => loaded.Count;
	internal int QueuedAreaCount => queue.Count;
	internal bool MapReadPending => mapRead is not null;
	internal bool VehicleReadPending => vehicleRequest is not null;
	internal string VehicleRequestStage => vehicleRequest switch
	{
		null => AllowNewParking ? "idle" : "waiting for nearby world coverage",
		{ Read.IsCompleted: false } => "preparing model or prefab",
		_ => "awaiting publication"
	};

	internal string ParkingCollisionWait
	{
		get
		{
			if ( blockedParkingSlot is not { } slot || !CanPrepare( slot ) ) return null;
			var state = collisionReadiness( slot.Position );
			return state is WorldCollisionReadiness.Ready or WorldCollisionReadiness.OutsideStreamingRange
				? null : $"Parking slot {slot.Position:F1} m: {state}. {describeCollisionFocus( slot.Position )}";
		}
	}

	public bool WorkReady => mapRead?.IsCompleted == true || vehicleRequest?.Read.IsCompleted == true || Time.Now >= nextSearch;

	public void Update( WorldCatalog catalog, IReadOnlyList<Vector3> positions )
	{
		bool networked = !root.Scene.IsEditor && Networking.IsActive;
		if ( multiplayer != networked ) Clear();
		multiplayer = networked;
		if ( positions.Count == 0 || multiplayer && !Networking.IsHost )
		{
			if ( origin.Count > 0 ) Clear( preserveOccupied: true );
			else if ( released.Count > 0 ) released.RemoveAll( car => !KeepVehicle( car ) );
			return;
		}

		int nextHour = root.GetComponent<GtaWorld>()?.VehiclePopulationHour ?? 12;
		if ( hour != nextHour )
		{
			hour = nextHour;
			ClearCandidates();
		}
		if ( AllowNewParking ) scenarioRead ??= Task.Run( archive.ReadScenarioParking );
		bool scenariosChanged = scenarioRead is not null && IndexScenarioParking();
		bool moved = origin.UpdateQuery( positions, SearchStep );
		if ( !moved && !scenariosChanged && previousCatalog == catalog && !WorkReady ) return;
		focus.Clear();
		focus.AddRange( positions );
		if ( moved || scenariosChanged || previousCatalog != catalog )
		{
			previousCatalog = catalog;
			wanted = origin.Query( catalog.VehicleMaps, ReleaseRange + SearchStep );
			wanted.UnionWith( origin.Query( scenarioIndex, ReleaseRange + SearchStep ) );
			foreach ( var area in loaded.Keys.Where( x => !wanted.Contains( x ) ).ToArray() )
			{
				foreach ( var slot in loaded[area] )
				{
					slot.Loaded = false;
					Release( slot );
				}
				loaded.Remove( area );
			}
			queue.Clear();
			foreach ( var area in wanted.Where( x => !loaded.ContainsKey( x ) && x != pendingMap )
				.OrderBy( x => origin.DistanceSquared( x.Streaming.AddBBox( x.Entities ) ) ) )
				queue.Enqueue( area );
		}

		if ( mapRead?.IsCompleted == true )
		{
			if ( mapRead.IsFaulted ) WorldSession.StreamingLog.Warning( mapRead.Exception );
			if ( wanted.Contains( pendingMap ) )
				loaded.Add( pendingMap, mapRead.IsCompletedSuccessfully ? mapRead.Result.Select( x => new Slot( x ) ).ToArray() : [] );
			mapRead = null;
			pendingMap = null;
		}
		if ( AllowNewParking && mapRead is null && queue.TryDequeue( out pendingMap ) )
		{
			uint file = pendingMap.File;
			if ( scenarioPoints.TryGetValue( file, out var points ) )
			{
				loaded.Add( pendingMap, points.Select( point => new Slot( point, random.NextSingle() < point.Scenario.Value.Probability ) ).ToArray() );
				pendingMap = null;
			}
			else mapRead = Task.Run( () => archive.ReadVehicleGenerators( file ) );
		}

		if ( vehicleRequest is { Read.IsCompleted: true } request )
		{
			if ( request.Read.IsCompletedSuccessfully && request.Slot == candidateSlot && CanPrepare( request.Slot ) &&
				(!AllowNewParking || MountRendering.ShouldDeferFrameOutput) ) return;

			vehicleRequest = null;
			if ( request.Read.IsFaulted ) WorldSession.StreamingLog.Warning( request.Read.Exception );
			if ( request.Read.IsCompletedSuccessfully )
			{
				var (loadedPrefab, bounds) = request.Read.Result;
				if ( request.Slot == candidateSlot && CanPrepare( request.Slot ) )
				{
					if ( collisionReadiness( request.Slot.Position ) != WorldCollisionReadiness.Ready )
					{
						blockedParkingSlot = request.Slot;
						request.Slot.RetryAt = Time.Now + PreparationWait;
						ClearCandidates();
					}
					else if ( TrySpawn( request.Slot, loadedPrefab, bounds ) ) ClearCandidates();
				}
			}
			return;
		}
		if ( vehicleRequest is not null || Time.Now < nextSearch || MountRendering.ShouldDeferFrameOutput ) return;
		nextSearch = Time.Now + 0.1f;

		released.RemoveAll( car => !KeepVehicle( car ) );
		foreach ( var slots in loaded.Values )
		foreach ( var slot in slots )
		{
			if ( !slot.Car.IsValid() ) continue;
			var position = slot.Car.WorldPosition / PacketReader.UnitsPerMetre;
			bool parkingEnded = !ScenarioAllowed( slot ) && position.DistanceSquared( slot.Position ) <= 5 * 5;
			if ( (parkingEnded || focus.DistanceSquared( position ) > ReleaseRange * ReleaseRange) && !IsOccupied( slot.Car ) )
			{
				slot.Car.Destroy();
				slot.Car = null;
			}
		}

		if ( !AllowNewParking || loaded.Count == 0 ) return;
		if ( population is null )
		{
			population = Task.Run( archive.ReadVehiclePopulation );
			_ = population.ContinueWith( task => WorldSession.StreamingLog.Warning( task.Exception ),
				TaskContinuationOptions.OnlyOnFaulted );
		}
		if ( !population.IsCompletedSuccessfully ) return;

		if ( candidateSlot is not null && !CanPrepare( candidateSlot ) ) ClearCandidates();
		if ( candidateSlot is null ) SelectSlot();
		if ( candidateSlot is null ) return;
		if ( !candidates.MoveNext() )
		{
			candidateSlot.RetryAt = Time.Now + 10;
			ClearCandidates();
			return;
		}

		string name = candidates.Current.Name;
		if ( host.GetByPath( $"mount://gtav/vehicles/{name}.prefab" ) is not VehiclePrefab loader ) return;
		vehicleRequest = new( candidateSlot, ReadVehicle( loader, name ) );
	}

	static async Task<(PrefabFile Prefab, BBox? Bounds)> ReadVehicle( VehiclePrefab loader, string name )
	{
		var prefab = await loader.GetOrCreate() as PrefabFile;
		if ( prefab is null ) return default;

		return (prefab, await loader.ReadParkingBounds( name ));
	}

	bool IndexScenarioParking()
	{
		if ( scenarioIndexed || !scenarioRead.IsCompleted ) return false;
		scenarioIndexed = true;
		if ( scenarioRead.IsFaulted ) WorldSession.StreamingLog.Warning( scenarioRead.Exception );
		if ( !scenarioRead.IsCompletedSuccessfully ) return false;
		foreach ( var region in scenarioRead.Result )
		{
			var bounds = new BBox( new Vector3( region.Min.X, region.Min.Y, region.Min.Z ), new Vector3( region.Max.X, region.Max.Y, region.Max.Z ) );
			scenarioIndex.Add( new WorldArea( region.File, 0, 0, 0, 0, bounds, bounds, null ) );
			scenarioPoints.Add( region.File, region.Points );
		}
		return scenarioPoints.Count > 0;
	}

	void SelectSlot()
	{
		blockedParkingSlot = null;
		var counts = new Dictionary<uint, (int Total, int LowPriority)>();
		int active = released.Count;
		foreach ( var slots in loaded.Values )
		foreach ( var slot in slots )
		{
			if ( !slot.Car.IsValid() ) continue;
			var count = counts.GetValueOrDefault( slot.Schedule );
			counts[slot.Schedule] = (count.Total + 1, count.LowPriority + (slot.Generator.LowPriority ? 1 : 0));
			active++;
		}
		if ( active >= MaxCars ) return;

		VehiclePopulation.Allocation allocation = null;
		float closest = float.PositiveInfinity;
		float closestBlocked = float.PositiveInfinity;
		foreach ( var slots in loaded.Values )
		foreach ( var slot in slots )
		{
			float distance = focus.DistanceSquared( slot.Position );
			if ( (distance >= closest && distance >= closestBlocked) || !CanPrepare( slot ) || slot.RetryAt > Time.Now ) continue;
			int period = Math.Clamp( hour, 0, 23 ) / 2;
			if ( slot.AllocationPeriod != period )
			{
				(slot.Schedule, slot.Allocation) = population.Result.GetAllocation( slot.Generator.Position, hour, multiplayer );
				slot.AllocationPeriod = period;
			}
			var rules = slot.Allocation;
			var count = counts.GetValueOrDefault( slot.Schedule );
			if ( rules is null && slot.Generator.Model == 0 && slot.Generator.Scenario is not { ModelSet: > 0 } ) continue;
			if ( !slot.Generator.IgnoresDensity && rules is not null
				&& (count.Total >= rules.Parked || slot.Generator.LowPriority && count.LowPriority >= rules.LowPriority) ) continue;
			if ( collisionReadiness( slot.Position ) != WorldCollisionReadiness.Ready )
			{
				if ( distance < closestBlocked )
				{
					closestBlocked = distance;
					blockedParkingSlot = slot;
				}
				continue;
			}
			if ( distance >= closest ) continue;
			candidateSlot = slot;
			allocation = rules;
			closest = distance;
		}

		if ( candidateSlot is not null )
			candidates = population.Result.Candidates( candidateSlot.Generator, allocation, random ).GetEnumerator();
	}

	bool CanPrepare( Slot slot )
	{
		float distance = focus.DistanceSquared( slot.Position );
		return slot.Loaded && slot.EnabledByProbability && ScenarioAllowed( slot ) && !slot.Car.IsValid() && distance >= 12 * 12 && distance <= SpawnRange * SpawnRange
			&& slot.Generator.IsActive( hour, multiplayer );
	}

	bool ScenarioAllowed( Slot slot ) => slot.Generator.Scenario is not { } scenario ||
		(scenario.IsActive( hour ) && (scenario.RequiredMap == 0 || previousCatalog.ActiveMapNames.Contains( scenario.RequiredMap )));

	bool TrySpawn( Slot slot, PrefabFile prefab, BBox? modelBounds )
	{
		if ( prefab is null || modelBounds is not { } bounds ) return false;
		const float units = PacketReader.UnitsPerMetre;
		var generator = slot.Generator;
		if ( generator.Model == 0 && (bounds.Size.x >= generator.Width * units || bounds.Size.y >= generator.Length * units) ) return false;

		var rotation = Rotation.FromYaw( MathF.Atan2( generator.OrientY, generator.OrientX ) * (180 / MathF.PI) - 90 );
		var position = slot.Position * units;
		bool alignLeft = (generator.Flags & (1u << 7)) != 0;
		bool alignRight = (generator.Flags & (1u << 8)) != 0;
		if ( alignLeft != alignRight )
		{
			float shift = MathF.Max( 0, (generator.Width * units - bounds.Size.x) / 2 - (float)random.NextDouble() * 0.3f * units );
			position += rotation.Forward * (alignRight ? shift : -shift);
		}
		var trace = root.Scene.Trace;
		var ground = trace.Ray( position + Vector3.Up * (0.7f * units), position - Vector3.Up * (GroundSearchDepth * units) ).Run();
		if ( !ground.Hit || ground.StartedSolid || ground.Normal.z < 0.65f ) return false;

		position.z = ground.HitPosition.z - bounds.Mins.z + 2;
		var hull = new BBox( bounds.Mins + new Vector3( 2 ), bounds.Maxs - new Vector3( 2 ) );
		var overlap = trace.Box( hull, position, position + Vector3.Up ).Rotated( rotation ).Run();
		if ( overlap.StartedSolid || overlap.Hit ) return false;

		var parent = multiplayer ? regions.GetNetworkRegion( position ) : regions.GetGroup( position, "Parked cars" );
		if ( !parent.IsValid() ) return false;
		var bodyRotation = Rotation.FromYaw( VehicleRigLayout.BodyYaw );
		var car = GameObject.Clone( prefab, new Transform( position, rotation * bodyRotation.Inverse ), parent, startEnabled: false );
		if ( !car.IsValid() ) return false;
#if GTAV_STOCK_ENGINE
		if ( !root.Scene.IsEditor && car.GetComponent<BaseChair>( true ).IsValid() )
			car.SetParent( null, true );
#endif
		car.Flags |= GameObjectFlags.NotSaved;
		car.Tags.Add( "gta-parked-car" );
		if ( generator.Scenario.HasValue ) car.Tags.Add( "gta-scenario-parking" );
		var body = car.Children.FirstOrDefault( child => child.Name == "Body" );
		var renderer = body?.GetComponent<ModelRenderer>( true );
		if ( renderer.IsValid() && renderer.Model.IsValid() && SelectPaint( renderer.Model, generator, car.Name ) is { } paint )
			renderer.MaterialGroup = paint;
		var collider = body?.GetComponent<ModelCollider>( true );
		if ( collider.IsValid() && collider.Model?.Physics?.Parts.Count > 0 )
			navigation.TrackBlocker( car, bounds.Transform( new Transform( Vector3.Zero, bodyRotation ) ), null, collider );
		car.Enabled = true;
		if ( multiplayer && !car.NetworkSpawn( (Connection)null ) )
		{
			car.Destroy();
			return false;
		}
		slot.Car = car;
		return true;
	}

	string SelectPaint( Model model, VehicleGenerator generator, string vehicle )
	{
		if ( generator.PrimaryColor >= 0 )
		{
			string authored = VehicleAppearance.GroupName( (byte)generator.PrimaryColor );
			if ( model.GetMaterialGroupIndex( authored ) >= 0 ) return authored;
		}
		if ( host.UsesFactoryPaint( vehicle ) ) return null;

		var paints = Enumerable.Range( 0, model.MaterialGroupCount ).Select( model.GetMaterialGroupName )
			.Where( name => name.StartsWith( "GTA Paint ", StringComparison.Ordinal ) ).ToArray();
		return paints.Length > 0 ? paints[random.Next( paints.Length )] : null;
	}

	void Release( Slot slot )
	{
		if ( KeepVehicle( slot.Car ) ) released.Add( slot.Car );
		slot.Car = null;
	}

	bool KeepVehicle( GameObject car )
	{
		if ( !car.IsValid() ) return false;
		if ( focus.DistanceSquared( car.WorldPosition / PacketReader.UnitsPerMetre ) <= ReleaseRange * ReleaseRange
			|| IsOccupied( car ) )
			return true;

		car.Destroy();
		return false;
	}

	static bool IsOccupied( GameObject car ) => car.GetComponentsInChildren<BaseChair>().Any( seat => seat.IsOccupied );

	void ClearCandidates()
	{
		candidates?.Dispose();
		candidates = null;
		candidateSlot = null;
	}

	void Clear( bool preserveOccupied = false )
	{
		blockedParkingSlot = null;
		focus.Clear();
		foreach ( var slots in loaded.Values )
		foreach ( var slot in slots )
		{
			if ( preserveOccupied ) Release( slot );
			else if ( slot.Car.IsValid() ) slot.Car.Destroy();
		}
		if ( preserveOccupied ) released.RemoveAll( car => !KeepVehicle( car ) );
		else
		{
			foreach ( var car in released )
				if ( car.IsValid() ) car.Destroy();
			released.Clear();
		}
		loaded.Clear();
		wanted.Clear();
		queue.Clear();
		origin.Clear();
		ClearCandidates();
	}

	public void Dispose()
	{
		Clear();
		if ( scenarioRead is { } scenarioTask )
			_ = scenarioTask.ContinueWith( task => _ = task.Exception, TaskContinuationOptions.OnlyOnFaulted );
		if ( mapRead is { } read )
			_ = read.ContinueWith( task => _ = task.Exception, TaskContinuationOptions.OnlyOnFaulted );
		if ( vehicleRequest is { } request )
			_ = request.Read.ContinueWith( task => _ = task.Exception, TaskContinuationOptions.OnlyOnFaulted );
		mapRead = null;
		vehicleRequest = null;
	}
}
