using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Sandbox;

namespace GtaV;

internal sealed class GtaFoliage
{
	const string GroupTag = "gta-foliage-volumes";
	static readonly ConditionalWeakTable<Model, GtaFoliage> ByModel = new();
	readonly record struct Volume( Vector3 Start, Vector3 End, float Radius, bool Conceals );
	readonly Volume[] volumes;

	GtaFoliage( Volume[] volumes ) => this.volumes = volumes;

	internal static GtaFoliage Read( BinaryReader data )
	{
		int count = data.ReadInt32();
		if ( count == 0 ) return null;
		const int volumeSize = 7 * sizeof(float) + sizeof(bool);
		if ( count < 0 || count > (data.BaseStream.Length - data.BaseStream.Position) / volumeSize )
			throw new InvalidDataException( "Invalid GTA foliage volume count." );
		var volumes = new Volume[count];
		for ( int i = 0; i < count; i++ )
		{
			var start = data.Vector() * PacketReader.UnitsPerMetre;
			var end = data.Vector() * PacketReader.UnitsPerMetre;
			volumes[i] = new( start, end, data.ReadSingle() * PacketReader.UnitsPerMetre, data.ReadBoolean() );
		}
		return new( volumes );
	}

	internal void Store( Model model ) => ByModel.Add( model, this );
	internal static bool HasVolumes( Model model ) => model is not null && ByModel.TryGetValue( model, out _ );

	internal static GameObject Attach( GameObject root, Model model )
	{
		if ( model is null || !ByModel.TryGetValue( model, out var foliage ) ) return null;

		var group = new GameObject( root, false, "Foliage contact" ) { IsStatic = root.IsStatic };
		group.Tags.Add( GroupTag );
		foreach ( var volume in foliage.volumes )
		{
			var child = new GameObject( group, true, "Foliage volume" ) { IsStatic = root.IsStatic };
			child.Tags.Add( "foliage-contact" );
			if ( volume.Conceals ) child.Tags.Add( "foliage-concealment" );
			if ( volume.Start == volume.End )
			{
				var sphere = child.AddComponent<SphereCollider>();
				sphere.Center = volume.Start;
				sphere.Radius = volume.Radius;
				sphere.IsTrigger = true;
			}
			else
			{
				var capsule = child.AddComponent<CapsuleCollider>();
				capsule.Start = volume.Start;
				capsule.End = volume.End;
				capsule.Radius = volume.Radius;
				capsule.IsTrigger = true;
			}
		}
		group.Enabled = true;
		return group;
	}

	internal static void Detach( GameObject root ) => root.Children.FirstOrDefault( child => child.Tags.Has( GroupTag ) )?.Destroy();

	internal static void DetachAll( GameObject root )
	{
		foreach ( var group in root.GetComponentsInChildren<Collider>( true )
			.Where( IsVolume ).Select( x => x.GameObject.Parent ).Distinct().ToArray() )
			if ( group.IsValid() && group.Tags.Has( GroupTag ) ) group.Destroy();
	}

	internal static bool IsVolume( Collider source ) => (source is SphereCollider or CapsuleCollider) && source.IsTrigger
		&& source.GameObject.Parent?.Tags.Has( GroupTag ) == true;

	internal static void CopyVolume( Collider source, GameObject parent, in Transform transform )
	{
		var child = new GameObject( parent, false, source.GameObject.Name ) { IsStatic = parent.IsStatic || source.GameObject.IsStatic };
		child.WorldTransform = transform.ToWorld( source.WorldTransform );
		child.Tags.Add( "foliage-contact" );
		if ( source.Tags.Has( "foliage-concealment" ) ) child.Tags.Add( "foliage-concealment" );
		if ( source is SphereCollider sphere )
		{
			var copy = child.AddComponent<SphereCollider>();
			copy.Center = sphere.Center;
			copy.Radius = sphere.Radius;
			copy.IsTrigger = true;
		}
		else if ( source is CapsuleCollider capsule )
		{
			var copy = child.AddComponent<CapsuleCollider>();
			copy.Start = capsule.Start;
			copy.End = capsule.End;
			copy.Radius = capsule.Radius;
			copy.IsTrigger = true;
		}
		child.Enabled = true;
	}
}
