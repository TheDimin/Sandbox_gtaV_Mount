#if GTAV_STOCK_ENGINE
using ColorFormat = GtaV.StockVertexFormat;
#else
using ColorFormat = NativeEngine.ColorFormat;
#endif
using System.Runtime.InteropServices;
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Sandbox;
using Sandbox.Mounting;
using Sandbox.ModelEditor.Nodes;
using Sandbox.Tasks;
using ModelRenderPacket = GtaV.ManagedReader.ModelRenderPacket;

namespace GtaV;

[SkipHotload]
internal sealed partial class AssetLoader( Entry entry, bool highDetail = false, bool visualOnly = false ) : ResourceLoader<GtaMount>
{
	const uint NormalOnlyDecal = 0xc8d38fcc;
	const int MissingDecalColor = 0x400;

	BinaryReader prepared;
	PreparedModelData? preparedModelData;
	WeakReference<Model> preparedModel;
	object retainedResource;
	LinkedListNode<(long Bytes, Action Evict)> retention;
	internal Model PreparedModel => retainedResource as Model ??
		(preparedModel is not null && preparedModel.TryGetTarget( out var model ) ? model : null);
#if GTAV_STOCK_ENGINE
	bool UseWeakResourceCache => false;
#else
	protected override bool UseWeakResourceCache => visualOnly || highDetail || entry.Kind is Kind.Model or Kind.DictionaryModel or Kind.Collision or Kind.Texture;
#endif
	internal float VehicleFarDistance { get; set; }
	internal bool UsesWorldDistanceLods { get; set; }
	bool isVehicleCustomization;
	bool IsStandaloneWheel => entry.Kind == Kind.Model && entry.Name.StartsWith( "wheel", StringComparison.OrdinalIgnoreCase );
	bool NeedsFullSurfaceTextures => entry.Kind is Kind.VehicleBody or Kind.VehicleWheel ||
		(!visualOnly && (isVehicleCustomization || IsStandaloneWheel || RelativePath.StartsWith( "models/w_", StringComparison.OrdinalIgnoreCase )));
	internal int InteriorTriangles { get; private set; }
	internal Entry SourceEntry => entry;
	internal BinaryReader ReadPacket()
	{
		using var scope = new StreamMeasurements.Stage( "packet_read" );
		return Host.Read( entry );
	}

	internal PreparedModelData ReadModel()
	{
		using var scope = new StreamMeasurements.Stage( "packet_read" );
		return Host.ReadModel( entry, highDetail, visualOnly );
	}

	readonly HashSet<AssetLoader> thumbnailTextures = visualOnly ? new() : null;
	readonly HashSet<string> thumbnailEmbeddedTextures = visualOnly ? new() : null;
	WeakReference<Texture> fullTexture;
	internal Texture FullTexture => fullTexture is not null && fullTexture.TryGetTarget( out var texture ) && texture.IsValid() ? texture : null;
	internal bool TextureReady => FullTexture is not null;

	WeakReference<byte[]> previewSource;
	int sourceOffset, sourceLength;

	internal System.Threading.Tasks.Task<BinaryReader> ReadPreviewSource()
	{
		if ( previewSource is not null && previewSource.TryGetTarget( out var bytes ) )
			return System.Threading.Tasks.Task.FromResult( new BinaryReader( new MemoryStream( bytes, sourceOffset, sourceLength, false, true ) ) );
		return null;
	}

	internal System.Threading.Tasks.Task<BinaryReader> ReadDetail() => ReadPreviewSource() ?? Host.Textures.Read( entry );

	WeakReference<Texture> previewTexture;
	Texture Preview => retainedResource as Texture is { } cached && !TextureReady ? cached :
		previewTexture is not null && previewTexture.TryGetTarget( out var texture ) ? texture : null;
	int resolution;
	internal int Resolution => resolution;
	internal bool HasStreamingTexture => TextureReady || Preview.IsValid();
	internal Texture StreamingTexture => FullTexture ?? Preview;
	internal int NextStage( int target ) => Math.Min( target, resolution * 2 );
	internal bool NeedsDetail( int target ) => Preview.IsValid() && resolution < target;
	HashSet<AssetLoader> previewDependencies;
	internal HashSet<AssetLoader> PreviewDependencies => System.Threading.LazyInitializer.EnsureInitialized( ref previewDependencies );
	readonly List<(WeakReference<Material> Material, string Parameter)> bindings = new();

	internal void UploadStage( BinaryReader packet, int target )
	{
		if ( TextureReady || (Preview.IsValid() && resolution >= target) ) return;
		if ( !TryUploadPreview( packet, target ) ) UploadTexture( packet );
	}

	internal bool TryUploadPreview( BinaryReader packet, int target )
	{
		if ( TextureReady || (Preview.IsValid() && resolution >= target) ) return true;
		using var scope = new StreamMeasurements.Stage( "texture_stage" );
		var texture = TextureMipPreview.Create( packet, target, out var size );
		if ( !texture.IsValid() ) return false;
		if ( packet.BaseStream is MemoryStream memory && memory.TryGetBuffer( out var segment ) )
		{
			previewSource = new( segment.Array );
			sourceOffset = segment.Offset;
			sourceLength = segment.Count;
		}
		previewTexture = new( texture );
		resolution = size;
		Retain( texture, (long)texture.Width * texture.Height * 6 );
		Publish( texture );
		return true;
	}

	void Retain( object resource, long estimatedBytes )
	{
		var budget = Host.IdleBudget;
		if ( retention is not null ) budget.Remove( retention );
		retainedResource = resource;
#if !GTAV_STOCK_ENGINE
		KeepLoaderWithResource( resource );
#endif
		retention = budget.Add( estimatedBytes, () =>
		{
			retention = null;
			retainedResource = null;
		} );
		budget.Trim();
	}

	void Publish( Texture texture )
	{
		for ( int i = bindings.Count - 1; i >= 0; i-- )
		{
			var binding = bindings[i];
			if ( binding.Material.TryGetTarget( out var material ) && material.IsValid() )
				material.Set( binding.Parameter, texture );
			else bindings.RemoveAt( i );
		}
	}

	internal void BindPreparedTexture( Texture texture ) => Publish( texture );

	void TrackSharedSurface( TextureBinding binding, Material material, string parameter )
	{
		if ( binding.Path is null || Host.GetByPath( binding.Path ) is not AssetLoader asset || asset.TextureReady ) return;
		if ( asset.HasStreamingTexture ) PreviewDependencies.Add( asset );
		else thumbnailTextures?.Add( asset );
		if ( IsStandaloneWheel && !visualOnly )
			Host.BindTexture( asset, material, parameter == "g_tColor", surface: true, parameter: parameter );
	}

	void ApplySurface( TextureBinding binding, Material material, string parameter )
	{
		if ( binding.Path is not null && Host.GetByPath( binding.Path ) is AssetLoader asset )
		{
			if ( asset.FullTexture is { } texture )
			{
				material.Set( parameter, texture );
				return;
			}
			asset.bindings.Add( (new( material ), parameter) );
			if ( asset.Preview is not { IsValid: true } preview )
			{
				thumbnailTextures?.Add( asset );
				Host.BindTexture( asset, material, parameter == "g_tColor", surface: true, parameter: parameter );
				return;
			}
			material.Set( parameter, preview );
			PreviewDependencies.Add( asset );
			if ( NeedsFullSurfaceTextures )
				Host.BindTexture( asset, material, parameter == "g_tColor", surface: true, parameter: parameter );
			return;
		}
		if ( binding.Embedded is { Length: > 0 } )
			BindEmbeddedTexture( binding.Embedded, Path, material, parameter );
		else
			binding.Apply( material, parameter, Path );
	}
	internal void UploadTexture( BinaryReader packet )
	{
		if ( TextureReady ) return;
		prepared = packet;
#if GTAV_STOCK_ENGINE
		try { PublishFullTexture( TextureLoader.FromDds( StreamMeasurements.ExpandAlphaDds( StreamMeasurements.ReadDdsPacket( packet ) ) ) ); }
#else
		try { SyncContext.RunBlocking( GetOrCreate() ); }
#endif
		finally { prepared = null; }
	}

	static readonly Sandbox.Diagnostics.ProfileScope CreateDecalTextureScope = new( "GtaV.Decals.CreateTexture" );
	static readonly Sandbox.Diagnostics.ProfileScope RegisterDecalTextureScope = new( "GtaV.Decals.RegisterTexture" );

	internal Texture UploadPreparedTexture( int width, int height, ImageFormat format, int mipCount, byte[] pixels )
	{
		if ( FullTexture is { } resident ) return resident;

		Texture texture;
		using ( CreateDecalTextureScope.Start() )
			texture = MountTextureUpload.Create( width, height, format, mipCount, pixels );

		using ( RegisterDecalTextureScope.Start() )
			return PublishFullTexture( texture, bindSurfaces: false );
	}

#if GTAV_STOCK_ENGINE
	internal Texture UploadPreparedDds( byte[] dds ) => FullTexture ?? PublishFullTexture( TextureLoader.FromDds( dds ), bindSurfaces: false );
#endif

	Texture PublishFullTexture( Texture texture, bool bindSurfaces = true )
	{
		if ( !texture.IsValid() ) return texture;
		fullTexture = new( texture );
		Host.Textures.Release( (entry.File, entry.Member) );
		previewSource = null;
		if ( bindSurfaces ) Publish( texture );
		previewTexture = null;
		resolution = 0;
		Retain( texture, (long)texture.Width * texture.Height * 6 );
		return texture;
	}

