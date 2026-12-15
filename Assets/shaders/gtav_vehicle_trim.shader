import sbox.surface.v1;
#include "gtav_panel_damage.hlsl"
#include "gtav_vehicle_dirt.hlsl"
#include "gtav_panel_scuff.hlsl"

[Attribute( "VehicleFrontDent" )] float4 g_vFrontDent;
[Attribute( "VehicleRearDent" )] float4 g_vRearDent;
[Attribute( "VehicleLeftDent" )] float4 g_vLeftDent;
[Attribute( "VehicleRightDent" )] float4 g_vRightDent;
[Attribute( "VehicleRoofDent" )] float4 g_vRoofDent;

[Attribute( "VehicleFrontScuff" )] float4 g_vFrontScuff;
[Attribute( "VehicleRearScuff" )] float4 g_vRearScuff;
[Attribute( "VehicleLeftScuff" )] float4 g_vLeftScuff;
[Attribute( "VehicleRightScuff" )] float4 g_vRightScuff;
[Attribute( "VehicleRoofScuff" )] float4 g_vRoofScuff;

[Attribute( "VehicleScratch0" )] float4 g_vScratch0;
[Attribute( "VehicleScratch1" )] float4 g_vScratch1;
[Attribute( "VehicleScratch2" )] float4 g_vScratch2;
[Attribute( "VehicleScratch3" )] float4 g_vScratch3;
[Attribute( "VehicleScratch4" )] float4 g_vScratch4;
[Attribute( "VehicleScratch5" )] float4 g_vScratch5;
[Attribute( "VehicleScratch6" )] float4 g_vScratch6;
[Attribute( "VehicleScratch7" )] float4 g_vScratch7;
[Attribute( "VehicleScrapeAxis0" )] float4 g_vScrapeAxis0;
[Attribute( "VehicleScrapeAxis1" )] float4 g_vScrapeAxis1;
[Attribute( "VehicleScrapeAxis2" )] float4 g_vScrapeAxis2;
[Attribute( "VehicleScrapeAxis3" )] float4 g_vScrapeAxis3;
[Attribute( "VehicleScrapeAxis4" )] float4 g_vScrapeAxis4;
[Attribute( "VehicleScrapeAxis5" )] float4 g_vScrapeAxis5;
[Attribute( "VehicleScrapeAxis6" )] float4 g_vScrapeAxis6;
[Attribute( "VehicleScrapeAxis7" )] float4 g_vScrapeAxis7;

[Attribute( "GtaRunningLamps" )] float4 g_vGtaRunningLamps;
[Attribute( "GtaBrakeLamps" )] float4 g_vGtaBrakeLamps;
[Attribute( "GtaRightReverseLamp" )] float g_flGtaRightReverseLamp;
[Attribute( "GtaHeadLampTint" )] float4 g_vGtaHeadLampTint;
[Attribute( "GtaWheelReflectionReduction" )] float g_flGtaWheelReflectionReduction;
[Attribute( "GtaWheelReflectionTintDelta" )] float3 g_vGtaWheelReflectionTintDelta;
[Attribute( "GtaWheelColor" )] float4 g_vGtaWheelColor;
[Attribute( "GtaVehicleShadingDebug" )] float g_flVehicleShadingDebug;
[Attribute( "GtaMountedVehicleDirt" )] float4 g_vMountedVehicleDirt;

public struct VehicleTrimVaryings
{
	public float3 PanelPosition;
	public float4 MeshColor : COLOR0;
}

[Features( FeatureSet.Sbox ), VertexLayout( VertexLayout.Standard ), Stream( Stream.Color ), Stream( Stream.SecondaryUv ), ShaderFlag( "NeedsLightProbe" )]
public struct VehicleTrim : ISurface
{
	public typealias Varyings = VehicleTrimVaryings;

	[Opacity, Srgb] Texture2D Color;
	Texture2D Normal;
	Texture2D TrimDetailNormal;
	float4 TrimDetailSettings = 0;
	Texture2D Specular;
	Texture2D TrimDirt;
	[Color] float3 ColorTint = float3( 1, 1, 1 );
	float UseGtaMaps = 0;

