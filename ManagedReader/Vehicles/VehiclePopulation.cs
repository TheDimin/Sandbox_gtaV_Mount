using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NumericsVector3 = System.Numerics.Vector3;
using System.Text;
using System.Xml.Linq;
using static GtaV.ManagedReader.PsoResource;

namespace GtaV.ManagedReader;

internal sealed class VehiclePopulation
{
	internal sealed record Vehicle( string Name, HashSet<string> Flags );
	internal sealed record Allocation( int Parked, int LowPriority, (uint Group, int Weight)[] Groups );
	readonly record struct Zone( WorldZone Bounds, uint SinglePlayer, uint Multiplayer );

	readonly Dictionary<uint, Vehicle> vehicles = new();
	readonly Dictionary<uint, uint[]> groups = new();
	readonly Dictionary<uint, uint[]> sets = new();
	readonly Dictionary<uint, Allocation[]> schedules = new();
	Zone[] zones = [];

	internal static VehiclePopulation Read( ArchiveIndex index, ArchiveContent content, WorldZone[] worldZones )
	{
		byte[] Read( string name, string extension ) => index.Find( ArchiveIndex.HashName( name ), extension ) is { } file
			? content.Extract( file ) : throw new InvalidDataException( $"Missing GTA population file {name}{extension}." );

		var result = new VehiclePopulation();
		result.ReadGroups( Read( "popgroups", ".ymt" ) );
		result.ReadSchedules( Encoding.UTF8.GetString( Read( "popcycle", ".dat" ) ) );
		result.ReadZones( Read( "zonebind", ".ymt" ), worldZones );
		result.ReadSets( Read( "vehiclemodelsets", ".meta" ) );

		foreach ( var file in index.Files.ToArray().Where( f => f.Stem == "vehicles" && f.Extension == ".meta" && index.Ranks[f.Rank].Active )
			.OrderBy( f => index.Ranks[f.Rank] ).ThenBy( f => f.ScanOrder ) )
			result.ReadVehicles( content.Extract( file ), index );

		if ( result.groups.Count == 0 || result.zones.Length == 0 || result.vehicles.Count == 0 )
			throw new InvalidDataException( "GTA parked vehicle population data is empty." );
		return result;
	}

	void ReadGroups( byte[] bytes )
	{
		var pso = new PsoResource( bytes );
		var rows = pso.Array( pso.Root, Hash( "vehGroups" ) );
		for ( int i = 0; i < rows.Count; i++ )
		{
			var row = pso.ObjectAt( rows, i );
			uint name = pso.GetHash( row, Hash( "Name" ) );
			var models = pso.Array( row, Hash( "models" ) );
			var entries = new uint[models.Count];
			for ( int j = 0; j < models.Count; j++ )
				entries[j] = pso.GetHash( pso.ObjectAt( models, j ), Hash( "Name" ) );
			if ( name != 0 ) groups[name] = entries;
		}
	}

	void ReadSchedules( string text )
	{
		using var reader = new StringReader( text );
		var rows = new List<Allocation>();
		uint schedule = 0;
		bool readName = false;
		while ( reader.ReadLine() is { } line )
		{
			var fields = line.Split( [' ', '\t', ','], StringSplitOptions.RemoveEmptyEntries );
			if ( fields.Length == 0 || fields[0].StartsWith( "//", StringComparison.Ordinal ) ) continue;
			if ( fields[0] == "POP_SCHEDULE:" )
			{
				rows.Clear();
				readName = true;
			}
			else if ( readName )
			{
				schedule = ArchiveIndex.HashName( fields[0] );
				readName = false;
			}
			else if ( fields[0] == "END_POP_SCHEDULE" )
			{
				if ( rows.Count == 12 ) schedules[schedule] = rows.ToArray();
			}
			else if ( fields.Length >= 11 && int.TryParse( fields[3], out int parked ) && int.TryParse( fields[4], out int lowPriority ) )
			{
				var weights = new List<(uint, int)>();
				int cars = System.Array.IndexOf( fields, "cars" );
				for ( int i = cars + 1; cars >= 0 && i + 1 < fields.Length; i += 2 )
				{
					if ( !int.TryParse( fields[i + 1], out int weight ) ) break;
					if ( weight > 0 ) weights.Add( (ArchiveIndex.HashName( fields[i] ), weight) );
				}
				rows.Add( new( parked, lowPriority, weights.ToArray() ) );
			}
		}
	}

	void ReadZones( byte[] bytes, WorldZone[] worldZones )
	{
		var pso = new PsoResource( bytes );
		var rows = pso.Array( pso.Root, Hash( "zones" ) );
		var bindings = new Dictionary<string, (uint SinglePlayer, uint Multiplayer)>( StringComparer.OrdinalIgnoreCase );
		for ( int i = 0; i < rows.Count; i++ )
		{
			var item = pso.ObjectAt( rows, i );
			string name = pso.GetString( item, Hash( "zoneName" ) );
			uint schedule = pso.GetHash( item, Hash( "spName" ) );
			if ( name.Length > 0 ) bindings[name] = (schedule, pso.GetHash( item, Hash( "mpName" ) ));
		}

		var result = new List<Zone>();
		foreach ( var zone in worldZones )
			if ( bindings.TryGetValue( zone.Name, out var binding ) ) result.Add( new( zone, binding.SinglePlayer, binding.Multiplayer ) );
		zones = result.ToArray();
	}

