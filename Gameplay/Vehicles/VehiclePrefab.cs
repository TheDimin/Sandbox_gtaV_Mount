using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using GtaV.ManagedReader;
using Sandbox;
using Sandbox.Mounting;

namespace GtaV;

internal sealed partial class VehiclePrefab( VehicleArchetypes.Definition definition ) : ResourceLoader<GtaMount>
{
	static readonly ConditionalWeakTable<Model, VehicleDoors.Door[]> doorDefinitions = new();

	internal static void RegisterDoors( Model model, VehicleDoors.Door[] doors ) => doorDefinitions.AddOrUpdate( model, doors );

	void TagVehicleType( GameObject root )
	{
		const string prefix = "VEHICLE_TYPE_";
		if ( definition.Type?.StartsWith( prefix, StringComparison.OrdinalIgnoreCase ) == true )
			root.Tags.Add( "gta-vehicle-type-" + definition.Type[prefix.Length..].ToLowerInvariant() );
	}

	protected override async Task<object> LoadAsync()
	{
		string model = definition.Model.ToLowerInvariant();
		string prefix = $"mount://gtav/models/fragments/{model}";
		if ( !definition.IsCar && !definition.IsTwoWheeler ) return await LoadFragmentPrefab( prefix );

		Host.WarmVehicleAudio();
		var bodyTask = LoadModelAsync( $"{prefix}/body.vmdl" );
		var wheelTask = LoadModelAsync( $"{prefix}/wheel.vmdl" );
		var rearWheelTask = LoadModelAsync( $"{prefix}/wheel_rear.vmdl" );
		var handlingTask = Host.ReadVehicleHandlingAsync( model );
		try
		{
			await Task.WhenAll( bodyTask, wheelTask, rearWheelTask, handlingTask );
		}
		catch ( Exception exception ) when ( exception is not OperationCanceledException and not OutOfMemoryException )
		{
			await GameTask.MainThread();
			Log.Warning( exception, $"Could not build the GTA road rig for {model}. Loading its complete fragment." );
			return await LoadFragmentPrefab( prefix );
		}
		await GameTask.MainThread();

		var body = bodyTask.Result;
		var wheel = wheelTask.Result;
		if ( body is not { IsError: false, MeshCount: > 0 } || wheel is not { IsError: false, MeshCount: > 0 } )
			return await LoadFragmentPrefab( prefix );

		if ( !HasChassisCollision( body ) && !CanGenerateHull )
			return await LoadFragmentPrefab( prefix );

		if ( handlingTask.Result is not { } handling )
		{
			MountDiagnostics.Fallback( $"No supported GTA handling record for {model}." );
			return await LoadFragmentPrefab( prefix );
		}

		var rearModel = rearWheelTask.Result;
		if ( !TryReadWheel( wheel, handling.Mass, out var front ) )
		{
			MountDiagnostics.Fallback( $"GTA vehicle {model} has invalid wheel dimensions." );
			return await LoadFragmentPrefab( prefix );
		}
		if ( !TryReadWheel( rearModel, handling.Mass, out var rear ) )
		{
			if ( definition.IsTwoWheeler ) return await LoadFragmentPrefab( prefix );
			rear = front;
		}

		if ( definition.IsTwoWheeler )
		{
			var bikeAppearance = Host.ReadVehicleAppearance();
			var bikeLights = bikeAppearance.Lights( model );
			var cookie = LoadLightCookie( bikeLights.Head.Texture );
			var rider = Host.ReadBikeRiderPoseAsync( definition.Seats.FirstOrDefault( seat => seat.Driver )?.RidingDictionary );
			await Task.WhenAll( cookie, rider );
			await GameTask.MainThread();
			return BuildBike( model, body, front, rear, handling, BeamValues( bikeLights.Head ), BeamColor( bikeLights.Head ),
				cookie.Result, BeamValues( bikeLights.Tail ), BeamColor( bikeLights.Tail ), bikeAppearance.Siren( model ), rider.Result )
				?? await LoadFragmentPrefab( prefix );
		}

		var doors = await LoadDoorsAsync( body, prefix );
		var appearance = Host.ReadVehicleAppearance();
		var lighting = appearance.Lights( model );
		var neon = appearance.Lighting.Underglow;
		var highBeam = appearance.Lighting.HighBeam;
		var headCookiePath = Host.FindGraphicsTexture( lighting.Head.Texture )?.Path;
		await GameTask.MainThread();
		var wheelNames = VehicleRigLayout.RoadWheelSockets( body.Attachments.All.Select( attachment => attachment.Name ) );
		if ( wheelNames.Length == 0 || handling.HasTracks )
			return BuildRoadChassis( body, front, rear, handling, doors );

		bool multiAxle = wheelNames.Length > 4;
		var controllerType = Game.TypeLibrary.GetType( multiAxle ? "MultiAxleVehicle" : "FourWheelVehicle", exactFullName: true );
		var wheelType = Game.TypeLibrary.GetType( "VehicleWheelGib", exactFullName: true );
		var seatType = Game.TypeLibrary.GetType( "GtaVehicleSeat", exactFullName: true );
		var entryType = Game.TypeLibrary.GetType( "GtaVehicleEntry", exactFullName: true );
		var cameraType = Game.TypeLibrary.GetType( "VehicleCamera", exactFullName: true );
		var focusType = Game.TypeLibrary.GetType( "GtaVehicleFocus", exactFullName: true );
		if ( multiAxle && controllerType is null )
			return BuildRoadChassis( body, front, rear, handling, doors );
#if GTAV_STOCK_ENGINE
		if ( !multiAxle && controllerType?.GetProperty( "Seat" ) is not null && controllerType.GetMethod( "ApplyMountedGtaTravel" ) is null )
			return await BuildStockCar( body, front, rear, handling, controllerType, cameraType );
#endif
		if ( controllerType is null || wheelType is null || seatType is null || entryType is null || cameraType is null || focusType is null )
			return await LoadFragmentPrefab( prefix );

		var wheelCenters = new Vector3[wheelNames.Length];
		System.Span<System.Numerics.Vector3> gtaCenters = stackalloc System.Numerics.Vector3[wheelNames.Length];
		for ( int i = 0; i < wheelCenters.Length; i++ )
		{
			if ( body.Attachments.GetTransform( wheelNames[i] ) is not { } attachment ) return await LoadFragmentPrefab( prefix );
			wheelCenters[i] = attachment.Position;
			var center = attachment.Position;
			gtaCenters[i] = new( center.x, center.y, center.z );
		}
		if ( !VehicleRigLayout.HasRoadWheelLayout( gtaCenters ) )
		{
			MountDiagnostics.Fallback( $"GTA vehicle {model} has an invalid road-wheel layout." );
			return await LoadFragmentPrefab( prefix );
		}
		if ( !System.Array.Exists( definition.Seats, seat => seat.Driver && body.Attachments.GetTransform( seat.Bone ).HasValue ) ) return await LoadFragmentPrefab( prefix );

		var builder = new PrefabBuilder().WithName( Path ).WithMetadata( "Title", model )
			.WithMetadata( "PreviewModel", body.ResourcePath );
		using ( builder.Scope() )
		{
			var root = new GameObject( true, model );
			TagVehicleType( root );
			root.AddComponent<GtaVehicleDetail>();
			var bodyObject = new GameObject( root, true, "Body" );
			bodyObject.LocalRotation = Rotation.FromYaw( VehicleRigLayout.BodyYaw );
			var cabin = GetBoardingCabin( body, doors );
			AddBody( bodyObject, body, doors, cabin );
			root.AddComponent<Rigidbody>();
			root.Components.Create( cameraType );
			root.Components.Create( entryType );
			root.Components.Create( focusType );
			var controller = root.Components.Create( controllerType );
			controllerType.GetProperty( "MountedModel" )?.SetValue( controller, definition.Model.ToLowerInvariant() );
			controllerType.GetMethod( "ApplyMountedGtaLights" )?.Invoke( controller,
				[BeamValues( lighting.Head ), BeamColor( lighting.Head ), headCookiePath, BeamValues( lighting.Tail ), BeamColor( lighting.Tail ),
					BeamValues( lighting.Reverse ), BeamColor( lighting.Reverse ),
					new Vector3( lighting.Head.Falloff, lighting.Tail.Falloff, lighting.Reverse.Falloff ),
					new Vector4( neon.Intensity, neon.Radius, neon.SideExtent, neon.EndExtent ),
					new Vector3( neon.ClipHeight, neon.FadeDistance, neon.Falloff )] );
			controllerType.GetProperty( "GtaHighBeam" )?.SetValue( controller,
				new Vector4( highBeam.Intensity, highBeam.Distance, highBeam.CoronaIntensity, highBeam.CoronaSize ) );
			controllerType.GetMethod( "ApplyMountedGtaCoronas" )?.Invoke( controller,
				[CoronaValues( lighting.HeadCorona ), Color.FromRgb( lighting.HeadCorona.Color ),
					CoronaValues( lighting.TailCorona ), Color.FromRgb( lighting.TailCorona.Color ),
					CoronaValues( lighting.BrakeCorona ), Color.FromRgb( lighting.BrakeCorona.Color ),
					CoronaValues( lighting.ReverseCorona ), Color.FromRgb( lighting.ReverseCorona.Color )] );
			if ( Game.TypeLibrary.GetType( "VehicleLights", exactFullName: true ) is { } lightControlType )
				lightControlType.GetProperty( "Vehicle" ).SetValue( root.Components.Create( lightControlType ), controller );
			if ( multiAxle )
				controllerType.GetProperty( "WheelMounts" ).SetValue( controller, wheelCenters.Select( position => bodyObject.LocalRotation * position ).ToArray() );
			controllerType.GetMethod( "ApplyMountedGtaDamage" )?.Invoke( controller,
				[definition.DefaultBodyHealth, handling.CollisionDamageMultiplier ?? -1f, handling.WeaponDamageMultiplier ?? -1f] );
			controllerType.GetProperty( "WheelGibModel" ).SetValue( controller, front.Model );
			controllerType.GetProperty( "RearWheelGibModel" ).SetValue( controller, rear.Model );
			controllerType.GetMethod( "ApplyMountedGtaWheels" ).Invoke( controller, [front.Dimensions, rear.Dimensions] );
			controllerType.GetProperty( "WheelObstacleCollisions" ).SetValue( controller, true );
			controllerType.GetMethod( "ApplyMountedGtaHandling" ).Invoke( controller,
				[handling.Mass, handling.DriveBiasFront, handling.BrakeBiasFront, handling.SteeringLock,
					handling.TractionPeak, handling.TractionSliding, handling.TractionLateral] );
			controllerType.GetMethod( "ApplyMountedGtaHandbrake" ).Invoke( controller,
				[handling.HandbrakeForce, (handling.HandlingFlags & 0x10) != 0, (handling.HandlingFlags & 0x40) != 0] );
			controllerType.GetMethod( "ApplyMountedGtaRoadForces" ).Invoke( controller, [handling.InitialDragCoefficient, handling.TractionBiasFront] );
			controllerType.GetMethod( "ApplyMountedGtaTractionLoss" )?.Invoke( controller,
				[handling.SurfaceTractionLoss, handling.LowSpeedTractionLoss] );
			controllerType.GetMethod( "ApplyMountedGtaAerodynamics" )?.Invoke( controller,
				[handling.DownforceModifier, handling.UsesDownforceBias, handling.HandlingFlags] );
			controllerType.GetMethod( "ApplyMountedGtaClutch" )?.Invoke( controller,
				[handling.DriveInertia, handling.UpshiftClutchRate, handling.DownshiftClutchRate] );
			var center = VehicleRigLayout.ToSandboxAxes( handling.CentreOfMass );
			var inertia = handling.InertiaMultiplier;
			controllerType.GetMethod( "ApplyMountedGtaMassDistribution" ).Invoke( controller,
				[new Vector3( center.X, center.Y, center.Z ) * PacketReader.UnitsPerMetre,
					new Vector3( inertia.Y, inertia.X, inertia.Z )] );
			controllerType.GetMethod( "ApplyMountedGtaTravel" ).Invoke( controller,
				[handling.FlatSpeedKph, handling.Gears, handling.SuspensionUpperMetres, handling.SuspensionLowerMetres,
					handling.DriveForce, handling.BrakeForce] );
			const uint closeRatioGearbox = 0x00200000u;
			bool closeRatio = (handling.AdvancedFlags & closeRatioGearbox) != 0;
			bool lowSpeedTorque = definition.HasFlag( "FLAG_INCREASE_LOW_SPEED_TORQUE" );
			if ( closeRatio || lowSpeedTorque )
				controllerType.GetMethod( "ApplyMountedGtaGearProgression" )?.Invoke( controller, [closeRatio, lowSpeedTorque] );
			controllerType.GetMethod( "ApplyMountedGtaSuspension" ).Invoke( controller,
				[handling.SuspensionForce, handling.CompressionDamping, handling.ReboundDamping, handling.SuspensionBiasFront,
					handling.AntiRollForce, handling.AntiRollBiasFront] );

			for ( int i = 0; i < wheelCenters.Length; i++ )
			{
				var stockWheel = i < 2 ? front : rear;
				var child = new GameObject( root, true, wheelNames[i] );
				child.LocalPosition = bodyObject.LocalRotation * wheelCenters[i];
				child.LocalRotation = Rotation.FromYaw( i % 2 == 0 ? -90 : 90 );
				AddWheelCollider( child, stockWheel );
				var wheelBody = child.AddComponent<Rigidbody>();
				wheelBody.MassOverride = stockWheel.Dimensions.z;
				wheelBody.MotionEnabled = false;
				var gib = child.Components.Create( wheelType );
				wheelType.GetProperty( "Index" ).SetValue( gib, i );
				wheelType.GetProperty( "Model" ).SetValue( gib, stockWheel.Model );
			}

			var bounds = body.RenderBounds;
			float exitHeight = bounds.Mins.z;
			for ( int i = 0; i < wheelCenters.Length; i++ )
				exitHeight = System.Math.Min( exitHeight, wheelCenters[i].z - (i < 2 ? front : rear).Dimensions.x );

			AddSeats( root, bodyObject, body, exitHeight, seatType, controller, cabin );
		}
		return builder.Create();
	}

