using System;
using System.Collections.Generic;
using System.IO;
using NumericsQuaternion = System.Numerics.Quaternion;
using NumericsVector4 = System.Numerics.Vector4;

namespace GtaV.ManagedReader;

internal static class WeaponClipTracks
{
	internal static (AnimationDictionary.Segment Segment, AnimationFrames.Animation Frames) Read(
		RscResource resource, AnimationDictionary.Clip clip, int segmentIndex = -1 )
	{
		var segments = AnimationDictionary.ReadSegments( resource, clip );
		if ( segments.Length == 0 || segmentIndex >= segments.Length )
			throw new InvalidDataException( "Weapon clip has no requested segment." );
		if ( segmentIndex >= 0 || segments.Length == 1 )
			return ReadSegment( segments[Math.Max( 0, segmentIndex )] );

		var sources = new (AnimationDictionary.Segment Segment, AnimationFrames.Animation Frames)[segments.Length];
		var tracks = new List<AnimationFrames.Track>();
		var seen = new HashSet<AnimationFrames.Track>();
		float duration = 0;
		for ( int i = 0; i < segments.Length; ++i )
		{
			var source = sources[i] = ReadSegment( segments[i] );
			float length = (source.Segment.EndTime - source.Segment.StartTime) / source.Segment.Rate;
			if ( i == 0 ) duration = length;
			if ( !float.IsFinite( length ) || MathF.Abs( duration - length ) > 1f / 30f )
				throw new InvalidDataException( "Weapon clip layers have different playback lengths." );
			foreach ( var track in source.Frames.Tracks )
			{
				if ( !seen.Add( track ) )
					throw new InvalidDataException( "Weapon clip layers have overlapping tracks." );
				tracks.Add( track );
			}
		}

		double requestedFrames = Math.Ceiling( duration * 30.0 ) + 1;
		if ( requestedFrames > int.MaxValue || requestedFrames * tracks.Count > 4_000_000 )
			throw new InvalidDataException( "Weapon clip layers exceed the frame limit." );
		int count = Math.Max( 2, (int)requestedFrames );
		var merged = new NumericsVector4[count, tracks.Count];
		int column = 0;
		foreach ( var (segment, source) in sources )
		{
			int last = source.Frames.GetLength( 0 ) - 1;
			for ( int frame = 0; frame < count; ++frame )
			{
				float time = Math.Min( segment.EndTime, segment.StartTime + frame * duration / (count - 1) * segment.Rate );
				float position = Math.Clamp( time / source.Duration * last, 0, last );
				int first = (int)position;
				int next = Math.Min( first + 1, last );
				float fraction = position - first;
				for ( int track = 0; track < source.Tracks.Length; ++track )
				{
					var from = source.Frames[first, track];
					var to = source.Frames[next, track];
					merged[frame, column + track] = source.Tracks[track].Kind == 1
						? SampleRotation( from, to, fraction )
						: NumericsVector4.Lerp( from, to, fraction );
				}
			}
			column += source.Tracks.Length;
		}
		return (new( 0, 0, duration, 1 ), new( duration, tracks.ToArray(), merged ));

		(AnimationDictionary.Segment, AnimationFrames.Animation) ReadSegment( AnimationDictionary.Segment segment )
		{
			var frames = AnimationFrames.Read( resource, segment.Animation );
			float end = Math.Min( segment.EndTime, frames.Duration );
			if ( !float.IsFinite( segment.StartTime ) || segment.StartTime < 0 || !float.IsFinite( end ) ||
				end <= segment.StartTime || !float.IsFinite( segment.Rate ) || segment.Rate <= 0 ||
				frames.Frames.GetLength( 0 ) < 2 )
				throw new InvalidDataException( "Invalid weapon animation playback range." );
			return (segment with { EndTime = end }, frames);
		}
	}

	static NumericsVector4 SampleRotation( NumericsVector4 from, NumericsVector4 to, float fraction )
	{
		var value = NumericsQuaternion.Slerp( new( from.X, from.Y, from.Z, from.W ), new( to.X, to.Y, to.Z, to.W ), fraction );
		return new( value.X, value.Y, value.Z, value.W );
	}
}
