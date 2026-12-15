using System;
using System.IO;
using System.Linq;

namespace GtaV.ManagedReader;

internal sealed class RandomizedSoundSelector
{
	readonly VehicleAudioCatalog.SoundVariation[] variations;
	readonly byte[] history;
	readonly Random random;
	int nextHistory;

	internal RandomizedSoundSelector( VehicleAudioCatalog.RandomizedSound source, Random random )
	{
		variations = source.Variations;
		history = source.History.ToArray();
		this.random = random;
		nextHistory = source.HistoryIndex;
		if ( Array.Exists( variations, choice => !float.IsFinite( choice.Weight ) || choice.Weight < 0f )
			|| history.Length >= variations.Count( choice => choice.Weight > 0f )
			|| nextHistory >= Math.Max( 1, history.Length )
			|| Array.Exists( history, entry => entry != byte.MaxValue && entry >= variations.Length ) )
			throw new InvalidDataException( "Invalid DAT54 randomized sound weights or history." );
	}

	internal int Next()
	{
		double total = 0;
		for ( int i = 0; i < variations.Length; i++ )
			if ( !history.AsSpan().Contains( (byte)i ) ) total += variations[i].Weight;

		double roll = random.NextDouble() * total;
		for ( int i = 0; i < variations.Length; i++ )
		{
			if ( history.AsSpan().Contains( (byte)i ) ) continue;
			roll -= variations[i].Weight;
			if ( roll >= 0 ) continue;
			if ( history.Length != 0 )
			{
				history[nextHistory] = (byte)i;
				nextHistory = (nextHistory + 1) % history.Length;
			}
			return i;
		}
		throw new InvalidDataException( "DAT54 randomized sound could not select an eligible variation." );
	}
}
