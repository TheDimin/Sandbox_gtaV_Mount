using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace GtaV.ManagedReader;

internal sealed class WeaponMeleeActions
{
	readonly Dictionary<uint, XElement> definitions = new();
	readonly Dictionary<uint, Result> results = new();
	readonly Dictionary<uint, HitDamage> hitDamage = new();
	readonly Dictionary<uint, TargetRange> targetRanges = new();
	readonly Dictionary<uint, Branch[]> branchSets = new();
	readonly Dictionary<uint, XElement> impulseTests = new();

	internal readonly record struct Result( string Set, string FirstPersonSet, string Clip, uint Sound, uint BranchSet, uint DamageProfile );
	internal readonly record struct HitDamage( float Minimum, float Maximum );

	internal HitDamage? FindHitDamage( Result result ) =>
		hitDamage.TryGetValue( result.DamageProfile, out var damage ) ? damage : null;
	internal readonly record struct Branch( string Action, string[] Participants );
	internal readonly record struct TargetRange( float MinDistance, float MaxDistance, float MinAngle, float MaxAngle,
		float? MinGroundHeight, float? MaxGroundHeight );
	internal readonly record struct EntrySelection( int Priority, float Weight );
	internal readonly record struct Impulse( string Input, string State, float Duration, float AnalogMin, float AnalogMax );
	internal readonly record struct ActionInput( string Operation, float MaxDelaySeconds, Impulse[] Impulses );
	internal readonly record struct ComboConditions( bool StationaryOrStrafing, bool TargetOnFoot, bool RequiresKnockout, bool BlocksFriendly );
	internal readonly record struct EntryTargetConditions( bool Living, bool OnFoot, bool BlocksRunning, bool BlocksFriendly, bool BlocksRagdoll );

	internal EntryTargetConditions FindEntryTargetConditions( string action )
	{
		if ( !definitions.TryGetValue( WeaponClipSets.Id( action ), out var row ) || row.Element( "CondPedOther" ) is not { } target )
			return default;
		var tests = target.Element( "aCondSpecials" )?.Elements( "Item" ) ?? [];
		bool living = Excludes( "IsDead" );
		bool onFoot = tests.Any( item => (string)item.Element( "SpecialTest" ) == "IsOnFoot" &&
			(bool?)item.Element( "InvertSense" )?.Attribute( "value" ) != true );
		var movement = ((string)target.Element( "MovementSpeed" ))?.Split( ' ', StringSplitOptions.RemoveEmptyEntries ) ?? [];
		bool blocksRunning = movement.Length > 0 && movement.All( speed => speed is "MS_STRAFING" or "MS_STILL" or "MS_WALKING" );
		return new( living, onFoot, blocksRunning, Excludes( "IsFriendly" ), Excludes( "IsUsingRagdoll" ) );

		bool Excludes( string test ) => tests.Any( item => (string)item.Element( "SpecialTest" ) == test &&
			(bool?)item.Element( "InvertSense" )?.Attribute( "value" ) == true );
	}

	internal ComboConditions FindComboConditions( string action )
	{
		if ( !definitions.TryGetValue( WeaponClipSets.Id( action ), out var row ) ) return default;
		var movement = ((string)row.Element( "MovementSpeed" ))?.Split( ' ', StringSplitOptions.RemoveEmptyEntries ) ?? [];
		bool stationary = movement.Length > 0 && movement.All( speed => speed is "MS_STILL" or "MS_STRAFING" );
		var targetTests = row.Element( "CondPedOther" )?.Element( "aCondSpecials" );
		var selfTests = row.Element( "aCondSpecials" );
		return new( stationary, HasTest( targetTests, "IsOnFoot" ),
			HasTest( selfTests, "CanPerformKnockout" ) || HasTest( targetTests, "CanBeKnockedOut" ),
			HasTest( targetTests, "IsFriendly", inverted: true ) );

		static bool HasTest( XElement tests, string name, bool inverted = false ) => tests?.Elements( "Item" ).Any( item =>
			(string)item.Element( "SpecialTest" ) == name && ((bool?)item.Element( "InvertSense" )?.Attribute( "value" ) == true) == inverted ) == true;
	}

