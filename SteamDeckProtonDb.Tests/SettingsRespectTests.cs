using NUnit.Framework;
using Playnite.SDK.Models;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace SteamDeckProtonDb.Tests
{
    internal class InMemoryMetadataDatabaseAdapter : IMetadataDatabaseAdapter
    {
        public List<Tag> Tags { get; } = new List<Tag>();
        public List<GameFeature> Features { get; } = new List<GameFeature>();

        public IEnumerable<Tag> GetTags() => Tags;

        public void AddTag(Tag tag)
        {
            if (tag == null)
            {
                return;
            }

            if (tag.Id == Guid.Empty)
            {
                tag.Id = Guid.NewGuid();
            }

            Tags.Add(tag);
        }

        public IEnumerable<GameFeature> GetFeatures() => Features;

        public void AddFeature(GameFeature feature)
        {
            if (feature == null)
            {
                return;
            }

            if (feature.Id == Guid.Empty)
            {
                feature.Id = Guid.NewGuid();
            }

            Features.Add(feature);
        }

        public List<string> GetTagNames(Game game)
        {
            if (game?.TagIds == null)
            {
                return new List<string>();
            }

            var lookup = Tags.ToDictionary(t => t.Id, t => t.Name);
            return game.TagIds.Where(id => lookup.ContainsKey(id)).Select(id => lookup[id]).ToList();
        }

        public List<string> GetFeatureNames(Game game)
        {
            if (game?.FeatureIds == null)
            {
                return new List<string>();
            }

            var lookup = Features.ToDictionary(f => f.Id, f => f.Name);
            return game.FeatureIds.Where(id => lookup.ContainsKey(id)).Select(id => lookup[id]).ToList();
        }
    }

    [TestFixture]
    public class SettingsRespectTests
    {
        private static MappingResult CreateSampleMapping()
        {
            return new MappingResult
            {
                Tags = new List<string> { "steamdeck:verified", "protondb:gold" },
                Features = new List<string> { "Steamdeck Verified", "Protondb Gold" },
                ProtonDbUrl = "https://protondb.com/app/220"
            };
        }

        [Test]
        public void MetadataProcessor_CreatesExpectedMapping()
        {
            var processor = new MetadataProcessor();
            var result = processor.Map(220, SteamDeckCompatibility.Verified,
                new ProtonDbResult { Tier = ProtonDbTier.Gold, Url = "https://protondb.com/app/220" });

            Assert.IsNotNull(result);
            Assert.IsTrue(result.Tags.Contains("steamdeck:verified"));
            Assert.IsTrue(result.Tags.Contains("protondb:gold"));
            Assert.IsTrue(result.Features.Contains("Steamdeck Verified"));
            Assert.IsTrue(result.Features.Contains("Protondb Gold"));
            Assert.AreEqual("https://protondb.com/app/220", result.ProtonDbUrl);
        }

        [Test]
        public void MetadataUpdater_DoesNotApplyTags_WhenEnableTagsIsFalse()
        {
            var db = new InMemoryMetadataDatabaseAdapter();
            var settings = new SteamDeckProtonDbSettings
            {
                EnableTags = false,
                EnableFeatures = true,
                EnableProtonDbLink = true
            };
            var updater = new MetadataUpdater(db, settings);
            var game = new Game("Test") { GameId = "220" };

            var changed = updater.Apply(game, CreateSampleMapping());

            Assert.IsTrue(changed);
            Assert.AreEqual(0, db.Tags.Count, "No tags should be added to DB when EnableTags is false");
            Assert.AreEqual(0, db.GetTagNames(game).Count, "No tags should be applied when EnableTags is false");
            CollectionAssert.AreEquivalent(new[] { "Steamdeck Verified", "Protondb Gold" }, db.GetFeatureNames(game));
            Assert.IsNotNull(game.Links);
            Assert.AreEqual(1, game.Links.Count, "Link should be applied when EnableProtonDbLink is true");
            Assert.AreEqual("https://protondb.com/app/220", game.Links[0].Url);
        }

        [Test]
        public void MetadataUpdater_DoesNotApplyFeatures_WhenEnableFeaturesIsFalse()
        {
            var db = new InMemoryMetadataDatabaseAdapter();
            var settings = new SteamDeckProtonDbSettings
            {
                EnableTags = true,
                EnableFeatures = false,
                EnableProtonDbLink = true
            };
            var updater = new MetadataUpdater(db, settings);
            var game = new Game("Test") { GameId = "220" };

            var changed = updater.Apply(game, CreateSampleMapping());

            Assert.IsTrue(changed);
            CollectionAssert.AreEquivalent(new[] { "steamdeck:verified", "protondb:gold" }, db.GetTagNames(game));
            Assert.AreEqual(0, db.Features.Count, "No features should be added to DB when EnableFeatures is false");
            Assert.AreEqual(0, db.GetFeatureNames(game).Count, "No features should be applied when EnableFeatures is false");
            Assert.IsNotNull(game.Links);
            Assert.AreEqual(1, game.Links.Count);
        }

        [Test]
        public void MetadataUpdater_DoesNotApplyProtonDbLink_WhenEnableProtonDbLinkIsFalse()
        {
            var db = new InMemoryMetadataDatabaseAdapter();
            var settings = new SteamDeckProtonDbSettings
            {
                EnableTags = true,
                EnableFeatures = true,
                EnableProtonDbLink = false
            };
            var updater = new MetadataUpdater(db, settings);
            var game = new Game("Test") { GameId = "220" };

            var changed = updater.Apply(game, CreateSampleMapping());

            Assert.IsTrue(changed);
            Assert.IsTrue(game.Links == null || game.Links.Count == 0, "No ProtonDB link should be applied when EnableProtonDbLink is false");
            CollectionAssert.AreEquivalent(new[] { "steamdeck:verified", "protondb:gold" }, db.GetTagNames(game));
            CollectionAssert.AreEquivalent(new[] { "Steamdeck Verified", "Protondb Gold" }, db.GetFeatureNames(game));
        }

        [Test]
        public void MetadataUpdater_AppliesOnlyTags_WhenOnlyEnableTagsIsTrue()
        {
            var db = new InMemoryMetadataDatabaseAdapter();
            var settings = new SteamDeckProtonDbSettings
            {
                EnableTags = true,
                EnableFeatures = false,
                EnableProtonDbLink = false
            };
            var updater = new MetadataUpdater(db, settings);
            var game = new Game("Test") { GameId = "220" };

            var changed = updater.Apply(game, CreateSampleMapping());

            Assert.IsTrue(changed);
            CollectionAssert.AreEquivalent(new[] { "steamdeck:verified", "protondb:gold" }, db.GetTagNames(game));
            Assert.AreEqual(0, db.Features.Count);
            Assert.IsTrue(game.FeatureIds == null || game.FeatureIds.Count == 0);
            Assert.IsTrue(game.Links == null || game.Links.Count == 0);
        }

        [Test]
        public void MetadataUpdater_AppliesOnlyFeatures_WhenOnlyEnableFeaturesIsTrue()
        {
            var db = new InMemoryMetadataDatabaseAdapter();
            var settings = new SteamDeckProtonDbSettings
            {
                EnableTags = false,
                EnableFeatures = true,
                EnableProtonDbLink = false
            };
            var updater = new MetadataUpdater(db, settings);
            var game = new Game("Test") { GameId = "220" };

            var changed = updater.Apply(game, CreateSampleMapping());

            Assert.IsTrue(changed);
            Assert.AreEqual(0, db.Tags.Count);
            Assert.IsTrue(game.TagIds == null || game.TagIds.Count == 0);
            CollectionAssert.AreEquivalent(new[] { "Steamdeck Verified", "Protondb Gold" }, db.GetFeatureNames(game));
            Assert.IsTrue(game.Links == null || game.Links.Count == 0);
        }

        [Test]
        public void MetadataUpdater_AppliesOnlyProtonDbLink_WhenOnlyEnableProtonDbLinkIsTrue()
        {
            var db = new InMemoryMetadataDatabaseAdapter();
            var settings = new SteamDeckProtonDbSettings
            {
                EnableTags = false,
                EnableFeatures = false,
                EnableProtonDbLink = true
            };
            var updater = new MetadataUpdater(db, settings);
            var game = new Game("Test") { GameId = "220" };

            var changed = updater.Apply(game, CreateSampleMapping());

            Assert.IsTrue(changed);
            Assert.AreEqual(0, db.Tags.Count);
            Assert.AreEqual(0, db.Features.Count);
            Assert.IsTrue(game.TagIds == null || game.TagIds.Count == 0);
            Assert.IsTrue(game.FeatureIds == null || game.FeatureIds.Count == 0);
            Assert.IsNotNull(game.Links);
            Assert.AreEqual(1, game.Links.Count);
            Assert.AreEqual("ProtonDB", game.Links[0].Name);
            Assert.AreEqual("https://protondb.com/app/220", game.Links[0].Url);
        }

        [Test]
        public void MetadataUpdater_RespectsAllSettings_WhenAllDisabled()
        {
            var db = new InMemoryMetadataDatabaseAdapter();
            var settings = new SteamDeckProtonDbSettings
            {
                EnableTags = false,
                EnableFeatures = false,
                EnableProtonDbLink = false
            };
            var updater = new MetadataUpdater(db, settings);
            var game = new Game("Test") { GameId = "220" };

            var changed = updater.Apply(game, CreateSampleMapping());

            Assert.IsFalse(changed, "Apply should report no changes when all metadata settings are disabled");
            Assert.AreEqual(0, db.Tags.Count, "No tags should be created");
            Assert.AreEqual(0, db.Features.Count, "No features should be created");
            Assert.IsTrue(game.TagIds == null || game.TagIds.Count == 0, "No tags should be applied");
            Assert.IsTrue(game.FeatureIds == null || game.FeatureIds.Count == 0, "No features should be applied");
            Assert.IsTrue(game.Links == null || game.Links.Count == 0, "No links should be applied");
        }

        [Test]
        public void MetadataUpdater_AppliesAllMetadata_WhenAllEnabled()
        {
            var db = new InMemoryMetadataDatabaseAdapter();
            var settings = new SteamDeckProtonDbSettings
            {
                EnableTags = true,
                EnableFeatures = true,
                EnableProtonDbLink = true
            };
            var updater = new MetadataUpdater(db, settings);
            var game = new Game("Test") { GameId = "220" };

            var changed = updater.Apply(game, CreateSampleMapping());

            Assert.IsTrue(changed, "Apply should return true when metadata is added");
            CollectionAssert.AreEquivalent(new[] { "steamdeck:verified", "protondb:gold" }, db.GetTagNames(game));
            CollectionAssert.AreEquivalent(new[] { "Steamdeck Verified", "Protondb Gold" }, db.GetFeatureNames(game));
            Assert.IsNotNull(game.Links);
            Assert.AreEqual(1, game.Links.Count, "Link should be applied");
            Assert.AreEqual("https://protondb.com/app/220", game.Links[0].Url);
        }

        [Test]
        public void MetadataUpdater_Apply_ReturnsTrueOnFirstApplyAndFalseOnIdenticalSecondApply()
        {
            var db = new InMemoryMetadataDatabaseAdapter();
            var settings = new SteamDeckProtonDbSettings
            {
                EnableTags = true,
                EnableFeatures = true,
                EnableProtonDbLink = true
            };
            var updater = new MetadataUpdater(db, settings);
            var game = new Game("Half-Life 2") { GameId = "220" };
            var mapping = CreateSampleMapping();

            var firstChanged = updater.Apply(game, mapping);
            var secondChanged = updater.Apply(game, mapping);

            Assert.IsTrue(firstChanged, "First Apply should report changes");
            Assert.IsFalse(secondChanged, "Second identical Apply should report no changes");
            Assert.AreEqual(2, db.Tags.Count);
            Assert.AreEqual(2, db.Features.Count);
            Assert.AreEqual(2, game.TagIds.Count);
            Assert.AreEqual(2, game.FeatureIds.Count);
            Assert.AreEqual(1, game.Links.Count);
        }

        [Test]
        public void MetadataUpdater_Apply_ReusesExistingTagsAndFeaturesCaseInsensitively()
        {
            var existingTag = new Tag { Id = Guid.NewGuid(), Name = "SteamDeck:Verified" };
            var existingFeature = new GameFeature { Id = Guid.NewGuid(), Name = "steamdeck verified" };
            var db = new InMemoryMetadataDatabaseAdapter();
            db.Tags.Add(existingTag);
            db.Features.Add(existingFeature);

            var settings = new SteamDeckProtonDbSettings
            {
                EnableTags = true,
                EnableFeatures = true,
                EnableProtonDbLink = false
            };
            var updater = new MetadataUpdater(db, settings);
            var game = new Game("Portal") { GameId = "400" };
            var mapping = new MappingResult
            {
                Tags = new List<string> { "steamdeck:verified" },
                Features = new List<string> { "Steamdeck Verified" }
            };

            var changed = updater.Apply(game, mapping);

            Assert.IsTrue(changed);
            Assert.AreEqual(1, db.Tags.Count, "Should reuse existing tag instead of adding duplicate");
            Assert.AreEqual(1, db.Features.Count, "Should reuse existing feature instead of adding duplicate");
            CollectionAssert.AreEquivalent(new[] { existingTag.Id }, game.TagIds);
            CollectionAssert.AreEquivalent(new[] { existingFeature.Id }, game.FeatureIds);
        }

        [Test]
        public void MetadataUpdater_Apply_RemovesStalePluginMetadataWhileKeepingUserMetadata()
        {
            var userTag = new Tag { Id = Guid.NewGuid(), Name = "Favorite" };
            var staleDeckTag = new Tag { Id = Guid.NewGuid(), Name = "steamdeck:playable" };
            var staleProtonTag = new Tag { Id = Guid.NewGuid(), Name = "protondb:bronze" };
            var userFeature = new GameFeature { Id = Guid.NewGuid(), Name = "Co-op" };
            var staleDeckFeature = new GameFeature { Id = Guid.NewGuid(), Name = "Steamdeck Playable" };
            var staleProtonFeature = new GameFeature { Id = Guid.NewGuid(), Name = "Protondb Bronze" };

            var db = new InMemoryMetadataDatabaseAdapter();
            db.Tags.AddRange(new[] { userTag, staleDeckTag, staleProtonTag });
            db.Features.AddRange(new[] { userFeature, staleDeckFeature, staleProtonFeature });

            var game = new Game("Test Game")
            {
                GameId = "220",
                TagIds = new List<Guid> { userTag.Id, staleDeckTag.Id, staleProtonTag.Id },
                FeatureIds = new List<Guid> { userFeature.Id, staleDeckFeature.Id, staleProtonFeature.Id }
            };

            var settings = new SteamDeckProtonDbSettings
            {
                EnableTags = true,
                EnableFeatures = true,
                EnableProtonDbLink = false
            };
            var updater = new MetadataUpdater(db, settings);
            var mapping = new MappingResult
            {
                Tags = new List<string> { "steamdeck:verified", "protondb:gold" },
                Features = new List<string> { "Steamdeck Verified", "Protondb Gold" }
            };

            var changed = updater.Apply(game, mapping);

            Assert.IsTrue(changed);
            CollectionAssert.AreEquivalent(
                new[] { "Favorite", "steamdeck:verified", "protondb:gold" },
                db.GetTagNames(game));
            CollectionAssert.AreEquivalent(
                new[] { "Co-op", "Steamdeck Verified", "Protondb Gold" },
                db.GetFeatureNames(game));
        }

        [Test]
        public void MetadataUpdater_Apply_AvoidsDuplicateProtonDbLinksCaseInsensitively()
        {
            var db = new InMemoryMetadataDatabaseAdapter();
            var settings = new SteamDeckProtonDbSettings
            {
                EnableTags = false,
                EnableFeatures = false,
                EnableProtonDbLink = true
            };
            var updater = new MetadataUpdater(db, settings);
            var game = new Game("Half-Life 2")
            {
                GameId = "220",
                Links = new ObservableCollection<Link>
                {
                    new Link("ProtonDB", "HTTPS://PROTONDB.COM/APP/220")
                }
            };
            var mapping = new MappingResult
            {
                ProtonDbUrl = "https://protondb.com/app/220"
            };

            var changed = updater.Apply(game, mapping);

            Assert.IsFalse(changed, "Apply should return false when equivalent ProtonDB link already exists");
            Assert.AreEqual(1, game.Links.Count, "Duplicate ProtonDB link should not be added");
        }

        [Test]
        public void MetadataUpdater_Apply_DryRunReturnsFalseWithoutMutatingGameOrDatabase()
        {
            var db = new InMemoryMetadataDatabaseAdapter();
            var settings = new SteamDeckProtonDbSettings
            {
                EnableTags = true,
                EnableFeatures = true,
                EnableProtonDbLink = true
            };
            var updater = new MetadataUpdater(db, settings);
            var game = new Game("Half-Life 2") { GameId = "220" };

            var changed = updater.Apply(game, CreateSampleMapping(), dryRun: true);

            Assert.IsFalse(changed, "Dry run should return false");
            Assert.AreEqual(0, db.Tags.Count, "Dry run should not add tags to database");
            Assert.AreEqual(0, db.Features.Count, "Dry run should not add features to database");
            Assert.IsTrue(game.TagIds == null || game.TagIds.Count == 0, "Dry run should not mutate game tags");
            Assert.IsTrue(game.FeatureIds == null || game.FeatureIds.Count == 0, "Dry run should not mutate game features");
            Assert.IsTrue(game.Links == null || game.Links.Count == 0, "Dry run should not mutate game links");
        }
    }
}
