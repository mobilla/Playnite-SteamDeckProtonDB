using NUnit.Framework;
using Playnite.SDK.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace SteamDeckProtonDb.Tests
{
    [TestFixture]
    public class RefreshFilterTests
    {
        private static readonly Guid completed = Guid.NewGuid();
        private static readonly Guid pc = Guid.NewGuid();
        private static readonly Guid console = Guid.NewGuid();

        private static Game CreateGame(Guid status = default, params Guid[] platforms)
        {
            return new Game("Game") { Id = Guid.NewGuid(), GameId = "10", CompletionStatusId = status, PlatformIds = platforms.ToList() };
        }

        private static SteamDeckProtonDbSettings Skip(Guid[] statuses = null, Guid[] platforms = null)
        {
            return new SteamDeckProtonDbSettings { AutoRefreshSkippedStatuses = statuses?.ToList(), AutoRefreshSkippedPlatforms = platforms?.ToList() };
        }

        [Test]
        public void Defaults_SkipNothing()
        {
            var settings = new SteamDeckProtonDbSettings();
            Assert.IsTrue(settings.AutoRefreshNotify);
            Assert.IsTrue(new RefreshFilter(settings).Includes(new Game("Game") { Hidden = true, CompletionStatusId = completed }));
        }

        [Test]
        public void Hidden_IsSkippedOnlyWhenChosen()
        {
            var settings = new SteamDeckProtonDbSettings { AutoRefreshSkipHidden = true };
            Assert.IsFalse(new RefreshFilter(settings).Includes(new Game("Game") { Hidden = true }));
            Assert.IsTrue(new RefreshFilter(settings).Includes(new Game("Game")));
        }

        [Test]
        public void Statuses_AreSkippedIncludingNone()
        {
            Assert.IsFalse(new RefreshFilter(Skip(new[] { completed })).Includes(CreateGame(completed)));
            Assert.IsTrue(new RefreshFilter(Skip(new[] { completed })).Includes(CreateGame()));
            Assert.IsFalse(new RefreshFilter(Skip(new[] { RefreshFilter.None })).Includes(CreateGame()));
        }

        [Test]
        public void Platforms_AreSkippedOnlyIfAllAreSelected()
        {
            var settings = Skip(platforms: new[] { console });
            Assert.IsFalse(new RefreshFilter(settings).Includes(CreateGame(platforms: console)));
            Assert.IsTrue(new RefreshFilter(settings).Includes(CreateGame(default, pc, console)));
            Assert.IsTrue(new RefreshFilter(settings).Includes(CreateGame()));
            Assert.IsTrue(new RefreshFilter(settings).Includes(new Game("No list")));
            Assert.IsFalse(new RefreshFilter(Skip(platforms: new[] { RefreshFilter.None })).Includes(new Game("No list")));
        }

        [TestCase("pc_windows", "Anything", true)]
        [TestCase("macintosh", "Macintosh", true)]
        [TestCase("sony_playstation2", "PC look-alike", false)]
        [TestCase(null, "My PC games", true)]
        [TestCase(null, "Pocket Console", false)]
        [TestCase(null, "Steam Deck", true)]
        [TestCase(null, "SteamOS", true)]
        public void IsPcPlatform_PrefersPlaynitesId(string id, string name, bool expected)
        {
            Assert.AreEqual(expected, RefreshFilter.IsPcPlatform(new Platform(name) { SpecificationId = id }));
        }

        [Test]
        public void SkipLists_AreCopiedAndRestoredOnCancel()
        {
            var settings = Skip(new[] { completed }, new[] { console });
            settings.AutoRefreshSkipHidden = true;
            settings.AutoRefreshNotify = false;
            settings.BeginEdit();
            settings.AutoRefreshSkippedStatuses = new List<Guid>();
            settings.AutoRefreshSkippedPlatforms = null;
            settings.AutoRefreshSkipHidden = false;
            settings.AutoRefreshNotify = true;
            CollectionAssert.AreEqual(new[] { completed }, settings.CopySaved().AutoRefreshSkippedStatuses);
            CollectionAssert.IsEmpty(settings.AutoRefreshSkippedPlatforms);

            settings.CancelEdit();
            CollectionAssert.AreEqual(new[] { completed }, settings.AutoRefreshSkippedStatuses);
            CollectionAssert.AreEqual(new[] { console }, settings.AutoRefreshSkippedPlatforms);
            Assert.IsTrue(settings.AutoRefreshSkipHidden);
            Assert.IsFalse(settings.AutoRefreshNotify);
        }

        [Test]
        public void Estimate_LimitKeepsUp()
        {
            var estimate = new RefreshEstimate(1240, 310, 412, 30, 50);
            Assert.AreEqual("1,240 (310 skipped)", estimate.IncludedText.Replace(System.Globalization.CultureInfo.CurrentCulture.NumberFormat.NumberGroupSeparator, ","));
            Assert.AreEqual(25, estimate.FullPassDays);
            Assert.AreEqual(9, estimate.CatchUpDays);
            Assert.AreEqual(30, estimate.CycleDays);
            Assert.IsTrue(estimate.KeepsUp);
        }

        [Test]
        public void Estimate_SuggestsALimitThatKeepsUp()
        {
            var estimate = new RefreshEstimate(2001, 0, 2001, 30, 50);
            Assert.AreEqual(41, estimate.FullPassDays);
            Assert.AreEqual(41, estimate.CycleDays);
            Assert.IsFalse(estimate.KeepsUp);
            Assert.AreEqual(67, estimate.NeededLimit);
            StringAssert.Contains("Raise it to 67", estimate.Advice);
            Assert.IsTrue(new RefreshEstimate(2001, 0, 2001, 30, estimate.NeededLimit).KeepsUp);
            Assert.IsFalse(new RefreshEstimate(2001, 0, 2001, 30, estimate.NeededLimit - 1).KeepsUp);
        }

        [TestCase(0, "No games to refresh yet")]
        [TestCase(5, "Every game is skipped")]
        public void Estimate_ExplainsAnEmptyList(int skipped, string expected)
        {
            StringAssert.StartsWith(expected, new RefreshEstimate(0, skipped, 0, 30, 50).Advice);
        }

        [TestCase(50, 50, 1)]
        [TestCase(51, 50, 2)]
        [TestCase(50, 0, 2)]
        [TestCase(70, 20, 2)]
        [TestCase(71, 20, 3)]
        public void Estimate_CatchUpUsesWhatIsLeftToday(int due, int remaining, int days)
        {
            Assert.AreEqual(days, new RefreshEstimate(100, 0, due, 30, 50, remaining).CatchUpDays);
        }

        [Test]
        public void Estimate_DoesNotPromiseToCatchUpIfTheLimitIsTooLow()
        {
            StringAssert.DoesNotContain("catch up", new RefreshEstimate(2000, 0, 1000, 30, 50).DueText);
            StringAssert.Contains("catch up", new RefreshEstimate(1000, 0, 1000, 30, 50).DueText);
        }

        [Test]
        public void Estimate_SaysWhenNothingCanBeLookedUp()
        {
            var game = CreateGame();
            var library = new RefreshLibrary { Games = new[] { game }, Rated = new HashSet<Guid> { game.Id } };
            var settings = new SteamDeckProtonDbSettings { EnableSteamDeckSync = false, EnableProtonDbSync = false };
            var estimate = RefreshEstimate.Create(library, new RefreshTracker(null), settings);
            Assert.AreEqual("-", estimate.CycleText);
            StringAssert.StartsWith("Nothing can be refreshed", estimate.Advice);

            // Works before the user turns the refresh on
            StringAssert.Contains("high enough", RefreshEstimate.Create(library, new RefreshTracker(null), new SteamDeckProtonDbSettings()).Advice);
        }

        [Test]
        public void SaveAutoFetchTime_LeavesOutUnsavedEdits()
        {
            var settings = new SteamDeckProtonDbSettings();
            var time = new DateTime(2026, 1, 2);
            settings.BeginEdit();
            settings.AutoRefreshDailyLimit = 7;

            SteamDeckProtonDbSettings saved = null;
            settings.SaveAutoFetchTime(time, s => saved = s);
            Assert.AreEqual(50, saved.AutoRefreshDailyLimit);
            Assert.AreEqual(time, saved.LastAutoLibUpdateTime);
            Assert.AreEqual(7, settings.AutoRefreshDailyLimit);
            Assert.AreEqual(time, settings.LastAutoLibUpdateTime);

            settings.CancelEdit();
            Assert.AreEqual(50, settings.AutoRefreshDailyLimit);
            Assert.AreEqual(time, settings.LastAutoLibUpdateTime);
        }

        [Test]
        public void Estimate_HandlesHugeLimits()
        {
            Assert.AreEqual(1, new RefreshEstimate(5, 0, 5, 30, int.MaxValue).FullPassDays);
        }

        [Test]
        public void Estimate_CountsTheSameGamesAsTheRefresh()
        {
            var tracker = new RefreshTracker(null);
            var skipped = CreateGame(completed);
            var due = CreateGame();
            var fresh = CreateGame();
            var unrated = CreateGame();
            var notSteam = CreateGame();
            notSteam.GameId = "abc";
            tracker.RecordResult(fresh.Id, new FetchResult { Deck = SteamDeckCompatibility.Verified, Proton = new ProtonDbResult { Tier = ProtonDbTier.Gold } });
            var library = new RefreshLibrary
            {
                Games = new[] { skipped, due, fresh, unrated, notSteam },
                Rated = new HashSet<Guid> { skipped.Id, due.Id, notSteam.Id }
            };

            var estimate = RefreshEstimate.Create(library, tracker, Skip(new[] { completed }));
            Assert.AreEqual(2, estimate.Included);
            Assert.AreEqual(1, estimate.Skipped);
            Assert.AreEqual(1, estimate.Due);
        }

        [Test]
        [Apartment(System.Threading.ApartmentState.STA)]
        public void SettingsView_SkipListsEditTheSettings()
        {
            var settings = Skip(new[] { completed });
            var view = new SteamDeckProtonDbSettingsView(new SteamDeckProtonDb(null, settings));
            view.FillSkipLists(
                new[] { new CompletionStatus("Completed") { Id = completed } },
                new[]
                {
                    new Platform("PC (Windows)") { Id = pc, SpecificationId = "pc_windows" },
                    new Platform("Nintendo Switch") { Id = console, SpecificationId = "nintendo_switch" }
                });

            var status = view.FindControl<WrapPanel>("SkippedStatusesPanel").Children.OfType<CheckBox>().First();
            Assert.IsTrue(status.IsChecked);
            status.IsChecked = false;
            CollectionAssert.IsEmpty(settings.AutoRefreshSkippedStatuses);

            view.FindControl<Button>("SkipNonPcButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            CollectionAssert.AreEqual(new[] { console }, settings.AutoRefreshSkippedPlatforms);
        }

        [Test]
        [Apartment(System.Threading.ApartmentState.STA)]
        public void SettingsView_ShowsTheEstimate()
        {
            var view = new SteamDeckProtonDbSettingsView();
            view.ShowEstimate(new RefreshEstimate(100, 0, 0, 30, 50));
            Assert.AreEqual("About 2 days", view.FindControl<TextBlock>("CalculatorFullPass").Text);
            Assert.AreEqual("About every 30 days", view.FindControl<TextBlock>("CalculatorCycle").Text);
            view.ShowEstimate(null);
            StringAssert.StartsWith("Enter", view.FindControl<TextBlock>("CalculatorAdvice").Text);
        }
    }
}
