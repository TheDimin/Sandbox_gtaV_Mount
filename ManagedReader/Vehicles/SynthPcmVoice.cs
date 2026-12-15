using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GtaV.ManagedReader;

internal sealed class SynthPcmVoice
{
	readonly SynthRelCatalog.Program program;
	readonly SynthBytecode.Instruction[] instructions;
	readonly float[] buffers;
	readonly float[] registers;
	float[] variables;
	readonly VehicleAudioCatalog.SynthBinding[] bindings = [];
	readonly double[] phases;
	readonly OneShotTimer[] timers;
	readonly BiquadState[] biquads;
	readonly BiquadParameterState[] biquadParameters;
	readonly EnvelopeState[] envelopes;
	readonly SmallDelayState[] smallDelays;
	readonly DecimatorState[] decimators;
	readonly double[] controlStates;
	readonly RandomizerState[] randomizers;
	readonly int rate;
	readonly float outputGain = 1f;
	uint randomState = (uint)Random.Shared.NextInt64( 1, 1L << 32 );
	long remainingFrames = long.MaxValue;
	bool stopped;
	internal int SampleRate => rate;

	internal SynthPcmVoice( SynthRelCatalog.Program program, int sampleRate )
	{
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero( sampleRate );
		if ( program.OutputCount != 1 || program.BufferCount is < 1 or > 16
			|| program.RegisterCount is < 0 or > 48 || program.StateCount is < 0 or > 64 || program.Outputs[0] >= program.BufferCount )
			throw new InvalidDataException( "Unsupported DAT10 output or storage layout." );
		instructions = program.DecodeInstructions();
		var unsupported = UnsupportedOpcodes( instructions );
		if ( unsupported.Length != 0 )
			throw new NotSupportedException( $"Cannot execute DAT10 opcodes {FormatOpcodes( unsupported )}." );
		this.program = program;
		rate = sampleRate;
		buffers = new float[program.BufferCount];
		registers = new float[program.RegisterCount];
		phases = new double[program.StateCount];
		timers = new OneShotTimer[program.StateCount];
		biquads = new BiquadState[program.StateCount];
		biquadParameters = new BiquadParameterState[program.RegisterCount];
		envelopes = new EnvelopeState[program.StateCount];
		smallDelays = new SmallDelayState[program.StateCount];
		decimators = new DecimatorState[program.StateCount];
		controlStates = new double[program.StateCount];
		randomizers = new RandomizerState[program.StateCount];
		variables = program.Variables.Select( variable => variable.Value ).ToArray();
	}

	internal SynthPcmVoice( VehicleAudioCatalog.SynthSource source, int sampleRate, float outputGain = 1f )
		: this( source.Program ?? throw new InvalidDataException( "The DAT54 synth program is missing." ), sampleRate )
	{
		this.outputGain = outputGain;
		var sound = source.Sound;
		if ( UnsupportedSoundLayout( sound ) is { } unsupported )
			throw new NotSupportedException( $"Cannot execute DAT54 synth 0x{sound.Program:x8}: {unsupported}." );
		if ( sound.DurationLimit != -1f )
		{
			double frames = sound.DurationLimit * (double)sampleRate;
			if ( !double.IsFinite( frames ) || frames < 0 || frames >= long.MaxValue )
				throw new InvalidDataException( "Invalid DAT54 synth duration." );
			remainingFrames = (long)Math.Ceiling( frames );
		}
		if ( sound.Preset != 0 )
		{
			if ( source.Preset is not { } preset )
				throw new InvalidDataException( $"The DAT10 synth preset 0x{sound.Preset:x8} is missing." );
			foreach ( var variable in preset.Variables )
			{
				int index = Array.FindIndex( program.Variables, item => item.Name == variable.Name );
				if ( index < 0 ) continue;
				if ( variable.Range != 0f )
					throw new NotSupportedException( $"DAT10 synth preset 0x{sound.Preset:x8} uses variable ranges." );
				if ( !float.IsFinite( variable.Value ) )
					throw new InvalidDataException( $"DAT10 synth preset 0x{sound.Preset:x8} has a non-finite value." );
				variables[index] = variable.Value;
			}
		}
		bindings = sound.Bindings;
		foreach ( var binding in sound.Bindings )
			if ( !SetVariable( binding.Variable, binding.Value ) )
				throw new InvalidDataException( $"DAT54 synth binds missing variable 0x{binding.Variable:x8}." );
	}

