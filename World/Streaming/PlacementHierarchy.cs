using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Sandbox;

namespace GtaV;

internal sealed class PlacementHierarchy( WorldRegions regions, GtaMount mount, StreamedDestructibles damage, NavigationStreamSystem navigation )
{
	sealed class Placement( LodEntityId id, GameObject obj, bool hasLadder )
	{
		internal readonly LodEntityId Id = id;
		internal readonly GameObject Object = obj;
		internal readonly bool HasLadder = hasLadder;
		internal System.Action OnMovement;
		internal bool Render, Physics, InstanceEligible;
		internal int LadderCount;
		internal float LodDistance;
		internal uint ActiveHours;
		internal Prop Prop;
		internal BaseChair[] Seats = [];
		internal ModelCollider Collider;
		internal NavMeshArea NavigationBlocker;
		internal GameObject Foliage;
	}

	[ConVar( "gtav_static_instances", Help = "Batch eligible static models in new GTA world sessions." )]
	internal static bool UseStaticInstances { get; set; }

	readonly StaticPlacementInstances instances = UseStaticInstances ? new() : null;

	readonly Dictionary<LodEntityId, Placement> entries = new();
	readonly Dictionary<GameObject, Placement> objects = new();
	readonly Dictionary<LodEntityId, GameObject> visible = new();
	readonly HashSet<Placement> moved = new();
	readonly HashSet<Placement> pendingPromotion = new();
	internal int LadderModelVersion { get; private set; }

	const string CasinoWindowLightingLod = "hei_ch3_12_casinonew_emissive_slod_children/hash_F763614B";

	Placement GetOrCreatePlacement( LodEntityId id, WorldEntity entity )
	{
		if ( entries.TryGetValue( id, out var placement ) ) return placement;
		var obj = new GameObject( regions.GetGroup( entity.Transform.Position, "Placements" ), false, entity.ModelPath )
		{
			Flags = GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked,
			IsStatic = !entity.IsAutomaticGate && (entity.IsStatic || entity.Hash == ArchetypePhysics.ParkingHut2),
			WorldTransform = entity.Transform
		};
		if ( entity.IsAutomaticGate ) GtaSlidingGate.Attach( obj, mount.GetArchetypeBounds( entity.Hash ), entity.GateMotion );
		placement = new( id, obj, entity.Extensions.Any( extension => extension is LadderExtension ) ) { LodDistance = entity.Distance, ActiveHours = entity.ActiveHours };
		entries.Add( id, placement );
		objects.Add( obj, placement );
		return placement;
	}

