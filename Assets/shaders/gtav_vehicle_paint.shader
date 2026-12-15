HEADER
{
	Description = "GTA vehicle paint with stock lighting";
}

FEATURES
{
	#include "sbox/common_features.slangh"
}

MODES
{
	Forward();
	Depth( S_MODE_DEPTH );
}

COMMON
{
	#include "sbox/shared.slangh"
}

struct VertexInput
{
	#include "sbox/common_vertex_input.slangh"
	float4 vPaintColor : COLOR0 < Semantic( Color ); >;
};

struct PixelInput
{
	#include "sbox/common_pixel_input.slangh"
	float4 paintPositionAndShade : TEXCOORD15;
	float2 alternatePaintUv : TEXCOORD14;
};

VS
{
	#include "sbox/vertex.slangh"
	#include "gtav_panel_damage.hlsl"
	float4 g_vFrontDent < Attribute( "VehicleFrontDent" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vRearDent < Attribute( "VehicleRearDent" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vLeftDent < Attribute( "VehicleLeftDent" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vRightDent < Attribute( "VehicleRightDent" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vRoofDent < Attribute( "VehicleRoofDent" ); Default4( 0, 0, 0, 0 ); >;

	PixelInput MainVs( VertexInput i )
	{
		float3 rest = i.vPositionOs.xyz;
		i.vPositionOs.xyz = DeformVehiclePanel( i.vPositionOs.xyz, g_vFrontDent, g_vRearDent, g_vLeftDent, g_vRightDent, g_vRoofDent );
		PixelInput o = FinalizeVertex( ProcessVertex( i ) );
		o.vTextureCoords.zw = i.vTexCoord2;
		o.alternatePaintUv = i.vTexCoord.xy;
		o.paintPositionAndShade = float4( rest, i.vPaintColor.r );
		return o;
	}
}

PS
{
	#include "gtav_vehicle_dirt.hlsl"
	#undef S_TWO_LOBE_SPECULAR
	#define S_TWO_LOBE_SPECULAR 1
	#define GTA_VEHICLE_PAINT_SPECULAR 1
	#include "sbox/pixel.slangh"
	#include "gtav_panel_scuff.hlsl"

	float4 g_vFrontScuff < Attribute( "VehicleFrontScuff" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vRearScuff < Attribute( "VehicleRearScuff" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vLeftScuff < Attribute( "VehicleLeftScuff" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vRightScuff < Attribute( "VehicleRightScuff" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vRoofScuff < Attribute( "VehicleRoofScuff" ); Default4( 0, 0, 0, 0 ); >;

	CreateInputTexture2D( TextureColor, Srgb, 8, "", "_color", "Paint,10/10", Default3( 1.0, 1.0, 1.0 ) );
	CreateInputTexture2D( TextureNormal, Linear, 8, "NormalizeNormals", "_normal", "Paint,10/15", Default3( 0.5, 0.5, 1.0 ) );
	CreateInputTexture2D( TextureSpecular, Linear, 8, "", "_specular", "Paint,10/20", Default4( 0.0, 0.0, 0.0, 1.0 ) );
	CreateInputTexture2D( TextureLivery, Srgb, 8, "", "_livery", "Paint,10/25", Default4( 0.0, 0.0, 0.0, 0.0 ) );
	CreateInputTexture2D( TexturePearlRamp, Srgb, 8, "", "_pearl_ramp", "Pearl,13/10", Default3( 1.0, 1.0, 1.0 ) );
	CreateInputTexture2D( TexturePaintDiffuseRamp, Srgb, 8, "", "_diffuse_ramp", "Paint,10/30", Default3( 1.0, 1.0, 1.0 ) );
	CreateInputTexture2D( TexturePaintOverlayNormal, Linear, 8, "NormalizeNormals", "_overlay_normal", "Paint,10/35", Default3( 0.5, 0.5, 1.0 ) );
	CreateInputTexture2D( TexturePaintDirt, Linear, 8, "", "_dirt", "Dirt,14/10", Default3( 0.0, 0.0, 0.0 ) );
	Texture2D g_tColor < Channel( RGBA, Box( TextureColor ), Srgb ); OutputFormat( BC7 ); SrgbRead( true ); >;
	Texture2D g_tNormal < Channel( RGBA, Box( TextureNormal ), Linear ); OutputFormat( BC7 ); SrgbRead( false ); >;
	Texture2D g_tSpecular < Channel( RGBA, Box( TextureSpecular ), Linear ); OutputFormat( BC7 ); SrgbRead( false ); >;
	Texture2D g_tLivery < Channel( RGBA, Box( TextureLivery ), Srgb ); OutputFormat( BC7 ); SrgbRead( true ); >;
	Texture2D g_tPaintPearlRamp < Channel( RGB, Box( TexturePearlRamp ), Srgb ); OutputFormat( BC7 ); SrgbRead( true ); >;
	Texture2D g_tPaintDiffuseRamp < Channel( RGB, Box( TexturePaintDiffuseRamp ), Srgb ); OutputFormat( BC7 ); SrgbRead( true ); >;
	Texture2D g_tPaintOverlayNormal < Channel( RGBA, Box( TexturePaintOverlayNormal ), Linear ); OutputFormat( BC7 ); SrgbRead( false ); >;
	Texture2D g_tPaintDirt < Channel( RGB, Box( TexturePaintDirt ), Linear ); OutputFormat( BC7 ); SrgbRead( false ); >;
	SamplerState g_sPaintPearlRamp < Filter( MIN_MAG_MIP_LINEAR ); AddressU( CLAMP ); AddressV( CLAMP ); >;

	bool g_bPaintNormalMap < Default( 1 ); UiGroup( "Paint Layers,12/10" ); >;
	bool g_bPaintLivery < Default( 1 ); UiGroup( "Paint Layers,12/20" ); >;
	bool g_bPaintWideHighlight < Default( 1 ); UiGroup( "Paint Layers,12/30" ); >;
	bool g_bPaintClearCoat < Default( 1 ); UiGroup( "Paint Layers,12/40" ); >;
	bool g_bPaintDirtMap < Default( 0 ); UiGroup( "Dirt,14/20" ); >;
	float g_flPaintDirtLevel < Default( 0.0 ); Range( 0.0, 1.0 ); UiGroup( "Dirt,14/30" ); >;
	float g_flPaintDirtWetness < Default( 0.0 ); Range( 0.0, 1.0 ); UiGroup( "Dirt,14/40" ); >;
	float g_flPaintDirtTintScale < Default( 1.0 ); Range( 0.0, 1.0 ); UiGroup( "Dirt,14/50" ); >;
	float g_flPaintDirtUv1 < Default( 0.0 ); >;
	float4 g_vMountedVehicleDirt < Attribute( "GtaMountedVehicleDirt" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vPaintDirtColor < Default4( 0.231372, 0.223529, 0.203921, 0.0 ); >;

	float4 g_vColorTint < Default4( 1.0, 1.0, 1.0, 1.0 ); >;
	float g_flModelTintAmount < Default( 0.0 ); >;
	float4 g_vSpecResponse < Default4( 1.0, 0.0, 0.0, 0.15 ); >;
	float g_flGtaSpecularFresnel < Default( -1.0 ); >;
	float4 g_vGtaWideSpecular < Default4( 0.0, 0.0, 0.0, -1.0 ); >;
	bool g_bPaintMapPrimarySpecular < Default( 0 ); >;
	bool g_bPaintTintOpaqueLivery < Default( 0 ); >;
	bool g_bPaintOverlayNormal < Default( 0 ); >;
	bool g_bPaintDirtNormal < Default( 0 ); >;
	bool g_bPaintDiffuseRamp < Default( 0 ); >;
	bool g_bPaintGtaWideLobe < Default( 0 ); >;
	float g_flPaintDiffuseUvScale < Default( 1.0 ); >;
	float g_flPaintBumpiness < Default( 1.0 ); >;
	float g_flPaintEmissiveMultiplier < Default( 0.0 ); >;

	float4 g_vPaintPearlescentColor < Default4( 0.0, 0.0, 0.0, -1.0 ); UiGroup( "Pearl,13/20" ); >;
	bool g_bPaintPearlRamp < Default( 0 ); UiGroup( "Pearl,13/25" ); >;
	float g_flPaintSpecularMipBias < Default( -1.5 ); Range( -10.0, 0.0 ); UiGroup( "Pearl,13/30" ); >;
	float g_flPaintPearlCoatAttenuation < Default( 1.0 ); Range( 0.0, 1.0 ); UiGroup( "Pearl,13/40" ); >;
	float g_flPaintSpecularUvScale < Default( 1.0 ); Range( 0.01, 32.0 ); UiGroup( "Pearl,13/50" ); >;
	float g_flPaintPearlFalloff < Default( 15.0 ); Range( 0.0, 10000.0 ); UiGroup( "Pearl,13/55" ); >;
	float g_flPaintPearlIntensity < Default( 0.75 ); Range( 0.0, 10000.0 ); UiGroup( "Pearl,13/60" ); >;
	float g_flVehicleShadingDebug < Attribute( "GtaVehicleShadingDebug" ); Default( 0.0 ); >;
	float g_flSpecularUv1 < Default( 0.0 ); >;
	float g_flAlternatePaintUv < Default( 0.0 ); >;
	bool g_bPaintLiveryUsesAlternateUv < Default( 0 ); >;
	float g_flSpecFalloff < Default( 180.0 ); >;
	float g_flMetalness < Default( 0.0 ); >;
	float g_flRoughnessScaleFactor < Default( 1.0 ); >;
	float g_flReflectionRoughnessScale < Default( 0.35 ); >;
	float g_flPaintBaseReflectionRoughnessScale < Default( 0.65 ); Range( 0.0, 1.0 ); UiGroup( "Paint Layers,12/70" ); >;
	float g_flPaintReflectionWeight < Default( 1.0 ); >;
	float g_flPaintBaseReflectionWeight < Default( 1.0 ); >;
	float g_flPaintCoatReflectionScale < Default( 1.0 ); Range( 0.0, 1.0 ); UiGroup( "Clear Coat,14/40" ); >;
	float g_flPaintCoatF0 < Default( -1.0 ); Range( -1.0, 1.0 ); UiGroup( "Clear Coat,14/35" ); >;
	float g_flPaintCoatDirectStrength < Default( 0.09 ); Range( 0.0, 1.0 ); UiGroup( "Clear Coat,14/10" ); >;
	float g_flPaintCoatShoulderRoughness < Default( 0.12 ); Range( 0.0, 4.0 ); UiGroup( "Clear Coat,14/20" ); >;
	float g_flPaintCoatShoulderStrength < Default( 0.065 ); Range( 0.0, 8.0 ); UiGroup( "Clear Coat,14/30" ); >;
	float g_flPaintScreenReflectionWeight < Default( 0.5 ); Range( 0.0, 1.0 ); UiGroup( "Clear Coat,14/45" ); >;
	float4 g_vPaintReflectionTint < Default4( 1.0, 1.0, 1.0, 1.0 ); >;
	float g_flPaintDirectSpecularScale < Default( 1.0 ); >;
	float g_flPaintDirectFalloffScale < Default( 1.0 ); >;

	float4 g_vGtaPaintCoat < Default4( -1.0, -1.0, 0.0, 0.0 ); UiGroup( "Clear Coat,14/50" ); >;

	float4 g_vPaintCoatSource < Default4( -1.0, -1.0, 0.0, 0.0 ); >;

	float4 g_vPaintCoatMultipliers < Default4( 1.0, 1.0, 1.0, 1.0 ); >;
	float g_flPaintCoatDepthMultiplier < Default( 1.0 ); Range( 0.0, 4.0 ); UiGroup( "Paint Layers,12/45" ); >;

	float4 g_vScratch0 < Attribute( "VehicleScratch0" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vScratch1 < Attribute( "VehicleScratch1" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vScratch2 < Attribute( "VehicleScratch2" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vScratch3 < Attribute( "VehicleScratch3" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vScratch4 < Attribute( "VehicleScratch4" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vScratch5 < Attribute( "VehicleScratch5" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vScratch6 < Attribute( "VehicleScratch6" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vScratch7 < Attribute( "VehicleScratch7" ); Default4( 0, 0, 0, 0 ); >;

	float4 g_vScrapeAxis0 < Attribute( "VehicleScrapeAxis0" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vScrapeAxis1 < Attribute( "VehicleScrapeAxis1" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vScrapeAxis2 < Attribute( "VehicleScrapeAxis2" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vScrapeAxis3 < Attribute( "VehicleScrapeAxis3" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vScrapeAxis4 < Attribute( "VehicleScrapeAxis4" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vScrapeAxis5 < Attribute( "VehicleScrapeAxis5" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vScrapeAxis6 < Attribute( "VehicleScrapeAxis6" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vScrapeAxis7 < Attribute( "VehicleScrapeAxis7" ); Default4( 0, 0, 0, 0 ); >;

	Texture2D g_tScrapes < Attribute( "VehicleScrapeAtlas" ); SrgbRead( true ); >;

	float PaintScrape( float3 p, float3 normal, float4 hit, float4 axis )
	{
		if ( hit.w <= 0 ) return 0;
		float3 d = p - hit.xyz;
		if ( dot( d, d ) > hit.w * hit.w ) return 0;
		if ( dot( axis.xyz, axis.xyz ) < 0.5 ) return VehicleContactScuff( p, hit, axis.xyz );
		float3 along = axis.xyz * dot( d, axis.xyz );
		float3 acrossHit = d - along;

		float coverage = length( along ) + 2.5 * length( acrossHit );
		float impactMark = 0.8 * (1.0 - smoothstep( 0.35, 0.85, coverage / hit.w ));
		float3 across = cross( normal, axis.xyz );
		if ( dot( across, across ) < 0.1 ) return impactMark;
		across = normalize( across );
		float2 uv = float2( dot( d, across ) / (0.62 * hit.w), dot( d, axis.xyz ) / (1.8 * hit.w) ) + 0.5;
		if ( any( uv < 0 ) || any( uv > 1 ) ) return impactMark;

		uv.x = (axis.w + clamp( uv.x, 0.002, 0.998 )) * 0.25;
		return max( impactMark, g_tScrapes.Sample( g_sAniso, uv ).a );
	}

	float4 SamplePaintSpecular( float2 uv )
	{
		float4 map = g_tSpecular.SampleBias( g_sAniso, uv * g_flPaintSpecularUvScale, g_flPaintSpecularMipBias );
		map.rg *= map.rg;
		return map;
	}

	float4 MainPs( PixelInput i ) : SV_Target0
	{
		Material m = Material::Init( i );

		m.Normal = NormalizeSafe( m.Normal );
		[branch]
		if ( g_bPaintNormalMap )
		{
			float4 normalSample = g_tNormal.Sample( g_sAniso, i.vTextureCoords.xy );
			if ( any( normalSample != 0.0 ) )
			{
				float2 normalXY = (normalSample.xy * 2.0 - 1.0) * g_flPaintBumpiness;
				float normalZ = sqrt( saturate( 1.0 - dot( normalXY, normalXY ) ) );
				m.Normal = NormalizeSafe( normalXY.x * i.vTangentUWs + normalXY.y * i.vTangentVWs + normalZ * m.Normal );
			}
		}
		float3 modelTint = lerp( float3( 1.0, 1.0, 1.0 ), i.vVertexColor.rgb, g_flModelTintAmount );
		float2 paintUv = lerp( i.vTextureCoords.xy, i.alternatePaintUv, g_flAlternatePaintUv );
		float4 baseColor = g_tColor.Sample( g_sAniso, paintUv * g_flPaintDiffuseUvScale );
		float3 paintTint = g_vColorTint.rgb;
		[branch]
		if ( g_bPaintDiffuseRamp )
		{
			float3 toView = CalculatePositionToCameraDirWs( m.WorldPosition );
			float facing = saturate( dot( m.Normal, toView ) );
			float4 ramp = g_tPaintDiffuseRamp.SampleLevel( g_sPaintPearlRamp, float2( facing, 0.5 ), 0 );
			paintTint = lerp( paintTint, ramp.rgb, ramp.a );
		}
		paintTint *= modelTint;
		m.Albedo = baseColor.rgb * paintTint;
		[branch]
		if ( g_bPaintLivery )
		{
			float2 liveryUv = g_bPaintLiveryUsesAlternateUv ? i.alternatePaintUv : i.vTextureCoords.zw;
			float4 livery = g_tLivery.Sample( g_sAniso, liveryUv );
			m.Albedo = lerp( m.Albedo, livery.rgb, livery.a );
			if ( g_bPaintTintOpaqueLivery && livery.a >= 1.0 )
				m.Albedo *= paintTint;
			[branch]
			if ( g_bPaintOverlayNormal )
			{
				float4 overlayNormal = g_tPaintOverlayNormal.Sample( g_sAniso, i.vTextureCoords.zw );
				if ( any( overlayNormal != 0.0 ) )
				{
					float2 xy = overlayNormal.xy * 2.0 - 1.0;
					float z = sqrt( saturate( 1.0 - dot( xy, xy ) ) );
					float3 normalWs = NormalizeSafe( xy.x * i.vTangentUWs + xy.y * i.vTangentVWs + z * i.vNormalWs );
					m.Normal = NormalizeSafe( lerp( m.Normal, normalWs, livery.a ) );
				}
			}
		}

		float vertexShade = i.paintPositionAndShade.w;
		m.Albedo *= vertexShade;
		m.Emission += m.Albedo * (baseColor.r * g_flPaintEmissiveMultiplier);
		m.Metalness = saturate( g_flMetalness );

		float4 specularMap = 1.0;
		if ( g_bPaintMapPrimarySpecular || g_bPaintWideHighlight )
			specularMap = SamplePaintSpecular( lerp( paintUv, i.vTextureCoords.zw, g_flSpecularUv1 ) );
		float exponent = clamp( g_flSpecFalloff * (g_bPaintMapPrimarySpecular ? specularMap.a : 1.0), 1.0, 2048.0 );
		float primaryMask = g_bPaintMapPrimarySpecular ? max( dot( specularMap.rgb, g_vSpecResponse.rgb ), 0.0 ) : 1.0;
		m.Roughness = saturate( pow( 2.0 / (exponent + 2.0), 0.25 ) * g_flRoughnessScaleFactor );
		float3 paintPosition = i.paintPositionAndShade.xyz;
		float3 paintNormal = NormalizeSafe( cross( ddx( paintPosition ), ddy( paintPosition ) ) );
		float bareMetal = max( max( PaintScrape( paintPosition, paintNormal, g_vScratch0, g_vScrapeAxis0 ),
			PaintScrape( paintPosition, paintNormal, g_vScratch1, g_vScrapeAxis1 ) ),
			max( PaintScrape( paintPosition, paintNormal, g_vScratch2, g_vScrapeAxis2 ),
			PaintScrape( paintPosition, paintNormal, g_vScratch3, g_vScrapeAxis3 ) ) );
		bareMetal = max( bareMetal, max( max( PaintScrape( paintPosition, paintNormal, g_vScratch4, g_vScrapeAxis4 ),
			PaintScrape( paintPosition, paintNormal, g_vScratch5, g_vScrapeAxis5 ) ),
			max( PaintScrape( paintPosition, paintNormal, g_vScratch6, g_vScrapeAxis6 ),
			PaintScrape( paintPosition, paintNormal, g_vScratch7, g_vScrapeAxis7 ) ) ) );
		bareMetal = max( bareMetal, VehiclePanelScuff( paintPosition, g_vFrontScuff, g_vRearScuff, g_vLeftScuff, g_vRightScuff, g_vRoofScuff ) );
		m.Albedo = lerp( m.Albedo, float3( 0.56, 0.57, 0.58 ), bareMetal );
		m.Metalness = lerp( m.Metalness, 1.0, bareMetal );
		m.Roughness = lerp( m.Roughness, 0.48, bareMetal );
		float dirtSpecular = 1.0;
		float3 dirtSettings = VehicleDirtSettings( float3( g_flPaintDirtLevel, g_flPaintDirtWetness, g_flPaintDirtTintScale ), g_vMountedVehicleDirt );
		[branch]
		if ( g_bPaintDirtMap && dirtSettings.x > 0.0 )
		{
			float2 dirtUv = lerp( i.vTextureCoords.xy, i.vTextureCoords.zw, g_flPaintDirtUv1 );
			float3 dirtMask = g_tPaintDirt.Sample( g_sAniso, dirtUv ).rgb;
			float dirtLevel = saturate( dirtSettings.x );
			float colorCoverage = lerp( dirtMask.r, dirtMask.b, saturate( dirtSettings.y ) ) * dirtLevel;
			m.Albedo = lerp( m.Albedo, g_vPaintDirtColor.rgb * dirtSettings.z, colorCoverage );
			dirtSpecular = 1.0 - dirtMask.g * dirtLevel;
			[branch]
			if ( g_bPaintDirtNormal )
			{

				float4 detail = g_tPaintOverlayNormal.Sample( g_sAniso, dirtUv );
				if ( any( detail != 0.0 ) )
				{
					float2 xy = detail.xy * 2.0 - 1.0;
					float z = sqrt( saturate( 1.0 - dot( xy, xy ) ) );
					float3 normalWs = NormalizeSafe( xy.x * i.vTangentUWs + xy.y * i.vTangentVWs + z * i.vNormalWs );
					m.Normal = NormalizeSafe( lerp( m.Normal, normalWs, colorCoverage ) );
				}
			}
		}
		m.Roughness = lerp( 1.0, m.Roughness, saturate( dirtSpecular ) );
		return ShadingModelStandard::Shade( m );
	}
}
