using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using GtaV.ManagedReader;

namespace GtaV;

internal sealed class AutomationSamplePlayer( AutomationTimeline timeline, int sampleRate,
	IReadOnlyDictionary<uint, AwcCueVoice> recordings, Func<AutomationTimeline.Note, VehicleAudioCatalog.SoundMix> resolveMix )
	: IAsyncDisposable
{
	sealed record Voice( AutomationTimeline.Note Note, AwcResampledVoice Pcm );
	readonly AutomationTransport transport = new( timeline );
	readonly List<Voice> playing = new();
	readonly float[] mix = new float[AwcResampledVoice.WindowFrames];
	readonly long endFrame = timeline.Messages.Count == 0 ? 0 : checked(timeline.Messages[^1].Frame + 1);
	internal int SampleRate => sampleRate;

	internal void Seek( long frame )
	{
		var state = transport.Seek( frame );
		playing.Clear();
		foreach ( var note in state.Active )
			Start( note.Start );
	}

	internal Task SeekAsync( uint frame, CancellationToken token )
	{
		token.ThrowIfCancellationRequested();
		Seek( frame );
		return Task.CompletedTask;
	}

	internal async Task<int> ReadAsync( short[] output, int frames, CancellationToken token )
	{
		ArgumentOutOfRangeException.ThrowIfNegative( frames );
		ArgumentOutOfRangeException.ThrowIfGreaterThan( frames, output.Length );
		frames = (int)Math.Min( frames, Math.Max( 0, endFrame - transport.Frame ) );
		await transport.RenderAsync( output.AsMemory( 0, frames ), 1, MixAsync, Dispatch, token ).ConfigureAwait( false );
		return frames;
	}

	void Dispatch( AwcMidiSequence.ScheduledEvent item, ReadOnlyMemory<AutomationTimeline.Note> notes )
	{
		var message = item.Message;
		int channel = message.Status & 15;
		if ( (message.Status & 0xf0) == 0xb0 && message.Data.Span[0] is 120 or 123 )
			playing.RemoveAll( voice => voice.Note.Channel == channel );

		foreach ( var note in notes.Span )
		{
			if ( note.IsOn ) Start( note );
			else
			{
				int index = playing.FindIndex( voice => voice.Note.Channel == note.Channel && voice.Note.Key == note.Key
					&& voice.Note.Mode == note.Mode && voice.Note.Sound == note.Sound );
				if ( index >= 0 ) playing.RemoveAt( index );
			}
		}
	}

	void Start( AutomationTimeline.Note note )
	{
		if ( note.Sound == 0 ) return;
		if ( !recordings.TryGetValue( note.Sound, out var recording ) )
			throw new NotSupportedException( $"DAT54 automation note 0x{note.Sound:x8} does not have a recorded voice." );
		var source = new AwcResampledVoice( recording, resolveMix( note ), sampleRate );
		playing.Add( new( note, source ) );
	}

	async ValueTask MixAsync( Memory<short> output, CancellationToken token )
	{
		for ( int offset = 0; offset < output.Length; )
		{
			int count = Math.Min( output.Length - offset, mix.Length );
			Array.Clear( mix, 0, count );
			for ( int i = 0; i < playing.Count; i++ )
			{
				var voice = playing[i];
				long elapsed = transport.Frame + offset - voice.Note.Frame;
				if ( elapsed >= voice.Pcm.FrameCount ) continue;
				int start = (int)elapsed;
				int available = Math.Min( count, voice.Pcm.FrameCount - start );
				await voice.Pcm.ReadAsync( start, available, token ).ConfigureAwait( false );
				for ( int frame = 0; frame < available; frame++ )
					mix[frame] += voice.Pcm.ReadSample( start + frame );
			}
			for ( int frame = 0; frame < count; frame++ )
				output.Span[offset + frame] = (short)Math.Clamp( MathF.Round( mix[frame] ), short.MinValue, short.MaxValue );
			offset += count;
		}
	}

	public async ValueTask DisposeAsync()
	{
		foreach ( var voice in recordings.Values )
			await voice.DisposeAsync().ConfigureAwait( false );
	}
}