	internal static string UnsupportedSoundLayout( VehicleAudioCatalog.ModularSynth sound )
		=> (sound.TrackCount, sound.VirtualisationMode) switch
		{
			(0, 0) => null,
			(0, var mode) => $"virtualisation mode {mode}",
			(var tracks, 0) => $"track count {tracks}",
			(var tracks, var mode) => $"track count {tracks}, virtualisation mode {mode}"
		};

	internal Task<int> ReadAsync( short[] destination, int frames, CancellationToken token )
	{
		token.ThrowIfCancellationRequested();
		return Task.FromResult( ReadFrames( destination.AsSpan( 0, frames ) ) );
	}

	internal bool SetVariable( uint name, float value )
	{
		if ( !float.IsFinite( value ) ) throw new ArgumentOutOfRangeException( nameof(value) );
		int index = Array.FindIndex( program.Variables, variable => variable.Name == name );
		if ( index < 0 ) return false;
		PublishVariables( updated => updated[index] = value );
		return true;
	}

	internal bool SetParameter( uint parameter, float value )
	{
		if ( parameter == 0 || !Array.Exists( bindings, binding => binding.Parameter == parameter ) ) return false;
		if ( !float.IsFinite( value ) ) throw new ArgumentOutOfRangeException( nameof(value) );
		PublishVariables( updated =>
		{
			foreach ( var binding in bindings )
				if ( binding.Parameter == parameter )
					updated[Array.FindIndex( program.Variables, variable => variable.Name == binding.Variable )] = value;
		} );
		return true;
	}

	void PublishVariables( Action<float[]> update )
	{
		float[] current, updated;
		do
		{
			current = Volatile.Read( ref variables );
			updated = (float[])current.Clone();
			update( updated );
		}
		while ( Interlocked.CompareExchange( ref variables, updated, current ) != current );
	}

	internal int ReadFrames( Span<short> output )
	{
		var values = Volatile.Read( ref variables );
		int frames = 0;
		while ( frames < output.Length && TryReadSample( values, out float sample ) )
			output[frames++] = (short)Math.Clamp( MathF.Round( sample ), short.MinValue, short.MaxValue );
		return frames;
	}

	internal void ReadMix( Span<float> output )
	{
		var values = Volatile.Read( ref variables );
		int frames = 0;
		while ( frames < output.Length && TryReadSample( values, out float sample ) ) output[frames++] = sample;
		output[frames..].Clear();
	}

	bool TryReadSample( float[] values, out float sample )
	{
		sample = 0;
		if ( stopped || remainingFrames == 0 ) return false;
		foreach ( var instruction in instructions )
		{
			Execute( instruction, values );
			if ( stopped ) return false;
		}
		sample = buffers[program.Outputs[0]] * outputGain * 32768f;
		if ( !float.IsFinite( sample ) ) throw new InvalidDataException( "DAT10 synth produced a non-finite sample." );
		remainingFrames--;
		return true;
	}

	internal static byte[] UnsupportedOpcodes( SynthBytecode.Instruction[] instructions ) => instructions
		.Select( instruction => instruction.Opcode ).Distinct().Where( opcode => !IsSupported( opcode ) ).Order().ToArray();

	internal static string FormatOpcodes( byte[] opcodes ) => string.Join( ", ", opcodes.Select( opcode => $"0x{opcode:x2}" ) );

	static bool IsSupported( byte opcode ) => opcode is
		0x00 or 0x01 or >= 0x04 and <= 0x13 or 0x16 or >= 0x1b and <= 0x20 or >= 0x2d and <= 0x2f
		or 0x19 or 0x1a or 0x23 or 0x24 or 0x26 or 0x27 or 0x28 or 0x2a or 0x31 or >= 0x33 and <= 0x35 or 0x39 or 0x3a or 0x3f or 0x40 or >= 0x47 and <= 0x53 or 0x5c or 0x5e or 0x5f or >= 0x68 and <= 0x6a
		or 0x58 or 0x59 or 0x6b or 0x6c or 0x6d or >= 0x71 and <= 0x74 or 0x77 or 0x82 or 0xff;

