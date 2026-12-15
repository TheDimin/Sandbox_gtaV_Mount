using System;
using System.IO;
using static GtaV.ManagedReader.MetaResource;

namespace GtaV.ManagedReader;

internal sealed class CollisionReader( ArchiveIndex index, ArchiveContent content )
{
	const uint FixedFlag = 1u << 5;
	const uint ObjectFlag = 1u << 17;
	readonly Lazy<CollisionTuning> tuning = new( () => new CollisionTuning( index, content ) );
	readonly Lazy<VehiclePaint.Preset[]> paints = new( () => VehiclePaint.Read( index, content ) );
	internal System.Collections.Generic.IReadOnlyList<string> MaterialNames => tuning.Value.MaterialNames;

	internal BinaryReader Read( in ArchiveIndex.FileEntry file )
	{
		using var resource = new RscResource( content, file );
		if ( resource.Version != 43 )
			throw new InvalidDataException( $"YBN resource version {resource.Version}. Expected version 43." );
		using var packet = new MountPacket();
		new CollisionBounds( resource ).Write( packet.Writer, RscResource.SystemBase );
		return packet.Finish();
	}

	internal void ReadTriangles( in ArchiveIndex.FileEntry file, Action<System.Numerics.Vector3, System.Numerics.Vector3, System.Numerics.Vector3> triangle, Action endLeaf )
		=> ReadTriangles( file, (a, b, c, _) => triangle( a, b, c ), endLeaf, includeMaterial: false );

	internal void ReadTriangles( in ArchiveIndex.FileEntry file,
		Action<System.Numerics.Vector3, System.Numerics.Vector3, System.Numerics.Vector3, byte> triangle, Action endLeaf, bool includeMaterial )
	{
		using var resource = new RscResource( content, file );
		if ( resource.Version != 43 )
			throw new InvalidDataException( $"YBN resource version {resource.Version}. Expected version 43." );
		new CollisionBounds( resource ).ReadTriangles( RscResource.SystemBase, triangle, endLeaf, includeMaterial );
	}

	internal BinaryReader ReadObject( in ArchiveIndex.FileEntry file, uint member, bool includeMaterial = false )
	{
		if ( file.Extension == ".yft" ) return ReadFragment( file, includeGroups: false );
		bool dictionary = file.Extension == ".ydd";
		if ( !dictionary && file.Extension != ".ydr" )
			throw new InvalidDataException( "Unsupported drawable collision resource." );
		using var resource = new RscResource( content, file );
		ulong bound = ReadDrawableBound( resource, dictionary, member );
		var archetype = index.FindArchetype( dictionary ? member : file.Hash )?.Data;
		using var packet = new MountPacket();
		WriteDrawable( packet.Writer, resource, bound, archetype, includeMaterial );
		return packet.Finish();
	}

	internal static ulong ReadDrawableBound( RscResource resource, bool dictionary, uint member, bool requireMember = false )
	{
		ulong root = dictionary ? DrawableAsset.FindMember( resource, member ) ?? 0 : RscResource.SystemBase;
		if ( root == 0 && requireMember ) throw new InvalidDataException( "Drawable dictionary member is missing." );
		return root == 0 ? 0 : Pointer( resource.At( root + 0xC8, 8 ), 0 );
	}

	internal BinaryReader ReadFragment( in ArchiveIndex.FileEntry file, bool includeGroups )
	{
		using var resource = new RscResource( content, file );
		var fragment = new FragmentPhysics( resource );
		using var packet = new MountPacket();
		WriteFragment( packet.Writer, resource, fragment, file.Hash, includeGroups );
		return packet.Finish();
	}

	void WriteFragment( BinaryWriter writer, RscResource resource, in FragmentPhysics fragment, uint name, bool includeGroups )
	{
		uint flags = index.FindArchetype( name )?.Data.Flags ?? 0;
		bool isObject = (flags & ObjectFlag) != 0;
		var bounds = new CollisionBounds( resource );

		bounds.Write( writer, fragment.Bound, isObject && (flags & FixedFlag) == 0 );
		if ( includeGroups )
		{
			Span<byte> groups = stackalloc byte[fragment.GroupCount];
			int count = fragment.GetDetachableGroups( groups );
			writer.Write( count );
			foreach ( byte group in groups[..count] )
			{
				writer.Write( (uint)group );
				MountPacket.WriteText( writer, fragment.GroupName( group ) );
			}
		}
		writer.Write( fragment.Mass );
		writer.Write( isObject );
		if ( includeGroups )
			MountPacket.WriteText( writer, fragment.Bound != 0 ? bounds.DestructionMaterial( fragment.Bound, tuning.Value ) : string.Empty );
	}