	static Vector4 BeamValues( VehicleLighting.Beam beam ) => new( beam.Intensity, beam.Range * PacketReader.UnitsPerMetre, beam.Inner, beam.Outer );
	static Color BeamColor( VehicleLighting.Beam beam ) => Color.FromRgb( beam.Color & 0xffffff );
	static Vector4 CoronaValues( VehicleLighting.Corona corona ) => new( corona.Size * PacketReader.UnitsPerMetre,
		corona.FarSize * PacketReader.UnitsPerMetre, corona.Intensity, corona.FarIntensity );

	async Task<Texture> LoadLightCookie( string name )
	{
		if ( string.IsNullOrWhiteSpace( name ) ) return null;
		var asset = Host.FindGraphicsTexture( name );
		return asset is not null ? await asset.GetOrCreate() as Texture : null;
	}

	object BuildRoadChassis( Model body, Wheel front, Wheel rear, VehicleHandling handling, DoorRig doors )
	{
		var builder = new PrefabBuilder().WithName( Path ).WithMetadata( "Title", definition.Model )
			.WithMetadata( "PreviewModel", body.ResourcePath );
		using ( builder.Scope() )
		{
			var root = new GameObject( true, definition.Model );
			TagVehicleType( root );
			root.AddComponent<GtaVehicleDetail>();
			var chassis = new GameObject( root, true, "Body" );
			chassis.LocalRotation = Rotation.FromYaw( VehicleRigLayout.BodyYaw );
			AddBody( chassis, body, doors );
			var rigidbody = root.AddComponent<Rigidbody>();
			rigidbody.MassOverride = handling.Mass;
			float exitHeight = body.RenderBounds.Mins.z;
			foreach ( var socket in body.Attachments.All )
			{
				if ( !socket.Name.StartsWith( "wheel_", StringComparison.Ordinal ) ) continue;
				bool isFront = socket.Name is "wheel_lf" or "wheel_rf";
				var wheel = isFront ? front : rear;
				var child = new GameObject( root, true, socket.Name );
				child.LocalPosition = chassis.LocalRotation * socket.WorldTransform.Position;
				child.LocalRotation = Rotation.FromYaw( socket.Name.StartsWith( "wheel_r", StringComparison.Ordinal ) ? 90 : -90 );
				AddWheelVisual( child, wheel.Model );
				AddWheelCollider( child, wheel );
				exitHeight = Math.Min( exitHeight, child.LocalPosition.z - wheel.Dimensions.x );
			}
			var seatType = Game.TypeLibrary.GetType( "GtaVehicleSeat", exactFullName: true );
			var entryType = Game.TypeLibrary.GetType( "GtaVehicleEntry", exactFullName: true );
			if ( entryType is not null ) root.Components.Create( entryType );
			if ( seatType is not null ) AddSeats( root, chassis, body, exitHeight, seatType, null );
		}
		return builder.Create();
	}

