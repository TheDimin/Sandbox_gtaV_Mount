using System;
using System.Threading;
using System.Threading.Tasks;
using GtaV.ManagedReader;

namespace GtaV;

internal sealed class AutomationTransport( AutomationTimeline timeline )
{
	int nextMessage;
	internal long Frame { get; private set; }

	internal AutomationTimeline.SeekState Seek( long frame )
	{
		var state = timeline.Seek( frame );
		int lower = 0;
		int upper = timeline.Messages.Count;
		while ( lower < upper )
		{
			int middle = lower + (upper - lower) / 2;
			if ( timeline.Messages[middle].Frame < frame ) lower = middle + 1;
			else upper = middle;
		}
		nextMessage = lower;
		Frame = frame;
		return state;
	}

	internal async ValueTask RenderAsync( Memory<short> output, int channels,
		Func<Memory<short>, CancellationToken, ValueTask> render,
		Action<AwcMidiSequence.ScheduledEvent, ReadOnlyMemory<AutomationTimeline.Note>> dispatch,
		CancellationToken token )
	{
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero( channels );
		if ( output.Length % channels != 0 ) throw new ArgumentException( "PCM output must contain whole frames.", nameof(output) );
		long end = checked(Frame + output.Length / channels);
		while ( Frame < end )
		{
			token.ThrowIfCancellationRequested();
			while ( nextMessage < timeline.Messages.Count && timeline.Messages[nextMessage].Frame == Frame )
			{
				dispatch( timeline.Messages[nextMessage], timeline.NotesForMessage( nextMessage ) );
				nextMessage++;
			}

			long boundary = nextMessage == timeline.Messages.Count ? end : Math.Min( end, timeline.Messages[nextMessage].Frame );
			int samples = checked((int)(boundary - Frame) * channels);
			await render( output[..samples], token ).ConfigureAwait( false );
			output = output[samples..];
			Frame = boundary;
		}
	}
}
