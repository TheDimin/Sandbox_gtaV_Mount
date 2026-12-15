using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NumericsVector3 = System.Numerics.Vector3;
using static GtaV.ManagedReader.MetaResource;

namespace GtaV.ManagedReader;

internal static class WeaponParticleCatalog
{
	internal readonly record struct Effect( string Name, ArchiveIndex.FileEntry Bank, ulong Address );
	internal readonly record struct RuleReference( string Name, ulong Address );
	internal readonly record struct ValueRange( float Min, float Max );
	internal readonly record struct SpriteRenderState( uint BlendSet, uint LightingMode, bool AlphaBlend, bool DepthWrite,
		bool DepthTest, bool Lit, bool Soft, bool ScreenSpace, bool Refractive, string Technique );
	internal readonly record struct Event( int Index, RuleReference FirstRule, RuleReference SecondRule, IReadOnlyList<string> Textures,
		uint Type, float StartRatio, float EndRatio, ValueRange PlaybackRate, ValueRange Zoom, uint TintMin, uint TintMax,
		ValueRange? ParticleLife, SpriteRenderState? SpriteState, CasingVisual? Casing, NumericsVector3? ConstantRgb );
	internal readonly record struct CasingVisual( string Model, NumericsVector3 MinSize, NumericsVector3 MaxSize );
	internal readonly record struct Timeline( int Loops, float PreUpdateTime, float PreUpdateInterval,
		ValueRange Duration, ValueRange PlaybackRate, Event[] Events );

	internal static byte[] ReadTexture( ArchiveContent content, Effect effect, string name )
	{
		using var resource = new RscResource( content, effect.Bank );
		ulong dictionary = Pointer( resource.At( RscResource.SystemBase + 0x20, 8 ), 0 );
		if ( dictionary == 0 ) return null;
		var header = resource.At( dictionary, 0x40 );
		int count = Short( header, 0x28 );
		if ( count != Short( header, 0x38 ) )
			throw new InvalidDataException( "Particle texture hash and descriptor counts differ." );
		var hashes = resource.Array( Pointer( header, 0x20 ), count, 4 );
		var textures = resource.Array( Pointer( header, 0x30 ), count, 8 );
		uint hash = ArchiveIndex.HashName( name );
		for ( int i = 0; i < count; ++i )
		{
			if ( Word( hashes, i * 4 ) != hash ) continue;
			ulong texture = Pointer( textures, i * 8 );
			if ( texture == 0 ) continue;
			var row = resource.At( texture, TextureDds.DescriptorSize( enhanced: true ) );
			if ( !string.Equals( resource.ReadString( Pointer( row, 0x28 ) ), name, StringComparison.OrdinalIgnoreCase ) )
				continue;
			bool enhanced = (Pointer( row, 0x38 ) & 0xF0000000ul) == RscResource.GraphicsBase;
			if ( !enhanced ) row = resource.At( texture, TextureDds.DescriptorSize( enhanced: false ) );
			var dds = TextureDds.Describe( row, enhanced, out ulong address, out ulong length );
			if ( dds.Width <= 0 || dds.Height <= 0 || dds.Mips <= 0 || length == 0 ||
				length > (ulong)(Array.MaxLength - dds.HeaderSize) || (address & 0xF0000000ul) != RscResource.GraphicsBase )
				throw new InvalidDataException( $"Invalid particle texture descriptor for {name}." );
			var pixels = resource.At( address, (int)length );
			var data = GC.AllocateUninitializedArray<byte>( dds.HeaderSize + pixels.Length );
			dds.WriteHeader( data );
			pixels.CopyTo( data.AsSpan( dds.HeaderSize ) );
			return data;
		}
		return null;
	}

	internal static Event[] ReadEvents( ArchiveContent content, Effect effect ) => ReadTimeline( content, effect ).Events;

	internal static Timeline ReadTimeline( ArchiveContent content, Effect effect )
	{
		using var resource = new RscResource( content, effect.Bank );
		return ReadTimeline( resource, effect );
	}