	void Execute( SynthBytecode.Instruction instruction, float[] values )
	{
		var op = instruction.Opcode;
		if ( op == 0xff ) return;
		int dest = instruction.Operand( 0 );
		switch ( op )
		{
			case 0x00:
				for ( int i = 1; i < instruction.Outputs; i++ ) buffers[instruction.Operand( i )] = buffers[dest];
				break;
			case 0x01:
				for ( int i = 1; i < instruction.Outputs; i++ ) registers[instruction.Operand( i ) & 255] = registers[dest & 255];
				break;
			case 0x04: buffers[dest] = ToNormalized( buffers[dest] ); break;
			case 0x05: registers[dest & 255] = ToNormalized( Scalar( instruction.Operand( 1 ) ) ); break;
			case 0x06: registers[dest & 255] = buffers[instruction.Operand( 1 )]; break;
			case 0x07: buffers[dest] *= buffers[instruction.Operand( 1 )]; break;
			case 0x08: buffers[dest] *= Scalar( instruction.Operand( 1 ) ); break;
			case 0x09: registers[dest & 255] = Scalar( instruction.Operand( 1 ) ) * Scalar( instruction.Operand( 2 ) ); break;
			case 0x0a: buffers[dest] += buffers[instruction.Operand( 1 )]; break;
			case 0x0b: buffers[dest] += Scalar( instruction.Operand( 1 ) ); break;
			case 0x0c: registers[dest & 255] = Scalar( instruction.Operand( 1 ) ) + Scalar( instruction.Operand( 2 ) ); break;
			case 0x0d: buffers[dest] -= buffers[instruction.Operand( 1 )]; break;
			case 0x0e: buffers[dest] -= Scalar( instruction.Operand( 1 ) ); break;
			case 0x0f: buffers[dest] = Scalar( instruction.Operand( 1 ) ) - buffers[dest]; break;
			case 0x10: registers[dest & 255] = Scalar( instruction.Operand( 1 ) ) - Scalar( instruction.Operand( 2 ) ); break;
			case 0x11: buffers[dest] /= buffers[instruction.Operand( 1 )]; break;
			case 0x12: buffers[dest] /= Scalar( instruction.Operand( 1 ) ); break;
			case 0x13: registers[dest & 255] = Scalar( instruction.Operand( 1 ) ) / Scalar( instruction.Operand( 2 ) ); break;
			case 0x16:
				float minimum = Scalar( instruction.Operand( 2 ) );
				float width = MathF.Max( float.Epsilon, Scalar( instruction.Operand( 3 ) ) - minimum );
				float position = Math.Clamp( (Scalar( instruction.Operand( 1 ) ) - minimum) / width, 0f, 1f );
				registers[dest & 255] = Lerp( position, Scalar( instruction.Operand( 4 ) ), Scalar( instruction.Operand( 5 ) ) );
				break;
			case 0x19: buffers[dest] = NextRandom() * 2f - 1f; break;
			case 0x1a:
				int stateIndex = instruction.Operand( 4 );
				if ( instruction.Inputs != 3 || instruction.Outputs != 1 || stateIndex >= randomizers.Length )
					throw new InvalidDataException( "Invalid DAT10 randomizer operands." );
				ref var randomizer = ref randomizers[stateIndex];
				bool trigger = Scalar( instruction.Operand( 1 ) ) >= 1f;
				if ( trigger && !randomizer.TriggerWasHigh )
					randomizer.Value = Lerp( NextRandom(), Scalar( instruction.Operand( 2 ) ), Scalar( instruction.Operand( 3 ) ) );
				randomizer.TriggerWasHigh = trigger;
				registers[dest & 255] = randomizer.Value;
				break;
			case 0x1b: buffers[dest] = MathF.Abs( buffers[dest] ); break;
			case 0x1c: registers[dest & 255] = MathF.Abs( Scalar( instruction.Operand( 1 ) ) ); break;
			case 0x1d: buffers[dest] = MathF.Floor( buffers[dest] ); break;
			case 0x1e: registers[dest & 255] = MathF.Floor( Scalar( instruction.Operand( 1 ) ) ); break;
			case 0x1f: buffers[dest] = MathF.Ceiling( buffers[dest] ); break;
			case 0x20: registers[dest & 255] = MathF.Ceiling( Scalar( instruction.Operand( 1 ) ) ); break;
			case 0x23: buffers[dest] = MathF.Sign( buffers[dest] ); break;
			case 0x24: registers[dest & 255] = MathF.Sign( Scalar( instruction.Operand( 1 ) ) ); break;
			case 0x26: registers[dest & 255] = Scalar( instruction.Operand( 1 ) ) % Scalar( instruction.Operand( 2 ) ); break;
			case 0x27: registers[dest & 255] = MathF.Pow( Scalar( instruction.Operand( 1 ) ), Scalar( instruction.Operand( 2 ) ) ); break;
			case 0x28:
				int exponent = instruction.Operand( 1 );
				buffers[dest] = MathF.Pow( buffers[dest], (exponent & 0xff00) == 0 ? buffers[exponent] : Scalar( exponent ) );
				break;
			case 0x2a:
				int other = instruction.Operand( 1 );
				buffers[instruction.Operand( 2 )] = MathF.Max( buffers[dest], (other & 0xff00) == 0 ? buffers[other] : Scalar( other ) );
				break;
			case 0x2d: buffers[dest] = Lerp( buffers[dest], Scalar( instruction.Operand( 1 ) ), Scalar( instruction.Operand( 2 ) ) ); break;
			case 0x2e: buffers[dest] = Lerp( Scalar( instruction.Operand( 1 ) ), buffers[instruction.Operand( 2 )], buffers[instruction.Operand( 3 )] ); break;
			case 0x2f: registers[dest & 255] = Lerp( Scalar( instruction.Operand( 1 ) ), Scalar( instruction.Operand( 2 ) ), Scalar( instruction.Operand( 3 ) ) ); break;
			case 0x31:
				float threshold = MathF.Abs( Scalar( instruction.Operand( 1 ) ) );
				buffers[dest] = Math.Clamp( buffers[dest], -threshold, threshold );
				break;
			case 0x33: buffers[dest] = SoftClip( buffers[dest], buffers[instruction.Operand( 1 )] ); break;
			case 0x34: buffers[dest] = SoftClip( buffers[dest], Scalar( instruction.Operand( 1 ) ) ); break;
			case 0x35: registers[dest & 255] = SoftClip( Scalar( instruction.Operand( 1 ) ), Scalar( instruction.Operand( 2 ) ) ); break;
			case 0x39:
			case 0x3a:
				ComputeBiquadCoefficients( instruction );
				break;
			case 0x3f:
			case 0x40:
				FilterBiquad( instruction, dest );
				break;
			case 0x47: buffers[dest] = Ramp( buffers[dest], instruction.Operand( 1 ) ); break;
			case 0x48: buffers[dest] = Ramp( Scalar( instruction.Operand( 1 ) ), instruction.Operand( 2 ) ); break;
			case 0x49: registers[dest & 255] = Ramp( Scalar( instruction.Operand( 1 ) ), instruction.Operand( 2 ) ); break;
			case 0x4a: buffers[dest] = MathF.Sin( buffers[dest] * MathF.Tau ); break;
			case 0x4b: registers[dest & 255] = MathF.Sin( Scalar( instruction.Operand( 1 ) ) * MathF.Tau ); break;
			case 0x4c: buffers[dest] = MathF.Cos( buffers[dest] * MathF.Tau ); break;
			case 0x4d: registers[dest & 255] = MathF.Cos( Scalar( instruction.Operand( 1 ) ) * MathF.Tau ); break;
			case 0x4e: buffers[dest] = Triangle( buffers[dest] ); break;
			case 0x4f: registers[dest & 255] = Triangle( Scalar( instruction.Operand( 1 ) ) ); break;
			case 0x50: buffers[dest] = Square( buffers[dest] ); break;
			case 0x51: registers[dest & 255] = Square( Scalar( instruction.Operand( 1 ) ) ); break;
			case 0x52: buffers[dest] = Saw( buffers[dest] ); break;
			case 0x53: registers[dest & 255] = Saw( Scalar( instruction.Operand( 1 ) ) ); break;
			case 0x58:
			case 0x59:
				GenerateEnvelope( instruction, dest );
				break;
			case 0x5c: ExecuteOneShotTimer( instruction ); break;
			case 0x5e: registers[dest & 255] = values[instruction.Operand( 1 ) & 255]; break;
			case 0x5f: stopped = Scalar( dest ) >= 1f; break;
			case 0x68: registers[dest & 255] = NoteFrequency( Scalar( instruction.Operand( 1 ) ) ); break;
			case 0x69: buffers[dest] = NoteFrequency( buffers[dest] ); break;
			case 0x6a:
				ref var held = ref controlStates[instruction.Operand( 3 )];
				if ( Scalar( instruction.Operand( 2 ) ) >= 1f ) held = Scalar( instruction.Operand( 1 ) );
				registers[dest & 255] = (float)held;
				break;
			case 0x6b:
				Decimate( instruction, dest );
				break;
			case 0x6c:
			case 0x6d:
				bool reset = Scalar( instruction.Operand( 1 ) ) >= 1f;
				bool increment = Scalar( instruction.Operand( 2 ) ) >= 1f;
				bool decrement = Scalar( instruction.Operand( 3 ) ) >= 1f;
				float limit = Scalar( instruction.Operand( 4 ) );
				ref var counter = ref controlStates[instruction.Operand( 5 )];
				counter = reset ? 0 : counter + (increment ? 1 : 0) - (decrement ? 1 : 0);
				if ( limit >= 0 && counter >= limit ) counter = 0;
				registers[dest & 255] = op == 0x6d ? (counter == 0 ? 1f : 0f) : (float)counter;
				break;
			case 0x71:
			case 0x72:
			case 0x73:
			case 0x74:
				ApplySmallDelay( instruction, dest );
				break;
			case 0x77: buffers[dest] = Scalar( instruction.Operand( 1 ) ); break;
			case 0x82:
				int choices = instruction.Inputs - 1;
				float selector = Scalar( instruction.Operand( 1 ) );
				if ( choices < 1 || instruction.Outputs != 1 || !float.IsFinite( selector ) )
					throw new InvalidDataException( "Invalid DAT10 normalized scalar switch." );
				int choice = Math.Min( choices - 1, (int)(Math.Clamp( selector, 0f, 1f ) * choices) );
				registers[dest & 255] = Scalar( instruction.Operand( choice + 2 ) );
				break;
		}
	}