	sealed record DoorRig( TypeDescription ComponentType, (VehicleDoors.Door Definition, Vector3[][] Hulls)[] Doors );

	async Task<DoorRig> LoadDoorsAsync( Model body, string prefix )
	{
		if ( !doorDefinitions.TryGetValue( body, out var definitions ) ||
			Host.GetByPath( $"{prefix}/body.vmdl" ) is not AssetLoader asset ) return null;
		var type = Game.TypeLibrary.GetType( "GtaVehicleDoor", exactFullName: true );
		if ( type is null ) return null;

		var doors = await Task.Run( () => definitions.Select( door =>
		{
			using var data = Host.Read( asset.SourceEntry with { Kind = Kind.VehicleDoorCollision, Member = (uint)door.Index + 1 } );
			int count = -data.ReadInt32();
			var hulls = new Vector3[Math.Max( count, 0 )][];
			for ( int i = 0; i < hulls.Length; i++ )
			{
				hulls[i] = new Vector3[data.ReadInt32()];
				for ( int j = 0; j < hulls[i].Length; j++ ) hulls[i][j] = data.Vector() * PacketReader.UnitsPerMetre;
			}
			return (Definition: door, Hulls: hulls);
		} ).Where( door => door.Hulls.Length > 0 ).ToArray() );
		await GameTask.MainThread();
		return doors.Length == 0 ? null : new( type, doors );
	}

