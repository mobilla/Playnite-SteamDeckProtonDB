using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Linq;

namespace SteamDeckProtonDb.Tests
{
    [TestFixture]
    public class SettingsValidationTests
    {
        [Test]
        public void VerifySettings_DefaultSettings_IsValid()
        {
            var settings = new SteamDeckProtonDbSettings();

            var result = settings.VerifySettings(out var errors);

            Assert.IsTrue(result);
            Assert.IsEmpty(errors);
        }

        [TestCase("https://www.protondb.com/api/v1/reports/summaries/{0}.json")]
        [TestCase("https://example.com/api/games/{0}")]
        [TestCase("https://localhost:8443/protondb/{0}.json")]
        [TestCase("http://localhost:8080/protondb/{0}.json")]
        [TestCase("http://127.0.0.1:8080/{0}.json")]
        [TestCase("http://[::1]:8080/{0}.json")]
        public void VerifySettings_ValidCustomUrl_IsValid(string url)
        {
            var settings = new SteamDeckProtonDbSettings
            {
                ProtonDbApiUrl = url
            };

            var result = settings.VerifySettings(out var errors);

            Assert.IsTrue(result);
            Assert.IsEmpty(errors);
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("   ")]
        public void VerifySettings_NullOrEmptyApiUrl_ReturnsError(string url)
        {
            var settings = new SteamDeckProtonDbSettings
            {
                ProtonDbApiUrl = url
            };

            var result = settings.VerifySettings(out var errors);

            Assert.IsFalse(result);
            Assert.IsTrue(errors.Any(e => e.IndexOf("ProtonDB API URL", StringComparison.OrdinalIgnoreCase) >= 0));
        }

        [Test]
        public void VerifySettings_ApiUrlMissingPlaceholder_ReturnsError()
        {
            var settings = new SteamDeckProtonDbSettings
            {
                ProtonDbApiUrl = "https://www.protondb.com/api/v1/reports/summaries/123.json"
            };

            var result = settings.VerifySettings(out var errors);

            Assert.IsFalse(result);
            Assert.IsTrue(errors.Any(e => e.IndexOf("{0}", StringComparison.OrdinalIgnoreCase) >= 0));
        }

        [TestCase("http://example.com/api/{0}.json")]
        [TestCase("http://localhost.example.com/{0}.json")]
        [TestCase("http://localhost@example.com/{0}.json")]
        [TestCase("http://192.168.1.5/{0}.json")]
        [TestCase("ftp://example.com/api/{0}.json")]
        [TestCase("file:///C:/temp/{0}.json")]
        [TestCase("javascript://example.com/{0}")]
        [TestCase("relative/path/{0}.json")]
        public void VerifySettings_NonHttpsOrRelativeApiUrl_ReturnsError(string url)
        {
            var settings = new SteamDeckProtonDbSettings
            {
                ProtonDbApiUrl = url
            };

            var result = settings.VerifySettings(out var errors);

            Assert.IsFalse(result);
            Assert.IsTrue(errors.Any(e => e.IndexOf("ProtonDB API URL", StringComparison.OrdinalIgnoreCase) >= 0));
        }

        [Test]
        public void VerifySettings_InvalidApiUrlWhileProtonDbIsOff_DoesNotBlockSaving()
        {
            var settings = new SteamDeckProtonDbSettings
            {
                EnableProtonDbSync = false,
                ProtonDbApiUrl = "http://example.com/{0}.json"
            };

            Assert.IsTrue(settings.VerifySettings(out var errors));
            Assert.IsEmpty(errors);

            settings.EnableProtonDbSync = true;
            Assert.IsFalse(settings.VerifySettings(out _));
        }

        [TestCase("https://example.com/{0}/{1}")]
        [TestCase("https://example.com/{0}/{")]
        public void VerifySettings_InvalidFormatStringApiUrl_ReturnsError(string url)
        {
            var settings = new SteamDeckProtonDbSettings
            {
                ProtonDbApiUrl = url
            };

            var result = settings.VerifySettings(out var errors);

            Assert.IsFalse(result);
            Assert.IsTrue(errors.Any(e => e.IndexOf("ProtonDB API URL", StringComparison.OrdinalIgnoreCase) >= 0));
        }

