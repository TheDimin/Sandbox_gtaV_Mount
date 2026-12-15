using System;
using System.Linq;
using GtaV.ManagedReader;
using Sandbox;

namespace GtaV;

internal sealed partial class VehiclePrefab
{
	sealed record CabinDoorway( string Panel, bool Left, float Start, float End, string SecondPanel = null );
	sealed record BoardingCabin( float HalfWidth, float Floor, CabinDoorway[] Doorways, bool OpenPanelsBlockPassage = false );

	BoardingCabin GetBoardingCabin( Model body, DoorRig rig )
	{
		if ( rig is null ) return null;

		BoardingCabin cabin = definition.Layout switch
		{
			"LAYOUT_BUS" => new( 44.3f, -16f,
			[
				new( "door_dside_r", false, -43f, -1f, "door_pside_r" ),
				new( "door_dside_f", false, 203f, 245f, "door_pside_f" )
			] ),
			"LAYOUT_TOURBUS" => new( 47f, -16f,
			[
				new( "door_dside_r", true, -33f, 5f ),
				new( "door_dside_f", true, 17f, 75f ),
				new( "door_pside_r", false, -33f, 5f ),
				new( "door_pside_f", false, 17f, 75f )
			], OpenPanelsBlockPassage: true ),
			"LAYOUT_PRISON_BUS" => new( 42.3f, -13f,
			[
				new( "door_dside_f", false, 24f, 64f, "door_pside_f" )
			] ),
			_ => null
		};

		if ( cabin is null || !cabin.Doorways.All( d => HasPanel( d.Panel ) && (d.SecondPanel is null || HasPanel( d.SecondPanel )) ) )
			return null;

		return cabin;

		bool HasPanel( string bone ) => body.Bones.GetBone( bone ) is not null
			&& rig.Doors.Any( part => VehicleDoors.Names[part.Definition.Index] == bone );
	}

	static Vector3 DoorwayCenter( CabinDoorway doorway, float halfWidth )
		=> new( doorway.Left ? -halfWidth : halfWidth, (doorway.Start + doorway.End) * 0.5f, 0f );

	static void AddCabinCollision( GameObject body, BBox bounds, BoardingCabin cabin )
	{
		const float thickness = 4f;
		float left = -cabin.HalfWidth;
		float right = cabin.HalfWidth;
		float back = bounds.Mins.y + 2f;
		float nose = bounds.Maxs.y - 4f;
		float floor = cabin.Floor;
		float roof = bounds.Maxs.z - 5f;
		float bottom = MathF.Min( floor - thickness, bounds.Mins.z + 12f );

		AddBox( "Floor", new( left, back, bottom ), new( right, nose, floor ) );
		AddBox( "Roof", new( left, back, roof ), new( right, nose, roof + thickness ) );
		AddBox( "Front wall", new( left, nose - thickness, floor ), new( right, nose, roof ) );
		AddBox( "Rear wall", new( left, back, floor ), new( right, back + thickness, roof ) );
		AddSide( false, right - thickness, right, right, right + 12f );
		AddSide( true, left, left + thickness, left - 12f, left );

		void AddSide( bool isLeft, float minX, float maxX, float stepMin, float stepMax )
		{
			float start = back;
			foreach ( var doorway in cabin.Doorways.Where( d => d.Left == isLeft ).OrderBy( d => d.Start ) )
			{
				AddWall( start, doorway.Start );
				AddBox( "Entry step", new( stepMin, doorway.Start, floor - 15f ), new( stepMax, doorway.End, floor - 8f ) );
				start = doorway.End;
			}
			AddWall( start, nose );

			void AddWall( float from, float to ) => AddBox( "Side wall", new( minX, from, floor ), new( maxX, to, roof ) );
		}

		void AddBox( string name, Vector3 min, Vector3 max )
		{
			var part = new GameObject( body, true, name );
			part.LocalPosition = (min + max) * 0.5f;
			part.AddComponent<BoxCollider>().Scale = max - min;
		}
	}
}
