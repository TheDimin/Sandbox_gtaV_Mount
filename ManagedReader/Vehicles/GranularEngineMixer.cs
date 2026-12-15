using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace GtaV.ManagedReader;

internal sealed class GranularEngineMixer
{
	internal enum Role { Idle, Acceleration, Coast }
	internal enum Source { Engine, Exhaust }
	internal readonly record struct DecodedTrack( uint StreamId, Role Mode, float Gain, byte[] Wave, Source Location = Source.Engine );

	internal static GranularEngineMixer Decode( ReadOnlySpan<byte> bank, ReadOnlySpan<byte> key, int outputRate,
		float minHertz, float maxHertz, ReadOnlySpan<DecodedTrack> tracks )
	{
		var streams = key.IsEmpty ? GranularWaveBank.Read( bank ) : GranularWaveBank.ReadEncrypted( bank, key );
		return Decode( streams, outputRate, minHertz, maxHertz, tracks );
	}

	internal static GranularEngineMixer Decode( GranularWaveBank.Stream[] streams, int outputRate,
		float minHertz, float maxHertz, ReadOnlySpan<DecodedTrack> tracks )
	{
		var metadata = streams.ToDictionary( stream => stream.Id );
		var channels = new Channel[tracks.Length];
		for ( int i = 0; i < channels.Length; i++ )
		{
			var track = tracks[i];
			if ( !metadata.TryGetValue( track.StreamId & 0x1fffffff, out var stream ) )
				throw new InvalidDataException( $"AWC stream {track.StreamId:x8} has no grain table." );
			var pcm = ReadWave( track.Wave, out int sampleRate );
			channels[i] = new( stream, pcm, sampleRate, track.Mode, track.Gain, track.Location );
		}
		return new( outputRate, minHertz, maxHertz, channels );
	}

	static ReadOnlySpan<short> ReadWave( ReadOnlySpan<byte> wave, out int sampleRate )
	{
		if ( wave.Length < 12 || !wave[..4].SequenceEqual( "RIFF"u8 ) || !wave[8..12].SequenceEqual( "WAVE"u8 ) )
			throw new InvalidDataException( "Expected a RIFF WAV file." );
		sampleRate = 0;
		ReadOnlySpan<byte> pcm = default;
		int offset = 12;
		while ( offset <= wave.Length - 8 )
		{
			var header = wave[offset..];
			uint size = BinaryPrimitives.ReadUInt32LittleEndian( header[4..] );
			if ( size > header.Length - 8 ) throw new InvalidDataException( "Truncated WAV chunk." );
			var data = header.Slice( 8, (int)size );
			if ( header[..4].SequenceEqual( "fmt "u8 ) )
			{
				if ( data.Length < 16 || BinaryPrimitives.ReadUInt16LittleEndian( data ) != 1
					|| BinaryPrimitives.ReadUInt16LittleEndian( data[2..] ) != 1
					|| BinaryPrimitives.ReadUInt16LittleEndian( data[14..] ) != 16 )
					throw new InvalidDataException( "Engine recordings must be mono PCM16." );
				sampleRate = BinaryPrimitives.ReadInt32LittleEndian( data[4..] );
			}
			if ( header[..4].SequenceEqual( "data"u8 ) ) pcm = data;
			offset += 8 + (int)size;
			if ( (size & 1) != 0 && offset < wave.Length ) offset++;
		}
		if ( sampleRate <= 0 || pcm.IsEmpty || pcm.Length % 2 != 0 )
			throw new InvalidDataException( "Invalid WAV sample rate or data." );
		return MemoryMarshal.Cast<byte, short>( pcm );
	}

	internal sealed class Channel
	{
		internal readonly Role Mode;
		internal readonly float Gain;
		internal readonly Loop[] Loops;
		internal readonly Loop[] Grains;
		internal readonly Source Location;

