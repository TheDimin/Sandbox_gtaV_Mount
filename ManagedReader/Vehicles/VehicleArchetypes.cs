using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;

namespace GtaV.ManagedReader;

internal sealed class VehicleArchetypes
{
	internal sealed record Definition( string Model, string Type, string Layout, string Flags, uint AudioHash,
		string HandlingId, string SourcePack, XElement Data )
	{
		internal Seat[] Seats { get; set; } = [];
		internal bool IsCar => Type == "VEHICLE_TYPE_CAR";
		internal bool IsTwoWheeler => Type is "VEHICLE_TYPE_BIKE" or "VEHICLE_TYPE_BICYCLE";
		internal BikeEffects Effects { get; set; }
		internal BikeCamera Camera { get; set; }
		internal bool UsesFactoryPaint => Flags?.Split( (char[])null, StringSplitOptions.RemoveEmptyEntries )
			.Contains( "FLAG_NO_RESPRAY", StringComparer.Ordinal ) == true;
		internal string VehicleClass => Data.Element( "vehicleClass" )?.Value.Trim();
		internal bool HasFlag( string flag ) =>
			Flags?.Split( (char[])null, StringSplitOptions.RemoveEmptyEntries ).Contains( flag, StringComparer.Ordinal ) == true;

		internal float DefaultBodyHealth =>
			float.TryParse( (string)Data.Element( "defaultBodyHealth" )?.Attribute( "value" ), NumberStyles.Float,
				CultureInfo.InvariantCulture, out var health ) && float.IsFinite( health ) && health > 0f ? health : 1000f;
	}

	internal sealed record Door( string Bone, string Side, string ViaSeat = null );
	internal sealed record BikeEffects( bool Exhaust, bool Backfire, float ExhaustCutoff, float ExhaustRange, float ExhaustScale,
		bool RearSkidOnly, float SlipMultiplier );
	internal sealed record BikeCamera( float VerticalFov, float DistanceOffset, float PitchOffset );
	internal sealed record Seat( string Bone, Door[] Doors, bool Driver )
	{
		internal float SteeringSmoothing { get; init; } = 0.1f;
		internal bool RestrictedLean { get; init; }
		internal string RidingDictionary { get; init; }
	}

	internal IEnumerable<Definition> Definitions => definitions.Values;
	readonly Dictionary<uint, Definition> definitions = new();