	internal static Dictionary<string, Timeline> ReadTimelines( ArchiveContent content, IEnumerable<Effect> effects )
	{
		var timelines = new Dictionary<string, Timeline>( StringComparer.Ordinal );
		foreach ( var bank in effects.GroupBy( effect => effect.Bank ) )
		{
			try
			{
				using var resource = new RscResource( content, bank.Key );
				foreach ( var effect in bank )
					timelines[effect.Name] = ReadTimeline( resource, effect );
			}
			catch ( Exception error ) when ( error is IOException or InvalidDataException or OverflowException )
			{
				WorldSession.StreamingLog.Warning( $"Could not read GTA weapon particle timelines in {bank.Key.Stem}: {error.Message}" );
			}
		}
		return timelines;
	}

	static Timeline ReadTimeline( RscResource resource, Effect effect )
	{
		var header = resource.At( effect.Address, 0x88 );
		int count = Short( header, 0x40 );
		if ( count > Short( header, 0x42 ) )
			throw new InvalidDataException( "Particle event count exceeds its table capacity." );
		var events = resource.Array( Pointer( header, 0x38 ), count, 8 );
		var result = new Event[count];
		for ( int i = 0; i < count; ++i )
		{
			var row = resource.At( Pointer( events, i * 8 ), 0x68 );
			var first = new RuleReference( resource.ReadString( Pointer( row, 0x30 ) ), Pointer( row, 0x40 ) );
			var second = new RuleReference( resource.ReadString( Pointer( row, 0x38 ) ), Pointer( row, 0x48 ) );
			uint type = Word( row, 0xC );
			result[i] = new( i, first, second, ReadRuleTextures( resource, second.Address ),
				type, Float( row, 0x10 ), Float( row, 0x14 ), new( Float( row, 0x50 ), Float( row, 0x54 ) ),
				new( Float( row, 0x58 ), Float( row, 0x5C ) ), Word( row, 0x60 ), Word( row, 0x64 ),
				type == 0 ? ReadConstantParticleLife( resource, first.Address ) : null,
				type == 0 ? ReadSpriteRenderState( resource, second.Address ) : null,
				type == 0 && effect.Bank.Stem == "core" && effect.Name.StartsWith( "eject_", StringComparison.Ordinal )
					? ReadCasingVisual( resource, second.Address ) : null,
				type == 0 && second.Name == "bullet_tracer_gr_tintable" ? ReadConstantRgb( resource, second.Address ) : null );
		}
		return new( unchecked((int)Word( header, 0x50 )), Float( header, 0x70 ), Float( header, 0x74 ),
			new( Float( header, 0x78 ), Float( header, 0x7C ) ), new( Float( header, 0x80 ), Float( header, 0x84 ) ), result );
	}

	static NumericsVector3? ReadConstantRgb( RscResource resource, ulong rule )
	{
		if ( rule == 0 ) return null;
		var header = resource.At( rule, 0x134 );
		var behaviors = resource.Array( Pointer( header, 0x128 ), Short( header, 0x130 ), sizeof(ulong) );
		for ( int i = 0; i < behaviors.Length; i += sizeof(ulong) )
		{
			ulong address = Pointer( behaviors, i );
			if ( address == 0 ) continue;
			var behavior = resource.At( address, 0x20 );
			if ( Word( behavior, 8 ) != 0x164AEA72u || Short( behavior, 0x18 ) < 2 ) continue;
			var keys = resource.Array( Pointer( behavior, 0x10 ), 2, sizeof(ulong) );
			var min = ReadCurve( Pointer( keys, 0 ), 0x7FAE9DF8u );
			var max = ReadCurve( Pointer( keys, 8 ), 0x60500691u );
			return min == max ? min : null;
		}
		return null;

		NumericsVector3? ReadCurve( ulong address, uint id )
		{
			if ( address == 0 ) return null;
			var key = resource.At( address, 0x80 );
			int count = Short( key, 0x78 );
			if ( Word( key, 0x68 ) != id || count is < 1 or > 32 ) return null;
			var values = resource.Array( Pointer( key, 0x70 ), count, 0x20 );
			var color = new NumericsVector3( Float( values, 0x10 ), Float( values, 0x14 ), Float( values, 0x18 ) );
			if ( !float.IsFinite( color.X ) || !float.IsFinite( color.Y ) || !float.IsFinite( color.Z ) ) return null;
			for ( int offset = 0x20; offset < values.Length; offset += 0x20 )
			{
				if ( new NumericsVector3( Float( values, offset + 0x10 ), Float( values, offset + 0x14 ), Float( values, offset + 0x18 ) ) != color )
					return null;
			}
			return color;
		}
	}

