using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace WebPassword.Client
{
    public partial class MainWindow : Window
    {
        private CancellationTokenSource? _clipboardClearCts;
        private string _clipboardChain = string.Empty;
        private readonly List<string> _clipboardSteps = new();
        private static readonly JsonSerializerOptions CaseInsensitiveJsonOptions = new() { PropertyNameCaseInsensitive = true };
        private List<SvgTileItem> _allItems = new();
        private AppSettings _settings = new();

        public MainWindow()
        {
            InitializeComponent();
            LoadSettingsToUi();
            Loaded += MainWindow_Loaded;
        }

        private async void LoadSettingsToUi()
        {
            _settings = AppSettings.Load();
            await InitializeSpritesAsync();
            DefaultFolderBox.Text = _settings.DefaultSaveFolder;
            BackupFolderBox.Text = _settings.BackupFolder;
        }

        private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            await InitializeSpritesAsync();
        }

        private void IntegerBox_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            if (sender is not TextBox textBox) return;
            string fullText = textBox.Text.Remove(textBox.SelectionStart, textBox.SelectionLength)
                                          .Insert(textBox.SelectionStart, e.Text);
            e.Handled = !Regex.IsMatch(fullText, @"^-?\d*$");
        }

        private void IntegerBox_Pasting(object sender, DataObjectPastingEventArgs e)
        {
            if (e.DataObject.GetDataPresent(typeof(string)))
            {
                string pastedText = (string)e.DataObject.GetData(typeof(string))!;
                if (sender is TextBox textBox)
                {
                    string fullText = textBox.Text.Remove(textBox.SelectionStart, textBox.SelectionLength)
                                                  .Insert(textBox.SelectionStart, pastedText);
                    if (!Regex.IsMatch(fullText, @"^-?\d*$"))
                        e.CancelCommand();
                }
            }
            else e.CancelCommand();
        }

        private static string LoadEmbeddedSvgResource()
        {
            var assembly = Assembly.GetExecutingAssembly();
            string? resourceName = assembly.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith("sprites.svg", StringComparison.OrdinalIgnoreCase));

            if (string.IsNullOrEmpty(resourceName))
                throw new FileNotFoundException("Embedded resource sprites.svg not found.");

            using Stream stream = assembly.GetManifestResourceStream(resourceName)!;
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd();
        }

        private async void LoadButton_Click(object sender, RoutedEventArgs e)
        {
            await InitializeSpritesAsync();
        }

        private async Task InitializeSpritesAsync()
        {
            StatusText.Text = "Loading Storage Vaults and statuses ...";
            // Load operation mode (Online / Local) and local vaults folder
            LocalVaultsRadio.IsChecked = _settings.UseLocalVaults;
            OnlineVaultsRadio.IsChecked = !_settings.UseLocalVaults;
            LocalVaultsFolderBox.Text = _settings.LocalVaultsFolder;
            // Update field states (enabled only when Local is selected)
            LocalVaultsFolderBox.IsEnabled = _settings.UseLocalVaults;
            GenerateLocalVaultsButton.IsEnabled = _settings.UseLocalVaults;
            UpdateVaultModeIndicator();
            try
            {
                string source = "";
                string rawContent;

                if (File.Exists(source))
                {
                    rawContent = await File.ReadAllTextAsync(source, Encoding.UTF8);
                }
                else if (source.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                         source.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    rawContent = await DownloadTextAsync(source);
                }
                else
                {
                    rawContent = LoadEmbeddedSvgResource();
                }

                string svgContent = ExtractOuterSvg(rawContent);
                if (string.IsNullOrEmpty(svgContent))
                {
                    StatusText.Text = "Error: block <svg>...</svg> not found.";
                    return;
                }

                var renderedItems = await Task.Run(() => SvgSpriteLoader.ParseAndRenderAll(svgContent, scale: 2));

                List<VaultStatusDto> vaults = new();
                if (_settings.UseLocalVaults)
                {
                    if (string.IsNullOrWhiteSpace(_settings.LocalVaultsFolder))
                    {
                        _settings.LocalVaultsFolder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "LocalVaults");
                        LocalVaultsFolderBox.Text = _settings.LocalVaultsFolder;
                    }

                    if (!LocalVaultManager.IsLocalVaultReady(_settings.LocalVaultsFolder))
                    {
                        StatusText.Text = "Local vaults not found or incomplete. Check folder path or USB drive in Settings.";

                        var goSettings = MessageBox.Show(
                            $"Local Vaults mode is enabled, but valid vault files were not found in:\n«{_settings.LocalVaultsFolder}»\n\n" +
                            "• If your vaults are on a USB drive, connect it and restart.\n" +
                            "• Or open Settings to select another folder / generate new vaults.\n\n" +
                            "Open Settings tab now?",
                            "Local Vaults Not Ready",
                            MessageBoxButton.YesNo,
                            MessageBoxImage.Warning);

                        if (goSettings == MessageBoxResult.Yes)
                        {
                            MainTabs.SelectedIndex = 2;
                        }
                    }
                    else
                    {
                        vaults = await Task.Run(() => LocalVaultManager.GetLocalVaultStatuses(_settings.LocalVaultsFolder));
                    }
                }
                else
                {
                    try
                    {
                        string svJson = await DownloadTextAsync("https://webpassword.online/api/sv");
                        vaults = JsonSerializer.Deserialize<List<VaultStatusDto>>(svJson, CaseInsensitiveJsonOptions) ?? new();
                    }
                    catch (Exception svEx)
                    {
                        StatusText.Text = $"SVG loaded, but /api/sv is unavailable: {svEx.Message}";
                    }
                }

                var statusByIcon = new Dictionary<string, (string Name, string Status)>(StringComparer.OrdinalIgnoreCase);
                foreach (var v in vaults)
                {
                    if (!string.IsNullOrEmpty(v.ShapeIcon)) statusByIcon[v.ShapeIcon] = (v.Name, v.Status);
                    if (!string.IsNullOrEmpty(v.CardIcon)) statusByIcon[v.CardIcon] = (v.Name, v.Status);
                    if (!string.IsNullOrEmpty(v.AnimalIcon)) statusByIcon[v.AnimalIcon] = (v.Name, v.Status);
                }

                foreach (var item in renderedItems)
                {
                    if (statusByIcon.TryGetValue(item.Id, out var info))
                    {
                        item.VaultName = info.Name;
                        item.Status = info.Status;
                    }
                }

                var faiNameItems = new List<SvgTileItem>();
                for (char c = 'A'; c <= 'Z'; c++)
                {
                    string letter = c.ToString();
                    var vaultInfo = vaults.FirstOrDefault(v => string.Equals(v.Name, letter, StringComparison.OrdinalIgnoreCase));
                    faiNameItems.Add(new SvgTileItem
                    {
                        Id = letter,
                        GroupName = "Storage Vaults",
                        VaultName = letter,
                        DisplayLetter = letter,
                        Status = vaultInfo?.Status ?? "—"
                    });
                }

                _allItems = renderedItems.Concat(faiNameItems).ToList();

                var groups = _allItems.Select(x => x.GroupName).Distinct().ToList();

                GroupSelector.ItemsSource = null;
                GroupSelector.ItemsSource = groups;

                // Make sure these two lines are added!
                GroupButtonsControl.ItemsSource = null;
                GroupButtonsControl.ItemsSource = groups;

                if (groups.Count > 0)
                    GroupSelector.SelectedIndex = 0;

                StatusText.Text = $"Done! Symbols loaded: {renderedItems.Count}, statuses: {vaults.Count}.";
            }
            catch (Exception ex)
            {
                StatusText.Text = "Error loading sprites.";
                MessageBox.Show($"Error:\n{ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally { }
        }
        private void GroupSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (GroupSelector.SelectedItem is string selectedGroup)
                SpritesGrid.ItemsSource = _allItems.Where(x => x.GroupName == selectedGroup).ToList();
        }
        private void AboutButton_Click(object sender, RoutedEventArgs e)
        {
            var aboutWindow = new AboutWindow(this.Icon)
            {
                Owner = this
            };
            aboutWindow.ShowDialog();
        }

        private async void GenerateLocalVaultsButton_Click(object sender, RoutedEventArgs e)
        {
            await InitializeSpritesAsync();
            UpdateVaultModeIndicator();
            string folder = LocalVaultsFolderBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(folder))
            {
                MessageBox.Show("Please specify a folder for local vaults.", "Warning", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            GenerateLocalVaultsButton.IsEnabled = false;
            LocalVaultsStatusText.Text = "Generating...";

            try
            {
                // Specify your actual vault file size (for example, 65536 or the size used on the server)
                int vaultSizeInBytes = 65536;

                int created = await Task.Run(() => LocalVaultManager.GenerateLocalVaults(folder, vaultSizeInBytes, overwrite: false));

                if (created > 0)
                {
                    _settings.LocalVaultsFolder = folder;
                    _settings.Save();
                    LocalVaultsStatusText.Text = $"Created {created} new vault(s).";
                    MessageBox.Show($"Successfully generated {created} local vault(s) in:\n{folder}", "Success", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                else
                {
                    LocalVaultsStatusText.Text = "All 26 vaults already exist (protected).";
                    var res = MessageBox.Show("All 26 vaults (A - A) already exist and are protected from overwriting.\n\nDo you want to regenerate and OVERWRITE them?",
                        "Vaults Already Exist", MessageBoxButton.YesNo, MessageBoxImage.Question);

                    if (res == MessageBoxResult.Yes)
                    {
                        await Task.Run(() => LocalVaultManager.GenerateLocalVaults(folder, vaultSizeInBytes, overwrite: true));
                        LocalVaultsStatusText.Text = "All 26 vaults regenerated.";
                    }
                }
            }
            catch (Exception ex)
            {
                LocalVaultsStatusText.Text = "Error!";
                MessageBox.Show($"Failed to generate vaults: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                GenerateLocalVaultsButton.IsEnabled = true;
                await InitializeSpritesAsync();
            }
        }

        private void VaultSourceRadio_Changed(object sender, RoutedEventArgs e)
        {
            // Guard against firing during XAML initialization (before controls are loaded)
            if (LocalVaultsFolderBox == null || GenerateLocalVaultsButton == null) return;

            bool isLocal = LocalVaultsRadio.IsChecked == true;
            LocalVaultsFolderBox.IsEnabled = isLocal;
            GenerateLocalVaultsButton.IsEnabled = isLocal;
        }
        private void UpdateVaultModeIndicator()
        {
            if (VaultModeIndicatorText == null || VaultModeBadge == null) return;

            if (_settings.UseLocalVaults)
            {
                VaultModeIndicatorText.Text = "💾 Local Vaults (Offline)";
                VaultModeIndicatorText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#15803D"));
                VaultModeBadge.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F0FDF4"));
                VaultModeBadge.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#86EFAC"));

                // Show the Local PIN input panel in local mode
                if (LocalPinPanel != null)
                    LocalPinPanel.Visibility = Visibility.Visible;
            }
            else
            {
                VaultModeIndicatorText.Text = "🌐 Online Vaults (Server)";
                VaultModeIndicatorText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1D4ED8"));
                VaultModeBadge.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#EFF6FF"));
                VaultModeBadge.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#93C5FD"));

                // Hide the Local PIN input panel in online mode
                if (LocalPinPanel != null)
                    LocalPinPanel.Visibility = Visibility.Collapsed;
            }
        }

        private void GroupButton_Checked(object sender, RoutedEventArgs e)
        {
            if (sender is RadioButton rb && rb.Content != null && GroupSelector != null)
            {
                GroupSelector.SelectedItem = rb.Content;
            }
        }

        private void GroupRadioButton_Loaded(object sender, RoutedEventArgs e)
        {
            if (sender is RadioButton rb &&
                GroupSelector?.SelectedItem != null &&
                Equals(rb.Content, GroupSelector.SelectedItem))
            {
                rb.IsChecked = true;
            }
        }

        private void LocalPinBox_PasswordChanged(object sender, RoutedEventArgs e)
        {
            if (_isSyncingLocalPin) return;
            _isSyncingLocalPin = true;
            LocalPinVisibleBox.Text = LocalPinBox.Password;
            _isSyncingLocalPin = false;
        }

        private void LocalPinVisibleBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            if (_isSyncingLocalPin) return;
            _isSyncingLocalPin = true;
            LocalPinBox.Password = LocalPinVisibleBox.Text;
            _isSyncingLocalPin = false;
        }

        private void ShowLocalPinToggle_Changed(object sender, RoutedEventArgs e)
        {
            bool show = ShowLocalPinToggle.IsChecked == true;
            LocalPinVisibleBox.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            LocalPinBox.Visibility = show ? Visibility.Collapsed : Visibility.Visible;

            if (show)
            {
                LocalPinVisibleBox.Focus();
                LocalPinVisibleBox.CaretIndex = LocalPinVisibleBox.Text.Length;
            }
            else
            {
                LocalPinBox.Focus();
            }
        }
        private void ClearLocalPinButton_Click(object sender, RoutedEventArgs e)
        {
            LocalPinBox.Clear();
            LocalPinVisibleBox.Clear();
            StatusText.Text = "Local PIN cleared from memory.";
        }
        ///// <summary>
        ///// Обычное копирование: перезаписывает буфер обмена и сбрасывает старую цепочку.
        ///// </summary>
        //private void SetClipboardSingle(string password, string stepFormula)
        //{
        //    if (string.IsNullOrEmpty(password)) return;

        //    _clipboardChain = password;
        //    _clipboardSteps.Clear();
        //    _clipboardSteps.Add(stepFormula);

        //    Clipboard.SetText(_clipboardChain);
        //    StatusText.Text = $"Copied ({_clipboardChain.Length} chars). Recipe: {stepFormula}";
        //}

        /// <summary>
        /// Добавление к предыдущему паролю в буфере (Copy +) с проверкой длины цепочки.
        /// </summary>
        //private void AppendToClipboard(string password, string stepFormula)
        //{
        //    if (string.IsNullOrEmpty(password)) return;

        //    _clipboardChain += password;
        //    _clipboardSteps.Add(stepFormula);

        //    Clipboard.SetText(_clipboardChain);

        //    string recipe = string.Join(" + ", _clipboardSteps);
        //    int totalChars = _clipboardChain.Length;

        //    if (_clipboardSteps.Count >= 3)
        //    {
        //        StatusText.Text = $"⚠️ WARNING ({_clipboardSteps.Count} parts, {totalChars} chars): {recipe}";
        //        MessageBox.Show(
        //            $"⚠️ Warning: {_clipboardSteps.Count} parts combined ({totalChars} characters total)!\n\n" +
        //            $"Recipe: {recipe}\n\n" +
        //            "Do not build chains longer than 2–3 parts! Record this exact order now—it cannot be recovered if forgotten.",
        //            "Composite Password Warning",
        //            MessageBoxButton.OK,
        //            MessageBoxImage.Warning);
        //    }
        //    else
        //    {
        //        StatusText.Text = $"✅ Appended ({totalChars} chars total). Recipe: {recipe}";
        //    }
        //}
        private string GetGeneratorStepFormula()
        {
            string vaultLetter = (SpritesGrid.SelectedItem as SvgTileItem)?.VaultName ?? "?";
            string offset = OffsetBox.Text.Trim();
            string count = CountBox.Text.Trim();
            return $"{vaultLetter}[{offset}:{count}]";
        }
        /// <summary>
        /// Запускает или перезапускает 30-секундный таймер автоочистки буфера обмена.
        /// </summary>
        private void RestartClipboardAutoClear(string expectedClipboardText)
        {
            _clipboardClearCts?.Cancel();
            _clipboardClearCts?.Dispose();

            var cts = new CancellationTokenSource();
            _clipboardClearCts = cts;

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(30), cts.Token);
                    Dispatcher.Invoke(() =>
                    {
                        if (!cts.IsCancellationRequested &&
                            Clipboard.ContainsText() &&
                            Clipboard.GetText() == expectedClipboardText)
                        {
                            Clipboard.Clear();
                            _clipboardChain = string.Empty;
                            _clipboardSteps.Clear();
                            StatusText.Text = "Clipboard cleared for security.";
                        }
                    });
                }
                catch (OperationCanceledException)
                {
                    // Таймер был отменён, так как пользователь скопировал новый пароль или нажал "Copy +"
                }
            });
        }

        /// <summary>
        /// Обычное копирование: перезаписывает буфер обмена, сбрасывает цепочку и запускает 30-сек таймер.
        /// </summary>
        private void SetClipboardSingle(string password, string stepFormula)
        {
            if (string.IsNullOrEmpty(password)) return;

            _clipboardChain = password;
            _clipboardSteps.Clear();
            _clipboardSteps.Add(stepFormula);

            Clipboard.SetText(_clipboardChain);
            RestartClipboardAutoClear(_clipboardChain);

            StatusText.Text = $"Copied ({_clipboardChain.Length} chars). Recipe: {stepFormula}";
        }

        /// <summary>
        /// Добавление к предыдущему паролю в буфере (Copy +) с перезапуском 30-сек таймера.
        /// </summary>
        private void AppendToClipboard(string password, string stepFormula)
        {
            if (string.IsNullOrEmpty(password)) return;

            _clipboardChain += password;
            _clipboardSteps.Add(stepFormula);

            Clipboard.SetText(_clipboardChain);
            RestartClipboardAutoClear(_clipboardChain);

            string recipe = string.Join(" + ", _clipboardSteps);
            int totalChars = _clipboardChain.Length;

            if (_clipboardSteps.Count >= 3)
            {
                StatusText.Text = $"⚠️ WARNING ({_clipboardSteps.Count} parts, {totalChars} chars): {recipe}";
                MessageBox.Show(
                    $"⚠️ Warning: {_clipboardSteps.Count} parts combined ({totalChars} characters total)!\n\n" +
                    $"Recipe: {recipe}\n\n" +
                    "Do not build chains longer than 2–3 parts! Record this exact order now—it cannot be recovered if forgotten.",
                    "Composite Password Warning",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            else
            {
                StatusText.Text = $"✅ Appended ({totalChars} chars total). Recipe: {recipe}";
            }
        }
    }
}
