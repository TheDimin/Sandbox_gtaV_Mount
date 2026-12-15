using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using GtaV.ManagedReader;
using Sandbox;
using Sandbox.Mounting;

namespace GtaV;

internal sealed class WeaponTracerPrefab( string materialPath, Task<Dictionary<string, WeaponParticleCatalog.Timeline>> timelines = null ) : ResourceLoader<GtaMount>
{
	internal const string PathName = "weapon-effects/bullet_tracer";
	internal const string MaterialPath = "weapon-effects/bullet_tracer_material";
	internal const string TintableEffect = "bullet_tracer_gr_tintable";
	internal const string TintablePathName = "weapon-effects/" + TintableEffect;
	internal const string TintableMaterialPath = "weapon-effects/bullet_tracer_gr_tintable_material";
	PrefabFile prefab;

	protected override object Load()
	{
		if ( PrefabFile.Load( "prefabs/effects/default_tracer.prefab" )?.RootObject?.DeepClone() is not JsonObject donor ) return null;
		var rgb = timelines is { IsCompletedSuccessfully: true } &&
			timelines.Result.TryGetValue( TintableEffect, out var timeline )
			? timeline.Events.FirstOrDefault( entry => entry.SecondRule.Name == TintableEffect ).ConstantRgb
			: null;
		var builder = new PrefabBuilder().WithName( Path );
		using ( builder.Scope() )
		{
			SceneUtility.MakeIdGuidsUnique( donor );
			if ( donor["Components"] is JsonArray components )
			{
				foreach ( var component in components )
				{
					if ( (string)component?["__type"] == "Sandbox.TracerEffect" )
					{
						component["Material"] = $"mount://gtav/{materialPath}.vmat";
						if ( rgb is { } color && component["LineColor"]?["color"] is JsonArray frames )
						{
							foreach ( var frame in frames.OfType<JsonObject>() )
							{
								if ( Color.TryParse( (string)frame["c"], out var original ) )
									frame["c"] = new Color( color.X, color.Y, color.Z, original.a ).ToString();
							}
						}
					}
				}
			}
			var effect = new GameObject();
			effect.Deserialize( donor );
		}
		return prefab = builder.Create();
	}

	protected override void Shutdown() => PrefabBuilder.Destroy( prefab );
}

internal sealed class WeaponTracerMaterial( bool tintable ) : ResourceLoader<GtaMount>
{
	protected override object Load()
	{
		byte[] pixels = null;
		try
		{
			if ( !Application.IsDedicatedServer )
			{
				string textureName = tintable ? "ptfx_bullet_tacer_heat" : "ptfx_bullet_tracer";
				pixels = Host.ReadWeaponParticleTexture( "bullet_tracer", textureName );
			}
		}
		catch ( Exception error ) when ( error is IOException or InvalidDataException or OverflowException )
		{
			WorldSession.StreamingLog.Warning( $"Could not read GTA bullet tracer texture: {error.Message}" );
		}
		var donor = Material.Load( "materials/effects/bullet_tracer.vmat" );
		if ( pixels is null || !donor.IsValid() ) return donor;
		var texture = tintable ? StreamMeasurements.FromDds( pixels, Path ) : CreateBrightStrip( pixels );
		if ( !texture.IsValid() ) return donor;
		var material = donor.CreateCopy( Path );
		material.Set( "Color", texture );
		return material;
	}

	private static Texture CreateBrightStrip( ReadOnlySpan<byte> dds )
	{
		const int headerSize = 128;
		const int blockSize = 16;
		const int width = 128;
		const int height = 256;
		const int stripWidth = width / 4;
		const int retainedLevels = 4;
		if ( dds.Length < headerSize ||
			BinaryPrimitives.ReadUInt32LittleEndian( dds ) != 0x20534444 ||
			BinaryPrimitives.ReadInt32LittleEndian( dds[12..] ) != height ||
			BinaryPrimitives.ReadInt32LittleEndian( dds[16..] ) != width ||
			BinaryPrimitives.ReadInt32LittleEndian( dds[28..] ) < retainedLevels ||
			BinaryPrimitives.ReadUInt32LittleEndian( dds[84..] ) != 0x35545844 )
			return null;

		int topMipSize = width * height / 16 * blockSize;
		int sourceSize = topMipSize + topMipSize / 4 + topMipSize / 16 + topMipSize / 64;
		if ( dds.Length < headerSize + sourceSize ) return null;

		var pixels = new byte[sourceSize / 4];
		int source = headerSize;
		int destination = pixels.Length;
		for ( int level = 0; level < retainedLevels; level++ )
		{
			int rows = (height >> level) / 4;
			int stride = (width >> level) / 4 * blockSize;
			int rowBytes = stride / 4;
			destination -= rows * rowBytes;
			for ( int row = 0; row < rows; row++ )
				dds.Slice( source + row * stride + stride - rowBytes, rowBytes )
					.CopyTo( pixels.AsSpan( destination + row * rowBytes, rowBytes ) );
			source += rows * stride;
		}

		return MountTextureUpload.Create( stripWidth, height, ImageFormat.DXT5, retainedLevels, pixels );
	}
}