	internal Queue<AssetLoader> ExternalTextures( PreparedModelData data, bool colorOnly, bool decalsOnly = false )
	{
#if GTAV_BOREALIS_GEOMETRY
		if ( data.Drawable is { } drawable ) return ExternalTextures( drawable.Geometry, colorOnly, decalsOnly );
#endif
		return ExternalTextures( data.Packet, colorOnly, decalsOnly );
	}

	Queue<AssetLoader> ExternalTextures( BinaryReader packet, bool colorOnly, bool decalsOnly = false )
	{
		var result = new Queue<AssetLoader>();
		var seen = new HashSet<AssetLoader>();
		var stream = packet.BaseStream;
		var dictionaries = ReadModelDictionaries( packet, out _, out _ );
		int vertices;
		while ( (vertices = packet.ReadInt32()) > 0 )
		{
			int flags = packet.ReadInt32();
			int bucket = flags & 7;
			if ( ModelRenderPacket.Lod( flags ) != 0 ) packet.ReadSingle();
			if ( (flags & ModelRenderPacket.VehiclePanelFlag) != 0 ) packet.ReadByte();
			bool overlay = false;
			uint effect = 0;
			if ( bucket == 2 )
			{
				effect = packet.ReadUInt32();
				overlay = IsBuildingOverlay( effect );
				stream.Position += 20;
			}
			else if ( (flags & ModelRenderPacket.MaterialEffectFlag) != 0 ) effect = packet.ReadUInt32();
			bool hasPalette = (flags & ModelRenderPacket.WeaponPaletteFlag) != 0;
			bool terrain = ModelRenderPacket.IsTerrain( effect );
			int textureSlots = 2 + (terrain ? ModelRenderPacket.TerrainTextureCount : 0)
				+ ((flags & ModelRenderPacket.VehicleLiveryFlag) != 0 ? 1 : 0) + (hasPalette ? 1 : 0);
			for ( int slot = 0; slot < textureSlots; slot++ )
			{
				var name = packet.Text();
				int size = packet.ReadInt32();
				stream.Position += size;
				if ( size != 0 || overlay != decalsOnly || (decalsOnly && slot != 0) ||
					(colorOnly && (slot == 1 || (terrain && slot is >= 5 and <= 7))) ) continue;
				foreach ( var dictionary in dictionaries )
				{
					if ( Host.FindTextureAsset( dictionary, name ) is not { } asset ) continue;
					if ( !asset.HasStreamingTexture && seen.Add( asset ) ) result.Enqueue( asset );
					break;
				}
			}
			if ( hasPalette ) packet.ReadSingle();
			if ( ModelRenderPacket.HasSurfaceDetail( effect ) )
			{
				var name = packet.Text();
				int size = packet.ReadInt32();
				stream.Position += size + 4 * sizeof(float);
				if ( size == 0 && !colorOnly )
					foreach ( var dictionary in dictionaries )
					{
						if ( Host.FindTextureAsset( dictionary, name ) is not { } asset ) continue;
						if ( !asset.HasStreamingTexture && seen.Add( asset ) ) result.Enqueue( asset );
						break;
					}
			}
			if ( ModelRenderPacket.HasVehicleDirt( flags, effect ) )
			{
				var name = packet.Text();
				int size = packet.ReadInt32();
				stream.Position += size + 4 * sizeof(float);
				if ( size == 0 && !colorOnly )
					foreach ( var dictionary in dictionaries )
					{
						if ( Host.FindTextureAsset( dictionary, name ) is not { } asset ) continue;
						if ( !asset.HasStreamingTexture && seen.Add( asset ) ) result.Enqueue( asset );
						break;
					}
			}
			if ( (flags & 0x200) != 0 )
			{
				stream.Position += ((flags & ModelRenderPacket.VehiclePaintFlag) != 0 ? 14 : ModelRenderPacket.HasTrimFresnel( effect ) ? 6 : 5) * sizeof( float );
				var name = packet.Text();
				int size = packet.ReadInt32();
				stream.Position += size;
				if ( size == 0 && !colorOnly )
					foreach ( var dictionary in dictionaries )
					{
						if ( Host.FindTextureAsset( dictionary, name ) is not { } asset ) continue;
						if ( !asset.HasStreamingTexture && seen.Add( asset ) ) result.Enqueue( asset );
						break;
					}
			}
			stream.Position += (long)vertices * VertexStride( ModelRenderPacket.HasVertexColor( flags, effect ),
				(flags & ModelRenderPacket.VehicleSecondaryUvFlags) != 0, (flags & ModelRenderPacket.VehicleAlternatePaintUvFlag) != 0 );
			int indices = packet.ReadInt32();
			stream.Position += (long)indices * sizeof( ushort );
			if ( (flags & ManagedReader.ModelRenderPacket.VehicleSkinFlag) != 0 ) stream.Position += (long)vertices * 12;
		}
		stream.Position = 0;
		return result;
	}

	WeakReference<Model> physics;
	bool emptyBounds;
	internal bool TryGetPhysics( out Model model )
	{
		model = null;
		if ( emptyBounds || (physics is not null && physics.TryGetTarget( out model ) && model.IsValid) )
			return true;

		if ( PreparedModel is { IsValid: true } drawable &&
			(drawable.Physics is { IsValid: true, Parts.Count: > 0 } || GtaFoliage.HasVolumes( drawable )) )
		{
			model = drawable;
			return true;
		}
		return false;
	}

	internal BinaryReader ReadPhysics() => Host.ReadObjectCollision( entry );

	internal Model LoadPhysics( BinaryReader packet )
	{
		if ( TryGetPhysics( out var existing ) ) return existing;
		var builder = Model.Builder.WithName( entry.Name );
		bool solid = ReadCollision( packet, builder );
		var foliage = ReadFoliage( packet );
		if ( !solid && foliage is null )
		{
			emptyBounds = true;
			return null;
		}
		ReadObjectProperties( packet, builder );
		var model = builder.Create();
		foliage?.Store( model );
		physics = new( model );
		return model;
	}

	GtaFoliage ReadFoliage( BinaryReader data )
		=> entry.Kind is Kind.Model or Kind.DictionaryModel ? GtaFoliage.Read( data ) : null;

	static bool ReadCollision( BinaryReader data, ModelBuilder builder )
	{
		int triangleCount = data.ReadInt32();
		for ( int hull = 0; hull < -triangleCount; hull++ )
		{
			var points = new Vector3[data.ReadInt32()];
			for ( int i = 0; i < points.Length; i++ )
				points[i] = data.Vector() * PacketReader.UnitsPerMetre;
			builder.AddCollisionHull( points.AsSpan() );
		}
		if ( triangleCount > 0 )
		{
			var positions = new Vector3[checked(triangleCount * 3)];
			var indices = new int[positions.Length];
			for ( int i = 0; i < positions.Length; i++ )
			{
				positions[i] = data.Vector() * PacketReader.UnitsPerMetre;
				indices[i] = i;
			}
			builder.AddCollisionMesh( positions.AsSpan(), indices.AsSpan() );
		}
		return triangleCount != 0;
	}

	bool deferDecals;
	List<BBox> decalBounds;
	internal Vector3 ClosestDecalPoint( Transform transform, Vector3 eye )
	{
		if ( decalBounds is not { Count: > 0 } ) return transform.Position;
		var local = transform.PointToLocal( eye );
		float best = float.PositiveInfinity;
		var result = transform.Position;
		foreach ( var bounds in decalBounds )
		{
			var point = transform.PointToWorld( bounds.ClosestPoint( local ) );
			float distance = eye.DistanceSquared( point );
			if ( distance >= best ) continue;
			best = distance;
			result = point;
		}
		return result;
	}
	List<WeakReference<Material>> deferredDecalMaterials;
	internal bool HasDeferredDecals => deferredDecalMaterials?.Exists( reference => reference.TryGetTarget( out var material ) && Host.HasDeferredDecals( material ) ) == true;

	internal void RequestDecals( bool previewOnly, bool roadPriority = false )
	{
		if ( deferredDecalMaterials is null ) return;
		foreach ( var reference in deferredDecalMaterials )
			if ( reference.TryGetTarget( out var material ) && material.IsValid() ) Host.RequestDecals( material, previewOnly, roadPriority );
		if ( !previewOnly )
		{
			deferredDecalMaterials = null;
			decalBounds = null;
		}
	}

	void BindOverlayTexture( AssetLoader asset, Material material, bool color, bool lettering = false )
	{
		thumbnailTextures?.Add( asset );
		if ( deferDecals ) Host.DeferDecal( asset, material, color, lettering );
		else Host.BindTexture( asset, material, color, lettering );
	}

	internal Model LoadPrepared( PreparedModelData data, bool deferDecals = false )
	{
		using var scope = new StreamMeasurements.Stage( "model_create", Path );
		preparedModelData = data;
		this.deferDecals = deferDecals;
		try { return Model.Load( Path ); }
		finally { preparedModelData = null; this.deferDecals = false; }
	}

	internal async System.Threading.Tasks.Task<Model> LoadVehicleModelAsync()
	{
		if ( PreparedModel is { IsValid: true } cached ) return cached;
		if ( ResourceLibrary.TryGet<Model>( Path, out var registered ) && registered.IsValid() ) return registered;



		using var data = await System.Threading.Tasks.Task.Run( () =>
		{
			if ( entry.Kind == Kind.VehicleBody )
			{
				using var stage = new StreamMeasurements.Stage( "vehicle.appearance_catalog", Path );
				Host.ReadVehicleAppearance();
			}
			return ReadModel();
		} );
		await GameTask.MainThread();
		if ( !Application.IsDedicatedServer && data.Packet is not null && entry.Kind is Kind.VehicleBody or Kind.VehicleWheel )
			await WarmVehicleColors( data );
		await GameTask.MainThread();
		await GtaMount.WaitForRenderOutputAsync();
		return LoadPrepared( data );
	}

