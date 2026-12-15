using System;
using System.Buffers.Binary;

namespace GtaV.ManagedReader;

internal abstract record SoundParameterRelation( uint Child )
{
	internal sealed record VariableBlock( uint Child, Variable[] Variables ) : SoundParameterRelation( Child );
	internal sealed record ParameterTransform( uint Child, Input[] Inputs ) : SoundParameterRelation( Child );
	internal readonly record struct Variable( uint Name, float Value, float Variance, byte Kind );
	internal readonly record struct Input( uint Parameter, float Minimum, float Maximum, Output[] Outputs );
	internal readonly record struct Output( float SmoothRate, int Kind, uint Parameter, float Minimum, float Maximum, Point[] Points );
	internal readonly record struct Point( float X, float Y );

	internal static bool SupportsImmediateCurve( Input input, Output output )
	{
		if ( input.Parameter == 0 || !float.IsFinite( input.Minimum ) || !float.IsFinite( input.Maximum ) || input.Minimum >= input.Maximum
			|| output is not { SmoothRate: -1f, Points.Length: > 0 } || !float.IsFinite( output.Minimum )
			|| !float.IsFinite( output.Maximum ) || output.Maximum < output.Minimum ) return false;
		float previous = -1f;
		foreach ( var point in output.Points )
		{
			if ( !float.IsFinite( point.X ) || point.X is < 0f or > 1f || point.X <= previous
				|| !float.IsFinite( point.Y ) || point.Y is < 0f or > 1f ) return false;
			previous = point.X;
		}
		return true;
	}

	internal static float EvaluateImmediateCurve( Input input, Output output, float value )
	{
		float x = Math.Clamp( (value - input.Minimum) / (input.Maximum - input.Minimum), 0f, 1f );
		var points = output.Points;
		int right = 0;
		while ( right < points.Length && points[right].X < x ) right++;
		float y;
		if ( right == 0 ) y = points[0].Y;
		else if ( right == points.Length ) y = points[^1].Y;
		else
		{
			var a = points[right - 1];
			var b = points[right];
			y = a.Y + (b.Y - a.Y) * ((x - a.X) / (b.X - a.X));
		}
		return output.Minimum + (output.Maximum - output.Minimum) * y;
	}

	internal static VariableBlock ReadVariableBlock( ReadOnlySpan<byte> data )
	{
		if ( data.Length < 5 || data.Length != 5 + data[4] * 13 )
			return null;

		uint child = Word( data );
		var variables = new Variable[data[4]];
		data = data[5..];
		for ( int i = 0; i < variables.Length; i++, data = data[13..] )
			variables[i] = new( Word( data ), Number( data[4..] ), Number( data[8..] ), data[12] );

		return new( child, variables );
	}

	internal static ParameterTransform ReadParameterTransform( ReadOnlySpan<byte> data )
	{
		if ( data.Length < 8 )
			return null;

		uint child = Word( data );
		if ( !ReadCount( ref data, 4, 16, out int inputCount ) )
			return null;

		var inputs = new Input[inputCount];
		for ( int i = 0; i < inputs.Length; i++ )
		{
			if ( data.Length < 16 )
				return null;

			uint parameter = Word( data );
			float minimum = Number( data[4..] );
			float maximum = Number( data[8..] );
			if ( !ReadCount( ref data, 12, 24, out int outputCount ) )
				return null;

			var outputs = new Output[outputCount];
			for ( int j = 0; j < outputs.Length; j++ )
			{
				if ( !ReadOutput( ref data, out outputs[j] ) )
					return null;
			}
			inputs[i] = new( parameter, minimum, maximum, outputs );
		}

		return data.IsEmpty ? new( child, inputs ) : null;
	}

	static bool ReadOutput( ref ReadOnlySpan<byte> data, out Output output )
	{
		output = default;
		if ( data.Length < 24 )
			return false;

		float smoothRate = Number( data );
		int kind = BinaryPrimitives.ReadInt32LittleEndian( data[4..] );
		uint parameter = Word( data[8..] );
		float minimum = Number( data[12..] );
		float maximum = Number( data[16..] );
		if ( !ReadCount( ref data, 20, 8, out int pointCount ) )
			return false;

		var points = new Point[pointCount];
		for ( int i = 0; i < points.Length; i++, data = data[8..] )
			points[i] = new( Number( data ), Number( data[4..] ) );

		output = new( smoothRate, kind, parameter, minimum, maximum, points );
		return true;
	}

	static bool ReadCount( ref ReadOnlySpan<byte> data, int offset, int itemSize, out int count )
	{
		count = BinaryPrimitives.ReadInt32LittleEndian( data[offset..] );
		data = data[(offset + 4)..];
		return count >= 0 && count <= data.Length / itemSize;
	}

	static uint Word( ReadOnlySpan<byte> data ) => BinaryPrimitives.ReadUInt32LittleEndian( data );
	static float Number( ReadOnlySpan<byte> data ) => BinaryPrimitives.ReadSingleLittleEndian( data );
}