	float PackedTireSpecular = 0;
	bool WheelPaint = false;
	float WheelMetalness = 0.9;
	float4 PackedWideSpecular = 0;
	float VehicleLamp = 0;
	float VehicleEmissiveMultiplier = 0;
	float SpecularFalloff = 100;
	float TrimFresnel = -1;
	float4 SpecularResponse = float4( 1, 0, 0, 0.125 );
	float OpacityScale = 1;
	[Group( "Dirt" )] bool TrimDirtMap = false;
	[Group( "Dirt" ), Range( 0, 1 )] float TrimDirtLevel = 0;
	[Group( "Dirt" ), Range( 0, 1 )] float TrimDirtWetness = 0;
	[Group( "Dirt" ), Range( 0, 1 )] float TrimDirtTintScale = 1;
	float4 TrimDirtColor = float4( 0.231372, 0.223529, 0.203921, 0.0 );
	[Feature, AlphaTest] bool AlphaTest;
	[Feature, Blend( BlendMode.Alpha )] bool Translucent;

	public float3 Displace( VertexSurfaceInput v )
	{
		return DeformVehiclePanel( v.Position, g_vFrontDent, g_vRearDent, g_vLeftDent, g_vRightDent, g_vRoofDent );
	}

	public void Vertex( inout WorldVertexInput v, inout Varyings varyings )
	{
		varyings.PanelPosition = v.ObjectPosition;
	}