	async System.Threading.Tasks.Task WarmVehicleColors( PreparedModelData data )
	{
		var textures = ExternalTextures( data.Packet, colorOnly: true );
		var reads = new Queue<(AssetLoader Asset, System.Threading.Tasks.Task<BinaryReader> Read)>();
		Host.Textures.ReadMany( textures, reads );
		while ( reads.TryDequeue( out var item ) )
		{
			try
			{
				using var packet = await item.Read;
				await GameTask.MainThread();
				await GtaMount.WaitForRenderOutputAsync();
				if ( !item.Asset.HasStreamingTexture )
					item.Asset.UploadStage( packet, 128 );
				await GameTask.Yield();
			}
			catch ( Exception exception ) when ( exception is not OutOfMemoryException and not OperationCanceledException )
			{
				await GameTask.MainThread();
				Log.Warning( exception, $"Could not prepare vehicle texture {item.Asset.Path}." );
			}
		}
	}

	internal static string RegisterThumbnail( MountContext context, Entry entry )
	{
		string path = $"thumbnails/{entry.Name}";
		context.Add( ResourceType.Model, path, new AssetLoader( entry, visualOnly: true ) { Flags = ResourceFlags.DeveloperOnly } );
		return $"mount://gtav/{path}.vmdl";
	}

	void BindEmbeddedTexture( byte[] pixels, string path, Material material, string parameter, string readyParameter = null, bool lettering = false )
	{
		if ( Host.BindEmbeddedTexture( pixels, path, material, parameter, readyParameter, lettering ) is { } pending )
			thumbnailEmbeddedTextures?.Add( pending );
	}

	protected override async System.Threading.Tasks.Task<object> LoadAsync()
	{
		if ( !visualOnly ) return await base.LoadAsync();

		using var data = await System.Threading.Tasks.Task.Run( ReadModel );
		await GameTask.MainThread();
		await GtaMount.WaitForRenderOutputAsync();
		var preview = BuildModel( data );
		while ( !IsPreviewReady() )
			await GameTask.Yield();
		thumbnailTextures.Clear();
		thumbnailEmbeddedTextures.Clear();
		return preview;
	}

	bool IsPreviewReady() => !thumbnailTextures.Any( Host.IsBindingTexture ) &&
		!thumbnailEmbeddedTextures.Any( Host.IsBindingEmbeddedTexture );

	protected override object Load()
	{


		if ( entry.Kind is Kind.Character or Kind.CharacterBody or Kind.CharacterGarment or Kind.WeaponHands ) return BuildTrevor();
		if ( entry.Kind == Kind.Texture )
		{
			if ( FullTexture is { } full ) return full;
			using var data = prepared ?? ReadPacket();
			var texture = StreamMeasurements.FromDds( StreamMeasurements.ReadDdsPacket( data ), Path );
			return PublishFullTexture( texture );
		}
		if ( preparedModelData is { } model ) return BuildModel( model );
		using var read = ReadModel();
		return BuildModel( read );
	}

	Model BuildModel( PreparedModelData data )
	{
#if GTAV_BOREALIS_GEOMETRY
		if ( data.Drawable is { } drawable ) return BuildStoredModel( drawable );
#endif
		if ( data.Packet is null ) return null;
		isVehicleCustomization = data.IsVehicleCustomization;
		bool wheel = entry.Kind == Kind.VehicleWheel;
		var model = BuildLegacyModel( data.Packet, wheel ? null : data.Attachments, data.Bones, data.WeaponAnimations, data.StaticWeaponBones );
		if ( !model.IsValid() || model.IsError ) return model;
		if ( data.Lights is { Length: > 0 } ) InteriorRooms.Fixtures.AddOrUpdate( model, data.Lights );
#if !GTAV_STOCK_ENGINE
		model.UsesWorldDistanceLods = UsesWorldDistanceLods;
#endif
		if ( wheel && data.Attachments is { Length: 1 } tire )
			VehiclePrefab.RegisterTireDimensions( model, (Vector3)tire[0].Position * PacketReader.UnitsPerMetre );
		if ( data.Doors is { Length: > 0 } doors ) VehiclePrefab.RegisterDoors( model, doors );
		InteriorTriangles = data.InteriorTriangles;
		if ( VehicleFarDistance > 0 ) GtaVehicleDetail.Register( model, VehicleFarDistance );
		return model;
	}

	static void AddStaticWeaponGrips( ModelBuilder builder, ManagedReader.FragmentPose.BoneBinding[] bones )
	{
		if ( bones is not { Length: > 0 } ) return;

		const string root = "__gta_weapon_grip_root";
		bool hasRoot = false;
		for ( int i = 0; i < bones.Length; i++ )
		{
			if ( bones[i].Name is not ("Gun_GripR" or "Gun_GripL") ) continue;

			var grip = Transform.Zero;
			for ( int index = i; index >= 0; )
			{
				var bone = bones[index];
				var local = new Transform( (Vector3)bone.Position * PacketReader.UnitsPerMetre, (Rotation)bone.Rotation );
				grip = local.ToWorld( grip );
				if ( bone.Parent >= index || bone.Parent < -1 )
					throw new InvalidDataException( "Invalid GTA weapon grip hierarchy." );
				index = bone.Parent;
			}

			if ( !hasRoot )
			{
				builder.AddBone( root, Vector3.Zero, Rotation.Identity );
				hasRoot = true;
			}
			builder.AddAttachment( bones[i].Name, grip.Position, grip.Rotation, root );
		}
	}

