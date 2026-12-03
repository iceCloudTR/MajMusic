#nullable enable

namespace MajMusic.Core.Models
{
    /// <summary>Determines which source group appears first in keyword search results.</summary>
    public enum SearchSourcePriority
    {
        /// <summary>Places local music before entries indexed from Net sources.</summary>
        LocalFirst,

        /// <summary>Places entries indexed from Net sources before local music.</summary>
        OnlineFirst
    }
}
