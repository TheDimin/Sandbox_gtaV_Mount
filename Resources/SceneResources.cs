using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Sandbox;
using Sandbox.Mounting;
using System.Text.Json.Nodes;

namespace GtaV;

[Flags]
internal enum PlacementFlags : uint
{
	SuppressEmbeddedCollision = 1u << 2,
	Fixed = 1u << 5
}

[Flags]
internal enum ArchetypeFlags : uint
{
	Fixed = 1u << 5,
	Object = 1u << 17,
	DoorPhysics = 1u << 26
}

internal sealed class MapLoader( Entry entry ) : SceneLoader<GtaMount>
{
	protected override void BuildScene()
	{
		using var data = Host.Read( entry );
		Placements.Build( Host, Placements.Read( data ), null, hash => Host.FindPrefabPath( hash ) is { } path ? PrefabFile.Load( path ) : null );
		int collisionCount = data.ReadInt32();
		for ( int i = 0; i < collisionCount; i++ )
		{
			string name = data.Text();
			var path = $"mount://{Host.Ident}/collision/{name}.vmdl";
			if ( Host.GetByPath( path ) is null ) continue;
			var obj = new GameObject( true, name );
			obj.Tags.Add( "noweld" );
			var collider = obj.AddComponent<ModelCollider>();
			collider.Model = Model.Load( path );
			collider.Static = true;
		}

		int lightCount = data.ReadInt32();
		if ( lightCount == 0 ) return;
		var glow = GameResource.Load<Sprite>( $"mount://{Host.Ident}/{CoronaLoader.PathName}" );
		for ( int i = 0; i < lightCount; i++ )
		{
			var position = data.Vector() * PacketReader.UnitsPerMetre;
			uint rgbi = data.ReadUInt32();
			var color = Color32.FromRgb( rgbi ).ToColor() * ( (rgbi >> 24) / 255f );
			float radius = data.ReadSingle() * PacketReader.UnitsPerMetre;
			var go = new GameObject( true, $"LOD light {i}" ) { WorldPosition = position };
			var sprite = go.AddComponent<SpriteRenderer>();
			sprite.Sprite = glow;
			sprite.Additive = true;
			sprite.Color = color.WithAlpha( 1 );
			sprite.Size = PacketReader.UnitsPerMetre;
			if ( radius > 0 )
			{
				var light = go.AddComponent<PointLight>();
				light.LightColor = sprite.Color;
				light.Radius = radius;
				light.Shadows = false;
			}
		}
	}
}

internal sealed class CoronaLoader : ResourceLoader<GtaMount>
{
	internal const string PathName = "lights/corona.sprite";

	protected override object Load()
	{
		return Sprite.FromTexture( Texture.Load( $"mount://{Host.Ident}/textures/graphics/corona.vtex" ) );
	}
}

internal static class Placements
{
	internal static void SuppressEmbeddedCollision( GameObject placement )
	{
		if ( placement.Components.Get<Prop>( true ) is { } prop )
			MountPropPhysics.SetEnabled( prop, false );
		if ( placement.Components.Get<ModelCollider>( true ) is { IsTrigger: false } collider )
			collider.Destroy();
		GtaFoliage.Detach( placement );
	}

	internal readonly record struct Placement( uint Hash, PlacementFlags Flags, Vector3 Position, Rotation Rotation, Vector3 Scale, bool Fixed );

	internal static Placement[] Read( BinaryReader data )
	{
		int count = data.ReadInt32();
		if ( count < 0 || count > (data.BaseStream.Length - data.BaseStream.Position) / 45 ) throw new InvalidDataException( "Invalid placement count." );
		var placements = new Placement[count];
		for ( int i = 0; i < count; i++ )
		{
			uint hash = data.ReadUInt32();
			var flags = (PlacementFlags)data.ReadUInt32();
			var position = data.Vector() * PacketReader.UnitsPerMetre;
			var rotation = new Rotation( data.ReadSingle(), data.ReadSingle(), data.ReadSingle(), data.ReadSingle() );
			float xy = data.ReadSingle();
			var scale = new Vector3( xy, xy, data.ReadSingle() );
			bool fixedPlacement = data.ReadBoolean();
			placements[i] = new( hash, flags, position, rotation, scale, fixedPlacement );
		}
		return placements;
	}

