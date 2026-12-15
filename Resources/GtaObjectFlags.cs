using Sandbox;

namespace Sandbox.Mounting;

public sealed class GtaObjectFlags : Component
{
	[Property] public uint Placement { get; set; }
	[Property] public uint Archetype { get; set; }
}