	void AddBody( GameObject bodyObject, Model body, DoorRig rig, BoardingCabin cabin = null )
	{
		if ( cabin is not null )
			AddCabinCollision( bodyObject, body.RenderBounds, cabin );
		else
			AddChassisCollider( bodyObject, body );
		bool hasSuspensionBones = body.Bones.AllBones.Any( bone => bone.Name.StartsWith( "hub_", StringComparison.Ordinal )
			|| bone.Name.StartsWith( "suspension_", StringComparison.Ordinal ) || bone.Name.StartsWith( "spring_", StringComparison.Ordinal ) );
		bool hasSteeringWheel = definition.IsCar && (body.Bones.GetBone( "steeringwheel" ) ?? body.Bones.GetBone( "steering_wheel" )) is not null;
		if ( rig is null && !hasSuspensionBones && !definition.IsTwoWheeler && !hasSteeringWheel )
		{
			var staticRenderer = bodyObject.AddComponent<ModelRenderer>();
			staticRenderer.Model = body;
			ApplyStockPaint( staticRenderer );
			return;
		}

		var renderer = bodyObject.AddComponent<SkinnedModelRenderer>();
		renderer.UseAnimGraph = false;
		renderer.Model = body;
		ApplyStockPaint( renderer );
		var boardingPanels = cabin is not null ? new Dictionary<string, Component>() : null;
		foreach ( var (door, hulls) in rig?.Doors ?? [] )
		{
			string name = VehicleDoors.Names[door.Index];
			var panel = new GameObject( bodyObject, true, name );
			panel.Network.Flags |= NetworkFlags.NoTransformSync;
			foreach ( var points in hulls )
			{
				var collider = panel.AddComponent<HullCollider>();
				collider.Type = HullCollider.PrimitiveType.Points;
				collider.Points = points.ToList();
			}
			var interaction = panel.Components.Create( rig.ComponentType );
			rig.ComponentType.GetProperty( "Body" ).SetValue( interaction, renderer );
			rig.ComponentType.GetProperty( "BoneName" ).SetValue( interaction, name );
			rig.ComponentType.GetProperty( "Pivot" ).SetValue( interaction, (Vector3)door.Pivot * PacketReader.UnitsPerMetre );
			rig.ComponentType.GetProperty( "Axis" ).SetValue( interaction, ((Vector3)door.Axis).Normal );
			rig.ComponentType.GetProperty( "Slides" ).SetValue( interaction, door.Slides );
			rig.ComponentType.GetProperty( "Travel" ).SetValue( interaction, door.Travel * (door.Slides ? PacketReader.UnitsPerMetre : 180f / MathF.PI) );
			bool hasSeat = cabin is null && definition.Seats.Any( seat => body.Attachments.GetTransform( seat.Bone ).HasValue
				&& seat.Doors.Any( entry => entry.Bone == name && (entry.ViaSeat is null || body.Attachments.GetTransform( entry.ViaSeat ).HasValue) ) );
			rig.ComponentType.GetProperty( "HasSeatEntry" ).SetValue( interaction, hasSeat );
			if ( cabin?.OpenPanelsBlockPassage == true && cabin.Doorways.Any( doorway => doorway.Panel == name ) )
				rig.ComponentType.GetProperty( "WalkThroughWhenOpen" ).SetValue( interaction, true );
			boardingPanels?.Add( name, interaction );
		}

		foreach ( var doorway in cabin?.Doorways ?? [] )
		{
			if ( doorway.SecondPanel is not null ) PairPanels( doorway.Panel, doorway.SecondPanel );
		}

		void PairPanels( string first, string second )
		{
			if ( boardingPanels is null || !boardingPanels.TryGetValue( first, out var a )
				|| !boardingPanels.TryGetValue( second, out var b ) ) return;
			var property = rig.ComponentType.GetProperty( "PairedPanel" );
			property.SetValue( a, b );
			property.SetValue( b, a );
		}
	}