	public void Evaluate( SurfaceInput<Varyings> i, inout SurfaceOutput m )
	{
		float4 color = i.Sample( Color, i.Uv );
		float3 tint = WheelPaint && g_vGtaWheelColor.w > 0.5 ? g_vGtaWheelColor.rgb : ColorTint;
		m.Albedo = color.rgb * tint;
		if ( VehicleEmissiveMultiplier > 0.0 )
			m.Emission = m.Albedo * (VehicleEmissiveMultiplier * i.Varyings.MeshColor.r);
		if ( VehicleLamp > 0.5 )
		{

			uint lamp = (uint)round( i.Varyings.MeshColor.a * 255.0 );
			float strength = 0.0;
			if ( lamp >= 1 && lamp <= 4 ) strength = g_vGtaRunningLamps[lamp - 1];
			if ( lamp >= 9 && lamp <= 11 ) strength = g_vGtaBrakeLamps[lamp - 9];
			if ( lamp == 12 ) strength = g_vGtaBrakeLamps.w;
			if ( lamp == 13 ) strength = g_flGtaRightReverseLamp;
			float3 lampTint = lamp == 1 || lamp == 2 ? g_vGtaHeadLampTint.rgb : float3( 1, 1, 1 );
			m.Emission = color.rgb * lampTint * strength * i.Varyings.MeshColor.r;
		}
		m.Opacity = Translucent ? color.a * OpacityScale : 1;
		m.Coverage = AlphaTest ? color.a : 1;
		float4 normal = i.Sample( Normal, i.Uv );
		float2 rg = normal.rg * 2 - 1;
		float3 tangentNormal;
		bool isTire = PackedTireSpecular == 1.0;
		float vertexShade = PackedTireSpecular == 2.0 ? i.Varyings.MeshColor.r : 1.0;
		m.Albedo *= vertexShade;
		float2 packedResponse = 0.0;
		if ( UseGtaMaps > 0.5 )
		{

			m.Specular = SpecularResponse.a > 0.0;
			m.ScreenReflections = m.Specular;
			tangentNormal = float3( rg, sqrt( saturate( 1 - dot( rg, rg ) ) ) );
			float4 spec = i.Sample( Specular, i.Uv );

			bool usesPackedResponse = PackedTireSpecular > 0.0;
			packedResponse = spec.rg * spec.rg;
			float exponent = (usesPackedResponse ? packedResponse.y : spec.a) * SpecularFalloff;
			float intensity = usesPackedResponse ? packedResponse.x : dot( spec.rgb, SpecularResponse.rgb );
			float specularStrength = saturate( intensity * SpecularResponse.a );
			m.Roughness = lerp( 1.0, saturate( pow( 2.0 / (max( exponent, 0.0 ) + 2.0), 0.25 ) ), specularStrength );

			if ( usesPackedResponse )
			{
				if ( isTire && WheelMetalness > 0.0 )
				{

					float polish = smoothstep( 0.35, 0.75, spec.b ) * smoothstep( 0.15, 0.6, packedResponse.x )
						* smoothstep( 0.2, 0.65, packedResponse.y );
					m.Metalness = saturate( WheelMetalness ) * polish;

				float3 metalColor = spec.b * saturate( tint );
					m.Albedo = lerp( m.Albedo, metalColor, m.Metalness );
				}
			}
		}
		else
		{
			tangentNormal = normalize( float3( rg.x + rg.y, rg.x - rg.y, 1 - abs( rg.x ) - abs( rg.y ) ) );
			m.Roughness = max( 0.1, normal.b );
		}
		bool hasNormal = any( normal != 0.0 );
		[branch]
		if ( any( TrimDetailSettings.xy > 0.0 ) )
		{
			float4 detail = i.Sample( TrimDetailNormal, i.Uv2 * TrimDetailSettings.zw );
			if ( detail.a > 0.0 )
			{

				float2 detailXY = (detail.rg * 2.0 - 1.0) * TrimDetailSettings.xy;
				tangentNormal = hasNormal ? tangentNormal : float3( 0.0, 0.0, 1.0 );
				tangentNormal = normalize( float3( tangentNormal.xy + detailXY, max( tangentNormal.z, 1e-4 ) ) );
				hasNormal = true;
			}
		}
		if ( hasNormal )
			m.Normal = i.NormalFromMap( tangentNormal * 0.5 + 0.5 );
		[branch]
		if ( PackedWideSpecular.y > 0.0 && any( i.SunColor > 0.0 ) )
		{
			float3 toView = i.Orthographic ? -i.CameraDirection : i.View;
			float3 halfDirection = lerp( -i.SunDirection, float3( 0, 0, 1 ), PackedWideSpecular.z ) + toView;
			halfDirection *= rsqrt( max( dot( halfDirection, halfDirection ), 1e-8 ) );
			float exponent = PackedWideSpecular.x * packedResponse.y;
			float strength = PackedWideSpecular.y * packedResponse.x * color.r;
			float broadSpecular = pow( saturate( dot( m.Normal, halfDirection ) + 1e-8 ), exponent + 1e-8 ) * strength;
			m.Albedo += broadSpecular.xxx;
		}
		float3 dirtSettings = VehicleDirtSettings( float3( TrimDirtLevel, TrimDirtWetness, TrimDirtTintScale ), g_vMountedVehicleDirt );
		[branch]
		if ( TrimDirtMap && dirtSettings.x > 0.0 )
		{
			float3 mask = i.Sample( TrimDirt, i.Uv2 ).rgb;
			float level = saturate( dirtSettings.x );
			float coverage = lerp( mask.r, mask.b, saturate( dirtSettings.y ) ) * level;
			m.Albedo = lerp( m.Albedo, TrimDirtColor.rgb * dirtSettings.z, coverage );
		}
		m.AmbientOcclusion = 1;
		if ( (int)g_flVehicleShadingDebug == 7 )
		{
			m.Emission = m.Metalness.xxx;
			m.Albedo = 0.0;
			m.Specular = false;
			m.ScreenReflections = false;
		}
		if ( !Translucent && !AlphaTest && !isTire )
		{
			float3 position = i.Varyings.PanelPosition;
			float dentScuff = VehiclePanelScuff( position, g_vFrontScuff, g_vRearScuff, g_vLeftScuff, g_vRightScuff, g_vRoofScuff );
			float scratch = VehicleContactScuff( position, g_vScratch0, g_vScrapeAxis0.xyz );
			scratch = max( scratch, VehicleContactScuff( position, g_vScratch1, g_vScrapeAxis1.xyz ) );
			scratch = max( scratch, VehicleContactScuff( position, g_vScratch2, g_vScrapeAxis2.xyz ) );
			scratch = max( scratch, VehicleContactScuff( position, g_vScratch3, g_vScrapeAxis3.xyz ) );
			scratch = max( scratch, VehicleContactScuff( position, g_vScratch4, g_vScrapeAxis4.xyz ) );
			scratch = max( scratch, VehicleContactScuff( position, g_vScratch5, g_vScrapeAxis5.xyz ) );
			scratch = max( scratch, VehicleContactScuff( position, g_vScratch6, g_vScrapeAxis6.xyz ) );
			scratch = max( scratch, VehicleContactScuff( position, g_vScratch7, g_vScrapeAxis7.xyz ) );
			m.Albedo = lerp( m.Albedo, float3( 0.46, 0.47, 0.48 ), dentScuff );
			m.Albedo = lerp( m.Albedo, 0.10 + 0.55 * m.Albedo, scratch );
			m.Roughness = lerp( lerp( m.Roughness, 0.56, dentScuff ), 0.72, scratch );
		}
	}
}