	Model BuildLegacyModel( BinaryReader data, (string Name, System.Numerics.Vector3 Position)[] attachments,
		ManagedReader.FragmentPose.BoneBinding[] bones, PreparedModelData.WeaponAnimation[] weaponAnimations,
		ManagedReader.FragmentPose.BoneBinding[] staticWeaponBones )
	{
		var builder = Model.Builder.WithName( Path );
		AddStaticWeaponGrips( builder, staticWeaponBones );
		if ( bones is { Length: > 0 } )
		{
			var bind = new Transform[bones.Length];
			var restPose = weaponAnimations is { Length: > 0 } ? new Transform[bones.Length] : null;
			for ( int i = 0; i < bones.Length; i++ )
			{
				var bone = bones[i];
				if ( bone.Parent >= i || bone.Parent < -1 )
					throw new InvalidDataException( "Invalid GTA vehicle bone hierarchy." );
				var local = new Transform( (Vector3)bone.Position * PacketReader.UnitsPerMetre, (Rotation)bone.Rotation );
				if ( restPose is not null ) restPose[i] = local;
				bind[i] = bone.Parent < 0 ? local : bind[bone.Parent].ToWorld( local );
				builder.AddBone( bone.Name, bind[i].Position, bind[i].Rotation, bone.Parent < 0 ? null : bones[bone.Parent].Name );
				if ( restPose is not null && bone.Name is "Gun_GripR" or "Gun_GripL" or "Gun_Muzzle" or "Gun_VFX_Eject" or "WAPClip" or "Gun_Feed" )
					builder.AddAttachment( bone.Name, Vector3.Zero, Rotation.Identity, bone.Name );
			}
			if ( restPose is not null ) builder.AddAnimation( "w_bind_pose", 30f ).AddFrame( restPose.AsSpan() );
		}
		foreach ( var animation in weaponAnimations ?? [] )
			CharacterAnimation.AddSequence( builder, bones, animation.Name, animation.Segment, animation.Frames, new Transform( Vector3.Zero, Rotation.Identity ), looping: false );
		const string attachmentRoot = "__gta_model_space";
		if ( attachments is { Length: > 0 } ) builder.AddBone( attachmentRoot, Vector3.Zero, Rotation.Identity );
		foreach ( var (name, position) in attachments ?? [] )
			builder.AddAttachment( name, new Vector3( position.X, position.Y, position.Z ) * PacketReader.UnitsPerMetre, Rotation.Identity, attachmentRoot );
		List<(Material Material, MaterialKey Key)> paintSlots = entry.Kind is Kind.VehicleBody or Kind.VehicleWheel or Kind.Fragment ? new() : null;
		List<InteriorRooms.Emitter> emitters = null;
		if ( entry.Kind != Kind.Collision )
		{
			var dictionaries = ReadModelDictionaries( data, out var extraGroup, out int extraChoices );
			bool hasPanels = entry is { Kind: Kind.VehicleBody, Member: 0 };
			var groupNames = new List<string>();
			if ( extraChoices > 1 ) groupNames.AddRange( Enumerable.Range( 0, extraChoices ).Select( i => $"{extraGroup}_@{i}" ) );
			uint commonMask = 0;
			if ( extraChoices > 1 || hasPanels )
			{
				commonMask = 1u << groupNames.Count;
				groupNames.Add( "Chassis_@0" );
				uint defaults = commonMask | (extraChoices > 1 ? 1u : 0);
				if ( hasPanels )
				{
					foreach ( string name in ManagedReader.VehicleDoors.Names.Take( 4 ).Append( "bonnet" ) )
					{
						defaults |= 1u << groupNames.Count;
						groupNames.Add( $"Panel {name}_@0" );
						groupNames.Add( $"Panel {name}_@1" );
					}
				}
				builder.WithExplicitMeshGroups( groupNames, defaults );
			}

			var materials = new Dictionary<MaterialKey, Material>();
			decalBounds = null;
			var overlayVertices = new List<Vertex>();
			var overlayIndices = new List<int>();
			Material overlayMaterial = null;
			int section = 0, firstOverlaySection = 0;
			int meshLod = 0;
			int highestLod = 0;
			string overlayDescription = null;
			void FlushOverlay()
			{
				if ( overlayVertices.Count == 0 ) return;
				string range = section == firstOverlaySection + 1 ? $"{firstOverlaySection}" : $"{firstOverlaySection}�{section - 1}";
				var bounds = AddMesh( builder, overlayMaterial, CollectionsMarshal.AsSpan( overlayVertices ), CollectionsMarshal.AsSpan( overlayIndices ), false,
					$"GTA decal {range} | {overlayDescription}", meshLod );
				if ( deferDecals ) (decalBounds ??= new()).Add( bounds );
				overlayVertices.Clear();
				overlayIndices.Clear();
			}

			int count;
			while ( (count = data.ReadInt32()) > 0 )
			{
				int sectionFlags = data.ReadInt32();
				uint extraMask = (uint)sectionFlags >> ModelRenderPacket.ExtraChoiceShift;
				int lod = ModelRenderPacket.Lod( sectionFlags );
			sectionFlags &= 0xfff | ModelRenderPacket.PaintSlotMask | ModelRenderPacket.VehicleAlternatePaintUvFlag;
				float distance = lod > 0 ? data.ReadSingle() : 0;
				int panel = (sectionFlags & ModelRenderPacket.VehiclePanelFlag) != 0 ? data.ReadByte() : 0;
				sectionFlags &= ~ModelRenderPacket.VehiclePanelFlag;
				if ( lod != meshLod )
				{
					FlushOverlay();
					if ( float.IsFinite( distance ) && distance > 0 )
						builder.WithLodDistance( lod, distance * PacketReader.UnitsPerMetre );
					meshLod = lod;
					highestLod = Math.Max( highestLod, lod );
				}
				int bucket = sectionFlags & 7;
				uint effect = 0, preset = 0;
				Vector4 mask = default;
				if ( bucket == 2 )
				{
					effect = data.ReadUInt32();
					preset = data.ReadUInt32();
					mask = new Vector4( data.Vector(), data.ReadSingle() );
				}
				else if ( (sectionFlags & ManagedReader.ModelRenderPacket.MaterialEffectFlag) != 0 ) effect = data.ReadUInt32();
				var color = ReadBinding( data, dictionaries, out string diffuseName );
#if GTAV_STOCK_ENGINE
				if ( effect == 0x8A7A2BEF && entry.Kind == Kind.VehicleBody && Host.FindTextureAsset( "vehshare", "plate01" ) is { } plate )
					color = new TextureBinding( plate.Path, null );
#endif
				var normalMap = ReadBinding( data, dictionaries, out _ );
				bool terrain = ModelRenderPacket.IsTerrain( effect );
				TerrainBindings terrainMaps = terrain ? new(
					ReadBinding( data, dictionaries, out _ ), ReadBinding( data, dictionaries, out _ ), ReadBinding( data, dictionaries, out _ ),
					ReadBinding( data, dictionaries, out _ ), ReadBinding( data, dictionaries, out _ ), ReadBinding( data, dictionaries, out _ ),
					ReadBinding( data, dictionaries, out _ ) ) : default;
				var livery = (sectionFlags & ModelRenderPacket.VehicleLiveryFlag) != 0 ? ReadBinding( data, dictionaries, out _ ) : default;
				bool hasPalette = (sectionFlags & ModelRenderPacket.WeaponPaletteFlag) != 0;
				var palette = hasPalette ? ReadBinding( data, dictionaries, out _ ) : default;
				float paletteRow = hasPalette ? data.ReadSingle() : 0f;
				bool hasDetail = ModelRenderPacket.HasSurfaceDetail( effect );
				var detailNormal = hasDetail ? ReadBinding( data, dictionaries, out _ ) : default;
				var detailSettings = hasDetail ? new Vector4( data.Vector(), data.ReadSingle() ) : default;
				bool vehiclePaint = (sectionFlags & ModelRenderPacket.VehiclePaintFlag) != 0;
				bool hasDirt = ModelRenderPacket.HasVehicleDirt( sectionFlags, effect );
				var dirt = hasDirt ? ReadBinding( data, dictionaries, out _ ) : default;
				var dirtColor = hasDirt ? new Vector4( data.Vector(), data.ReadSingle() ) : default;
				float specFalloff = 0;
				float gtaFresnel = -1f;
				Vector4? paintWideSpecular = null;
				Vector4 paintSpecularSettings = default;
				Vector4 specResponse = default;
				TextureBinding specular = default;
				if ( (sectionFlags & 0x200) != 0 )
				{
					specFalloff = data.ReadSingle();
					specResponse = new Vector4( data.Vector(), data.ReadSingle() );
					if ( vehiclePaint || ModelRenderPacket.HasTrimFresnel( effect ) ) gtaFresnel = data.ReadSingle();
					if ( (sectionFlags & ModelRenderPacket.VehiclePaintFlag) != 0 )
					{
						var wideSpecular = new Vector4( data.Vector(), data.ReadSingle() );
						if ( wideSpecular.w >= 0f ) paintWideSpecular = wideSpecular;
						paintSpecularSettings = new Vector4( data.Vector(), data.ReadSingle() );
					}
					specular = ReadBinding( data, dictionaries, out _ );
				}
				bool overlay = bucket == 2 && panel == 0 && IsBuildingOverlay( effect );
				var key = new MaterialKey( sectionFlags, effect, preset, mask, color, normalMap, specular, specFalloff, specResponse, livery, palette, paletteRow,
					detailNormal, detailSettings, gtaFresnel, paintWideSpecular, paintSpecularSettings, dirt, dirtColor,
					HasStorefrontReflection( diffuseName ), terrainMaps );
				var material = GetMaterial( key, overlay, materials, paintSlots );
				bool applyVertexColor = overlay || terrain || vehiclePaint || effect is ModelRenderPacket.VehicleLamp or ModelRenderPacket.VehicleTireEmissive ||
					ModelRenderPacket.IsVehicleMesh( effect ) || ModelRenderPacket.IsVehicleEmissive( effect );
				var vertices = ReadVertices( data, count, ModelRenderPacket.HasVertexColor( sectionFlags, effect ), applyVertexColor,
					(sectionFlags & ModelRenderPacket.VehicleSecondaryUvFlags) != 0, (sectionFlags & ModelRenderPacket.VehicleAlternatePaintUvFlag) != 0 );
				var indices = new int[data.ReadInt32()];
				var sourceIndices = MemoryMarshal.Cast<byte, ushort>( ReadBlock( data, checked(indices.Length * 2) ) );
				for ( int i = 0; i < indices.Length; i++ ) indices[i] = sourceIndices[i];
				var skin = (sectionFlags & ManagedReader.ModelRenderPacket.VehicleSkinFlag) != 0 ? ReadBlock( data, checked(count * 12) ) : default;
				if ( !skin.IsEmpty ) overlay = false;
				if ( !overlay || material != overlayMaterial ) FlushOverlay();
				if ( overlay )
				{
					if ( overlayVertices.Count == 0 )
					{
						firstOverlaySection = section;
						overlayDescription = $"{OverlayName( effect )} | {diffuseName}";
					}
					overlayMaterial = material;
					int offset = overlayVertices.Count;
					overlayVertices.AddRange( vertices );
					foreach ( int index in indices ) overlayIndices.Add( offset + index );
				}
				else if ( extraMask == 0 )
				{
					var bounds = AddMesh( builder, material, vertices, indices, meshLod <= 0, lod: meshLod, skin: skin, groupMask: panel > 0 ? commonMask << (panel * 2 - 1) : commonMask );
					if ( meshLod == 0 && ModelRenderPacket.IsWorldEmissive( effect ) && detailSettings.x > 0 )
						(emitters ??= new()).Add( new( bounds.Center, detailSettings.x ) );
				}
				else
				{
					for ( uint remaining = extraMask; remaining != 0; remaining &= remaining - 1 )
					{
						uint choice = remaining & (0u - remaining);
						AddMesh( builder, material, vertices, indices, meshLod <= 0 && choice == 1,
							name: $"extra_{choice}", lod: meshLod, skin: skin, groupMask: choice );
					}
				}
				section++;
			}
			FlushOverlay();
			if ( highestLod > 0 && (UsesWorldDistanceLods || entry.Kind is Kind.VehicleBody or Kind.VehicleWheel) )
			{
				for ( int lod = highestLod + 1; lod < 8; lod++ )
					builder.WithLodDistance( lod, float.MaxValue );
			}
		}
		var model = FinishModel( builder, data, paintSlots, data.BaseStream.Length );
		if ( emitters is not null && model is { IsValid: true, IsError: false } )
			InteriorRooms.Emitters.AddOrUpdate( model, emitters );
		return model;
	}