	static float Lerp( float t, float minimum, float maximum ) => minimum + t * (maximum - minimum);

	static float SoftClip( float value, float threshold )
	{
		threshold = MathF.Abs( threshold );
		if ( threshold == 0f ) return 0f;
		float normalized = Math.Clamp( value / threshold, -1.5f, 1.5f );
		return threshold * normalized * (1f - (4f / 27f) * normalized * normalized);
	}

	float NextRandom()
	{
		randomState ^= randomState << 13;
		randomState ^= randomState >> 17;
		randomState ^= randomState << 5;
		return (randomState >> 8) * (1f / 16777216f);
	}

	struct RandomizerState
	{
		internal bool TriggerWasHigh;
		internal float Value;
	}
	static float ToNormalized( float value ) => (value + 1f) * 0.5f;
	static float NoteFrequency( float note ) => 440f * MathF.Pow( 2f, (note - 69f) / 12f );
	static float Cycle( float phase ) => phase - MathF.Floor( phase );
	static float Triangle( float phase ) => 1f - 4f * MathF.Abs( Cycle( phase ) - 0.5f );
	static float Square( float phase ) => Cycle( phase ) >= 0.5f ? -1f : 1f;
	static float Saw( float phase ) => 2f * Cycle( phase ) - 1f;

	struct EnvelopeState
	{
		internal bool TriggerWasHigh;
		internal bool Started;
		internal bool Releasing;
		internal bool Finished;
		internal long Position, PredelayEnd, AttackEnd, DecayEnd, HoldEnd, ReleaseLength;
		internal float Sustain, Level, ReleaseLevel;

