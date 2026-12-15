using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using static GtaV.ManagedReader.MetaResource;
using NumericsMatrix = System.Numerics.Matrix4x4;
using NumericsVector3 = System.Numerics.Vector3;
using NumericsVector4 = System.Numerics.Vector4;

namespace GtaV.ManagedReader;

internal sealed partial class DrawableAsset : IDisposable
{
	readonly RscResource resource;
	Action release;
	readonly bool enhanced;
	readonly ulong drawableRoot;
	readonly List<Section> sections = new();
	List<NumericsMatrix> transforms;

	internal readonly record struct Section( DrawableGeometry Geometry, Material Material, int Lod, float Distance,
		NumericsVector3 Min, NumericsVector3 Max, int Transform, int RigidBone, uint ExtraChoices = 0, byte Panel = 0 );
	internal readonly record struct Material( uint Name, uint Preset, int Bucket, Binding Diffuse, Binding Normal, Binding Specular,
		NumericsVector4 DecalMask, NumericsVector4 SpecularResponse, float SpecularFalloff, bool PrimaryPaint = false, bool VehiclePaint = false,
		Binding Livery = default, int PaintSlot = 0, Binding Palette = default, float PaletteRow = 0,
		Binding DetailNormal = default, NumericsVector4 DetailSettings = default, float GtaFresnel = -1f, NumericsVector4? PaintWideSpecular = null,
		NumericsVector4 PaintSpecularSettings = default, Binding Dirt = default, NumericsVector4 DirtColor = default, Binding[] Terrain = null );
	readonly record struct DrawOptions( bool AllLods, NumericsMatrix Placement, ulong Parent = 0, int Bone = -1, bool UseBonePose = false, bool VehicleBody = false, bool PreserveLodSlots = false, uint PanelVariant = 0, int ParentBone = -1 );
	internal readonly record struct Binding( string Name, EmbeddedTexture Embedded );
	internal readonly record struct EmbeddedTexture( TextureDds Header, RscResource Resource, ulong Address, int PayloadLength )
	{
		internal int Length => Resource is null ? 0 : Header.HeaderSize + PayloadLength;
		internal void CopyTo( Span<byte> destination )
		{
			Header.WriteHeader( destination );
			if ( PayloadLength != 0 ) Resource.At( Address, PayloadLength ).CopyTo( destination[Header.HeaderSize..] );
		}

		internal void Write( BinaryWriter writer )
		{
			writer.Write( Length );
			if ( Resource is null ) return;
			Span<byte> header = stackalloc byte[Header.HeaderSize];
			Header.WriteHeader( header );
			writer.Write( header );
			if ( PayloadLength != 0 ) writer.Write( Resource.At( Address, PayloadLength ) );
		}
	}

	const uint ShadowOnlyDecal = 0x56A60F25;
	const uint CutoutHard = 0x56A2AE25;

	static readonly uint Spec = ArchiveIndex.HashName( "spec" );
	static readonly uint NormalSpec = ArchiveIndex.HashName( "normal_spec" );

