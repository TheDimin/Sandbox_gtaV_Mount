using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Sandbox;
using Sandbox.UI;
using TravelMenu = Sandbox.UI.Menu;

namespace Sandbox.Mounting;

public interface IStreamedTransitionSource
{
	IDisposable ReserveDestination( Vector3 position );
	bool IsDestinationReady( Vector3 position );
}

public sealed class StreamedTransition : Component, Component.IPressable, Component.ITriggerListener
{
	const float VehicleFadeToBlackSeconds = 0.15f;
	const int VehicleBlackHoldMilliseconds = 250;
	const float VehicleFadeFromBlackSeconds = 0.2f;

	[Property] public Component StreamingSource { get; set; }
	[Property] public GameObject Destination { get; set; }
	[Property] public string Label { get; set; } = "Travel";
	[Property] public bool WalkThrough { get; set; }
	[Property] public List<GameObject> AdditionalDestinations { get; set; } = new();

	bool busy;
	TravelMenu activeMenu;
	PlayerController menuPlayer;

	bool IPressable.CanPress( IPressable.Event e ) => CanTravel( e.Source as PlayerController );
	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e ) =>
		new IPressable.Tooltip( busy ? "Loading destination" : Label, "door_open", null, !busy );

	bool IPressable.Press( IPressable.Event e ) => TryActivate( e.Source as PlayerController );

	bool TryActivate( PlayerController player )
	{
		if ( !CanTravel( player ) ) return false;
		if ( AdditionalDestinations is { Count: > 0 } )
		{
			var destinations = new[] { Destination }.Concat( AdditionalDestinations )
				.Where( x => x.IsValid() && x.Scene == Scene ).Distinct().ToArray();
			if ( destinations.Length == 0 || activeMenu?.IsOpen == true ) return false;
			var host = Scene.CreateObject();
			host.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
			var anchor = host.AddComponent<ScreenPanel>().GetPanel();
			var menu = activeMenu = new TravelMenu();
			menuPlayer = player;
			foreach ( var destination in destinations )
				menu.AddOption( destination.Name, "elevator", () => _ = TravelAsync( player, destination ) );
			menu.Closed += _ => { activeMenu = null; menuPlayer = null; host.Destroy(); };
			menu.Open( anchor, Popup.PositionMode.UnderMouse );
		}
		else _ = TravelAsync( player );
		return true;
	}

	async void ITriggerListener.OnTriggerEnter( Collider other )
	{
		if ( !WalkThrough || other.GameObject.Root.GetComponent<PlayerController>() is not { } player || !CanTravel( player ) ) return;
		await Task.Delay( 1 );
		await GameTask.MainThread();
		if ( IsValid && Enabled ) TryActivate( player );
	}

	protected override void OnUpdate()
	{
		if ( activeMenu?.IsOpen == true && !CanTravel( menuPlayer ) ) activeMenu.Close();
	}

	protected override void OnDisabled() => activeMenu?.Close();

	bool CanTravel( PlayerController player ) => !busy && player.IsValid() && !player.IsProxy
		&& player.Scene == Scene && player.WorldPosition.DistanceSquared( WorldPosition ) <= 120 * 120;

	public Task<bool> TravelAsync( PlayerController player ) => TravelAsync( player, Destination );

	Task<bool> TravelAsync( PlayerController player, GameObject destination )
	{
		if ( !CanTravel( player ) ) return Task.FromResult( false );
		return PrepareAsync( destination, landing =>
		{
			if ( !CanMove() ) return false;
			player.WorldPosition = landing.Position;
			player.EyeAngles = landing.Rotation.Angles();
			if ( player.Body.IsValid() ) player.Body.Velocity = 0;
			player.Transform.ClearInterpolation();
			return true;
		} );

		bool CanMove() => player.IsValid() && !player.IsProxy && player.Scene == Scene
			&& player.WorldPosition.DistanceSquared( WorldPosition ) <= 120 * 120;
	}

	public Task<bool> TravelVehicleAsync( GameObject vehicle, Func<bool> driverStillPresent )
	{
		if ( !CanMove() ) return Task.FromResult( false );
		return PrepareAsync( Destination, async landing =>
		{
			if ( !CanMove() ) return false;
			var overlay = Scene.CreateObject();
			overlay.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
			try
			{
				var screen = overlay.AddComponent<ScreenPanel>();
				screen.ZIndex = 10000;
				var cover = screen.GetPanel().AddChild<Panel>();
				cover.Style.Position = PositionMode.Absolute;
				cover.Style.Top = 0;
				cover.Style.Left = 0;
				cover.Style.Right = 0;
				cover.Style.Bottom = 0;
				cover.Style.BackgroundColor = Color.Black;
				cover.Style.PointerEvents = PointerEvents.None;
				await Fade( cover, 0, 1, VehicleFadeToBlackSeconds );
				if ( !IsValid || !Enabled || !CanMove() )
				{
					await Fade( cover, 1, 0, VehicleFadeFromBlackSeconds );
					return false;
				}
				var groundOffset = MathF.Max( 0, vehicle.WorldPosition.z - vehicle.GetBounds().Mins.z );
				vehicle.WorldPosition = landing.Position + Vector3.Up * groundOffset;
				vehicle.WorldRotation = landing.Rotation;
				if ( vehicle.GetComponent<Rigidbody>() is { } body )
				{
					body.Velocity = 0;
					body.AngularVelocity = 0;
				}
				vehicle.Transform.ClearInterpolation();
				await Task.Delay( VehicleBlackHoldMilliseconds );
				await GameTask.MainThread();
				await Fade( cover, 1, 0, VehicleFadeFromBlackSeconds );
				return true;
			}
			finally { if ( overlay.IsValid() ) overlay.Destroy(); }
		} );

		bool CanMove() => vehicle.IsValid() && !vehicle.IsProxy && vehicle.Scene == Scene
			&& vehicle.WorldPosition.DistanceSquared( WorldPosition ) <= 384 * 384
			&& driverStillPresent();
	}

	async Task Fade( Panel cover, float from, float to, float duration )
	{
		var timer = Stopwatch.StartNew();
		while ( cover.IsValid )
		{
			float fraction = Math.Clamp( (float)timer.Elapsed.TotalSeconds / duration, 0, 1 );
			cover.Style.Opacity = from + (to - from) * fraction;
			if ( fraction >= 1 ) return;
			await Task.Delay( 16 );
			await GameTask.MainThread();
		}
	}

	public Task<bool> PrepareAsync( Func<Transform, bool> move ) => PrepareAsync( Destination, move );

	Task<bool> PrepareAsync( GameObject destination, Func<Transform, bool> move )
		=> PrepareAsync( destination, landing => Task.FromResult( move( landing ) ) );

	async Task<bool> PrepareAsync( GameObject destination, Func<Transform, Task<bool>> move )
	{
		if ( busy || !destination.IsValid() || destination.Scene != Scene || !StreamingSource.IsValid()
			|| StreamingSource.Scene != Scene || StreamingSource is not IStreamedTransitionSource streaming ) return false;

		busy = true;
		try
		{
			var position = destination.WorldPosition;
			using var reservation = streaming.ReserveDestination( position );
			var timer = Stopwatch.StartNew();
			while ( IsValid && Enabled && destination.IsValid() && StreamingSource.IsValid() && timer.Elapsed.TotalSeconds < 20 )
			{
				if ( streaming.IsDestinationReady( position ) )
				{
					var floor = Scene.Trace.Ray( position + Vector3.Up * 24, position - Vector3.Up * 72 ).Run();
					if ( floor.Hit && !floor.StartedSolid && floor.Normal.z >= .6f )
						return await move( new Transform( floor.EndPosition + Vector3.Up, destination.WorldRotation ) );
				}
				await Task.Delay( 25 );
				await GameTask.MainThread();
			}
			return false;
		}
		finally { busy = false; }
	}
}
