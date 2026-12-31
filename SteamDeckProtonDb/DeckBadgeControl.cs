using Playnite.SDK.Controls;
using Playnite.SDK.Models;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace SteamDeckProtonDb
{
    internal static class DeckBadgeStatus
    {
        /// <summary>
        /// Reads the Steam Deck status from tag and feature names. The kind that is switched on in
        /// settings wins, because the other may be left over from before it was switched off.
        /// </summary>
        internal static SteamDeckCompatibility Detect(
            IEnumerable<string> tagNames,
            IEnumerable<string> featureNames,
            SteamDeckProtonDbSettings settings)
        {
            settings = settings ?? new SteamDeckProtonDbSettings();
            var prefix = settings.SteamDeckTagPrefix;
            var fromTags = Match(
                tagNames,
                prefix + settings.SteamDeckVerifiedTag,
                prefix + settings.SteamDeckPlayableTag,
                prefix + settings.SteamDeckUnsupportedTag);
            var fromFeatures = Match(
                featureNames,
                settings.SteamDeckVerifiedFeature,
                settings.SteamDeckPlayableFeature,
                settings.SteamDeckUnsupportedFeature);

            var featuresFirst = settings.EnableFeatures && !settings.EnableTags;
            var first = featuresFirst ? fromFeatures : fromTags;
            var second = featuresFirst ? fromTags : fromFeatures;
            return first != SteamDeckCompatibility.Unknown ? first : second;
        }

        private static SteamDeckCompatibility Match(IEnumerable<string> names, string verified, string playable, string unsupported)
        {
            foreach (var name in names ?? Enumerable.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(name)) continue;
                if (string.Equals(name, verified, StringComparison.OrdinalIgnoreCase)) return SteamDeckCompatibility.Verified;
                if (string.Equals(name, playable, StringComparison.OrdinalIgnoreCase)) return SteamDeckCompatibility.Playable;
                if (string.Equals(name, unsupported, StringComparison.OrdinalIgnoreCase)) return SteamDeckCompatibility.Unsupported;
            }

            return SteamDeckCompatibility.Unknown;
        }
    }

    /// <summary>
    /// Badge that themes place with a ContentControl named SteamDeckProtonDb_CardBadge
    /// or SteamDeckProtonDb_DetailsBadge. Takes no space when it is switched off or the status is unknown.
    /// Built in code, so there is no XAML file to deploy.
    /// </summary>
    public class DeckBadgeControl : PluginUserControl
    {
        private static readonly Brush background = Frozen(0xD9, 0x17, 0x1A, 0x21);
        private static readonly Brush deckBrush = Frozen(0xFF, 0xE6, 0xE8, 0xEB);
        private static readonly Brush verifiedBrush = Frozen(0xFF, 0x6C, 0xCB, 0x3F);
        private static readonly Brush playableBrush = Frozen(0xFF, 0xFF, 0xC8, 0x2C);
        private static readonly Brush unsupportedBrush = Frozen(0xFF, 0xF0, 0x6A, 0x5F);

        // Handheld outline with the screen and sticks cut out
        private static readonly Geometry deckShape = Parse(
            "F0 M10,7 H28 A5,5 0 0 1 33,12 V16 A5,5 0 0 1 28,21 H10 A5,5 0 0 1 5,16 V12 A5,5 0 0 1 10,7 Z "
            + "M12,9.5 H26 V18.5 H12 Z "
            + "M7,12 A1.5,1.5 0 1 1 10,12 A1.5,1.5 0 1 1 7,12 Z "
            + "M28,12 A1.5,1.5 0 1 1 31,12 A1.5,1.5 0 1 1 28,12 Z");
        private static readonly Geometry checkMark = Parse("M42,14.5 L45,17.5 L50.5,11");
        private static readonly Geometry infoMark = Parse("M46,13.5 V18 M46,10 V10.1");
        private static readonly Geometry crossMark = Parse("M43,11 L49,17 M49,11 L43,17");

        private readonly Func<Game, SteamDeckCompatibility> getStatus;
        private readonly SteamDeckProtonDbSettings settings;
        private readonly Func<SteamDeckProtonDbSettings, bool> isShown;
        private readonly Func<string, string> getString;
        private readonly Ellipse disc;
        private readonly Path mark;

        internal SteamDeckCompatibility Status { get; private set; }

        internal DeckBadgeControl(
            Func<Game, SteamDeckCompatibility> getStatus,
            SteamDeckProtonDbSettings settings,
            Func<SteamDeckProtonDbSettings, bool> isShown,
            Func<string, string> getString = null)
        {
            this.getStatus = getStatus ?? throw new ArgumentNullException(nameof(getStatus));
            this.settings = settings ?? throw new ArgumentNullException(nameof(settings));
            this.isShown = isShown ?? throw new ArgumentNullException(nameof(isShown));
            this.getString = getString;

            disc = new Ellipse { Width = 18, Height = 18 };
            Canvas.SetLeft(disc, 37);
            Canvas.SetTop(disc, 5);
            mark = new Path
            {
                Stroke = Brushes.Black,
                StrokeThickness = 2.4,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round
            };

            var canvas = new Canvas { Width = 60, Height = 28 };
            canvas.Children.Add(new Rectangle { Width = 60, Height = 28, RadiusX = 8, RadiusY = 8, Fill = background });
            canvas.Children.Add(new Path { Data = deckShape, Fill = deckBrush });
            canvas.Children.Add(disc);
            canvas.Children.Add(mark);

            Content = new Viewbox { Stretch = Stretch.Uniform, Child = canvas };
            Focusable = false;
            IsTabStop = false;
            Show(SteamDeckCompatibility.Unknown);

            // Weak, because the settings outlive every card
            PropertyChangedEventManager.AddHandler(settings, OnSettingsPropertyChanged, string.Empty);
        }

        public override void GameContextChanged(Game oldContext, Game newContext)
        {
            // Weak subscription: list items are recycled and discarded without a dependable teardown
            if (oldContext != null)
            {
                PropertyChangedEventManager.RemoveHandler(oldContext, OnGamePropertyChanged, string.Empty);
            }

            if (newContext != null)
            {
                PropertyChangedEventManager.AddHandler(newContext, OnGamePropertyChanged, string.Empty);
            }

            Refresh(newContext);
        }

        private void OnGamePropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (!string.IsNullOrEmpty(e.PropertyName)
                && e.PropertyName != nameof(Game.TagIds)
                && e.PropertyName != nameof(Game.FeatureIds))
            {
                return;
            }

            RefreshOnUiThread();
        }

        private void OnSettingsPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            // Auto-fetch saves this timestamp, which has no effect on the badge
            if (e.PropertyName != nameof(SteamDeckProtonDbSettings.LastAutoLibUpdateTime))
            {
                RefreshOnUiThread();
            }
        }

        private void RefreshOnUiThread()
        {
            // Bulk updates and auto-fetch change games on a background thread
            if (Dispatcher.CheckAccess())
            {
                Refresh(GameContext);
            }
            else
            {
                Dispatcher.BeginInvoke(new Action(() => Refresh(GameContext)));
            }
        }

        private void Refresh(Game game)
        {
            Show(game == null || !isShown(settings) ? SteamDeckCompatibility.Unknown : getStatus(game));
        }

        private void Show(SteamDeckCompatibility status)
        {
            Status = status;
            switch (status)
            {
                case SteamDeckCompatibility.Verified:
                    Apply(verifiedBrush, checkMark, "LOC_SteamDeckProtonDb_Badge_Verified", "Steam Deck: Verified");
                    break;
                case SteamDeckCompatibility.Playable:
                    Apply(playableBrush, infoMark, "LOC_SteamDeckProtonDb_Badge_Playable", "Steam Deck: Playable");
                    break;
                case SteamDeckCompatibility.Unsupported:
                    Apply(unsupportedBrush, crossMark, "LOC_SteamDeckProtonDb_Badge_Unsupported", "Steam Deck: Unsupported");
                    break;
                default:
                    ToolTip = null;
                    Visibility = Visibility.Collapsed;
                    break;
            }
        }

        private void Apply(Brush color, Geometry shape, string textKey, string fallbackText)
        {
            disc.Fill = color;
            mark.Data = shape;
            ToolTip = getString?.Invoke(textKey) ?? fallbackText;
            Visibility = Visibility.Visible;
        }

        private static Brush Frozen(byte a, byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            brush.Freeze();
            return brush;
        }

        private static Geometry Parse(string data)
        {
            var geometry = Geometry.Parse(data);
            geometry.Freeze();
            return geometry;
        }
    }
}