	internal static bool UsesPackedWeaponSpecular( uint effect ) => effect is
		0x2098AD32u or 0x5FF02C23u or 0x71A93F43u or 0x8676A645u or 0x9905A1EDu;
	static readonly uint DiffuseSampler = ArchiveIndex.HashName( "DiffuseSampler" );
	static readonly uint DiffuseSampler2 = ArchiveIndex.HashName( "DiffuseSampler2" );
	static readonly uint DiffuseTex2 = ArchiveIndex.HashName( "DiffuseTex2" );
	static readonly uint DiffuseSampler3 = ArchiveIndex.HashName( "DiffuseSampler3" );
	static readonly uint DiffuseTex3 = ArchiveIndex.HashName( "DiffuseTex3" );
	static readonly uint DistanceMapSampler = ArchiveIndex.HashName( "distanceMapSampler" );
	static readonly uint DiffuseLayer = ArchiveIndex.HashName( "TextureSampler_layer0" );
	static readonly uint BumpSampler = ArchiveIndex.HashName( "BumpSampler" );
	static readonly uint BumpLayer = ArchiveIndex.HashName( "BumpSampler_layer0" );
	static readonly (uint Legacy, uint Enhanced)[] TerrainSamplers =
	[
		(ArchiveIndex.HashName( "TextureSampler_layer1" ), 0xD883AA9E),
		(ArchiveIndex.HashName( "TextureSampler_layer2" ), 0x32B9DF09),
		(ArchiveIndex.HashName( "TextureSampler_layer3" ), 0x3D10F3B7),
		(ArchiveIndex.HashName( "BumpSampler_layer1" ), 0x7E1F7F44),
		(ArchiveIndex.HashName( "BumpSampler_layer2" ), 0x4C759BF1),
		(ArchiveIndex.HashName( "BumpSampler_layer3" ), 0xDE84C011),
		(ArchiveIndex.HashName( "lookupSampler" ), 0xC075F9B6)
	];
	static readonly uint DetailSampler = ArchiveIndex.HashName( "DetailSampler" );
	static readonly uint DetailTex = ArchiveIndex.HashName( "DetailTex" );
	static readonly uint DetailSettings = ArchiveIndex.HashName( "detailSettings" );
	static readonly uint PaletteSampler = ArchiveIndex.HashName( "TextureSamplerDiffPal" );
	const uint EnhancedDetailWeaponPaletteSampler = 0x340F6E97;
	static readonly uint PaletteSelector = ArchiveIndex.HashName( "paletteSelector" );
	static readonly uint SpecularSampler = ArchiveIndex.HashName( "SpecSampler" );
	static readonly uint Falloff = ArchiveIndex.HashName( "specularFalloffMult" );
	static readonly uint SpecularMask = ArchiveIndex.HashName( "specMapIntMask" );
	static readonly uint SpecularIntensity = ArchiveIndex.HashName( "specularIntensityMult" );
	static readonly uint SpecularFresnel = ArchiveIndex.HashName( "specularFresnel" );
	static readonly uint EnhancedFresnel = ArchiveIndex.HashName( "fresnel" );
	static readonly uint GlassTint = ArchiveIndex.HashName( "matDiffuseColorTint" );
	static readonly uint Specular2ColorLegacy = ArchiveIndex.HashName( "specular2Color_DirLerp" );
	static readonly uint Specular2ColorEnhanced = ArchiveIndex.HashName( "specular2Color" );
	static readonly uint Specular2Factor = ArchiveIndex.HashName( "specular2Factor" );
	static readonly uint Specular2Intensity = ArchiveIndex.HashName( "specular2ColorIntensity" );
	static readonly uint SpecularTile = ArchiveIndex.HashName( "specTexTileUV" );
	static readonly uint DiffuseTile = ArchiveIndex.HashName( "DiffuseTexTileUV" );
	static readonly uint PaintBumpiness = ArchiveIndex.HashName( "bumpiness" );
	static readonly uint OverlayBumpSampler = ArchiveIndex.HashName( "BumpSampler2" );
	static readonly uint OverlayBumpTex = ArchiveIndex.HashName( "BumpTex2" );
	static readonly uint DirtBumpTex = ArchiveIndex.HashName( "DirtBumpTex" );
	static readonly uint PaintEmissiveMultiplier = ArchiveIndex.HashName( "emissiveMultiplier" );
	static readonly uint DirtSampler = ArchiveIndex.HashName( "DirtSampler" );
	static readonly uint DirtTex = ArchiveIndex.HashName( "DirtTex" );
	static readonly uint VehicleDirtColor = ArchiveIndex.HashName( "dirtColor" );
	static readonly uint DirtDecalMask = ArchiveIndex.HashName( "DirtDecalMask" );
	static readonly uint AmbientDecalMask = ArchiveIndex.HashName( "AmbientDecalMask" );
	static readonly uint FillColour = ArchiveIndex.HashName( "fillColor" );
	static readonly uint MaterialDiffuse = ArchiveIndex.HashName( "matDiffuseColor" );

	internal IReadOnlyList<Section> Sections => sections;
	internal uint HiddenVehicleExtras { get; private set; }
	internal uint[] VehicleExtraChoices { get; private set; } = [];
	internal string VehicleExtraGroup { get; private set; }