		internal void StartRelease()
		{
			Releasing = true;
			ReleaseLevel = Level;
			Position = 0;
		}
	}

	void GenerateEnvelope( SynthBytecode.Instruction instruction, int destination )
	{
		int outputs = instruction.Outputs;
		if ( instruction.Inputs != 7 || outputs is < 1 or > 2 )
			throw new InvalidDataException( "Invalid DAT10 envelope operand layout." );
		int state = instruction.Operand( outputs + 7 );
		if ( state >= envelopes.Length ) throw new InvalidDataException( $"DAT10 envelope state {state} is outside the program." );
		ref var envelope = ref envelopes[state];
		bool trigger = Scalar( instruction.Operand( outputs + 6 ) ) >= 1f;
		bool interruptible = instruction.Opcode == 0x58;
		if ( trigger && !envelope.TriggerWasHigh && (!envelope.Started || envelope.Finished) )
		{
			long predelay = DurationFrames( instruction.Operand( outputs ) );
			long attack = DurationFrames( instruction.Operand( outputs + 1 ) );
			long decay = DurationFrames( instruction.Operand( outputs + 2 ) );
			float hold = Scalar( instruction.Operand( outputs + 4 ) );
			envelope = new()
			{
				Started = true,
				PredelayEnd = predelay,
				AttackEnd = predelay + attack,
				DecayEnd = predelay + attack + decay,
				HoldEnd = hold == -1f ? long.MaxValue : predelay + attack + decay + DurationFrames( instruction.Operand( outputs + 4 ) ),
				ReleaseLength = DurationFrames( instruction.Operand( outputs + 5 ) ),
				Sustain = Math.Clamp( Scalar( instruction.Operand( outputs + 3 ) ), 0f, 1f )
			};
		}
		else if ( interruptible && !trigger && envelope.TriggerWasHigh && envelope.Started && !envelope.Releasing && !envelope.Finished )
			envelope.StartRelease();
		envelope.TriggerWasHigh = trigger;

		if ( envelope.Started && !envelope.Finished )
		{
			if ( !envelope.Releasing && envelope.Position >= envelope.HoldEnd )
			{
				envelope.Level = envelope.Sustain;
				envelope.StartRelease();
			}
			long frame = envelope.Position;
			if ( envelope.Releasing )
			{
				envelope.Finished = frame >= envelope.ReleaseLength;
				envelope.Level = envelope.Finished ? 0f : envelope.ReleaseLevel * ReleaseGain( frame / (float)envelope.ReleaseLength );
			}
			else if ( frame < envelope.PredelayEnd ) envelope.Level = 0f;
			else if ( frame < envelope.AttackEnd )
				envelope.Level = (frame - envelope.PredelayEnd) / (float)(envelope.AttackEnd - envelope.PredelayEnd);
			else if ( frame < envelope.DecayEnd )
				envelope.Level = Lerp( (frame - envelope.AttackEnd) / (float)(envelope.DecayEnd - envelope.AttackEnd), 1f, envelope.Sustain );
			else envelope.Level = envelope.Sustain;
			envelope.Position++;
		}

		buffers[destination] = envelope.Level;
		if ( outputs == 2 ) registers[instruction.Operand( 1 ) & 255] = envelope.Finished ? 1f : 0f;
	}