	Material GetMaterial( MaterialKey key, bool overlay, Dictionary<MaterialKey, Material> materials, List<(Material Material, MaterialKey Key)> paintSlots )
	{
		var (sectionFlags, effect, preset, mask, color, normalMap, specular, specFalloff, specResponse, livery, palette, paletteRow, detailNormal, detailSettings, gtaFresnel, paintWideSpecular, paintSpecularSettings, dirt, dirtColor, storefrontReflection, terrainMaps) = key;
		int bucket = sectionFlags & 7;
		bool terrain = ModelRenderPacket.IsTerrain( effect );
		bool shared = !overlay && !terrain && entry.Kind is (Kind.Model or Kind.DictionaryModel) && color.Embedded is not { Length: > 0 } && normalMap.Embedded is not { Length: > 0 } && specular.Embedded is not { Length: > 0 } && palette.Embedded is not { Length: > 0 } && detailNormal.Embedded is not { Length: > 0 } && dirt.Embedded is not { Length: > 0 };
		bool local = materials.TryGetValue( key, out var material );
		if ( !local && shared && Host.SharedMaterials.TryGetValue( key, out var weak ) && weak.TryGetTarget( out material ) && material.IsValid() )
		{
			materials[key] = material;
			if ( !overlay )
			{
				TrackSharedSurface( color, material, "g_tColor" );
				TrackSharedSurface( normalMap, material, "g_tNormal" );
				TrackSharedSurface( specular, material, "g_tSpecular" );
				TrackSharedSurface( palette, material, "g_tWeaponPalette" );
				TrackSharedSurface( dirt, material, "g_tTrimDirt" );
			}
		}
		else if ( !local )
		{
			if ( terrain )
			{
				material = Material.FromShader( "shaders/gtav_terrain.shader" ).CreateCopy( $"gtav/terrain/{entry.Name}_{materials.Count}.vmat" );
				var flatNormal = Host.FlatNormal;
				material.Set( "g_tNormal0", flatNormal );
				if ( terrainMaps.Color1.IsBound ) material.Set( "g_tNormal1", flatNormal );
				if ( terrainMaps.Color2.IsBound ) material.Set( "g_tNormal2", flatNormal );
				if ( terrainMaps.Color3.IsBound ) material.Set( "g_tNormal3", flatNormal );
				material.Set( "g_vTerrainLayers", new Vector4( terrainMaps.Color1.IsBound ? 1 : 0, terrainMaps.Color2.IsBound ? 1 : 0,
					terrainMaps.Color3.IsBound ? 1 : 0, terrainMaps.Lookup.IsBound ? 1 : 0 ) );
				material.Set( "g_flUseTerrainColorMap", ModelRenderPacket.UsesTerrainColorMap( effect ) ? 1f : 0f );
				material.Set( "g_flTerrainSpecular", float.IsFinite( specResponse.w ) ? Math.Clamp( specResponse.w, 0f, 1f ) : 0f );
				material.Set( "g_flTerrainFalloff", float.IsFinite( specFalloff ) ? Math.Clamp( specFalloff, 0f, 2048f ) : 0f );
				ApplySurface( color, material, "g_tColor0" );
				ApplySurface( normalMap, material, "g_tNormal0" );
				ApplySurface( terrainMaps.Color1, material, "g_tColor1" );
				ApplySurface( terrainMaps.Color2, material, "g_tColor2" );
				ApplySurface( terrainMaps.Color3, material, "g_tColor3" );
				ApplySurface( terrainMaps.Normal1, material, "g_tNormal1" );
				ApplySurface( terrainMaps.Normal2, material, "g_tNormal2" );
				ApplySurface( terrainMaps.Normal3, material, "g_tNormal3" );
				ApplySurface( terrainMaps.Lookup, material, "g_tLookup" );
			}
			else if ( ModelRenderPacket.IsRiverSurface( effect ) )
			{
				material = Material.Load( "materials/water/water_canal.vmat" );
			}
#if !GTAV_STOCK_ENGINE
			else if ( overlay && effect == 0xe05f1a42 )
			{
				material = Material.Load( "materials/default/white.vmat" ).CreateCopy( $"gtav/decal/{preset:x8}" );
				material.SetFeature( "F_ALPHA_TEST", 1 );
				material.Set( "g_vColorTint", new Vector4( mask.x, mask.y, mask.z, 1 ) );
				material.Set( "g_tColor", Texture.Transparent );
				if ( color.Embedded is { Length: > 0 } )
				{
					if ( deferDecals ) Host.DeferEmbeddedDecal( color.Embedded, Path, material, true, lettering: true );
					else BindEmbeddedTexture( color.Embedded, Path, material, "g_tColor", lettering: true );
				}
				else if ( color.Path is not null && Host.GetByPath( color.Path ) is AssetLoader atlas )
				{
					BindOverlayTexture( atlas, material, true, lettering: true );
				}
			}
#endif
			else if ( overlay && effect == NormalOnlyDecal )
			{
				material = Material.FromShader( "shaders/gtav_normal_decal.shader" ).CreateCopy( $"gtav/decal/{preset:x8}" );
				ApplyOverlay( normalMap, material, false );
			}
			else if ( overlay )
			{
				material = Material.FromShader( "shaders/gtav_building_decal.shader" ).CreateCopy( $"gtav/decal/{preset:x8}" );
				material.SetFeature( "F_TRANSLUCENT", 1 );
				material.Set( "g_vDecalMask", mask );
				material.Set( "g_flDecalMode", effect switch { 0xd94d6305 => 1f, 0xae556d0e => 2f, 0xe05f1a42 => 3f, _ => 0f } );
				material.Set( "g_flHasNormal", 0f );
				material.Set( "g_flColorReady", 0f );
				if ( (sectionFlags & MissingDecalColor) != 0 ) material.Set( "g_flUseDecalVertexTint", 0f );
				ApplyOverlay( color, material, true );
				ApplyOverlay( normalMap, material, false );
			}
			else if ( ModelRenderPacket.IsVehicleGlass( effect ) )
			{
				material = Material.FromShader( "shaders/gtav_vehicle_glass.shader" ).CreateCopy( $"gtav/glass/{entry.Name}_{materials.Count}.vmat" );
				if ( specFalloff == ModelRenderPacket.GlassTintPayload )
					material.Set( "g_vGtaGlassTint", specResponse );
				material.Set( "g_tColor", Texture.Transparent );
				material.Set( "g_flInnerGlass", ModelRenderPacket.IsVehicleInnerGlass( effect ) ? 1f : 0f );
				ApplySurface( color, material, "g_tColor" );
				if ( specular.IsBound )
				{
					material.Set( "g_bGlassSpecularMap", 1 );
					material.Set( "g_tSpecular", Texture.White );
					ApplySurface( specular, material, "g_tSpecular" );
				}
				if ( dirt.IsBound && (sectionFlags & ModelRenderPacket.VehicleAuxiliaryUvFlag) != 0 )
				{
					material.Set( "g_bGlassDirtMap", 1 );
					material.Set( "g_vGlassDirtColor", dirtColor );
					material.Set( "g_tGlassDirt", Texture.Transparent );
					ApplySurface( dirt, material, "g_tGlassDirt" );
				}
			}
			else if ( (sectionFlags & ManagedReader.ModelRenderPacket.VehiclePaintFlag) != 0 && entry.Kind is Kind.VehicleBody or Kind.Fragment )
			{
				var paintVariant = ManagedReader.VehiclePaintVariant.Find( effect );
				material = Material.FromShader( "shaders/gtav_vehicle_paint.shader" ).CreateCopy( $"gtav/vehicle/{entry.Name}_{materials.Count}.vmat" );
				material.Set( "g_flModelTintAmount", IsPrimaryPaint( key ) ? 1f : 0f );
				bool hasSecondaryUv = (sectionFlags & ModelRenderPacket.VehicleAuxiliaryUvFlag) != 0;
				material.Set( "g_flSpecularUv1", paintVariant.SpecularUv1 && hasSecondaryUv ? 1f : 0f );
				if ( dirt.IsBound && (!paintVariant.DirtUsesAuxiliaryUv || hasSecondaryUv) )
				{
					material.Set( "g_bPaintDirtMap", 1 );
					material.Set( "g_flPaintDirtUv1", paintVariant.DirtUsesAuxiliaryUv ? 1f : 0f );
					material.Set( "g_vPaintDirtColor", dirtColor );
					material.Set( "g_tPaintDirt", Texture.Transparent );
					ApplySurface( dirt, material, "g_tPaintDirt" );
				}
				material.Set( "g_flAlternatePaintUv", (sectionFlags & ModelRenderPacket.VehicleAlternatePaintUvFlag) != 0 ? 1f : 0f );
				material.Set( "g_bPaintNormalMap", normalMap.IsBound ? 1 : 0 );
				material.Set( "g_bPaintLivery", livery.IsBound ? 1 : 0 );
				if ( livery.IsBound && paintVariant.Family == 8 && hasSecondaryUv && (sectionFlags & ModelRenderPacket.VehicleAlternatePaintUvFlag) != 0 )
					material.Set( "g_bPaintLiveryUsesAlternateUv", 1 );
				material.Set( "g_bPaintMapPrimarySpecular", paintVariant.MapPrimarySpecular && specular.IsBound ? 1 : 0 );
				material.Set( "g_bPaintTintOpaqueLivery", paintVariant.ThirdLayer ? 1 : 0 );
				material.Set( "g_bPaintOverlayNormal", paintVariant.OverlayNormal && detailNormal.IsBound ? 1 : 0 );
				material.Set( "g_bPaintDirtNormal", paintVariant.DirtNormal && detailNormal.IsBound ? 1 : 0 );
				material.Set( "g_bPaintGtaWideLobe", paintVariant.Exists ? 1 : 0 );
				if ( paintVariant.Exists )
				{
					material.Set( "g_bPaintClearCoat", 0 );
					material.Set( "g_flPaintDiffuseUvScale", detailSettings.x );
					material.Set( "g_flPaintBumpiness", detailSettings.y );
					material.Set( "g_flPaintEmissiveMultiplier", detailSettings.z );
				}
				if ( detailNormal.IsBound )
				{
					material.Set( "g_tPaintOverlayNormal", Texture.Transparent );
					ApplySurface( detailNormal, material, "g_tPaintOverlayNormal" );
				}
				material.Set( "g_tNormal", Texture.Transparent );
				material.Set( "g_tLivery", Texture.Transparent );
				material.Set( "g_flSpecFalloff", specFalloff );
				material.Set( "g_vSpecResponse", specResponse );
				material.Set( "g_flGtaSpecularFresnel", gtaFresnel );
				material.Set( "g_flPaintPearlFalloff", paintSpecularSettings.x );
				material.Set( "g_flPaintPearlIntensity", paintSpecularSettings.y );
				material.Set( "g_flPaintSpecularUvScale", paintSpecularSettings.z );
				material.Set( "g_flPaintSpecularMipBias", paintSpecularSettings.w );
				if ( paintWideSpecular is { } wideSpecular )
					material.Set( "g_vGtaWideSpecular", wideSpecular );
				ApplySurface( color, material, "g_tColor" );
				ApplySurface( normalMap, material, "g_tNormal" );
				ApplySurface( specular, material, "g_tSpecular" );
				ApplySurface( livery, material, "g_tLivery" );
			}
#if GTAV_STOCK_ENGINE
			else if ( entry.Kind == Kind.VehicleWheel && ModelRenderPacket.IsVehicleTrim( effect ) )
			{
				material = Material.Load( "materials/default/white.vmat" ).CreateCopy( $"gtav/wheel/{entry.Name}_{materials.Count}.vmat" );
				material.Set( "g_vColorTint", new Vector4( 0.19f, 0.19f, 0.19f, 1f ) );
				if ( Host.FindTextureAsset( "vehshare", "vehicle_generic_tyrewallblack" ) is { } tire )
					ApplySurface( new TextureBinding( tire.Path, null ), material, "g_tColor" );
				else if ( color.IsBound )
					ApplySurface( color, material, "g_tColor" );
			}
#endif
			else if ( ModelRenderPacket.IsVehicleTrim( effect ) || ModelRenderPacket.IsVehicleInterior( effect ) )
			{
				material = Material.FromShader( "shaders/gtav_vehicle_trim.shader" ).CreateCopy( $"gtav/trim/{entry.Name}_{materials.Count}.vmat" );
				bool translucent = bucket == 1 || ModelRenderPacket.IsVehicleDecal( effect );
				material.SetFeature( "F_TRANSLUCENT", translucent ? 1 : 0 );
				material.SetFeature( "F_ALPHA_TEST", bucket == 3 ? 1 : 0 );
				material.Set( "g_flUseGtaMaps", 1f );
				material.Set( "g_flVehicleLamp", effect == ModelRenderPacket.VehicleLamp ? 1f : 0f );
				if ( ModelRenderPacket.IsVehicleEmissive( effect ) )
					material.Set( "g_flVehicleEmissiveMultiplier", detailSettings.x );
				material.Set( "g_flPackedTireSpecular", ModelRenderPacket.IsVehicleTire( effect ) ? 1f : ModelRenderPacket.IsVehicleMesh( effect ) ? 2f : 0f );
				if ( ModelRenderPacket.HasPackedWideSpecular( effect ) )
					material.Set( "g_vPackedWideSpecular", detailSettings );
				material.Set( "g_flSpecularFalloff", float.IsFinite( specFalloff ) ? Math.Clamp( specFalloff, 0f, 2048f ) : 100f );
				material.Set( "g_vSpecularResponse", specResponse );
				if ( gtaFresnel >= 0f ) material.Set( "g_flTrimFresnel", gtaFresnel );
				material.Set( "g_tColor", translucent || bucket == 3 ? Texture.Transparent : Texture.White );
				material.Set( "g_tNormal", Texture.Transparent );
				material.Set( "g_tSpecular", Texture.Black );
				ApplySurface( color, material, "g_tColor" );
				ApplySurface( normalMap, material, "g_tNormal" );
				ApplySurface( specular, material, "g_tSpecular" );
				if ( ModelRenderPacket.IsVehicleDetail( effect ) && detailNormal.IsBound &&
					(sectionFlags & ModelRenderPacket.VehicleAuxiliaryUvFlag) != 0 && (detailSettings.x > 0f || detailSettings.y > 0f) )
				{
					material.Set( "g_vTrimDetailSettings", detailSettings );
					material.Set( "g_tTrimDetailNormal", Texture.Transparent );
					ApplySurface( detailNormal, material, "g_tTrimDetailNormal" );
				}
				if ( dirt.IsBound && (sectionFlags & ModelRenderPacket.VehicleAuxiliaryUvFlag) != 0 )
				{
					material.Set( "g_bTrimDirtMap", 1 );
					material.Set( "g_vTrimDirtColor", dirtColor );
					material.Set( "g_tTrimDirt", Texture.Transparent );
					ApplySurface( dirt, material, "g_tTrimDirt" );
				}
			}
			else if ( !ModelRenderPacket.IsCloth( effect ) && !ModelRenderPacket.IsWorldEmissive( effect ) &&
				((sectionFlags & 0x200) != 0 || palette.Path is not null || palette.Embedded is { Length: > 0 }) )
			{
				material = Material.FromShader( "shaders/gtav_world.shader" ).CreateCopy( $"gtav/world/{entry.Name}_{materials.Count}" );
				material.Set( "g_tNormal", Host.FlatNormal );
				if ( storefrontReflection && specular.IsBound )
					material.Set( "g_flRoughnessScaleFactor", 0.22f );
				if ( bucket == 1 && effect == ModelRenderPacket.WeaponNormalSpecAlpha )
				{
					material.SetFeature( "F_TRANSLUCENT", 1 );
					material.Set( "g_tColor", Texture.Transparent );
				}
				material.Set( "g_flSpecFalloff", float.IsFinite( specFalloff ) ? Math.Clamp( specFalloff, 0f, 2048f ) : 100f );
				ApplySurface( color, material, "g_tColor" );
				ApplySurface( normalMap, material, "g_tNormal" );
				material.Set( "g_vSpecResponse", specResponse );
				if ( palette.Path is not null || palette.Embedded is { Length: > 0 } )
				{
					material.Set( "g_flWeaponPalette", 1f );
					material.Set( "g_flPaletteRow", float.IsFinite( paletteRow ) ? Math.Clamp( paletteRow, 0f, 1f ) : 0f );
					material.Set( "g_tWeaponPalette", Texture.White );
					ApplySurface( palette, material, "g_tWeaponPalette" );
				}
				material.Set( "g_flPackedWeaponSpecular", ManagedReader.DrawableAsset.UsesPackedWeaponSpecular( effect ) ? 1f : 0f );
				if ( (detailNormal.Path is not null || detailNormal.Embedded is { Length: > 0 }) && detailSettings.x > 0f && detailSettings.y > 0f )
				{
					material.Set( "g_vWeaponDetailSettings", detailSettings );
					ApplySurface( detailNormal, material, "g_tWeaponDetailNormal" );
				}
				ApplySurface( specular, material, "g_tSpecular" );
			}
			else
			{
				material = Material.Load( "materials/default/white.vmat" ).CreateCopy( $"gtav/materials/{entry.Name}_{materials.Count}.vmat" );
				if ( entry.Kind == Kind.VehicleBody )
				{
					material.Shader = Shader.Load( "shaders/gtav_vehicle_trim.shader" );
					material.Set( "g_flModelTintAmount", 0f );
				}
				if ( bucket == 3 ) material.SetFeature( "F_ALPHA_TEST", 1 );
				if ( bucket is 1 or 2 ) material.SetFeature( "F_TRANSLUCENT", 1 );
				if ( effect == ModelRenderPacket.WeaponEmissiveAlpha || ModelRenderPacket.IsWorldEmissive( effect ) )
				{
					material.SetFeature( "F_SELF_ILLUM", 1 );
					material.Set( "g_tSelfIllumMask", Texture.White );
					if ( ModelRenderPacket.IsWorldEmissive( effect ) )
					{
						material.Set( "g_flSelfIllumScale", detailSettings.x );
						material.Set( "g_flSelfIllumBrightness", MathF.Log2( MathF.Max( 1f, detailSettings.x ) ) );
					}
				}
				if ( bucket is 1 or 2 or 3 && color.Path is not null )
					material.Set( "g_tColor", Texture.Transparent );
				ApplySurface( color, material, "g_tColor" );
				ApplySurface( normalMap, material, "g_tNormal" );
			}
			if ( ModelRenderPacket.IsCloth( effect ) )
				material.SetFeature( "F_RENDER_BACKFACES", 1 );
			if ( shared ) Host.SharedMaterials[key] = new( material );
			if ( effect == 0x7C98D207 && entry.Kind == Kind.VehicleBody ) material.Attributes.Set( "GtaWindowTint", 1 );
			if ( effect == 0x8A7A2BEF && entry.Kind == Kind.VehicleBody ) material.Attributes.Set( "GtaPlate", 1 );
			if ( effect == ModelRenderPacket.VehicleTire && color.Path?.Contains( "/vehicle_generic_smallspecmap", StringComparison.OrdinalIgnoreCase ) == true )
			{
				material.Attributes.Set( "GtaWheelPaint", 1 );
				material.Set( "g_bWheelPaint", 1 );
			}
			materials[key] = material;
			paintSlots?.Add( (material, key) );
		}
		if ( !local && overlay && deferDecals && Host.HasDeferredDecals( material ) )
			(deferredDecalMaterials ??= new()).Add( new( material ) );
		return material;
	}