	internal void ApplyVehicleExtras( VehicleArchetypes.Definition vehicle, bool customizable )
	{
		var fragment = new FragmentPhysics( resource );
		var pose = new FragmentPose( resource, fragment.Drawable, readFragmentTransforms: false );
		var choices = VehicleExtras.HiddenChoices( vehicle, pose );
		if ( customizable && choices.Length > 1 )
		{
			bool sameCollision = true;
			for ( int i = 0; i < fragment.ChildCount && sameCollision; i++ )
			{
				int bone = pose.FindBone( fragment.ChildAt( i ).BoneTag );
				foreach ( uint hidden in choices )
					if ( pose.IsHiddenExtra( bone, hidden ) != pose.IsHiddenExtra( bone, choices[0] ) )
						sameCollision = false;
			}
			if ( sameCollision || (vehicle.IsCar && CollisionReader.HasVehicleRoadHull( resource, fragment )) )
			{
				ApplyVehicleExtraChoices( vehicle.HasFlag( "FLAG_EXTRAS_TAXI" ) ? "Roof sign" : "Vehicle extra", choices );
				return;
			}
		}
		ApplyVehicleExtras( choices[0] );
	}

	internal void ApplyVehicleExtraChoices( string group, uint[] choices )
	{
		VehicleExtraGroup = group;
		VehicleExtraChoices = choices;
		HiddenVehicleExtras = choices[0];
		var pose = new FragmentPose( resource, new FragmentPhysics( resource ).Drawable, readFragmentTransforms: false );
		uint all = (1u << choices.Length) - 1;
		var masks = new uint[pose.BoneCount];
		for ( int bone = 0; bone < masks.Length; bone++ )
			for ( int choice = 0; choice < choices.Length; choice++ )
				if ( !pose.IsHiddenExtra( bone, choices[choice] ) ) masks[bone] |= 1u << choice;

		var source = sections.ToArray();
		sections.Clear();
		var visible = new bool[masks.Length];
		foreach ( uint mask in masks.Append( all ).Distinct() )
		{
			if ( mask == 0 ) continue;
			for ( int bone = 0; bone < visible.Length; bone++ ) visible[bone] = masks[bone] == mask;
			foreach ( var section in source )
			{
				var geometry = section.Geometry.SelectBones( visible, section.RigidBone, mask == all );
				if ( !geometry.IsEmpty ) sections.Add( section with { Geometry = geometry, ExtraChoices = mask == all ? 0 : mask } );
			}
		}
		sections.Sort( ( left, right ) => left.Lod.CompareTo( right.Lod ) );
	}

	internal void SplitDetachablePanels()
	{
		var pose = new FragmentPose( resource, new FragmentPhysics( resource ).Drawable, readFragmentTransforms: false );
		var visibility = new bool[6][];
		for ( int panel = 0; panel < visibility.Length; panel++ )
		{
			uint variant = panel == 0 ? 63u : 64u | (1u << (panel - 1));
			var bones = new bool[pose.BoneCount];
			for ( int bone = 0; bone < bones.Length; bone++ )
				bones[bone] = pose.IncludesPanelBone( bone, variant );
			visibility[panel] = bones;
		}
		var source = sections.ToArray();
		sections.Clear();
		foreach ( var section in source )
		{
			for ( byte panel = 0; panel < visibility.Length; panel++ )
			{
				var geometry = section.Geometry.SelectBones( visibility[panel], section.RigidBone, includeUnbound: panel == 0 );
				if ( !geometry.IsEmpty ) sections.Add( section with { Geometry = geometry, Panel = panel } );
			}
		}
	}

	internal void ApplyVehicleExtras( uint hidden )
	{
		HiddenVehicleExtras = hidden;
		if ( hidden == 0 ) return;
		var pose = new FragmentPose( resource, new FragmentPhysics( resource ).Drawable, readFragmentTransforms: false );
		var visible = new bool[pose.BoneCount];
		for ( int i = 0; i < visible.Length; i++ ) visible[i] = !pose.IsHiddenExtra( i, hidden );

		for ( int i = 0; i < sections.Count; i++ )
		{
			var section = sections[i];
			var geometry = section.Geometry.SelectBones( visible, section.RigidBone );
			sections[i] = section with { Geometry = geometry };
		}
		sections.RemoveAll( section => section.Geometry.IsEmpty );
	}
	internal void RemoveCasinoWindowLighting()
	{
		sections.RemoveAll( section => section.Material.Diffuse.Name is
			"RSN_OS_DLC_VW_noWin" or "RSN_OS_DLC_VW_PartWin" or "RSN_OS_DLC_VW_FullWin" );
	}
	internal RscResource Resource => resource;
	internal string[] TextureDictionaries { get; }
	internal bool IsVehicleCustomization { get; }
	internal ulong BoundsPointer { get; }
	internal FragmentPose ReadSkinSkeleton() => new( resource, drawableRoot, readFragmentTransforms: false );
	internal NumericsMatrix TransformAt( int id ) => id == 0 ? NumericsMatrix.Identity : transforms[id - 1];

