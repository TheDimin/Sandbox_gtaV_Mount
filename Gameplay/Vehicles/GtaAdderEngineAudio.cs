using System;
using System.Threading.Tasks;
using GtaV.ManagedReader;
using Sandbox;
using Sandbox.Diagnostics;

namespace GtaV;

public sealed class GtaAdderEngineAudio : Component, Sandbox.Internal.IUpdateSubscriber
{
	static readonly Logger AudioLog = new( nameof( GtaAdderEngineAudio ) );

	[Property] public Vector2 Controls { get; set; }
	[Property] public float Volume { get; set; } = 1f;
	[Property] public string VehicleModel { get; set; } = "adder";
	public bool HasEngineLayers => (Sandbox.Mounting.Directory.Get( "gtav" ) as GtaMount)?.HasEngineLayers( VehicleModel ) == true;

	[Property] public bool Failed { get; private set; }

	Task<GranularEngineMixer> request;
	Component smodEmitter;
	Component smodExhaust;
	PropertyDescription smodVolume;
	PropertyDescription smodControls;
	PropertyDescription smodFailed;
	PropertyDescription smodPlaying;

	public bool UsesSmod => smodEmitter.IsValid();
	public bool IsPlaying => UsesSmod && smodPlaying.GetValue( smodEmitter ) is true;

	protected override void OnUpdate()
	{
		if ( Failed || Application.IsHeadless ) return;
		if ( !UsesSmod )
		{
			var mount = Sandbox.Mounting.Directory.Get( "gtav" ) as GtaMount;
			request ??= mount?.ReadGranularAudioAsync( VehicleModel );
			if ( request is { IsCompleted: false } ) return;
			if ( request is not { IsCompletedSuccessfully: true, Result: { } profile } || !TryStartSmod( profile ) )
			{
				if ( request is { IsFaulted: true } )
					AudioLog.Warning( request.Exception.GetBaseException(), $"Could not load GTA granular engine audio for {VehicleModel}." );
				else if ( request is { IsCompletedSuccessfully: true, Result: not null } )
					AudioLog.Warning( $"Could not start SMod granular engine audio for {VehicleModel}." );
				Failed = true;
				return;
			}
		}

		if ( smodFailed.GetValue( smodEmitter ) is true || (smodExhaust.IsValid() && smodFailed.GetValue( smodExhaust ) is true) )
		{
			Release();
			Failed = true;
			return;
		}

		smodVolume.SetValue( smodEmitter, Volume );
		smodControls.SetValue( smodEmitter, Controls );
		if ( smodExhaust.IsValid() )
		{
			smodVolume.SetValue( smodExhaust, Volume );
			smodControls.SetValue( smodExhaust, Controls );
		}
	}

	bool TryStartSmod( GranularEngineMixer profile )
	{
		var type = Game.TypeLibrary.GetType( "Smod.ProceduralAudioEmitter", exactFullName: true );
		var source = type?.GetProperty( "RenderControlledSamples" );
		smodControls = type?.GetProperty( "Controls" );
		smodVolume = type?.GetProperty( "Volume" );
		smodFailed = type?.GetProperty( "Failed" );
		smodPlaying = type?.GetProperty( "IsPlaying" );
		if ( source is null || smodControls is null || smodVolume is null || smodFailed is null || smodPlaying is null ) return false;

		var engine = profile.CreateVoice( 0.20f, true, GranularEngineMixer.Source.Engine );
		var exhaust = profile.CreateVoice( 0.20f, true, GranularEngineMixer.Source.Exhaust );
		var primary = engine ?? profile.CreateVoice( 0.20f, true );
		if ( primary is null ) return false;
		smodEmitter = CreateOutput( primary, "engine" );
		if ( !smodEmitter.IsValid() ) return false;
		if ( engine is not null && exhaust is not null )
		{
			smodExhaust = CreateOutput( exhaust, "exhaust" );
			if ( !smodExhaust.IsValid() )
			{
				smodEmitter.GameObject.Destroy();
				smodEmitter = null;
				return false;
			}
		}
		return true;

		Component CreateOutput( GranularEngineMixer voice, string bone )
		{
			var output = new GameObject( GameObject, false, $"SMod {bone} output" );
			output.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
			output.LocalTransform = global::Transform.Zero;
			if ( GameObject.Parent is { } vehicle )
			{
				foreach ( var renderer in vehicle.GetComponentsInChildren<ModelRenderer>() )
				{
					int index = renderer.Model?.Bones.GetBone( bone )?.Index ?? -1;
					if ( index < 0 ) continue;
					output.WorldPosition = renderer.WorldTransform.PointToWorld( renderer.Model.GetBoneTransform( index ).Position );
					break;
				}
			}
			var emitter = output.Components.Create( type );
			if ( !emitter.IsValid() )
			{
				output.Destroy();
				return null;
			}
			source.SetValue( emitter, (Action<short[], int, Vector2>)((samples, count, controls) => voice.Render( samples.AsSpan( 0, count ), controls.x, controls.y )) );
			smodControls.SetValue( emitter, Controls );
			smodVolume.SetValue( emitter, Volume );
			output.Enabled = true;
			return emitter;
		}
	}

	protected override void OnDisabled() => Release();
	protected override void OnDestroy() => Release();

	void Release()
	{
		if ( smodEmitter.IsValid() ) smodEmitter.GameObject.Destroy();
		if ( smodExhaust.IsValid() ) smodExhaust.GameObject.Destroy();
		smodEmitter = null;
		smodExhaust = null;
		request = null;
	}
}
