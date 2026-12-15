using System;
using System.Collections.Generic;
using System.IO;
using Sandbox;
using Sandbox.Mapping;

namespace Sandbox.Mounting;

public sealed class StreamedDoorLocks : Component
{
	public sealed class Placement
	{
		[Property] public string Model { get; set; }
		[Property] public Vector3 Position { get; set; }
	}

	[Property] public List<Placement> Doors { get; set; } = new();
	RealTimeUntil nextCheck;

	protected override void OnUpdate()
	{
		if ( !nextCheck || IsProxy ) return;
		nextCheck = .25f;
		foreach ( var door in Scene.GetAllComponents<Door>() )
		{
			if ( door.IsLocked || door.GetComponent<ModelRenderer>()?.Model is not { } model ) continue;
			var name = Path.GetFileNameWithoutExtension( model.Name );
			foreach ( var placement in Doors )
			{
				if ( placement is null || door.WorldPosition.DistanceSquared( placement.Position ) > 16 * 16
					|| !string.Equals( name, placement.Model, StringComparison.OrdinalIgnoreCase ) ) continue;
				door.Close();
				door.IsLocked = true;
				break;
			}
		}
	}
}
