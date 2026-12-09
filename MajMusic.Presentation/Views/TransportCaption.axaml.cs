#nullable enable

using Avalonia;
using Avalonia.Controls;

namespace MajMusic.Presentation.Views
{
    /// <summary>Displays readable music or chart metadata independently of playback-bar input.</summary>
    public partial class TransportCaption : UserControl
    {
        /// <summary>Defines the optional message shown when audio playback is unavailable or fails.</summary>
        public static readonly StyledProperty<string?> PlaybackHintProperty =
            AvaloniaProperty.Register<TransportCaption, string?>(nameof(PlaybackHint));

        /// <summary>Gets or sets the error message shown on the caption's secondary line.</summary>
        public string? PlaybackHint
        {
            get => GetValue(PlaybackHintProperty);
            set => SetValue(PlaybackHintProperty, value);
        }

        /// <summary>Creates the compact caption shared by both player bars.</summary>
        public TransportCaption()
        {
            InitializeComponent();
        }
    }
}
