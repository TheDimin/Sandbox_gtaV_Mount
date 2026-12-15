namespace GtaV.ManagedReader;

internal readonly record struct StreamingGainCurve( SoundParameterRelation.Input Input, SoundParameterRelation.Output Output )
{
	internal uint Parameter => Input.Parameter;

	internal static bool Supports( SoundParameterRelation.Input input, SoundParameterRelation.Output output )
		=> output is { Kind: 0, Parameter: 0, Minimum: >= 0f } && SoundParameterRelation.SupportsImmediateCurve( input, output );

	internal float Evaluate( float value ) => SoundParameterRelation.EvaluateImmediateCurve( Input, Output, value );
}
