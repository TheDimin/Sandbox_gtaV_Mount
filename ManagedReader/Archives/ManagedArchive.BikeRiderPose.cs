using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using Sandbox;

namespace GtaV.ManagedReader;

internal sealed partial class ManagedArchive
{
	internal sealed record BikeRiderPose( Vector3 LeftAnkle, Vector3 RightAnkle, Vector2 PitchRange );
	readonly ConcurrentDictionary<string, Lazy<BikeRiderPose>> bikeRiderPoses = new( StringComparer.OrdinalIgnoreCase );

	internal BikeRiderPose ReadBikeRiderPose( string dictionary )
	{
		if ( string.IsNullOrEmpty( dictionary ) ) return null;
		return bikeRiderPoses.GetOrAdd( dictionary, static (name, archive) => new( () => archive.DecodeBikeRiderPose( name ) ), this ).Value;
	}

	BikeRiderPose DecodeBikeRiderPose( string dictionary )
	{
		if ( index.Find( ArchiveIndex.HashName( dictionary ), ".ycd" ) is not { } clipFile
			|| index.Find( ArchiveIndex.HashName( "player_two" ), ".yft" ) is not { } pedFile ) return null;
		try
		{
			using var ped = new RscResource( content, pedFile );
			var rig = new FragmentPose( ped, new FragmentPhysics( ped ).Drawable, readFragmentTransforms: false );
			var bones = new FragmentPose.BoneBinding[rig.BoneCount];
			for ( int i = 0; i < bones.Length; ++i ) bones[i] = rig.ReadBinding( i );
			int pelvis = Bone( "SKEL_Pelvis" );
			int leftFoot = Bone( "SKEL_L_Foot" ), rightFoot = Bone( "SKEL_R_Foot" );
			int leftHand = Bone( "SKEL_L_Hand" ), rightHand = Bone( "SKEL_R_Hand" ), chest = Bone( "SKEL_Spine3" );
			if ( pelvis < 0 || leftFoot < 0 || rightFoot < 0 || leftHand < 0 || rightHand < 0 || chest < 0 ) return null;

			using var resource = new RscResource( content, clipFile );
			var clips = AnimationDictionary.ReadClips( resource );
			var decoded = new System.Collections.Generic.Dictionary<ulong, AnimationFrames.Animation>();
			bool bicycle = dictionary.StartsWith( "veh@bicycle@", StringComparison.OrdinalIgnoreCase );
			var neutral = bicycle ? Sample( "cruise_freewheel_char" ) ?? Sample( "cruise_pedal_char" ) : Sample( "sit" );
			if ( neutral is null ) return null;
			var hip = neutral[pelvis];
			var left = (neutral[leftFoot] - hip) * PacketReader.UnitsPerMetre;
			var right = (neutral[rightFoot] - hip) * PacketReader.UnitsPerMetre;
			var lateral = (neutral[leftHand] - neutral[rightHand]).WithZ( 0f ).Normal;
			var forward = Vector3.Cross( lateral, Vector3.Up );
			if ( forward.Dot( (neutral[leftHand] + neutral[rightHand]) * 0.5f - hip ) < 0f ) forward = -forward;
			if ( forward.LengthSquared < 0.9f ) return null;

			var ankleLeft = new Vector3( -left.Dot( lateral ), left.Dot( forward ), left.z );
			var ankleRight = new Vector3( -right.Dot( lateral ), right.Dot( forward ), right.z );
			if ( !AnkleFits( ankleLeft ) || !AnkleFits( ankleRight ) || ankleLeft.x >= ankleRight.x ) return null;
			float basePitch = Pitch( neutral );
			float leanForward = Sample( bicycle ? "fast_pedal_char" : "sit_balance_fwd" ) is { } leaningForward ? Pitch( leaningForward ) - basePitch : 4f;
			float leanBackward = Sample( bicycle ? "in_air_freewheel_char" : "sit_balance_bwd" ) is { } leaningBackward ? Pitch( leaningBackward ) - basePitch : -7f;
			return new( ankleLeft, ankleRight, new Vector2( Math.Clamp( leanForward, 0f, 22f ), Math.Clamp( -leanBackward, 0f, 22f ) ) );

			int Bone( string name ) => Array.FindIndex( bones, bone => bone.Name.Equals( name, StringComparison.OrdinalIgnoreCase ) );
			bool AnkleFits( Vector3 ankle ) => ankle.IsFinite && MathF.Abs( ankle.x ) < 21f && MathF.Abs( ankle.y ) < 32f && ankle.z is > -34f and < -7f;
			float Pitch( Vector3[] pose )
			{
				var spine = pose[chest] - pose[pelvis];
				return MathF.Atan2( spine.Dot( forward ), spine.z ).RadianToDegree();
			}

			Vector3[] Sample( string name )
			{
				var clip = clips.FirstOrDefault( item => item.Name == $"pack:/{name}.clip" );
				if ( clip.Address == 0 || AnimationDictionary.ReadSegments( resource, clip ).FirstOrDefault() is not { Animation: > 0 } segment )
					return null;
				if ( !decoded.TryGetValue( segment.Animation, out var animation ) )
					decoded.Add( segment.Animation, animation = AnimationFrames.Read( resource, segment.Animation ) );
				if ( animation.Duration <= 0f ) return null;
				int frameCount = animation.Frames.GetLength( 0 );
				int sample = (int)Math.Clamp( (segment.StartTime + segment.EndTime) * 0.5f / animation.Duration * (frameCount - 1), 0, frameCount - 1 );
				var locals = bones.Select( bone => new Transform( (Vector3)bone.Position, (Rotation)bone.Rotation ) ).ToArray();
				for ( int i = 0; i < animation.Tracks.Length; ++i )
				{
					var track = animation.Tracks[i];
					int bone = Array.FindIndex( bones, item => item.Tag == track.Bone );
					if ( bone < 0 ) continue;
					var point = animation.Frames[sample, i];
					if ( track.Kind == 0 ) locals[bone].Position = new( point.X, point.Y, point.Z );
					if ( track.Kind == 1 && point.LengthSquared() > 1e-8f ) locals[bone].Rotation = new Rotation( point.X, point.Y, point.Z, point.W ).Normal;
				}
				for ( int i = 0; i < bones.Length; ++i )
				{
					if ( bones[i].Parent >= i || bones[i].Parent < -1 ) return null;
					if ( bones[i].Parent >= 0 ) locals[i] = locals[bones[i].Parent].ToWorld( locals[i] );
				}
				return locals.Select( pose => pose.Position ).ToArray();
			}
		}
		catch ( Exception exception ) when ( exception is InvalidDataException or ArgumentOutOfRangeException or OverflowException )
		{
			WorldSession.StreamingLog.Warning( exception, $"Could not read GTA bike rider pose {dictionary}." );
			return null;
		}
	}
}