	internal ActionInput? FindActionInput( string action )
	{
		if ( !definitions.TryGetValue( WeaponClipSets.Id( action ), out var definition ) ||
			!impulseTests.TryGetValue( WeaponClipSets.Id( (string)definition.Element( "ImpulseTest" ) ), out var test ) )
			return null;

		var impulses = new List<Impulse>();
		foreach ( var row in test.Element( "aImpulses" )?.Elements( "Item" ) ?? [] )
		{
			string input = (string)row.Element( "Impulse" );
			string state = (string)row.Element( "State" );
			float duration = (float?)row.Element( "Duration" )?.Attribute( "value" ) ?? 0f;
			if ( string.IsNullOrWhiteSpace( input ) || string.IsNullOrWhiteSpace( state ) ||
				!float.IsFinite( duration ) || duration < 0f ) return null;
			var range = row.Element( "AnalogRange" );
			impulses.Add( new( input, state, duration, (float?)range?.Attribute( "x" ) ?? 0f, (float?)range?.Attribute( "y" ) ?? 0f ) );
		}
		float delay = (float?)definition.Element( "MaxImpulseTestDelay" )?.Attribute( "value" ) ?? 0f;
		if ( impulses.Count == 0 || !float.IsFinite( delay ) || delay < 0f ) return null;
		return new( (string)test.Element( "ImpulseOp" ), delay / 1000f, impulses.ToArray() );
	}

	internal EntrySelection? FindEntrySelection( string action, bool requireEntry = true, bool npc = false )
	{
		if ( !definitions.TryGetValue( WeaponClipSets.Id( action ), out var definition ) ) return null;
		var flags = ((string)definition.Element( "DefinitionAttrs" ))?.Split( ' ', StringSplitOptions.RemoveEmptyEntries );
		if ( flags is null || !flags.Contains( "DA_IS_ENABLED" ) || (requireEntry && !flags.Contains( npc ? "DA_AI_ENTRY_ACTION" : "DA_PLAYER_ENTRY_ACTION" )) )
			return null;
		if ( (int?)definition.Element( "Priority" )?.Attribute( "value" ) is not { } priority ||
			(float?)definition.Element( "SelectionRouletteBias" )?.Attribute( "value" ) is not { } weight ||
			!float.IsFinite( weight ) || weight <= 0f ) return null;
		return new( priority, weight );
	}

	internal TargetRange? FindTargetRange( string action )
	{
		if ( !definitions.TryGetValue( WeaponClipSets.Id( action ), out var definition ) ) return null;
		uint test = WeaponClipSets.Id( (string)definition.Element( "InterrelationTest" ) );
		return targetRanges.TryGetValue( test, out var range ) ? range : null;
	}

	internal IEnumerable<string> FindBranches( Result result, string participant )
	{
		if ( !branchSets.TryGetValue( result.BranchSet, out var branches ) ) yield break;
		foreach ( var branch in branches )
		{
			if ( branch.Participants.Contains( "PAFT_ANY" ) || branch.Participants.Contains( participant ) )
				yield return branch.Action;
		}
	}

	internal Result? Find( string action, IReadOnlySet<string> weaponTypes )
	{
		if ( !definitions.TryGetValue( WeaponClipSets.Id( action ), out var definition ) ) return null;

		foreach ( var entry in definition.Element( "aWeaponActionResults" )?.Elements( "Item" ) ?? [] )
		{
			var allowed = ((string)entry.Element( "WeaponType" ))?.Split( (char[])null, StringSplitOptions.RemoveEmptyEntries );
			if ( allowed is null || !allowed.Any( type => type == "RWT_ANY" || weaponTypes.Contains( type ) ) ) continue;
			return results.TryGetValue( WeaponClipSets.Id( (string)entry.Element( "ActionResult" ) ), out var result ) ? result : null;
		}
		return null;
	}

