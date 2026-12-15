using Sandbox;

namespace GtaV;

[AssetType( Name = "Mounted Vehicle Options", Extension = "vehicleoptions", Flags = AssetTypeFlags.NoEmbedding )]
public sealed class MountedVehicleOptions : GameResource
{
	public sealed record Option( string Category, string Group, string Name, string Id, uint? Argb = null, string ModelPath = null, string SoundPath = null );

	public Option[] Options { get; set; } = [];

	public float BodyHealth { get; set; }
	public float? CollisionDamageMultiplier { get; set; }
	public float? WeaponDamageMultiplier { get; set; }
}
