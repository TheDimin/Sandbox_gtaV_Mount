using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using GtaV.ManagedReader;

namespace GtaV;

internal sealed class GranularProfileCache( long pcmBudgetBytes = 64L * 1024 * 1024 )
{
	internal readonly record struct Key( ArchiveIndex.FileEntry Bank, VehicleAudioCatalog.GranularProfile Profile );
	sealed record Entry( Key Key, GranularEngineMixer Mixer, long Bytes );

	readonly object gate = new();
	readonly Dictionary<Key, Lazy<Task<GranularEngineMixer>>> pending = new();
	readonly Dictionary<Key, LinkedListNode<Entry>> resident = new();
	readonly LinkedList<Entry> recency = new();
	long retainedBytes;

	internal Task<GranularEngineMixer> GetAsync( Key key, Func<Task<GranularEngineMixer>> load )
	{
		Lazy<Task<GranularEngineMixer>> request;
		lock ( gate )
		{
			if ( resident.TryGetValue( key, out var cached ) )
			{
				recency.Remove( cached );
				recency.AddFirst( cached );
				return Task.FromResult( cached.Value.Mixer );
			}
			if ( !pending.TryGetValue( key, out request ) )
				pending.Add( key, request = new( () => LoadAsync( key, load ) ) );
		}
		return request.Value;
	}

	async Task<GranularEngineMixer> LoadAsync( Key key, Func<Task<GranularEngineMixer>> load )
	{
		try
		{
			var mixer = await load().ConfigureAwait( false );
			if ( mixer is null ) return null;
			long bytes = mixer.PcmBytes;
			if ( bytes > pcmBudgetBytes ) return mixer;
			lock ( gate )
			{
				while ( retainedBytes > pcmBudgetBytes - bytes )
				{
					var oldest = recency.Last;
					retainedBytes -= oldest.Value.Bytes;
					resident.Remove( oldest.Value.Key );
					recency.RemoveLast();
				}
				resident.Add( key, recency.AddFirst( new Entry( key, mixer, bytes ) ) );
				retainedBytes += bytes;
			}
			return mixer;
		}
		finally
		{
			lock ( gate ) pending.Remove( key );
		}
	}
}
