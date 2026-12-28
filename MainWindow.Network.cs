using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;

namespace WebPassword.Client
{
    public class VaultStatusDto
    {
        public string Name { get; set; } = "";
        public string ShapeIcon { get; set; } = "";
        public string CardIcon { get; set; } = "";
        public string AnimalIcon { get; set; } = "";
        public string Status { get; set; } = "";
    }

    public partial class MainWindow
    {
        public const string PassApiUrl = "https://webpassword.online/api/slice";
        private static readonly HttpClient _httpClient = new() { Timeout = TimeSpan.FromSeconds(10) };

        private static string ResolveVaultFileName(SvgTileItem item)
        {
            if (!string.IsNullOrEmpty(item.VaultName))
                return item.VaultName;
            var numMatch = Regex.Match(item.Id, @"-(\d+)$");
            if (numMatch.Success && int.TryParse(numMatch.Groups[1].Value, out int index) && index is >= 1 and <= 26)
                return ((char)('A' + index - 1)).ToString();
            if (!string.IsNullOrEmpty(item.Id) && char.IsLetter(item.Id[0]))
                return char.ToUpperInvariant(item.Id[0]).ToString();
            return item.Id;
        }

        private static string ExtractOuterSvg(string rawContent)
        {
            int startIndex = rawContent.IndexOf("<svg", StringComparison.OrdinalIgnoreCase);
            int endIndex = rawContent.LastIndexOf("</svg>", StringComparison.OrdinalIgnoreCase);
            if (startIndex < 0 || endIndex < 0 || endIndex <= startIndex)
                return string.Empty;
            return rawContent.Substring(startIndex, (endIndex + "</svg>".Length) - startIndex);
        }

        private static async Task<string> DownloadTextAsync(string url)
        {
            //using var response = await _httpClient.GetAsync(url);
            using var response = await _httpClient.GetAsync(new Uri(url));
            if (!response.IsSuccessStatusCode)
            {
                string errorBody = await response.Content.ReadAsStringAsync();
                throw new HttpRequestException($"The server returned an error ({(int)response.StatusCode}):\n{errorBody}");
            }
            return await response.Content.ReadAsStringAsync();
        }

        // Unified method for sending a POST request using pure HttpClient (without curl)
        private static async Task<byte[]> PostJsonBytesAsync(string url, string jsonPayload)
        {
            using var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
            using var response = await _httpClient.PostAsync(new Uri(url), content);
            byte[] bodyBytes = await response.Content.ReadAsByteArrayAsync();
            if (!response.IsSuccessStatusCode)
            {
                string errorBody = Encoding.UTF8.GetString(bodyBytes);
                throw new HttpRequestException($"The server returned an error ({(int)response.StatusCode}):\n{errorBody}");
            }
            return bodyBytes;
        }

        private static async Task<string> RequestSliceStringAsync(string url, string fileName, int offset, int count, string exclude)
        {
            string normalizedFile = (fileName ?? "").Trim().ToUpperInvariant();
            if (normalizedFile.Length != 1 || normalizedFile[0] < 'A' || normalizedFile[0] > 'Z')
                throw new ArgumentException("The Storage Vaults name must be a single uppercase letter (A–Z).");
            if (count == 0)
                throw new ArgumentException("The number of characters (Count) cannot be equal to 0.");
            string jsonPayload = JsonSerializer.Serialize(new
            {
                fileName = normalizedFile,
                pos = offset.ToString(),
                len = count.ToString(),
                exclude = exclude ?? ""
            });
            byte[] rawBytes = await PostJsonBytesAsync(url, jsonPayload);
            return Encoding.UTF8.GetString(rawBytes);
        }

        private void SpritesGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (SpritesGrid.SelectedItem is SvgTileItem selectedItem)
            {
                string fileName = ResolveVaultFileName(selectedItem);
                StatusText.Text = $"Selected: Storage Vaults: {fileName}, status: {selectedItem.Status}";
            }
            else
            {
                StatusText.Text = $"Selected: Storage Vaults: not selected";
            }
        }
        private async void GetPasswordButton_Click(object sender, RoutedEventArgs e)
        {
            if (SpritesGrid.SelectedItem is not SvgTileItem selectedItem)
            {
                MessageBox.Show("First, select the Storage Vault in the grid.", "Attention", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (!int.TryParse(OffsetBox.Text, out int offset))
            {
                MessageBox.Show("The Offset field must contain an integer.", "Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (!int.TryParse(CountBox.Text, out int count) || count == 0)
            {
                MessageBox.Show("The Count field must contain an integer.", "Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            GetPasswordButton.IsEnabled = false;
            StatusText.Text = _settings.UseLocalVaults
                ? "Extracting password from local vault..."
                : "Requesting password from server...";

            try
            {
                string fileName = ResolveVaultFileName(selectedItem);
                string password;

                if (_settings.UseLocalVaults)
                {
                    var (sliceBytes, isValid) = LocalVaultManager.ExtractBytesFromLocalVault(
                        _settings.LocalVaultsFolder,
                        fileName + ".dat",
                        offset,
                        count,
                        ExcludeSymbolsBox.Text,
                        userPin: LocalPinBox.Password);
                    try
                    {
                        password = Encoding.ASCII.GetString(sliceBytes);
                        ResultPasswordBox.Text = password;
                        StatusText.Text = isValid
                            ? "Password extracted from local vault (Integrity OK)."
                            : "Warning: Local vault file hash mismatch!";

                    }
                    finally { CryptographicOperations.ZeroMemory(sliceBytes); }
                }
                else
                {
                    //password = await RequestSliceStringAsync(
                    //    ApiUrlBox.Text.Trim(), fileName, offset, count, ExcludeSymbolsBox.Text);
                    password = await RequestSliceStringAsync(PassApiUrl, fileName, offset, count, ExcludeSymbolsBox.Text);
                    ResultPasswordBox.Text = password;
                    StatusText.Text = "Password received successfully.";
                }
            }
            catch (Exception ex)
            {
                StatusText.Text = "Error retrieving password.";
                MessageBox.Show(ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                GetPasswordButton.IsEnabled = true;
            }
        }
        private void CopyResultButton_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(ResultPasswordBox.Text)) return;
            SetClipboardSingle(ResultPasswordBox.Text, GetGeneratorStepFormula());

            //if (!string.IsNullOrEmpty(ResultPasswordBox.Text))
            //{
            //    Clipboard.SetText(ResultPasswordBox.Text);
            //    StatusText.Text = "The Password has been copied to the clipboard.";
            //}
        }
        private void CopyAppendButton_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(ResultPasswordBox.Text)) return;
            AppendToClipboard(ResultPasswordBox.Text, GetGeneratorStepFormula());
        }
    }
}