		internal Channel( GranularWaveBank.Stream metadata, ReadOnlySpan<short> pcm, int sampleRate, Role role, float gain, Source location = Source.Engine )
		{
			if ( sampleRate <= 0 || !float.IsFinite( gain ) || gain < 0 )
				throw new ArgumentOutOfRangeException( nameof(gain), "Invalid sample rate or channel gain." );
			Mode = role;
			Gain = gain;
			Location = location;
			var loops = new List<Loop>();
			foreach ( int[] indices in metadata.Loops )
			{
				int length = 0;
				float hertz = 0;
				bool contiguous = true;
				for ( int i = 0; i < indices.Length; i++ )
				{
					int index = indices[i];
					int start = metadata.Grains[index].Sample;
					int end = index + 1 < metadata.Grains.Length ? metadata.Grains[index + 1].Sample : pcm.Length;
					if ( start < 0 || end <= start || end > pcm.Length )
						throw new InvalidDataException( "AWC grain exceeds the decoded PCM." );
					length = checked( length + (end - start) );
					hertz += metadata.Grains[index].Hertz;
					contiguous &= i == 0 || index == indices[i - 1] + 1;
				}
				if ( contiguous )
				{
					int start = metadata.Grains[indices[0]].Sample;
					AddLoop( pcm, loops, start, start + length, hertz / indices.Length, sampleRate );
					continue;
				}

				var joined = new short[length];
				int offset = 0;
				foreach ( int index in indices )
				{
					int start = metadata.Grains[index].Sample;
					int end = index + 1 < metadata.Grains.Length ? metadata.Grains[index + 1].Sample : pcm.Length;
					pcm[start..end].CopyTo( joined.AsSpan( offset ) );
					offset += end - start;
				}
				AddLoop( joined, loops, 0, length, hertz / indices.Length, sampleRate );
			}
			if ( loops.Count == 0 && role == Role.Idle )
				AddLoop( pcm, loops, 0, pcm.Length, metadata.Grains[0].Hertz, sampleRate );
			if ( loops.Count == 0 ) throw new InvalidDataException( "Engine channel has no authored loops." );
			loops.Sort( (a, b) => a.Hertz.CompareTo( b.Hertz ) );
			Loops = loops.ToArray();
			var grains = new List<Loop>();
			if ( role != Role.Idle )
			{
				for ( int i = 0; i < metadata.Grains.Length; i++ )
				{
					var grain = metadata.Grains[i];
					int end = i + 1 < metadata.Grains.Length ? metadata.Grains[i + 1].Sample : pcm.Length;
					if ( grain.Sample >= 0 && end <= pcm.Length && end - grain.Sample >= 8 && grain.Hertz > 0 )
						grains.Add( new( grain.Hertz, sampleRate, pcm[grain.Sample..end].ToArray() ) );
				}
			}
			Grains = grains.OrderBy( grain => grain.Hertz ).ToArray();
		}

		static void AddLoop( ReadOnlySpan<short> pcm, List<Loop> loops, int start, int end, float hertz, int rate )
		{
			if ( end > pcm.Length || end <= start || end - start < 2 )
				throw new InvalidDataException( "AWC loop exceeds the decoded PCM." );
			var source = pcm[start..end];
			int fade = Math.Min( source.Length / 4, rate / 100 );
			var samples = source[fade..].ToArray();
			for ( int i = 0; i < fade; i++ )
			{
				float fraction = (i + 1f) / fade;
				int tail = samples.Length - fade + i;
				samples[tail] = (short)MathF.Round( samples[tail] + (source[i] - samples[tail]) * fraction );
			}
			loops.Add( new( hertz, rate, samples ) );
		}
	}

	internal sealed record Loop( float Hertz, int Rate, short[] Samples );
	readonly Channel[] channels;
	internal long PcmBytes => channels.Sum( channel =>
		channel.Loops.Sum( loop => loop.Samples.LongLength * sizeof(short) )
		+ channel.Grains.Sum( grain => grain.Samples.LongLength * sizeof(short) ) );
	readonly double[][] positions;
	readonly GrainVoice[] grainVoices;
	readonly Random random = new();
	readonly float minHertz;
	readonly float maxHertz;
	readonly int outputRate;
	float clockStartRevs;
	bool softenHighLoad;
	bool useGrains;
	float filteredSample;
	float runningRevs, runningLoad;
	bool started;

	internal GranularEngineMixer CreateVoice( float clockStartRevs = 0f, bool softenHighLoad = false, Source? location = null )
	{
		if ( !float.IsFinite( clockStartRevs ) || clockStartRevs < 0f || clockStartRevs >= 1f )
			throw new ArgumentOutOfRangeException( nameof(clockStartRevs) );
		var selected = location is null ? channels : Array.FindAll( channels, channel => channel.Location == location );
		return selected.Length == 0 ? null : new( outputRate, minHertz, maxHertz, selected )
		{
			clockStartRevs = clockStartRevs,
			softenHighLoad = softenHighLoad,
			useGrains = location.HasValue
		};
	}