	internal BinaryReader ReadFragmentGroup( in ArchiveIndex.FileEntry file, uint group )
	{
		using var resource = new RscResource( content, file );
		var fragment = new FragmentPhysics( resource );
		using var packet = new MountPacket();
		WriteGroup( packet.Writer, resource, fragment, group );
		return packet.Finish();
	}

	static void WriteGroup( BinaryWriter writer, RscResource resource, in FragmentPhysics fragment, uint group )
	{
		if ( !fragment.HasPhysicsLod ) throw new InvalidDataException( "Fragment has no physics LOD." );

		Span<bool> selected = stackalloc bool[fragment.ChildCount];
		for ( int i = 0; i < selected.Length; i++ ) selected[i] = fragment.ChildAt( i ).Group == group;
		new CollisionBounds( resource ).WriteSelectedHulls( writer, fragment.PhysicsBound, selected );
		writer.Write( fragment.GroupMass( checked((int)group) ) );
	}

	internal void WriteDrawable( BinaryWriter writer, RscResource resource, ulong bound, YtypCatalog.Archetype? archetype, bool material = false )
	{
		uint flags = archetype?.Flags ?? 0;
		bool isObject = (flags & ObjectFlag) != 0;
		bool movable = isObject && (flags & FixedFlag) == 0;
		var bounds = new CollisionBounds( resource );
		var foliage = new System.Collections.Generic.List<CollisionBounds.FoliageBound>();
		bounds.Write( writer, bound, movable, foliage );
		writer.Write( foliage.Count );
		foreach ( var volume in foliage )
		{
			writer.Write( volume.Start.X ); writer.Write( volume.Start.Y ); writer.Write( volume.Start.Z );
			writer.Write( volume.End.X ); writer.Write( volume.End.Y ); writer.Write( volume.End.Z );
			writer.Write( volume.Radius ); writer.Write( volume.Conceals );
		}
		writer.Write( movable && bound != 0 && archetype is { } item ? bounds.Mass( bound, item, tuning.Value ) : -1f );
		writer.Write( isObject );
		if ( material && isObject )
			MountPacket.WriteText( writer, bound != 0 ? bounds.DestructionMaterial( bound, tuning.Value ) : string.Empty );
	}

	internal BinaryReader ReadVehicle( in ArchiveIndex.FileEntry file, bool body )
	{
		using var packet = new MountPacket();
		var writer = packet.Writer;
		if ( body )
		{
			using var resource = new RscResource( content, file );
			WriteVehicleBody( writer, resource, new FragmentPhysics( resource ) );
		}
		else writer.Write( 0 );
		return packet.Finish();
	}

	internal BinaryReader ReadVehicleRoadCollision( in ArchiveIndex.FileEntry file )
	{
		using var packet = new MountPacket();
		using var resource = new RscResource( content, file );
		WriteVehicleHulls( packet.Writer, resource, new FragmentPhysics( resource ), road: true );
		return packet.Finish();
	}

	internal static bool HasVehicleRoadHull( RscResource resource, in FragmentPhysics fragment )
	{
		if ( !fragment.HasPhysicsLod ) return false;
		using var packet = new MountPacket();
		WriteVehicleHulls( packet.Writer, resource, fragment, road: true );
		using var data = packet.Finish();
		return data.ReadInt32() < 0;
	}

