using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Sandbox;

namespace Sandbox.Mounting;

public interface IGtaWorldSource
{
	IGtaWorldSession StartStreaming( GameObject root );
	float? GetWeatherRain( string preset ) => null;
}

public interface IGtaWorldSession : System.IDisposable
{
	bool IsCollisionReady( Vector3 worldPosition );
	void SetMapMode( GtaWorldMapMode mode ) { }
	void SetTimeOfDay( float hours ) { }
	void SetCameraView( Vector3 forward ) { }
	void SetCollisionTrajectories( IReadOnlyList<(Vector3 Position, Vector3 Velocity)> trajectories ) { }
	void SetNavigationDestinations( IReadOnlyList<Vector3> positions ) { }
	void SetNavigationPortalPositions( IReadOnlyList<Vector3> positions ) { }
	void SetWorldVariants( string active, IReadOnlyList<GtaWorldVariant> variants ) { }
	void Update( Vector3? camera, IReadOnlyList<Vector3> physics, IReadOnlyList<Vector3> interactions );
	void Update( Vector3 camera, Vector3? physics ) => Update( camera, physics.HasValue ? [physics.Value] : [camera], physics.HasValue ? [physics.Value] : [] );
}

public enum GtaWorldMapMode
{
	Online,
	Story
}

public sealed class GtaWorldVariant
{
	[Property] public string Name { get; set; }
	[Property] public List<string> Maps { get; set; } = new();
	[Property] public List<string> Collision { get; set; } = new();
}

public sealed class GtaWorld : Component, Component.ExecuteInEditor, IStreamedTransitionSource
{
	[Property] public float TimeOfDay { get; set; } = 12f;
	[Property] public bool IsWinter { get; set; }
	[Property, Range( 0f, 1f )] public float VehicleWetness { get; set; }
	[Property] public string VehicleWetnessPreset { get; set; }

	[Property] public GtaWorldMapMode MapMode { get; set; }

	[Property] public GameObject PhysicsFocus { get; set; }

	[Property, Range( 0, 23 )] public int VehiclePopulationHour { get; set; } = 12;
	[Property] public string ActiveVariant { get; set; }
	[Property] public List<GtaWorldVariant> Variants { get; set; } = new();

	public System.IDisposable ReserveDestination( Vector3 position ) => GtaWorldStreamingSystem.ForScene( Scene ).ReserveDestination( position );
	public bool IsDestinationReady( Vector3 position ) => GtaWorldStreamingSystem.ForScene( Scene ).IsCollisionReady( position );

	protected override void OnEnabled() => GtaWorldStreamingSystem.ForScene( Scene ).Attach( this );
	protected override void OnDisabled() => GtaWorldStreamingSystem.ForScene( Scene ).Detach( this );
}

public sealed class GtaWorldStreamingSystem
{
	[ConVar( "gtav_lod_debug", Help = "Show resident and visible GTA placements by camera distance and authored LOD." )]
	public static bool LodDebug { get; set; }

	[ConVar( "gtav_lod_scale", Min = 0.1f, Max = 10f, Help = "Multiplier for authored GTA render LOD distances." )]
	public static float LodScale { get; set; } = 1.2f;
	GtaWorld world;
	BaseGameMount mount;
	IGtaWorldSession session;
	Task<BaseGameMount> mountRequest;

	static readonly ConditionalWeakTable<Scene, GtaWorldStreamingSystem> Systems = new();
	readonly Scene scene;

	GtaWorldStreamingSystem( Scene scene ) => this.scene = scene;

	internal static GtaWorldStreamingSystem ForScene( Scene scene ) =>
		Systems.GetValue( scene, static key => new GtaWorldStreamingSystem( key ) );

	internal static float GetVehicleWetness( Scene scene )
	{
		if ( !Systems.TryGetValue( scene, out var system ) || system.world is not { } world ) return 0f;
		if ( !string.IsNullOrWhiteSpace( world.VehicleWetnessPreset ) &&
			Directory.Get( "gtav" ) is IGtaWorldSource source &&
			source.GetWeatherRain( world.VehicleWetnessPreset.Trim() ) is { } rain ) return rain;
		return world.VehicleWetness;
	}

	public bool IsCollisionReady( Vector3 worldPosition ) => session?.IsCollisionReady( worldPosition ) == true;

	internal void Attach( GtaWorld component )
	{
		if ( world != component && world is not null ) Detach( world );
		world = component;
		if ( hook is null )
			hook = scene.AddHook( GameObjectSystem.Stage.FinishUpdate, 0, Update, nameof( GtaWorldStreamingSystem ), "Stream mounted world" );
	}

	System.IDisposable hook;

	internal void Detach( GtaWorld component )
	{
		if ( world != component ) return;
		hook?.Dispose();
		hook = null;
		mount = null;
		mountRequest = null;
		world = null;
		seen.Clear();
		EndSession();
	}

