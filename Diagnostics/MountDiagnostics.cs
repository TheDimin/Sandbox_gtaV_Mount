using Sandbox;

namespace GtaV;

internal static class MountDiagnostics
{
#if DEBUG
	[ConVar( "gtav_debug_fallbacks", Help = "Report optional GTA asset and vehicle fallbacks." )]
	internal static bool ShowFallbacks { get; set; }
#endif

	[System.Diagnostics.Conditional( "DEBUG" )]
	internal static void Fallback( string message )
	{
#if DEBUG
		if ( ShowFallbacks ) WorldSession.StreamingLog.Info( message );
#endif
	}
}