	readonly bool particle;
	static readonly uint[] CustomizationTextureBanks =
	[
		ArchiveIndex.HashName( "vehshare_worn" ),
		ArchiveIndex.HashName( "vehicles_race_interior" ),
		ArchiveIndex.HashName( "vehicles_race_generic" ),
		ArchiveIndex.HashName( "vehicles_biker_shared" ),
		ArchiveIndex.HashName( "vehicles_wasteland" )
	];

	internal DrawableAsset( ArchiveIndex index, ArchiveContent content, in ArchiveIndex.FileEntry file, uint member, Kind kind = Kind.Fragment,
		RscResource shared = null, Action releaseShared = null, bool preserveLodSlots = false, bool vehicleTextures = false, uint? vehicleTextureOwner = null )
	{
		particle = kind == Kind.ParticleModel && file.Extension == ".ypt";
		bool dictionary = file.Extension == ".ydd" || particle;
		bool fragment = file.Extension == ".yft";
		if ( !dictionary && !fragment && file.Extension != ".ydr" ) throw new ArgumentException( "Expected a drawable resource.", nameof(file) );

		uint textureHash = index.FindArchetype( dictionary ? member : file.Hash )?.Data.Texture ?? file.Hash;
		const int chainLength = 17;
		Span<uint> scopes = stackalloc uint[chainLength * 2 + 1 + CustomizationTextureBanks.Length];
		scopes[0] = textureHash;
		int count = 1 + index.FindTextureParents( textureHash, scopes[1..chainLength] );
		IsVehicleCustomization = vehicleTextureOwner.HasValue;
		if ( vehicleTextureOwner is uint owner )
		{
			uint ownerTextureHash = index.FindArchetype( owner )?.Data.Texture ?? owner;
			Span<uint> ownerScopes = stackalloc uint[chainLength];
			ownerScopes[0] = ownerTextureHash;
			int ownerCount = 1 + index.FindTextureParents( ownerTextureHash, ownerScopes[1..] );
			foreach ( uint scope in ownerScopes[..ownerCount] )
				if ( !scopes[..count].Contains( scope ) ) scopes[count++] = scope;
		}
		uint sharedVehicleTextures = ArchiveIndex.HashName( "vehshare" );
		bool vehicleDrawable = vehicleTextures || IsVehicleCustomization || kind is Kind.VehicleBody or Kind.VehicleWheel
			|| (kind == Kind.Model && file.Stem.StartsWith( "wheel", StringComparison.OrdinalIgnoreCase ));
		if ( vehicleDrawable && !scopes[..count].Contains( sharedVehicleTextures ) )
			scopes[count++] = sharedVehicleTextures;
		if ( IsVehicleCustomization )
			foreach ( uint bank in CustomizationTextureBanks )
				if ( !scopes[..count].Contains( bank ) && index.Find( bank, ".ytd" ).HasValue ) scopes[count++] = bank;
		TextureDictionaries = new string[count];
		for ( int i = 0; i < count; i++ )
			TextureDictionaries[i] = scopes[i] == sharedVehicleTextures ? "vehshare" : index.NameOf( scopes[i] );

		resource = shared ?? new RscResource( content, file );
		release = releaseShared ?? resource.Dispose;
		try
		{
			enhanced = fragment ? resource.Version == 171 : particle || resource.Version is 154 or 159;
			if ( fragment )
			{
				BoundsPointer = ReadFragmentSections( kind, member, preserveLodSlots );
				return;
			}
			ulong dictionaryAddress = particle ? Pointer( resource.At( RscResource.SystemBase + 0x30, 8 ), 0 ) : RscResource.SystemBase;
			ulong root = dictionary ? FindMember( resource, member, dictionaryAddress ) ?? throw new InvalidDataException( "Drawable dictionary member is missing." )
				: RscResource.SystemBase;
			if ( root == 0 ) return;
			drawableRoot = root;
			BoundsPointer = Pointer( resource.At( root + 0xC8, 8 ), 0 );
			ReadSections( root, new DrawOptions( true, NumericsMatrix.Identity, PreserveLodSlots: preserveLodSlots ) );
		}
		catch
		{
			if ( shared is null ) Dispose();
			throw;
		}
	}

