using System;
using System.IO;
using System.Linq;
using Sandbox;

namespace GtaV;

internal sealed record MapInstanceBatch( string ModelPath, BBox Bounds, float Distance, Transform[] Transforms, ReadOnlyMemory<uint> Tints )
{
	internal static MapInstanceBatch Read( BinaryReader packet )
	{
		var path = packet.Text();
		var bounds = new BBox( packet.Vector(), packet.Vector() );
		float distance = packet.ReadSingle();
		int count = packet.ReadInt32();
		var tints = count < 0 ? new uint[~count] : [];
		var transforms = new Transform[count < 0 ? ~count : count];
		for ( int i = 0; i < transforms.Length; i++ )
		{
			var position = packet.Vector() * PacketReader.UnitsPerMetre;
			var forward = packet.Vector();
			var left = packet.Vector();
			var up = packet.Vector();
			var rotation = forward.LengthSquared > 0 && up.LengthSquared > 0
				? Rotation.LookAt( forward.Normal, up.Normal ) : Rotation.Identity;
			transforms[i] = new Transform( position, rotation, new Vector3(
				Vector3.Dot( forward, rotation.Forward ),
				Vector3.Dot( left, rotation.Left ),
				Vector3.Dot( up, rotation.Up ) ) );
			if ( tints.Length != 0 )
				tints[i] = packet.ReadUInt32();
		}
		return new( path, bounds, distance, transforms, tints );
	}

	internal sealed class RenderBatch
	{
		readonly SceneObject[] objects;

		internal RenderBatch( SceneWorld world, MapInstanceBatch batch, Model model )
		{
			var packed = batch.Tints.Span;
			var colors = new Color[packed.Length];
			for ( int i = 0; i < packed.Length; i++ )
			{
				uint rgb = packed[i];
				colors[i] = new Color32( (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255 );
			}

			if ( model.BoneCount == 0 && !model.Materials.Any( material => material.Flags.IsTranslucent ) )
			{
				var instances = new SceneModelInstances( world, model );
				instances.SetInstances( batch.Transforms, colors );
				objects = [instances];
				return;
			}

			objects = new SceneObject[batch.Transforms.Length];
			for ( int i = 0; i < objects.Length; i++ )
			{
				objects[i] = new SceneObject( world, model, batch.Transforms[i] );
				if ( colors.Length > 0 ) objects[i].ColorTint = colors[i];
			}
		}

		internal void Delete()
		{
			foreach ( var obj in objects ) obj.Delete();
		}
	}
}