	internal GameObject AddModel( LodEntityId id, WorldEntity entity, Model model, bool physics )
	{
		using var scope = new StreamMeasurements.Stage( physics ? "physics_object" : "render_object" );
		if ( damage.IsBroken( id ) ) return null;
		var p = GetOrCreatePlacement( id, entity );
		var obj = p.Object;
		bool casinoDoor = entity.ModelPath is "vw_prop_vw_casino_door_02a" or "vw_prop_vw_casino_door_r_02a";
		if ( casinoDoor )
		{
			obj.IsStatic = false;
			obj.Components.GetOrCreate<Sandbox.Mapping.Door>().AutoClose = true;
		}
		else if ( entity.UsesProp && p.Prop is null )
		{
			p.Prop = obj.Components.Create<Prop>( false );
			p.Prop.IsStatic = entity.IsAutomaticGate || obj.IsStatic;
			p.Prop.StartAsleep = true;
			MountPropPhysics.SetEnabled( p.Prop, physics );
			p.Prop.Model = model;
			if ( entity.IsObject && (!entity.IsAutomaticGate || p.Prop.Health <= 0) ) p.Prop.Health = ArchetypePhysics.ObjectHealth;
			damage.AttachProp( id, p.Prop );
			p.Prop.OnGibsCreated += GroupGibs;
			p.Seats = ChairArchetypes.Attach( obj, entity.ModelPath );
			SetSeatTriggers( p, physics );
			if ( p.Seats.Length > 0 ) p.Prop.OnPropBreak += () => ChairArchetypes.Eject( p.Seats );
			if ( entity.HasEmbeddedCollision && !obj.IsStatic && !entity.IsAutomaticGate )
			{
				var origin = obj.WorldTransform;
				p.OnMovement = () =>
				{
					if ( obj.WorldPosition.DistanceSquared( origin.Position ) > 1 || obj.WorldRotation.Distance( origin.Rotation ) > 1 )
						pendingPromotion.Add( p );
				};
				obj.Transform.OnTransformChanged += p.OnMovement;
				p.Prop.OnPropTakeDamage += hit => { if ( hit.Damage > 0 && !moved.Contains( p ) ) pendingPromotion.Add( p ); };
			}
			p.Prop.Enabled = true;
		}
		if ( obj.IsStatic ) obj.Tags.Add( "noweld" );
		obj.Enabled = true;

		if ( pendingPromotion.Contains( p ) || moved.Contains( p ) ) return p.Object;
		if ( physics )
		{
			p.Physics = true;
			SetSeatTriggers( p, true );
			if ( p.Prop.IsValid() ) MountPropPhysics.SetEnabled( p.Prop, true );
			else if ( model.Physics?.Parts.Count > 0 )
			{
				p.Collider = p.Object.Components.GetOrCreate<ModelCollider>();
				p.Collider.Static = !casinoDoor && !entity.IsAutomaticGate;
				p.Collider.Model = model;
				p.Collider.Enabled = true;
			}
			p.Foliage ??= GtaFoliage.Attach( p.Object, model );
			string name = Path.GetFileName( entity.ModelPath );
			if ( model.Physics?.Parts.Count > 0 &&
				(name.StartsWith( "prop_bin_", StringComparison.Ordinal ) || name.StartsWith( "prop_dumpster_", StringComparison.Ordinal )) &&
				!p.NavigationBlocker.IsValid() )
			{
				p.NavigationBlocker = navigation.TrackBlocker( obj, model.Bounds, p.Prop, p.Collider );
			}
			if ( !p.Render ) Display( p.Object, false );
		}
		else
		{
			if ( !p.Render && p.HasLadder ) ++LadderModelVersion;
			p.Render = true;
			if ( !p.Prop.IsValid() && entity.ModelPath != CasinoWindowLightingLod )
			{
				p.Object.Components.GetOrCreate<ModelRenderer>().Model = model;
				p.InstanceEligible = instances is not null && entity.IsStatic && !casinoDoor &&
					!entity.IsInterior && !entity.IsAutomaticGate &&
					entity.Extensions.Count == 0 && GtaFlagTags.UsesDefaultRenderPhases( entity.Flags, entity.ArchetypeMask ) &&
					model.HasRenderMeshes() && model.BoneCount == 0 && !model.Materials.Any( material => material.Flags.IsTranslucent );
			}
		}
		GtaFlagTags.ApplyShadows( p.Object.Components.Get<ModelRenderer>( true ), entity.ArchetypeMask, entity.Flags );
		return p.Object;
	}

	internal bool IsLadderModelReady( LodEntityId id ) => Application.IsDedicatedServer
		|| entries.TryGetValue( id, out var placement ) && placement.Render && placement.Object.IsValid();

	internal GameObject AddLadder( LodEntityId id, WorldEntity entity, LadderExtension definition )
	{
		if ( !IsLadderModelReady( id ) || damage.IsBroken( id ) ) return null;
		var placement = GetOrCreatePlacement( id, entity );
		var child = definition.Create( placement.Object );
		if ( !child.IsValid() )
		{
			ReleaseIfUnused( placement );
			return null;
		}
		child.IsStatic = placement.Object.IsStatic;
		child.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		placement.LadderCount++;
		placement.Object.Enabled = true;
		return child;
	}

	internal void ReleaseLadder( LodEntityId id, GameObject child )
	{
		if ( child.IsValid() )
		{
			child.Enabled = false;
			child.Destroy();
		}
		if ( !entries.TryGetValue( id, out var placement ) ) return;
		placement.LadderCount--;
		ReleaseIfUnused( placement );
	}

	void GroupGibs( List<Gib> pieces )
	{
		foreach ( var piece in pieces )
		{
			if ( !piece.IsValid() || piece.IsProxy ) continue;
			var parent = Networking.IsActive && piece.Network.Active
				? regions.GetNetworkRegion( piece.WorldPosition )
				: regions.GetGroup( piece.WorldPosition, "Debris" );
			if ( parent.IsValid() ) piece.GameObject.SetParent( parent, true );
		}
	}

	static void SetSeatTriggers( Placement placement, bool enabled )
	{
		foreach ( var seat in placement.Seats )
			if ( seat.GameObject != placement.Object ) seat.GameObject.Enabled = enabled;
	}

	internal bool IsVisible( LodEntityId id, GameObject model ) => visible.GetValueOrDefault( id ) == model;