	internal static ulong? FindMember( RscResource resource, uint member, ulong dictionaryAddress = RscResource.SystemBase )
	{
		var dictionary = resource.At( dictionaryAddress, 0x3A );
		var hashes = resource.Array( Pointer( dictionary, 0x20 ), Short( dictionary, 0x28 ), sizeof(uint) );
		var pointers = resource.Array( Pointer( dictionary, 0x30 ), Short( dictionary, 0x38 ), sizeof(ulong) );
		if ( hashes.Length / sizeof(uint) != pointers.Length / sizeof(ulong) )
			throw new InvalidDataException( "Drawable dictionary member count mismatch." );
		for ( int i = 0; i < hashes.Length / sizeof(uint); i++ )
			if ( Word( hashes, i * sizeof(uint) ) == member ) return Pointer( pointers, i * sizeof(ulong) );
		return null;
	}

	void ReadSections( ulong root, in DrawOptions options )
	{
		if ( root == 0 ) return;
		var drawable = resource.At( root, 0x80 );
		ulong groupPointer = Pointer( drawable, 0x10 );
		if ( groupPointer == 0 && options.Parent != 0 )
			groupPointer = Pointer( resource.At( options.Parent + 0x10, 8 ), 0 );
		var group = groupPointer == 0 ? [] : resource.At( groupPointer, 0x1A );
		ulong texturePointer = group.IsEmpty ? 0 : Pointer( group, 8 );
		if ( texturePointer == 0 && particle )
			texturePointer = Pointer( resource.At( RscResource.SystemBase + 0x20, 8 ), 0 );
		var shaders = group.IsEmpty ? [] : resource.Array( Pointer( group, 0x10 ), Short( group, 0x18 ), sizeof(ulong) );
		var materials = shaders.IsEmpty ? [] : new Material?[shaders.Length / sizeof(ulong)];
		Dictionary<uint, ulong> embedded = null;
		var drawMin = Vector( drawable, 0x30 );
		var drawMax = Vector( drawable, 0x40 );
		var pose = options.UseBonePose ? new FragmentPose( resource, root ) : default;
		int lod = 0;
		float distance = 0;
		for ( int source = 0; source < 4; source++ )
		{
			if ( options.PreserveLodSlots )
			{
				lod = source;
				distance = source == 0 ? 0 : Float( drawable, 0x70 + 4 * (source - 1) );
			}
			ulong pointer = Pointer( drawable, 0x50 + 8 * source );
			if ( pointer == 0 ) continue;
			int firstSection = sections.Count;
			var list = resource.At( pointer, 10 );
			var models = resource.Array( Pointer( list, 0 ), Short( list, 8 ), sizeof(ulong) );
			for ( int model = 0; model < models.Length; model += sizeof(ulong) )
			{
				ulong modelPointer = Pointer( models, model );
				if ( modelPointer == 0 ) continue;
				var row = resource.At( modelPointer, 0x2E );
				int bone = row[0x2B];
				if ( (row[0x2C] & 1) == 0 || (options.Bone >= 0 && options.Bone != bone) ) continue;
				int count = Short( row, 0x10 );
				var geometries = resource.Array( Pointer( row, 8 ), count, sizeof(ulong) );
				var shaderIndices = resource.Array( Pointer( row, 0x20 ), count, sizeof(ushort) );
				var bounds = resource.Array( Pointer( row, 0x18 ), count > 1 ? count + 1 : count, 32 );
				int transform = -1;
				for ( int g = 0; g < geometries.Length / sizeof(ulong); g++ )
				{
					ulong geometryPointer = Pointer( geometries, g * sizeof(ulong) );
					if ( geometryPointer == 0 ) continue;
					var geometry = new DrawableGeometry( resource, geometryPointer, enhanced );
					if ( options.PanelVariant != 0 )
						geometry = geometry.SelectPanel( pose, bone, options.PanelVariant );
					if ( geometry.IsEmpty ) continue;
					int shader = shaderIndices.IsEmpty ? 0 : Short( shaderIndices, g * sizeof(ushort) );
					var material = shader < materials.Length ?
						materials[shader] ??= ReadMaterial( Pointer( shaders, shader * sizeof(ulong) ), texturePointer, options, ref embedded )
						: default;
					if ( material.Name is 0x21ABE462 or 0xD5738C1B or ShadowOnlyDecal || material.Preset is 0x711FEB4A or 0xA0DDA4ED ) continue;
					int box = count > 1 ? (g + 1) * 32 : 0;
					var min = bounds.IsEmpty ? drawMin : Vector( bounds, box );
					var max = bounds.IsEmpty ? drawMax : Vector( bounds, box + 16 );
					if ( transform < 0 )
					{
						var placement = options.UseBonePose && row[0x29] == 0 ? pose.Placement( bone, options.Placement ) : options.Placement;
						transform = RegisterTransform( placement );
					}
					sections.Add( new Section( geometry, material, lod, distance, min, max, transform, options.ParentBone >= 0 ? options.ParentBone : bone ) );
				}
			}
			if ( sections.Count == firstSection ) continue;
			if ( !options.AllLods ) break;
			distance = Float( drawable, 0x70 + 4 * source );
			lod++;
		}
	}