	internal static void Build( GtaMount host, Placement[] placements, GameObject parent, Func<uint, PrefabFile> resolve, Action<int, GameObject> placedAt = null )
	{
		for ( int i = 0; i < placements.Length; i++ )
		{
			var (hash, flags, position, rotation, scale, fixedPlacement) = placements[i];
			if ( resolve( hash ) is { IsError: false } prefab )
			{
				var placed = GameObject.Clone( prefab, new Transform( position, rotation, scale ), parent );
				uint archetype = host.GetArchetypeFlags( hash );
				GtaFlagTags.AddPlacement( placed, (uint)flags, archetype );
#if GTAV_STOCK_ENGINE
				if ( GtaFlagTags.IsReflectionProxy( (uint)flags, archetype ) )
				{
					placed.Tags.Add( "gta-reflection-proxy" );
					foreach ( var renderer in placed.GetComponentsInChildren<ModelRenderer>( true ) )
						renderer.Enabled = false;
				}
#endif
				GtaFlagTags.ApplyShadows( placed.Components.Get<ModelRenderer>( true ), archetype, (uint)flags );
				placedAt?.Invoke( i, placed );
				if ( placed.GetComponent<GtaSlidingGate>() is null && (fixedPlacement || (flags & PlacementFlags.Fixed) != 0) ) placed.IsStatic = true;
				var prop = placed.Components.Get<Prop>();
				if ( prop is not null )
				{
					if ( (flags & PlacementFlags.Fixed) != 0 ) prop.IsStatic = true;
				}
				if ( (flags & PlacementFlags.SuppressEmbeddedCollision) != 0 ) SuppressEmbeddedCollision( placed );
				if ( placed.IsStatic || prop?.IsStatic == true ) placed.Tags.Add( "noweld" );
			}
			else
			{
				var missing = new GameObject( true, $"Missing GTA archetype {hash:x8}" );
				GtaFlagTags.AddPlacement( missing, (uint)flags );
				missing.IsStatic = fixedPlacement || (flags & PlacementFlags.Fixed) != 0;
				missing.Parent = parent;
				missing.LocalTransform = new Transform( position, rotation, scale );
			}
		}
	}
}

[SkipHotload]
internal sealed class ArchetypeLoader( Entry entry ) : ResourceLoader<GtaMount>
{
	internal const string InteriorCollisionTag = "gta-interior-collision";
	internal IReadOnlyList<ArchetypeExtension> Extensions => Host.GetExtensions( entry );
	PrefabFile prefab;
	volatile bool shuttingDown;
	ArchetypeLoader waitingFor;

	async Task<PrefabFile> ResolveChild( uint hash )
	{
		if ( Host.FindPrefabPath( hash ) is not { } path || Host.GetByPath( path ) is not ArchetypeLoader child ) return null;
		for ( var dependency = child; dependency is not null; dependency = dependency.waitingFor )
		{
			if ( dependency != this ) continue;
			WorldSession.StreamingLog.Warning( $"Circular interior placement from {Path} to {path}." );
			return null;
		}

		waitingFor = child;
		try
		{
			return await ResourceLibrary.LoadAsync<PrefabFile>( path );
		}
		finally
		{
			waitingFor = null;
		}
	}

