float3 PanelDentOffset( float3 position, float4 dent, float3 direction, float3 radius )
{
	if ( dent.w <= 0 ) return 0;
	float3 delta = position - dent.xyz;
	float weight = 1.0 - smoothstep( 0.0, 1.0, length( delta / radius ) );
	return direction * dent.w * weight;
}
float3 DeformVehiclePanel( float3 p, float4 frontDent, float4 rearDent, float4 leftDent, float4 rightDent, float4 roofDent )
{
	return p
		+ PanelDentOffset( p, frontDent, float3( 0, -1, 0.18 ), float3( 48,44,36 ) )
		+ PanelDentOffset( p, rearDent, float3( 0, 1, 0.18 ), float3( 48,44,36 ) )
		+ PanelDentOffset( p, leftDent, float3( 1, 0, 0.08 ), float3( 30,42,26 ) )
		+ PanelDentOffset( p, rightDent, float3( -1, 0, 0.08 ), float3( 30,42,26 ) )
		+ PanelDentOffset( p, roofDent, float3( 0, 0, -1 ), float3( 35,46,28 ) );
}