	void AddSeats( GameObject root, GameObject bodyObject, Model body, float exitHeight, TypeDescription seatType, Component controller,
		BoardingCabin cabin = null, ManagedArchive.BikeRiderPose riderPose = null )
	{
		var bounds = body.RenderBounds;
		foreach ( var slot in definition.Seats )
		{
			string name = slot.Bone;
			var attachment = body.Attachments.GetTransform( name );
			var bench = attachment.HasValue ? null : GetIssiRearSeat( body, name );
			if ( attachment is null && bench is null ) continue;
			var seatPosition = attachment?.Position ?? bench.Value.Position;
			bool driver = slot.Driver && controller is not null;
			var seatObject = new GameObject( root, true, name );
			seatObject.LocalPosition = bodyObject.LocalRotation * seatPosition;
			var doors = bench is { } rear ? new[] { rear.Door } : slot.Doors.Where( door => door.ViaSeat is null || body.Attachments.GetTransform( door.ViaSeat ).HasValue ).ToArray();
			if ( cabin is not null )
			{
				var doorway = cabin.Doorways.MinBy( doorway => Vector3.DistanceBetweenSquared( seatPosition, DoorwayCenter( doorway, cabin.HalfWidth ) ) );
				doors = [new( doorway.Panel, doorway.Left ? "SIDE_LEFT" : "SIDE_RIGHT" )];
			}
			var entries = new Vector3[doors.Length];
			var exits = new Vector3[doors.Length];
			for ( int i = 0; i < doors.Length; i++ )
			{
				var door = doors[i];
				bool left = door.Side == "SIDE_LEFT";
				var socket = string.IsNullOrEmpty( door.Bone ) ? null : body.Attachments.GetTransform( door.Bone );
				var approach = door.ViaSeat is null ? seatPosition : body.Attachments.GetTransform( door.ViaSeat ).Value.Position;
				var point = socket?.Position ?? approach.WithX( left ? bounds.Mins.x : bounds.Maxs.x );
				if ( cabin is not null )
					point = DoorwayCenter( cabin.Doorways.First( doorway => doorway.Panel == door.Bone ), cabin.HalfWidth );
				else if ( definition.IsCar ) point.y = approach.y;
				var usePoint = bench.HasValue ? point.WithY( seatPosition.y ) : point;
				var entry = bodyObject.LocalRotation * usePoint;
				entries[i] = entry - seatObject.LocalPosition;
				if ( definition.IsCar && cabin is null )
				{
					var trigger = root.AddComponent<BoxCollider>();
					trigger.IsTrigger = true;
					trigger.Center = entry;
					trigger.Scale = new Vector3( 24, 8, 24 );
				}
				var outside = VehicleRigLayout.SeatExit( new( point.x, point.y, point.z ), left, exitHeight, 24f );
				exits[i] = new Vector3( outside.X, outside.Y, outside.Z ) - seatObject.LocalPosition;
			}

			var seat = (BaseChair)seatObject.Components.Create( seatType );
			if ( cabin is not null )
			{
				var target = seatObject.AddComponent<BoxCollider>();
				target.IsTrigger = true;
				target.Center = Vector3.Up * 14f;
				target.Scale = new Vector3( 22, 22, 28 );
				seatType.GetProperty( "UseSeatDirectly" ).SetValue( seat, true );
			}
			if ( definition.IsTwoWheeler )
			{
				seat.SitPose = BaseChair.AnimatorSitPose.ChairForward;
			}
			if ( definition.IsCar || definition.IsTwoWheeler )
			{
#if GTAV_STOCK_ENGINE
				seat.SeatPosition = new GameObject( seatObject, true, "Seat position" ) { LocalPosition = new Vector3( definition.IsCar ? 4 : 0, 0, -16 ) };
#else
				seat.SeatOffset = new Transform( new Vector3( definition.IsCar ? 4 : 0, 0, -16 ) );
#endif
				seat.SitHeight = -0.65f;
			}
#if GTAV_STOCK_ENGINE
			seat.EyePosition = new GameObject( seatObject, true, "Eye position" ) { LocalPosition = Vector3.Up * 24f };
			seat.ExitPoints = exits.Select( offset => new GameObject( seatObject, true, "Exit" ) { LocalPosition = offset } ).ToArray();
#else
			seat.EyeOffset = new Transform( Vector3.Up * 24f );
			seat.LocalExitPoints = exits;
#endif
			seat.TooltipTitle = driver ? "Drive" : bench.HasValue ? "Ride in back" : "Ride";
			seat.TooltipIcon = definition.IsTwoWheeler ? "two_wheeler" : "directions_car";
			seatType.GetProperty( "LocalEntries" ).SetValue( seat, entries );
			seatType.GetProperty( "IndirectEntryIndices" ).SetValue( seat, Enumerable.Range( 0, doors.Length ).Where( i => doors[i].ViaSeat is not null ).ToArray() );
			seatType.GetProperty( "DrivesVehicle" ).SetValue( seat, driver );
			if ( driver )
			{
				Game.TypeLibrary.GetType( controller.GetType() ).GetProperty( "Seat" ).SetValue( controller, seat );
				if ( definition.IsTwoWheeler )
				{
					seatType.GetProperty( "RiderSteerSmoothing" ).SetValue( seat, slot.SteeringSmoothing );
					seatType.GetProperty( "RestrictedRiderLean" ).SetValue( seat, slot.RestrictedLean );
					if ( riderPose is not null )
						seatType.GetProperty( "RiderPitchRange" ).SetValue( seat, riderPose.PitchRange );
				}
				AddDriverContacts( bodyObject, body, seat, seatType, controller, seatPosition, riderPose );
			}

		}
	}

