using System;
using System.Collections.Generic;

namespace GtaV.ManagedReader;

internal static class VehicleExtras
{
	const uint SignGroup = 0x1E0;

	internal static uint SelectHidden( VehicleArchetypes.Definition vehicle, in FragmentPose pose ) =>
		HiddenChoices( vehicle, pose )[0];

	internal static uint[] HiddenChoices( VehicleArchetypes.Definition vehicle, in FragmentPose pose )
	{
		uint group;
		if ( vehicle?.HasFlag( "FLAG_EXTRAS_TAXI" ) == true )
		{
			if ( vehicle.HasFlag( "FLAG_EXTRAS_ALL" ) ) return [0];
			group = SignGroup;
		}
		else if ( vehicle?.HasFlag( "FLAG_EXTRAS_REQUIRE" ) == true && vehicle.IsCar
			&& !vehicle.HasFlag( "FLAG_EXTRAS_CONVERTIBLE" ) && !vehicle.HasFlag( "FLAG_EXTRAS_GANG" ) )
		{
			group = 0x1DFE;
			if ( vehicle.HasFlag( "FLAG_HAS_INTERIOR_EXTRAS" ) ) group &= ~0x1C00u;
		}
		else return [0];

		if ( vehicle.HasFlag( "FLAG_EXTRAS_SCRIPT" ) ) group &= ~SignGroup;
		uint present = 0;
		for ( int i = 0; i < pose.BoneCount; i++ ) present |= BoneBit( pose.BoneName( i ) );
		uint available = group & present;
		if ( available == 0 ) return [0];

		uint hidden = available | (present & (1u << 9));
		if ( vehicle.HasFlag( "FLAG_HAS_INTERIOR_EXTRAS" ) ) hidden |= present & 0x1C00;
		var choices = new List<uint>();
		for ( uint remaining = available; remaining != 0; remaining &= remaining - 1 )
			choices.Add( HideUnselected( pose, hidden, remaining & (0u - remaining) ) );
		return choices.ToArray();
	}

	static uint HideUnselected( in FragmentPose pose, uint available, uint selected )
	{
		for ( int i = 0; i < pose.BoneCount; i++ )
		{
			if ( BoneBit( pose.BoneName( i ) ) != selected ) continue;
			for ( int parent = pose.ParentBone( i ), depth = 0; (uint)parent < pose.BoneCount && depth < pose.BoneCount; depth++ )
			{
				available &= ~BoneBit( pose.BoneName( parent ) );
				parent = pose.ParentBone( parent );
			}
		}
		return available & ~selected;
	}

	internal static uint BoneBit( string name )
	{
		if ( name == "extra_ten" ) return 1u << 10;
		if ( name is null || !name.StartsWith( "extra_", StringComparison.Ordinal )
			|| !uint.TryParse( name.AsSpan( 6 ), out uint index ) || index is < 1 or > 12 ) return 0;
		return 1u << (int)index;
	}
}
