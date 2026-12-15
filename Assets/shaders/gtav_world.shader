HEADER
{
	Description = "GTA world normal and specular material";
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
};

struct PixelInput
{
	#include "sbox/common_pixel_input.slangh"
};

VS
{
	#include "sbox/vertex.slangh"

	PixelInput MainVs( VertexInput i )
	{
		return FinalizeVertex( ProcessVertex( i ) );
	}
}

PS
{
	#include "sbox/pixel.slangh"

	CreateInputTexture2D( TextureColor, Srgb, 8, "", "_color", "Color,10/10", Default3( 1.0, 1.0, 1.0 ) );
	CreateInputTexture2D( TextureNormal, Linear, 8, "NormalizeNormals", "_normal", "Normal,10/20", Default3( 0.5, 0.5, 1.0 ) );
	CreateInputTexture2D( TextureSpecular, Linear, 8, "", "_specular", "Specular,10/30", Default4( 0.0, 0.0, 0.0, 1.0 ) );
	Texture2D g_tColor < Channel( RGBA, Box( TextureColor ), Srgb ); OutputFormat( BC7 ); SrgbRead( true ); >;
	Texture2D g_tNormal < Channel( RGBA, Box( TextureNormal ), Linear ); OutputFormat( BC7 ); SrgbRead( false ); >;
	Texture2D g_tSpecular < Channel( RGBA, Box( TextureSpecular ), Linear ); OutputFormat( BC7 ); SrgbRead( false ); >;
	float4 g_vSpecResponse < Default4( 1.0, 0.0, 0.0, 0.125 ); >;
	float g_flSpecFalloff < Default( 100.0 ); >;

	float4 ShadeGtaWorld( Material m, float dielectricReflectance )
	  {
	    Decals::Apply( m.WorldPosition, m );

	    AdjustAlphaToCoverage( m );

	    if( DepthNormals::WantsDepthNormals() )
	      return DepthNormals::Output( m.Normal, m.Roughness, m.Opacity );

	    #ifdef FORWARD_NORMALS_KEEP
	      ForwardNormalsKeep( m.Normal, m.Roughness );
	    #endif

	    LightingTerms_t lightingTerms = InitLightingTerms();
	    CombinerInput combinerInput = ShadingModelStandard::MaterialToCombinerInput( m );
	    if ( dielectricReflectance >= 0.0 )
	      combinerInput.vSpecularColor = dielectricReflectance.xxx;

	    {
	      ComputeDirectLighting( lightingTerms, combinerInput );
	      CalculateIndirectLighting( lightingTerms, combinerInput );
	    }

	    float4 color;
	    {
	      float3 vDiffuseAO = CalculateDiffuseAmbientOcclusion( combinerInput, lightingTerms );
	      lightingTerms.vIndirectDiffuse.rgb *= vDiffuseAO.rgb;
	      lightingTerms.vDiffuse.rgb *= lerp( float3( 1.0, 1.0, 1.0 ), vDiffuseAO.rgb, combinerInput.flAmbientOcclusionDirectDiffuse );

	      float3 vSpecularAO = CalculateSpecularAmbientOcclusion( combinerInput, lightingTerms );
	      lightingTerms.vIndirectSpecular.rgb *= vSpecularAO.rgb;
	      lightingTerms.vSpecular.rgb *= lerp( float3( 1.0, 1.0, 1.0 ), vSpecularAO.rgb, combinerInput.flAmbientOcclusionDirectSpecular );

	      float3 vDiffuse = ( ( lightingTerms.vDiffuse.rgb + lightingTerms.vIndirectDiffuse.rgb ) * combinerInput.vDiffuseColor.rgb ) + combinerInput.vEmissive.rgb;
	      float3 vSpecular = lightingTerms.vSpecular.rgb + lightingTerms.vIndirectSpecular.rgb;

	      #ifdef SURFACE_LIGHT_HOOK
	        vDiffuse += SurfaceLightTotal();
	      #endif

	      color = float4( vDiffuse + vSpecular, m.Opacity );
	    }


	    if ( g_bWireframeMode )
	      return g_vWireframeColor;

	    if( ToolsVis::WantsToolsVis() )
	      return ShadingModelStandard::DoToolsVis( color, m, lightingTerms );

	    if ( g_bFogEnabled )
	    {
	      color.rgb = Fog::Apply( m.WorldPosition, m.ScreenPosition.xy, color.rgb );
	    }

	    return color;
	  }

	float4 MainPs( PixelInput i ) : SV_Target0
	{
		float2 uv = i.vTextureCoords.xy;
		float4 color = g_tColor.Sample( g_sAniso, uv );
		float2 n = g_tNormal.Sample( g_sAniso, uv ).xy * 2.0 - 1.0;
		float3 tangentNormal = float3( n, sqrt( saturate( 1.0 - dot( n, n ) ) ) );
		float4 specular = g_tSpecular.Sample( g_sAniso, uv );
		float reflectance = saturate( dot( specular.rgb, g_vSpecResponse.rgb ) * g_vSpecResponse.a );
		float exponent = max( 0.0, specular.a * g_flSpecFalloff );
		Material m = Material::Init( i );
		m.Albedo = color.rgb;
		m.Opacity = color.a;
		m.Roughness = saturate( pow( 2.0 / (exponent + 2.0), 0.25 ) );
		m.Normal = normalize( tangentNormal.x * i.vTangentUWs + tangentNormal.y * i.vTangentVWs + tangentNormal.z * normalize( i.vNormalWs.xyz ) );
		return ShadeGtaWorld( m, reflectance );
	}
}
