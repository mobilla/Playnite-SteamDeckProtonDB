using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using System.Windows.Threading;
using System.Windows.Shapes;
using System.Reflection;
using System.IO;
using System.Xml;
using System.Windows.Markup;
using System.Text.RegularExpressions;
using System.Diagnostics;
using Playnite.SDK;

namespace SteamDeckProtonDb
{
    public partial class SteamDeckProtonDbSettingsView : UserControl
    {
        private readonly SteamDeckProtonDb plugin;
        private readonly DispatcherTimer calculatorTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        private RefreshLibrary refreshLibrary;
        private int calculatorRun;

        internal Button OpenCacheDirectoryButtonControl { get; private set; }
        internal Button ClearCacheButtonControl { get; private set; }
        internal bool AreCacheButtonsWired => OpenCacheDirectoryButtonControl != null && ClearCacheButtonControl != null;

        public SteamDeckProtonDbSettingsView(SteamDeckProtonDb plugin = null)
        {
            this.plugin = plugin;
            calculatorTimer.Tick += (s, e) => RunCalculator();
            // Try to load via pack URI (compiled resource)
            try
            {
                var uri = new Uri("/SteamDeckProtonDb;component/SteamDeckProtonDbSettingsView.xaml", UriKind.Relative);
                Application.LoadComponent(this, uri);
                WireUpEventHandlers(this);
                return;
            }
            catch
            {
                // Fallback: load raw XAML from output directory (works with dotnet build)
                try
                {
                    var asmLocation = typeof(SteamDeckProtonDbSettingsView).GetTypeInfo().Assembly.Location;
                    var asmDir = System.IO.Path.GetDirectoryName(asmLocation);
                    var xamlPath = System.IO.Path.Combine(asmDir ?? string.Empty, "SteamDeckProtonDbSettingsView.xaml");
                    if (File.Exists(xamlPath))
                    {
                        var xamlText = File.ReadAllText(xamlPath);
                        // Remove x:Class to prevent recursion and type binding issues when loading at runtime
                        try { xamlText = Regex.Replace(xamlText, "\\s+x:Class=\\\"[^\\\"]*\\\"", string.Empty); } catch { }

                        using (var sr = new StringReader(xamlText))
                        using (var xr = XmlReader.Create(sr))
                        {
                            var loaded = XamlReader.Load(xr);
                            if (loaded is UserControl uc && uc.Content is UIElement ui)
                            {
                                uc.Content = null;
                                Content = ui;
                                WireUpEventHandlers(this);
                                return;
                            }
                            else if (loaded is UIElement el)
                            {
                                Content = el;
                                WireUpEventHandlers(this);
                                return;
                            }
                        }
                    }
                }
                catch
                {
                }

                // As a last resort, create minimal placeholder to avoid crashing settings
                var fallbackButton = new Button
                {
                    Content = "Open Cache Directory",
                    Margin = new Thickness(0, 8, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Padding = new Thickness(10, 5, 10, 5)
                };
                fallbackButton.Click += OpenCacheDirectory_Click;

                Content = new StackPanel
                {
                    Margin = new Thickness(12),
                    Children =
                    {
                        new TextBlock { Text = "Failed to load settings view.", FontWeight = FontWeights.Bold, Margin = new Thickness(0,0,0,8) },
                        new TextBlock { Text = "Please rebuild or ensure XAML file is present in output folder.", FontSize = 11, Foreground = System.Windows.Media.Brushes.Gray, Margin = new Thickness(0,0,0,12) },
                        new TextBlock { Text = "Cache Directory", FontWeight = FontWeights.Bold, FontSize = 14, Margin = new Thickness(0,8,0,8) },
                        fallbackButton
                    }
                };
            }
        }

        internal T FindControl<T>(string name) where T : FrameworkElement
        {
            return FindControl<T>(this, name);
        }

        private static T FindControl<T>(DependencyObject root, string name) where T : FrameworkElement
        {
            if (root == null || string.IsNullOrEmpty(name))
            {
                return null;
            }

            if (root is FrameworkElement fe && fe.FindName(name) is T named)
            {
                return named;
            }

            return FindLogicalChild<T>(root, element => string.Equals(element.Name, name, StringComparison.Ordinal));
        }

        private void WireUpEventHandlers(DependencyObject root)
        {
            // Find the buttons by name in the logical tree (works even inside unselected TabItems before rendering)
            var openButton = FindControl<Button>(root, "OpenCacheDirectoryButton");
            if (openButton != null)
            {
                openButton.Click -= OpenCacheDirectory_Click;
                openButton.Click += OpenCacheDirectory_Click;
            }
            OpenCacheDirectoryButtonControl = openButton;

            var clearButton = FindControl<Button>(root, "ClearCacheButton");
            if (clearButton != null)
            {
                clearButton.Click -= ClearCache_Click;
                clearButton.Click += ClearCache_Click;
            }
            ClearCacheButtonControl = clearButton;

            var skipNonPcButton = FindControl<Button>(root, "SkipNonPcButton");
            if (skipNonPcButton != null)
            {
                skipNonPcButton.Click += SkipNonPc_Click;
            }

            // Loaded when the tab is opened, so the library is not read before it is needed.
            // The settings outlive this view, so it must stop listening when the tab or window closes.
            var autoUpdatesPanel = FindControl<Panel>(root, "AutoUpdatesPanel");
            if (autoUpdatesPanel != null)
            {
                autoUpdatesPanel.Loaded += (s, e) => StartRefreshTab();
                autoUpdatesPanel.Unloaded += (s, e) => StopRefreshTab();
            }

            // The numbers are only saved when a box loses focus, but the calculator should follow every key
            foreach (var name in new[] { "RefreshIntervalBox", "RefreshLimitBox" })
            {
                var box = FindControl<TextBox>(root, name);
                if (box != null)
                {
                    box.TextChanged += (s, e) => UpdateCalculator();
                }
            }
        }

        private SteamDeckProtonDbSettings EditedSettings => plugin?.CurrentSettings;

        private void StartRefreshTab()
        {
            var database = plugin?.PlayniteApi?.Database;
            if (database == null || EditedSettings == null)
            {
                return;
            }

            try
            {
                EditedSettings.PropertyChanged -= EditedSettings_PropertyChanged;
                EditedSettings.PropertyChanged += EditedSettings_PropertyChanged;
                FillSkipLists(database.CompletionStatuses, database.Platforms);
                refreshLibrary = plugin.GetRefreshLibrary();
                UpdateCalculator();
            }
            catch (Exception ex)
            {
                // The other settings must stay usable
                LogManager.GetLogger().Error($"Failed to prepare the automatic updates tab: {ex}");
            }
        }

        private void StopRefreshTab()
        {
            calculatorTimer.Stop();
            refreshLibrary = null;
            if (EditedSettings != null)
            {
                EditedSettings.PropertyChanged -= EditedSettings_PropertyChanged;
            }
        }

        private void EditedSettings_PropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            // Settings are also saved by background work
            if (Dispatcher.CheckAccess())
            {
                UpdateCalculator();
            }
        }