	int RegisterTransform( in NumericsMatrix placement )
	{
		if ( placement.IsIdentity ) return 0;
		(transforms ??= new()).Add( placement );
		return transforms.Count;
	}

	Material ReadMaterial( ulong pointer, ulong textureDictionary, in DrawOptions options, ref Dictionary<uint, ulong> embedded )
	{
		var shader = new DrawableShader( resource, pointer, enhanced );
		if ( shader.Name is 0x21ABE462 or 0xD5738C1B or ShadowOnlyDecal || shader.Preset is 0x711FEB4A or 0xA0DDA4ED )
			return new Material( shader.Name, shader.Preset, 0, default, default, default, default, default, 0 );

		const uint distanceMap = 0xE05F1A42;
		string diffuse = shader.Texture( shader.Name == distanceMap ? DistanceMapSampler : DiffuseSampler );
		if ( diffuse.Length == 0 ) diffuse = shader.Texture( DiffuseLayer );
		string normal = shader.Texture( BumpSampler );
		if ( normal.Length == 0 ) normal = shader.Texture( BumpLayer );
		int bucket = shader.Bucket & 7;
		if ( bucket == 0 && shader.Name == CutoutHard ) bucket = 3;
		var mask = bucket != 2 ? default : shader.Name == distanceMap
			? shader.Constant( FillColour ) ?? new NumericsVector4( 0, 0, 1, 1 )
			: shader.Constant( DirtDecalMask ) ?? shader.Constant( AmbientDecalMask ) ?? new NumericsVector4( 1, 0, 0, 0 );
		int paintSlot = shader.Constant( MaterialDiffuse ) is { X: 2f } diffuseColor
			&& diffuseColor.Y == diffuseColor.Z && diffuseColor.Y is >= 1 and <= 7
			&& diffuseColor.Y == (int)diffuseColor.Y ? (int)diffuseColor.Y : 0;
		var paintVariant = VehiclePaintVariant.Find( shader.Name );
		bool vehiclePaint = paintVariant.Exists;
		bool tire = ModelRenderPacket.IsVehicleTire( shader.Name );
		bool vehicleMesh = ModelRenderPacket.IsVehicleMesh( shader.Name );
		bool meshEnvironment = vehicleMesh && shader.Name != ModelRenderPacket.VehicleMesh;
		string specular = vehiclePaint || ModelRenderPacket.IsVehicleGlass( shader.Name ) || ModelRenderPacket.IsVehicleTrim( shader.Name ) ||
			ModelRenderPacket.IsVehicleInterior( shader.Name ) || options.PreserveLodSlots || shader.Name == ModelRenderPacket.WeaponNormalSpecAlpha ||
			(bucket == 0 && (UsesPackedWeaponSpecular( shader.Name ) || (options.AllLods && (shader.Name == NormalSpec || shader.Name == Spec))))
			? shader.Texture( SpecularSampler )
			: string.Empty;
		float falloff = 0;
		NumericsVector4 response = default;
		Binding[] terrain = null;
		if ( ModelRenderPacket.IsTerrain( shader.Name ) )
		{
			terrain = new Binding[TerrainSamplers.Length];
			for ( int i = 0; i < terrain.Length; i++ )
			{
				var (legacy, enhancedName) = TerrainSamplers[i];
				terrain[i] = Bind( shader.Texture( legacy, enhancedName ), textureDictionary, ref embedded );
			}
			response.W = shader.Constant( SpecularIntensity )?.X ?? 0f;
			falloff = shader.Constant( Falloff )?.X ?? 32f;
		}
		if ( specular.Length != 0 || vehiclePaint )
		{
			falloff = shader.Constant( Falloff )?.X ?? (tire || meshEnvironment ? 512f : vehiclePaint ? 180f : vehicleMesh ? 460f : 100f);
			response = shader.Constant( SpecularMask ) ?? new NumericsVector4( 1, 0, 0, 0 );
			response.W = shader.Constant( SpecularIntensity )?.X ?? (tire ? 1f : vehiclePaint ? 0.15f : meshEnvironment ? 0.4f : vehicleMesh ? 0.6f : 0.125f);
		}
		if ( ModelRenderPacket.IsVehicleGlass( shader.Name ) )
		{
			falloff = ModelRenderPacket.GlassTintPayload;
			response = shader.Constant( GlassTint, GlassTint ) ?? new NumericsVector4( 1f, 1f, 1f, 0f );
		}
		if ( !options.VehicleBody && !vehiclePaint ) paintSlot = 0;
		string palette = bucket == 0 && shader.Name is 0x9905A1EDu or 0x5FF02C23u or 0x2098AD32u
			? shader.Texture( PaletteSampler, shader.Name == 0x5FF02C23u ? EnhancedDetailWeaponPaletteSampler : PaletteSampler )
			: string.Empty;
		float paletteRow = palette.Length == 0 ? 0f : shader.Constant( PaletteSelector )?.X ?? 0f;
		bool vehicleDetail = ModelRenderPacket.IsVehicleDetail( shader.Name );
		string detail = vehicleDetail
			? shader.Texture( DetailSampler, DetailTex )
			: ModelRenderPacket.UsesWeaponDetail( shader.Name ) ? shader.Texture( DetailSampler ) : "";
		var detailSettings = detail.Length == 0 ? default
			: shader.Constant( DetailSettings, vehicleDetail ? DetailSettings : 0 ) ?? default;
		if ( ModelRenderPacket.IsWorldEmissive( shader.Name ) )
			detailSettings.X = PaintParameter( shader, PaintEmissiveMultiplier, shader.Name == ModelRenderPacket.StrongEmissive ? 4f : 2f, 0f, 16f );
		else if ( ModelRenderPacket.IsVehicleEmissive( shader.Name ) )
			detailSettings.X = PaintParameter( shader, PaintEmissiveMultiplier, 0f, 0f, 16f );
		else if ( shader.Name == ModelRenderPacket.VehicleTireEmissive )
			detailSettings.X = shader.Constant( PaintEmissiveMultiplier, PaintEmissiveMultiplier )?.X ?? 0f;
		if ( ModelRenderPacket.HasPackedWideSpecular( shader.Name ) )
		{
			float directionBlend = shader.Constant( Specular2ColorLegacy, Specular2ColorEnhanced )?.W ?? 0f;
			detailSettings = new( tire ? 7f : 20f, tire ? 1.5f : 0.6f, float.IsFinite( directionBlend ) ? Math.Clamp( directionBlend, 0f, 1f ) : 0f, 0f );
		}
		string livery = vehiclePaint
			? (paintVariant.ThirdLayer ? shader.Texture( DiffuseSampler3, DiffuseTex3 ) : shader.Texture( DiffuseSampler2, DiffuseTex2 ))
			: string.Empty;
		if ( vehiclePaint )
		{
			if ( paintVariant.OverlayNormal ) detail = shader.Texture( OverlayBumpSampler, OverlayBumpTex );
			if ( paintVariant.DirtNormal )
			{
				detail = shader.Texture( DirtBumpTex, DirtBumpTex );
				if ( detail is "blank" or "blank_normal" ) detail = string.Empty;
			}
			detailSettings = new(
				paintVariant.TiledDiffuse ? PaintParameter( shader, DiffuseTile, 1f, 0.01f, 32f ) : 1f,
				PaintParameter( shader, PaintBumpiness, 1f, 0f, 10f ),
				paintVariant.Emissive ? PaintParameter( shader, PaintEmissiveMultiplier, 0f, 0f, 16f ) : 0f, 0f );
		}
		float? authoredFresnel = vehiclePaint || ModelRenderPacket.HasTrimFresnel( shader.Name )
			? shader.Constant( SpecularFresnel, EnhancedFresnel )?.X : null;
		float gtaFresnel = authoredFresnel is float fresnel && float.IsFinite( fresnel )
			? Math.Clamp( fresnel, 0f, 1f ) : vehiclePaint ? 0.97f : -1f;
		var paintSpecularSettings = vehiclePaint ? new NumericsVector4(
			paintVariant.FixedWideLobe ? 15f : PaintParameter( shader, Specular2Factor, 40f, 0f, 10000f ),
			paintVariant.FixedWideLobe ? 0.75f : PaintParameter( shader, Specular2Intensity, 1.7f, 0f, 10000f ),
			paintVariant.TiledSpecular ? PaintParameter( shader, SpecularTile, 1f, 0.01f, 32f ) : 1f,
			paintVariant.Family == 1 ? -1.5f : 0f ) : default;
		bool hasDirtLayer = vehiclePaint || ModelRenderPacket.UsesVehicleDirtVertexUv( shader.Name );
		string dirt = hasDirtLayer ? shader.Texture( DirtSampler, DirtTex ) : string.Empty;
		var dirtColor = hasDirtLayer ? shader.Constant( VehicleDirtColor, VehicleDirtColor ) ?? new NumericsVector4( 0.231372f, 0.223529f, 0.203921f, 0f ) : default;
		return new Material( shader.Name, shader.Preset, bucket, Bind( diffuse, textureDictionary, ref embedded ),
			Bind( normal, textureDictionary, ref embedded ), Bind( specular, textureDictionary, ref embedded ), mask, response, falloff, paintSlot == 1,
			vehiclePaint, livery is not ("" or "blank") ? Bind( livery, textureDictionary, ref embedded ) : default, paintSlot, Bind( palette, textureDictionary, ref embedded ), paletteRow,
			Bind( detail, textureDictionary, ref embedded ), detailSettings, gtaFresnel,
			vehiclePaint ? shader.Constant( Specular2ColorLegacy, Specular2ColorEnhanced ) : null, paintSpecularSettings,
			Bind( dirt, textureDictionary, ref embedded ), dirtColor, terrain );
	}