	static CasingVisual? ReadCasingVisual( RscResource resource, ulong rule )
	{
		if ( rule == 0 ) return null;
		var header = resource.At( rule, 0x21C );
		if ( Short( header, 0x218 ) != 1 || Pointer( header, 0x210 ) is not > 0 ) return null;
		var model = resource.At( Pointer( header, 0x210 ), 0x24 );
		string path = resource.ReadString( Pointer( model, 0x10 ) );
		int slash = path.IndexOf( '/' );
		if ( slash <= 0 || !path.StartsWith( "ptfx_model_", StringComparison.Ordinal ) ||
			ArchiveIndex.HashName( path ) != Word( model, 0x20 ) ) return null;

		var behaviours = resource.Array( Pointer( header, 0x128 ), Short( header, 0x130 ), sizeof(ulong) );
		for ( int i = 0; i < behaviours.Length; i += sizeof(ulong) )
		{
			var behaviour = resource.At( Pointer( behaviours, i ), 0x20 );
			if ( Word( behaviour, 8 ) != 0x38B60240u || Short( behaviour, 0x18 ) != 4 ) continue;
			var keys = resource.Array( Pointer( behaviour, 0x10 ), 4, sizeof(ulong) );
			var min = ReadSize( resource, Pointer( keys, 0 ), 0x1F641348u );
			var max = ReadSize( resource, Pointer( keys, 8 ), 0x3DC78098u );
			if ( min is { } low && max is { } high && low.X <= high.X && low.Y <= high.Y && low.Z <= high.Z )
				return new( path[..slash], low, high );
		}
		return null;

		static NumericsVector3? ReadSize( RscResource resource, ulong address, uint id )
		{
			var key = resource.At( address, 0x80 );
			if ( Word( key, 0x68 ) != id || Short( key, 0x78 ) != 1 ) return null;
			var value = resource.At( Pointer( key, 0x70 ), 0x20 );
			if ( Float( value, 0 ) != 0f || Float( value, 4 ) != 0f ) return null;
			var result = new NumericsVector3( Float( value, 0x10 ), Float( value, 0x14 ), Float( value, 0x18 ) );
			return Positive( result.X ) && Positive( result.Y ) && Positive( result.Z ) ? result : null;

			static bool Positive( float v ) => float.IsFinite( v ) && v > 0f;
		}
	}

	static SpriteRenderState? ReadSpriteRenderState( RscResource resource, ulong rule )
	{
		if ( rule == 0 ) return null;
		var record = resource.At( rule, 0x1EC );
		if ( resource.ReadString( Pointer( record, 0x1B8 ) ) != "ptfx_sprite" ) return null;
		return new( Word( record, 0x104 ), Word( record, 0x108 ), record[0x10E] != 0, record[0x10C] != 0,
			record[0x10D] != 0, record[0x1E8] != 0, record[0x1E9] != 0, record[0x1EA] != 0, record[0x1EB] != 0,
			resource.ReadString( Pointer( record, 0x1C0 ) ) );
	}

