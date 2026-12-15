namespace GtaV;

internal static class MountRendering
{
#if GTAV_STOCK_ENGINE
	internal static bool ShouldDeferFrameOutput => false;
#else
	internal static bool ShouldDeferFrameOutput => Sandbox.BorealisVulkanRenderBackend.ShouldDeferFrameOutput;
#endif
}