        [Test]
        public void VerifySettings_InvalidRateLimitsAndNegativeValues_ReturnsAllErrors()
        {
            var settings = new SteamDeckProtonDbSettings
            {
                CacheTtlMinutes = -1,
                ProtonDbRateLimitMs = 99,
                SteamStoreRateLimitMs = 50,
                DebugProgressDelayMs = -5
            };

            var result = settings.VerifySettings(out var errors);

            Assert.IsFalse(result);
            Assert.AreEqual(4, errors.Count);
            Assert.IsTrue(errors.Any(e => e.IndexOf("Cache TTL", StringComparison.OrdinalIgnoreCase) >= 0));
            Assert.IsTrue(errors.Any(e => e.IndexOf("ProtonDB rate limit", StringComparison.OrdinalIgnoreCase) >= 0));
            Assert.IsTrue(errors.Any(e => e.IndexOf("Steam Store rate limit", StringComparison.OrdinalIgnoreCase) >= 0));
            Assert.IsTrue(errors.Any(e => e.IndexOf("Debug progress delay", StringComparison.OrdinalIgnoreCase) >= 0));
        }

        [Test]
        public void AutoFetchOnLibraryUpdate_SetTrueWhenTimestampAlreadySet_DoesNotOverwriteTimestamp()
        {
            var persistedTime = new DateTime(2024, 6, 15, 10, 30, 0, DateTimeKind.Utc);
            var settings = new SteamDeckProtonDbSettings();

            // Simulate JSON deserialization setting LastAutoLibUpdateTime before AutoFetchOnLibraryUpdate
            settings.LastAutoLibUpdateTime = persistedTime;
            settings.AutoFetchOnLibraryUpdate = true;

            Assert.IsTrue(settings.AutoFetchOnLibraryUpdate);
            Assert.AreEqual(persistedTime, settings.LastAutoLibUpdateTime);
        }

        [Test]
        public void AutoFetchOnLibraryUpdate_TransitionFalseToTrueWithNullTimestamp_InitializesTimestamp()
        {
            var settings = new SteamDeckProtonDbSettings();
            Assert.IsFalse(settings.AutoFetchOnLibraryUpdate);
            Assert.IsNull(settings.LastAutoLibUpdateTime);

            var before = DateTime.Now;
            settings.AutoFetchOnLibraryUpdate = true;
            var after = DateTime.Now;

            Assert.IsTrue(settings.AutoFetchOnLibraryUpdate);
            Assert.IsNotNull(settings.LastAutoLibUpdateTime);
            Assert.GreaterOrEqual(settings.LastAutoLibUpdateTime.Value, before);
            Assert.LessOrEqual(settings.LastAutoLibUpdateTime.Value, after);
        }

        [Test]
        public void CancelEdit_WhenLastAutoLibUpdateTimeWasNull_PreservesNull()
        {
            var settings = new SteamDeckProtonDbSettings();
            Assert.IsFalse(settings.AutoFetchOnLibraryUpdate);
            Assert.IsNull(settings.LastAutoLibUpdateTime);

            settings.BeginEdit();
            settings.AutoFetchOnLibraryUpdate = true;
            Assert.IsNotNull(settings.LastAutoLibUpdateTime);

            settings.CancelEdit();

            Assert.IsFalse(settings.AutoFetchOnLibraryUpdate);
            Assert.IsNull(settings.LastAutoLibUpdateTime);
        }

        [Test]
        public void CancelEdit_WhenLastAutoLibUpdateTimeWasPastTimestamp_PreservesPastTimestamp()
        {
            var pastTime = new DateTime(2023, 3, 10, 8, 15, 0);
            var settings = new SteamDeckProtonDbSettings
            {
                LastAutoLibUpdateTime = pastTime,
                AutoFetchOnLibraryUpdate = true
            };

            settings.BeginEdit();
            settings.AutoFetchOnLibraryUpdate = false;
            settings.LastAutoLibUpdateTime = new DateTime(2025, 1, 1, 0, 0, 0);

            settings.CancelEdit();

            Assert.IsTrue(settings.AutoFetchOnLibraryUpdate);
            Assert.AreEqual(pastTime, settings.LastAutoLibUpdateTime);
        }

        [Test]
        public void ProtonDbNativeRating_DefaultsToNative_UpdatesAndRestoresOnCancelEdit()
        {
            var settings = new SteamDeckProtonDbSettings();
            Assert.AreEqual("Native", settings.ProtonDbNativeRating);

            settings.BeginEdit();
            settings.ProtonDbNativeRating = "Linux Native";
            Assert.AreEqual("Linux Native", settings.ProtonDbNativeRating);

            settings.CancelEdit();
            Assert.AreEqual("Native", settings.ProtonDbNativeRating);
        }

        [Test]
        public void EndEdit_InvokesSettingsSavedEvent()
        {
            var settings = new SteamDeckProtonDbSettings();
            var invokeCount = 0;
            settings.SettingsSaved += () => invokeCount++;

            settings.EndEdit();

            Assert.AreEqual(1, invokeCount);
        }
    }
}
