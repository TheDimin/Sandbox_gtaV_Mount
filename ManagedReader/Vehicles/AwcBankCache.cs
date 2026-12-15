using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace GtaV.ManagedReader;

internal sealed class AwcBankCache
{
	internal const int MaxBankBytes = 32 * 1024 * 1024;
	internal const int MaxTrackBytes = 8 * 1024 * 1024;
	const int MaxRetainedBytes = 64 * 1024 * 1024;
	internal sealed record Bank( byte[] Bytes, AwcDirectory Directory );
	readonly record struct CacheKey( ArchiveIndex.FileEntry File, int Offset, int Length );
	sealed record Entry( CacheKey Key, Bank Bank );

	readonly SemaphoreSlim loadGate = new( 1 );
	readonly object cacheLock = new();
	readonly object keyLock = new();
	readonly Dictionary<CacheKey, LinkedListNode<Entry>> entries = new();
	readonly LinkedList<Entry> recency = new();
	int retainedBytes;
	byte[] protectionKey;

	internal byte[] GetProtectionKey( Func<byte[]> readKey )
	{
		lock ( keyLock )
		{
			if ( protectionKey is not null ) return protectionKey;
			var key = readKey();
			if ( key is not { Length: 16 } ) throw new InvalidDataException( "Invalid AWC protection key length." );
			return protectionKey = key;
		}
	}

	internal Task<Bank> GetAsync( ArchiveIndex.FileEntry file, Stream source, Func<byte[]> readKey, CancellationToken token = default )
	{
		long length = source.Length;
		if ( length is < 16 or > MaxBankBytes || length % 4 != 0 )
			throw new InvalidDataException( "Unsupported protected AWC container size." );
		return GetDecodedAsync( new( file, -1, (int)length ), source, () => GetProtectionKey( readKey ), token );
	}

	internal async Task<byte[]> GetTrackAsync( ArchiveIndex.FileEntry file, Stream source,
		AwcDirectory.Chunk chunk, byte[] key, CancellationToken token )
	{
		if ( chunk.Length is < 16 or > MaxTrackBytes || chunk.Length % 4 != 0 )
			throw new InvalidDataException( "Unsupported protected AWC track size." );
		return (await GetDecodedAsync( new( file, chunk.Offset, chunk.Length ), source, () => key, token ).ConfigureAwait( false )).Bytes;
	}

	async Task<Bank> GetDecodedAsync( CacheKey entry, Stream source, Func<byte[]> readKey, CancellationToken token )
	{
		token.ThrowIfCancellationRequested();
		if ( FindCached( entry ) is { } resident ) return resident;

		await loadGate.WaitAsync( token ).ConfigureAwait( false );
		try
		{
			if ( FindCached( entry ) is { } loaded ) return loaded;

			var key = readKey();
			var bytes = await ReadProtectedAsync( source, Math.Max( 0, entry.Offset ), entry.Length, key, token ).ConfigureAwait( false );
			AwcDirectory directory = null;
			if ( entry.Offset < 0 )
			{
				try
				{
					using var clear = new MemoryStream( bytes, writable: false );
					directory = AwcDirectory.Read( clear );
				}
				catch ( InvalidDataException )
				{
					lock ( keyLock )
						if ( ReferenceEquals( protectionKey, key ) ) protectionKey = null;
					throw;
				}
			}
			var bank = new Bank( bytes, directory );
			token.ThrowIfCancellationRequested();

			lock ( cacheLock )
			{
				while ( retainedBytes > MaxRetainedBytes - entry.Length )
				{
					var oldest = recency.Last;
					retainedBytes -= oldest.Value.Bank.Bytes.Length;
					entries.Remove( oldest.Value.Key );
					recency.RemoveLast();
				}
				entries.Add( entry, recency.AddFirst( new Entry( entry, bank ) ) );
				retainedBytes += bytes.Length;
			}
			return bank;
		}
		finally
		{
			loadGate.Release();
		}
	}

	Bank FindCached( CacheKey key )
	{
		lock ( cacheLock )
		{
			if ( !entries.TryGetValue( key, out var cached ) ) return null;
			recency.Remove( cached );
			recency.AddFirst( cached );
			return cached.Value.Bank;
		}
	}

	internal static async Task<byte[]> ReadProtectedAsync( Stream source, int offset, int length, byte[] key, CancellationToken token )
	{
		const int ReadWindowBytes = 64 * 1024;
		var bytes = new byte[length];
		source.Position = offset;
		for ( int i = 0; i < bytes.Length; i += ReadWindowBytes )
			await source.ReadExactlyAsync( bytes.AsMemory( i, Math.Min( ReadWindowBytes, length - i ) ), token ).ConfigureAwait( false );
		GranularWaveBank.DecryptContainer( bytes, key, token );
		return bytes;
	}
}
