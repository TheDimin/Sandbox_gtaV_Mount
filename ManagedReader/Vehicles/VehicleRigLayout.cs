using System;
using System.Collections.Generic;
using NumericsVector3 = System.Numerics.Vector3;

namespace GtaV.ManagedReader;

internal static class VehicleRigLayout
{
	internal const float BodyYaw = -90f;

	static readonly string[] wheelNames = ["wheel_lf", "wheel_rf", "wheel_lr", "wheel_rr"];
	internal static bool HasFourRoadWheelSockets( IEnumerable<string> sockets )
		=> RoadWheelSockets( sockets ).Length == wheelNames.Length;

	internal static string[] RoadWheelSockets( IEnumerable<string> sockets )
	{
		var names = new HashSet<string>( StringComparer.Ordinal );
		foreach ( var name in sockets )
		{
			if ( name.StartsWith( "wheel_", StringComparison.Ordinal ) && !names.Add( name ) )
				return [];
		}
		if ( !names.IsSupersetOf( wheelNames ) ) return [];
		var result = new List<string>( wheelNames );
		for ( int axle = 1; axle <= 3; axle++ )
		{
			string left = $"wheel_lm{axle}";
			string right = $"wheel_rm{axle}";
			if ( names.Contains( left ) != names.Contains( right ) ) return [];
			if ( !names.Contains( left ) ) continue;
			result.Add( left );
			result.Add( right );
		}
		return names.Count == result.Count ? result.ToArray() : [];
	}

	internal static NumericsVector3 ToSandboxAxes( NumericsVector3 point ) => new( point.Y, -point.X, point.Z );

	internal static NumericsVector3 SeatExit( NumericsVector3 entry, bool left, float minimumHeight, float clearance )
		=> ToSandboxAxes( new( entry.X + (left ? -clearance : clearance), entry.Y, minimumHeight ) );

	internal static bool HasFourWheelLayout( ReadOnlySpan<NumericsVector3> centers )
		=> centers.Length == 4 && HasRoadWheelLayout( centers );

	internal static bool HasRoadWheelLayout( ReadOnlySpan<NumericsVector3> centers )
	{
		if ( centers.Length is not (4 or 6 or 8 or 10) ) return false;
		foreach ( var center in centers )
			if ( !float.IsFinite( center.X ) || !float.IsFinite( center.Y ) || !float.IsFinite( center.Z ) ) return false;

		if ( centers[0].X >= centers[1].X ) return false;
		for ( int i = 2; i < centers.Length; i += 2 )
			if ( centers[i].X >= centers[i + 1].X || centers[0].Y <= centers[i].Y || centers[1].Y <= centers[i + 1].Y )
				return false;
		return true;
	}
}