	static float ReleaseGain( float fraction )
	{
		const float tail = 0.001f;
		return (MathF.Pow( tail, fraction ) - tail) / (1f - tail);
	}

	void ApplySmallDelay( SynthBytecode.Instruction instruction, int destination )
	{
		bool hasFeedback = instruction.Opcode is 0x73 or 0x74;
		if ( instruction.Outputs != 1 || instruction.Inputs is < 2 or > 3 || (hasFeedback && instruction.Inputs != 3) )
			throw new InvalidDataException( "Invalid DAT10 small delay operands." );
		int state = instruction.Operand( instruction.Inputs );
		if ( state >= smallDelays.Length ) throw new InvalidDataException( $"DAT10 delay state {state} is outside the program." );
		float length = MathF.Abs( Scalar( instruction.Operand( 1 ) ) );
		float feedback = hasFeedback ? Scalar( instruction.Operand( 2 ) ) : 0f;
		if ( !float.IsFinite( length ) || length > SmallDelayState.Capacity || !float.IsFinite( feedback ) )
			throw new InvalidDataException( "Invalid DAT10 small delay or feedback." );
		if ( instruction.Opcode is 0x72 or 0x74 ) length = MathF.Floor( length );
		buffers[destination] = smallDelays[state].Process( buffers[destination], length, feedback );
	}

	struct SmallDelayState
	{
		internal const int Capacity = 8;

