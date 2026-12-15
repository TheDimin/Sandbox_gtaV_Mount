#if GTAV_STOCK_ENGINE
using System;
using System.Linq;
using System.Threading.Tasks;
using GtaV.ManagedReader;
using Sandbox;
using Sandbox.Mounting;

namespace GtaV;

internal sealed partial class VehiclePrefab
{
	static readonly string[] stockCorners = ["wheel_fl", "wheel_fr", "wheel_rl", "wheel_rr"];

	static void AddStockHull( GameObject chassis, Model body )
	{
		const int slices = 12;
		var bounds = body.RenderBounds;
		var size = bounds.Size;
		var points = new System.Collections.Generic.List<Vector3>( slices * 4 );
		if ( size.y > 0 && body.GetVertices() is { Length: > 0 } vertices )
		{
			Span<Vector3> corners = stackalloc Vector3[slices * 4];
			Span<float> scores = stackalloc float[slices * 4];
			scores.Fill( float.NegativeInfinity );
			foreach ( var vertex in vertices )
			{
				var p = vertex.Position;
				if ( !bounds.Contains( p ) ) continue;
				int row = Math.Clamp( (int)((p.y - bounds.Mins.y) * slices / size.y), 0, slices - 1 );
				for ( int i = 0; i < 4; i++ )
				{
					int index = row * 4 + i;
					float score = ((i & 1) == 0 ? p.x : -p.x) + ((i & 2) == 0 ? p.z : -p.z);
					if ( score <= scores[index] ) continue;
					scores[index] = score;
					corners[index] = p;
				}
			}
			for ( int i = 0; i < scores.Length; i++ )
				if ( float.IsFinite( scores[i] ) && !points.Contains( corners[i] ) ) points.Add( corners[i] );
		}

		if ( points.Count >= 8 )
		{
			var hull = chassis.AddComponent<HullCollider>();
			hull.Type = HullCollider.PrimitiveType.Points;
			hull.Points = points;
			return;
		}

		var box = chassis.AddComponent<BoxCollider>();
		box.Center = bounds.Center;
		box.Scale = size;
	}

	internal sealed class StockRig( VehiclePrefab prefab, string model ) : ResourceLoader<GtaMount>
	{
		protected override async Task<object> LoadAsync()
		{
			var body = await prefab.LoadModelAsync( $"mount://gtav/models/fragments/{model}/body.vmdl" );
			await GameTask.MainThread();
			if ( body is not { IsError: false } ) return null;
			var sockets = VehicleRigLayout.RoadWheelSockets( body.Attachments.All.Select( a => a.Name ) );
			if ( sockets.Length != 4 ) return null;
			Span<System.Numerics.Vector3> centers = stackalloc System.Numerics.Vector3[4];
			for ( int i = 0; i < sockets.Length; i++ )
			{
				if ( body.Attachments.GetTransform( sockets[i] ) is not { } socket ) return null;
				centers[i] = new( socket.Position.x, socket.Position.y, socket.Position.z );
			}
			if ( !VehicleRigLayout.HasFourWheelLayout( centers ) ) return null;

			var builder = Model.Builder.WithName( Path );
			builder.AddBone( "chassis", Vector3.Zero, Rotation.Identity );
			for ( int i = 0; i < stockCorners.Length; i++ )
			{
				var position = (Vector3)VehicleRigLayout.ToSandboxAxes( centers[i] );
				var name = stockCorners[i];
				builder.AddBone( name, position, Rotation.Identity, "chassis" );
				builder.AddBone( name + "_spin", Vector3.Zero, Rotation.Identity, name );
			}
			return builder.Create();
		}
	}

