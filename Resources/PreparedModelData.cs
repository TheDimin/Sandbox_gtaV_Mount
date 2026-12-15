using System;
using System.IO;
#if GTAV_BOREALIS_GEOMETRY
using GtaV.ManagedReader;
#endif

namespace GtaV;

internal readonly struct PreparedModelData : IDisposable
{
	internal BinaryReader Packet { get; }

	internal (string Name, System.Numerics.Vector3 Position)[] Attachments { get; }

	internal ManagedReader.FragmentPose.BoneBinding[] Bones { get; }
	internal ManagedReader.FragmentPose.BoneBinding[] StaticWeaponBones { get; init; }
	internal ManagedReader.VehicleDoors.Door[] Doors { get; }
	internal int InteriorTriangles { get; }
	internal ManagedReader.DrawableAsset.Fixture[] Lights { get; init; }
	internal bool IsVehicleCustomization { get; init; }
	internal WeaponAnimation[] WeaponAnimations { get; init; }

	internal readonly record struct WeaponAnimation( string Name, ManagedReader.AnimationDictionary.Segment Segment,
		ManagedReader.AnimationFrames.Animation Frames );

	internal PreparedModelData( BinaryReader packet, (string Name, System.Numerics.Vector3 Position)[] attachments = null, ManagedReader.FragmentPose.BoneBinding[] bones = null,
		ManagedReader.VehicleDoors.Door[] doors = null, int interiorTriangles = 0 )
	{
		Packet = packet;
		Attachments = attachments;
		Bones = bones;
		Doors = doors;
		InteriorTriangles = interiorTriangles;
	}
#if GTAV_BOREALIS_GEOMETRY
	internal MountedDrawable Drawable { get; }
	internal PreparedModelData( MountedDrawable drawable ) => Drawable = drawable;
#endif

	public void Dispose()
	{
		Packet?.Dispose();
#if GTAV_BOREALIS_GEOMETRY
		Drawable?.Dispose();
#endif
	}
}
