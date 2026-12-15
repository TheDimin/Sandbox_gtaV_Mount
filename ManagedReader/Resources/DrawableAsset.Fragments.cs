using System;
using System.IO;
using static GtaV.ManagedReader.MetaResource;
using NumericsMatrix = System.Numerics.Matrix4x4;
using NumericsVector3 = System.Numerics.Vector3;

namespace GtaV.ManagedReader;

internal sealed partial class DrawableAsset
{
	ulong ReadFragmentSections( Kind kind, uint group, bool vehicleLods )
	{
		var fragment = new FragmentPhysics( resource );
		var main = fragment.Drawable;
		switch ( kind )
		{
			case Kind.Fragment:
				if ( main == 0 ) main = Pointer( resource.At( RscResource.SystemBase + 0xF8, 8 ), 0 );
				ReadSections( main, new DrawOptions( vehicleLods, NumericsMatrix.Identity, UseBonePose: true, VehicleBody: vehicleLods, PreserveLodSlots: vehicleLods ) );
				for ( int i = 0; i < fragment.ChildCount; i++ )
				{
					var child = fragment.ChildAt( i );
					if ( child.Drawable != 0 )
						ReadSections( child.Drawable, new DrawOptions( vehicleLods, fragment.ChildPlacement( i ), main, VehicleBody: vehicleLods, PreserveLodSlots: vehicleLods ) );
				}
				break;
			case Kind.FragmentGroup:
				ReadGroupSections( fragment, group );
				break;
			case Kind.VehicleBody:
			case Kind.VehicleWheel:
				ReadVehicleSections( fragment, kind == Kind.VehicleBody, group );
				break;
			default: throw new InvalidDataException( "Invalid fragment model kind." );
		}
		return fragment.Bound;
	}

	void ReadGroupSections( in FragmentPhysics fragment, uint group )
	{
		if ( !fragment.HasPhysicsLod || group >= (uint)fragment.GroupCount )
			throw new InvalidDataException( "Fragment physics group is missing." );

		var pose = new FragmentPose( resource, fragment.Drawable );
		Span<ushort> emitted = stackalloc ushort[fragment.ChildCount];
		int count = 0;
		for ( int i = 0; i < fragment.ChildCount; i++ )
		{
			var child = fragment.ChildAt( i );
			if ( child.Group != group ) continue;
			if ( child.Drawable != 0 )
				ReadSections( child.Drawable, new DrawOptions( false, fragment.ChildPlacement( i ), fragment.Drawable ) );
			int bone = pose.FindBone( child.BoneTag );
			if ( bone < 0 || emitted[..count].Contains( child.BoneTag ) ) continue;
			emitted[count++] = child.BoneTag;
			ReadSections( fragment.Drawable, new DrawOptions( false, NumericsMatrix.Identity, Bone: bone, UseBonePose: true ) );
		}
	}

	internal FragmentPose.BoneBinding[] ReadVehicleBones() => ReadBones( new FragmentPhysics( resource ).Drawable );

	internal FragmentPose.BoneBinding[] ReadDrawableBones() => ReadBones( drawableRoot );

	FragmentPose.BoneBinding[] ReadBones( ulong root )
	{
		var pose = new FragmentPose( resource, root, readFragmentTransforms: false );
		var bones = new FragmentPose.BoneBinding[pose.BoneCount];
		for ( int i = 0; i < bones.Length; i++ ) bones[i] = pose.ReadBinding( i );
		return bones;
	}

	internal (string Name, NumericsVector3 Position)[] ReadVehicleAttachments()
	{
		var pose = new FragmentPose( resource, new FragmentPhysics( resource ).Drawable, readFragmentTransforms: false );
		var attachments = new System.Collections.Generic.List<(string, NumericsVector3)>();
		for ( int i = 0; i < pose.BoneCount; i++ )
		{
			string name = pose.BoneName( i );
			if ( string.IsNullOrEmpty( name ) ) continue;
			var position = pose.Placement( i, NumericsMatrix.Identity ).Translation;
			if ( float.IsFinite( position.X ) && float.IsFinite( position.Y ) && float.IsFinite( position.Z ) )
				attachments.Add( (name, position) );
		}
		return attachments.ToArray();
	}

	internal const string TireDimensionsAttachment = "gta_tire_dimensions";

	internal NumericsVector3 ReadVehicleTireDimensions( uint variant )
	{
		var fragment = new FragmentPhysics( resource );
		var pose = new FragmentPose( resource, fragment.Drawable );
		return TireDimensions( fragment, pose, variant == 1 ? "wheel_lr" : "wheel_lf" );
	}

	NumericsVector3 TireDimensions( in FragmentPhysics fragment, in FragmentPose pose, string wheel )
	{
		for ( int i = 0; i < fragment.ChildCount; i++ )
		{
			if ( pose.BoneName( pose.FindBone( fragment.ChildAt( i ).BoneTag ) ) != wheel ) continue;
			var max = new CollisionBounds( resource ).ReadChildMaximum( fragment.PhysicsBound, i, fragment.ChildCount );
			if ( float.IsFinite( max.X ) && max.X > 0 && float.IsFinite( max.Z ) && max.Z > 0 )
				return new( max.Z, max.X * 2f, 0 );
		}
		return default;
	}

	void ReadVehicleSections( in FragmentPhysics fragment, bool body, uint variant, NumericsMatrix wheelTransform = default )
	{
		var pose = new FragmentPose( resource, fragment.Drawable );
		if ( !pose.HasSkeleton || !fragment.HasPhysicsLod ) throw new InvalidDataException( "Vehicle has no wheel skeleton or physics LOD." );
		if ( body ) ReadSections( fragment.Drawable, new DrawOptions( true, NumericsMatrix.Identity, UseBonePose: true, PreserveLodSlots: true, VehicleBody: true, PanelVariant: variant ) );
		for ( int i = 0; i < fragment.ChildCount; i++ )
		{
			var child = fragment.ChildAt( i );
			if ( child.Drawable == 0 ) continue;
			string name = pose.BoneName( pose.FindBone( child.BoneTag ) );
			if ( body ? name?.StartsWith( "wheel_", StringComparison.Ordinal ) == true : name != (variant == 1 ? "wheel_lr" : "wheel_lf") ) continue;
			if ( body && variant != 0 && !pose.IncludesPanelBone( pose.FindBone( child.BoneTag ), variant ) ) continue;
			var placement = body ? fragment.ChildPlacement( i ) : wheelTransform == default ? NumericsMatrix.Identity : wheelTransform;
			ReadSections( child.Drawable, new DrawOptions( true, placement, fragment.Drawable, VehicleBody: body, PreserveLodSlots: true, ParentBone: pose.FindBone( child.BoneTag ) ) );
		}
		if ( !body && variant == 1 && Sections.Count == 0 )
		{
			var front = TireDimensions( fragment, pose, "wheel_lf" );
			var rear = TireDimensions( fragment, pose, "wheel_lr" );
			var scale = front.X > 0 && rear.X > 0
				? NumericsMatrix.CreateScale( rear.Y / front.Y, rear.X / front.X, rear.X / front.X )
				: NumericsMatrix.Identity;
			ReadVehicleSections( fragment, body: false, variant: 0, wheelTransform: scale );
		}
	}
}