	internal GranularEngineMixer( int outputRate, float minHertz, float maxHertz, params Channel[] channels )
	{
		if ( outputRate <= 0 || !float.IsFinite( minHertz ) || !float.IsFinite( maxHertz ) || minHertz <= 0 || maxHertz <= minHertz )
			throw new ArgumentOutOfRangeException( nameof(minHertz), "Invalid granular clock or output rate." );
		this.outputRate = outputRate;
		this.minHertz = minHertz;
		this.maxHertz = maxHertz;
		this.channels = (Channel[])channels.Clone();
		positions = Array.ConvertAll( channels, channel => new double[channel.Loops.Length] );
		grainVoices = Array.ConvertAll( channels, _ => new GrainVoice() );
	}

	internal void Render( Span<short> output, float revs, float throttle )
	{
		if ( output.IsEmpty ) return;
		revs = Unit( revs );
		throttle = Unit( throttle );
		if ( !started )
		{
			runningRevs = revs;
			runningLoad = throttle;
			started = true;
		}
		float smoothing = 1 - MathF.Exp( -20f * output.Length / outputRate );
		float previousRevs = runningRevs, previousLoad = runningLoad;
		runningRevs += (revs - runningRevs) * smoothing;
		runningLoad += (throttle - runningLoad) * smoothing;
		const int blockSize = 256;
		Span<float> mix = stackalloc float[blockSize];
		for ( int offset = 0; offset < output.Length; offset += blockSize )
		{
			var block = mix[..Math.Min( mix.Length, output.Length - offset )];
			block.Clear();
			float from = offset / (float)output.Length, to = (offset + block.Length) / (float)output.Length;
			float fromRevs = Lerp( previousRevs, runningRevs, from ), toRevs = Lerp( previousRevs, runningRevs, to );
			float fromLoad = Lerp( previousLoad, runningLoad, from ), toLoad = Lerp( previousLoad, runningLoad, to );
			for ( int i = 0; i < channels.Length; i++ )
				MixChannel( block, channels[i], positions[i], grainVoices[i], fromRevs, toRevs, fromLoad, toLoad );
			if ( softenHighLoad )
				SoftenHighLoad( block, fromRevs, toRevs, fromLoad, toLoad );
			for ( int i = 0; i < block.Length; i++ )
				output[offset + i] = (short)MathF.Round( Math.Clamp( block[i], short.MinValue, short.MaxValue ) );
		}
	}

	void SoftenHighLoad( Span<float> block, float fromRevs, float toRevs, float fromLoad, float toLoad )
	{
		const float cutoffHz = 2300f;
		float coefficient = 1f - MathF.Exp( -2f * MathF.PI * cutoffHz / outputRate );
		float blend = Amount( fromRevs, fromLoad );
		float step = (Amount( toRevs, toLoad ) - blend) / block.Length;
		for ( int i = 0; i < block.Length; i++ )
		{
			float dry = block[i];
			filteredSample += (dry - filteredSample) * coefficient;
			block[i] = Lerp( dry, filteredSample, blend );
			blend += step;
		}

		static float Amount( float revs, float load )
		{
			float redline = Unit( (revs - 0.82f) / 0.18f );
			redline *= redline * (3f - 2f * redline);
			return 0.72f * redline * Unit( (load - 0.55f) / 0.45f );
		}
	}

