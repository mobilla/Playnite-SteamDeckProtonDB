using Playnite.SDK.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace SteamDeckProtonDb
{
    /// <summary>Which games the automatic refresh may look up, based on what the user chose to skip.</summary>
    internal class RefreshFilter
    {
        /// <summary>Stands for games without a completion status or platform in the skip lists.</summary>
        internal static readonly Guid None = Guid.Empty;

        // IDs from Playnite's own platform list
        private static readonly HashSet<string> pcPlatforms = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "pc_windows", "pc_linux", "pc_dos", "macintosh"
        };

        private readonly bool skipHidden;
        private readonly HashSet<Guid> skippedStatuses;
        private readonly HashSet<Guid> skippedPlatforms;

        public RefreshFilter(SteamDeckProtonDbSettings settings)
        {
            skipHidden = settings.AutoRefreshSkipHidden;
            skippedStatuses = new HashSet<Guid>(settings.AutoRefreshSkippedStatuses);
            skippedPlatforms = new HashSet<Guid>(settings.AutoRefreshSkippedPlatforms);
        }

        public bool Includes(Game game)
        {
            if (skipHidden && game.Hidden)
            {
                return false;
            }

            if (skippedStatuses.Contains(game.CompletionStatusId))
            {
                return false;
            }

            // A game for both PC and a console is only skipped if the user skips both
            var platforms = game.PlatformIds;
            return platforms == null || platforms.Count == 0
                ? !skippedPlatforms.Contains(None)
                : !platforms.All(skippedPlatforms.Contains);
        }

        public static bool IsPcPlatform(Platform platform)
        {
            // Platforms the user added have no ID, so their name has to do
            return string.IsNullOrEmpty(platform.SpecificationId)
                ? Regex.IsMatch(platform.Name ?? string.Empty, @"\b(PC|Windows|Linux|macOS|Mac|Macintosh|DOS|SteamOS|Steam ?Deck)\b", RegexOptions.IgnoreCase)
                : pcPlatforms.Contains(platform.SpecificationId);
        }
    }

    /// <summary>The games in the library, read once so the calculator can react to every change in settings.</summary>
    internal class RefreshLibrary
    {
        public IList<Game> Games { get; set; }
        public ISet<Guid> Rated { get; set; }
    }

    /// <summary>How long the automatic refresh takes to get through the library. Assumes Playnite runs every day.</summary>
    internal class RefreshEstimate
    {
        /// <summary>Games that take part.</summary>
        public int Included { get; }

        /// <summary>Games left out by the user's filters.</summary>
        public int Skipped { get; }

        /// <summary>Included games that are ready to refresh now.</summary>
        public int Due { get; }

        private readonly int intervalDays;
        private readonly int dailyLimit;
        private readonly int remainingToday;
        private readonly bool canLookUp;

        /// <param name="remainingToday">How much of the daily limit is left today. Null for all of it.</param>
        /// <param name="canLookUp">False if Steam Deck and ProtonDB are off or not usable.</param>
        public RefreshEstimate(int included, int skipped, int due, int intervalDays, int dailyLimit, int? remainingToday = null, bool canLookUp = true)
        {
            Included = included;
            Skipped = skipped;
            Due = due;
            this.intervalDays = Math.Max(1, intervalDays);
            this.dailyLimit = Math.Max(1, dailyLimit);
            this.remainingToday = remainingToday ?? this.dailyLimit;
            this.canLookUp = canLookUp;
        }

        public static RefreshEstimate Create(RefreshLibrary library, RefreshTracker tracker, SteamDeckProtonDbSettings settings)
        {
            // Retries a history file that was in use earlier
            tracker.EnsureLoaded();
            var filter = new RefreshFilter(settings);
            var candidates = RatingRefresher.GetCandidates(library.Games, library.Rated, tracker, settings).ToList();
            var included = candidates.Where(filter.Includes).Select(g => g.Id).ToList();
            return new RefreshEstimate(
                included.Count,
                candidates.Count - included.Count,
                tracker.CountDueGames(included, settings),
                settings.AutoRefreshIntervalDays,
                settings.AutoRefreshDailyLimit,
                tracker.GetRemainingToday(settings.AutoRefreshDailyLimit),
                RatingRefresher.HasUsableSource(settings));
        }

        /// <summary>Days to check every included game once, if all of them were due.</summary>
        public int FullPassDays => DivideUp(Included, dailyLimit);

        /// <summary>Days until the games that are due now are done, counting today.</summary>
        public int CatchUpDays => Due <= remainingToday ? 1 : 1 + DivideUp(Due - remainingToday, dailyLimit);

        /// <summary>Days between two checks of the same game.</summary>
        public int CycleDays => Math.Max(intervalDays, FullPassDays);

        public bool KeepsUp => FullPassDays <= intervalDays;

        /// <summary>The lowest daily limit that checks every game within the refresh interval.</summary>
        public int NeededLimit => DivideUp(Included, intervalDays);

        public string IncludedText => Skipped == 0 ? $"{Included:N0}" : $"{Included:N0} ({Skipped:N0} skipped)";
        public string DueText => !canLookUp ? "-" : Due == 0 || !KeepsUp ? $"{Due:N0}" : $"{Due:N0} (about {Days(CatchUpDays)} to catch up)";
        public string FullPassText => Included == 0 || !canLookUp ? "-" : $"About {Days(FullPassDays)}";
        public string CycleText => Included == 0 || !canLookUp ? "-" : $"About every {Days(CycleDays)}";

        public string Advice
        {
            get
            {
                if (!canLookUp)
                {
                    return "Nothing can be refreshed. Turn on Steam Deck or ProtonDB on the Metadata tab. If ProtonDB is on, its API URL on the Advanced tab must be valid.";
                }

                if (Included == 0)
                {
                    return Skipped > 0
                        ? "Every game is skipped. Clear some of the boxes above to refresh ratings."
                        : "No games to refresh yet. Add ratings from the plugin's menu first.";
                }

                return KeepsUp
                    ? $"Your daily limit is high enough to check every game within {Days(intervalDays)}."
                    : $"Your daily limit is too low to check every game within {Days(intervalDays)}. Raise it to {NeededLimit:N0}, or skip more games.";
            }
        }

        private static int DivideUp(int value, int by) => (int)(((long)value + by - 1) / by);

        private static string Days(int days) => days == 1 ? "1 day" : $"{days:N0} days";
    }
}
