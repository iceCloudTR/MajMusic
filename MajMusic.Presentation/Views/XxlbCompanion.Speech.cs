#nullable enable

using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Platform;
using MajMusic.Core.Playback;

namespace MajMusic.Presentation.Views
{
    public sealed partial class XxlbCompanion
    {
        private readonly TextBlock _line = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
        private readonly Border _bubble = new() { Name = "XxlbSpeech", IsVisible = false, IsHitTestVisible = false, MaxWidth = 228,
            CornerRadius = new CornerRadius(12, 12, 12, 3), BorderThickness = new Thickness(1), Padding = new Thickness(11, 6) };
        private CancellationTokenSource? _interaction;
        private int _lastReaction = -1;
        private int _lastVoice = -1;

        private void InitializeInteraction()
        {
            Cursor = new Cursor(StandardCursorType.Hand);
            Focusable = false;
            ClipToBounds = true;
            AutomationProperties.SetName(this, "戳一戳小小蓝白");
            AutomationProperties.SetLiveSetting(_bubble, AutomationLiveSetting.Polite);
            _line[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("MusicTextBrush");
            _bubble[!Border.BackgroundProperty] = new DynamicResourceExtension("MusicRaisedBrush");
            _bubble[!Border.BorderBrushProperty] = new DynamicResourceExtension("MusicHairlineBrush");
            _bubble.Child = _line;
            Child = _bubble;
        }

        /// <inheritdoc />
        protected override Size MeasureOverride(Size availableSize)
        {
            // Speech overlays the reserved area. It never asks the composer for more space.
            _bubble.Measure(availableSize);
            return default;
        }

        /// <inheritdoc />
        protected override Size ArrangeOverride(Size finalSize)
        {
            if (_bubble.IsVisible)
            {
                var bubble = _bubble.DesiredSize;
                var sprite = RestBounds(finalSize);
                var top = Math.Max(0, sprite.Y - bubble.Height - 3);
                _bubble.Arrange(new Rect((finalSize.Width - bubble.Width) / 2, top, bubble.Width, bubble.Height));
            }
            return finalSize;
        }

        private void Poke()
        {
            if (_clip == CompanionMode.Hidden || _interaction is not null || _pose?.IsReacting(AnimationSeconds) == true || !IsEffectivelyVisible)
            {
                return;
            }
            _lastReaction = NextExcept(_lastReaction, XxlbArtwork.Reactions.Length);
            _lastVoice = NextExcept(_lastVoice, 7);
            var reaction = XxlbArtwork.Reactions[_lastReaction];
            var line = Random.Shared.Next(2) == 0 ? reaction.FirstLine : reaction.SecondLine;
            _line.Text = line;
            AutomationProperties.SetName(_bubble, line);
            _bubble.IsVisible = true;
            InvalidateArrange();
            _interaction = new CancellationTokenSource();
            var voice = _owner is { IsMuted: false, Volume: > 0 } owner ? owner.CompanionVoice : null;
            StartReaction(reaction.Clip);
            _ = ReactAsync(_interaction, voice, _lastVoice + 1);
        }

        private static int NextExcept(int previous, int count)
        {
            if (previous < 0)
            {
                return Random.Shared.Next(count);
            }
            return (previous + 1 + Random.Shared.Next(count - 1)) % count;
        }

        private async Task ReactAsync(CancellationTokenSource request, IPlaybackCueOutput? voice, int voiceNumber)
        {
            try
            {
                var token = request.Token;
                await Task.WhenAll(HideSpeechAfterAsync(token), PlayVoiceAsync(voice, voiceNumber, token));
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            catch (Exception exception)
            {
                Trace.TraceWarning("XXLB reaction: {0}", exception.GetType().Name);
            }
            finally
            {
                if (_interaction == request)
                {
                    _interaction = null;
                    _bubble.IsVisible = false;
                }
                request.Dispose();
            }
        }

        private async Task HideSpeechAfterAsync(CancellationToken token)
        {
            await Task.Delay(TimeSpan.FromSeconds(6), token);
            token.ThrowIfCancellationRequested();
            _bubble.IsVisible = false;
        }

        private static async Task PlayVoiceAsync(IPlaybackCueOutput? output, int number, CancellationToken token)
        {
            if (output is not null)
            {
                using var audio = AssetLoader.Open(XxlbArtwork.Asset($"voice-{number}.ogg"));
                await output.PlayCueAsync(audio, token);
            }
        }

        private void ResetInteraction(bool easeOut = false)
        {
            var request = _interaction;
            _interaction = null;
            request?.Cancel();
            _bubble.IsVisible = false;
            _pendingReaction = 0;
            if (easeOut)
            {
                _pose?.Release(AnimationSeconds);
            }
            else
            {
                _pose?.Clear();
                _targetGaze = Gaze = default;
            }
            ReleasePress();
            InvalidateVisual();
        }
    }
}