	void EndSession()
	{
		foreach ( var portal in portals ) portal.Clear();
		portals.Clear();
		activePortals.Clear();
		var previous = session;
		session = null;
		previous?.Dispose();
	}

	readonly List<Vector3> physics = new();
	readonly List<Vector3> interactions = new();
	readonly List<(Vector3 Position, Vector3 Velocity)> trajectories = new();
	readonly List<Vector3> portalDestinations = new();
	readonly List<GtaNavigationPortal> portals = new();
	readonly List<GtaNavigationPortal> activePortals = new();
	readonly HashSet<GameObject> seen = new();

	readonly List<Vector3> destinations = new();

	internal System.IDisposable ReserveDestination( Vector3 position )
	{
		destinations.Add( position );
		return new DestinationReservation( destinations, position );
	}

	sealed class DestinationReservation( List<Vector3> destinations, Vector3 position ) : System.IDisposable
	{
		bool released;
		public void Dispose()
		{
			if ( released ) return;
			released = true;
			destinations.Remove( position );
		}
	}

	void AddFocus( GameObject obj, Rigidbody body, bool interaction )
	{
		if ( interaction ) interactions.Add( obj.WorldPosition );
		if ( !seen.Add( obj ) ) return;
		var position = obj.WorldPosition;
		physics.Add( position );
		if ( !body.IsValid() ) return;

		var velocity = body.Velocity;
		float minimumSpeed = interaction ? 1f : 39.37008f;
		if ( velocity.LengthSquared <= minimumSpeed * minimumSpeed ) return;
		trajectories.Add( (position, velocity) );
		var ahead = (velocity * 0.5f).ClampLength( 3000 );
		if ( ahead.LengthSquared >= 78.74016f * 78.74016f ) physics.Add( position + ahead );
	}

	internal static CameraComponent GetViewCamera( Scene scene )
	{
		if ( Application.IsDedicatedServer ) return null;
		if ( !scene.IsEditor ) return scene.Camera;

		CameraComponent fallback = null;
		foreach ( var camera in scene.GetAllComponents<CameraComponent>() )
		{
			if ( camera.CustomSize is not { x: > 0, y: > 0 } ) continue;
			if ( camera.GameObject.Tags.Has( "selected_scene_viewport" ) ) return camera;
			if ( camera.GameObject.Name == "editor_camera" ) fallback ??= camera;
		}
		return fallback ?? scene.Camera;
	}

	void Update()
	{
		var current = Directory.Get( "gtav" );
		if ( current != mount || current?.IsMounted != true )
		{
			EndSession();
			mount = current;
		}
		if ( current?.IsMounted != true )
		{
			if ( current?.IsInstalled == true && Networking.IsActive && !Networking.IsHost && mountRequest is null )
				mountRequest = Directory.Mount( "gtav" );
			return;
		}
		mountRequest = null;
		if ( current is not IGtaWorldSource source ) return;
		var camera = GetViewCamera( scene );
		physics.Clear();
		interactions.Clear();
		trajectories.Clear();
		seen.Clear();
		bool host = !scene.IsEditor && (Networking.IsHost || Application.IsDedicatedServer);
		if ( world.PhysicsFocus.IsValid() )
			AddFocus( world.PhysicsFocus, world.PhysicsFocus.GetComponent<Rigidbody>(), true );
		if ( !scene.IsEditor && (host || !world.PhysicsFocus.IsValid()) )
			foreach ( var player in scene.GetAllComponents<PlayerController>() )
				if ( host || !player.IsProxy ) AddFocus( player.GameObject, player.GetComponent<Rigidbody>(), true );
		if ( host )
			foreach ( var body in scene.GetAllComponents<Rigidbody>() )
				if ( body.MotionEnabled && !body.Sleeping && !body.IsProxy ) AddFocus( body.GameObject, body, false );
		if ( physics.Count == 0 && camera.IsValid() && scene.IsEditor )
			AddFocus( camera.GameObject, null, true );
		if ( session is null )
		{
			session = source.StartStreaming( world.GameObject );
			portals.AddRange( GtaNavigationPortal.Find( scene, world ) );
			session.SetNavigationPortalPositions( portals.SelectMany( portal => portal.Positions ).Distinct().ToArray() );
		}
		portalDestinations.Clear();
		activePortals.Clear();
		foreach ( var portal in portals )
		{
			if ( portal.Prepare( physics, portalDestinations ) ) activePortals.Add( portal );
		}
		portalDestinations.AddRange( destinations );
		physics.AddRange( portalDestinations );
		session.SetCameraView( camera.IsValid() ? camera.WorldRotation.Forward : default );
		session.SetCollisionTrajectories( trajectories );
		session.SetNavigationDestinations( portalDestinations );
		session.SetTimeOfDay( world.TimeOfDay );
		session.SetMapMode( world.MapMode );
		session.SetWorldVariants( world.ActiveVariant, world.Variants );
		session.Update( camera.IsValid() ? camera.WorldPosition : null, physics, interactions );
		foreach ( var portal in activePortals ) portal.Publish();
	}
}
