using System;
using System.Collections.Generic;
using static GtaV.ManagedReader.MetaResource;
using NumericsVector3 = System.Numerics.Vector3;
using NumericsMatrix = System.Numerics.Matrix4x4;

namespace GtaV.ManagedReader;

internal static class VehicleDoors
{
	internal static readonly string[] Names =
		["door_dside_f", "door_pside_f", "door_dside_r", "door_pside_r", "boot", "boot_2", "bonnet", "door_hatch_l", "door_hatch_r"];
	static readonly int[] RotationAxisOrder = [2, 0, 1];

	internal readonly record struct Door( int Index, ushort Tag, NumericsVector3 Pivot, NumericsVector3 Axis, float Travel, bool Slides );

	internal static Door[] Read( RscResource resource, in FragmentPhysics fragment )
	{
		if ( fragment.Drawable == 0 || !fragment.HasPhysicsLod ) return [];
		ulong joints = Pointer( resource.At( fragment.Drawable + 0x90, 8 ), 0 );
		if ( joints == 0 ) return [];
		var header = resource.At( joints, 0x38 );
		const int rotationStride = 0xC0;
		const int translationStride = 0x40;
		var rotations = resource.Array( Pointer( header, 0x10 ), Short( header, 0x30 ), rotationStride );
		var translations = resource.Array( Pointer( header, 0x18 ), Short( header, 0x32 ), translationStride );
		var pose = new FragmentPose( resource, fragment.Drawable, readFragmentTransforms: false );
		var doors = new List<Door>();
		for ( int bone = 0; bone < pose.BoneCount; bone++ )
		{
			int index = Array.IndexOf( Names, pose.BoneName( bone ) );
			if ( index < 0 ) continue;
			var binding = pose.ReadBinding( bone );
			int dofs = pose.ReadDofs( bone );
			var transform = pose.Placement( bone, NumericsMatrix.Identity );
			if ( (dofs & 0x80) != 0 && FindLimit( translations, translationStride, binding.Tag ) is { IsEmpty: false } slide &&
				TryTravel( Float( slide, 0x24 ), Float( slide, 0x34 ), out float distance ) )
			{
				var parent = binding.Parent >= 0 ? pose.Placement( binding.Parent, NumericsMatrix.Identity ) : NumericsMatrix.Identity;
				doors.Add( new( index, binding.Tag, transform.Translation, NumericsVector3.TransformNormal( NumericsVector3.UnitY, parent ), distance, true ) );
				continue;
			}
			if ( (dofs & 8) == 0 ) continue;
			var rotation = FindLimit( rotations, rotationStride, binding.Tag );
			if ( rotation.IsEmpty ) continue;
			foreach ( int axis in RotationAxisOrder )
			{
				if ( (dofs & (1 << axis)) == 0 ) continue;
				var direction = axis == 0 ? NumericsVector3.UnitX : axis == 1 ? NumericsVector3.UnitY : NumericsVector3.UnitZ;
				float min, max;
				if ( rotation[0xBD] != 0 )
				{
					min = Float( rotation, 0x5C + axis * 4 );
					max = Float( rotation, 0x68 + axis * 4 );
				}
				else
				{
					if ( Word( rotation, 0x10 ) != 1 ) continue;
					float alignment = NumericsVector3.Dot( Vector( rotation, 0x40 ), direction );
					if ( MathF.Abs( alignment ) < 0.999f ) continue;
					min = Float( rotation, 0x50 ) * alignment;
					max = Float( rotation, 0x54 ) * alignment;
				}
				if ( !TryTravel( min, max, out float angle ) ) continue;
				doors.Add( new( index, binding.Tag, transform.Translation, NumericsVector3.TransformNormal( direction, transform ), angle, false ) );
				break;
			}
		}
		return doors.ToArray();
	}

	static ReadOnlySpan<byte> FindLimit( ReadOnlySpan<byte> rows, int stride, ushort tag )
	{
		for ( int offset = 0; offset < rows.Length; offset += stride )
			if ( Word( rows, offset + 8 ) == tag ) return rows.Slice( offset, stride );
		return [];
	}

	static bool TryTravel( float min, float max, out float travel )
	{
		travel = MathF.Abs( max ) > MathF.Abs( min ) ? max : min;
		return float.IsFinite( min ) && float.IsFinite( max ) && MathF.Abs( travel ) > 0.0001f;
	}
}
