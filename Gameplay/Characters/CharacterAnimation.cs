using System;
using System.Collections.Generic;
using System.IO;
using GtaV.ManagedReader;
using Sandbox;

namespace GtaV;

internal static class CharacterAnimation
{
	static readonly Rotation Basis = Rotation.FromYaw( 90 );
	internal static readonly Transform ModelBasis = new( Vector3.Up * PacketReader.UnitsPerMetre, Basis );

	internal static Transform[] BuildBindPose( FragmentPose.BoneBinding[] bones )
	{
		var pose = new Transform[bones.Length];
		for ( int i = 0; i < bones.Length; i++ )
		{
			var bone = bones[i];
			if ( bone.Parent >= i || bone.Parent < -1 || (Vector3)bone.Scale != Vector3.One )
				throw new InvalidDataException( "Unsupported GTA character bind transform." );
			var local = new Transform( (Vector3)bone.Position * PacketReader.UnitsPerMetre, (Rotation)bone.Rotation );
			pose[i] = (bone.Parent < 0 ? ModelBasis : pose[bone.Parent]).ToWorld( local );
		}
		return pose;
	}

	internal static void Add( ModelBuilder builder, FragmentPose.BoneBinding[] bones,
		string name, AnimationDictionary.Segment segment, AnimationFrames.Animation animation ) =>
		AddSequence( builder, bones, $"gta_{name}", segment, animation, ModelBasis, looping: true );

	internal static AnimationFrames.Animation FillMissingFingerRotations( FragmentPose.BoneBinding[] bones,
		AnimationFrames.Animation action, float gripTime, AnimationFrames.Animation grip )
	{
		if ( !float.IsFinite( grip.Duration ) || grip.Duration <= 0f || !float.IsFinite( gripTime ) || grip.Frames.GetLength( 0 ) == 0 ) return action;
		var rightFingers = new HashSet<ushort>();
		foreach ( var bone in bones )
			if ( bone.Name.StartsWith( "SKEL_R_Finger", StringComparison.Ordinal ) ) rightFingers.Add( bone.Tag );
		foreach ( var track in action.Tracks )
			if ( track.Kind == 1 ) rightFingers.Remove( track.Bone );
		var additions = new List<int>();
		for ( int index = 0; index < grip.Tracks.Length; index++ )
			if ( grip.Tracks[index].Kind == 1 && rightFingers.Remove( grip.Tracks[index].Bone ) ) additions.Add( index );
		if ( additions.Count == 0 ) return action;

		var tracks = new AnimationFrames.Track[action.Tracks.Length + additions.Count];
		action.Tracks.CopyTo( tracks, 0 );
		var frames = new System.Numerics.Vector4[action.Frames.GetLength( 0 ), tracks.Length];
		int gripFrame = (int)MathF.Round( Math.Clamp( gripTime / grip.Duration, 0f, 1f ) * (grip.Frames.GetLength( 0 ) - 1) );
		for ( int index = 0; index < additions.Count; index++ ) tracks[action.Tracks.Length + index] = grip.Tracks[additions[index]];
		for ( int frame = 0; frame < frames.GetLength( 0 ); frame++ )
		{
			for ( int track = 0; track < action.Tracks.Length; track++ ) frames[frame, track] = action.Frames[frame, track];
			for ( int index = 0; index < additions.Count; index++ ) frames[frame, action.Tracks.Length + index] = grip.Frames[gripFrame, additions[index]];
		}
		return new( action.Duration, tracks, frames );
	}

	internal static void AddSequence( ModelBuilder builder, FragmentPose.BoneBinding[] bones, string name,
		AnimationDictionary.Segment segment, AnimationFrames.Animation animation, Transform modelBasis, bool looping )
	{
		float end = Math.Min( segment.EndTime, animation.Duration );
		if ( !float.IsFinite( end ) || !float.IsFinite( segment.StartTime ) || segment.StartTime < 0 ||
			end <= segment.StartTime || !float.IsFinite( segment.Rate ) || segment.Rate <= 0 || animation.Frames.GetLength( 0 ) < 2 )
			throw new InvalidDataException( $"Invalid playback range for GTA animation {name}." );

		var tracks = new Dictionary<(ushort Bone, int Kind), int>();
		for ( int i = 0; i < animation.Tracks.Length; i++ )
			tracks.TryAdd( (animation.Tracks[i].Bone, animation.Tracks[i].Kind), i );

		const float SampleRate = 30;
		int intervals = Math.Max( 1, (int)MathF.Round( (end - segment.StartTime) * SampleRate ) );
		var sequence = builder.AddAnimation( name, intervals * segment.Rate / (end - segment.StartTime) ).WithLooping( looping );
		var frame = new Transform[bones.Length];
		float sourceRate = (animation.Frames.GetLength( 0 ) - 1) / animation.Duration;
		for ( int sample = 0; sample <= intervals; sample++ )
		{
			float position = Math.Clamp( (segment.StartTime + (end - segment.StartTime) * sample / intervals) * sourceRate,
				0, animation.Frames.GetLength( 0 ) - 1 );
			int first = (int)position;
			int second = Math.Min( first + 1, animation.Frames.GetLength( 0 ) - 1 );
			float fraction = position - first;
			for ( int i = 0; i < bones.Length; i++ )
			{
				var bone = bones[i];
				var rotation = (Rotation)bone.Rotation;
				var translation = (Vector3)bone.Position;
				if ( tracks.TryGetValue( (bone.Tag, 1), out int track ) )
					rotation = Rotation.Slerp( ReadRotation( first, track ), ReadRotation( second, track ), fraction );
				if ( tracks.TryGetValue( (bone.Tag, 0), out track ) )
				{
					var point = System.Numerics.Vector4.Lerp( animation.Frames[first, track], animation.Frames[second, track], fraction );
					translation = new Vector3( point.X, point.Y, point.Z );
				}
				var local = new Transform( translation * PacketReader.UnitsPerMetre, rotation );
				frame[i] = bone.Parent < 0 ? modelBasis.ToWorld( local ) : local;
			}
			sequence.AddFrame( frame.AsSpan() );
		}

		Rotation ReadRotation( int frameIndex, int track )
		{
			var value = animation.Frames[frameIndex, track];
			if ( !float.IsFinite( value.LengthSquared() ) || value.LengthSquared() < 1e-8f )
				throw new InvalidDataException( $"GTA animation {name} contains an invalid rotation." );
			return new Rotation( value.X, value.Y, value.Z, value.W ).Normal;
		}
	}
}