	void ReadSets( byte[] bytes )
	{
		using var stream = new MemoryStream( bytes );
		foreach ( var set in XDocument.Load( stream ).Root?.Element( "ModelSets" )?.Elements( "Item" ) ?? [] )
		{
			string name = (string)set.Element( "Name" );
			if ( string.IsNullOrWhiteSpace( name ) ) continue;
			sets[ArchiveIndex.HashName( name )] = (set.Element( "Models" )?.Elements( "Item" ) ?? [])
				.Select( x => (string)x.Element( "Name" ) ).Where( x => !string.IsNullOrWhiteSpace( x ) )
				.Select( x => ArchiveIndex.HashName( x ) ).ToArray();
		}
	}

	void ReadVehicles( byte[] bytes, ArchiveIndex index )
	{
		using var stream = new MemoryStream( bytes );
		foreach ( var row in XDocument.Load( stream ).Root?.Element( "InitDatas" )?.Elements( "Item" ) ?? [] )
		{
			string name = (string)row.Element( "modelName" );
			if ( string.IsNullOrWhiteSpace( name ) ) continue;
			uint hash = ArchiveIndex.HashName( name );
			if ( (string)row.Element( "type" ) != "VEHICLE_TYPE_CAR" || index.Find( hash, ".yft" ) is not { } fragment )
			{
				vehicles.Remove( hash );
				continue;
			}
			var flags = ((string)row.Element( "flags" ) ?? "").Split( [' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries );
			vehicles[hash] = new( fragment.Stem, new( flags, StringComparer.Ordinal ) );
		}
	}

	internal (uint Schedule, Allocation Allocation) GetAllocation( NumericsVector3 position, int hour, bool multiplayer = false )
	{
		foreach ( var zone in zones )
		{
			if ( !zone.Bounds.Contains( position ) ) continue;
			uint schedule = multiplayer ? zone.Multiplayer : zone.SinglePlayer;
			if ( schedules.TryGetValue( schedule, out var rows ) ) return (schedule, rows[Math.Clamp( hour, 0, 23 ) / 2]);
		}
		return default;
	}

	internal IEnumerable<Vehicle> Candidates( VehicleGenerator generator, Allocation allocation, Random random )
	{
		if ( generator.Model != 0 )
		{
			if ( vehicles.TryGetValue( generator.Model, out var fixedModel ) ) yield return fixedModel;
			yield break;
		}
		if ( generator.Scenario is { ModelSet: > 0 } scenario )
		{
			if ( sets.TryGetValue( scenario.ModelSet, out var scenarioModels ) )
			{
				foreach ( uint hash in scenarioModels.OrderBy( _ => random.Next() ) )
					if ( vehicles.TryGetValue( hash, out var vehicle ) ) yield return vehicle;
			}
			yield break;
		}
		if ( allocation is null || generator.Rule is 5 or 9 or >= 12 ) yield break;

		var allowed = new Dictionary<uint, double>();
		foreach ( var (group, weight) in allocation.Groups )
		{
			if ( !groups.TryGetValue( group, out var members ) || members.Length == 0 ) continue;
			foreach ( uint model in members )
				allowed[model] = allowed.GetValueOrDefault( model ) + (double)weight / members.Length;
		}

		var candidates = allowed.Keys.ToArray();
		if ( sets.TryGetValue( generator.Group, out var set ) && !groups.ContainsKey( generator.Group ) )
			candidates = candidates.Intersect( set ).ToArray();
		else if ( groups.TryGetValue( generator.Group, out var group ) )
		{
			var preferred = candidates.Intersect( group ).ToArray();
			if ( preferred.Length > 0 ) candidates = preferred;
		}
		foreach ( uint model in candidates.OrderBy( x => -Math.Log( 1 - random.NextDouble() ) / allowed[x] ) )
		{
			if ( !vehicles.TryGetValue( model, out var vehicle ) || vehicle.Flags.Contains( "FLAG_DONT_SPAWN_IN_CARGEN" )
				|| vehicle.Flags.Contains( "FLAG_EXTRAS_TAXI" ) || vehicle.Flags.Contains( "FLAG_LAW_ENFORCEMENT" ) ) continue;
			string requiredFlag = generator.Rule switch
			{
				1 or 2 => "FLAG_SPORTS",
				3 or 4 => "FLAG_BIG",
				7 or 8 => "FLAG_DELIVERY",
				10 or 11 => "FLAG_POOR_CAR",
				_ => null
			};
			bool requiresFlag = generator.Rule is 1 or 3 or 7 or 10;
			if ( requiredFlag is not null && vehicle.Flags.Contains( requiredFlag ) != requiresFlag ) continue;
			yield return vehicle;
		}
	}
}
