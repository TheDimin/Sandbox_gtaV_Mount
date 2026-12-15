namespace GtaV.ManagedReader;

internal static class VehicleWheelMass
{
	internal static float Kilograms( float vehicleMass, float wheelRadiusMetres )
	{
		const float standardMass = 5f;
		if ( vehicleMass >= 4000f && wheelRadiusMetres > 0.7f ) return 500f;
		if ( vehicleMass <= standardMass ) return vehicleMass / 4f;
		return standardMass;
	}
}