		[System.Runtime.CompilerServices.InlineArray( Capacity )]
		struct History
		{
			float sample;
		}

		History history;
		int next;

		internal float Process( float input, float length, float feedback )
		{
			int frames = (int)length;
			float fraction = length - frames;
			float delayed = frames == 0 ? input : history[(next + Capacity - frames) % Capacity];
			if ( fraction > 0f )
				delayed = Lerp( fraction, delayed, history[(next + Capacity - frames - 1) % Capacity] );

			history[next] = input + delayed * feedback;
			next = (next + 1) % Capacity;
			return delayed;
		}
	}

	void Decimate( SynthBytecode.Instruction instruction, int destination )
	{
		int index = instruction.Operand( 3 );
		if ( index >= decimators.Length ) throw new InvalidDataException( $"DAT10 decimator state {index} is outside the program." );
		float bitDepth = Scalar( instruction.Operand( 1 ) );
		float sampleRate = Scalar( instruction.Operand( 2 ) );
		if ( !float.IsFinite( bitDepth ) || !float.IsFinite( sampleRate ) )
			throw new InvalidDataException( "Invalid DAT10 decimator bit depth or sample rate." );
		buffers[destination] = decimators[index].Process( buffers[destination], bitDepth, sampleRate );
	}

	struct DecimatorState
	{
		bool started;
		double phase;
		float held;

		internal float Process( float input, float bitDepth, float sampleRate )
		{
			if ( started ) phase += Math.Clamp( sampleRate, 0f, 1f );
			if ( !started || phase >= 1 )
			{
				started = true;
				phase -= Math.Floor( phase );
				float levels = float.Exp2( Math.Clamp( bitDepth, 0f, 1f ) * 16f );
				held = MathF.Truncate( input * levels ) / levels;
			}
			return held;
		}
	}

	void FilterBiquad( SynthBytecode.Instruction instruction, int buffer )
	{
		int index = instruction.Operand( 6 );
		if ( index >= biquads.Length ) throw new InvalidDataException( $"DAT10 biquad state {index} is outside the program." );
		ref var state = ref biquads[index];
		var coefficients = new BiquadCoefficients(
			Scalar( instruction.Operand( 1 ) ), Scalar( instruction.Operand( 2 ) ), Scalar( instruction.Operand( 3 ) ),
			Scalar( instruction.Operand( 4 ) ), Scalar( instruction.Operand( 5 ) ) );
		float filtered = state.First.Filter( buffers[buffer], coefficients );
		buffers[buffer] = instruction.Opcode == 0x40 ? state.Second.Filter( filtered, coefficients ) : filtered;
	}

	void ComputeBiquadCoefficients( SynthBytecode.Instruction instruction )
	{
		if ( instruction is not { Inputs: 2, Outputs: 5 } ) throw new InvalidDataException( "Invalid DAT10 biquad coefficients operands." );
		int firstRegister = instruction.Operand( 0 ) & 255;
		float cutoff = Scalar( instruction.Operand( 5 ) );
		float bandwidth = Scalar( instruction.Operand( 6 ) );
		ref var state = ref biquadParameters[firstRegister];
		if ( state.Opcode != instruction.Opcode || state.Cutoff != cutoff || state.Bandwidth != bandwidth )
		{
			if ( !float.IsFinite( cutoff ) || !float.IsFinite( bandwidth ) )
				throw new InvalidDataException( "DAT10 biquad parameters must be finite." );
			double angle = Math.Tau * Math.Clamp( cutoff, 1f, rate * 0.49f ) / rate;
			double cos = Math.Cos( angle );
			BiquadCoefficients coefficients;
			if ( instruction.Opcode == 0x39 )
			{
				double sin = Math.Sin( angle );
				double alpha = sin * Math.Sinh( Math.Log( 2 ) * 0.5 * Math.Clamp( bandwidth, 0.001f, 16f ) * angle / sin );
				double scale = 1d / (1d + alpha);
				float b0 = (float)((1d + cos) * 0.5 * scale);
				coefficients = new( b0, -2f * b0, b0, (float)(-2d * cos * scale), (float)((1d - alpha) * scale) );
			}
			else
			{
				double alpha = Math.Tan( Math.PI * Math.Clamp( bandwidth, 1f, rate * 0.49f ) / rate );
				double scale = 1d / (1d + alpha);
				float b0 = (float)(alpha * scale);
				coefficients = new( b0, 0f, -b0, (float)(-2d * cos * scale), (float)((1d - alpha) * scale) );
			}
			state = new( instruction.Opcode, cutoff, bandwidth, coefficients );
		}
		var result = state.Coefficients;
		registers[firstRegister] = result.B0;
		registers[instruction.Operand( 1 ) & 255] = result.B1;
		registers[instruction.Operand( 2 ) & 255] = result.B2;
		registers[instruction.Operand( 3 ) & 255] = result.A1;
		registers[instruction.Operand( 4 ) & 255] = result.A2;
	}