	static float PaintParameter( DrawableShader shader, uint field, float fallback, float minimum, float maximum ) =>
		shader.Constant( field, field ) is { X: var value } && float.IsFinite( value ) ? Math.Clamp( value, minimum, maximum ) : fallback;

	Binding Bind( string name, ulong pointer, ref Dictionary<uint, ulong> embedded )
	{
		if ( pointer == 0 ) return new Binding( name, default );
		embedded ??= ReadEmbeddedIndex( pointer );
		if ( !embedded.TryGetValue( ArchiveIndex.HashName( name ), out ulong texture ) ) return new Binding( name, default );
		var row = resource.At( texture, TextureDds.DescriptorSize( enhanced ) );
		var dds = TextureDds.Describe( row, enhanced, out ulong address, out ulong requested );
		int length = address == 0 ? 0 : (int)Math.Min( requested, (ulong)resource.Remaining( address ).Length );
		return new Binding( name, new EmbeddedTexture( dds, resource, address, length ) );
	}

	Dictionary<uint, ulong> ReadEmbeddedIndex( ulong pointer )
	{
		var dictionary = resource.At( pointer, 0x3A );
		var hashes = resource.Array( Pointer( dictionary, 0x20 ), Short( dictionary, 0x28 ), sizeof(uint) );
		var pointers = resource.Array( Pointer( dictionary, 0x30 ), Short( dictionary, 0x38 ), sizeof(ulong) );
		var textures = new Dictionary<uint, ulong>( pointers.Length / sizeof(ulong) );
		for ( int i = 0; i < pointers.Length / sizeof(ulong); i++ )
		{
			ulong texture = Pointer( pointers, i * sizeof(ulong) );
			if ( texture == 0 ) continue;
			string name = resource.ReadString( Pointer( resource.At( texture + 0x28, 8 ), 0 ) );
			if ( name.Length == 0 && i < hashes.Length / sizeof(uint) )
				name = "hash_" + Word( hashes, i * sizeof(uint) ).ToString( "X8", CultureInfo.InvariantCulture );
			textures.TryAdd( ArchiveIndex.HashName( name ), texture );
		}
		return textures;
	}

	public void Dispose() => System.Threading.Interlocked.Exchange( ref release, null )?.Invoke();
}
