using NUnit.Framework;
using Playnite.SDK.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace SteamDeckProtonDb.Tests
{
    [TestFixture]
    [Apartment(ApartmentState.STA)]
    public class DeckBadgeTests
    {
        private static DeckBadgeControl NewBadge(Func<Game, SteamDeckCompatibility> getStatus)
        {
            return new DeckBadgeControl(getStatus, new SteamDeckProtonDbSettings(), _ => true);
        }

        [Test]
        public void Badges_AreToggledSeparatelyWithoutRestart()
        {
            var settings = new SteamDeckProtonDbSettings();
            var game = new Game("Game");
            var card = new DeckBadgeControl(_ => SteamDeckCompatibility.Verified, settings, s => s.ShowCardBadge) { GameContext = game };
            var details = new DeckBadgeControl(_ => SteamDeckCompatibility.Verified, settings, s => s.ShowDetailsBadge) { GameContext = game };
            Assert.AreEqual(Visibility.Visible, card.Visibility);
            Assert.AreEqual(Visibility.Visible, details.Visibility);

            settings.BeginEdit();
            settings.ShowDetailsBadge = false;
            Assert.AreEqual(Visibility.Visible, card.Visibility);
            Assert.AreEqual(Visibility.Collapsed, details.Visibility);

            settings.ShowCardBadge = false;
            Assert.AreEqual(Visibility.Collapsed, card.Visibility);

            settings.CancelEdit();
            Assert.AreEqual(Visibility.Visible, card.Visibility);
            Assert.AreEqual(Visibility.Visible, details.Visibility);
        }

        [TestCase("steamdeck:verified", SteamDeckCompatibility.Verified)]
        [TestCase("SteamDeck:Playable", SteamDeckCompatibility.Playable)]
        [TestCase("steamdeck:unsupported", SteamDeckCompatibility.Unsupported)]
        [TestCase("protondb:platinum", SteamDeckCompatibility.Unknown)]
        [TestCase("verified", SteamDeckCompatibility.Unknown)]
        public void Detect_ReadsTags(string tag, SteamDeckCompatibility expected)
        {
            Assert.AreEqual(expected, DeckBadgeStatus.Detect(new[] { null, "RPG", tag }, null, new SteamDeckProtonDbSettings()));
        }

        [Test]
        public void Detect_FallsBackToFeatures()
        {
            Assert.AreEqual(SteamDeckCompatibility.Playable,
                DeckBadgeStatus.Detect(new[] { "RPG" }, new[] { "Steamdeck Playable" }, new SteamDeckProtonDbSettings()));
        }

        [TestCase(true, true, SteamDeckCompatibility.Verified)]
        [TestCase(false, true, SteamDeckCompatibility.Unsupported)]
        public void Detect_PrefersTheEnabledKind(bool tags, bool features, SteamDeckCompatibility expected)
        {
            var settings = new SteamDeckProtonDbSettings { EnableTags = tags, EnableFeatures = features };
            Assert.AreEqual(expected,
                DeckBadgeStatus.Detect(new[] { "steamdeck:verified" }, new[] { "Steamdeck Unsupported" }, settings));
        }

        [Test]
        public void Detect_UsesCustomNames()
        {
            var settings = new SteamDeckProtonDbSettings { SteamDeckTagPrefix = "Deck - ", SteamDeckVerifiedTag = "Great" };
            Assert.AreEqual(SteamDeckCompatibility.Verified, DeckBadgeStatus.Detect(new[] { "deck - great" }, null, settings));
        }

        [Test]
        public void Badge_FollowsGameAndHidesWhenUnknown()
        {
            var statuses = new Dictionary<Game, SteamDeckCompatibility>();
            var first = new Game("First");
            var second = new Game("Second");
            statuses[first] = SteamDeckCompatibility.Verified;
            statuses[second] = SteamDeckCompatibility.Unknown;
            var badge = NewBadge(g => statuses[g]);
            Assert.AreEqual(Visibility.Collapsed, badge.Visibility);

            badge.GameContext = first;
            Assert.AreEqual(Visibility.Visible, badge.Visibility);
            Assert.AreEqual("Steam Deck: Verified", badge.ToolTip);

            badge.GameContext = second;
            Assert.AreEqual(Visibility.Collapsed, badge.Visibility);

            // A recycled card must ignore its previous game
            statuses[first] = SteamDeckCompatibility.Playable;
            first.TagIds = new List<Guid> { Guid.NewGuid() };
            Assert.AreEqual(SteamDeckCompatibility.Unknown, badge.Status);
        }

        [Test]
        public void Badge_UpdatesWhenTagsChangeOnBackgroundThread()
        {
            var status = SteamDeckCompatibility.Unknown;
            var game = new Game("Game");
            var badge = NewBadge(_ => status);
            badge.GameContext = game;

            status = SteamDeckCompatibility.Unsupported;
            Task.Run(() => game.TagIds = new List<Guid> { Guid.NewGuid() }).Wait();
            badge.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);

            Assert.AreEqual(SteamDeckCompatibility.Unsupported, badge.Status);
            Assert.AreEqual(Visibility.Visible, badge.Visibility);
        }

        [TestCase(SteamDeckCompatibility.Verified)]
        [TestCase(SteamDeckCompatibility.Playable)]
        [TestCase(SteamDeckCompatibility.Unsupported)]
        public void Badge_RendersAtThemeHeight(SteamDeckCompatibility status)
        {
            var badge = NewBadge(_ => status);
            badge.GameContext = new Game("Game");
            badge.Height = 28;
            badge.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert.AreEqual(60, badge.DesiredSize.Width, 0.5);
            badge.Arrange(new Rect(badge.DesiredSize));

            var bitmap = new RenderTargetBitmap(240, 112, 384, 384, PixelFormats.Pbgra32);
            bitmap.Render(badge);
            var pixel = new byte[4];
            bitmap.CopyPixels(new Int32Rect(156, 56, 1, 1), pixel, 4, 0);
            Assert.AreEqual(255, pixel[3], "status disc should be opaque");

            // Set DECK_BADGE_RENDER_DIR to save the images for a visual check
            var folder = Environment.GetEnvironmentVariable("DECK_BADGE_RENDER_DIR");
            if (!string.IsNullOrEmpty(folder))
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using (var file = File.Create(Path.Combine(folder, status + ".png"))) encoder.Save(file);
            }
        }
    }
}