	readonly record struct BiquadCoefficients( float B0, float B1, float B2, float A1, float A2 );
	readonly record struct BiquadParameterState( byte Opcode, float Cutoff, float Bandwidth, BiquadCoefficients Coefficients );

	struct BiquadState
	{
		internal BiquadSection First, Second;
	}

	struct BiquadSection
	{
		float z1, z2;

		internal float Filter( float input, BiquadCoefficients coefficients )
		{
			float output = coefficients.B0 * input + z1;
			z1 = coefficients.B1 * input - coefficients.A1 * output + z2;
			z2 = coefficients.B2 * input - coefficients.A2 * output;
			return output;
		}
	}

	struct OneShotTimer
	{
		internal bool Started;
		internal bool TriggerWasHigh;
		internal long Position;
		internal long PredelayEnd, AttackEnd, DecayEnd, HoldEnd, ReleaseEnd;
	}

	void ExecuteOneShotTimer( SynthBytecode.Instruction instruction )
	{
		ref var timer = ref timers[instruction.Operand( 11 )];
		bool triggered = Scalar( instruction.Operand( 5 ) ) >= 1f;
		bool running = timer.Started && timer.Position < timer.ReleaseEnd;
		if ( triggered && !timer.TriggerWasHigh && !running )
		{
			timer.Started = true;
			timer.Position = 0;
			timer.PredelayEnd = DurationFrames( instruction.Operand( 6 ) );
			timer.AttackEnd = timer.PredelayEnd + DurationFrames( instruction.Operand( 7 ) );
			timer.DecayEnd = timer.AttackEnd + DurationFrames( instruction.Operand( 8 ) );
			timer.HoldEnd = timer.DecayEnd + DurationFrames( instruction.Operand( 9 ) );
			timer.ReleaseEnd = timer.HoldEnd + DurationFrames( instruction.Operand( 10 ) );
			running = timer.ReleaseEnd > 0;
		}
		timer.TriggerWasHigh = triggered;

		long frame = timer.Position;
		registers[instruction.Operand( 0 ) & 255] = timer.Started && !running ? 1f : 0f;
		registers[instruction.Operand( 1 ) & 255] = running && frame >= timer.PredelayEnd && frame < timer.AttackEnd ? 1f : 0f;
		registers[instruction.Operand( 2 ) & 255] = running && frame >= timer.AttackEnd && frame < timer.DecayEnd ? 1f : 0f;
		registers[instruction.Operand( 3 ) & 255] = running && frame >= timer.DecayEnd && frame < timer.HoldEnd ? 1f : 0f;
		registers[instruction.Operand( 4 ) & 255] = running && frame >= timer.HoldEnd ? 1f : 0f;
		if ( running ) timer.Position++;
	}

	long DurationFrames( int operand )
	{
		double frames = Scalar( operand ) * (double)rate;
		if ( !double.IsFinite( frames ) || frames < 0 || frames > int.MaxValue )
			throw new InvalidDataException( "Invalid DAT10 trigger duration." );
		return (long)Math.Round( frames, MidpointRounding.AwayFromZero );
	}

	float Ramp( float hertz, int state )
	{
		double phase = phases[state];
		double next = phase + hertz / (double)rate;
		phases[state] = next - Math.Floor( next );
		return (float)phase;
	}

	float Scalar( int operand )
	{
		int index = operand & 255;
		return (operand >> 8) switch
		{
			1 => registers[index],
			0 or 2 => index < 2 ? index : program.Constants[index - 2],
			_ => throw new InvalidDataException( "Unknown DAT10 scalar operand." )
		};
	}
}