	void AddDriverContacts( GameObject bodyObject, Model body, BaseChair seat, TypeDescription seatType,
		Component controller, Vector3 seatPosition, ManagedArchive.BikeRiderPose riderPose )
	{
		var bounds = body.RenderBounds;
		var basis = bodyObject.LocalRotation;
		bool bike = definition.IsTwoWheeler;
		var pivotPosition = Contact( "handlebars", "forks_u", "steeringwheel", "steering_wheel" );
		var leftGrip = Contact( "hbgrip_l" );
		var rightGrip = Contact( "hbgrip_r" );
		if ( bike ) seatType.GetProperty( "Bike" ).SetValue( seat, controller );
		if ( pivotPosition is { } center )
		{
			seatType.GetProperty( "LocalGripPivot" ).SetValue( seat, basis * (center - seatPosition) );
			if ( !bike && bodyObject.GetComponent<SkinnedModelRenderer>() is { } renderer )
				seatType.GetProperty( "SteeringRenderer" ).SetValue( seat, renderer );

			var fallback = bike
				? new Vector3( Math.Clamp( bounds.Size.x * 0.41f, 7f, 15f ), -5f, Math.Clamp( bounds.Maxs.z - center.z - 8f, 2f, 17f ) )
				: new Vector3( 6f, -1f, 2f );
			leftGrip ??= center + fallback.WithX( -fallback.x );
			rightGrip ??= center + fallback;
		}

		if ( leftGrip is { } left ) AddTarget( "LocalLeftHand", left );
		if ( rightGrip is { } right ) AddTarget( "LocalRightHand", right );
		if ( bike && leftGrip is { } gripL && rightGrip is { } gripR )
		{
			var reach = (gripL + gripR) * 0.5f - seatPosition;
			var pitch = Math.Clamp( (reach.y - 12f) * 2f - Math.Max( 0f, reach.z ) * 2f, 0f, 48f );
			seatType.GetProperty( "RiderPitch" ).SetValue( seat, pitch );
		}

		var leftFoot = Contact( "footpeg_l", "footrest_l", "pedal_clutch" );
		var rightFoot = Contact( "footpeg_r", "footrest_r", "pedal_gas", "pedal_accelerator", "pedal_brake" );
		var pedalL = Contact( "pedal_l" );
		var pedalR = Contact( "pedal_r" );
		if ( pedalL is { } a && pedalR is { } b && a.x > b.x )
			(pedalL, pedalR) = (pedalR, pedalL);
		leftFoot ??= pedalL;
		rightFoot ??= pedalR;

		float width = Math.Clamp( bounds.Size.x * 0.34f, 6f, 12f );
		var peg = seatPosition + new Vector3( 0, 1, -19 );
		var leftFallback = bike ? peg.WithX( -width ) : seatPosition + new Vector3( -4, 20, -12 );
		var rightFallback = bike ? peg.WithX( width ) : seatPosition + new Vector3( 4, 20, -12 );
		if ( bike && riderPose is not null )
		{
			leftFallback = seatPosition + riderPose.LeftAnkle;
			rightFallback = seatPosition + riderPose.RightAnkle;
		}
		AddFoot( "LocalLeftFoot", leftFoot, leftFallback );
		AddFoot( "LocalRightFoot", rightFoot, rightFallback );

		Vector3? Contact( params string[] names )
		{
			foreach ( var name in names )
				if ( body.Attachments.GetTransform( name ) is { } contact )
					return contact.Position;
			return null;
		}

		void AddFoot( string property, Vector3? contact, Vector3 fallback )
		{
			AddTarget( property, contact is { } point ? point + new Vector3( 0, bike ? -2f : -3f, 3 ) : fallback );
		}

		void AddTarget( string property, Vector3 position )
			=> seatType.GetProperty( property ).SetValue( seat, basis * (position - seatPosition) );
	}

