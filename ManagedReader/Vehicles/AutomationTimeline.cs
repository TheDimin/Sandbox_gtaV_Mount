using System;
using System.Collections.Generic;
using System.Linq;

namespace GtaV.ManagedReader;

internal sealed class AutomationTimeline
{
	internal readonly record struct Note( long Frame, byte Channel, byte Key, byte Velocity, bool IsOn, byte Mode, uint Sound );
	internal readonly record struct ActiveNote( Note Start, long ElapsedFrames );
	internal sealed record SeekState( int NextEvent, IReadOnlyList<ActiveNote> Active, IReadOnlyList<AwcMidiSequence.ScheduledEvent> Controls );
	readonly record struct VoiceKey( byte Channel, byte Key, byte Mode, uint Sound );
	readonly long?[] ends;
	readonly Note[] mappedNotes;
	readonly int[] firstNotes;
	readonly List<AwcMidiSequence.ScheduledEvent> controls = new();
	internal IReadOnlyList<Note> Notes { get; }
	internal IReadOnlyList<AwcMidiSequence.ScheduledEvent> Messages { get; }

	internal AutomationTimeline( AwcMidiSequence sequence, VehicleAudioCatalog.AutomationSource source, int sampleRate,
		float playbackRate, int pattern = 0 )
	{
		var notes = new List<Note>();
		var ordinals = new List<int>();
		Messages = Array.AsReadOnly( sequence.Schedule( sampleRate, pattern, playbackRate ) );
		firstNotes = new int[Messages.Count + 1];
		for ( int ordinal = 0; ordinal < Messages.Count; ordinal++ )
		{
			firstNotes[ordinal] = notes.Count;
			var item = Messages[ordinal];
			var message = item.Message;
			int status = message.Status & 0xf0;
			if ( status is 0xb0 or 0xc0 or 0xd0 or 0xe0 ) controls.Add( item );
			if ( status is not (0x80 or 0x90) ) continue;
			byte channel = (byte)(message.Status & 15);
			byte key = message.Data.Span[0];
			byte velocity = message.Data.Span[1];
			foreach ( var range in source.Notes ?? [] )
				if ( key >= range.FirstNote && key <= range.LastNote )
				{
					notes.Add( new( item.Frame, channel, key, velocity, status == 0x90 && velocity != 0, range.Mode, range.Child ) );
					ordinals.Add( ordinal );
				}
		}
		firstNotes[Messages.Count] = notes.Count;
		mappedNotes = notes.ToArray();
		Notes = Array.AsReadOnly( mappedNotes );
		ends = FindNoteEnds( notes, ordinals );
	}

	internal ReadOnlyMemory<Note> NotesForMessage( int ordinal )
		=> mappedNotes.AsMemory( firstNotes[ordinal], firstNotes[ordinal + 1] - firstNotes[ordinal] );

	long?[] FindNoteEnds( List<Note> notes, List<int> ordinals )
	{
		var ends = new long?[notes.Count];
		var pending = new Dictionary<VoiceKey, Queue<int>>();
		int next = 0;
		for ( int ordinal = 0; ordinal < Messages.Count; ordinal++ )
		{
			var item = Messages[ordinal];
			var message = item.Message;
			if ( (message.Status & 0xf0) == 0xb0 && message.Data.Span[0] is 120 or 123 )
			{
				int channel = message.Status & 15;
				foreach ( var key in pending.Keys.Where( key => key.Channel == channel ).ToArray() )
				{
					foreach ( int start in pending[key] ) ends[start] = item.Frame;
					pending.Remove( key );
				}
			}
			while ( next < notes.Count && ordinals[next] == ordinal )
			{
				var note = notes[next];
				var key = new VoiceKey( note.Channel, note.Key, note.Mode, note.Sound );
				if ( note.IsOn )
				{
					if ( !pending.TryGetValue( key, out var queue ) )
						pending.Add( key, queue = new() );
					queue.Enqueue( next );
				}
				else if ( pending.TryGetValue( key, out var queue ) && queue.TryDequeue( out int start ) )
				{
					ends[start] = note.Frame;
					if ( queue.Count == 0 ) pending.Remove( key );
				}
				next++;
			}
		}
		return ends;
	}

	internal SeekState Seek( long frame )
	{
		int next = FindFirstAtOrAfter( frame );
		var active = new List<ActiveNote>();
		for ( int i = 0; i < next; i++ )
		{
			var note = Notes[i];
			if ( note.IsOn && (ends[i] is not { } end || end >= frame) )
				active.Add( new( note, frame - note.Frame ) );
		}
		var state = new Dictionary<(byte Status, byte Controller), int>();
		for ( int i = 0; i < controls.Count && controls[i].Frame < frame; i++ )
		{
			var message = controls[i].Message;
			bool change = (message.Status & 0xf0) == 0xb0;
			byte number = change ? message.Data.Span[0] : (byte)0;
			if ( change && number is 120 or 123 ) continue;
			state[(message.Status, number)] = i;
		}
		var restored = state.Values.Order().Select( index => controls[index] ).ToArray();
		return new( next, active.AsReadOnly(), Array.AsReadOnly( restored ) );
	}

	internal int FindFirstAtOrAfter( long frame )
	{
		ArgumentOutOfRangeException.ThrowIfNegative( frame );
		int lower = 0;
		int upper = Notes.Count;
		while ( lower < upper )
		{
			int middle = lower + (upper - lower) / 2;
			if ( Notes[middle].Frame < frame ) lower = middle + 1;
			else upper = middle;
		}
		return lower;
	}
}