	Model FinishModel( ModelBuilder builder, BinaryReader data, List<(Material Material, MaterialKey Key)> paintSlots, long retainedBytes )
	{
		if ( visualOnly ) return builder.Create();

		ReadCollision( data, builder );
		var foliage = ReadFoliage( data );
		if ( entry.Kind == Kind.VehicleWheel ) AddWheelPaints( builder, paintSlots );
		if ( entry.Kind == Kind.VehicleBody )
		{
			using var stage = new StreamMeasurements.Stage( "vehicle.material_groups", Path );
			var appearance = Host.ReadVehicleAppearance();
			string name = entry.Name.Split( '/' )[1];
			var combinations = appearance.Combinations( ManagedReader.ArchiveIndex.HashName( name ) );
			ApplyFactoryPaint( paintSlots, appearance, combinations, name );
			var graphics = VehicleGraphics( paintSlots );
			string factoryRamp = combinations.Length > 0 ? PearlRampPath( appearance, combinations[0] ) : null;
			bool hasOriginalPaint = data.BaseStream.Position < data.BaseStream.Length && AddVehiclePaints( builder, data, paintSlots, graphics, factoryRamp, appearance );
			AddAmbientPaints( builder, paintSlots, hasOriginalPaint, graphics );
		}
		if ( entry.Kind == Kind.Fragment )
		{
			AddAmbientPaints( builder, paintSlots );
			var count = data.ReadInt32();
			var pieces = new System.Collections.Generic.List<ModelBreakPiece>( count );
			for ( int i = 0; i < count; i++ )
			{
				uint id = data.ReadUInt32();
				var piece = new ModelBreakPiece
				{
					PieceName = data.Text(),
					Model = $"mount://{Host.Ident}/models/{entry.Name}/gibs/{id}.vmdl",
					CollisionTags = "",
					RandomSpawnChance = 1f,
					IsEssential = true
				};
				if ( Host.GetByPath( piece.Model ) is null ) continue;
				pieces.Add( piece );
			}
			if ( pieces.Count > 0 ) builder.WithData( pieces.ToArray() );
		}
		if ( entry.Kind is Kind.Fragment or Kind.Model or Kind.DictionaryModel )
			ReadObjectProperties( data, builder );
		else if ( entry.Kind == Kind.FragmentGroup )
			ApplyMass( builder, data.ReadSingle() );
		Model model;
		using ( new StreamMeasurements.Stage( "model_builder.create", Path ) )
			model = builder.Create();
#if GTAV_STOCK_ENGINE
		if ( entry.Kind == Kind.VehicleWheel && model is { IsValid: true, IsError: false } )
			wheelMaterials.AddOrUpdate( model, paintSlots.Select( slot => slot.Material ).ToArray() );
#endif
		foliage?.Store( model );
		preparedModel = new( model );
		if ( UseWeakResourceCache ) Retain( model, retainedBytes );
		return model;
	}

#if GTAV_STOCK_ENGINE
	static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Model, Material[]> wheelMaterials = new();
#endif

