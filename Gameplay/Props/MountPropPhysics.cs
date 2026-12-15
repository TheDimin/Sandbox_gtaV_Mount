using System.Runtime.CompilerServices;
using Sandbox;

namespace GtaV;

internal static class MountPropPhysics
{
#if GTAV_STOCK_ENGINE
	sealed class State { internal bool Enabled = true; }
	static readonly ConditionalWeakTable<Prop, State> states = new();
#endif

	internal static bool IsEnabled( Prop prop )
	{
#if GTAV_STOCK_ENGINE
		return states.GetOrCreateValue( prop ).Enabled;
#else
		return prop.PhysicsEnabled;
#endif
	}

	internal static void SetEnabled( Prop prop, bool enabled )
	{
#if GTAV_STOCK_ENGINE
		states.GetOrCreateValue( prop ).Enabled = enabled;
		if ( prop.Components.Get<ModelCollider>( true ) is { } collider ) collider.Enabled = enabled;
		if ( prop.Components.Get<Rigidbody>( true ) is { } body ) body.Enabled = enabled;
#else
		prop.PhysicsEnabled = enabled;
#endif
	}
}