	internal static VehicleArchetypes Read( ArchiveIndex index, ArchiveContent content )
	{
		var result = new VehicleArchetypes();
		var files = index.Files.ToArray().Where( file => file.Stem == "vehicles" && file.Extension == ".meta" && index.Ranks[file.Rank].Active );
		foreach ( var file in files.OrderBy( file => index.Ranks[file.Rank] ).ThenBy( file => file.ScanOrder ) )
		{
			var document = ArchiveXml.Read( content.Extract( file ) );
			foreach ( var item in document.Root?.Element( "InitDatas" )?.Elements( "Item" ) ?? [] )
			{
				string model = item.Element( "modelName" )?.Value.Trim();
				if ( string.IsNullOrEmpty( model ) ) continue;
				uint hash = ArchiveIndex.HashName( model );
				string audio = item.Element( "audioNameHash" )?.Value.Trim();
				result.definitions[hash] = new( model, item.Element( "type" )?.Value.Trim(),
					item.Element( "layout" )?.Value.Trim(), item.Element( "flags" )?.Value.Trim(),
					string.IsNullOrEmpty( audio ) ? hash : ArchiveIndex.HashName( audio ), item.Element( "handlingId" )?.Value.Trim(),
					index.Ranks[file.Rank].Pack, item );
			}
		}
		var layouts = new Dictionary<string, XElement>( StringComparer.OrdinalIgnoreCase );
		var seats = new Dictionary<string, XElement>( StringComparer.OrdinalIgnoreCase );
		var entries = new Dictionary<string, XElement>( StringComparer.OrdinalIgnoreCase );
		var seatAnimations = new Dictionary<string, XElement>( StringComparer.OrdinalIgnoreCase );
		var clipMaps = new Dictionary<string, XElement>( StringComparer.OrdinalIgnoreCase );
		foreach ( var file in index.Files.ToArray().Where( file => file.Extension == ".meta"
			&& file.Stem.StartsWith( "vehiclelayouts", StringComparison.Ordinal ) && index.Ranks[file.Rank].Active )
			.OrderBy( file => index.Ranks[file.Rank] ).ThenBy( file => file.ScanOrder ) )
		{
			var root = ArchiveXml.Read( content.Extract( file ) ).Root;
			ReadNamed( root, "VehicleLayoutInfos", layouts );
			ReadNamed( root, "VehicleSeatInfos", seats );
			ReadNamed( root, "VehicleEntryPointInfos", entries );
			ReadNamed( root, "VehicleSeatAnimInfos", seatAnimations );
			ReadNamed( root, "ClipSetMaps", clipMaps );
		}
		var effects = ReadBikeEffects( index, content );
		var cameras = ReadBikeCameras( index, content );
		foreach ( var vehicle in result.Definitions )
		{
			if ( vehicle.IsTwoWheeler )
			{
				string fx = vehicle.Data.Element( "vfxInfoName" )?.Value.Trim() ?? "";
				vehicle.Effects = effects.GetValueOrDefault( ArchiveIndex.HashName( fx ), effects.GetValueOrDefault( PsoResource.Hash( fx ) ) );
				string cam = vehicle.Data.Element( "cameraName" )?.Value.Trim() ?? "";
				vehicle.Camera = cameras.GetValueOrDefault( ArchiveIndex.HashName( cam ), cameras.GetValueOrDefault( PsoResource.Hash( cam ) ) );
			}
			if ( vehicle.Layout is null || !layouts.TryGetValue( vehicle.Layout, out var layout ) ) continue;
			var doors = layout.Element( "EntryPoints" )?.Elements( "Item" )
				.Select( item => entries.GetValueOrDefault( (string)item.Element( "EntryPointInfo" )?.Attribute( "ref" ) ?? "" ) )
				.Where( item => item is not null ).ToArray() ?? [];
			var resolved = new List<Seat>();
			int seatIndex = -1;
			foreach ( var slot in layout.Element( "Seats" )?.Elements( "Item" ) ?? [] )
			{
				seatIndex++;
				var id = (string)slot.Element( "SeatInfo" )?.Attribute( "ref" );
				if ( id is null || !seats.TryGetValue( id, out var seat ) ) continue;
				var accessibleDoors = new List<Door>();
				foreach ( var entry in doors )
				{
					var targets = entry.Element( "AccessableSeats" )?.Elements( "Item" )
						.Select( item => (string)item.Attribute( "ref" ) ).ToArray() ?? [];
					string doorBone = (string)entry.Element( "DoorBoneName" );
					string side = (string)entry.Element( "VehicleSide" );
					if ( targets.Contains( id, StringComparer.OrdinalIgnoreCase ) )
						accessibleDoors.Add( new( doorBone, side ) );
					else if ( targets.Length == 1 && targets[0] is { } target && seats.TryGetValue( target, out var direct )
						&& ((string)direct.Element( "ShuffleLink" ) == id || (string)direct.Element( "ShuffleLink2" ) == id)
						&& (string)direct.Element( "SeatBoneName" ) is { Length: > 0 } via )
						accessibleDoors.Add( new( doorBone, side, via ) );
				}
				if ( (string)seat.Element( "SeatBoneName" ) is { Length: > 0 } bone )
				{
					var animation = seatAnimations.GetValueOrDefault( (string)slot.Element( "SeatAnimInfo" )?.Attribute( "ref" ) ?? "" );
					var clipMap = clipMaps.GetValueOrDefault( (string)animation?.Element( "InsideClipSetMap" )?.Attribute( "ref" ) ?? "" );
					var clipSet = (string)clipMap?.Element( "Maps" )?.Elements( "Item" ).FirstOrDefault()?.Element( "ClipSetId" )
						?? (string)animation?.Element( "LowriderLeanClipSet" );
					string flags = animation?.Element( "SeatAnimFlags" )?.Value ?? "";
					var smoothing = (string)animation?.Element( "SteeringSmoothing" )?.Attribute( "value" );
					resolved.Add( new( bone, accessibleDoors.OrderBy( door => door.ViaSeat is not null ).ToArray(), seatIndex == 0 )
					{
						SteeringSmoothing = float.TryParse( smoothing, NumberStyles.Float, CultureInfo.InvariantCulture, out float value )
							&& float.IsFinite( value ) ? Math.Clamp( value, 0.01f, 1f ) : 0.1f,
						RestrictedLean = flags.Contains( "UseRestrictedTorsoLeanIK", StringComparison.OrdinalIgnoreCase ),
						RidingDictionary = clipSet?.StartsWith( "clipset@veh@", StringComparison.OrdinalIgnoreCase ) == true
							? clipSet[8..] : null
					} );
				}
			}
			vehicle.Seats = resolved.ToArray();
		}
		return result;
	}