	bool AddVehiclePaints( ModelBuilder builder, BinaryReader data, List<(Material Material, MaterialKey Key)> slots,
		(string Id, string Path, string Prefix)[] graphics, string pearlRamp, ManagedReader.VehicleAppearance appearance )
	{
		int count = data.ReadInt32();
		static float Linear( float s ) => s <= 0.04045f ? s / 12.92f : MathF.Pow( (s + 0.055f) / 1.055f, 2.4f );
		if ( count == 0 || !slots.Any( x => IsPrimaryPaint( x.Key ) ) ) return false;
		AddPaintAndGraphicsGroup( builder, "Original", slots, () => slots.Select( slot => slot.Material ).ToArray(), graphics, pearlRamp );

		for ( int i = 0; i < count; i++ )
		{
			string finish = data.Text(), label = data.Text();
			uint rgb = data.ReadUInt32();
			int colorIndex = data.ReadInt32();
			var metallic = appearance.MetallicFinish( colorIndex );
			var text = System.Globalization.CultureInfo.InvariantCulture.TextInfo;
			var name = text.ToTitleCase( finish + " / " + label.Replace( '_', ' ' ).ToLowerInvariant() );
			int variant = i;
			AddPaintAndGraphicsGroup( builder, name, slots, () =>
			{
				var materials = new Material[slots.Count];
				for ( int j = 0; j < slots.Count; j++ )
				{
					var (material, key) = slots[j];
					if ( IsPrimaryPaint( key ) )
					{
						material = material.CreateCopy( $"gtav/paint/{entry.Name}/{variant}_{j}.vmat" );
						BindPendingPaintTexture( key.Color, material, "g_tColor" );
						BindPendingPaintTexture( key.Normal, material, "g_tNormal" );
						BindPendingPaintTexture( key.DetailNormal, material, "g_tPaintOverlayNormal" );
						BindPendingPaintTexture( key.Dirt, material, "g_tPaintDirt" );
						BindPendingPaintTexture( key.Specular, material, "g_tSpecular" );
						BindPendingPaintTexture( key.Livery, material, "g_tLivery" );
						BindPearlRamp( material, pearlRamp );
						BindPaintRamp( material, finish == "chrome" ? null : PaintRampPath( appearance.DiffuseRamp( colorIndex ) ), "g_bPaintDiffuseRamp", "g_tPaintDiffuseRamp" );
						var color = Color.FromBytes( (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb );
						var tint = finish == "chrome" && (rgb & 0xffffff) == 0
							? new Vector4( 0.55f, 0.55f, 0.55f, 1 )
							: new Vector4( Linear( color.r ), Linear( color.g ), Linear( color.b ), 1 );
						material.Set( "g_vColorTint", tint );
						ApplyMetallicFinish( material, key, metallic );
						material.Set( "g_flMetalness", finish switch { "chrome" => 1f, "metals" => 0.9f, "metallic" => 0.55f, _ => 0f } );
						material.Set( "g_flRoughnessScaleFactor", metallic.HasValue
							? 1f : finish switch { "chrome" => 0.35f, "matte" => 2f, _ => 1f } );
					}
					materials[j] = material;
				}
				return materials;
			}, graphics, pearlRamp, finish == "chrome" && (rgb & 0xffffff) == 0 ? new Color( 0.767f, 0.767f, 0.767f ) : Color.FromRgb( rgb ) );
		}
		return true;
	}

	void BindPendingPaintTexture( TextureBinding binding, Material material, string parameter )
	{
		if ( binding.Path is not null && Host.GetByPath( binding.Path ) is AssetLoader asset && !asset.TextureReady )
			ApplySurface( binding, material, parameter );
	}

	static void ApplyMass( ModelBuilder builder, float mass )
	{
		if ( float.IsFinite( mass ) && mass >= 0 ) builder.WithMass( mass );
	}

	void ReadObjectProperties( BinaryReader data, ModelBuilder builder )
	{
		float mass = data.ReadSingle();
		bool chair = ChairArchetypes.IsChair( entry.Name );
		ApplyMass( builder, chair && float.IsFinite( mass ) ? Math.Max( mass, ChairArchetypes.MinimumMass ) : mass );
		bool isObject = data.ReadBoolean();
		if ( !isObject && entry.Kind != Kind.Fragment ) return;
		var name = System.IO.Path.GetFileName( entry.Name );
		var archetype = Host.GetByPath( $"mount://{Host.Ident}/archetypes/{name}.prefab" ) as ArchetypeLoader;
		var extensions = archetype?.Extensions ?? [];
		bool explosive = entry.Kind == Kind.Fragment && extensions.Contains( DestroyExplosion.Instance );
		if ( isObject || explosive )
		{
			var material = data.BaseStream.Position < data.BaseStream.Length ? data.Text() : "";
			builder.WithData( new ModelPropData { Explosive = explosive, Health = ArchetypePhysics.ObjectHealth,
#if !GTAV_STOCK_ENGINE
				DestructionSurface = DestructionSurface( material ),
#endif
#if !GTAV_STOCK_ENGINE
				DestructionProfile = $"effects/gtav/props/{name}.propfx",
#endif
#if !GTAV_STOCK_ENGINE
				DestructionCues = DestructionMappings.Resolve( extensions ),
#endif
				ImpactDamage = chair && mass > 0 ? mass / 10f : -1f } );
		}
	}

	static string DestructionSurface( string material )
	{
		var name = material.Split( '_', 2 )[0].ToLowerInvariant() switch
		{
			"glass" or "perspex" => "glass",
			"metal" or "chainlink" => "metal",
			"wood" or "tree" => "wood",
			"plastic" => "plastic",
			"rubber" => "rubber",
			"fabric" or "cloth" or "carpet" or "leather" => "fabric",
			"cardboard" or "paper" => "cardboard",
			"ceramic" or "porcelain" => "ceramic",
			"dirt" or "mud" or "sand" or "gravel" => "dirt",
			_ => "default"
		};
		return $"surfaces/{name}.surface";
	}

	bool IsBuildingOverlay( uint effect ) => entry.Kind is (Kind.Model or Kind.DictionaryModel) &&
		OverlayName( effect ) is not null && !WeaponPrefab.IsWeaponModel( entry.Name );

	static string OverlayName( uint effect ) => effect switch
	{
		NormalOnlyDecal => "decal_normal_only",
		0xe05f1a42 => "distance_map",
		0xf08729d4 => "decal",
		0x37c6e600 => "decal_glue",
		0x1510ebe7 => "normal_decal",
		0x1c1c2570 => "normal_spec_decal",
		0xd94d6305 => "decal_dirt",
		0xae556d0e => "decal_amb_only",
		_ => null
	};
	static readonly RawVertexField[] VehicleVertexLayout =
	[
		new( "position", 0, 0, ColorFormat.COLOR_FORMAT_R32G32B32_FLOAT ),
		new( "normal", 0, 12, ColorFormat.COLOR_FORMAT_R32G32B32_FLOAT ),
		new( "tangent", 0, 24, ColorFormat.COLOR_FORMAT_R32G32B32A32_FLOAT ),
		new( "texcoord", 0, 40, ColorFormat.COLOR_FORMAT_R32G32B32A32_FLOAT ),
		new( "color", 0, 56, ColorFormat.COLOR_FORMAT_R8G8B8A8_UNORM ),
		new( "texcoord", 1, 60, ColorFormat.COLOR_FORMAT_R32G32_FLOAT ),
		new( "blendweight", 0, 68, ColorFormat.COLOR_FORMAT_R8G8B8A8_UNORM ),
		new( "blendindices", 0, 72, ColorFormat.COLOR_FORMAT_R16G16B16A16_UINT )
	];

	static string[] ReadModelDictionaries( BinaryReader data, out string group, out int choices )
	{
		int count = data.ReadInt32();
		var dictionaries = new string[count < 0 ? ~count : count];
		for ( int i = 0; i < dictionaries.Length; i++ ) dictionaries[i] = data.Text();
		group = count < 0 ? data.Text() : null;
		choices = count < 0 ? data.ReadInt32() : 0;
		return dictionaries;
	}

	static BBox AddMesh( ModelBuilder builder, Material material, Span<Vertex> vertices, Span<int> indices, bool trace, string name = "mesh", int lod = -1, ReadOnlySpan<byte> skin = default, uint groupMask = 0 )
	{
		BBox bounds = vertices.IsEmpty ? default : new( vertices[0].Position, vertices[0].Position );
		var positions = trace ? GC.AllocateUninitializedArray<Vector3>( vertices.Length ) : null;
		for ( int i = 0; i < vertices.Length; i++ )
		{
			var position = vertices[i].Position;
			bounds = bounds.AddPoint( position );
			if ( trace ) positions[i] = position;
		}
		if ( trace ) builder.AddTraceMesh( positions.AsSpan(), indices );
		var mesh = new Mesh( name, material ) { Bounds = bounds };
		if ( skin.IsEmpty ) mesh.CreateVertexBuffer( vertices.Length, vertices );
		else
		{
			const int stride = 80;
			var data = new byte[checked(vertices.Length * stride)];
			for ( int i = 0; i < vertices.Length; i++ )
			{
				var row = data.AsSpan( i * stride, stride );
				ref var v = ref vertices[i];
				MemoryMarshal.Write( row, in v.Position );
				MemoryMarshal.Write( row[12..], in v.Normal );
				MemoryMarshal.Write( row[24..], in v.Tangent );
				MemoryMarshal.Write( row[40..], in v.TexCoord0 );
				MemoryMarshal.Write( row[56..], in v.Color );
				var secondaryUv = new Vector2( v.TexCoord1.x, v.TexCoord1.y );
				MemoryMarshal.Write( row[60..], in secondaryUv );
				skin.Slice( i * 12, 12 ).CopyTo( row[68..] );
			}
			mesh.CreateRawVertexBuffer( stride, vertices.Length, data, VehicleVertexLayout );
		}
		mesh.CreateIndexBuffer( indices.Length, indices );
		if ( groupMask != 0 ) builder.AddMeshWithGroupMask( mesh, lod, groupMask );
		else if ( lod < 0 ) builder.AddMesh( mesh );
		else builder.AddMesh( mesh, lod );
		return bounds;
	}

	static bool HasStorefrontReflection( string diffuse ) =>
		string.Equals( diffuse, "DT1_18_RSN_CMK_TP_034", StringComparison.OrdinalIgnoreCase ) ||
		string.Equals( diffuse, "DT1_18_RSN_CMK_TPwindow01", StringComparison.OrdinalIgnoreCase );

	internal readonly record struct MaterialKey( int Flags, uint Effect, uint Preset, Vector4 Mask, TextureBinding Color, TextureBinding Normal, TextureBinding Specular,
		float SpecFalloff, Vector4 SpecResponse, TextureBinding Livery = default, TextureBinding Palette = default, float PaletteRow = 0,
		TextureBinding DetailNormal = default, Vector4 DetailSettings = default, float GtaFresnel = -1f, Vector4? PaintWideSpecular = null,
		Vector4 PaintSpecularSettings = default, TextureBinding Dirt = default, Vector4 DirtColor = default, bool StorefrontReflection = false, TerrainBindings Terrain = default );

	internal readonly record struct TerrainBindings( TextureBinding Color1, TextureBinding Color2, TextureBinding Color3,
		TextureBinding Normal1, TextureBinding Normal2, TextureBinding Normal3, TextureBinding Lookup );

	void ApplyOverlay( TextureBinding binding, Material material, bool color )
	{
		string parameter = color ? "g_tColor" : "g_tNormal";
		if ( binding.Embedded is { Length: > 0 } )
		{
			if ( deferDecals ) Host.DeferEmbeddedDecal( binding.Embedded, Path, material, color, lettering: false );
			else BindEmbeddedTexture( binding.Embedded, Path, material, parameter, color ? "g_flColorReady" : "g_flHasNormal" );
			return;
		}
		if ( binding.Path is not null && Host.GetByPath( binding.Path ) is AssetLoader asset )
		{
			if ( deferDecals || asset.FullTexture is not { } texture )
			{
				BindOverlayTexture( asset, material, color );
				return;
			}
			material.Set( parameter, texture );
		}
		else binding.Apply( material, parameter, Path );
		if ( binding.Path is not null || binding.Embedded is { Length: > 0 } )
			material.Set( color ? "g_flColorReady" : "g_flHasNormal", 1f );
	}

	internal readonly record struct TextureBinding( string Path, byte[] Embedded )
	{
		internal bool IsBound => Path is not null || Embedded is { Length: > 0 };

		public bool Equals( TextureBinding other ) =>
			Path == other.Path && Embedded.AsSpan().SequenceEqual( other.Embedded );

		public override int GetHashCode()
		{
			var hash = new HashCode();
			hash.Add( Path );
			hash.AddBytes( Embedded );
			return hash.ToHashCode();
		}

		internal void Apply( Material material, string parameter, string ownerPath )
		{
			if ( Embedded is { Length: > 0 } ) material.Set( parameter, StreamMeasurements.FromDds( Embedded, ownerPath ) );
			else if ( Path is not null ) material.Set( parameter, Texture.Load( Path ) );
		}
	}

	static ReadOnlySpan<byte> ReadBlock( BinaryReader data, int size )
	{
		if ( data.BaseStream is MemoryStream stream && stream.TryGetBuffer( out var buffer ) )
		{
			int start = checked((int)stream.Position);
			if ( size > stream.Length - start ) throw new EndOfStreamException();
			var block = buffer.AsSpan( start, size );
			stream.Position += size;
			return block;
		}
		var bytes = data.ReadBytes( size );
		if ( bytes.Length != size ) throw new EndOfStreamException();
		return bytes;
	}

	static int VertexStride( bool hasTint, bool hasSecondaryUv, bool hasPaintUv ) => 48 + (hasTint ? 4 : 0) + (hasSecondaryUv ? 8 : 0) + (hasPaintUv ? 8 : 0);

	static Vertex[] ReadVertices( BinaryReader data, int count, bool hasTint, bool applyTint, bool hasSecondaryUv, bool hasPaintUv )
	{
		int stride = VertexStride( hasTint, hasSecondaryUv, hasPaintUv );
		var block = ReadBlock( data, checked(count * stride) );
		var vertices = new Vertex[count];
		for ( int i = 0; i < vertices.Length; i++ )
		{
			var record = block.Slice( i * stride, stride );
			var f = MemoryMarshal.Cast<byte, float>( record );
			var normal = new Vector3( f[3], f[4], f[5] ).Normal;
			var tangent = new Vector3( f[8], f[9], f[10] );
			if ( tangent.LengthSquared < 0.000001f )
				tangent = Vector3.Cross( MathF.Abs( normal.z ) < 0.9f ? Vector3.Up : Vector3.Forward, normal );
			vertices[i] = new Vertex( new Vector3( f[0], f[1], f[2] ) * PacketReader.UnitsPerMetre )
			{
				Normal = normal,
				TexCoord0 = new Vector4( f[6], f[7], 0, 0 ),
				Tangent = new Vector4( tangent.Normal, f[11] < 0 ? -1 : 1 )
			};
			if ( hasTint ) vertices[i].TexCoord1 = new Vector4( record[49] / 255f, 0, 0, 0 );
			if ( hasSecondaryUv )
			{
				int uvOffset = hasTint ? 13 : 12;
				vertices[i].TexCoord1 = new Vector4( f[uvOffset], f[uvOffset + 1], 0, 0 );
			}
			if ( applyTint ) vertices[i].Color = new Color32( MemoryMarshal.Read<uint>( record[48..] ) );
			if ( hasPaintUv ) vertices[i].TexCoord0 = new Vector4( f[6], f[7], f[^2], f[^1] );
		}
		return vertices;
	}

	TextureBinding ReadBinding( BinaryReader data, string[] dictionaries, out string name )
	{
		name = data.Text();
		var embedded = data.ReadBytes( data.ReadInt32() );
		if ( embedded.Length > 0 ) return new( null, embedded );

		foreach ( var dictionary in dictionaries )
		{
			if ( Host.FindTextureAsset( dictionary, name ) is not { } texture ) continue;
			return new( texture.Path, null );
		}
		return default;
	}
}
