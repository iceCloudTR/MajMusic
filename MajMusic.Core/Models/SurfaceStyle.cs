#nullable enable

namespace MajMusic.Core.Models
{
    /// <summary>Chooses the material of elevated controls independently of light and dark mode.</summary>
    public enum SurfaceStyle
    {
        /// <summary>Transmits artwork through a clear lens with a directional edge.</summary>
        LiquidGlass = 0,
        /// <summary>Diffuses artwork through a frosted, softly tinted surface.</summary>
        GaussianBlur = 1
    }
}
