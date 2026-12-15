using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Sandbox;

namespace GtaV;

public sealed partial class GtaMount
{
	const int EmbeddedTextureBytesPerFrame = 4 * 1024 * 1024;
	const double EmbeddedTextureMillisecondsPerFrame = 1;
	readonly Dictionary<string, WeakReference<Texture>> embeddedTextures = new();
	readonly Dictionary<string, EmbeddedTextureUpload> embeddedPending = new();
	readonly Queue<string> embeddedQueue = new();
	bool processingEmbeddedTextures;
	int embeddedGeneration;

	readonly record struct EmbeddedTextureTarget( WeakReference<Material> Material, string Parameter, string ReadyParameter );
	sealed record EmbeddedTextureUpload( byte[] Pixels, string Path, bool Lettering, bool PreviewOnly, List<EmbeddedTextureTarget> Targets );

	internal string BindEmbeddedTexture( byte[] pixels, string path, Material material, string parameter, string readyParameter = null, bool lettering = false, bool previewOnly = false )
	{
		Span<byte> digest = stackalloc byte[32];
		SHA256.HashData( pixels, digest );
		var key = Convert.ToHexString( digest );
		if ( lettering ) key = "lettering:" + key;
		else if ( previewOnly )
		{
			if ( embeddedTextures.TryGetValue( key, out var full ) && full.TryGetTarget( out var resident ) && resident.IsValid() )
			{
				PublishEmbeddedTexture( material, resident, parameter, readyParameter );
				return null;
			}
			key = "preview:" + key;
		}
		if ( embeddedTextures.TryGetValue( key, out var cached ) && cached.TryGetTarget( out var texture ) && texture.IsValid() )
		{
			PublishEmbeddedTexture( material, texture, parameter, readyParameter );
			return null;
		}

		if ( !embeddedPending.TryGetValue( key, out var upload ) )
		{
			upload = new( pixels, path, lettering, previewOnly, new() );
			embeddedPending.Add( key, upload );
			embeddedQueue.Enqueue( key );
		}

		upload.Targets.Add( new( new( material ), parameter, readyParameter ) );
		if ( !processingEmbeddedTextures ) _ = ProcessEmbeddedTextures( embeddedGeneration );
		return key;
	}

	internal bool IsBindingEmbeddedTexture( string key ) => embeddedPending.ContainsKey( key );

	async Task ProcessEmbeddedTextures( int generation )
	{
		processingEmbeddedTextures = true;
		try
		{
			while ( embeddedQueue.Count > 0 )
			{
				var previousFrame = Application.FrameCount;
				do
				{
					await GameTask.Yield();
					if ( generation != embeddedGeneration ) return;
				}
				while ( Application.FrameCount == previousFrame );
				if ( MountRendering.ShouldDeferFrameOutput ) continue;

				int uploadedBytes = 0;
				long start = System.Diagnostics.Stopwatch.GetTimestamp();
				while ( embeddedQueue.TryPeek( out var key ) )
				{
					var upload = embeddedPending[key];
					if ( uploadedBytes > 0 && upload.Pixels.Length > EmbeddedTextureBytesPerFrame - uploadedBytes ) break;
					embeddedQueue.Dequeue();

					try
					{
						if ( upload.Targets.Any( target => target.Material.TryGetTarget( out var material ) && material.IsValid() ) )
						{
							uploadedBytes += upload.Pixels.Length;
							Texture texture;
							if ( upload.Lettering )
							{
								var converted = await Task.Run( () => PrepareLetteringMask( upload.Pixels ) );
								await GameTask.MainThread();
								if ( generation != embeddedGeneration ) return;
								while ( MountRendering.ShouldDeferFrameOutput )
								{
									await NextDecalFrame();
									if ( generation != embeddedGeneration ) return;
								}
								texture = CreateLetteringMask( converted );
							}
							else
							{
								texture = upload.PreviewOnly ? CreateEmbeddedPreview( upload.Pixels ) : null;
								if ( !texture.IsValid() ) texture = StreamMeasurements.FromDds( upload.Pixels, upload.Path );
							}
							if ( texture.IsValid() )
							{
								embeddedTextures[key] = new( texture );
								foreach ( var target in upload.Targets )
								{
									if ( target.Material.TryGetTarget( out var material ) && material.IsValid() )
										PublishEmbeddedTexture( material, texture, target.Parameter, target.ReadyParameter );
								}
							}
						}
					}
					catch ( Exception ex ) { Log.Warning( $"GTA embedded texture {upload.Path}: {ex.Message}" ); }
					finally
					{
						if ( generation == embeddedGeneration ) embeddedPending.Remove( key );
					}

					if ( System.Diagnostics.Stopwatch.GetElapsedTime( start ).TotalMilliseconds >= EmbeddedTextureMillisecondsPerFrame ) break;
				}
			}

			foreach ( var pair in embeddedTextures )
			{
				if ( !pair.Value.TryGetTarget( out var texture ) || !texture.IsValid() )
					embeddedTextures.Remove( pair.Key );
			}
		}
		catch ( OperationCanceledException )
		{
			if ( generation == embeddedGeneration ) ClearEmbeddedTextures();
		}
		finally
		{
			if ( generation == embeddedGeneration ) processingEmbeddedTextures = false;
		}
	}

	static Texture CreateEmbeddedPreview( byte[] pixels )
	{
		using var reader = new System.IO.BinaryReader( new System.IO.MemoryStream( pixels, writable: false ) );
		return TextureMipPreview.Create( reader, 128, out _ );
	}

	void PublishEmbeddedTexture( Material material, Texture texture, string parameter, string readyParameter )
	{
		material.Set( parameter, texture );
		if ( readyParameter is not null ) material.Set( readyParameter, 1f );
	}

	void ClearEmbeddedTextures()
	{
		embeddedGeneration++;
		processingEmbeddedTextures = false;
		embeddedQueue.Clear();
		embeddedPending.Clear();
		embeddedTextures.Clear();
	}
}