	(Vector3 Position, VehicleArchetypes.Door Door)? GetIssiRearSeat( Model body, string seat )
	{
		if ( definition.Model != "issi3" || seat is not ("seat_dside_r" or "seat_pside_r") ) return null;

		bool left = seat == "seat_dside_r";
		string frontSeat = left ? "seat_dside_f" : "seat_pside_f";
		string frontDoor = left ? "door_dside_f" : "door_pside_f";
		string rearWheel = left ? "wheel_lr" : "wheel_rr";
		if ( body.Attachments.GetTransform( frontSeat ) is not { } front
			|| body.Attachments.GetTransform( rearWheel ) is not { } axle
			|| !body.Attachments.GetTransform( frontDoor ).HasValue ) return null;

		float cushion = front.Position.y + (axle.Position.y - front.Position.y) * 0.72f;
		return (front.Position.WithY( cushion ), new( frontDoor, left ? "SIDE_LEFT" : "SIDE_RIGHT", frontSeat ));
	}

	internal Task<Model> LoadModelAsync( string path ) => Host.GetByPath( path ) is AssetLoader asset
		? asset.LoadVehicleModelAsync()
		: Task.FromResult( Model.Error );

	internal async Task<BBox?> ReadParkingBounds( string name )
	{
		return (await ReadVehicleBounds( $"mount://gtav/models/fragments/{name}" )).Bounds;
	}

	async Task<(BBox? Bounds, (Model Model, Vector3 Position)[] Wheels)> ReadVehicleBounds( string prefix )
	{
		bool roadVehicle = definition.IsCar || definition.IsTwoWheeler;
		var body = await LoadModelAsync( prefix + (roadVehicle ? "/body.vmdl" : ".vmdl") );
		if ( body is not { IsError: false } ) return default;
		var bounds = body.Bounds;
		if ( !roadVehicle ) return (bounds, []);
		var front = await LoadModelAsync( prefix + "/wheel.vmdl" );
		var rear = await LoadModelAsync( prefix + "/wheel_rear.vmdl" );
		await GameTask.MainThread();
		var wheels = new List<(Model, Vector3)>();
		foreach ( var name in body.Attachments.All.Select( attachment => attachment.Name ).Where( name => name.StartsWith( "wheel_", StringComparison.Ordinal ) ) )
		{
			if ( body.Attachments.GetTransform( name ) is not { } attachment ) continue;
			var model = name is "wheel_f" or "wheel_lf" or "wheel_rf" || rear is not { IsError: false } ? front : rear;
			if ( model is not { IsError: false } ) continue;
			var position = attachment.Position;
			bounds = bounds.AddPoint( model.Bounds.Mins + position ).AddPoint( model.Bounds.Maxs + position );
			wheels.Add( (model, position) );
		}
		return (bounds, wheels.ToArray());
	}

