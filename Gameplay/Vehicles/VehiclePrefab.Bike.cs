using System;
using System.Globalization;
using System.Linq;
using GtaV.ManagedReader;
using Sandbox;
using Sandbox.Mounting;

namespace GtaV;

internal sealed partial class VehiclePrefab
{
	object BuildBike( string model, Model body, Wheel front, Wheel rear, VehicleHandling handling,
		Vector4 headBeam, Color headColor, Texture headCookie, Vector4 tailBeam, Color tailColor,
		VehicleLighting.Siren siren, ManagedArchive.BikeRiderPose riderPose )
	{
		if ( handling.Bike is not { } bike
			|| body.Attachments.GetTransform( "wheel_lf" ) is not { } frontAxle
			|| body.Attachments.GetTransform( "wheel_lr" ) is not { } rearAxle
			|| !(frontAxle.Position.y > rearAxle.Position.y)
			|| body.Attachments.All.Count( attachment => attachment.Name.StartsWith( "wheel_", StringComparison.Ordinal ) ) != 2
			|| !definition.Seats.Any( seat => seat.Driver && body.Attachments.GetTransform( seat.Bone ).HasValue ) )
			return null;

		var controllerType = Game.TypeLibrary.GetType( "TwoWheelVehicle", exactFullName: true );
		var seatType = Game.TypeLibrary.GetType( "GtaVehicleSeat", exactFullName: true );
		var entryType = Game.TypeLibrary.GetType( "GtaVehicleEntry", exactFullName: true );
		var cameraType = Game.TypeLibrary.GetType( "VehicleCamera", exactFullName: true );
		var focusType = Game.TypeLibrary.GetType( "GtaVehicleFocus", exactFullName: true );
		if ( controllerType is null || seatType is null || entryType is null || cameraType is null || focusType is null )
			return null;

		var builder = new PrefabBuilder().WithName( Path ).WithMetadata( "Title", model )
			.WithMetadata( "PreviewModel", body.ResourcePath );
		using ( builder.Scope() )
		{
			var root = new GameObject( true, model );
			TagVehicleType( root );
			root.AddComponent<GtaVehicleDetail>();
			var chassis = new GameObject( root, true, "Body" );
			chassis.LocalRotation = Rotation.FromYaw( VehicleRigLayout.BodyYaw );
			AddBody( chassis, body, null );
			var rigidbody = root.AddComponent<Rigidbody>();
			rigidbody.MassOverride = handling.Mass;
			root.Components.Create( entryType );
			var camera = root.Components.Create( cameraType );
			var bounds = body.RenderBounds;
			string cameraProfile = definition.Data.Element( "cameraName" )?.Value ?? "";
			bool bicycle = definition.Type == "VEHICLE_TYPE_BICYCLE";
			float cameraDistance = Math.Clamp( bounds.Size.y * (bicycle ? 1.65f : 1.45f), 125f, 200f );
			if ( definition.Camera is { } authoredCamera )
			{
				cameraDistance = Math.Clamp( cameraDistance + authoredCamera.DistanceOffset * PacketReader.UnitsPerMetre, 95f, 300f );
				cameraType.GetProperty( "BikeVerticalFov" ).SetValue( camera, authoredCamera.VerticalFov );
				cameraType.GetProperty( "BikeOrbitPitch" ).SetValue( camera, Math.Clamp( authoredCamera.PitchOffset, -30f, 30f ) );
			}
			cameraType.GetProperty( "Distance" ).SetValue( camera, cameraDistance );
			cameraType.GetProperty( "Height" ).SetValue( camera, Math.Clamp( bounds.Size.z + 22f, 52f, 86f ) );
			cameraType.GetProperty( "BikeFirstPersonOffset" ).SetValue( camera, chassis.LocalRotation * CameraOffset() );
			cameraType.GetProperty( "SlopeFollow" ).SetValue( camera, cameraProfile.Contains( "BIKE", StringComparison.OrdinalIgnoreCase ) ? 0.18f : 0.3f );
			root.Components.Create( focusType );

			var controller = root.Components.Create( controllerType );
			controllerType.GetProperty( "ChassisRenderer" ).SetValue( controller, chassis.GetComponent<SkinnedModelRenderer>() );
			controllerType.GetProperty( "TireWidths" ).SetValue( controller, new Vector2( front.Dimensions.y, rear.Dimensions.y ) );
			controllerType.GetProperty( "MountedModel" ).SetValue( controller, model );
			controllerType.GetProperty( "SlidingGrip" ).SetValue( controller, handling.TractionSliding );
			controllerType.GetProperty( "LateralGripAngle" ).SetValue( controller, handling.TractionLateral );
			controllerType.GetProperty( "SurfaceGripLoss" ).SetValue( controller, float.IsFinite( handling.SurfaceTractionLoss ) ? Math.Clamp( handling.SurfaceTractionLoss, 0f, 2f ) : 1f );
			controllerType.GetProperty( "MountedMaxBodyHealth" ).SetValue( controller, definition.DefaultBodyHealth );
			controllerType.GetProperty( "MountedCollisionDamageMultiplier" ).SetValue( controller, handling.CollisionDamageMultiplier ?? 0f );
			controllerType.GetProperty( "MountedWeaponDamageMultiplier" ).SetValue( controller, handling.WeaponDamageMultiplier ?? 0f );
			controllerType.GetProperty( "Electric" )?.SetValue( controller, definition.HasFlag( "FLAG_IS_ELECTRIC" ) );
			controllerType.GetProperty( "GearCount" ).SetValue( controller, Math.Max( 1, handling.Gears ) );
			controllerType.GetProperty( "ShiftRates" ).SetValue( controller, new Vector2( handling.UpshiftClutchRate, handling.DownshiftClutchRate ) );
			controllerType.GetProperty( "StuntAngles" ).SetValue( controller, new Vector2( bike.WheelieBalanceAngle, bike.StoppieBalanceAngle ) );
			controllerType.GetProperty( "RiderLeanForces" ).SetValue( controller, new Vector2( bike.LeanBackForce, bike.LeanForwardForce ) );
			controllerType.GetProperty( "LeanTuning" ).SetValue( controller, new Vector3( bike.FullAnimationAngle, bike.LeanReturnFraction, bike.StickLeanMultiplier ) );
			controllerType.GetProperty( "StuntTuning" ).SetValue( controller, new Vector3( bike.WheelieSteerMultiplier, bike.RearBalanceMultiplier, bike.FrontBalanceMultiplier ) );
			controllerType.GetProperty( "StuntMassShift" ).SetValue( controller, new Vector2( bike.LeanForwardCentreOfMass, bike.LeanBackCentreOfMass ) );
			controllerType.GetProperty( "SideGrip" ).SetValue( controller, new Vector2( bike.GroundSideFriction, bike.WheelGroundSideFriction ) );
			controllerType.GetProperty( "ParkingAngles" ).SetValue( controller, new Vector2( bike.StandLeanAngle, bike.StandSteerAngle ) );
			controllerType.GetProperty( "HasSiren" ).SetValue( controller, definition.HasFlag( "FLAG_EMERGENCY_SERVICE" )
				|| body.Attachments.All.Any( item => item.Name.StartsWith( "siren", StringComparison.OrdinalIgnoreCase ) ) );
			controllerType.GetMethod( "ApplyMountedLights" ).Invoke( controller, [headBeam, headColor, headCookie, tailBeam, tailColor] );
			if ( siren is { Lamps.Length: > 0 } )
				controllerType.GetMethod( "ApplyMountedSiren" ).Invoke( controller,
					[new Vector4( siren.BeatsPerMinute * siren.TimeScale / 60f, siren.Range * PacketReader.UnitsPerMetre, siren.Inner, siren.Outer ),
						siren.Lamps.Select( lamp => Color.FromRgb( lamp.Color & 0xffffff ) * lamp.Intensity ).ToArray(),
						siren.Lamps.Select( lamp => lamp.Sequence ).ToArray()] );
			if ( definition.Effects is { } effects )
				controllerType.GetMethod( "ApplyMountedEffects" ).Invoke( controller,
					[effects.Exhaust, effects.Backfire, new Vector3( effects.ExhaustCutoff * PacketReader.UnitsPerMetre,
						effects.ExhaustRange * PacketReader.UnitsPerMetre, effects.ExhaustScale ), effects.RearSkidOnly, effects.SlipMultiplier] );
			controllerType.GetProperty( "FrontWheel" ).SetValue( controller, AddWheel( "wheel_lf", front, frontAxle.Position ) );
			controllerType.GetProperty( "RearWheel" ).SetValue( controller, AddWheel( "wheel_lr", rear, rearAxle.Position ) );
			controllerType.GetMethod( "ApplyMountedHandling" ).Invoke( controller,
				[bicycle, new Vector2( front.Dimensions.x, rear.Dimensions.x ),
					handling.SteeringLock, handling.DriveForce, handling.BrakeForce, handling.BrakeBiasFront,
					handling.FlatSpeedKph, handling.TractionPeak, handling.SuspensionUpperMetres, handling.SuspensionLowerMetres,
					handling.SuspensionForce, handling.CompressionDamping, handling.ReboundDamping, handling.SuspensionBiasFront,
					bike.MaxBankAngle, bike.BrakingStability, bike.AirSteerMultiplier, bike.JumpForce] );
			float exitHeight = MathF.Min( frontAxle.Position.z - front.Dimensions.x, rearAxle.Position.z - rear.Dimensions.x );
			AddSeats( root, chassis, body, exitHeight, seatType, controller, riderPose: riderPose );

			GameObject AddWheel( string name, Wheel wheel, Vector3 socket )
			{
				var item = new GameObject( root, true, name );
				item.LocalPosition = chassis.LocalRotation * socket;
				item.LocalRotation = chassis.LocalRotation;
				AddWheelVisual( item, wheel.Model );
				return item;
			}
		}
		return builder.Create();
	}

	Vector3 CameraOffset()
	{
		var offset = definition.Data.Element( "PovCameraOffset" );
		float Axis( string axis ) => float.TryParse( (string)offset?.Attribute( axis ), NumberStyles.Float,
			CultureInfo.InvariantCulture, out float value ) && float.IsFinite( value ) ? value : 0f;
		return new Vector3( Axis( "x" ), Axis( "y" ), Axis( "z" ) ) * PacketReader.UnitsPerMetre;
	}
}