	internal BinaryReader ReadVehicleDoorCollision( in ArchiveIndex.FileEntry file, uint member, VehicleArchetypes.Definition vehicle )
	{
		using var packet = new MountPacket();
		using var resource = new RscResource( content, file );
		var fragment = new FragmentPhysics( resource );
		var doors = VehicleDoors.Read( resource, fragment );
		var pose = new FragmentPose( resource, fragment.Drawable );
		uint hiddenExtras = VehicleExtras.SelectHidden( vehicle, pose );
		Span<bool> selected = stackalloc bool[fragment.ChildCount];
		for ( int i = 0; i < selected.Length; i++ )
		{
			ushort tag = fragment.ChildAt( i ).BoneTag;
			int door = Array.FindIndex( doors, item => item.Tag == tag );
			if ( member != 0 )
			{
				selected[i] = door >= 0 && doors[door].Index + 1 == member;
				continue;
			}
			int bone = pose.FindBone( tag );
			var name = pose.BoneName( bone );
			selected[i] = door < 0 && name is not null and not ("chassis_lowlod" or "chassis_dummy")
				&& !name.StartsWith( "wheel_", StringComparison.Ordinal ) && !pose.IsHiddenExtra( bone, hiddenExtras );
		}
		new CollisionBounds( resource ).WriteSelectedHulls( packet.Writer, fragment.PhysicsBound, selected, requireMatchingCounts: true );
		return packet.Finish();
	}

	void WriteVehicleBody( BinaryWriter writer, RscResource resource, in FragmentPhysics fragment, uint variant = 0, uint hiddenExtras = 0 )
	{
		WriteVehicleHulls( writer, resource, fragment, road: false, variant: variant, hiddenExtras: hiddenExtras );
		VehiclePaint.Write( writer, paints.Value );
	}

	static void WriteVehicleHulls( BinaryWriter writer, RscResource resource, in FragmentPhysics fragment, bool road, uint variant = 0, uint hiddenExtras = 0 )
	{
		var pose = new FragmentPose( resource, fragment.Drawable );
		if ( !pose.HasSkeleton || !fragment.HasPhysicsLod ) throw new InvalidDataException( "Vehicle has no wheel skeleton or physics LOD." );
		Span<bool> selected = stackalloc bool[fragment.ChildCount];
		for ( int i = 0; i < selected.Length; i++ )
		{
			int bone = pose.FindBone( fragment.ChildAt( i ).BoneTag );
			var name = pose.BoneName( bone );
			selected[i] = road ? name == "chassis_lowlod"
				: name is not null && name is not ("chassis_lowlod" or "chassis_dummy") && !name.StartsWith( "wheel_", StringComparison.Ordinal );
			if ( variant != 0 ) selected[i] &= pose.IncludesPanelBone( bone, variant );
			if ( hiddenExtras != 0 ) selected[i] &= !pose.IsHiddenExtra( bone, hiddenExtras );
		}
		new CollisionBounds( resource ).WriteSelectedHulls( writer, fragment.PhysicsBound, selected, requireMatchingCounts: true );
	}

	internal BinaryReader ModelMetadata( DrawableAsset drawable, in ArchiveIndex.FileEntry file, Entry entry, VehicleArchetypes.Definition vehicle = null )
	{
		using var packet = new MountPacket();
		var writer = packet.Writer;
		var resource = drawable.Resource;
		switch ( entry.Kind )
		{
			case Kind.Model:
			case Kind.DictionaryModel:
				var archetype = index.FindArchetype( entry.Kind == Kind.DictionaryModel ? entry.Member : file.Hash )?.Data;
				WriteDrawable( writer, resource, drawable.BoundsPointer, archetype, material: true );
				break;
			case Kind.Fragment:
				WriteFragment( writer, resource, new FragmentPhysics( resource ), file.Hash, includeGroups: true );
				break;
			case Kind.FragmentGroup:
				WriteGroup( writer, resource, new FragmentPhysics( resource ), entry.Member );
				break;
			case Kind.VehicleBody:
				if ( entry.Member == 0 && vehicle is { IsCar: true } )
				{
					var fragment = new FragmentPhysics( resource );
					if ( HasVehicleRoadHull( resource, fragment ) )
						WriteVehicleHulls( writer, resource, fragment, road: true );
					else
					{
						using var hull = ReadVehicleDoorCollision( file, 0, vehicle );
						hull.BaseStream.CopyTo( writer.BaseStream );
					}
					VehiclePaint.Write( writer, paints.Value );
				}
				else
					WriteVehicleBody( writer, resource, new FragmentPhysics( resource ), entry.Member, drawable.HiddenVehicleExtras );
				break;
			case Kind.VehicleWheel:
			case Kind.ParticleModel:
				writer.Write( 0 );
				break;
			default:
				throw new InvalidDataException( "Invalid mounted model kind." );
		}
		return packet.Finish();
	}
}
