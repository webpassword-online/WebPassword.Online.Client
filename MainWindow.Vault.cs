using Microsoft.Win32;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace WebPassword.Client
{
    public partial class MainWindow
    {
        private readonly ObservableCollection<PasswordRecord> _vaultRecords = new();
        private bool _hasUnsavedChanges;
        private string? _currentVaultFilePath;
        private bool _isSyncingLocalPin;

        private void MarkVaultDirty(bool isDirty)
        {
            _hasUnsavedChanges = isDirty;
            string fileNamePart = string.IsNullOrEmpty(_currentVaultFilePath)
                ? ""
                : $" — {Path.GetFileName(_currentVaultFilePath)}";
            Title = $"WebPassword{fileNamePart}{(isDirty ? " *" : "")}";
        }

        private void EnsureVaultGridInitialized()
        {
            if (VaultDataGrid.ItemsSource == null)
                VaultDataGrid.ItemsSource = _vaultRecords;
        }

        private bool _isSyncingBackupPhrase;

        private void BackupPhraseBox_PasswordChanged(object sender, RoutedEventArgs e)
        {
            if (_isSyncingBackupPhrase) return;
            _isSyncingBackupPhrase = true;
            BackupPhraseVisibleBox.Text = BackupPhraseBox.Password;
            _isSyncingBackupPhrase = false;
        }

        private void BackupPhraseVisibleBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_isSyncingBackupPhrase) return;
            _isSyncingBackupPhrase = true;
            BackupPhraseBox.Password = BackupPhraseVisibleBox.Text;
            _isSyncingBackupPhrase = false;
        }

        private void ShowBackupPhraseToggle_Changed(object sender, RoutedEventArgs e)
        {
            bool show = ShowBackupPhraseToggle.IsChecked == true;
            BackupPhraseBox.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
            BackupPhraseVisibleBox.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ClearKeyInputs()
        {
            KeyOffsetBox.Clear();
            BackupPhraseBox.Clear();
            BackupPhraseVisibleBox.Clear();
            ShowBackupPhraseToggle.IsChecked = false;
        }

        private string GetEffectiveDefaultFolder()
        {
            string folder = DefaultFolderBox.Text.Trim();
            if (string.IsNullOrEmpty(folder))
                folder = _settings.DefaultSaveFolder;
            if (!Directory.Exists(folder))
                Directory.CreateDirectory(folder);
            return folder;
        }

        private void VaultDataGrid_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
        {
            if (e.EditAction == DataGridEditAction.Commit)
                MarkVaultDirty(true);
        }

        private void AddToVaultButton_Click(object sender, RoutedEventArgs e)
        {
            EnsureVaultGridInitialized();
            if (SpritesGrid.SelectedItem is not SvgTileItem selectedItem)
            {
                MessageBox.Show("First, select the Storage Vault in the grid.", "Attention", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            _ = int.TryParse(OffsetBox.Text, out int offset);
            _ = int.TryParse(CountBox.Text, out int count);
            var record = new PasswordRecord
            {
                Date = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
                Site = "",
                Login = "",
                FileName = ResolveVaultFileName(selectedItem),
                Offset = offset,
                Count = count == 0 ? 32 : count,
                Exclude = ExcludeSymbolsBox.Text ?? "",
                Password = ResultPasswordBox.Text ?? "",
                VaultSource = _settings.UseLocalVaults ? "Local" : "Online"
            };
            _vaultRecords.Add(record);
            MarkVaultDirty(true);
            MainTabs.SelectedIndex = 1;
            StatusText.Text = $"The entry has been added to the table (Storage Vault: {record.FileName}, Offset: {record.Offset}).";
        }

        private static async Task<byte[]> FetchAesKeyFromServerAsync(int offset)
        {
            string payload = JsonSerializer.Serialize(new
            {
                pos = offset.ToString(),
            });
            byte[] rawKeyBytes = await PostJsonBytesAsync(AesVaultCrypto.KeyApiUrl, payload);
            if (rawKeyBytes.Length != 32)
                throw new InvalidDataException($"The server returned {rawKeyBytes.Length} byte instead of the expected 32 bytes of key.");
            return rawKeyBytes;
        }

        private async Task SaveToEncryptedPathAsync(string filePath, int? keyOffset, string? backupPhrase)
        {
            byte[]? aesKey32 = null;
            try
            {
                if (keyOffset.HasValue)
                {
                    StatusText.Text = _settings.UseLocalVaults
                        ? "Extracting 32-byte AES key from local vault and encrypting database..."
                        : "Requesting 32-byte AES key from server and encrypting database...";
                    aesKey32 = await GetAesKeyAsync(keyOffset.Value);
                }
                else
                {
                    StatusText.Text = "Encrypting database with backup phrase only (no Offset)...";
                }
                await VaultStorageService.SaveEncryptedAsync(
                    filePath, _vaultRecords, aesKey32, backupPhrase);
                _currentVaultFilePath = filePath;
                MarkVaultDirty(false);
                ClearKeyInputs();
            }
            finally
            {
                if (aesKey32 != null)
                    CryptographicOperations.ZeroMemory(aesKey32);
            }
        }
        private async Task<byte[]> GetAesKeyAsync(int offset, bool? forceLocal = null)
        {
            // If an explicit flag is passed from the file, use it; otherwise use the current setting
            bool useLocal = forceLocal ?? _settings.UseLocalVaults;
            if (useLocal)
            {
                string userPin = LocalPinBox.Password;
                var (localKeyBytes, isValid) = await Task.Run(() =>
                    LocalVaultManager.ExtractBytesFromLocalVault(
                        _settings.LocalVaultsFolder,
                        "secret_vault.key",
                        offset,
                        count: 32,
                        excludedChars: "",
                        userPin));
                if (!isValid)
                    throw new InvalidDataException("Integrity check failed: local 'secret_vault.key' hash does not match.");
                return localKeyBytes;
            }
            return await FetchAesKeyFromServerAsync(offset);
        }
        private async void SaveEncryptedVaultButton_Click(object sender, RoutedEventArgs e)
        {
            EnsureVaultGridInitialized();
            bool hasOffset = int.TryParse(KeyOffsetBox.Text, out int parsedOffset);
            int? keyOffset = hasOffset ? parsedOffset : null;
            string backupPhrase = BackupPhraseBox.Password;

            // Prevent saving ONLY if neither an offset nor a backup phrase is entered
            if (!keyOffset.HasValue && string.IsNullOrWhiteSpace(backupPhrase))
            {
                MessageBox.Show(
                    "Please enter «Offset» or «Backup phrase» (or both) to encrypt the file.",
                    "Encryption key required",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            // If the user entered something invalid (letters) in the Offset field while the phrase is empty
            if (!string.IsNullOrWhiteSpace(KeyOffsetBox.Text) && !hasOffset)
            {
                MessageBox.Show(
                    "The «Offset» field must contain a valid integer (or leave it empty to use only the Backup phrase).",
                    "Invalid Offset",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }
            string suggestedFileName = string.IsNullOrEmpty(_currentVaultFilePath)
                ? "vault.wpx"
                : Path.ChangeExtension(Path.GetFileName(_currentVaultFilePath), ".wpx");

            var dialog = new SaveFileDialog
            {
                InitialDirectory = GetEffectiveDefaultFolder(),
                Filter = "Encrypted file (*.wpx)|*.wpx",
                DefaultExt = ".wpx",
                AddExtension = true,
                FileName = suggestedFileName
            };

            if (dialog.ShowDialog() != true) return;
            string targetPath = dialog.FileName.EndsWith(".wpx", StringComparison.OrdinalIgnoreCase)
                ? dialog.FileName
                : Path.ChangeExtension(dialog.FileName, ".wpx");

            try
            {
                await SaveToEncryptedPathAsync(targetPath, keyOffset, BackupPhraseBox.Password);
                StatusText.Text = $"The file is encrypted (AES-256-GCM) and saved: {Path.GetFileName(targetPath)}";
            }
            catch (Exception ex)
            {
                StatusText.Text = "File encryption error.";
                MessageBox.Show($"Failed to save encrypted file:\n{ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void ChangeKeyButton_Click(object sender, RoutedEventArgs e)
        {
            EnsureVaultGridInitialized();
            if (string.IsNullOrEmpty(_currentVaultFilePath) || !_currentVaultFilePath.EndsWith(".wpx", StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show("First, open the encrypted file (.wpx) or save the current file using the «Save As (.wpx)».",
                                "The .wpx file not opened.", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (!int.TryParse(KeyOffsetBox.Text, out int newKeyOffset))
            {
                MessageBox.Show("Enter a new integer in the «Offset» field.", "Input error", MessageBoxButton.OK, MessageBoxImage.Warning);
                KeyOffsetBox.Focus();
                return;
            }
            string newBackupPhrase = BackupPhraseBox.Password;
            string phraseInfo = string.IsNullOrWhiteSpace(newBackupPhrase)
                ? "Input error: Backup phrase WILL BE DISABLED (field is empty)"
                : "a NEW backup phrase from the field will be installed";
            var confirm = MessageBox.Show(
                $"Reencrypt the opened file «{Path.GetFileName(_currentVaultFilePath)}» with new parameters?\n\n" +
                $"• New Offset: {newKeyOffset}\n" +
                $"• Backup access: {phraseInfo}",
                "Changing the key and backup phrase",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes) return;
            ChangeKeyButton.IsEnabled = false;
            try
            {
                await SaveToEncryptedPathAsync(_currentVaultFilePath, newKeyOffset, newBackupPhrase);
                StatusText.Text = $"Offset={newKeyOffset} and the backup phrase have been updated in the file {Path.GetFileName(_currentVaultFilePath)}.";
                MessageBox.Show("The file has been successfully re-encrypted.", "Success", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                StatusText.Text = "Error changing key.";
                MessageBox.Show($"Failed to reencrypt file:\n{ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                ChangeKeyButton.IsEnabled = true;
            }
        }

        private async void SavePlainVaultButton_Click(object sender, RoutedEventArgs e)
        {
            EnsureVaultGridInitialized();

            string suggestedFileName = string.IsNullOrEmpty(_currentVaultFilePath)
                ? "vault_open.json"
                : Path.ChangeExtension(Path.GetFileName(_currentVaultFilePath), ".json");

            var dialog = new SaveFileDialog
            {
                InitialDirectory = GetEffectiveDefaultFolder(),
                Filter = "Open JSON (*.json)|*.json",
                DefaultExt = ".json",
                AddExtension = true,
                FileName = suggestedFileName
            };
            if (dialog.ShowDialog() != true) return;

            string targetPath = dialog.FileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                ? dialog.FileName
                : Path.ChangeExtension(dialog.FileName, ".json");

            try
            {
                await VaultStorageService.SavePlainJsonAsync(targetPath, _vaultRecords);
                _currentVaultFilePath = null;
                MarkVaultDirty(false);
                StatusText.Text = $"The file was saved in open form: {Path.GetFileName(targetPath)}";
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Saving error:\n{ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        private async void OpenVaultButton_Click(object sender, RoutedEventArgs e)
        {
            if (_hasUnsavedChanges)
            {
                var confirm = MessageBox.Show(
                    "The current file contains unsaved changes. Open another file without saving?",
                    "Unsaved changes",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                if (confirm != MessageBoxResult.Yes)
                    return;
            }
            EnsureVaultGridInitialized();
            var dialog = new OpenFileDialog
            {
                InitialDirectory = GetEffectiveDefaultFolder(),
                Filter = "All supported files (*.wpx;*.json)|*.wpx;*.json|Encrypted file (*.wpx)|*.wpx|Open JSON (*.json)|*.json"
            };
            if (dialog.ShowDialog() != true) return;
            try
            {
                if (dialog.FileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    var items = await VaultStorageService.LoadPlainJsonAsync(dialog.FileName);
                    _vaultRecords.Clear();
                    SearchVaultBox?.Clear();
                    foreach (var item in items) _vaultRecords.Add(item);
                    _currentVaultFilePath = dialog.FileName;
                    MarkVaultDirty(false);
                    StatusText.Text = $"The file is opened as plain text ({_vaultRecords.Count} records.).";
                    return;
                }
                byte[]? aesKey32 = null;
                List<PasswordRecord>? decryptedItems = null;
                string usedMode = "";
                Exception? lastKeyError = null;
                if (int.TryParse(KeyOffsetBox.Text, out int keyOffset))
                {
                    // Determine the order of attempts: first the current mode from settings, then the alternative
                    bool[] attemptOrder = _settings.UseLocalVaults
                        ? new[] { true, false }   // Local first, then Online
                        : new[] { false, true };  // Online first, then Local
                    foreach (bool tryLocal in attemptOrder)
                    {
                        try
                        {
                            StatusText.Text = tryLocal
                                ? $"Trying local vault key (Offset={keyOffset})..."
                                : $"Trying server key (Offset={keyOffset})...";
                            aesKey32 = await GetAesKeyAsync(keyOffset, forceLocal: tryLocal);
                            decryptedItems = await VaultStorageService.LoadEncryptedAsync(
                                dialog.FileName, aesKey32, backupPassphrase: null);
                            usedMode = tryLocal ? "local vault key" : "server key";
                            break; // Decryption succeeded — exit the loop
                        }
                        catch (Exception ex)
                        {
                            lastKeyError = ex;
                            // Continue the loop to the second source
                        }
                        finally
                        {
                            if (aesKey32 != null)
                                CryptographicOperations.ZeroMemory(aesKey32);
                        }
                    }
                }
                // If decryption by Offset failed both locally and from the server — try the backup phrase
                if (decryptedItems == null)
                {
                    if (!string.IsNullOrWhiteSpace(BackupPhraseBox.Password))
                    {
                        decryptedItems = await VaultStorageService.LoadEncryptedAsync(
                            dialog.FileName, serverKey32: null, BackupPhraseBox.Password);
                        usedMode = "backup phrase (offline)";
                    }
                    else
                    {
                        string details = lastKeyError != null ? $"\n\nDetails: {lastKeyError.Message}" : "";
                        MessageBox.Show(
                            $"Failed to decrypt the file with the provided Offset (checked both local and online vaults), and no Backup phrase was entered.{details}",
                            "Decryption failed", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                }
                _vaultRecords.Clear();
                SearchVaultBox?.Clear();
                foreach (var item in decryptedItems) _vaultRecords.Add(item);
                _currentVaultFilePath = dialog.FileName;
                MarkVaultDirty(false);
                string mode = aesKey32 != null ? "with 32-byte AES key" : "by backup phrase (offline)";
                StatusText.Text = $"File «{Path.GetFileName(dialog.FileName)}» deciphered {mode} ({_vaultRecords.Count} records.).";
            }
            catch (Exception ex)
            {
                StatusText.Text = "Error opening file.";
                MessageBox.Show($"Unable to open or decrypt the file:\n{ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        private void CloseVaultButton_Click(object sender, RoutedEventArgs e)
        {
            if (_hasUnsavedChanges)
            {
                var result = MessageBox.Show(
                    "The file contains unsaved changes. Close the file without saving?",
                    "Unsaved changes",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                if (result != MessageBoxResult.Yes)
                    return;
            }
            _vaultRecords.Clear();
            ClearKeyInputs();
            ResultPasswordBox.Clear();
            _currentVaultFilePath = null;
            MarkVaultDirty(false);
            StatusText.Text = "File closed, data cleared from memory.";
        }

        private async void FetchRowPasswordButton_Click(object sender, RoutedEventArgs e)
        {
            if (VaultDataGrid.SelectedItem is not PasswordRecord record)
            {
                MessageBox.Show("Select a row in the table.", "Attention", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            try
            {
                // If the row does not have a source specified yet, use the current setting; otherwise, use the row's native source
                bool useLocal = string.IsNullOrWhiteSpace(record.VaultSource)
                    ? _settings.UseLocalVaults
                    : string.Equals(record.VaultSource, "Local", StringComparison.OrdinalIgnoreCase);

                string password;
                if (useLocal)
                {
                    string aliasName = record.FileName.Trim();
                    if (!aliasName.EndsWith(".dat", StringComparison.OrdinalIgnoreCase))
                    {
                        aliasName += ".dat";
                    }
                    string userPin = LocalPinBox.Password;
                    var (sliceBytes, isValid) = await Task.Run(() =>
                        LocalVaultManager.ExtractBytesFromLocalVault(
                            _settings.LocalVaultsFolder,
                            aliasName,
                            record.Offset,
                            record.Count,
                            record.Exclude,
                            userPin));
                    try
                    {
                        if (!isValid)
                        {
                            MessageBox.Show($"Warning: Integrity check failed for local vault '{aliasName}'.",
                                "Integrity Warning", MessageBoxButton.OK, MessageBoxImage.Warning);
                        }
                        password = Encoding.ASCII.GetString(sliceBytes);
                        record.VaultSource = "Local";
                    }
                    finally { CryptographicOperations.ZeroMemory(sliceBytes); }
                }
                else
                {
                    password = await RequestSliceStringAsync(
                        PassApiUrl, record.FileName, record.Offset, record.Count, record.Exclude);
                    record.VaultSource = "Online";
                }

                record.FileName = record.FileName.Trim().ToUpperInvariant();
                record.Password = password;
                VaultDataGrid.Items.Refresh();
                MarkVaultDirty(true);
                StatusText.Text = $"Password for «{record.Site}» updated ({record.VaultSource}).";
            }
            catch (Exception ex)
            {
                StatusText.Text = "Error getting password for string.";
                MessageBox.Show(ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void DeleteRowButton_Click(object sender, RoutedEventArgs e)
        {
            if (VaultDataGrid.SelectedItem is PasswordRecord record)
            {
                _vaultRecords.Remove(record);
                MarkVaultDirty(true);
                StatusText.Text = "The row has been deleted from the table.";
            }
        }

        // --- SETTINGS AND BACKUP HANDLERS ---
        /// <summary>
        /// </summary>
        private static string ResolveInitialFolder(string? currentBoxText)
        {
            string candidate = currentBoxText?.Trim() ?? "";

            while (!string.IsNullOrEmpty(candidate))
            {
                if (Directory.Exists(candidate))
                    return candidate;

                candidate = Path.GetDirectoryName(candidate) ?? "";
            }

            return AppDomain.CurrentDomain.BaseDirectory;
        }
        private void BrowseDefaultFolderButton_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFolderDialog
            {
                Title = "Select the default folder to save files to",
                InitialDirectory = ResolveInitialFolder(DefaultFolderBox.Text)
            };
            if (dialog.ShowDialog() == true)
                DefaultFolderBox.Text = dialog.FolderName;
        }

        private void BrowseBackupFolderButton_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFolderDialog
            {
                Title = "Select backup folder",
                InitialDirectory = ResolveInitialFolder(BackupFolderBox.Text)
            };
            if (dialog.ShowDialog() == true)
                BackupFolderBox.Text = dialog.FolderName;
        }
        private void BrowseLocalVaultsFolderButton_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFolderDialog
            {
                Title = "Select local vaults folder",
                InitialDirectory = ResolveInitialFolder(LocalVaultsFolderBox.Text)
            };
            if (dialog.ShowDialog() == true)
                LocalVaultsFolderBox.Text = dialog.FolderName;
        }



        private async void SaveSettingsButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string defaultSaveFolder = DefaultFolderBox.Text.Trim();
                if (string.IsNullOrWhiteSpace(defaultSaveFolder))
                {
                    defaultSaveFolder = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "WebPassword");
                    DefaultFolderBox.Text = defaultSaveFolder;
                }
                _settings.DefaultSaveFolder = defaultSaveFolder;
                Directory.CreateDirectory(_settings.DefaultSaveFolder);

                string backupFolder = BackupFolderBox.Text.Trim();
                if (string.IsNullOrWhiteSpace(backupFolder))
                {
                    backupFolder = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "WebPassword", "Backups");
                    BackupFolderBox.Text = backupFolder;
                }
                _settings.BackupFolder = backupFolder;
                Directory.CreateDirectory(_settings.BackupFolder);

                _settings.UseLocalVaults = LocalVaultsRadio.IsChecked == true;
                string localFolder = LocalVaultsFolderBox.Text.Trim();

                if (string.IsNullOrWhiteSpace(localFolder))
                {
                    localFolder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "LocalVaults");
                    LocalVaultsFolderBox.Text = localFolder;
                }
                _settings.LocalVaultsFolder = localFolder;

                if (_settings.UseLocalVaults)
                {
                    Directory.CreateDirectory(_settings.LocalVaultsFolder);

                    if (!LocalVaultManager.IsLocalVaultReady(_settings.LocalVaultsFolder))
                    {
                        var createAsk = MessageBox.Show(
                            $"Local vaults were not found in:\n«{_settings.LocalVaultsFolder}»\n\n" +
                            "Would you like to generate new local vaults in this folder now?\n" +
                            "(Click 'No' if you plan to connect a USB drive with existing vaults later.)",
                            "Generate Local Vaults?",
                            MessageBoxButton.YesNo,
                            MessageBoxImage.Question);

                        if (createAsk == MessageBoxResult.Yes)
                        {
                            StatusText.Text = "Generating local vaults...";
                            int created = await Task.Run(() =>
                                LocalVaultManager.GenerateLocalVaults(_settings.LocalVaultsFolder, overwrite: false));
                            StatusText.Text = $"Generated {created} local vault files.";
                        }
                    }
                }

                _settings.Save();
                UpdateVaultModeIndicator();
                await InitializeSpritesAsync();

                StatusText.Text = "Settings saved and directories verified.";
                MessageBox.Show("Settings saved.", "Settings", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error saving settings:\n{ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        private void BackupButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string sourceFolder = GetEffectiveDefaultFolder();
                string backupRoot = BackupFolderBox.Text.Trim();
                if (string.IsNullOrEmpty(backupRoot))
                {
                    MessageBox.Show("Specify the backup folder on the Settings tab.", "Attention", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                // Find all .json and .wpx files in the working folder
                var filesToBackup = Directory.GetFiles(sourceFolder)
                    .Where(f => f.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
                                f.EndsWith(".wpx", StringComparison.OrdinalIgnoreCase))
                    .ToList();

                if (filesToBackup.Count == 0)
                {
                    MessageBox.Show($"No files were found in the working folder «{sourceFolder}» .json or .wpx.",
                        "There are no files to copy", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                // Create a subfolder with the current date and time
                string dateSubFolder = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
                string targetFolder = Path.Combine(backupRoot, dateSubFolder);
                Directory.CreateDirectory(targetFolder);

                foreach (string srcFile in filesToBackup)
                {
                    string destFile = Path.Combine(targetFolder, Path.GetFileName(srcFile));
                    File.Copy(srcFile, destFile, overwrite: true);
                }

                StatusText.Text = $"Backup completed: files copied ({filesToBackup.Count}) to folder {dateSubFolder}.";
                MessageBox.Show($"Backup complete!\nFiles copied: {filesToBackup.Count}\nFolder: {targetFolder}",
                    "BackUp", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                StatusText.Text = "Error creating BackUp.";
                MessageBox.Show($"Failed to create backup:\n{ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void CopyRowPasswordButton_Click(object sender, RoutedEventArgs e)
        {
            if (VaultDataGrid.SelectedItem is not PasswordRecord record)
            {
                MessageBox.Show("Select a row in the table first.", "Attention", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (string.IsNullOrEmpty(record.Password))
            {
                MessageBox.Show("The password field for the selected row is empty.", "Warning", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            try
            {
                //Clipboard.SetText(record.Password);
                // В существующем обработчике обычного копирования пароля строки:
                string step = $"{record.FileName}[{record.Offset}:{record.Count}]";
                SetClipboardSingle(record.Password, step);

                StatusText.Text = string.IsNullOrWhiteSpace(record.Site)
                    ? "Password copied to clipboard."
                    : $"Password for «{record.Site}» copied to clipboard.";
                string copiedPassword = record.Password;

                _ = Task.Run(async () =>
                {
                    await Task.Delay(TimeSpan.FromSeconds(30));
                    Dispatcher.Invoke(() =>
                    {
                        // Clear the clipboard only if our password is still there
                        if (Clipboard.ContainsText() && Clipboard.GetText() == copiedPassword)
                        {
                            Clipboard.Clear();
                            StatusText.Text = "Clipboard cleared for security.";
                        }
                    });
                });
            }
            catch (Exception ex)
            {
                // In Windows, the clipboard may be temporarily locked by another application
                MessageBox.Show($"Failed to access clipboard: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // Новый обработчик для кнопки "Copy +" на второй вкладке и в контекстном меню:
        private void CopyRowAppendButton_Click(object sender, RoutedEventArgs e)
        {
            if (VaultDataGrid.SelectedItem is not PasswordRecord record)
            {
                MessageBox.Show("Please select a row in the table first.", "Copy +", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (string.IsNullOrEmpty(record.Password))
            {
                MessageBox.Show("Password is not derived yet. Click 'Refresh Password' first.", "Copy +", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string step = $"{record.FileName}[{record.Offset}:{record.Count}]";
            AppendToClipboard(record.Password, step);
        }
        private void CopyRowLoginButton_Click(object sender, RoutedEventArgs e)
        {
            if (VaultDataGrid.SelectedItem is not PasswordRecord record)
            {
                MessageBox.Show("Select a row in the table first.", "Attention", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (string.IsNullOrEmpty(record.Login))
            {
                MessageBox.Show("The login field for the selected row is empty.", "Warning", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            try
            {
                Clipboard.SetText(record.Login);
                StatusText.Text = string.IsNullOrWhiteSpace(record.Site)
                    ? "Login copied to clipboard."
                    : $"Login for «{record.Site}» copied to clipboard.";
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to access clipboard: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void VaultDataGrid_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (VaultDataGrid.SelectedItem is not PasswordRecord) return;

            // If the user double-clicked an editable column (Website or Login),
            // do not interfere with the standard cell edit mode
            if (VaultDataGrid.CurrentColumn != null && !VaultDataGrid.CurrentColumn.IsReadOnly)
            {
                return;
            }

            // On double-click on any read-only column (Password, File, Offset, etc.) — copy the password
            CopyRowPasswordButton_Click(sender, e);
        }

        private void DeleteRowMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (VaultDataGrid.SelectedItem is not PasswordRecord record)
            {
                MessageBox.Show("Select a row to delete first.", "Attention", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            string targetName = string.IsNullOrWhiteSpace(record.Site) ? "this record" : $"«{record.Site}»";
            var confirm = MessageBox.Show(
                $"Are you sure you want to delete {targetName}?",
                "Confirm Deletion",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes)
                return;
            _vaultRecords.Remove(record);
            MarkVaultDirty(true);
            StatusText.Text = $"Record {targetName} deleted.";
        }
        private void CopyRowSiteButton_Click(object sender, RoutedEventArgs e)
        {
            if (VaultDataGrid.SelectedItem is not PasswordRecord record)
            {
                MessageBox.Show("Select a row in the table first.", "Attention", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (string.IsNullOrWhiteSpace(record.Site))
            {
                MessageBox.Show("The website field for the selected row is empty.", "Warning", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            try
            {
                Clipboard.SetText(record.Site.Trim());
                StatusText.Text = $"Website «{record.Site.Trim()}» copied to clipboard.";
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to access clipboard: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void OpenRowWebsiteMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (VaultDataGrid.SelectedItem is not PasswordRecord record)
            {
                MessageBox.Show("Select a row in the table first.", "Attention", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            string rawUrl = record.Site.Trim();
            if (string.IsNullOrWhiteSpace(rawUrl))
            {
                MessageBox.Show("The website field for the selected row is empty.", "Warning", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // If the protocol is not specified (for example, just "github.com"), prepend https://
            if (!rawUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !rawUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                rawUrl = "https://" + rawUrl;
            }

            // Verify that the resulting address is a valid web URL (prevents launching local files/commands)
            if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out Uri? uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                MessageBox.Show($"Invalid website URL: «{record.Site}».", "Invalid URL", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try
            {
                // If the record has a password, copy it to the clipboard immediately for quick pasting on the site
                bool passwordCopied = false;
                if (!string.IsNullOrEmpty(record.Password))
                {
                    Clipboard.SetText(record.Password);
                    passwordCopied = true;
                }

                // Open the link in the default browser
                Process.Start(new ProcessStartInfo
                {
                    FileName = uri.AbsoluteUri,
                    UseShellExecute = true
                });

                StatusText.Text = passwordCopied
                    ? $"Opened «{uri.Host}» in browser (password copied to clipboard)."
                    : $"Opened «{uri.Host}» in browser.";
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to open browser: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void SearchVaultBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            ApplyVaultSearchFilter();
        }

        private void ClearSearchButton_Click(object sender, RoutedEventArgs e)
        {
            SearchVaultBox.Clear();
            SearchVaultBox.Focus();
        }

        private void ApplyVaultSearchFilter()
        {
            if (VaultDataGrid == null || _vaultRecords == null) return;
            ICollectionView view = CollectionViewSource.GetDefaultView(_vaultRecords);
            if (view == null) return;

            string query = SearchVaultBox?.Text.Trim() ?? "";
            if (string.IsNullOrEmpty(query))
            {
                view.Filter = null; // Show all records
            }
            else
            {
                view.Filter = item =>
                {
                    if (item is not PasswordRecord record) return false;
                    return (record.Site?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
                           (record.Login?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false);
                };
            }
        }
    }
}