	void MixChannel( Span<float> output, Channel channel, double[] phase, GrainVoice voice, float fromRevs, float toRevs, float fromLoad, float toLoad )
	{
		var loops = channel.Loops;
		float clock = Unit( (toRevs - clockStartRevs) / (1f - clockStartRevs) );
		float hertz = Lerp( minHertz, maxHertz, clock );
		float fromGain = Gain( fromRevs, fromLoad ), toGain = Gain( toRevs, toLoad );
		if ( useGrains && channel.Grains.Length >= 2 )
		{
			voice.Mix( output, channel.Grains, random, outputRate, hertz, fromGain, toGain );
			return;
		}
		int upper = 0;
		while ( upper < loops.Length - 1 && loops[upper].Hertz < hertz ) upper++;
		int lower = Math.Max( 0, upper - 1 );
		float range = loops[upper].Hertz - loops[lower].Hertz;
		float blend = range > 0 ? Unit( (hertz - loops[lower].Hertz) / range ) : 0;
		MixLoop( output, loops[lower], ref phase[lower], 1 - blend );
		if ( upper != lower ) MixLoop( output, loops[upper], ref phase[upper], blend );

		float Gain( float rev, float load )
		{
			float offIdle = Unit( rev / 0.20f );
			return channel.Gain * (channel.Mode switch
			{
				Role.Idle => 1 - offIdle,
				Role.Acceleration => offIdle * load,
				_ => offIdle * (1 - load)
			});
		}

		void MixLoop( Span<float> block, Loop loop, ref double position, float weight )
		{
			double rate = loop.Rate / (double)outputRate * (channel.Mode == Role.Idle ? 1 : Math.Clamp( hertz / loop.Hertz, 0.8f, 1.25f ));
			var pcm = loop.Samples;
			float gainStep = (toGain - fromGain) * weight / block.Length;
			float gain = fromGain * weight;
			for ( int i = 0; i < block.Length; i++ )
			{
				int index = (int)position;
				int next = index + 1 == pcm.Length ? 0 : index + 1;
				float sample = Lerp( pcm[index], pcm[next], (float)(position - index) );
				gain += gainStep;
				block[i] += sample * gain;
				position += rate;
				if ( position >= pcm.Length ) position %= pcm.Length;
			}
		}
	}

	sealed class GrainVoice
	{
		Loop current, next;
		double position, nextPosition;

		internal void Mix( Span<float> output, Loop[] grains, Random random, int outputRate, float hertz, float fromGain, float toGain )
		{
			current ??= Select( grains, random, hertz, null );
			double rate = Rate( current );
			float gain = fromGain;
			float gainStep = (toGain - fromGain) / output.Length;
			for ( int i = 0; i < output.Length; i++ )
			{
				gain += gainStep;
				float sample = Sample( current, position );
				int overlap = Overlap( current );
				int overlapStart = current.Samples.Length - overlap;
				if ( position >= overlapStart )
				{
					next ??= Select( grains, random, hertz, current );
					float blend = Unit( (float)((position - overlapStart) / (overlap - 1)) );
					sample = Lerp( sample, Sample( next, nextPosition ), blend * blend * (3 - 2 * blend) );
					nextPosition += Rate( next );
				}
				output[i] += sample * gain;
				position += rate;
				if ( position < current.Samples.Length ) continue;
				current = next ?? Select( grains, random, hertz, current );
				position = Math.Min( nextPosition, current.Samples.Length / 4.0 );
				next = null;
				nextPosition = 0;
				rate = Rate( current );
			}

			double Rate( Loop grain ) => grain.Rate / (double)outputRate * Math.Clamp( hertz / grain.Hertz, 0.85f, 1.15f )
				* (grain.Samples.Length - Overlap( grain )) / grain.Samples.Length;
		}

		static int Overlap( Loop grain ) => Math.Max( 2, Math.Min( grain.Samples.Length / 4, grain.Rate / 500 ) );

		static Loop Select( Loop[] grains, Random random, float hertz, Loop previous )
		{
			int low = 0, high = grains.Length - 1;
			while ( low < high )
			{
				int middle = (low + high) / 2;
				if ( grains[middle].Hertz < hertz ) low = middle + 1;
				else high = middle;
			}
			int nearest = low > 0 && hertz - grains[low - 1].Hertz < MathF.Abs( grains[low].Hertz - hertz ) ? low - 1 : low;
			float tolerance = MathF.Abs( grains[nearest].Hertz - hertz ) + hertz * 0.025f;
			int first = nearest, last = nearest;
			while ( first > 0 && hertz - grains[first - 1].Hertz <= tolerance ) first--;
			while ( last < grains.Length - 1 && grains[last + 1].Hertz - hertz <= tolerance ) last++;
			int index = random.Next( first, last + 1 );
			if ( grains[index] == previous && first < last ) index = index == last ? first : index + 1;
			return grains[index];
		}

		static float Sample( Loop grain, double position )
		{
			var pcm = grain.Samples;
			int index = Math.Min( (int)position, pcm.Length - 1 );
			return Lerp( pcm[index], pcm[Math.Min( index + 1, pcm.Length - 1 )], (float)(position - index) );
		}
	}

	static float Unit( float value ) => float.IsFinite( value ) ? Math.Clamp( value, 0, 1 ) : 0;
	static float Lerp( float a, float b, float t ) => a + (b - a) * t;
}