	async Task<object> LoadFragmentPrefab( string prefix )
	{
		var fragment = await LoadModelAsync( prefix + (definition.IsCar || definition.IsTwoWheeler ? "/body.vmdl" : ".vmdl") );
		var (_, wheels) = await ReadVehicleBounds( prefix );
		await GameTask.MainThread();
		if ( fragment is not { IsError: false } ) return null;

		var builder = new PrefabBuilder().WithName( Path ).WithMetadata( "Title", definition.Model )
			.WithMetadata( "PreviewModel", fragment.ResourcePath );
		using ( builder.Scope() )
		{
			var root = new GameObject( true, definition.Model );
			TagVehicleType( root );
			if ( (definition.Type is "VEHICLE_TYPE_BOAT" or "VEHICLE_TYPE_SUBMARINE")
				&& Game.TypeLibrary.GetType( "GtaMarineAudio", exactFullName: true ) is { } marineAudio )
				marineAudio.GetProperty( "MountedModel" )?.SetValue( root.Components.Create( marineAudio ), definition.Model.ToLowerInvariant() );
			root.AddComponent<GtaVehicleDetail>();
			var body = new GameObject( root, true, "Body" );
			body.LocalRotation = Rotation.FromYaw( VehicleRigLayout.BodyYaw );
			var renderer = body.AddComponent<ModelRenderer>();
			renderer.Model = fragment;
			ApplyStockPaint( renderer );
			AddChassisCollider( body, fragment );
			foreach ( var (wheel, position) in wheels )
			{
				var part = new GameObject( body, true, "Wheel" );
				part.LocalPosition = position;
				if ( position.x > 0 && definition.IsCar ) part.LocalRotation = Rotation.FromYaw( 180 );
				AddWheelVisual( part, wheel );
			}
			var seatType = Game.TypeLibrary.GetType( "GtaVehicleSeat", exactFullName: true );
			var entryType = Game.TypeLibrary.GetType( "GtaVehicleEntry", exactFullName: true );
			if ( entryType is not null ) root.Components.Create( entryType );
			if ( seatType is not null )
				AddSeats( root, body, fragment, fragment.RenderBounds.Mins.z, seatType, null );
		}
		return builder.Create();
	}

	static void ApplyStockPaint( ModelRenderer renderer )
	{
		var model = renderer.Model;
		for ( int i = 0; i < model.MaterialGroupCount; i++ )
		{
			string group = model.GetMaterialGroupName( i );
			if ( !group.StartsWith( "GTA Paint ", StringComparison.Ordinal ) ) continue;
			renderer.MaterialGroup = group;
			return;
		}
	}

#if GTAV_STOCK_ENGINE
	bool CanGenerateHull => definition.IsCar;
#else
	bool CanGenerateHull => false;
#endif

	void AddChassisCollider( GameObject chassis, Model model )
	{
#if GTAV_STOCK_ENGINE
		if ( CanGenerateHull && !HasChassisCollision( model ) )
		{
			AddStockHull( chassis, model );
			return;
		}
#endif
		chassis.AddComponent<ModelCollider>().Model = model;
	}

	static bool HasChassisCollision( Model model ) => model is { IsError: false, Physics: { } physics }
		&& physics.Parts.Any( part => part.Hulls.Count > 0 || part.Spheres.Count > 0 || part.Capsules.Count > 0 );

	static void AddWheelVisual( GameObject wheel, Model model )
	{
#if GTAV_STOCK_ENGINE
		var renderer = wheel.AddComponent<ModelRenderer>();
		renderer.Model = model;
#else
		wheel.AddComponent<GtaWheelVisual>().Model = model;
#endif
	}

	static void AddWheelCollider( GameObject child, Wheel wheel )
	{
#if GTAV_STOCK_ENGINE
		var shape = new GameObject( child, true, "Wheel collision" ) { LocalRotation = Rotation.FromPitch( 90f ) };
		var collider = shape.AddComponent<HullCollider>();
#else
		var collider = child.AddComponent<HullCollider>();
#endif
		collider.Type = HullCollider.PrimitiveType.Cylinder;
		collider.Center = wheel.Model.RenderBounds.Center;
#if !GTAV_STOCK_ENGINE
		collider.Orientation = Rotation.FromPitch( 90f );
#endif
		collider.Radius = wheel.Dimensions.x;
		collider.Height = wheel.Dimensions.y;
	}

	readonly record struct Wheel( Model Model, Vector3 Dimensions );
	sealed record TireDimensions( Vector3 Value );
	static readonly ConditionalWeakTable<Model, TireDimensions> tireDimensions = new();

	internal static void RegisterTireDimensions( Model model, Vector3 dimensions )
		=> tireDimensions.GetValue( model, _ => new( dimensions ) );

	static bool TryReadWheel( Model model, float carMass, out Wheel wheel )
	{
		wheel = default;
		if ( model is not { IsError: false, MeshCount: > 0 } ) return false;
		var size = model.RenderBounds.Size;
		var tire = tireDimensions.TryGetValue( model, out var authored ) ? authored.Value
			: model.Attachments.GetTransform( DrawableAsset.TireDimensionsAttachment )?.Position;
		float radius = tire?.x ?? size.z * 0.5f;
		float width = tire?.y ?? size.x;
		if ( !float.IsFinite( radius ) || radius <= 0f || !float.IsFinite( width ) || width <= 0f ) return false;
		wheel = new( model, new( radius, width, VehicleWheelMass.Kilograms( carMass, radius / PacketReader.UnitsPerMetre ) ) );
		return true;
	}
}