	protected override async Task<object> LoadAsync()
	{
		using var data = await Task.Run( () => Host.Read( entry ) );
		await GameTask.MainThread();
		if ( shuttingDown ) return null;

		var modelName = data.Text();
		var flags = (ArchetypeFlags)data.ReadUInt32();
		uint doorType = data.ReadUInt32();
		bool isStatic = data.ReadBoolean() || entry.Member == ArchetypePhysics.ParkingHut2;
		var placements = Placements.Read( data );
		var rooms = data.BaseStream.Position < data.BaseStream.Length ? new InteriorRooms( data ) : null;
		var children = new Dictionary<uint, PrefabFile>();
		foreach ( var placement in rooms is null ? placements : placements.Concat( rooms.Children ) )
		{
			if ( children.ContainsKey( placement.Hash ) ) continue;
			var child = await ResolveChild( placement.Hash );
			await GameTask.MainThread();
			if ( shuttingDown ) return null;
			children.Add( placement.Hash, child );
		}
		var builder = new PrefabBuilder().WithName( Path );
		bool enableProp = false;
		using ( builder.Scope() )
		{
			var root = new GameObject( true, entry.Name ) { IsStatic = isStatic };
			GtaFlagTags.AddArchetype( root, (uint)flags );
			if ( modelName.Length > 0 )
			{
				var path = $"mount://{Host.Ident}/models/{modelName}.vmdl";
				Model model = null;
				if ( Application.IsDedicatedServer )
				{
					if ( Host.GetByPath( path ) is AssetLoader asset && !asset.TryGetPhysics( out model ) )
					{
						using var packet = asset.ReadPhysics();
						model = asset.LoadPhysics( packet );
					}
				}
				else
				{
					model = Model.Load( path );
				}
				var gateMotion = GateMotion.None;
				if ( (flags & ArchetypeFlags.DoorPhysics) != 0 )
				{
					var bounds = Host.GetArchetypeBounds( entry.Member );
					gateMotion = GtaSlidingGate.Classify( doorType, bounds.Mins / PacketReader.UnitsPerMetre, bounds.Maxs / PacketReader.UnitsPerMetre );
					if ( gateMotion != GateMotion.None )
					{
						root.IsStatic = false;
						GtaSlidingGate.Attach( root, bounds, gateMotion );
					}
				}

				bool breakableGate = gateMotion != GateMotion.None && (flags & ArchetypeFlags.Object) != 0;
				if ( (flags & ArchetypeFlags.DoorPhysics) != 0 && !breakableGate )
				{
					if ( gateMotion == GateMotion.None )
					{
					var door = root.AddComponent<Sandbox.Mapping.Door>();
					if ( doorType is 1 or 2 or 4 or 6 or 8 or 10 or 13 )
					{
						door.Mode = Sandbox.Mapping.Door.DoorMode.Sliding;
						var size = model.Bounds.Size;
						door.SlideOffset = doorType == 10 ? Vector3.Up * size.z :
							size.x >= size.y ? Vector3.Forward * size.x : Vector3.Left * size.y;
					}
					}
					var renderer = root.AddComponent<ModelRenderer>();
					renderer.Model = model;
					GtaFlagTags.ApplyShadows( renderer, (uint)flags, 0 );
					if ( model.Physics?.Parts.Count > 0 )
						root.AddComponent<ModelCollider>().Model = model;
				}
				else
				{
					var prop = root.Components.Create<Prop>( false );
					enableProp = true;
					prop.IsStatic = breakableGate || root.IsStatic || (flags & ArchetypeFlags.Fixed) != 0 || (flags & ArchetypeFlags.Object) == 0;
					prop.StartAsleep = true;
					prop.Model = model;
					if ( (flags & ArchetypeFlags.Object) != 0 && (!breakableGate || prop.Health <= 0) ) prop.Health = ArchetypePhysics.ObjectHealth;
				}
				GtaFoliage.Attach( root, model );
			}
			var interiorObjects = new System.Collections.Generic.Dictionary<int, GameObject>();
			Placements.Build( Host, placements, root, hash => children[hash], (index, child) => interiorObjects.Add( index, child ) );
			if ( rooms is not null )
			{
				rooms.Build( Host, root, interiorObjects, hash => children[hash] );
				int bounds = data.ReadInt32();
				for ( int i = 0; i < bounds; i++ )
				{
					string name = data.Text();
					var path = $"mount://{Host.Ident}/collision/{name}.vmdl";
					if ( Host.GetByPath( path ) is null || Model.Load( path ) is not { IsError: false } collision ) continue;
					var child = new GameObject( root, true, name ) { IsStatic = true };
					child.Tags.Add( InteriorCollisionTag );
					child.Tags.Add( "noweld" );
					var collider = child.AddComponent<ModelCollider>();
					collider.Model = collision;
					collider.Static = true;
				}
			}
			ChairArchetypes.Attach( root, entry.Name );
			foreach ( var extension in Host.GetExtensions( entry ) ) extension.Apply( root );
		}
		prefab = builder.Create();
		if ( enableProp && prefab.RootObject["Components"] is JsonArray components )
		{
			foreach ( var component in components )
				if ( component["__type"]?.GetValue<string>() == "Sandbox.Prop" )
					component["__enabled"] = true;
		}
		return prefab;
	}

	protected override void Shutdown()
	{
		shuttingDown = true;
		PrefabBuilder.Destroy( prefab );
	}
}
