using System;
using System.Collections.Generic;
using System.Buffers.Binary;
using System.IO;

namespace GtaV.ManagedReader;

internal sealed class CitizenBoneMap
{
	readonly Dictionary<ushort, int> targetByTag = new();

	internal CitizenBoneMap( FragmentPose source )
	{
		for ( int i = 0; i < source.BoneCount; i++ )
			targetByTag.Add( source.ReadBinding( i ).Tag, i );
	}

	internal int[] RemapPalette( FragmentPose part, ReadOnlySpan<ushort> palette )
	{
		var targets = new int[palette.Length];
		for ( int i = 0; i < targets.Length; i++ )
		{
			int bone = palette[i];
			if ( (uint)bone >= (uint)part.BoneCount || !targetByTag.TryGetValue( part.ReadBinding( bone ).Tag, out targets[i] ) )
				targets[i] = -1;
		}
		return targets;
	}

	internal const int IndexBytes = 4 * sizeof(ushort);

	internal byte[] RemapVertices( FragmentPose part, DrawableGeometry geometry )
	{
		Span<DrawableGeometry.Field> fields = stackalloc DrawableGeometry.Field[52];
		int weights = -1, indices = -1;
		foreach ( var field in fields[..geometry.ReadFields( fields )] )
		{
			if ( field is { Slot: 16, Format: 28 } ) weights = field.Offset;
			if ( field is { Slot: 20, Format: 30 } ) indices = field.Offset;
		}
		if ( weights < 0 || indices < 0 )
			throw new InvalidDataException( "Unsupported GTA character vertex skin format." );

		var palette = RemapPalette( part, geometry.BonePalette );
		var source = geometry.Vertices;
		int stride = geometry.Stride + IndexBytes;
		var vertices = new byte[checked(geometry.VertexCount * stride)];
		for ( int vertex = 0; vertex < geometry.VertexCount; vertex++ )
		{
			var original = source.Slice( vertex * geometry.Stride, geometry.Stride );
			var destination = vertices.AsSpan( vertex * stride, stride );
			original.CopyTo( destination );
			for ( int influence = 0; influence < 4; influence++ )
			{
				if ( original[weights + influence] == 0 ) continue;
				int index = original[indices + influence];
				if ( index >= palette.Length || (uint)palette[index] > ushort.MaxValue )
					throw new InvalidDataException( "GTA vertex influence is outside the supported bone palette." );
				BinaryPrimitives.WriteUInt16LittleEndian( destination[(geometry.Stride + influence * sizeof(ushort))..], (ushort)palette[index] );
			}
		}
		return vertices;
	}

	internal static string CitizenName( string source ) => source switch
	{
		"SKEL_ROOT" or "SKEL_Pelvis" => "pelvis",
		"SKEL_Spine0" => "spine_0",
		"SKEL_Spine1" => "spine_1",
		"SKEL_Spine2" or "SKEL_Spine3" => "spine_2",
		"SKEL_Neck_1" or "SKEL_Neck_2" => "neck_0",
		"SKEL_Head" => "head",
		"SKEL_L_Clavicle" => "clavicle_L",
		"SKEL_R_Clavicle" => "clavicle_R",
		"SKEL_L_UpperArm" => "arm_upper_L",
		"SKEL_R_UpperArm" => "arm_upper_R",
		"SKEL_L_Forearm" => "arm_lower_L",
		"SKEL_R_Forearm" => "arm_lower_R",
		"SKEL_L_Hand" => "hand_L",
		"SKEL_R_Hand" => "hand_R",
		"SKEL_L_Thigh" => "leg_upper_L",
		"SKEL_R_Thigh" => "leg_upper_R",
		"SKEL_L_Calf" => "leg_lower_L",
		"SKEL_R_Calf" => "leg_lower_R",
		"SKEL_L_Foot" => "ankle_L",
		"SKEL_R_Foot" => "ankle_R",
		"SKEL_L_Toe0" => "ball_L",
		"SKEL_R_Toe0" => "ball_R",
		"RB_L_ArmRoll" => "arm_upper_L_twist0",
		"RB_R_ArmRoll" => "arm_upper_R_twist0",
		"RB_L_ForeArmRoll" => "arm_lower_L_twist0",
		"RB_R_ForeArmRoll" => "arm_lower_R_twist0",
		"RB_L_ThighRoll" => "leg_upper_L_twist0",
		"RB_R_ThighRoll" => "leg_upper_R_twist0",
		"MH_L_Elbow" => "arm_elbow_helper_L",
		"MH_R_Elbow" => "arm_elbow_helper_R",
		"MH_L_Knee" => "leg_knee_helper_L",
		"MH_R_Knee" => "leg_knee_helper_R",
		_ => CitizenFinger( source )
	};

	static string CitizenFinger( string source )
	{
		if ( source is not { Length: 15 } || !source.StartsWith( "SKEL_", StringComparison.Ordinal )
			|| source[5] is not ('L' or 'R') || !source.AsSpan( 6, 7 ).SequenceEqual( "_Finger" )
			|| source[14] is < '0' or > '2' )
			return null;

		string finger = source[13] switch
		{
			'0' => "thumb",
			'1' => "index",
			'2' => "middle",
			'3' => "ring",
			_ => null
		};
		return finger is null ? null : $"finger_{finger}_{source[14]}_{source[5]}";
	}
}
