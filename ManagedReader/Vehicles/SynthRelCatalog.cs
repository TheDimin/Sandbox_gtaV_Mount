using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace GtaV.ManagedReader;

internal sealed class SynthRelCatalog
{
	internal readonly record struct Variable( uint Name, float Value );
	internal readonly record struct PresetVariable( uint Name, float Value, float Range );
	internal sealed record Preset( uint Flags, PresetVariable[] Variables );
	internal sealed record Program( uint Flags, int BufferCount, int RegisterCount, int OutputCount, byte[] Outputs,
		int StateCount, int RuntimeCost, byte[] Bytecode, float[] Constants, Variable[] Variables )
	{
		internal SynthBytecode.Instruction[] DecodeInstructions() => SynthBytecode.Decode( Bytecode );
	}
	readonly Dictionary<uint, Program> programs = new();
	readonly Dictionary<uint, Preset> presets = new();

	internal Program FindProgram( uint id ) => programs.GetValueOrDefault( id );
	internal Preset FindPreset( uint id ) => presets.GetValueOrDefault( id );

	internal SynthRelCatalog( ArchiveIndex index, ArchiveContent content )
	{
		var files = index.Files.ToArray().Where( file => index.Ranks[file.Rank].Active && file.Extension == ".rel"
			&& file.Stem.EndsWith( ".dat10", StringComparison.Ordinal ) );
		foreach ( var file in files.OrderBy( file => index.Ranks[file.Rank] ).ThenBy( file => file.ScanOrder ) )
		{
			var directory = AudioRelDirectory.Read( content.Extract( file ) );
			if ( directory.Family != 10 ) continue;
			foreach ( var entry in directory.Records )
			{
				var row = directory.ReadRecord( entry );
				if ( row.Length < 8 ) throw InvalidSynth();
				uint flags = Word( row[4..] );
				switch ( row[0] )
				{
					case 1: presets[entry.Hash] = ReadPreset( row[8..], flags ); break;
					case 3: programs[entry.Hash] = ReadProgram( row[8..], flags ); break;
				}
			}
		}
	}

	static Preset ReadPreset( ReadOnlySpan<byte> row, uint flags )
	{
		if ( row.IsEmpty || row[0] > (row.Length - 1) / 12 ) throw InvalidSynth();
		var variables = new PresetVariable[row[0]];
		for ( int i = 0; i < variables.Length; i++ )
		{
			var item = row[(1 + i * 12)..];
			variables[i] = new( Word( item ), Float( item[4..] ), Float( item[8..] ) );
		}
		return new( flags, variables );
	}

	static Program ReadProgram( ReadOnlySpan<byte> row, uint flags )
	{
		if ( row.Length < 28 ) throw InvalidSynth();
		int buffers = checked((int)Word( row ));
		int registers = checked((int)Word( row[4..] ));
		int outputs = checked((int)Word( row[8..] ));
		var indices = row.Slice( 12, 4 ).ToArray();
		if ( outputs > indices.Length ) throw InvalidSynth();
		int bytecodeBytes = checked((int)Word( row[16..] ));
		int states = checked((int)Word( row[20..] ));
		int cost = checked((int)Word( row[24..] ));
		row = row[28..];
		if ( bytecodeBytes > row.Length ) throw InvalidSynth();
		var bytecode = row[..bytecodeBytes].ToArray();
		row = row[bytecodeBytes..];
		int count = ReadCount( ref row, 4 );
		var constants = new float[count];
		for ( int i = 0; i < count; i++ ) constants[i] = Float( row[(i * 4)..] );
		row = row[(4 * count)..];
		var variables = new Variable[ReadCount( ref row, 8 )];
		for ( int i = 0; i < variables.Length; i++ )
		{
			var item = row[(i * 8)..];
			variables[i] = new( Word( item ), Float( item[4..] ) );
		}
		return new( flags, buffers, registers, outputs, indices, states, cost, bytecode, constants, variables );
	}

	static int ReadCount( ref ReadOnlySpan<byte> row, int stride )
	{
		if ( row.Length < 4 ) throw InvalidSynth();
		uint count = Word( row );
		row = row[4..];
		return count <= row.Length / stride ? (int)count : throw InvalidSynth();
	}

	static uint Word( ReadOnlySpan<byte> row ) => BinaryPrimitives.ReadUInt32LittleEndian( row );
	static float Float( ReadOnlySpan<byte> row ) => BinaryPrimitives.ReadSingleLittleEndian( row );
	static InvalidDataException InvalidSynth() => new( "Invalid DAT10 synth record." );
}