	internal static WeaponMeleeActions Read( ArchiveIndex index, ArchiveContent content )
	{
		var catalog = new WeaponMeleeActions();
		foreach ( var file in index.Files.ToArray()
			.Where( file => file.Extension == ".meta" && file.Stem is "definitions" or "results" or "interrelations" or "branches" or "impulses" or "damages" &&
				(file.Directory == "data/action" || file.Directory.EndsWith( "/data/action", StringComparison.Ordinal )) &&
				index.Ranks[file.Rank].Active )
			.OrderBy( file => index.Ranks[file.Rank] ).ThenBy( file => file.ScanOrder ) )
		{
			try
			{
				var bytes = content.Extract( file );
				if ( PsoResource.HasHeader( bytes ) ) continue;
				using var stream = new MemoryStream( bytes, writable: false );
				var root = XDocument.Load( stream ).Root;
				string table = file.Stem switch
				{
					"definitions" => "aActionDefinitions",
					"results" => "aActionResults",
					"branches" => "aActionBranchSets",
					"impulses" => "aImpulseTests",
					"damages" => "aDamageAndReactions",
					_ => "aInterrelationTests"
				};
				foreach ( var row in root?.Element( table )
					?.Elements( "Item" ) ?? [] )
				{
					uint id = WeaponClipSets.Id( (string)row.Element( "Name" ) );
					if ( id == 0 ) continue;
					if ( file.Stem == "definitions" )
						catalog.definitions[id] = row;
					else if ( file.Stem == "results" )
						catalog.results[id] = new( (string)row.Element( "ClipSet" ), (string)row.Element( "FirstPersonClipSet" ),
							(string)row.Element( "Anim" ), WeaponClipSets.Id( (string)row.Element( "Sound" ) ),
							WeaponClipSets.Id( (string)row.Element( "ActionBranchSet" ) ),
							WeaponClipSets.Id( (string)row.Element( "DamageAndReaction" ) ) );
					else if ( file.Stem == "damages" )
					{
						float? minimum = (float?)row.Element( "OnHitDamageAmountMin" )?.Attribute( "value" );
						float? maximum = (float?)row.Element( "OnHitDamageAmountMax" )?.Attribute( "value" );
						if ( minimum is >= 0f && maximum is { } upper && float.IsFinite( upper ) && upper >= minimum.Value )
							catalog.hitDamage[id] = new( minimum.Value, upper );
						else
							catalog.hitDamage.Remove( id );
					}
					else if ( file.Stem == "branches" )
						catalog.branchSets[id] = ReadBranches( row );
					else if ( file.Stem == "impulses" )
						catalog.impulseTests[id] = row;
					else if ( ReadTargetRange( row ) is { } range )
						catalog.targetRanges[id] = range;
					else
						catalog.targetRanges.Remove( id );
				}
			}
			catch ( Exception error ) when ( error is IOException or InvalidDataException or System.Xml.XmlException )
			{
				WorldSession.StreamingLog.Warning( $"Could not read GTA melee {file.Directory}/{file.Stem}: {error.Message}" );
			}
		}
		return catalog;
	}

	static Branch[] ReadBranches( XElement row )
	{
		var branches = new List<Branch>();
		foreach ( var entry in row.Element( "aActionBranches" )?.Elements( "Item" ) ?? [] )
		{
			string name = (string)entry.Element( "Name" );
			var participants = ((string)entry.Element( "Filter" ))?.Split( ' ', StringSplitOptions.RemoveEmptyEntries );
			if ( !string.IsNullOrWhiteSpace( name ) && participants is { Length: > 0 } )
				branches.Add( new( name, participants ) );
		}
		return branches.ToArray();
	}

	static TargetRange? ReadTargetRange( XElement row )
	{
		var relative = row.Element( "RelativeRange" );
		var flags = ((string)relative?.Element( "RelativeRangeAttrs" ))?.Split( ' ', StringSplitOptions.RemoveEmptyEntries );
		if ( flags is null || !flags.Contains( "RRA_CHECK_DISTANCE_RANGE" ) ) return null;
		var distance = relative.Element( "DistanceRange" );
		var angle = relative.Element( "PlanarAngularRange" );
		bool checkAngle = flags.Contains( "RRA_CHECK_ANGULAR_RANGE" );
		float minAngle = checkAngle ? (float?)angle?.Attribute( "x" ) ?? float.NaN : -180f;
		float maxAngle = checkAngle ? (float?)angle?.Attribute( "y" ) ?? float.NaN : 180f;
		if ( (float?)distance?.Attribute( "x" ) is not { } minDistance || (float?)distance?.Attribute( "y" ) is not { } maxDistance ||
			!float.IsFinite( minDistance ) || !float.IsFinite( maxDistance ) || minDistance < 0 || minDistance >= maxDistance ||
			!float.IsFinite( minAngle ) || !float.IsFinite( maxAngle ) || minAngle >= maxAngle ) return null;
		var ground = relative.Element( "GroundHeightRange" );
		float? minGround = flags.Contains( "RRA_CHECK_GROUND_RANGE" ) ? (float?)ground?.Attribute( "x" ) : null;
		float? maxGround = flags.Contains( "RRA_CHECK_GROUND_RANGE" ) ? (float?)ground?.Attribute( "y" ) : null;
		return new( minDistance, maxDistance, minAngle, maxAngle, minGround, maxGround );
	}
}
