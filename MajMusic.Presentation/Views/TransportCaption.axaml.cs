#nullable enable

using Avalonia.Controls;

namespace MajMusic.Presentation.Views
{
    /// <summary>Displays readable music or chart metadata independently of playback-bar input.</summary>
    public partial class TransportCaption : UserControl
    {
        /// <summary>Creates the compact caption shared by both player bars.</summary>
        public TransportCaption()
        {
            InitializeComponent();
        }
    }
}