        internal void FillSkipLists(IEnumerable<Playnite.SDK.Models.CompletionStatus> statuses, IEnumerable<Playnite.SDK.Models.Platform> platforms)
        {
            FillSkipList(
                "SkippedStatusesPanel",
                "No completion status",
                statuses,
                () => EditedSettings.AutoRefreshSkippedStatuses,
                ids => EditedSettings.AutoRefreshSkippedStatuses = ids);
            FillSkipList(
                "SkippedPlatformsPanel",
                "No platform",
                platforms,
                () => EditedSettings.AutoRefreshSkippedPlatforms,
                ids => EditedSettings.AutoRefreshSkippedPlatforms = ids);
        }

        private void FillSkipList(
            string panelName,
            string noneLabel,
            IEnumerable<Playnite.SDK.Models.DatabaseObject> items,
            Func<List<Guid>> getSkipped,
            Action<List<Guid>> setSkipped)
        {
            var panel = FindControl<Panel>(panelName);
            if (panel == null)
            {
                return;
            }

            panel.Children.Clear();
            var choices = (items ?? Enumerable.Empty<Playnite.SDK.Models.DatabaseObject>()).Where(i => i != null)
                .OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            foreach (var item in choices)
            {
                panel.Children.Add(CreateSkipBox(item.Id, item.Name, item, getSkipped, setSkipped));
            }

            panel.Children.Add(CreateSkipBox(RefreshFilter.None, noneLabel, null, getSkipped, setSkipped));
        }

        private static CheckBox CreateSkipBox(Guid id, string label, object item, Func<List<Guid>> getSkipped, Action<List<Guid>> setSkipped)
        {
            var box = new CheckBox
            {
                // A TextBlock, because a plain string would hide the first underscore in a name
                Content = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis },
                ToolTip = label,
                Tag = item,
                IsChecked = getSkipped().Contains(id),
                Width = 190,
                Margin = new Thickness(0, 0, 10, 6)
            };

            box.Checked += (s, e) => setSkipped(getSkipped().Where(i => i != id).Concat(new[] { id }).ToList());
            box.Unchecked += (s, e) => setSkipped(getSkipped().Where(i => i != id).ToList());
            return box;
        }

        private void SkipNonPc_Click(object sender, RoutedEventArgs e)
        {
            var boxes = FindControl<Panel>("SkippedPlatformsPanel")?.Children.OfType<CheckBox>() ?? Enumerable.Empty<CheckBox>();
            foreach (var box in boxes)
            {
                if (box.Tag is Playnite.SDK.Models.Platform platform && !RefreshFilter.IsPcPlatform(platform))
                {
                    box.IsChecked = true;
                }
            }
        }

