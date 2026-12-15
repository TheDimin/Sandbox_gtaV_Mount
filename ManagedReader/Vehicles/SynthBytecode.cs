using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace GtaV.ManagedReader;

internal static class SynthBytecode
{
	internal readonly record struct Instruction( int Offset, byte Opcode, byte Inputs, byte Outputs, ReadOnlyMemory<byte> Operands )
	{
		internal ushort Operand( int index ) => BinaryPrimitives.ReadUInt16LittleEndian( Operands.Span[(index * sizeof(ushort))..] );
	}

	static ReadOnlySpan<byte> FixedSizes =>
	[
		0, 0, 4, 6, 4, 6, 6, 6, 6, 8, 6, 6, 8, 6, 6, 8,
		8, 6, 6, 8, 12, 12, 14, 6, 8, 4, 12, 4, 6, 4, 6, 4,
		6, 4, 6, 4, 6, 6, 8, 8, 6, 10, 8, 14, 2, 8, 10, 10,
		6, 6, 8, 6, 6, 8, 10, 12, 16, 16, 16, 16, 16, 16, 18, 16,
		16, 8, 8, 10, 8, 8, 10, 6, 8, 8, 4, 6, 4, 6, 4, 6,
		4, 6, 4, 6, 10, 0, 0, 0, 0, 0, 0, 26, 26, 26, 6, 4,
		4, 4, 4, 4, 4, 4, 4, 4, 6, 4, 10, 10, 14, 14, 6, 6,
		8, 0, 0, 10, 10, 10, 10, 6, 10, 8, 18, 18, 18, 18, 0, 0,
		0, 0, 0, 0, 0, 0, 8, 8
	];

	internal static Instruction[] Decode( ReadOnlyMemory<byte> code )
	{
		var instructions = new List<Instruction>();
		for ( int offset = 0; offset + 1 < code.Length; )
		{
			byte counts = code.Span[offset];
			byte opcode = code.Span[offset + 1];
			byte inputs = (byte)(counts >> 4);
			byte outputs = (byte)(counts & 15);
			int size = InstructionSize( opcode, inputs, outputs );
			if ( size < 2 )
				throw new InvalidDataException( $"Unknown DAT10 synth opcode 0x{opcode:x2} at byte {offset}." );
			if ( size > code.Length - offset )
				throw new InvalidDataException( $"Truncated DAT10 synth instruction 0x{opcode:x2} at byte {offset}." );
			instructions.Add( new( offset, opcode, inputs, outputs, code.Slice( offset + 2, size - 2 ) ) );
			offset += size;
			if ( opcode == 0xff )
			{
				if ( code.Span[offset..].IndexOfAnyExcept( (byte)0 ) >= 0 )
					throw new InvalidDataException( "Unexpected data after the DAT10 synth terminator." );
				return instructions.ToArray();
			}
		}
		throw new InvalidDataException( "DAT10 synth program has no terminator." );
	}

	static int InstructionSize( byte opcode, byte inputs, byte outputs )
	{
		return opcode switch
		{
			0x00 or 0x01 => 4 + 2 * outputs,
			>= 0x55 and <= 0x5a => outputs == 2 ? 22 : 20,
			0x71 or 0x72 => inputs == 3 ? 10 : 8,
			>= 0x7e and <= 0x81 when inputs >= 2 => 6 + 2 * (inputs - 2),
			>= 0x82 and <= 0x85 when inputs >= 1 => 6 + 2 * (inputs - 1),
			0xff => 2,
			_ => opcode < FixedSizes.Length ? FixedSizes[opcode] : 0
		};
	}
}