	static Dictionary<uint, BikeEffects> ReadBikeEffects( ArchiveIndex index, ArchiveContent content )
	{
		var result = new Dictionary<uint, BikeEffects>();
		foreach ( var file in index.Files.ToArray().Where( file => index.Ranks[file.Rank].Active && file.Stem == "vfxvehicleinfo"
			&& file.Extension is ".meta" or ".xml" or ".ymt" ).OrderBy( file => index.Ranks[file.Rank] ).ThenBy( file => file.ScanOrder ) )
		{
			var bytes = content.Extract( file );
			try
			{
				if ( PsoResource.HasHeader( bytes ) )
				{
					var pso = new PsoResource( bytes );
					foreach ( var (key, row) in pso.NamedPointerMap( pso.Root, PsoResource.Hash( "vfxVehicleInfos" ) ) )
					{
						if ( key == 0 ) continue;
						result[key] = new(
							pso.GetInteger( row, PsoResource.Hash( "exhaustPtFxEnabled" ) ) == 1,
							pso.GetInteger( row, PsoResource.Hash( "backfirePtFxEnabled" ) ) == 1,
							pso.GetFloat( row, PsoResource.Hash( "exhaustPtFxCutOffSpeed" ) ) ?? 20f,
							pso.GetFloat( row, PsoResource.Hash( "exhaustPtFxRange" ) ) ?? 20f,
							pso.GetFloat( row, PsoResource.Hash( "exhaustPtFxScale" ) ) ?? 1f,
							pso.GetInteger( row, PsoResource.Hash( "wheelSkidmarkRearOnly" ) ) == 1,
							pso.GetFloat( row, PsoResource.Hash( "wheelSkidmarkSlipMult" ) ) ?? 1f );
					}
					continue;
				}
				foreach ( var row in ArchiveXml.Read( bytes ).Descendants( "Item" ) )
				{
					var value = row.Element( "Value" ) ?? row;
					string name = (string)row.Attribute( "key" ) ?? (string)row.Element( "Key" ) ?? (string)row.Element( "Name" );
					if ( string.IsNullOrEmpty( name ) || value.Element( "exhaustPtFxEnabled" ) is null ) continue;
					result[ArchiveIndex.HashName( name )] = new( On( "exhaustPtFxEnabled" ), On( "backfirePtFxEnabled" ), Number( "exhaustPtFxCutOffSpeed", 20f ),
						Number( "exhaustPtFxRange", 20f ), Number( "exhaustPtFxScale", 1f ), On( "wheelSkidmarkRearOnly" ),
						Number( "wheelSkidmarkSlipMult", 1f ) );
					string Field( string field ) => (string)value.Element( field )?.Attribute( "value" ) ?? (string)value.Element( field );
					bool On( string field ) => bool.TryParse( Field( field ), out var enabled ) && enabled;
					float Number( string field, float fallback ) => float.TryParse( Field( field ), NumberStyles.Float,
						CultureInfo.InvariantCulture, out var number ) && float.IsFinite( number ) && number >= 0f ? number : fallback;
				}
			}
			catch ( Exception exception ) when ( exception is System.Xml.XmlException or System.IO.InvalidDataException or ArgumentOutOfRangeException or OverflowException )
			{
				WorldSession.StreamingLog.Warning( exception, "Could not read GTA vehicle effects metadata." );
			}
		}
		return result;
	}

	static Dictionary<uint, BikeCamera> ReadBikeCameras( ArchiveIndex index, ArchiveContent content )
	{
		var result = new Dictionary<uint, BikeCamera>();
		foreach ( var file in index.Files.ToArray().Where( file => index.Ranks[file.Rank].Active && file.Stem == "cameras" && file.Extension == ".ymt" )
			.OrderBy( file => index.Ranks[file.Rank] ).ThenBy( file => file.ScanOrder ) )
		{
			try
			{
				var bytes = content.Extract( file );
				if ( !PsoResource.HasHeader( bytes ) ) continue;
				var pso = new PsoResource( bytes );
				var rows = pso.Array( pso.Root, 0xF44C8C7F );
				for ( int i = 0; i < rows.Count; i++ )
				{
					var row = pso.ObjectAt( rows, i );
					uint name = pso.GetHash( row, PsoResource.Hash( "Name" ) );
					if ( name == 0 || pso.GetFloat( row, PsoResource.Hash( "BaseFov" ) ) is not float fov || fov is not (> 10f and < 120f) ) continue;
					result[name] = new( fov, pso.GetFloat( row, PsoResource.Hash( "BaseOrbitDistanceOffset" ) ) ?? 0f,
						pso.GetFloat( row, PsoResource.Hash( "BaseOrbitPitchOffset" ) ) ?? 0f );
				}
			}
			catch ( Exception exception ) when ( exception is System.IO.InvalidDataException or ArgumentOutOfRangeException or OverflowException )
			{
				WorldSession.StreamingLog.Warning( exception, "Could not read GTA camera metadata." );
			}
		}
		return result;
	}

	static void ReadNamed( XElement root, string section, Dictionary<string, XElement> target )
	{
		foreach ( var item in root?.Element( section )?.Elements( "Item" ) ?? [] )
			if ( (string)item.Element( "Name" ) is { Length: > 0 } name ) target[name] = item;
	}

	internal Definition FindFragment( string fragment ) => fragment.StartsWith( "fragments/", StringComparison.Ordinal )
		? definitions.GetValueOrDefault( ArchiveIndex.HashName( fragment["fragments/".Length..] ) ) : null;

	internal string HandlingId( string model ) => definitions.GetValueOrDefault( ArchiveIndex.HashName( model ) )?.HandlingId;

	internal uint AudioHash( uint model ) => definitions.TryGetValue( model, out var definition ) ? definition.AudioHash : model;
}
