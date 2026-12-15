using Sandbox;
using Sandbox.Mounting;

namespace GtaV;

internal static class MountTextureUpload
{
	internal static Texture Create( int width, int height, ImageFormat format, int mipCount, byte[] pixels )
	{
#if GTAV_STOCK_ENGINE
		return Texture.Create( width, height, format ).WithData( pixels ).WithMips( mipCount ).WithStaticUsage().Finish();
#else
		return TextureLoader.FromOwnedMipData( width, height, format, mipCount, pixels );
#endif
	}
}
