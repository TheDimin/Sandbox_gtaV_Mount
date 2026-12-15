float3 VehicleDirtSettings( float3 material, float4 vehicle )
{
	float3 settings = lerp( material, vehicle.xyz, saturate( vehicle.w ) );
	settings.y = max( settings.y, vehicle.y * saturate( -vehicle.w ) );
	return settings;
}
