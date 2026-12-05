#nullable enable

using AndroidX.Core.Content;
using Java.Interop;

namespace MajMusic.Android.Storage
{
    /// <summary>Exposes only the private cache of explicitly shared diagnostic snapshots.</summary>
    [JniTypeSignature("com/icecloud/majmusic/DiagnosticLogFileProvider", GenerateJavaPeer = true)]
    public sealed class DiagnosticLogFileProvider : FileProvider
    {
    }
}
