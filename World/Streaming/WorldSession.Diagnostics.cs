using Sandbox;
using Sandbox.Mounting;
using static GtaV.WorldStreamingPanel;

namespace GtaV;

internal sealed partial class WorldSession
{
	[ConVar( "gtav_streaming_debug", Min = 0, Max = 2, Help = "GTA world streaming panel: 0 off, 1 interactive, 2 read-only." )]
	public static int StreamingDebug { get; set; }

	GameObject debugObject;
	WorldStreamingPanel debugPanel;

	void UpdateStreamingPanel()
	{
		if ( StreamingDebug == 0 || render is null )
		{
			CloseStreamingPanel();
			return;
		}

		if ( !debugObject.IsValid() )
		{
			debugObject = new GameObject( owner, true, "GTA World Streaming Panel" )
			{
				Flags = GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked | GameObjectFlags.Hidden
			};
			var screen = debugObject.Components.Create<ScreenPanel>();
			screen.ZIndex = 500;
			debugPanel = screen.GetPanel().AddChild( new WorldStreamingPanel() );
		}
		debugPanel.SetInteractive( StreamingDebug == 1 );
	}

	void CloseStreamingPanel()
	{
		if ( debugObject.IsValid() ) debugObject.Destroy();
		debugObject = null;
		debugPanel = null;
	}

	(string, string)[] GetStreamingRows( Vector3? camera )
	{
		var catalogState = requestedCatalog.Status switch
		{
			System.Threading.Tasks.TaskStatus.RanToCompletion => "Ready",
			System.Threading.Tasks.TaskStatus.Faulted => "Failed",
			System.Threading.Tasks.TaskStatus.Canceled => "Canceled",
			_ => "Loading"
		};

		return debugPanel.Selected switch
		{
			Tab.Overview =>
			[
				("World catalog", catalogState),
				("Frame (avg / peak)", debugPanel.FrameTime),
				("Stream update (avg / peak)", debugPanel.StreamTime),
				("Collision areas decoded", $"{physics.DecodedAreaCount:N0}"),
				("Render objects active", $"{render.ActiveCount:N0}"),
				("Prop objects active", $"{props.ActiveCount:N0}"),
				("Camera (GTA metres)", camera is { } eye ? FormatPosition( eye / PacketReader.UnitsPerMetre ) : "—")
			],
			Tab.Render =>
			[
				("Maps loaded / wanted", render.MapProgress),
				("Map reads pending", $"{render.MapReads:N0}"),
				("Objects active / wanted", render.PlacementProgress),
				("Placement queue entries", $"{render.QueuedCount:N0}"),
				("Placements preparing", $"{render.PreparingCount:N0}"),
				("Objects waiting for removal", $"{render.RetiringCount:N0}"),
				("Instancing batches active", $"{render.RenderedBatchCount:N0}")
			],
			Tab.Collision =>
			[
				("Areas decoded / wanted", $"{physics.DecodedAreaCount:N0} / {physics.WantedAreaCount:N0}"),
				("Area reads pending", $"{physics.PendingAreaCount:N0}"),
				("Chunks queued for activation", $"{physics.QueuedChunkCount:N0}"),
				("Areas in idle cache", $"{physics.CachedAreaCount:N0}"),
				("Focus points", $"{physical.Count:N0}"),
				("All focus points ready", catalog is null || physical.Count == 0 ? "—" :
					physical.TrueForAll( position => IsCollisionReady( position * PacketReader.UnitsPerMetre ) ) ? "Yes" : "No")
			],
			Tab.Props =>
			[
				("Maps loaded / wanted", props.MapProgress),
				("Map reads pending", $"{props.MapReads:N0}"),
				("Objects active / wanted", props.PlacementProgress),
				("Placement queue entries", $"{props.QueuedCount:N0}"),
				("Placements preparing", $"{props.PreparingCount:N0}"),
				("Objects waiting for removal", $"{props.RetiringCount:N0}")
			],
			Tab.Navigation =>
			[
				("Tiles resident", $"{navigation.ResidentCount:N0}"),
				("Tile requests", $"{navigation.RequestCount:N0}"),
				("Tile read pending", navigation.ReadPending ? "Yes" : "No"),
				("Focus points", $"{navigationFocus.Count:N0}")
			],
			Tab.Vehicles => GetVehicleStreamingRows(),
			Tab.Interiors => GetInteriorStreamingRows( camera ),
			Tab.Ladders =>
			[
				("Maps loaded", $"{ladders.LoadedMapCount:N0}"),
				("Maps queued", $"{ladders.QueuedMapCount:N0}"),
				("Map read pending", ladders.MapReadPending ? "Yes" : "No"),
				("Interaction focus points", $"{interaction.Count:N0}")
			],
			Tab.Water =>
			[
				("Local regions active", $"{waterBodies.Count:N0}"),
				("Local regions queued", $"{pendingWater.Count:N0}"),
				("Distant surface", distantSea is null ? "Inactive" : "Active")
			],
			Tab.Reflections =>
			[
				("Local reflections", WorldReflectionProbes.Enabled ? "Enabled" : "Disabled"),
				("Local probes", $"{reflectionProbes.ProbeCount:N0}"),
				("Probes waiting for geometry", $"{reflectionProbes.AwaitingCoverageCount:N0}")
			],
			_ => []
		};
	}

	(string, string)[] GetInteriorStreamingRows( Vector3? camera )
	{
		var visual = render.GetInteriorCounts();
		var physical = props.GetInteriorCounts();
		int rooms = 0, visibleRooms = 0, cameraInteriors = 0;
		foreach ( var interior in scene.GetAllComponents<GtaInteriorVisibility>() )
		{
			if ( !interior.GameObject.IsAncestor( owner ) ) continue;
			rooms += System.Math.Max( 0, interior.Rooms.Count - 1 );
			visibleRooms += interior.VisibleRoomCount;
			if ( camera is { } eye && interior.FindRoom( eye ) > 0 ) cameraInteriors++;
		}

		return
		[
			("Render instances active / wanted", $"{visual.Active:N0} / {visual.Wanted:N0}"),
			("Render placements preparing", $"{visual.Preparing:N0}"),
			("Physics instances active / wanted", $"{physical.Active:N0} / {physical.Wanted:N0}"),
			("Physics placements preparing", $"{physical.Preparing:N0}"),
			("Rooms visible by portals / loaded", $"{visibleRooms:N0} / {rooms:N0}"),
			("Interiors containing the camera", camera.HasValue ? $"{cameraInteriors:N0}" : "?")
		];
	}

	(string, string)[] GetVehicleStreamingRows()
	{
		var detail = GtaVehicleDetail.CountParts( scene );
		return
		[
			("Generator areas loaded / queued", $"{vehicles.LoadedAreaCount:N0} / {vehicles.QueuedAreaCount:N0}"),
			("Generator / spawn read pending", $"{(vehicles.MapReadPending ? "Yes" : "No")} / {(vehicles.VehicleReadPending ? "Yes" : "No")}"),
			("Vehicle parts visible / hidden", $"{detail.Visible:N0} / {detail.Hidden:N0}")
		];
	}

	static string FormatPosition( Vector3 point ) => $"{point.x:N0}, {point.y:N0}, {point.z:N0}";
}