	internal void SetVisible( LodEntityId id, GameObject model, bool enabled, bool fadingOut = false )
	{
		if ( enabled ) visible[id] = model;
		else visible.Remove( id );
		if ( enabled || !fadingOut ) Display( model, enabled );
	}

	internal void Display( GameObject obj, bool enabled )
	{
		if ( !objects.ContainsKey( obj ) ) obj.Enabled = enabled;
		else if ( !moved.Contains( objects[obj] ) )
		{
			SetInstanced( obj, enabled );
			SetRendererEnabled( obj, enabled );
		}
	}

	internal void SetInstanced( GameObject obj, bool enabled )
	{
		if ( instances is null || !objects.TryGetValue( obj, out var placement ) || !placement.InstanceEligible ||
			obj.GetComponent<ModelRenderer>( includeDisabled: true ) is not { } renderer ) return;
		if ( enabled ) instances.Add( renderer );
		else
		{
			if ( instances.Remove( renderer ) ) renderer.Enabled = true;
		}
	}

	internal void FlushInstances() => instances?.Flush();

	static void SetRendererEnabled( GameObject obj, bool enabled )
	{
		if ( obj.GetComponent<ModelRenderer>( includeDisabled: true ) is { } renderer ) renderer.Enabled = enabled;
	}

	internal bool Release( GameObject obj, bool physics )
	{
		if ( !objects.TryGetValue( obj, out var p ) ) return false;
		if ( physics ) p.Physics = false;
		else
		{
			if ( p.Render && p.HasLadder ) ++LadderModelVersion;
			p.Render = false;
		}
		if ( obj.IsValid() )
		{
			if ( pendingPromotion.Contains( p ) || moved.Contains( p ) ) return true;
			if ( physics )
			{
				ChairArchetypes.Eject( p.Seats );
				SetSeatTriggers( p, false );
				if ( p.Prop.IsValid() ) MountPropPhysics.SetEnabled( p.Prop, false );
				if ( p.Collider.IsValid() ) p.Collider.Enabled = false;
				if ( p.Foliage.IsValid() ) p.Foliage.Destroy();
				p.Foliage = null;
			}
			else Display( obj, false );
		}
		ReleaseIfUnused( p );
		return true;
	}

	void ReleaseIfUnused( Placement p )
	{
		if ( !p.Physics && !p.Render && p.LadderCount == 0 && !pendingPromotion.Contains( p ) && !moved.Contains( p ) )
		{
			entries.Remove( p.Id );
			objects.Remove( p.Object );
			if ( p.Object.IsValid() ) p.Object.Destroy();
		}
	}

	long lastMovedUpdate;
	uint lastMovedHour;
	internal void UpdateMoved( FocusSet physical, Vector3? camera, uint hourBit )
	{
		if ( pendingPromotion.Count == 0 && (moved.Count == 0 || lastMovedHour == hourBit && System.Diagnostics.Stopwatch.GetElapsedTime( lastMovedUpdate ).TotalSeconds < 0.2) ) return;
		lastMovedUpdate = System.Diagnostics.Stopwatch.GetTimestamp();
		lastMovedHour = hourBit;
		foreach ( var p in pendingPromotion )
		{
			if ( !p.Object.IsValid() ) continue;
			p.Object.Transform.OnTransformChanged -= p.OnMovement;
			p.Object.SetParent( regions.GetMovedProps(), true );
			moved.Add( p );
		}
		pendingPromotion.Clear();
		foreach ( var p in moved )
		{
			if ( !p.Object.IsValid() ) continue;
			var pos = p.Object.WorldPosition;
			MountPropPhysics.SetEnabled( p.Prop, physical.DistanceSquared( pos / PacketReader.UnitsPerMetre ) <= 80 * 80 );
			SetSeatTriggers( p, MountPropPhysics.IsEnabled( p.Prop ) );
			var distance = p.LodDistance * Sandbox.Mounting.GtaWorldStreamingSystem.LodScale * PacketReader.UnitsPerMetre;
			SetRendererEnabled( p.Object, (p.ActiveHours & hourBit) != 0 && camera.HasValue && (distance <= 0 || pos.DistanceSquared( camera.Value ) <= distance * distance) );
		}
		moved.RemoveWhere( p => !p.Object.IsValid() );
	}

	internal void Dispose()
	{
		foreach ( var p in objects.Values )
		{
			if ( !p.Object.IsValid() ) continue;
			ChairArchetypes.Eject( p.Seats );
			p.Object.Destroy();
		}
	}
}
