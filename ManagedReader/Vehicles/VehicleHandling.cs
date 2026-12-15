using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;
using NumericsVector3 = System.Numerics.Vector3;

namespace GtaV.ManagedReader;

internal sealed record VehicleHandling( float Mass, float HandbrakeForce, uint HandlingFlags, float InitialDragCoefficient, float TractionBiasFront, float DriveBiasFront, float BrakeBiasFront, float SteeringLock,
	float TractionPeak, float TractionSliding, float TractionLateral, float FlatSpeedKph, int Gears,
	float SuspensionUpperMetres, float SuspensionLowerMetres, float DriveForce, float BrakeForce,
	float SuspensionForce, float CompressionDamping, float ReboundDamping, float SuspensionBiasFront,
	float AntiRollForce, float AntiRollBiasFront, NumericsVector3 CentreOfMass, NumericsVector3 InertiaMultiplier )
{
	internal float? CollisionDamageMultiplier { get; init; }
	internal float? WeaponDamageMultiplier { get; init; }
	internal float DownforceModifier { get; init; } = 1f;
	internal uint AdvancedFlags { get; init; }
	internal bool HasTracks { get; init; }
	internal bool UsesDownforceBias => (AdvancedFlags & 0x08000000u) != 0;
	internal float DriveInertia { get; init; }
	internal float UpshiftClutchRate { get; init; }
	internal float DownshiftClutchRate { get; init; }
	internal float SurfaceTractionLoss { get; init; }
	internal float LowSpeedTractionLoss { get; init; }
	internal BikeHandling Bike { get; init; }

	internal sealed record BikeHandling( float MaxBankAngle, float FullAnimationAngle, float LeanReturnFraction,
		float StickLeanMultiplier, float LeanForwardCentreOfMass, float LeanForwardForce, float LeanBackCentreOfMass,
		float LeanBackForce, float BrakingStability, float AirSteerMultiplier, float WheelieBalanceAngle,
		float StoppieBalanceAngle, float WheelieSteerMultiplier, float RearBalanceMultiplier, float FrontBalanceMultiplier,
		float GroundSideFriction, float WheelGroundSideFriction, float StandLeanAngle, float StandSteerAngle, float JumpForce );

	internal sealed record SubRecord( string Type, XElement Fields );
	internal sealed record Record( XElement Fields, SubRecord[] SubHandling, VehicleHandling Road );

	internal static Dictionary<string, Record> ReadRecords( IEnumerable<XDocument> documents )
	{
		var records = new Dictionary<string, Record>( System.StringComparer.OrdinalIgnoreCase );
		foreach ( var document in documents )
		{
			foreach ( var item in document.Root?.Element( "HandlingData" )?.Elements( "Item" ) ?? [] )
			{
				string id = item.Element( "handlingName" )?.Value.Trim();
				if ( string.IsNullOrEmpty( id ) ) continue;
				var sub = item.Element( "SubHandlingData" )?.Elements( "Item" )
					.Where( element => (string)element.Attribute( "type" ) is { Length: > 0 } type && type != "NULL" )
					.Select( element => new SubRecord( (string)element.Attribute( "type" ), element ) ).ToArray() ?? [];
				var road = ReadRoad( item );
				if ( road is not null && sub.FirstOrDefault( record => record.Type == "CBikeHandlingData" ) is { } bike )
					road = road with { Bike = ReadBike( bike.Fields ) };
				records[id] = new( item, sub, road );
			}
		}
		return records;
	}

	internal static Dictionary<string, VehicleHandling> Read( IEnumerable<XDocument> documents )
		=> ReadRecords( documents ).Where( pair => pair.Value.Road is not null )
			.ToDictionary( pair => pair.Key, pair => pair.Value.Road, System.StringComparer.OrdinalIgnoreCase );

	static BikeHandling ReadBike( XElement item )
	{
		float bank = Value( item, "fMaxBankAngle" );
		if ( bank is not (> 0f and < 90f) ) return null;

		return new( bank, Field( "fFullAnimAngle", bank ), Field( "fDesLeanReturnFrac" ), Field( "fStickLeanMult", 1f ),
			Field( "fLeanFwdCOMMult" ), Field( "fLeanFwdForceMult" ), Field( "fLeanBakCOMMult" ), Field( "fLeanBakForceMult" ),
			Field( "fBrakingStabilityMult", 1f ), Field( "fInAirSteerMult" ), Field( "fWheelieBalancePoint" ),
			Field( "fStoppieBalancePoint" ), Field( "fWheelieSteerMult" ), Field( "fRearBalanceMult" ), Field( "fFrontBalanceMult" ),
			Field( "fBikeGroundSideFrictionMult", 1f ), Field( "fBikeWheelGroundSideFrictionMult", 1f ),
			Field( "fBikeOnStandLeanAngle" ), Field( "fBikeOnStandSteerAngle" ), Field( "fJumpForce" ) );

		float Field( string name, float fallback = 0f ) => Value( item, name ) is var value && float.IsFinite( value ) ? value : fallback;
	}

	static VehicleHandling ReadRoad( XElement item )
	{
		float mass = Value( item, "fMass" );
		float drive = Value( item, "fDriveBiasFront" );
		float brake = Value( item, "fBrakeBiasFront" );
		float steer = Value( item, "fSteeringLock" );
		float peak = Value( item, "fTractionCurveMax" );
		float sliding = Value( item, "fTractionCurveMin" );
		float lateral = Value( item, "fTractionCurveLateral" );
		float flatSpeed = Value( item, "fInitialDriveMaxFlatVel" );
		float gears = Value( item, "nInitialDriveGears" );
		float driveForce = Value( item, "fInitialDriveForce" );
		float brakeForce = Value( item, "fBrakeForce" );
		float upper = Value( item, "fSuspensionUpperLimit" );
		float lower = Value( item, "fSuspensionLowerLimit" );
		if ( mass > 0f && drive is >= 0f and <= 1f && brake is >= 0f and <= 1f
			&& steer is > 0f and <= 90f && peak >= sliding && sliding > 0f && lateral is > 0f and <= 90f )
			return new( mass, Value( item, "fHandBrakeForce" ),
				uint.TryParse( item.Element( "strHandlingFlags" )?.Value.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint flags ) ? flags : 0u, Value( item, "fInitialDragCoeff" ), Value( item, "fTractionBiasFront" ), drive, brake, steer, peak, sliding, lateral, flatSpeed,
				gears is >= 1f and <= 10f && gears == (int)gears ? (int)gears : 0, upper, lower, driveForce, brakeForce,
				Value( item, "fSuspensionForce" ), Value( item, "fSuspensionCompDamp" ),
				Value( item, "fSuspensionReboundDamp" ), Value( item, "fSuspensionBiasFront" ),
				Value( item, "fAntiRollBarForce" ), Value( item, "fAntiRollBarBiasFront" ),
				Vector( item.Element( "vecCentreOfMassOffset" ) ), Vector( item.Element( "vecInertiaMultiplier" ) ) )
			{
				CollisionDamageMultiplier = DamageMultiplier( "fCollisionDamageMult" ),
				WeaponDamageMultiplier = DamageMultiplier( "fWeaponDamageMult" ),
				DriveInertia = Value( item, "fDriveInertia" ),
				UpshiftClutchRate = Value( item, "fClutchChangeRateScaleUpShift" ),
				DownshiftClutchRate = Value( item, "fClutchChangeRateScaleDownShift" ),
				SurfaceTractionLoss = Value( item, "fTractionLossMult" ),
				LowSpeedTractionLoss = Value( item, "fLowSpeedTractionLossMult" ),
				DownforceModifier = Value( item, "fDownforceModifier" ) is >= 0f and var downforce ? downforce : 1f,
				HasTracks = uint.TryParse( item.Element( "strModelFlags" )?.Value.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint modelFlags )
					&& (modelFlags & 0x00000800u) != 0,
				AdvancedFlags = ReadCarAdvancedFlags( item )
			};
		return null;

		float? DamageMultiplier( string field ) => Value( item, field ) is >= 0f and var value ? value : null;
	}

	static uint ReadCarAdvancedFlags( XElement item )
	{
		var car = item.Element( "SubHandlingData" )?.Elements( "Item" )
			.FirstOrDefault( sub => (string)sub.Attribute( "type" ) == "CCarHandlingData" );
		return uint.TryParse( car?.Element( "strAdvancedFlags" )?.Value.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var flags )
			? flags : 0u;
	}

	static NumericsVector3 Vector( XElement element ) => new(
		Number( element?.Attribute( "x" ) ), Number( element?.Attribute( "y" ) ), Number( element?.Attribute( "z" ) ) );

	static float Value( XElement item, string name ) => Number( item.Element( name )?.Attribute( "value" ) );

	static float Number( XAttribute attribute ) =>
		float.TryParse( (string)attribute, NumberStyles.Float, CultureInfo.InvariantCulture, out float value )
			&& float.IsFinite( value ) ? value : float.NaN;
}