	static ValueRange? ReadConstantParticleLife( RscResource resource, ulong emitter )
	{
		if ( emitter == 0 ) return null;
		const uint particleLifeKey = 0x9fc4652b;
		const int keyframesOffset = 0x78;
		const int keyframeSize = 0x90;
		const int keyframeCount = 10;
		var keyframes = resource.At( emitter + keyframesOffset, keyframeCount * keyframeSize );
		for ( int i = 0; i < keyframeCount; i++ )
		{
			var property = keyframes[(i * keyframeSize)..];
			if ( Word( property, 0x68 ) != particleLifeKey ) continue;
			ulong values = Pointer( property, 0x70 );
			if ( values == 0 || Short( property, 0x78 ) != 1 || Short( property, 0x7A ) < 1 ) return null;
			var value = resource.At( values, 0x20 );
			if ( Float( value, 0 ) != 0f || Float( value, 4 ) != 0f ) return null;
			float min = Float( value, 0x10 );
			float max = Float( value, 0x14 );
			return float.IsFinite( min ) && float.IsFinite( max ) && min > 0f && max >= min ? new( min, max ) : null;
		}
		return null;
	}

	static string[] ReadRuleTextures( RscResource resource, ulong rule )
	{
		if ( rule == 0 ) return [];
		var shader = resource.At( rule + 0x1D8, 0x28 );
		int count = Short( shader, 0x20 );
		if ( count > Short( shader, 0x22 ) )
			throw new InvalidDataException( "Particle shader variable count exceeds its table capacity." );
		var variables = resource.Array( Pointer( shader, 0x18 ), count, 8 );
		var textures = new List<string>();
		for ( int i = 0; i < count; ++i )
		{
			ulong address = Pointer( variables, i * 8 );
			if ( address == 0 ) continue;
			var header = resource.At( address, 0x18 );
			if ( Word( header, 0x14 ) != 6 ) continue;
			var variable = resource.At( address, 0x38 );
			ulong texture = Pointer( variable, 0x28 );
			string name = resource.ReadString( Pointer( variable, 0x30 ) );
			if ( name.Length == 0 ) continue;
			if ( texture == 0 || string.Equals( name,
				resource.ReadString( Pointer( resource.At( texture + 0x28, 8 ), 0 ) ), StringComparison.OrdinalIgnoreCase ) )
				textures.Add( name );
		}
		return textures.ToArray();
	}

	internal static Dictionary<uint, Effect> Read( ArchiveIndex index, ArchiveContent content )
	{
		var effects = new Dictionary<uint, Effect>();
		var banks = index.Files.ToArray().Where( file => file.Extension == ".ypt" && index.Ranks[file.Rank].Active &&
			(file.Stem.StartsWith( "core", StringComparison.Ordinal ) || file.Stem.StartsWith( "weap_", StringComparison.Ordinal )) )
			.GroupBy( file => file.Hash )
			.Select( files => files.OrderBy( file => index.Ranks[file.Rank] ).ThenBy( file => file.ScanOrder ).Last() )
			.OrderBy( file => index.Ranks[file.Rank] ).ThenBy( file => file.ScanOrder );
		foreach ( var bank in banks )
		{
			try
			{
				using var resource = new RscResource( content, bank );
				ulong dictionary = Pointer( resource.At( RscResource.SystemBase + 0x48, 8 ), 0 );
				if ( dictionary == 0 ) continue;
				var header = resource.At( dictionary, 0x40 );
				int count = Short( header, 0x28 );
				if ( count != Short( header, 0x38 ) )
					throw new InvalidDataException( "Particle effect hash and rule counts differ." );

				var hashes = resource.Array( Pointer( header, 0x20 ), count, 4 );
				var rules = resource.Array( Pointer( header, 0x30 ), count, 8 );
				for ( int i = 0; i < count; ++i )
				{
					ulong address = Pointer( rules, i * 8 );
					if ( address == 0 ) continue;
					uint hash = Word( hashes, i * 4 );
					string name = resource.ReadString( Pointer( resource.At( address + 0x20, 8 ), 0 ) );
					if ( name.Length > 0 && ArchiveIndex.HashName( name ) == hash )
						effects[hash] = new( name, bank, address );
				}
			}
			catch ( Exception error ) when ( error is IOException or InvalidDataException or OverflowException )
			{
				WorldSession.StreamingLog.Warning( $"Could not read GTA particle dictionary {bank.Stem}: {error.Message}" );
			}
		}
		return effects;
	}
}