        /// <summary>Waits for a short pause, so typing or changing many boxes at once gives one calculation.</summary>
        private void UpdateCalculator()
        {
            calculatorRun++;
            calculatorTimer.Stop();
            if (refreshLibrary != null)
            {
                calculatorTimer.Start();
            }
        }

        private async void RunCalculator()
        {
            calculatorTimer.Stop();
            var library = refreshLibrary;
            if (library == null || EditedSettings == null)
            {
                return;
            }

            var settings = EditedSettings.Copy();
            if (!int.TryParse(FindControl<TextBox>("RefreshIntervalBox")?.Text, out var interval)
                || !int.TryParse(FindControl<TextBox>("RefreshLimitBox")?.Text, out var limit)
                || interval < 1 || interval > RefreshTracker.MaxIntervalDays || limit < 1)
            {
                ShowEstimate(null);
                return;
            }

            settings.AutoRefreshIntervalDays = interval;
            settings.AutoRefreshDailyLimit = limit;
            try
            {
                var run = ++calculatorRun;

                // In the background, because the library can be large and the history can be busy being saved
                var estimate = await Task.Run(() => plugin.EstimateRefresh(library, settings));

                // Skip it if the tab was closed or something changed meanwhile
                if (library == refreshLibrary && run == calculatorRun)
                {
                    ShowEstimate(estimate);
                }
            }
            catch (Exception ex)
            {
                LogManager.GetLogger().Error($"Failed to estimate the automatic refresh: {ex}");
            }
        }

        /// <param name="estimate">Null if the numbers in the boxes can't be used.</param>
        internal void ShowEstimate(RefreshEstimate estimate)
        {
            SetText("CalculatorIncluded", estimate?.IncludedText ?? "-");
            SetText("CalculatorDue", estimate?.DueText ?? "-");
            SetText("CalculatorFullPass", estimate?.FullPassText ?? "-");
            SetText("CalculatorCycle", estimate?.CycleText ?? "-");
            SetText("CalculatorAdvice", estimate?.Advice ?? $"Enter 1 to {RefreshTracker.MaxIntervalDays} days and at least 1 game per day to see an estimate.");
        }

        private void SetText(string name, string text)
        {
            var block = FindControl<TextBlock>(name);
            if (block != null)
            {
                block.Text = text;
            }
        }

        private static T FindLogicalChild<T>(DependencyObject parent, Func<T, bool> predicate = null) where T : DependencyObject
        {
            if (parent == null)
            {
                return null;
            }

            foreach (var child in LogicalTreeHelper.GetChildren(parent))
            {
                if (child is DependencyObject depChild)
                {
                    if (depChild is T typedChild && (predicate == null || predicate(typedChild)))
                    {
                        return typedChild;
                    }

                    var result = FindLogicalChild(depChild, predicate);
                    if (result != null)
                    {
                        return result;
                    }
                }
            }

            return null;
        }

        private MessageBoxResult ShowMessage(string text, string caption, MessageBoxButton button, MessageBoxImage icon)
        {
            var dialogs = plugin?.PlayniteApi?.Dialogs;
            if (dialogs != null)
            {
                return dialogs.ShowMessage(text, caption, button, icon);
            }

            return MessageBox.Show(text, caption, button, icon);
        }

        private void OpenCacheDirectory_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (plugin == null)
                {
                    ShowMessage("Plugin reference not available.", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }

                var cacheDir = System.IO.Path.Combine(plugin.GetPluginUserDataPath(), "cache");
                
                // Create directory if it doesn't exist
                if (!Directory.Exists(cacheDir))
                {
                    Directory.CreateDirectory(cacheDir);
                }

                // Open directory in file explorer
                Process.Start(new ProcessStartInfo
                {
                    FileName = cacheDir,
                    UseShellExecute = true,
                    Verb = "open"
                });
            }
            catch (Exception ex)
            {
                ShowMessage($"Failed to open cache directory: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ClearCache_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (plugin == null)
                {
                    ShowMessage("Plugin reference not available.", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }

                var result = ShowMessage(
                    "Are you sure you want to clear the cache? This will delete all cached Steam Deck and ProtonDB data.",
                    "Clear Cache",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                if (result != MessageBoxResult.Yes)
                {
                    return;
                }

                var cacheDir = System.IO.Path.Combine(plugin.GetPluginUserDataPath(), "cache");
                
                if (Directory.Exists(cacheDir))
                {
                    int filesDeleted = 0;
                    foreach (var file in Directory.GetFiles(cacheDir, "*.json"))
                    {
                        File.Delete(file);
                        filesDeleted++;
                    }

                    ShowMessage($"Cache cleared successfully. {filesDeleted} file(s) deleted.", "Success", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                else
                {
                    ShowMessage("Cache directory does not exist.", "Information", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                ShowMessage($"Failed to clear cache: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }
}