	async Task<object> BuildStockCar( Model body, Wheel front, Wheel rear, VehicleHandling handling,
		TypeDescription controllerType, TypeDescription cameraType )
	{
		var model = definition.Model.ToLowerInvariant();
		var driver = definition.Seats.FirstOrDefault( seat => seat.Driver );
		var socket = body.Attachments.GetTransform( driver?.Bone ?? "seat_dside_f" );
		var loader = Host.GetByPath( $"mount://gtav/models/vehicle-rigs/{model}.vmdl" ) as StockRig;
		var rig = loader is null ? null : await loader.GetOrCreate() as Model;
		await GameTask.MainThread();
		if ( socket is null || rig is not { IsError: false } ||
			stockCorners.Any( name => !rig.Bones.HasBone( name ) || !rig.Bones.HasBone( name + "_spin" ) ) )
		{
			MountDiagnostics.Fallback( $"GTA vehicle {model} has no compatible driver seat or wheel rig." );
			return BuildRoadChassis( body, front, rear, handling, null );
		}

		var builder = new PrefabBuilder().WithName( Path ).WithMetadata( "Title", definition.Model )
			.WithMetadata( "PreviewModel", body.ResourcePath );
		using ( builder.Scope() )
		{
			var root = new GameObject( true, model );
			TagVehicleType( root );
			root.AddComponent<GtaVehicleDetail>();
			var chassis = new GameObject( root, true, "Body" ) { LocalRotation = Rotation.FromYaw( VehicleRigLayout.BodyYaw ) };
			AddBody( chassis, body, null );
			root.AddComponent<Rigidbody>().MassOverride = handling.Mass;
			var pivot = new GameObject( root, true, "chassis" );
			float floor = body.RenderBounds.Mins.z;
			for ( int i = 0; i < stockCorners.Length; i++ )
			{
				var name = stockCorners[i];
				var position = rig.Bones.GetBone( name ).LocalTransform.Position;
				var wheel = i < 2 ? front : rear;
				floor = Math.Min( floor, position.z - wheel.Dimensions.x );
				var hub = new GameObject( pivot, true, name ) { LocalPosition = position };
				var spin = new GameObject( hub, true, name + "_spin" );
				var visual = new GameObject( spin, true, "Tyre" ) { LocalRotation = Rotation.FromYaw( i % 2 == 0 ? -90 : 90 ) };
				AddWheelVisual( visual, wheel.Model );
			}
			var renderer = root.AddComponent<SkinnedModelRenderer>();
			renderer.UseAnimGraph = false;
			renderer.Model = rig;
			renderer.CreateBoneObjects = true;

			var seat = root.AddComponent<BaseChair>();
			var origin = chassis.LocalRotation * socket.Value.Position;
			seat.SeatPosition = new GameObject( root, true, "Driver" ) { LocalPosition = origin + new Vector3( 4, 0, -16 ) };
			seat.EyePosition = new GameObject( root, true, "Driver eyes" ) { LocalPosition = origin + Vector3.Up * 24 };
			seat.SitHeight = -0.65f;
			seat.AllowWeapons = false;
			seat.TooltipTitle = "Drive";
			seat.TooltipIcon = "directions_car";
			seat.ExitPoints = [AddDoor( "door_dside_f", 1, -body.RenderBounds.Mins.x ), AddDoor( "door_pside_f", -1, body.RenderBounds.Maxs.x )];
			GameObject AddDoor( string name, int side, float extent )
			{
				var door = body.Attachments.GetTransform( name );
				float distance = door is { } point ? Math.Abs( point.Position.x ) : extent;
				var target = root.AddComponent<BoxCollider>();
				target.IsTrigger = true;
				target.Center = new Vector3( origin.x, side * distance, origin.z + 6 );
				target.Scale = new Vector3( 28, 8, 28 );
				return new GameObject( root, true, "Exit" ) { LocalPosition = new Vector3( origin.x, side * (extent + 24), floor ) };
			}

			var controller = root.Components.Create( controllerType );
			controllerType.GetProperty( "Seat" ).SetValue( controller, seat );
			if ( cameraType is not null ) root.Components.Create( cameraType );
			SetTuning( "Body", "MassOverride", handling.Mass );
			SetTuning( "FrontAxle", "WheelRadius", front.Dimensions.x );
			SetTuning( "RearAxle", "WheelRadius", rear.Dimensions.x );
			SetTuning( "FrontAxle", "WheelMass", front.Dimensions.z );
			SetTuning( "RearAxle", "WheelMass", rear.Dimensions.z );

			void SetTuning( string group, string key, float value )
			{
				var settings = controllerType.GetProperty( group )?.GetValue( controller );
				if ( settings is not null )
					Game.TypeLibrary.GetType( settings.GetType() )?.GetProperty( key )?.SetValue( settings, value );
			}
		}
		return builder.Create();
	}
}
#endif
